using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Notifications;

// The notification area (BAR-352..369), the tray tone (BAR-363..367) and the panel's words (BAR-821..848, BAR-854), ported.
public class NotificationAreaTests
{
    const string Tray = "[{\"id\":\"n:1\",\"title\":\"Windows Update\",\"exe\":\"C:\\\\WINDOWS\\\\MoNotificationUx.exe\",\"promoted\":true,\"clickable\":true}," +
        "{\"id\":\"n:2\",\"title\":\"Mantle (live)\",\"exe\":\"C:\\\\x\\\\electron.exe\",\"promoted\":true,\"clickable\":true}," +
        "{\"id\":\"n:3\",\"title\":\"Mantle\",\"exe\":\"C:\\\\Users\\\\u\\\\mantle\\\\node_modules\\\\electron\\\\dist\\\\electron.exe\",\"promoted\":true,\"clickable\":true}," +
        "{\"id\":\"n:4\",\"title\":\"Quartz\",\"exe\":\"C:\\\\Users\\\\u\\\\browser\\\\node_modules\\\\electron\\\\dist\\\\electron.exe\",\"promoted\":true,\"clickable\":true}," +
        "{\"id\":\"n:5\",\"title\":\"Tailscale\",\"exe\":\"tailscale-ipn.exe\",\"promoted\":false,\"clickable\":false,\"reason\":\"Tailscale is in Windows' hidden-icons flyout\"}]";

    static (NotificationArea A, FakePlatform P, List<string> Logs, List<JsonElement> Pushed) Make(bool test, string? fixture = null)
    {
        var p = new FakePlatform();
        var logs = new List<string>();
        var ev = new EventHub(logs.Add);
        var pushed = new List<JsonElement>();
        ev.Subscribe<TrayPayload>(NotificationArea.Event, x => pushed.Add(x.Body));
        var a = new NotificationArea(new NotificationAreaOptions { Platform = p, Events = ev, Clock = HostClock.Inline(), Test = test, Log = logs.Add, Fixture = fixture, OwnExe = @"C:\apps\MantleNative.exe" });
        return (a, p, logs, pushed);
    }

    [Fact]
    public void Mantles_own_icon_is_left_out_and_the_users_browser_stays()
    {
        var l = NotificationArea.ForBar(JsonNode.Parse(Tray), @"C:\apps\MantleNative.exe");
        Assert.Equal(new[] { "n:1", "n:4", "n:5" }, l.Select(x => (string)x!["id"]!));
        var own = JsonNode.Parse("[{\"id\":\"n:9\",\"exe\":\"C:\\\\apps\\\\MantleNative.exe\"}]");
        Assert.Empty(NotificationArea.ForBar(own, @"C:\apps\MantleNative.exe"));
    }

    [Fact]
    public async Task A_test_run_draws_the_fixture_and_a_click_is_a_dry_run_an_unclickable_one_refused()
    {
        var (a, p, logs, pushed) = Make(true, Tray);
        a.Start();
        Assert.Single(pushed);
        Assert.Equal(3, pushed[0].GetProperty("items").GetArrayLength());
        var ok = await a.ClickAsync("n:1", "right");
        Assert.True(ok.Ok);
        Assert.Contains(logs, l => l == "tray: dry run (--test): would right-click the notification-area icon n:1; nothing was sent");
        var no = await a.ClickAsync("n:5", "left");
        Assert.False(no.Ok);
        Assert.Equal("Tailscale is in Windows' hidden-icons flyout", no.Reason);
        Assert.DoesNotContain(logs, l => l.Contains("Tailscale") || l.Contains("Windows Update"));   // no tooltip text in the log
        Assert.False((await a.ClickAsync("n:1", "wheel")).Ok);
        Assert.Empty(p.Calls);
    }

    [Fact]
    public void A_test_run_without_a_fixture_shows_nothing_and_says_why_and_live_reads_the_sidecar()
    {
        var (a, _, logs, pushed) = Make(true);
        a.Start();
        Assert.Equal(0, pushed[0].GetProperty("items").GetArrayLength());
        Assert.Contains(logs, l => l.Contains("MANTLE_TEST_TRAY gives made-up ones"));
        var (b, p, _, pushed2) = Make(false);
        p.Answer("tray", Tray);
        p.SetStatus(PlatformState.Ok, "up");
        b.Start();
        Assert.Equal("ok", pushed2.Last().GetProperty("status").GetString());
        Assert.Equal(3, pushed2.Last().GetProperty("items").GetArrayLength());
        Assert.Contains(p.Calls, x => x.Verb == "tray");
        b.Dispose();
    }

