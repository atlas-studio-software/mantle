using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Notifications;

// The notification centre's parity rows one by one (docs/parity/bar.md; lane n-bar-1221): each test names its rows. FakePlatform
// answers inline and ManualTime is the clock, so nothing here waits.
public class NotificationRowsTests
{
    const string Two = "{\"ok\":true,\"available\":true,\"via\":\"database\",\"rev\":1,\"toasts\":[" +
        "{\"id\":104,\"aumid\":\"chat\",\"app\":\"Chat\",\"title\":\"A\",\"opens\":\"app\"},{\"id\":101,\"aumid\":\"mail\",\"app\":\"Mail\",\"title\":\"B\",\"opens\":\"protocol\"}]}";

    static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;
    static JsonArray Ids(params long[] ids) => new(ids.Select(i => (JsonNode)JsonValue.Create(i)).ToArray());
    static PlatformReply Json(string json) => PlatformReply.Success(JsonDocument.Parse(json).RootElement.Clone());

    /// A centre over a fake sidecar: each `op` of "notifications" has its own answer.
    sealed class Kit : IDisposable
    {
        public readonly FakePlatform P = new();
        public readonly ManualTime Time = new();
        public readonly List<string> Logs = new();
        public readonly EventHub Events;
        public readonly TestDir Dir = new("notif-rows");
        public readonly ShellStateHub Hub = new(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
        public readonly Dictionary<string, Func<PlatformReply>> Op = new() { ["list"] = () => Json(Two), ["watch"] = () => Json("{\"watching\":true}") };
        public readonly Dictionary<string, int> Asked = new();
        public readonly NotificationCentre C;

        public Kit(string? fixture = null)
        {
            Events = new EventHub(Logs.Add);
            P.Handle("notifications", a => {
                string op = a.GetProperty("op").GetString()!;
                Asked[op] = Count(op) + 1;
                return Op.TryGetValue(op, out var f) ? f() : PlatformReply.Fail(PlatformOutcome.Failed, "no answer for " + op);
            });
            C = new NotificationCentre(new NotificationCentreOptions {
                Platform = P, Events = Events, Clock = HostClock.Inline(Time), Log = Logs.Add, State = Hub, Test = fixture != null, Fixture = fixture,
                Files = new SafeFile(WriteGate.Scratch(Dir.Path)), SeenFile = Dir.File("notifications-seen.json"),
            });
            C.Start();
        }
        public int Count(string op) => Asked.TryGetValue(op, out var n) ? n : 0;
        public Kit Up() { P.SetStatus(PlatformState.Ok, "up"); return this; }
        public void Dispose() { C.Dispose(); Dir.Dispose(); }
    }

    [Fact]
    public void BAR_824_a_dead_subscription_mutes_the_bell_and_says_why()
    {
        var p = NotificationWords.Deaf("the events are gone");
        Assert.True(NotificationCentre.IsFalse(p["ok"]));
        Assert.Equal("the bar cannot hear about notifications: the events are gone", (string)p["reason"]!);
        Assert.Empty(p["toasts"]!.AsArray());
        Assert.Equal(0, (int)p["unread"]!);
        Assert.Equal("Notifications unavailable — the bar cannot hear about notifications: the events are gone", NotificationWords.BellTip(p));
    }

    [Fact]
    public void BAR_825_a_bar_that_subscribes_late_gets_the_last_list_at_once()
    {
        using var k = new Kit().Up();
        JsonElement? got = null;
        using var sub = k.Events.Subscribe<NotificationsPayload>(NotificationCentre.Event, p => got = p.Body);
        Assert.NotNull(got);
        Assert.Equal(2, got!.Value.GetProperty("unread").GetInt32());
        Assert.Equal(1, k.Count("list"));                                  // from the last payload, not a new read
    }

