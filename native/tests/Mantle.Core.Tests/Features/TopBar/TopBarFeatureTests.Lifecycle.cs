using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// Part 9: known games RUNNING (TOP-267..272), the strip races (TOP-251/252), Explorer restarted (TOP-250), session end
/// (TOP-258), the health order (TOP-380), a new sidecar (TOP-381), the stop order (TOP-382) and the window fight's
/// rules (TOP-227..231). The game check reads the fake sidecar's gamemode.scan (nothing drives the watch here, so the
/// follower reads every second on its own, as Electron's does with no game mode).
/// </summary>
public sealed partial class TopBarFeatureTests
{
    static PlatformReply Json(string s) => PlatformReply.Success(JsonDocument.Parse(s).RootElement.Clone());

    /// A listed game open or in front leaves the bar, its strip, its numbers and the edge as they are: only a full screen moves it.
    [Fact]
    public void A_listed_game_open_or_in_front_changes_nothing_on_the_bar() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Tick(r, 7000);
        int calls = r.Platform.Calls.Count(c => c.Verb is "topbar.reserve" or "topbar.release" or "topbar.guard" or "topbar.stats");
        var all = new[] { new GameEntry("cs2.exe", "Counter-Strike 2", true) };
        foreach (var front in new[] { "Counter-Strike 2", null, "Counter-Strike 2" })
        {
            r.Host.GameWatch.Say(new GameNow(true, ["Counter-Strike 2"], front, false, all));
            await Tick(r, 2000);
            Assert.False(f.StepAside);
            Assert.True(Vis(r)[^1].Show);
        }
        Assert.Equal(calls, r.Platform.Calls.Count(c => c.Verb is "topbar.reserve" or "topbar.release" or "topbar.guard" or "topbar.stats"));
        Assert.Equal(0, Calls(r, "gamemode.scan"));   // the bar never looks for games itself
    }, test: false);

    [Fact]
    public void A_bar_the_user_hid_keeps_its_peek_while_a_listed_game_is_in_front_TOP_270() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        r.Host.GameWatch.Say(new GameNow(true, ["Counter-Strike 2"], "Counter-Strike 2", false, [new GameEntry("cs2.exe", "Counter-Strike 2", true)]));
        r.Host.FireChord("Win+Alt+T");
        await Tick(r, 100);
        Assert.True(f.PeekWatching);
    });

    [Fact]
    public void Explorer_restarted_asks_for_the_strip_again_and_a_test_run_only_logs_the_dry_run_TOP_250() => T(async (r, s) =>
    {
        await Up(r, s);
        var a = await r.Bus.CallAsync("topbar.shell", new JsonObject { ["why"] = "Explorer restarted" });
        await Tick(r, 100);
        Assert.True(a.Ok);
        Assert.True(r.Logged("app bar Explorer restarted: dry run (--test): would have reserved 42 px"));
        Assert.Equal(0, Calls(r, "topbar.reserve"));
    });

    [Fact]
    public void Live_Explorer_restarted_reserves_again_and_checks_the_work_area_TOP_250() => T(async (r, s) =>
    {
        await Up(r, s);
        await Tick(r, 7000);
        int reserves = Calls(r, "topbar.reserve");
        await r.Bus.CallAsync("topbar.shell", new JsonObject { ["why"] = "Explorer restarted" });
        await Tick(r, 400);
        Assert.Equal(reserves + 1, Calls(r, "topbar.reserve"));
        Assert.True(r.Logged("app bar Explorer restarted: reserved 42px"));
    }, test: false);

    [Fact]
    public void Explorer_restarted_with_the_bar_switched_off_takes_no_strip_BAR_351() => T(async (r, s) =>
    {
        await Up(r, s);
        await Tick(r, 7000);
        r.Host.SetEnabled("topbar", false, "test");
        await Tick(r, 400);
        int reserves = Calls(r, "topbar.reserve");
        await r.Bus.CallAsync("topbar.shell", new JsonObject { ["why"] = "Explorer restarted" });
        await Tick(r, 400);
        Assert.Equal(reserves, Calls(r, "topbar.reserve"));
    }, test: false);

    [Fact]
    public void Session_end_lets_the_strip_go_at_once_and_nothing_takes_it_again_TOP_258() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        int reserves = Calls(r, "topbar.reserve"), releases = Calls(r, "topbar.release");
        await f.SessionEnd();
        Assert.True(f.Ending);
        Assert.True(r.Logged("Windows is ending the session: the top bar let go of its strip now, so the next start finds none left over"));
        Assert.Equal(releases + 1, Calls(r, "topbar.release"));
        await r.Bus.CallAsync("topbar.display", new JsonObject { ["kind"] = "metrics", ["changed"] = new JsonArray("bounds") });
        await r.Bus.CallAsync("topbar.shell", new JsonObject { ["why"] = "Explorer restarted" });
        await Tick(r, 7000);   // the pending 1.5 s / 6 s re-checks
        Assert.Equal(reserves, Calls(r, "topbar.reserve"));
        int scans = Calls(r, "gamemode.scan");
        await Tick(r, 3000);
        Assert.Equal(scans, Calls(r, "gamemode.scan"));   // the game loop stopped
        await f.SessionEnd();   // once
        Assert.Equal(releases + 1, Calls(r, "topbar.release"));
    }, test: false);

    [Fact]
    public void Health_names_the_window_fight_and_drops_it_while_hidden_TOP_380_230() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        var fine = r.Hub.Piece("topbar").Reason;
        await r.Bus.CallAsync("topbar.drift", new JsonObject { ["stuck"] = true, ["reason"] = "something keeps moving or resizing the top bar's window" });
        Assert.Equal("something keeps moving or resizing the top bar's window", r.Hub.Piece("topbar").Reason);
        await r.Bus.CallAsync("topbar.shown", new JsonObject { ["on"] = false });   // hidden: a fight pauses
        Assert.Equal(fine, r.Hub.Piece("topbar").Reason);
        await r.Bus.CallAsync("topbar.shown", new JsonObject { ["on"] = true });
        Assert.Equal("something keeps moving or resizing the top bar's window", r.Hub.Piece("topbar").Reason);
        await r.Bus.CallAsync("topbar.drift", new JsonObject { ["stuck"] = false });
        Assert.Equal(fine, r.Hub.Piece("topbar").Reason);
        Assert.Null(f.DriftWhy);
    });

    [Fact]
    public void A_new_sidecar_reruns_the_whole_start_TOP_381() => T(async (r, s) =>
    {
        await Up(r, s);
        int watches = r.Platform.Calls.Count(c => c.Verb == "topbar.watch" && c.ArgsJson.Contains("\"on\":true"));
        int pings = Calls(r, "ping"), guards = r.Platform.Calls.Count(c => c.Verb == "topbar.guard" && c.ArgsJson.Contains("\"on\":true"));
        int dry = r.Lines.Count(l => l.Contains("app bar sidecar ready: dry run (--test)", StringComparison.Ordinal));
        r.Platform.SetStatus(PlatformState.Starting, "restarting");
        r.Platform.Retry();   // a new sidecar is ready
        await Tick(r, 400);
        Assert.Equal(pings + 1, Calls(r, "ping"));
        Assert.Equal(watches + 1, r.Platform.Calls.Count(c => c.Verb == "topbar.watch" && c.ArgsJson.Contains("\"on\":true")));
        Assert.Equal(guards + 1, r.Platform.Calls.Count(c => c.Verb == "topbar.guard" && c.ArgsJson.Contains("\"on\":true")));
        Assert.Equal(dry + 1, r.Lines.Count(l => l.Contains("app bar sidecar ready: dry run (--test)", StringComparison.Ordinal)));
        Assert.True(Vis(r)[^1].Show);
    });

    [Fact]
    public void Stop_ends_the_loops_then_turns_the_watch_guard_and_stats_off_and_lets_the_strip_go_TOP_382() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        int before = r.Platform.Calls.Count;
        await f.StopAsync(new FeatureStop("Mantle is putting Windows back", false));
        var after = r.Platform.Calls.Skip(before).Select(c => c.Verb + (c.ArgsJson.Contains("\"on\":false") ? " off" : "")).ToArray();
        Assert.Equal(new[] { "topbar.watch off", "topbar.guard off", "topbar.stats off", "topbar.release" }, after);
        Assert.False(Vis(r)[^1].Show);
        Assert.Equal("Mantle is putting Windows back", Vis(r)[^1].Why);
        int scans = Calls(r, "gamemode.scan");
        await Tick(r, 3000);
        Assert.Equal(scans, Calls(r, "gamemode.scan"));   // the game loop ended
        Assert.False(f.PeekWatching);
    }, test: false);

    [Fact]
    public void An_app_with_only_a_UI_Automation_menu_is_read_once_per_window_and_a_failed_read_keeps_its_reason_TOP_013_016_011() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        int asked = 0;
        r.Platform.Handle("topbar.uia", a =>
        {
            asked++;
            return a.GetProperty("hwnd").GetString() == "21"
                ? Json("{\"ok\":true,\"menu\":{\"source\":\"uia\",\"hwnd\":\"21\",\"items\":[{\"label\":\"File\",\"pos\":0}]}}")
                : Json("{\"ok\":false,\"reason\":\"the menu bar did not answer\"}");
        });
        TopBarFocus Last() => r.Events.Published.Where(p => p.Name == "topbar.focus").Select(p => (TopBarFocus)p.Payload!).Last();
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"21\",\"exe\":\"C:\\\\x\\\\app.exe\",\"uia\":\"try\"}");
        await Tick(r, 100);
        Assert.Equal(1, asked);
        Assert.Contains("\"source\":\"uia\"", Last().MenuJson);
        // away and back: the kept menu, no second read
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"22\",\"exe\":\"C:\\\\x\\\\other.exe\",\"uia\":\"try\"}");
        await Tick(r, 100);
        Assert.Equal(2, asked);
        Assert.Contains("the menu bar did not answer", Last().MenuJson);
        Assert.Contains("\"source\":\"none\"", Last().MenuJson);
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"21\",\"exe\":\"C:\\\\x\\\\app.exe\",\"uia\":\"try\"}");
        await Tick(r, 100);
        Assert.Equal(2, asked);
        Assert.Contains("\"File\"", Last().MenuJson);
        // a Win32 menu, or no "try": never read
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"23\",\"exe\":\"C:\\\\x\\\\n.exe\",\"uia\":\"try\",\"menu\":{\"source\":\"win32\",\"items\":[]}}");
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"24\",\"exe\":\"C:\\\\x\\\\m.exe\",\"uia\":\"not needed\"}");
        // TOP-011: Mantle's own window keeps the last app
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"25\",\"exe\":\"C:\\\\x\\\\Mantle.exe\",\"self\":true,\"uia\":\"try\"}");
        await Tick(r, 100);
        Assert.Equal(2, asked);
        Assert.Equal(2, f.UiaKept);
        Assert.Contains("\"hwnd\":\"24\"", Last().Json);
    });

    [Fact]
    public void An_open_menu_grows_the_window_to_its_full_height_and_closing_with_refocus_gives_the_app_its_keyboard_back_live_only_TOP_224_225() => T(async (r, s) =>
    {
        await Up(r, s);
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"31\",\"exe\":\"C:\\\\x\\\\notepad.exe\",\"desc\":\"Notepad\"}");
        await Tick(r, 100);
        TopBarPlace Place() => r.Events.Published.Where(p => p.Name == "topbar.place").Select(p => (TopBarPlace)p.Payload!).Last();
        var a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = true, ["height"] = 500.2 });
        Assert.Equal(501, a.Result.GetProperty("height").GetInt32());
        Assert.Equal(new TopBarPlace(501, "a menu opened"), Place());
        a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = true, ["height"] = 5000 });
        Assert.Equal(864, a.Result.GetProperty("height").GetInt32());   // the display's height (1296 px at 150 %), never the window's own
        a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = true, ["height"] = 3 });
        Assert.Equal(28, a.Result.GetProperty("height").GetInt32());
        r.Platform.Answer("focus", "{\"ok\":true}");
        a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = false, ["refocus"] = true });
        Assert.Equal(28, a.Result.GetProperty("height").GetInt32());
        Assert.True(a.Result.GetProperty("refocused").GetBoolean());
        Assert.Contains(r.Platform.Calls, c => c.Verb == "focus" && c.ArgsJson.Contains("\"31\""));
        r.Platform.Handle("focus", _ => PlatformReply.Fail(PlatformOutcome.Failed, "access denied"));
        a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = false, ["refocus"] = true });
        Assert.False(a.Result.GetProperty("ok").GetBoolean());
        Assert.Equal("the app could not be given the keyboard back: access denied", a.Result.GetProperty("reason").GetString());
        int focus = Calls(r, "focus");
        a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = false, ["refocus"] = false });
        Assert.False(a.Result.GetProperty("refocused").GetBoolean());
        Assert.Equal(focus, Calls(r, "focus"));
    }, test: false);

    [Fact]
    public void A_test_run_never_hands_the_keyboard_to_another_app_on_close_TOP_225() => T(async (r, s) =>
    {
        await Up(r, s);
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"31\",\"exe\":\"C:\\\\x\\\\notepad.exe\",\"desc\":\"Notepad\"}");
        await Tick(r, 100);
        r.Platform.Answer("focus", "{\"ok\":true}");
        var a = await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = false, ["refocus"] = true });
        Assert.False(a.Result.GetProperty("refocused").GetBoolean());
        Assert.Equal(0, Calls(r, "focus"));
    });

    // ------------------------------------------------------------------ the window fight's rules (pure)
    [Fact]
    public void Drift_three_free_put_backs_then_a_backoff_that_never_gives_up_and_one_line_when_it_stays_TOP_227_228_229_230_231()
    {
        Assert.Null(TopBarDrift.Off(0, 0, 2304, 57, 0, 0, 2304, 1.5));   // the height is not compared
        var off = TopBarDrift.Off(0, 42, 2304, 42, 0, 0, 2304, 1.5);
        Assert.Equal("0,42 2304x42 px on a 2304 px wide display at 150 %", off);
        DriftState? d = null;
        for (int i = 1; i <= 3; i++)
        {
            var st = TopBarDrift.Step(d, off, "0,0 2304 wide", 1000 + i, false);
            Assert.True(st.Fix); Assert.Equal(0, st.RetryMs);
            Assert.Equal($"the window drifted to {off}; put back to 0,0 2304 wide", st.Log);
            d = st.D;
        }
        var s4 = TopBarDrift.Step(d, off, "0,0 2304 wide", 1004, false);
        Assert.True(s4.Fix); Assert.Equal(1000, s4.RetryMs); Assert.True(s4.D!.Stuck);
        Assert.Equal($"the window keeps leaving its place ({off}) after 3 put-backs in 10 s; put back to 0,0 2304 wide again, then checked after 1, 2, 4, 8, 16, 30 s until it stays", s4.Log);
        d = s4.D;
        // a move in between waits for the queued re-check
        var mid = TopBarDrift.Step(d, "0,9 2304x42 px", "0,0 2304 wide", 1100, false);
        Assert.False(mid.Fix); Assert.Equal(0, mid.RetryMs); Assert.Null(mid.Log); Assert.Equal("0,9 2304x42 px", mid.D!.Last);
        int[] want = { 2000, 4000, 8000, 16000, 30000, 30000, 30000 };
        long now = 2004;
        foreach (var ms in want)
        {
            var st = TopBarDrift.Step(d, off, "0,0 2304 wide", now, true);
            Assert.True(st.Fix); Assert.Equal(ms, st.RetryMs);
            if (ms != d!.RetryMs) Assert.Equal($"the window was out of place again ({off}); put back to 0,0 2304 wide (put-back {d.Fixes + 1}), next check in {ms / 1000} s", st.Log);
            else Assert.Null(st.Log);   // the 30 s cap: health carries it, no line every 30 s
            d = st.D; now += ms;
        }
        Assert.Equal(11, d!.Fixes);
        var why = TopBarDrift.Reason(d, true, _ => "10:20:30");
        Assert.Equal($"something keeps moving or resizing the top bar's window (last seen at {off}); Mantle put it back 11 times since 10:20:30 and tries again every 30 s until it stays", why);
        Assert.Null(TopBarDrift.Reason(d, false, _ => "x"));   // hidden: no health state
        var done = TopBarDrift.Step(d, null, "0,0 2304 wide", now, true);
        Assert.True(done.Settled); Assert.Null(done.D); Assert.False(done.Fix);
        Assert.Equal($"the window is back in place and stayed there, after 11 put-backs in {Math.Round((now - 1001) / 1000.0, MidpointRounding.AwayFromZero)} s", done.Log);
        // the count resets after 10 s
        var a = TopBarDrift.Step(null, off, "t", 0, false).D;
        a = TopBarDrift.Step(a, off, "t", 1, false).D;
        a = TopBarDrift.Step(a, off, "t", 2, false).D;
        var late = TopBarDrift.Step(a, off, "t", 10_003, false);
        Assert.Equal(0, late.RetryMs); Assert.Equal(1, late.D!.N);
    }
}