    /// r19 item 5: every read of the notification area says how it went in ShellState's "tray" piece, so the strip's
    /// "tray: not started yet" row goes once the first read works, and a read that fails is listed with its words.
    [Fact]
    public void Each_read_reports_the_tray_piece_healthy_or_with_its_failure()
    {
        var hub = new Mantle.Core.State.ShellStateHub(Mantle.Core.State.ShellState.Initial(Mantle.Core.State.ShellMode.Live, Mantle.Core.State.BarEdge.Bottom));
        var p = new FakePlatform();
        p.Answer("tray", Tray);
        p.SetStatus(PlatformState.Ok, "up");
        var a = new NotificationArea(new NotificationAreaOptions { Platform = p, Events = new EventHub(_ => { }), Clock = HostClock.Inline(), OwnExe = @"C:\apps\MantleNative.exe", State = hub });
        a.Start();
        Assert.Equal(new Mantle.Core.State.TrayPiece(true, "3 notification-area items", false, Mantle.Core.State.ShellState.NotStartedYet), hub.Current.Tray);
        Assert.DoesNotContain(Mantle.Core.State.ShellStateHub.Problems(hub.Current), x => x.Piece == "tray");
        a.Dispose();

        var bad = new FakePlatform();
        bad.Handle("tray", _ => PlatformReply.Fail(PlatformOutcome.Failed, "UI Automation could not find the notification area"));
        bad.SetStatus(PlatformState.Ok, "up");
        var b = new NotificationArea(new NotificationAreaOptions { Platform = bad, Events = new EventHub(_ => { }), Clock = HostClock.Inline(), State = hub });
        b.Start();
        Assert.Contains(new Mantle.Core.State.Problem("tray", "UI Automation could not find the notification area; retrying once a minute"), Mantle.Core.State.ShellStateHub.Problems(hub.Current));
        b.Dispose();
    }

    static (NotificationArea A, FakePlatform P, ManualTime Time, List<JsonElement> Pushed) Live(SessionSignals? session = null)
    {
        var p = new FakePlatform();
        var time = new ManualTime();
        var ev = new EventHub(_ => { });
        var pushed = new List<JsonElement>();
        ev.Subscribe<TrayPayload>(NotificationArea.Event, x => pushed.Add(x.Body));
        return (new NotificationArea(new NotificationAreaOptions { Platform = p, Events = ev, Clock = HostClock.Inline(time), Session = session }), p, time, pushed);
    }

    static int Reads(FakePlatform p) => p.Calls.Count(c => c.Verb == "tray");

    /// A real live start: the features are there about 1.5 s before the helper is, and the strip was empty for the first minute.
    [Fact]
    public void The_first_read_waits_for_the_helper_and_comes_with_it_not_a_minute_later()
    {
        var (a, p, time, pushed) = Live();
        p.Answer("tray", Tray);
        a.Start();
        time.AdvanceMs(1500);
        Assert.Equal(0, Reads(p));
        Assert.DoesNotContain(pushed, x => x.GetProperty("status").GetString() == "unavailable");   // only still starting: not a fault
        p.Start();
        Assert.Equal(1, Reads(p));
        Assert.Equal("ok", pushed.Last().GetProperty("status").GetString());
        Assert.True(pushed.Last().GetProperty("items").GetArrayLength() > 0);
        time.AdvanceMs(NotificationArea.PollMs);
        Assert.Equal(2, Reads(p));                                          // one poll, not two side by side
        time.AdvanceMs(NotificationArea.BackoffMs);
        Assert.Equal(2 + NotificationArea.BackoffMs / NotificationArea.PollMs, Reads(p));
        a.Dispose();
        p.Start();
        time.AdvanceMs(NotificationArea.BackoffMs);
        Assert.Equal(2 + NotificationArea.BackoffMs / NotificationArea.PollMs, Reads(p));
    }

    [Fact]
    public void A_helper_that_never_gets_ready_is_said_after_the_wait()
    {
        var (a, p, time, pushed) = Live();
        a.Start();
        time.AdvanceMs(NotificationArea.BackoffMs);
        Assert.Equal("unavailable", pushed.Last().GetProperty("status").GetString());
        a.Dispose();
    }