    [Fact]
    public void BAR_828_marking_seen_that_fails_is_the_panels_note()
    {
        const string head = "could not mark these as seen, so the bell may keep counting them: ";
        Assert.Equal(head + "the disk is full", NotificationWords.SeenNote(null, Obj("{\"ok\":false,\"reason\":\"the disk is full\"}")));
        Assert.Equal(head + "no such command", NotificationWords.SeenNote("no such command", null));
        Assert.Equal(head + "no reason was given", NotificationWords.SeenNote(null, Obj("{\"ok\":false}")));
        Assert.Equal("", NotificationWords.SeenNote(null, Obj("{\"ok\":true,\"unread\":0}")));
        using var k = new Kit("{\"toasts\":[{\"id\":1}],\"fail\":{\"seen\":\"made up\"}}");
        Assert.Equal(head + "made up", NotificationWords.SeenNote(null, k.C.Seen(Ids(1))));
    }

    [Fact]
    public void BAR_830_the_seen_files_trouble_is_the_note_after_the_panels_own_and_a_stale_lists()
    {
        Assert.Equal("Mantle couldn't load which notifications you have already seen, so some may show as new.", NotificationCentre.Say.SeenRead);
        Assert.Equal("Mantle couldn't save which notifications you have seen, so some may show as new after a restart.", NotificationCentre.Say.SeenSave);
        var p = new JsonObject { ["ok"] = true, ["toasts"] = Ids(1), ["seenNote"] = NotificationCentre.Say.SeenRead };
        Assert.Equal(NotificationCentre.Say.SeenRead, NotificationWords.Note("", p));
        Assert.Equal("Could not dismiss it failed: x", NotificationWords.Note("Could not dismiss it failed: x", p));
        p["ok"] = false; p["reason"] = "stale";
        Assert.Equal("stale", NotificationWords.Note("", p));
        Assert.Equal("", NotificationWords.Note("", null));
    }

    [Fact]
    public void BAR_842_the_tip_of_a_card_that_opens_its_app()
    {
        Assert.Equal("Open Chat (Windows would also tell it which notification this was; Mantle cannot pass that on yet)", NotificationWords.CardTip(Obj("{\"app\":\"Chat\",\"opens\":\"app\"}")));
        Assert.Equal("Open — goes where Mail pointed this notification", NotificationWords.CardTip(Obj("{\"app\":\"Mail\",\"opens\":\"protocol\"}")));
    }

    [Fact]
    public async Task BAR_845_846_a_failed_dismiss_or_clear_says_why_in_plain_words()
    {
        Assert.Equal("Could not dismiss it failed: no bus", NotificationWords.ActNote("Could not dismiss it", "notifs.remove", "no bus", null));
        Assert.Equal("Could not open Chat failed: notifs.open replied ok:false and gave no reason", NotificationWords.ActNote("Could not open Chat", "notifs.open", null, Obj("{\"ok\":false}")));
        Assert.Equal("Could not clear them all: Windows kept some of them", NotificationWords.ActNote("Could not clear them all", "notifs.clear", null, Obj("{\"ok\":true,\"failed\":[{\"id\":1}]}")));
        Assert.Equal("", NotificationWords.ActNote("Could not dismiss it", "notifs.remove", null, Obj("{\"ok\":true,\"failed\":[]}")));

        using var k = new Kit().Up();
        // no answer in time: plain words on screen, the sidecar's in the log, and the list is read again
        k.Op["remove"] = () => PlatformReply.Fail(PlatformOutcome.Failed, "sidecar timeout after 8000 ms (hwnd 0x1234)");
        int lists = k.Count("list");
        var r = await k.C.RemoveAsync(Ids(104));
        Assert.Equal("Could not dismiss it failed: Windows didn't answer in time. Try again.", NotificationWords.ActNote("Could not dismiss it", "notifs.remove", null, r));
        Assert.Contains(k.Logs, l => l.Contains("dismiss failed: sidecar timeout after 8000 ms"));
        Assert.Equal(lists + 1, k.Count("list"));
        // Windows kept one of the two, for a reason no person can read
        k.Op["remove"] = () => Json("{\"ok\":false,\"reason\":\"HRESULT 0x80070490\",\"removed\":[104],\"failed\":[{\"id\":101,\"reason\":\"HRESULT 0x80070490\"}]}");
        r = await k.C.ClearAsync(null);
        Assert.Equal("Windows kept it.", (string)r["failed"]![0]!["reason"]!);
        Assert.Equal("Could not clear them all failed: Windows kept 1 of them.", NotificationWords.ActNote("Could not clear them all", "notifs.clear", null, r));
        // one that has just gone is said too, and the sidecar is not asked
        int asked = k.Count("remove");
        r = await k.C.RemoveAsync(Ids(7));
        Assert.Equal("Could not dismiss it failed: That notification is no longer in the list (it may have just gone).", NotificationWords.ActNote("Could not dismiss it", "notifs.remove", null, r));
        Assert.Equal(asked, k.Count("remove"));
    }

