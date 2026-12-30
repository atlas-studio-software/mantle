using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mantle.UiTests.BarTasks;
using Mantle.UiTests.Calendar;
using Mantle.UiTests.QuickSettings;

namespace Mantle.UiTests;

/// The rest of what a press on the bar opens while a game runs (HoverGamePanelTests has Start and Downloads): the calendar, the
/// app volumes, Mantle Settings out of More, the two pinned stand-ins, and the look of the button that was pressed.
public sealed partial class HoverTests
{
    /// The hover bar down behind a full-screen game, the game in front and Mantle resting (GameOn asks for it).
    static (BarApp App, IntPtr Hwnd, string Dir, Host.Fixture Game, ForegroundGuard Guard) InGame(string tag, IDictionary<string, string>? env = null)
    {
        var (app, h, dir) = Hover(tag, env: Listed(env));
        var fx = new Host.Fixture("Mantle game fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        SecondStart("frame-" + tag, GameOn);
        Assert.IsTrue(FrameProbe.LogHas(dir, Rested, 10000), "the rest did not answer. Log:\n" + Tail(dir));
        var guard = new ForegroundGuard("hover-" + tag, app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen game fixture could not take the foreground");
        return (app, h, dir, fx, guard);
    }

    static IntPtr Opened(BarApp app, ForegroundGuard guard, string title, string dir)
    {
        IntPtr p = IntPtr.Zero;
        guard.Require(Host.Until(() => FrameProbe.Showing(p = FrameProbe.Find(app.Proc.Id, title)), 8000), $"\"{title}\" did not open over the game. Log:\n" + Tail(dir));
        return p;
    }

    /// The feature that a press woke rests again, its window is off the screen, and the game takes the keys.
    static void RestsAgain(BarApp app, ForegroundGuard guard, Host.Fixture fx, string title, string feature, ushort vk, string dir)
    {
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, title)), 8000), $"\"{title}\" is still up. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, feature + ": the panel that woke it is closed; it rests again", 5000), $"{feature} did not go back to resting. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("back after ", StringComparison.Ordinal), $"closing \"{title}\" ended the rest. Log:\n" + Tail(dir));
        guard.Front(fx.Hwnd, "the game could not be brought back to the front");
        GameHasTheKeys(guard, fx, vk, $"after \"{title}\" closed");
        FrameProbe.CursorAway();
    }

    [TestMethod]
    public void The_clock_pressed_over_a_game_opens_the_calendar_with_its_events()
    {
        var (app, h, dir, game, guard) = InGame("gamecal", new Dictionary<string, string> { ["MANTLE_TEST_GCAL"] = CalendarTests.Fixture });
        using var _ = app; using var fx = game; using var g = guard;
        BarOverGame(guard, h, dir);
        Press(guard, h, "bar.clock", dir);
        const string title = "Mantle pop-up: Calendar";
        var w = Host.Uia.FromHandle(Opened(app, guard, title, dir));
        Assert.IsNotNull(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("cal.panel")), 3000), "the pop-up has no cal.panel");
        Assert.IsTrue(FrameProbe.LogHas(dir, "gcal: woken for a press on the bar", 5000), "the calendar's events were not woken for the press. Log:\n" + Tail(dir));
        Host.Screenshot("frame-game-calendar");
        Press(guard, h, "bar.clock", dir);
        RestsAgain(app, guard, fx, title, "gcal", 0x4D, dir);
    }

    [TestMethod]
    public void A_right_click_on_the_speaker_over_a_game_opens_the_app_volumes_and_they_go_by_themselves()
    {
        var (app, h, dir, game, guard) = InGame("gamemix", new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture });
        using var _ = app; using var fx = game; using var g = guard;
        BarOverGame(guard, h, dir);
        var at = OnBar(guard, h, "bar.volume", dir);
        Mouse.RightClick(at);
        const string title = "Mantle volume";
        Opened(app, guard, title, dir);
        Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: opened by a right click on the speaker", 3000), "no line says that the app volumes opened. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "osd: woken for a press on the bar", 1000), "no line says that the feature was woken. Log:\n" + Tail(dir));
        guard.Require(Win32.GetForegroundWindow() == fx.Hwnd, "the app volumes took the front from the game. Log:\n" + Tail(dir));
        Host.Screenshot("frame-game-mixer");
        FrameProbe.CursorAway();
        RestsAgain(app, guard, fx, title, "osd", 0x4E, dir);
    }

    [TestMethod]
    public void Mantle_Settings_out_of_More_opens_over_a_game_and_rests_again_once_closed()
    {
        var (app, h, dir, game, guard) = InGame("gameset");
        using var _ = app; using var fx = game; using var g = guard;
        BarOverGame(guard, h, dir);
        Press(guard, h, "bar.more", dir);
        IntPtr more = Opened(app, guard, "Mantle pop-up: More", dir);
        var row = Host.Until(() => Host.Uia.FromHandle(more).FindFirstDescendant(cf => cf.ByAutomationId("more.mantle-settings")), 5000);
        Assert.IsNotNull(row, "no Mantle Settings in More");
        row!.AsButton().Invoke();
        const string title = "Mantle Settings";
        IntPtr s = Opened(app, guard, title, dir);
        Assert.IsTrue(FrameProbe.LogHas(dir, "settings: woken for a press on the bar", 1000), "no line says that the feature was woken. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("Settings did not open", StringComparison.Ordinal), "the bar said that Settings did not open. Log:\n" + Tail(dir));
        Host.Screenshot("frame-game-settings");
        var close = Host.Until(() => Host.Uia.FromHandle(s).FindFirstDescendant(cf => cf.ByAutomationId("settings.close")), 5000);
        Assert.IsNotNull(close, "Mantle Settings has no close button");
        close!.AsButton().Invoke();
        RestsAgain(app, guard, fx, title, "settings", 0x4D, dir);
    }

    /// A --test run opens no pin, it says what it would open: that a pin of Windows' Settings or Task Manager still means
    /// Mantle's while a game runs, and does not fall back to Windows' own. The windows themselves are not seen here.
    [TestMethod]
    public void The_pinned_Settings_and_Task_Manager_pressed_over_a_game_mean_Mantles_own()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var pins = StripTests.PinFolder("gamepins", ("Settings", Path.Combine(win, "ImmersiveControlPanel", "SystemSettings.exe")), ("Task Manager", Path.Combine(Environment.SystemDirectory, "Taskmgr.exe")));
        var (app, h, dir, game, guard) = InGame("gamepins", new Dictionary<string, string> { ["MANTLE_TEST_PINS_DIR"] = pins });
        using var _ = app; using var fx = game; using var g = guard;
        BarOverGame(guard, h, dir);
        foreach (string title in new[] { "Mantle Settings", "Mantle Task Manager" })
        {
            var cell = Host.Until(() => Host.AppButtons(Host.Uia.FromHandle(h)).FirstOrDefault(b => (b.Properties.Name.ValueOrDefault ?? "").Contains(title, StringComparison.Ordinal)), 5000);
            Assert.IsNotNull(cell, $"no \"{title}\" among the bar's icons: " + string.Join(", ", Host.AppButtons(Host.Uia.FromHandle(h)).Select(b => b.Properties.Name.ValueOrDefault)));
            Press(guard, h, cell!.Properties.AutomationId.Value, dir);
            string line = "launch dry run (--test): dry run: would open " + title;
            Assert.IsTrue(FrameProbe.LogHas(dir, line, 5000), $"the press on \"{title}\" would not open it. Log:\n" + Tail(dir));
            Assert.IsFalse(FrameProbe.Log(dir).Contains(line + " -- but", StringComparison.Ordinal), $"the press on \"{title}\" would open Windows' own because of the game. Log:\n" + Tail(dir));
        }
        guard.Front(fx.Hwnd, "the game could not be brought back to the front");
        GameHasTheKeys(guard, fx, 0x4E, "after the pins were pressed");
        FrameProbe.CursorAway();
    }

    /// The button is held down while the launcher is made. The pointer has not left it since, so it must look hovered again, not idle.
    [TestMethod]
    public void A_button_pressed_over_a_game_looks_hovered_again_while_the_pointer_is_still_on_it()
    {
        var env = new Dictionary<string, string> { ["MANTLE_TEST_LAUNCHER_KEYS"] = "1", ["MANTLE_TEST_LAUNCHER_DIR"] = Path.Combine(Path.GetTempPath(), "mantle-no-start-menu") };
        var (app, h, dir, game, guard) = InGame("gamehover", env);
        using var _ = app; using var fx = game; using var g = guard;
        BarOverGame(guard, h, dir);
        var at = OnBar(guard, h, "bar.start", dir);
        // a strip near the button's left edge, clear of the mark and of the pointer in the middle
        var r = Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("bar.start")).BoundingRectangle;
        int gw = Math.Max(3, r.Width / 10), gh = r.Height / 3, gx = r.Left + r.Width / 8, gy = r.Top + r.Height / 3;
        byte[] Look() => Win32.Grab(gx, gy, gw, gh);
        static double Apart(byte[] a, byte[] b) { double s = 0; for (int i = 0; i < a.Length; i++) if (i % 4 != 3) s += Math.Abs(a[i] - b[i]); return s / (a.Length * 3 / 4); }
        byte[] idle = Look();
        FrameProbe.MoveTo(at.X, at.Y);
        Thread.Sleep(700);
        byte[] hovered = Look();
        double lit = Apart(idle, hovered);
        if (lit < 1) Assert.Inconclusive($"the hover look is {lit:0.00} of 255 away from the idle one here, too little to tell them apart");

        ZOrder.Click(at.X, at.Y);
        IntPtr l = Opened(app, guard, LauncherTitle, dir);
        Thread.Sleep(700);
        for (int i = 0; i < 3 && Win32.IsWindowVisible(l); i++) { Keyboard.Type(VirtualKeyShort.ESCAPE); Thread.Sleep(500); }   // the first may only empty the line
        guard.Require(Host.Until(() => Windows(app, LauncherTitle) == 0, 5000), "the launcher's window is still there after Escape. Log:\n" + Tail(dir));
        Thread.Sleep(700);
        guard.Require(FrameProbe.TopAt(at.X, at.Y) == h, "the bar is no longer under the pointer. Log:\n" + Tail(dir));
        byte[] after = Look();
        Host.Screenshot("frame-game-hover-after-press");
        Assert.IsTrue(Apart(after, hovered) < Apart(after, idle), $"after the press the button is {Apart(after, hovered):0.00} from its hover look and {Apart(after, idle):0.00} from its idle look (they are {lit:0.00} apart)");
        FrameProbe.CursorAway();
    }

    /// Where a button of the bar is, once nothing covers it.
    static System.Drawing.Point OnBar(ForegroundGuard guard, IntPtr h, string id, string dir)
    {
        var el = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId(id)), 5000);
        Assert.IsNotNull(el, "no " + id + " on the bar");
        var r = el!.BoundingRectangle;
        var at = new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        guard.Require(FrameProbe.TopAt(at.X, at.Y) == h, $"{id} at {at.X},{at.Y} is covered, so a press would not reach the bar. Log:\n" + Tail(dir));
        return at;
    }
}