    [Fact]
    public void A_read_that_really_fails_waits_a_minute_and_a_helper_that_starts_again_is_read_at_once()
    {
        var (a, p, time, pushed) = Live();
        p.Handle("tray", _ => PlatformReply.Fail(PlatformOutcome.Failed, "UI Automation could not find the notification area"));
        a.Start();
        p.Start();
        Assert.Equal(1, Reads(p));
        time.AdvanceMs(NotificationArea.BackoffMs - 1);
        Assert.Equal(1, Reads(p));                                          // the wait of a real failure stays
        time.AdvanceMs(1);
        Assert.Equal(2, Reads(p));
        p.SetStatus(PlatformState.Down, "the helper ended");
        p.Answer("tray", Tray);
        p.Start();
        Assert.Equal(3, Reads(p));
        Assert.Equal("ok", pushed.Last().GetProperty("status").GetString());
        a.Dispose();
    }

    [Fact]
    public void A_helper_that_starts_again_during_a_read_is_read_after_it_never_beside_it()
    {
        var (a, p, time, pushed) = Live();
        p.Handle("tray", _ => PlatformReply.Fail(PlatformOutcome.Refused, "the helper ended"));
        var release = p.Hold("tray");
        a.Start();
        p.Start();
        Assert.Equal(1, Reads(p));
        p.Answer("tray", Tray);
        p.Start();
        Assert.Equal(1, Reads(p));
        release();
        Assert.True(System.Threading.SpinWait.SpinUntil(() => Reads(p) == 2, 5000));
        Assert.True(System.Threading.SpinWait.SpinUntil(() => pushed.Count > 0 && pushed[^1].GetProperty("status").GetString() == "ok", 5000));
        Assert.DoesNotContain(pushed.ToArray(), x => x.GetProperty("status").GetString() == "unavailable");
        a.Dispose();
    }

    const string Off = "{\"what\":\"display\",\"state\":\"off\",\"initial\":false}", On = "{\"what\":\"display\",\"state\":\"on\",\"initial\":false}";

    [Fact]
    public void Nothing_is_asked_while_locked_and_once_right_at_the_unlock_then_every_5_s()
    {
        var s = new SessionSignals();
        var (a, p, time, pushed) = Live(s);
        p.Answer("tray", Tray);
        a.Start(); p.Start();
        time.AdvanceMs(2 * NotificationArea.PollMs);
        Assert.Equal(3, Reads(p));                                          // in use: every 5 s
        s.Raise(true);
        time.AdvanceMs(3_600_000);
        Assert.Equal(3, Reads(p));
        p.Answer("tray", "[]");
        s.Raise(false);
        Assert.Equal(4, Reads(p));
        Assert.Equal(0, pushed.Last().GetProperty("items").GetArrayLength());   // what went meanwhile is gone at once
        time.AdvanceMs(NotificationArea.PollMs - 1);
        Assert.Equal(4, Reads(p));
        time.AdvanceMs(1);
        Assert.Equal(5, Reads(p));
        a.Dispose();
        s.Raise(true); s.Raise(false);
        Assert.Equal(5, Reads(p));
    }

    [Fact]
    public void Nothing_is_asked_while_the_screen_is_off_and_an_unknown_state_counts_as_in_use()
    {
        var s = new SessionSignals();
        var (a, p, time, _) = Live(s);
        p.Answer("tray", Tray);
        a.Start(); p.Start();
        p.Raise("unfold", Off);
        time.AdvanceMs(600_000);
        Assert.Equal(1, Reads(p));
        p.Raise("unfold", On);
        Assert.Equal(2, Reads(p));
        foreach (var body in new[] { "{\"what\":\"display\",\"state\":\"unknown\"}", "{\"what\":\"display\",\"state\":\"dim\"}", "{\"what\":\"display\"}", "{\"what\":\"lid\",\"open\":false}", "{\"what\":7}" })
            p.Raise("unfold", body);
        time.AdvanceMs(NotificationArea.PollMs);
        Assert.Equal(3, Reads(p));
        // dark, then locked, then unlocked before the screen's own "on" arrives: one ask, at the unlock
        p.Raise("unfold", Off); s.Raise(true);
        time.AdvanceMs(600_000);
        s.Raise(false);
        p.Raise("unfold", On);
        Assert.Equal(4, Reads(p));
        // lit but still locked (the lock screen): nothing
        s.Raise(true); p.Raise("unfold", Off); p.Raise("unfold", On);
        time.AdvanceMs(600_000);
        Assert.Equal(4, Reads(p));
        a.Dispose();
    }