    [Fact]
    public async Task BAR_846_847_an_open_says_refused_no_answer_or_opened_but_not_dismissed()
    {
        using var k = new Kit().Up();
        k.Op["open"] = () => PlatformReply.Fail(PlatformOutcome.Failed, "sidecar timeout");
        var r = await k.C.OpenAsync(JsonValue.Create(104));
        Assert.Equal("Could not open Chat failed: Windows didn't answer in time. Try again.", NotificationWords.ActNote("Could not open Chat", "notifs.open", null, r));
        k.Op["open"] = () => Json("{\"ok\":false,\"reason\":\"ShellExecute gave HRESULT 0x80004005\"}");
        r = await k.C.OpenAsync(JsonValue.Create(104));
        Assert.Equal("Could not open Chat failed: Windows didn't let Mantle open it.", NotificationWords.ActNote("Could not open Chat", "notifs.open", null, r));
        Assert.Contains(k.Logs, l => l.Contains("open: refused: ShellExecute gave HRESULT 0x80004005"));
        k.Op["open"] = () => Json("{\"ok\":true,\"via\":\"app\",\"dismissed\":false,\"reason\":\"HRESULT 0x80070490\"}");
        r = await k.C.OpenAsync(JsonValue.Create(104));
        Assert.True((bool)r["ok"]!);
        Assert.False((bool)r["dismissed"]!);
        Assert.Equal("It opened, but it could not be dismissed.", (string)r["reason"]!);
    }

    [Fact]
    public async Task BAR_849_an_early_ask_reads_the_list_and_a_failed_ask_is_the_note()
    {
        using var k = new Kit();
        Assert.Null(k.C.Last);
        k.P.SetStatus(PlatformState.Down, "stopped");
        var p = await k.C.GetAsync();                                      // nothing yet: read now, the failure is a payload
        Assert.Equal(NotificationCentre.Say.CannotRead, (string)p["reason"]!);
        Assert.Equal("could not read the notifications: no such command", NotificationWords.GetNote("no such command"));
    }

    [Fact]
    public void BAR_852_857_a_plainer_source_and_a_slow_watch_are_named_in_the_foot_and_the_list_gives_them_room()
    {
        using var k = new Kit();
        k.Op["list"] = () => Json(Two.Replace("\"rev\":1", "\"rev\":1,\"detail\":\"wpndatabase.db could not be opened\""));
        k.Up();
        Assert.Equal("Plainer than it could be: Showing text only: pictures and links are not available on this PC right now.", NotificationWords.DetailLine(k.C.Last));
        Assert.Single(k.Logs, l => l.Contains("plainer source: wpndatabase.db could not be opened"));
        k.Op["watch"] = () => Json("{\"watching\":false,\"reason\":\"no database\"}");
        k.Up();
        Assert.Equal("Plainer than it could be: Showing text only: pictures and links are not available on this PC right now. New notifications may take a few seconds to appear.", NotificationWords.DetailLine(k.C.Last));
        Assert.Null(NotificationWords.DetailLine(Obj("{\"ok\":true,\"detail\":null}")));
        Assert.Equal(300, NotificationWords.ListMax("", null));
        Assert.Equal(240, NotificationWords.ListMax("a note", null));
        Assert.Equal(240, NotificationWords.ListMax("", "a detail"));
    }

    [Fact]
    public void BAR_858_a_burst_of_changes_is_one_extra_read()
    {
        using var k = new Kit();
        k.Op["list"] = () => {
            if (k.Count("list") == 1) for (int rev = 2; rev < 7; rev++) k.P.Raise("notifications", "{\"rev\":" + rev + "}");   // five changes land mid-read
            return Json(Two.Replace("\"rev\":1", "\"rev\":6"));
        };
        k.Up();
        Assert.Equal(2, k.Count("list"));
        k.P.Raise("notifications", "{\"rev\":6}");                          // the rev already shown
        Assert.Equal(2, k.Count("list"));
        k.P.Raise("notifications", "{\"rev\":7}");
        Assert.Equal(3, k.Count("list"));
    }

