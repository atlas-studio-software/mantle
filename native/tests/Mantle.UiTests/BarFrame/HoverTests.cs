using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// The bar frame from outside (Surfaces/Bar/Frame): the hover mode a live run uses (MANTLE_TEST_HOVER=1 asks a
/// test run for it), the fullscreen block, the dock mode, and what the bar + its glass cost at rest.
[TestClass]
public sealed partial class HoverTests
{
    [TestCleanup]
    public void Cleanup() { FrameProbe.CursorAway(); Host.KillAll(); }

    static (BarApp App, IntPtr Hwnd, string Dir) Hover(string tag, string theme = "light", IDictionary<string, string>? env = null, params string[] extra)
    {
        FrameProbe.CursorAway();
        string dir = FrameProbe.NewDir(tag);
        var e = new Dictionary<string, string> { ["MANTLE_TEST_HOVER"] = "1" };
        if (env != null) foreach (var kv in env) e[kv.Key] = kv.Value;
        var app = BarApp.Launch("frame-" + tag, theme, wait: false, env: e, extra: new[] { "--bench-out=" + dir }.Concat(extra));
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: at rest", 20000), "the hover bar never said it was hidden at rest. Log:\n" + Tail(dir));
        Host.Started(() => FrameProbe.Log(dir));
        IntPtr h = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        Assert.AreNotEqual(IntPtr.Zero, h, "no \"Mantle bar\" window, hidden or not");
        return (app, h, dir);
    }

    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 25))); }

    /// WIN-019, BAR-024: a pop-up is part of the bar while it is open: the bar stays up under it with the cursor far away,
    /// and only when it has closed does the bar go down.
    [TestMethod]
    public void An_open_pop_up_holds_the_bar_up_and_goes_with_it()
    {
        var (app, h, dir) = Hover("popholds", extra: new[] { "--test-popwatch-away" });
        using var _ = app;
        using var fx = new Host.Fixture("Mantle hold fixture", 300, 150);
        using var guard = new ForegroundGuard("hover-popholds", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the fixture could not take the foreground");
        BarOverGame(guard, h, dir);
        Press(guard, h, "bar.more", dir);
        IntPtr more = Opened(app, guard, "Mantle pop-up: More", dir);
        FrameProbe.CursorAway();
        Assert.IsFalse(Host.Until(() => !Win32.IsWindowVisible(h) || !FrameProbe.Showing(more), 1500), "the bar or its pop-up went away while the pop-up was open. Log:\n" + Tail(dir));
        FrameProbe.Tap(0x1B /* Esc */);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(more), 2000), "Esc did not close the pop-up. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 2000), "the bar stayed up after its pop-up closed. Log:\n" + Tail(dir));
    }

    /// BAR-009, BAR-010, BAR-026, BAR-095, BAR-097, BAR-017/020 (the window side of the motion), BAR-025/417 (clock gear).
    [TestMethod]
    public void Hover_bar_hides_at_rest_reveals_at_the_edge_stays_on_the_pill_and_hides_when_left()
    {
        var (app, h, dir) = Hover("reveal");
        using var _ = app;
        Assert.IsFalse(Win32.IsWindowVisible(h), "hidden at rest, but the window is visible");
        // above the hidden pill's place, not the band: never a reveal (BAR-010)
        FrameProbe.SetCursorPos(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 40);
        Thread.Sleep(700);
        Assert.IsFalse(Win32.IsWindowVisible(h), "the cursor over the hidden pill's place revealed the bar; only the edge band may");
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 1500), "the cursor on the bottom edge did not reveal the bar within 1.5 s. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar revealed (the cursor reached the bottom edge)", 2000), "no reveal line");
        // on the pill: it stays up (the rest band)
        FrameNativeRect(h, out var r);
        FrameProbe.SetCursorPos((r.Left + r.Right) / 2, r.Bottom - (int)Math.Round(12 * Win32.GetDpiForWindow(h) / 96.0) - 10);
        Thread.Sleep(1200);
        Assert.IsTrue(Win32.IsWindowVisible(h), "the bar hid with the cursor resting on the pill");
        Host.Screenshot("frame-hover-revealed");
        // away: hidden after the grace + the exit (BAR-097, BAR-020)
        FrameProbe.CursorAway();
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 2000), "the bar did not hide within 2 s of the cursor leaving. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: window hidden, nothing renders", 1000), "no hidden line");
        string log = FrameProbe.Log(dir);
        StringAssert.Contains(log, "bar hiding: the cursor has been away from the bar for 180 ms");
        // lane r13-bar-islands: the islands frost each island from the shared still; the pill's live capture never runs
        // (its "glass: light: live" and "glass: stopped" lines belong to the MANTLE_TEST_GLASS=electron face, measured in
        // Bar_and_glass_idle_cpu_hidden_at_rest_and_shown)
        StringAssert.Contains(log, IslandsNoCapture);
        Assert.IsFalse(log.Contains(LiveLight, StringComparison.Ordinal), "the islands look started the pill's live glass capture");
        // a second reveal works too (re-reads the geometry each time)
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 1500), "the second reveal did not happen");
        Assert.IsTrue(FrameProbe.LogHas(dir, "reveal 2", 1000), "no second reveal line");
    }

    /// BAR-032: Windows' "Animation effects" switched while the bar runs: the very next reveal fades only, and the one after
    /// the switch back rises again from under the screen's edge. No restart.
    [TestMethod]
    public void Switching_Windows_animation_effects_changes_the_bars_very_next_reveal()
    {
        BarApp app; IntPtr h; string dir;
        using (new WindowsAnimations(true)) {
            (app, h, dir) = Hover("motion");
            Reveal(1, "full motion");
            using (new WindowsAnimations(false)) Reveal(2, "fades only");
            Reveal(3, "full motion");
        }
        app.Dispose();

        void Reveal(int n, string motion)
        {
            FrameProbe.CursorToEdge();
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 2000), $"reveal {n} did not happen. Log:\n" + Tail(dir));
            Assert.IsTrue(FrameProbe.LogHas(dir, $"reveal {n}, {motion}", 2000), $"reveal {n} was not \"{motion}\". Log:\n" + Tail(dir));
            FrameProbe.CursorAway();
            Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 2500), $"the bar did not hide after reveal {n}. Log:\n" + Tail(dir));
        }
    }

    static void FrameNativeRect(IntPtr h, out Win32.RECT r) => FrameProbe.GetWindowRect(h, out r);

    /// The app's lines for the bar's glass: the islands look (no capture) and the electron face's live light glass.
    const string IslandsNoCapture = "bar glass: the islands look: each island is frosted from the shared still, no live capture of the screen behind the bar";
    const string LiveLight = "glass: light: live, 4 pictures a second while up";

    /// BAR-091: a fullscreen window in front that is not a game (a video, a slideshow) keeps the bar down; a maximised one does not.
    [TestMethod]
    public void Fullscreen_window_in_front_keeps_the_hover_bar_down()
    {
        var (app, h, dir) = Hover("fullscreen");
        using var _ = app;
        using var fx = new Host.Fixture("Mantle fullscreen fixture", 200, 200);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        // lane flake-explain (step 2): a foreign window in front ends the case Inconclusive, naming it
        using var guard = new ForegroundGuard("hover-fullscreen", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the fullscreen fixture could not take the foreground");
        Thread.Sleep(300);
        FrameProbe.CursorToEdge();
        Thread.Sleep(1200);
        guard.Require(!Win32.IsWindowVisible(h), "the bar revealed over a fullscreen window. Log:\n" + Tail(dir));
        guard.Require(FrameProbe.LogHas(dir, "is fullscreen in front, so the bar stays hidden", 1000), "no blocked line. Log:\n" + Tail(dir));
        Host.Screenshot("frame-fullscreen-blocked");
    }

    /// BAR-091: a borderless window that Windows calls maximised (a browser's F11, a video) still blocks; the same
    /// window with a frame is an ordinary maximised one, and the edge reveals the bar over it.
    [TestMethod]
    public void A_maximised_window_blocks_the_bar_only_when_it_has_no_frame()
    {
        var (app, h, dir) = Hover("zoomed");
        using var _ = app;
        using var fx = new Host.Fixture("Mantle zoomed fixture", 200, 200);
        FrameProbe.Maximise(fx.Hwnd, frame: false);
        Assert.IsTrue(FrameProbe.IsZoomed(fx.Hwnd), "the fixture is not maximised");
        Assert.IsTrue(ZOrder.Foreground(fx.Hwnd), "the maximised fixture could not take the foreground");
        Thread.Sleep(300);
        FrameProbe.CursorToEdge();
        Thread.Sleep(1200);
        Assert.IsFalse(Win32.IsWindowVisible(h), "the bar revealed over a borderless maximised window. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar reveal check: ", 1000), "nothing says why the bar stayed down. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
        FrameProbe.Maximise(fx.Hwnd, frame: true);
        Assert.IsTrue(ZOrder.Foreground(fx.Hwnd), "the framed fixture could not take the foreground");
        Thread.Sleep(700);   // the answer about the window in front is kept for 600 ms
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 2000), "an ordinary maximised window kept the bar down. Log:\n" + Tail(dir));
    }

    // ---- the bottom bar while a game runs (the user, 2026-11-16, native only). The fixture stands for the game: a test run's
    // game mode counts it as one (Listed). A game rests nothing in Mantle; the panel tests ask for a rest themselves (GameOn).
    const string GameOn = "--test-rest=on:Mantle.UiFixture runs", GameOff = "--test-rest=off:Mantle.UiFixture exited";
    const string Rested = "mantle: test-rest on: ok: ", Woke = "mantle: test-rest off: ok: ";
    const string OverGame = "bar revealed (the cursor reached the bottom edge (Mantle.UiFixture.exe is a game, so the edge brings the bar up over it))";

    /// The environment of a run whose game list has the fixture on it.
    static Dictionary<string, string> Listed(IDictionary<string, string>? more = null)
    {
        var e = more == null ? new Dictionary<string, string>() : new Dictionary<string, string>(more);
        e["MANTLE_GAMEMODE_TEST_GAME"] = "Mantle.UiFixture.exe";
        return e;
    }

    /// A pointer Windows does not draw keeps the bar down over a game, so a machine that never draws one proves nothing here.
    static void NeedPointer()
    {
        if (!Host.Until(FrameProbe.PointerShown, 2000)) Assert.Inconclusive("Windows draws no pointer on this machine, and a hidden pointer keeps the bar down over a game");
    }

    /// A key pressed now reaches the game, and the game is still the window in front.
    static void GameHasTheKeys(ForegroundGuard guard, Host.Fixture fx, ushort vk, string when)
    {
        guard.Require(Win32.GetForegroundWindow() == fx.Hwnd, when + ": the game is not the window in front any more");
        int before = fx.Keys.Count(k => k == vk);
        Assert.AreEqual(2u, FrameProbe.Tap(vk), when + ": Windows did not take the test's key");
        guard.Require(Host.Until(() => fx.Keys.Count(k => k == vk) > before, 2000), when + ": the key did not reach the game");
    }

    /// Read off the window's handle: these runs start with no window to wait for, so <see cref="BarApp.Window"/> is never set.
    static void ClockIsRight(IntPtr h)
    {
        string[] Now() => new[] { DateTime.Now.AddSeconds(-2), DateTime.Now }.SelectMany(t => new[] { t.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture), t.ToString("H:mm", System.Globalization.CultureInfo.InvariantCulture) }).ToArray();
        var t = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("bar.clock.time")), 5000);
        Assert.IsNotNull(t, "no bar.clock.time on the bar");
        string shown = "";
        Assert.IsTrue(Host.Until(() => Now().Contains(shown = t!.Properties.Name.ValueOrDefault ?? "", StringComparer.OrdinalIgnoreCase), 1500), $"the bar's clock says '{shown}' at {DateTime.Now:HH:mm:ss}");
    }

    /// BAR-091, 092, 094, 725, 726, 804: a full-screen game. The edge brings the bar up over it, the game keeps the front and the
    /// keys all along, the clock is right although it only looks once a minute while the bar is down, and the bar goes down by
    /// its own rules. The wait is over a minute so that a clock left standing would be wrong.
    [TestMethod]
    public void The_edge_brings_the_bar_up_over_a_full_screen_game_and_the_game_keeps_the_keys()
    {
        var (app, h, dir) = Hover("game", env: Listed());
        using var _ = app;
        using var fx = new Host.Fixture("Mantle game fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        using var guard = new ForegroundGuard("hover-game", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen game fixture could not take the foreground");
        GameHasTheKeys(guard, fx, 0x4A, "before the reveal");
        Thread.Sleep(62000);
        Assert.IsFalse(Win32.IsWindowVisible(h), "the bar is up although the cursor never went near the edge");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 2);
        NeedPointer();
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 1);
        guard.Require(Host.Until(() => Win32.IsWindowVisible(h), 2000), "the edge did not bring the bar up over the game. Log:\n" + Tail(dir));
        guard.Require(FrameProbe.LogHas(dir, OverGame, 2000), "no line says why the bar came up over the game. Log:\n" + Tail(dir));
        FrameProbe.GetWindowRect(h, out var r);
        int px = (r.Left + r.Right) / 2, py = r.Bottom - (int)Math.Round(12 * Win32.GetDpiForWindow(h) / 96.0) - 10;
        FrameProbe.MoveTo(px, py);
        Thread.Sleep(1200);
        guard.Require(Win32.IsWindowVisible(h), "the bar hid with the cursor resting on the pill. Log:\n" + Tail(dir));
        guard.Require(FrameProbe.TopAt(px, py) == h, "the bar is up but the game covers it");
        GameHasTheKeys(guard, fx, 0x4B, "with the bar up");
        ClockIsRight(h);
        Host.Screenshot("frame-game-revealed");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 2000), "the bar did not hide within 2 s of the cursor leaving. Log:\n" + Tail(dir));
        GameHasTheKeys(guard, fx, 0x4C, "after the hide");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 1);
        guard.Require(Host.Until(() => Win32.IsWindowVisible(h), 2000), "the edge did not bring the bar up a second time. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 2000), "the bar did not hide a second time. Log:\n" + Tail(dir));
    }

    /// BAR-092: the same game in a window.
    [TestMethod]
    public void The_edge_brings_the_bar_up_over_a_game_in_a_window()
    {
        var (app, h, dir) = Hover("gamewin", env: Listed());
        using var _ = app;
        using var fx = new Host.Fixture("Mantle windowed game fixture", 200, 200, Host.Fixture.Native);
        using var guard = new ForegroundGuard("hover-gamewin", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the windowed game fixture could not take the foreground");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 2);
        NeedPointer();
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 1);
        guard.Require(Host.Until(() => Win32.IsWindowVisible(h), 2000), "the edge did not bring the bar up over the game's window. Log:\n" + Tail(dir));
        guard.Require(FrameProbe.LogHas(dir, OverGame, 2000), "no line says why the bar came up over the game. Log:\n" + Tail(dir));
        GameHasTheKeys(guard, fx, 0x4B, "with the bar up");
        FrameProbe.CursorAway();
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 2000), "the bar did not hide within 2 s of the cursor leaving. Log:\n" + Tail(dir));
    }

    /// BAR-091: a full-screen window that is not the game (a video) keeps the bar down during a rest for a game, too.
    [TestMethod]
    public void A_full_screen_video_keeps_the_bar_down_while_a_game_runs_behind_it()
    {
        var (app, h, dir) = Hover("video");
        using var _ = app;
        using var fx = new Host.Fixture("Mantle video fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        SecondStart("frame-video", "--test-rest=on:uitest-game runs");
        Assert.IsTrue(FrameProbe.LogHas(dir, Rested, 10000), "the rest did not answer. Log:\n" + Tail(dir));
        using var guard = new ForegroundGuard("hover-video", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen video fixture could not take the foreground");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 1);
        Thread.Sleep(1500);
        guard.Require(!Win32.IsWindowVisible(h), "the bar came up over a full-screen video. Log:\n" + Tail(dir));
        guard.Require(FrameProbe.LogHas(dir, "Mantle.UiFixture.exe is fullscreen in front, so the bar stays hidden (it is not a known game)", 1000), "no line says why the bar stayed down. Log:\n" + Tail(dir));
    }

    /// BAR-094: a game that hides the pointer (it steers with the mouse) never gets the bar; its menu, with a pointer, does.
    [TestMethod]
    public void A_hidden_pointer_on_the_edge_keeps_the_bar_down_over_a_game()
    {
        var (app, h, dir) = Hover("pointer", env: Listed());
        using var _ = app;
        using var fx = new Host.Fixture("Mantle pointer fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        using var guard = new ForegroundGuard("hover-pointer", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen game fixture could not take the foreground");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 2);
        NeedPointer();
        GameHasTheKeys(guard, fx, 0x76 /* F7: hide */, "hiding the pointer");
        guard.Require(Host.Until(() => !FrameProbe.PointerShown(), 2000), "the fixture did not hide the pointer");
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 1);
        Thread.Sleep(1500);
        guard.Require(!Win32.IsWindowVisible(h), "the bar came up although the pointer is hidden. Log:\n" + Tail(dir));
        const string said = "the pointer is hidden, as games do while you play, so the edge does nothing";
        guard.Require(FrameProbe.LogHas(dir, said, 1000), "no line says why the bar stayed down. Log:\n" + Tail(dir));
        Assert.AreEqual(1, FrameProbe.Count(dir, said), "the refusal is logged on every beat, not once. Log:\n" + Tail(dir));
        GameHasTheKeys(guard, fx, 0x77 /* F8: show */, "showing the pointer");
        guard.Require(Host.Until(() => Win32.IsWindowVisible(h), 2000), "the bar did not come up once the pointer was back on the edge. Log:\n" + Tail(dir));
    }

    /// BAR-094's price: a full-screen game in front, the bar down, the cursor away from the edge, 60 s. The poll thread alone,
    /// by CPU cycles; and nothing of the hover poll wakes the UI thread (the app's own idle probe).
    /// The limit is 0.05 % of one core, a twentieth of what the whole hidden bar may cost.
    [TestMethod]
    public void The_edge_costs_next_to_nothing_while_a_game_runs()
    {
        const int Ms = 60000;
        // the probe counts from 12 s after the first hide, by when the game is in front; both windows overlap for most of the minute
        var (app, h, dir) = Hover("restcpu", env: Listed(new Dictionary<string, string> { ["MANTLE_TEST_IDLE_PROBE"] = $"12000,{Ms}" }));
        using var _ = app;
        using var fx = new Host.Fixture("Mantle resting game fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        FrameProbe.CursorAway();
        Assert.IsTrue(FrameProbe.LogHas(dir, "idle probe: counting for", 15000), "the idle probe did not start. Log:\n" + Tail(dir));
        var cpu = FrameProbe.CpuThreads(app.Proc, Ms);
        Assert.IsTrue(FrameProbe.LogHas(dir, "idle probe: done", 15000), "the idle probe did not finish. Log:\n" + Tail(dir));
        var poll = cpu.Threads.Rows.SingleOrDefault(t => t.Name == "bar hover poll");
        Assert.IsNotNull(poll, "no thread named \"bar hover poll\":\n" + cpu.Threads.Table());
        double pct = 100 * poll.CycleMs / cpu.Threads.WallMs;
        var inside = FrameProbe.Log(dir).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains("idle probe:", StringComparison.Ordinal)).ToList();
        string line = System.FormattableString.Invariant($"REST-POLL: the poll thread {pct:0.0000} % of one core by cycles ({poll.CycleMs:0.00} ms in {cpu.Threads.WallMs / 1000:0.0} s, {poll.Switches} wakeups, {poll.TickMs:0.0} ms charged in clock ticks); the whole app {cpu.Threads.CyclePct:0.000} %");
        Console.WriteLine(line);
        File.WriteAllText(Path.Combine(Host.OutDir, "rest-poll-cpu.txt"), line + "\n\n" + cpu.Threads.Table() + "\n\n" + string.Join("\n", inside) + "\n");
        Assert.IsFalse(Win32.IsWindowVisible(h), "the bar is up during the measurement");
        Assert.IsFalse(inside.Any(l => l.Contains("ui post (hover poll)", StringComparison.Ordinal)), "the hover poll woke the UI thread:\n" + string.Join("\n", inside));
        int ticks = inside.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"(\d+) x .*ui timer \(bar clock\)")).Where(m => m.Success).Sum(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsTrue(ticks <= 2, $"the hidden bar's clock ticked {ticks} times in a minute, not once:\n" + string.Join("\n", inside));
        Assert.IsTrue(pct < 0.05, "the resting poll costs 0.05 % of a core or more:\n" + line + "\n" + cpu.Threads.Table());
    }

    static void SecondStart(string profile, string arg)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", "--user-data=" + Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile), arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = System.Diagnostics.Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit");
    }

    /// BAR-106 in a test run: the bar sits flush on its dock slot, always up; a test reserves nothing in Windows.
    [TestMethod]
    public void Dock_bar_sits_on_its_slot_and_a_test_run_reserves_nothing()
    {
        var before = FrameProbe.WorkArea();
        string dir = FrameProbe.NewDir("dock");
        using var app = BarApp.Launch("frame-dock", extra: new[] { "--dock", "--bench-out=" + dir });
        Assert.IsTrue(FrameProbe.LogHas(dir, "dock (start):", 10000), "no dock line. Log:\n" + Tail(dir));
        var pill = app.Find("bar.pill").BoundingRectangle;
        double s = Win32.GetDpiForWindow(app.Hwnd) / 96.0;
        Assert.AreEqual(FrameProbe.ScreenH, pill.Bottom, 1.0 + s, $"the docked pill should end at the screen's bottom edge; pill {pill}");
        Assert.AreEqual(Math.Round(44 * s), pill.Height, 1.0, "the docked pill (the islands' band) is not 44 DIP tall");
        var after = FrameProbe.WorkArea();
        Assert.AreEqual(before.Bottom, after.Bottom, $"a test run changed the work area ({before.Bottom} -> {after.Bottom}); it must reserve nothing");
        StringAssert.Contains(FrameProbe.Log(dir), "nothing reserved", "the dock line does not say why nothing was reserved");
        Thread.Sleep(1500);
        Assert.IsTrue(Win32.IsWindowVisible(app.Hwnd), "the docked bar hid");
        Host.Screenshot("frame-dock");
    }

    /// The promise: idle CPU near zero. One run per theme in the islands look (each island frosted from the shared still:
    /// no live capture runs, hidden or shown), and one in the MANTLE_TEST_GLASS=electron face's light theme, whose pill
    /// refreshes its glass 4 times a second while up and logs its stop on hide: the bar + its glass hidden at rest, then
    /// shown and idle (cursor resting on the pill).
    /// Hidden at rest is judged over 45 s by the CPU cycles the process used (QueryThreadCycleTime, exact), as % of one
    /// core. The CPU time Windows charges (Process.TotalProcessorTime) moves in whole 15.6 ms clock ticks and lands on
    /// whichever thread runs at the tick: over the same 45 s it read 0.139 to 1.423 % while the cycles read 0.38 to 0.65 %
    /// (lane r7-idle runs), so it is reported, not judged. The limit is unchanged (1 % of one core). Each window is also
    /// read thread by thread (cycles, wakeups, name, start module) into idle-threads.txt, with what the app's own idle
    /// probe counted inside (MANTLE_TEST_IDLE_PROBE), and a failure prints them.
    [TestMethod]
    public void Bar_and_glass_idle_cpu_hidden_at_rest_and_shown()
    {
        const int HiddenMs = 45000;
        var lines = new List<string>();
        var tables = new List<string>();
        var worst = new Dictionary<string, double>();
        foreach (var (theme, electron) in new[] { ("light", false), ("dark", false), ("light", true) })
        {
            string run = electron ? "electron " + theme : theme;
            // the app's own idle probe counts the same window from inside (UI-thread messages, timers, sidecar lines)
            var env = new Dictionary<string, string>
            {
                ["MANTLE_TEST_IDLE_PROBE"] = $"3000,{HiddenMs}",
                // The self-contained build recompiles its busy methods in the background for the first minutes of a run (tiered
                // compilation): 802 of the 1,028 cycle-ms in run f918e3 were that one thread. The build that ships is compiled
                // ahead of time and has no such thread, so it is off here and what is left is Mantle's own work.
                ["DOTNET_TieredCompilation"] = "0",
            };
            if (electron) env["MANTLE_TEST_GLASS"] = "electron";
            var (app, h, dir) = Hover("cpu-" + (electron ? "electron-" : "") + theme, theme, env);
            using var _ = app;
            int logFrom = FrameProbe.Log(dir).Length;   // from the first hide: the probe arms there and starts 3 s later
            Thread.Sleep(3000);
            var hidden = FrameProbe.CpuThreads(app.Proc, HiddenMs);
            FrameProbe.LogHas(dir, "idle probe: done", 5000);
            var during = FrameProbe.Log(dir)[Math.Min(logFrom, FrameProbe.Log(dir).Length)..].Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
            string inside = string.Join("\n", during.Where(l => l.Contains("idle probe:", StringComparison.Ordinal)).Select(l => "  " + l).Take(60));
            string logged = string.Join("\n", during.Where(l => !l.Contains("idle probe:", StringComparison.Ordinal)).Select(l => "  " + l).Take(30));
            FrameProbe.CursorToEdge();
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 1500), "no reveal for the shown measurement");
            FrameProbe.GetWindowRect(h, out var r);
            FrameProbe.SetCursorPos((r.Left + r.Right) / 2, r.Bottom - (int)Math.Round(12 * Win32.GetDpiForWindow(h) / 96.0) - 10);
            Thread.Sleep(2000);
            var shown = FrameProbe.CpuThreads(app.Proc, 15000);
            bool stillUp = Win32.IsWindowVisible(h);
            FrameProbe.CursorAway();
            Host.Until(() => !Win32.IsWindowVisible(h), 2000);
            Thread.Sleep(500);
            int pics = FrameProbe.Count(dir, "glass: stopped"), live = FrameProbe.Count(dir, LiveLight), still = FrameProbe.Count(dir, IslandsNoCapture);
            var after = FrameProbe.Cpu(app.Proc, 5000);
            string line = $"IDLE-CPU {run}: hidden at rest {hidden.Threads.CyclePct} % of one core by cycles over {HiddenMs / 1000} s ({hidden.App} % charged in clock ticks, {hidden.Threads.Switches} wakeups; dwm {hidden.Dwm} %), shown idle {shown.App} % ({shown.Threads.CyclePct} % by cycles; dwm {shown.Dwm} %), hidden again {after.App} %; bar stayed up {stillUp}; glass stops logged {pics}, live starts {live}, islands no-capture lines {still}";
            lines.Add(line); Console.WriteLine(line);
            tables.Add($"{run}, hidden at rest:\n{hidden.Threads.Table()}\n  what the app counted inside (its idle probe):\n{(inside.Length > 0 ? inside : "  (no idle probe lines)")}\n  what the app logged meanwhile:\n{(logged.Length > 0 ? logged : "  (nothing)")}");
            tables.Add($"{run}, shown idle:\n{shown.Threads.Table()}");
            worst["hidden " + run] = hidden.Threads.CyclePct; worst["shown " + run] = shown.App;
            Assert.IsTrue(stillUp, "the bar hid during the shown measurement: " + line);
            if (electron) {
                Assert.IsTrue(live >= 1, "the electron face's light glass never went live while up: " + line);
                Assert.IsTrue(pics >= 1, "light glass never logged its stop on hide: " + line);
            } else {
                Assert.AreEqual(1, still, "the islands look did not say once that it runs no live capture: " + line);
                Assert.IsTrue(live == 0 && pics == 0, "the islands look ran the pill's live glass capture: " + line);
            }
            // the top bar's top-row hints listener (lane native-r8-topbar): listening, and it never woke in this window
            Assert.IsTrue(FrameProbe.Count(dir, "top-row hints: listening on") == 1, "the top-row hints listener did not start once: " + line);
            Assert.AreEqual(0, FrameProbe.Count(dir, "hints: listener woke"), "the top-row hints listener woke at rest: " + line);
        }
        File.WriteAllLines(Path.Combine(Host.OutDir, "idle-cpu.txt"), lines);
        File.WriteAllText(Path.Combine(Host.OutDir, "idle-threads.txt"), string.Join("\n\n", tables) + "\n");
        string Named(string which) => string.Join("\n", lines) + "\n" + string.Join("\n", tables.Where(t => t.Contains(which, StringComparison.Ordinal)));
        Assert.IsTrue(worst.Where(kv => kv.Key.StartsWith("hidden ", StringComparison.Ordinal)).All(kv => kv.Value < 1.0), "hidden at rest costs 1 % of a core or more (by cycles):\n" + Named("hidden at rest"));
        Assert.IsTrue(worst.Where(kv => kv.Key.StartsWith("shown ", StringComparison.Ordinal)).All(kv => kv.Value < 20), "shown idle costs 20 % of a core or more:\n" + Named("shown idle"));
    }
}