    [Fact]
    public void A_helper_that_starts_again_while_locked_is_asked_at_the_unlock_and_not_before()
    {
        var s = new SessionSignals();
        var (a, p, time, pushed) = Live(s);
        p.Answer("tray", Tray);
        a.Start(); p.Start();
        s.Raise(true);
        p.SetStatus(PlatformState.Down, "the helper ended");
        time.AdvanceMs(600_000);
        p.Start();
        time.AdvanceMs(600_000);
        Assert.Equal(1, Reads(p));
        s.Raise(false);
        Assert.Equal(2, Reads(p));
        Assert.DoesNotContain(pushed, x => x.GetProperty("status").GetString() == "unavailable");
        a.Dispose();
    }

    /// The helper is the one that says when the screen is on: a dead one must not leave the strip dark for good.
    [Fact]
    public void A_helper_that_ends_while_the_screen_is_off_leaves_no_strip_that_is_never_read_again()
    {
        var (a, p, time, pushed) = Live();
        p.Answer("tray", Tray);
        a.Start(); p.Start();
        p.Raise("unfold", Off);
        p.SetStatus(PlatformState.Down, "the helper ended");
        p.Start();
        Assert.Equal(2, Reads(p));
        p.Raise("unfold", Off);
        p.Handle("tray", _ => PlatformReply.Fail(PlatformOutcome.Refused, "the helper ended"));
        p.SetStatus(PlatformState.Down, "the helper ended");
        time.AdvanceMs(NotificationArea.BackoffMs);
        Assert.Equal("unavailable", pushed.Last().GetProperty("status").GetString());   // and one that stays away is said
        a.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_lock_that_comes_during_a_read_lets_it_end_and_asks_nothing_more(bool ok)
    {
        var s = new SessionSignals();
        var (a, p, time, pushed) = Live(s);
        if (ok) p.Answer("tray", Tray); else p.Handle("tray", _ => PlatformReply.Fail(PlatformOutcome.Refused, "the helper ended"));
        var release = p.Hold("tray");
        a.Start(); p.Start();
        Assert.Equal(1, Reads(p));
        s.Raise(true);
        release();
        if (ok) Assert.True(System.Threading.SpinWait.SpinUntil(() => pushed.ToArray().Any(x => x.GetProperty("items").GetArrayLength() == 3), 5000));
        else System.Threading.Thread.Sleep(200);
        time.AdvanceMs(600_000);
        Assert.Equal(1, Reads(p));
        Assert.DoesNotContain(pushed.ToArray(), x => x.GetProperty("status").GetString() == "unavailable");
        p.Answer("tray", Tray);
        s.Raise(false);
        Assert.Equal(2, Reads(p));
        a.Dispose();
    }

    [Fact]
    public async Task Sys_keys_presses_only_three_combos_and_never_in_a_test_run()
    {
        var (a, p, logs, _) = Make(true);
        var no = await a.KeysAsync("alt+f4");
        Assert.Equal("Mantle will not press \"alt+f4\": the bar may only send win+a, win+n, win+d", (string)no["reason"]!);
        Assert.True((bool)(await a.KeysAsync("Win+N"))["dryRun"]!);
        Assert.Contains("sys.keys: dry run (--test): would press win+n; nothing was pressed", logs);
        Assert.Empty(p.Calls);
    }

    static string Sp(string s) => s.Replace(' ', ' ').Replace(' ', ' ');

    static byte[] Px(int n, byte b, byte g, byte r, byte a) => Enumerable.Range(0, n).SelectMany(_ => new[] { b, g, r, a }).ToArray();

    [Fact]
    public void Tone_is_the_alpha_weighted_luminance_with_six_pixels_of_cover()
    {
        Assert.Equal("light", TrayTone.Of(Px(64, 255, 255, 255, 60)));     // faint white dots still read white (Tailscale)
        Assert.Equal("dark", TrayTone.Of(Px(16, 20, 20, 20, 255)));
        Assert.Equal("normal", TrayTone.Of(Px(16, 200, 100, 40, 255)));
        Assert.Equal("normal", TrayTone.Of(Px(5, 255, 255, 255, 255)));     // under 6 px of cover
    }

    [Fact]
    public void The_tone_cache_keeps_48_settled_entries_and_never_drops_one_in_flight()
    {
        var c = new TrayToneCache();
        var got = new List<string>();
        Assert.True(c.Begin("busy", (t, _) => got.Add(t)));
        for (int i = 0; i < 100; i++) { Assert.True(c.Begin("i" + i, (_, _) => { })); c.Settle("i" + i, "normal", null); }
        Assert.True(c.Has("busy"));
        Assert.True(c.Count <= TrayTone.Max + 1);
        Assert.False(c.Begin("busy", (t, _) => got.Add(t + "2")));
        c.Settle("busy", "light", null);
        Assert.Equal(new[] { "light", "light2" }, got);
        Assert.False(c.Begin("busy", (t, _) => got.Add("now " + t)));
        Assert.Equal("now light", got.Last());
    }

    [Fact]
    public void The_strip_signature_moves_only_with_what_is_drawn()
    {
        var a = (JsonArray)JsonNode.Parse(Tray)!;
        string s = TrayTone.Signature(false, a);
        Assert.Equal(s, TrayTone.Signature(false, (JsonArray)JsonNode.Parse(Tray.Replace("tailscale-ipn.exe", "other.exe"))!));   // exe is not drawn
        Assert.NotEqual(s, TrayTone.Signature(true, a));
        Assert.NotEqual(s, TrayTone.Signature(false, (JsonArray)JsonNode.Parse(Tray.Replace("\"Quartz\"", "\"Quartz 2\""))!));
    }

    [Fact]
    public void The_panels_words()
    {
        var c = CultureInfo.GetCultureInfo("en-US");
        var now = new DateTimeOffset(2026, 11, 11, 15, 0, 0, TimeSpan.Zero);
        long At(double minutes) => now.AddMinutes(-minutes).ToUnixTimeMilliseconds();
        Assert.Equal("now", NotificationWords.Ago(At(0.5), now, c));
        Assert.Equal("4 min ago", NotificationWords.Ago(At(4.2), now, c));
        Assert.Equal("5 h ago", NotificationWords.Ago(At(5 * 60 + 59), now, c));
        Assert.Equal("8:30 AM", Sp(NotificationWords.Ago(At(6 * 60 + 30), now, c)));
        Assert.Equal("Yesterday 3:00 PM", Sp(NotificationWords.Ago(At(24 * 60), now, c)));
        Assert.Equal("Nov 9, 3:00 PM", Sp(NotificationWords.Ago(At(48 * 60), now, c)));
        var list = ((JsonArray)JsonNode.Parse("[{\"id\":1,\"aumid\":\"A\",\"app\":\"a\"},{\"id\":2,\"app\":\"B\"},{\"id\":3,\"aumid\":\"a\"}]")!).OfType<JsonObject>();
        var g = NotificationWords.Groups(list);
        Assert.Equal(2, g.Count);
        Assert.Equal(new long[] { 1, 3 }, g[0].Items.Select(t => (long)t["id"]!));
        Assert.Equal("9+", NotificationWords.Badge(12));
        Assert.Equal("Notifications — reading…", NotificationWords.BellTip(null));
        Assert.Equal("Notifications — none", NotificationWords.BellTip(new JsonObject { ["ok"] = true, ["toasts"] = new JsonArray(), ["unread"] = 0 }));
        Assert.Equal("Notifications — 2 (1 new)", NotificationWords.BellTip((JsonObject)JsonNode.Parse("{\"ok\":true,\"unread\":1,\"toasts\":[{},{}]}")!));
        Assert.Equal("Notifications unavailable — off", NotificationWords.BellTip((JsonObject)JsonNode.Parse("{\"ok\":false,\"reason\":\"off\"}")!));
        Assert.Equal("Mantle cannot open this one: why", NotificationWords.CardTip((JsonObject)JsonNode.Parse("{\"opens\":\"none\",\"opensWhy\":\"why\"}")!));
        Assert.Equal("Open — goes where X pointed this notification\nPicture not shown — too big",
            NotificationWords.CardTip((JsonObject)JsonNode.Parse("{\"opens\":\"protocol\",\"app\":\"X\",\"imageNotes\":[\"too big\"]}")!));
        // BAR-844: Tab reaches a card that opens (app, its link, no word: the app); a dead one is skipped
        Assert.True(NotificationWords.TakesKeys((JsonObject)JsonNode.Parse("{\"opens\":\"app\"}")!));
        Assert.True(NotificationWords.TakesKeys((JsonObject)JsonNode.Parse("{\"opens\":\"protocol\"}")!));
        Assert.True(NotificationWords.TakesKeys(new JsonObject()));
        Assert.False(NotificationWords.TakesKeys((JsonObject)JsonNode.Parse("{\"opens\":\"none\",\"opensWhy\":\"why\"}")!));
        Assert.Equal("open", NotificationWords.WinKey("n", false, null, true));
        Assert.Equal("close", NotificationWords.WinKey("n", false, "notifs", true));
        Assert.Equal("none", NotificationWords.WinKey("n", true, "notifs", true));    // a banner click never toggles it shut
        Assert.Equal("windows", NotificationWords.WinKey("n", false, "qs", false));
        Assert.Equal("qs", NotificationWords.WinKey("a", false, null, true));
    }
}