    [Fact]
    public void BAR_859_no_watch_polls_every_10_s_and_every_sidecar_start_arms_it_again()
    {
        using var k = new Kit();
        k.Op["watch"] = () => Json("{\"watching\":false,\"reason\":\"no database\"}");
        k.Up();
        Assert.Equal(1, k.Count("watch"));
        Assert.Equal(1, k.Count("list"));
        k.Time.AdvanceMs(9_999);
        Assert.Equal(1, k.Count("list"));
        k.Time.AdvanceMs(1);
        Assert.Equal(2, k.Count("list"));
        k.Time.AdvanceMs(20_000);
        Assert.Equal(4, k.Count("list"));
        k.Op["watch"] = () => Json("{\"watching\":true}");
        k.Up();                                                             // the sidecar restarted: armed again, no more polling
        Assert.Equal(2, k.Count("watch"));
        Assert.True(k.C.Watching);
        int lists = k.Count("list");
        k.Time.AdvanceMs(60_000);
        Assert.Equal(lists, k.Count("list"));
        Assert.Equal(0, k.Time.PendingTimers);
    }

    [Fact]
    public void BAR_861_the_state_piece_counts_or_says_why_and_how_changes_are_noticed()
    {
        using var k = new Kit().Up();
        var n = k.Hub.Current.Notifications!;
        Assert.True(n.Ok);
        Assert.Equal("2 notifications, 2 unread (database)", n.Reason);
        Assert.Equal("Windows tells Mantle about new notifications", n.Signal);
        k.Op["watch"] = () => Json("{\"watching\":false,\"reason\":\"no database\"}");
        k.Op["list"] = () => PlatformReply.Fail(PlatformOutcome.Failed, "sidecar died");
        k.Up();
        n = k.Hub.Current.Notifications!;
        Assert.False(n.Ok);
        Assert.Equal(NotificationCentre.Say.CannotRead, n.Reason);
        Assert.Equal("no database", n.Signal);
        Assert.Equal("no database", k.C.WatchReason);
    }

    [Fact]
    public async Task BAR_864_a_key_press_goes_to_the_sidecar_and_a_failed_one_says_so()
    {
        var p = new FakePlatform();
        using var a = new NotificationArea(new NotificationAreaOptions { Platform = p, Events = new EventHub(_ => { }), Clock = HostClock.Inline(new ManualTime()) });
        p.Answer("keys", "{}");
        p.SetStatus(PlatformState.Ok, "up");
        var r = await a.KeysAsync("Win+N");
        Assert.True((bool)r["ok"]!);
        Assert.Equal("win+n", (string)Obj(p.Calls.Single(c => c.Verb == "keys").ArgsJson)["combo"]!);
        p.Handle("keys", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the desktop is locked"));
        r = await a.KeysAsync("win+d");
        Assert.False((bool)r["ok"]!);
        Assert.Equal("win+d was not pressed: the desktop is locked", (string)r["reason"]!);
        int asked = p.Calls.Count;
        r = await a.KeysAsync("win+l");
        Assert.Equal("Mantle will not press \"win+l\": the bar may only send win+a, win+n, win+d", (string)r["reason"]!);
        Assert.Equal(asked, p.Calls.Count);
    }

    [Fact]
    public async Task The_test_lists_later_toast_arrives_once_after_the_first_dismissal()
    {
        using var k = new Kit("{\"toasts\":[{\"id\":2,\"unread\":false},{\"id\":1,\"unread\":false}],\"later\":[{\"id\":9,\"app\":\"Late\"}]}");
        await k.C.RemoveAsync(Ids(1));
        Assert.Equal(1, (int)k.C.Last!["count"]!);
        k.Time.AdvanceMs(1000);
        Assert.Equal(2, (int)k.C.Last!["count"]!);
        Assert.Equal(1, (int)k.C.Last!["unread"]!);
        await k.C.RemoveAsync(Ids(9));
        k.Time.AdvanceMs(5000);
        Assert.Equal(1, (int)k.C.Last!["count"]!);
    }
}
