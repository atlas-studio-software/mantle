using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Calendar;
using Xunit;

namespace Mantle.Core.Tests.Calendar;

/// The Google Calendar rows of docs/parity/bar.md that had no test of their own (BAR-432..528, lane n-bar-game): what
/// is asked of Google, when, and what the flyout is told. Google is a fake (GcalKit), the account is made up.
public class GcalRowsTests
{
    static string? S(JsonNode? n) => GcalCore.Str(n);
    static bool B(JsonObject o, string k) => GcalCore.Bool(o[k]);
    static string? Kind(GcalKit k) => S((k.Status["error"] as JsonObject)?["kind"]);
    static string? Reason(GcalKit k) => S((k.Status["error"] as JsonObject)?["reason"]);
    static int Events(GcalKit k) => ((JsonArray)k.Engine.EventsPayload()["events"]!).Count;

    /// A signed-in PC whose requests go to the fake wire, nothing sent yet.
    static GcalKit Wired(FakeWire wire, bool client = true, bool expired = false)
    {
        var k = new GcalKit(new GcalGoogle(wire.Send, now: () => GcalFake.Now));
        if (client) k.Store.PutClient(GcalFake.Client);
        var t = GcalFake.Token(GcalFake.Now);
        k.Store.PutToken((expired ? t with { ExpiresAt = 0 } : t).ToJson());
        k.Engine.Start();
        return k;
    }

    static bool IsList(HttpRequestMessage m) => m.RequestUri!.AbsolutePath.EndsWith("/calendarList", StringComparison.Ordinal);
    static bool IsEvents(HttpRequestMessage m) => m.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal);
    static string Plain(string url) => Uri.UnescapeDataString(url);

    // BAR-432: the self-test's own checks (the feature starts it 1.5 s after the install, GcalFeatureTests)
    [Fact]
    public async Task The_in_app_self_test_passes_and_leaves_no_file_behind()
    {
        using var d = new TestDir("gcal-selftest");
        var log = new List<string>();
        string dir = Path.Combine(d.Path, "gcal-selftest");
        var (passed, fails) = await GcalSelfTest.RunAsync(dir, new SafeFile(WriteGate.Scratch(d.Path)),
            new JsonObject { ["test"] = true, ["signedIn"] = false }, log.Add);
        Assert.True(fails.Count == 0, string.Join("; ", fails));
        Assert.True(passed >= 10, passed + " checks");
        Assert.Contains("SELFTEST " + passed.ToString(CultureInfo.InvariantCulture) + " passed, 0 failed", log);
        Assert.True(!Directory.Exists(dir) || Directory.GetFiles(dir).Length == 0, "files left behind");
    }

    // BAR-433: no client of Mantle's own; the user's Desktop client comes first
    [Fact]
    public async Task With_no_client_file_sign_in_asks_for_one_and_nothing_is_sent()
    {
        using var k = new GcalKit();
        k.Engine.Start();
        Assert.False(B(k.Status, "client"));
        var r = await k.Engine.SignIn();
        Assert.False(B(r, "ok"));
        Assert.Equal("choose your Google client file first", S(r["reason"]));
        Assert.Empty(k.G.Calls);
    }

    // BAR-453
    [Theory]
    [InlineData(true)]    // the calendar list is refused
    [InlineData(false)]   // an events request is refused
    public async Task A_401_refreshes_once_reads_the_whole_window_again_and_says_nothing(bool onList)
    {
        int refused = 0;
        var wire = new FakeWire { Override = m => (onList ? IsList(m) : IsEvents(m)) && refused++ == 0 ? FakeWire.Json("{}", HttpStatusCode.Unauthorized) : null };
        using var k = Wired(wire);
        await k.Engine.SyncNow("test", force: true);
        Assert.Null(k.Status["error"]);
        Assert.True(B(k.Status, "connected"));
        Assert.Equal(2, Events(k));
        Assert.Single(wire.Requests, r => r.Url.Contains("/token", StringComparison.Ordinal));
        Assert.Equal(2, wire.Requests.Count(r => r.Url.Contains("/calendarList", StringComparison.Ordinal)));   // the window from its start
        Assert.EndsWith(GcalFake.Access2, wire.Requests.Last().Auth);
    }

    [Fact]
    public async Task A_401_that_stays_is_retried_once_then_asks_for_a_sign_in()
    {
        var wire = new FakeWire { Override = m => IsList(m) ? FakeWire.Json("{}", HttpStatusCode.Unauthorized) : null };
        using var k = Wired(wire);
        await k.Engine.SyncNow("test", force: true);
        Assert.Equal(2, wire.Requests.Count(r => r.Url.Contains("/calendarList", StringComparison.Ordinal)));
        Assert.Single(wire.Requests, r => r.Url.Contains("/token", StringComparison.Ordinal));
        Assert.True(B(k.Status, "needsSignIn"));
        Assert.Equal("Google refused Mantle's sign-in; sign in again in Settings", Reason(k));
    }

    // BAR-455
    [Fact]
    public async Task A_refresh_with_no_client_file_says_to_choose_it_again()
    {
        var wire = new FakeWire();
        using var k = Wired(wire, client: false, expired: true);
        await k.Engine.SyncNow("test", force: true);
        Assert.Equal("the Google client file is missing; choose it again in Settings", Reason(k));
        Assert.Empty(wire.Requests);
    }

    // BAR-458
    [Fact]
    public async Task The_calendar_list_asks_for_what_Mantle_reads_and_follows_the_pages()
    {
        var wire = new FakeWire { Override = m => !IsList(m) ? null : m.RequestUri!.Query.Contains("pageToken=", StringComparison.Ordinal)
            ? FakeWire.Json("{\"items\":[{\"id\":\"second\",\"summary\":\"Second page\",\"selected\":false}]}")
            : FakeWire.Json("{\"items\":" + GcalFake.CalendarsJson + ",\"nextPageToken\":\"page2\"}") };
        using var k = Wired(wire);
        await k.Engine.SyncNow("test", force: true);
        var lists = wire.Requests.Where(r => r.Url.Contains("/calendarList", StringComparison.Ordinal)).Select(r => Plain(r.Url)).ToList();
        Assert.Equal(2, lists.Count);
        Assert.EndsWith("/users/me/calendarList?minAccessRole=reader&maxResults=250&fields=nextPageToken,items(id,summary,summaryOverride,backgroundColor,primary,selected,deleted,timeZone)", lists[0]);
        Assert.Equal(lists[0] + "&pageToken=page2", lists[1]);
        Assert.Equal(4, ((JsonArray)k.Status["calendars"]!).Count);
    }

    // BAR-459
    [Fact]
    public async Task The_events_request_is_Electrons_and_after_20_pages_the_calendar_is_named()
    {
        var wire = new FakeWire { Override = m => IsEvents(m) && !m.RequestUri!.AbsolutePath.Contains("work", StringComparison.Ordinal)
            ? FakeWire.Json("{\"timeZone\":\"UTC\",\"items\":[],\"nextPageToken\":\"more\"}") : null };
        using var k = Wired(wire);
        await k.Engine.SyncNow("test", force: true);
        var mine = wire.Requests.Select(r => Plain(r.Url)).Where(u => u.Contains("/calendars/me@example.com/events", StringComparison.Ordinal)).ToList();
        Assert.Equal(20, mine.Count);
        foreach (var part in new[] { "singleEvents=true", "orderBy=startTime", "timeMin=2026-10-01T00:00:00.000Z", "timeMax=2027-01-01T00:00:00.000Z", "maxResults=2500", "showDeleted=false",
                                     "fields=nextPageToken,timeZone,items(id,status,summary,start,end,htmlLink,attendees(self,responseStatus))" })
            Assert.Contains(part, mine[0]);
        Assert.DoesNotContain("pageToken=more", mine[0]);
        Assert.All(mine.Skip(1), u => Assert.EndsWith("&pageToken=more", u));
        Assert.Equal("partial", Kind(k));
        Assert.Equal("me@example.com has more events than Mantle reads", Reason(k));
        Assert.Equal(1, Events(k));                                                       // the other calendar still drew
        Assert.DoesNotContain(wire.Requests, r => r.Url.Contains("holidays", StringComparison.Ordinal));   // not ticked: not read
    }

    // BAR-464
    [Fact]
    public async Task Offline_looks_every_30_s_without_a_request_and_syncs_when_the_network_is_back()
    {
        bool up = false;
        using var k = new GcalKit(isOnline: () => up);
        await k.SignedIn();
        k.G.ListThrows = GcalError.Network("timed out", "ETIMEDOUT");
        await k.Engine.SyncNow("test", force: true);
        Assert.Equal("no internet connection", Reason(k));
        KitTimer Poll() => k.Timers.Last(t => !t.Off && t.Ms == 30_000);
        int asked = k.G.Calls.Count, timers = k.Timers.Count;
        Poll().Action();
        Assert.Equal(asked, k.G.Calls.Count);                                              // still offline: no request
        Assert.Equal(timers + 1, k.Timers.Count);                                          // and it looks again
        up = true; k.G.ListThrows = null;
        Poll().Action();
        Assert.True(k.G.Calls.Count > asked);
        Assert.Null(k.Status["error"]);
        Assert.Contains("the network is back: syncing", k.Log);
    }

    // BAR-465
    [Fact]
    public async Task Opening_the_flyout_syncs_only_when_the_last_good_sync_is_two_minutes_old()
    {
        using var k = new GcalKit();
        k.Engine.Start();
        Assert.False(B(k.Engine.Opened(), "synced"));                                      // not signed in
        await k.SignedIn();
        int n = k.G.Calls.Count;
        k.Now += 119_999;
        Assert.False(B(k.Engine.Opened(), "synced"));
        Assert.Equal(n, k.G.Calls.Count);
        k.Now += 1;
        Assert.True(B(k.Engine.Opened(), "synced"));
        Assert.True(k.G.Calls.Count > n);

        k.Now += 120_000;
        k.G.ListThrows = new GcalError(500, null, null);
        Assert.True(B(k.Engine.Opened(), "synced"));                                       // this one fails
        n = k.G.Calls.Count;
        var again = k.Engine.Opened();                                                     // in backoff: nothing, with the reason
        Assert.False(B(again, "synced"));
        Assert.Equal("Google Calendar had a problem (error 500)", S(again["reason"]));
        Assert.Equal(n, k.G.Calls.Count);
    }

    // BAR-468 and BAR-465's "not syncing"
    [Fact]
    public async Task One_sync_at_a_time_and_a_month_asked_for_meanwhile_runs_right_after()
    {
        using var k = new GcalKit();
        await k.SignedIn();
        k.Pubs.Clear(); k.G.Calls.Clear();
        k.G.ListGate = new TaskCompletionSource();
        var first = k.Engine.SyncNow("first", force: true);
        Assert.True(B(k.Pubs.Single().Status, "syncing"));                                 // said at the start
        Assert.Same(first, k.Engine.SyncNow("second", force: true));
        Assert.False(B(k.Engine.Opened(), "synced"));
        Assert.True(B(k.Engine.Want(2027, 5), "loading"));
        Assert.Equal(new[] { "list" }, k.G.Calls);                                         // one request out, whatever was asked
        k.G.ListGate.SetResult();
        await first;
        Assert.Equal(2, k.G.Calls.Count(c => c == "list"));
        Assert.Contains(k.Log, l => l.StartsWith("synced (month): ", StringComparison.Ordinal));
        Assert.DoesNotContain(k.Log, l => l.StartsWith("synced (second): ", StringComparison.Ordinal));
        Assert.False(B(k.Pubs.Last().Status, "syncing"));                                  // and at the end
        Assert.True(B(k.Engine.Want(2027, 5), "covered"));
    }

    // BAR-472
    [Fact]
    public async Task An_empty_calendar_list_is_connected_with_nothing_to_show_and_no_error()
    {
        using var k = new GcalKit();
        k.G.CalendarsJson = "[]";
        await k.SignedIn();
        Assert.True(B(k.Status, "connected"));
        Assert.True(B(k.Status, "signedIn"));
        Assert.Null(k.Status["error"]);
        Assert.Empty((JsonArray)k.Status["calendars"]!);
        Assert.Equal(0, Events(k));
        Assert.DoesNotContain(k.G.Calls, c => c.StartsWith("events", StringComparison.Ordinal));
        Assert.Empty((JsonArray)k.Store.GetCache()!["events"]!);
    }

    // BAR-473
    [Fact]
    public async Task A_cache_that_cannot_be_saved_is_said_and_the_events_still_show()
    {
        using var k = new GcalKit();
        await k.SignedIn();
        File.Delete(k.F("cache.json"));
        Directory.CreateDirectory(k.F("cache.json"));   // a folder where the file goes: every write fails
        await k.Engine.SyncNow("test", force: true);
        Assert.Matches(@"^the events could not be saved on this PC \([^)]+\)$", Reason(k));
        Assert.Equal(2, Events(k));
    }

    [Fact]
    public async Task At_most_5000_events_are_kept()
    {
        using var k = new GcalKit();
        k.G.Events["me@example.com"] = "[" + string.Join(",", Enumerable.Range(0, 5010).Select(i =>
            "{\"id\":\"x" + i.ToString(CultureInfo.InvariantCulture) + "\",\"summary\":\"Made up\",\"start\":{\"dateTime\":\"2026-11-11T15:00:00Z\"},\"end\":{\"dateTime\":\"2026-11-11T16:00:00Z\"}}")) + "]";
        await k.SignedIn();
        Assert.Equal(5000, Events(k));
        Assert.Equal(5000, ((JsonArray)k.Store.GetCache()!["events"]!).Count);
    }

    // BAR-477
    [Theory]
    [InlineData("  Dentist  ", "Dentist")]
    [InlineData("", "(No title)")]
    [InlineData("   ", "(No title)")]
    [InlineData(null, "(No title)")]
    public void A_title_is_trimmed_and_a_blank_one_says_so(string? summary, string shown) =>
        Assert.Equal(shown, Title(summary));

    [Fact]
    public void A_title_stops_at_200_characters() => Assert.Equal(new string('x', 200), Title(new string('x', 201)));

    static string Title(string? summary) => GcalCore.NormalizeEvent(new JsonObject {
        ["id"] = "e", ["summary"] = summary, ["start"] = new JsonObject { ["date"] = "2026-11-11" }, ["end"] = new JsonObject { ["date"] = "2026-11-12" },
    }, "c", null, TimeZoneInfo.Utc)!.Title;

    // BAR-479
    [Fact]
    public void All_day_comes_first_then_the_start_then_the_title()
    {
        static GcalEvent Day(string t, string d) => new("k" + t, "c", t, true, d, GcalCore.NextDate(d), 0, 0, null);
        static GcalEvent At(string t, long ms) => new("k" + t, "c", t, false, null, null, ms, ms + 1, null);
        var l = new List<GcalEvent> { At("Banana", 5), At("Apple", 5), At("Zebra", 1), Day("Trip", "2026-11-12"), Day("Beta", "2026-11-11"), Day("Alpha", "2026-11-11") };
        l.Sort(GcalCore.Compare);
        Assert.Equal(new[] { "Alpha", "Beta", "Trip", "Zebra", "Apple", "Banana" }, l.Select(e => e.Title));
    }

    // BAR-515: every reason the flyout can show is in plain words
    [Fact]
    public void No_reason_shown_carries_a_technical_word()
    {
        static JsonObject Api(string reason) => (JsonObject)JsonNode.Parse("{\"error\":{\"errors\":[{\"reason\":\"" + reason + "\"}]}}")!;
        var shown = new List<string> {
            GcalCore.Classify(null).Reason, GcalCore.Classify(GcalError.Network("getaddrinfo ENOTFOUND www.googleapis.com", "ENOTFOUND")).Reason,
            GcalCore.Classify(new GcalError(400, new JsonObject { ["error"] = "invalid_grant" }, null)).Reason,
            GcalCore.Classify(new GcalError(401, new JsonObject { ["error"] = "invalid_client" }, null)).Reason,
            GcalCore.Classify(new GcalError(401, null, null)).Reason, GcalCore.Classify(new GcalError(429, null, null)).Reason,
            GcalCore.Classify(new GcalError(403, Api("accessNotConfigured"), null)).Reason, GcalCore.Classify(new GcalError(403, Api("insufficientPermissions"), null)).Reason,
            GcalCore.Classify(new GcalError(403, null, null)).Reason, GcalCore.Classify(new GcalError(503, null, null)).Reason, GcalCore.Classify(new GcalError(418, null, null)).Reason,
        };
        var jargon = new Regex(@"token|oauth|scope|invalid_|client_id|grant|http|json|null|undefined|exception|gcal|googleapis|ENOTFOUND", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Assert.All(shown, s => Assert.DoesNotMatch(jargon, s));
    }
}
