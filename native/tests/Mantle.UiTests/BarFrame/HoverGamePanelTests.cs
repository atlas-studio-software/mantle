using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// What a press on the bar opens over a game while Mantle rests (the user, 2026-11-16, native only): that one thing opens and
/// takes keys, and once it is closed its window is gone, the rest goes on and the game can have the front back. A game asks for no
/// rest any more; these runs ask for it themselves (--test-rest), the hardest case for a press.
public sealed partial class HoverTests
{
    const string LauncherTitle = "Mantle launcher", ShelfTitle = "Mantle pop-up: Downloads";

    static int Windows(BarApp app, string title) => FrameProbe.All(app.Proc.Id).Count(w => w.Title == title);

    /// The bar up over the game, by the edge, as a player does it.
    static void BarOverGame(ForegroundGuard guard, IntPtr h, string dir)
    {
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 2);
        NeedPointer();
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH - 1);
        guard.Require(Host.Until(() => Win32.IsWindowVisible(h), 2000), "the edge did not bring the bar up over the game. Log:\n" + Tail(dir));
        FrameProbe.GetWindowRect(h, out var r);
        FrameProbe.MoveTo((r.Left + r.Right) / 2, r.Bottom - (int)Math.Round(12 * Win32.GetDpiForWindow(h) / 96.0) - 10);
        Thread.Sleep(600);   // the way in is drawn, so the buttons stand where they are pressed
    }

    static void Press(ForegroundGuard guard, IntPtr h, string id, string dir)
    {
        var el = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId(id)), 5000);
        Assert.IsNotNull(el, "no " + id + " on the bar");
        var r = el!.BoundingRectangle;
        int x = r.Left + r.Width / 2, y = r.Top + r.Height / 2;
        guard.Require(FrameProbe.TopAt(x, y) == h, $"{id} at {x},{y} is covered, so a press would not reach the bar. Log:\n" + Tail(dir));
        ZOrder.Click(x, y);
    }

    [TestMethod]
    public void Start_pressed_over_a_game_opens_the_launcher_and_once_closed_it_is_gone_again()
    {
        var env = new Dictionary<string, string> { ["MANTLE_TEST_LAUNCHER_KEYS"] = "1", ["MANTLE_TEST_LAUNCHER_DIR"] = Path.Combine(Path.GetTempPath(), "mantle-no-start-menu") };
        var (app, h, dir) = Hover("gamestart", env: Listed(env));
        using var _ = app;
        using var fx = new Host.Fixture("Mantle game fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        SecondStart("frame-gamestart", GameOn);
        Assert.IsTrue(FrameProbe.LogHas(dir, Rested, 10000), "the rest did not answer. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => Windows(app, LauncherTitle) == 0, 5000), "the launcher's window outlived the rest");
        using var guard = new ForegroundGuard("hover-gamestart", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen game fixture could not take the foreground");
        // what is no press on the bar is refused as before
        SecondStart("frame-gamestart", "--test-tray=launcher");
        Assert.IsTrue(FrameProbe.LogHas(dir, "Mantle is resting while a game runs", 5000), "a request that is no press was not refused. Log:\n" + Tail(dir));
        Assert.AreEqual(0, Windows(app, LauncherTitle), "a request that is no press made the launcher");

        BarOverGame(guard, h, dir);
        Press(guard, h, "bar.start", dir);
        guard.Require(Host.Until(() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, LauncherTitle)), 8000), "Start did not open the launcher over the game. Log:\n" + Tail(dir));
        var l = FrameProbe.Find(app.Proc.Id, LauncherTitle);
        var q = Host.Until(() => Host.Uia.FromHandle(l).FindFirstDescendant(cf => cf.ByAutomationId("q")), 5000);
        Assert.IsNotNull(q, "no search line in the launcher");
        guard.Require(Host.Until(() => Win32.GetForegroundWindow() == l, 3000), "the launcher did not get the keyboard. Log:\n" + Tail(dir));
        Keyboard.Type("zephyr");
        guard.Require(Host.Until(() => q!.AsTextBox().Text == "zephyr", 3000), $"the search line has \"{q!.AsTextBox().Text}\", not what was typed. The launcher's lines:\n"
            + string.Join("\n", FrameProbe.Log(dir).Split('\n').Where(x => x.Contains("launcher: ", StringComparison.Ordinal)).TakeLast(12)) + "\nLog:\n" + Tail(dir));
        Assert.AreEqual(0, fx.Keys.Count(k => k == 0x5A), "the game got the keys typed into the launcher");
        Host.Screenshot("frame-game-launcher");

        for (int i = 0; i < 3 && Win32.IsWindowVisible(l); i++) { Keyboard.Type(VirtualKeyShort.ESCAPE); Thread.Sleep(500); }   // the first may only empty the line
        guard.Require(Host.Until(() => Windows(app, LauncherTitle) == 0, 5000), "the launcher's window is still there after Escape. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.LogHas(dir, "back after ", 500), "closing the launcher ended the rest. Log:\n" + Tail(dir));
        guard.Front(fx.Hwnd, "the game could not be brought back to the front");
        GameHasTheKeys(guard, fx, 0x4D, "after the launcher closed");

        // and a second time: Start opens it, Start closes it
        FrameProbe.CursorAway();
        Host.Until(() => !Win32.IsWindowVisible(h), 3000);
        BarOverGame(guard, h, dir);
        Press(guard, h, "bar.start", dir);
        guard.Require(Host.Until(() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, LauncherTitle)), 8000), "the second press did not open it. Log:\n" + Tail(dir));
        Thread.Sleep(700);
        Press(guard, h, "bar.start", dir);
        guard.Require(Host.Until(() => Windows(app, LauncherTitle) == 0, 5000), "a second press on Start did not close it for good. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
    }

    [TestMethod]
    public void The_launcher_opened_over_a_game_stays_when_the_game_ends()
    {
        var env = new Dictionary<string, string> { ["MANTLE_TEST_LAUNCHER_KEYS"] = "1", ["MANTLE_TEST_LAUNCHER_DIR"] = Path.Combine(Path.GetTempPath(), "mantle-no-start-menu") };
        var (app, h, dir) = Hover("gamestay", env: Listed(env));
        using var _ = app;
        using var fx = new Host.Fixture("Mantle game fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        SecondStart("frame-gamestay", GameOn);
        Assert.IsTrue(FrameProbe.LogHas(dir, Rested, 10000), "the rest did not answer. Log:\n" + Tail(dir));
        using var guard = new ForegroundGuard("hover-gamestay", app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen game fixture could not take the foreground");
        BarOverGame(guard, h, dir);
        Press(guard, h, "bar.start", dir);
        guard.Require(Host.Until(() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, LauncherTitle)), 8000), "Start did not open the launcher over the game. Log:\n" + Tail(dir));
        var l = FrameProbe.Find(app.Proc.Id, LauncherTitle);
        SecondStart("frame-gamestay", GameOff);
        Assert.IsTrue(FrameProbe.LogHas(dir, Woke, 15000), "the rest did not end. Log:\n" + Tail(dir));
        Thread.Sleep(1000);
        guard.Require(FrameProbe.Showing(l), "the end of the game closed the launcher. What it said:\n" + string.Join("\n", FrameProbe.Log(dir).Split('\n').Where(x => x.Contains("launcher: ", StringComparison.Ordinal)).TakeLast(12)) + "\nLog:\n" + Tail(dir));
        Assert.AreEqual(1, Windows(app, LauncherTitle), "the end of the game made a second launcher");
        FrameProbe.CursorAway();
    }

    [TestMethod]
    public void Downloads_pressed_over_a_game_lists_the_folder_and_rests_again_once_closed()
    {
        string folder = Path.Combine(Path.GetTempPath(), "mantle-dl-game-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");
        try {
            var (app, h, dir) = Hover("gamedl", env: Listed(new Dictionary<string, string> { ["MANTLE_DOWNLOADS_DIR"] = folder }));
            using var _ = app;
            using var fx = new Host.Fixture("Mantle game fixture", 200, 200, Host.Fixture.Native);
            FrameProbe.MakeFullscreen(fx.Hwnd);
            SecondStart("frame-gamedl", GameOn);
            Assert.IsTrue(FrameProbe.LogHas(dir, Rested, 10000), "the rest did not answer. Log:\n" + Tail(dir));
            using var guard = new ForegroundGuard("hover-gamedl", app.Proc.Id, fx.Proc.Id);
            guard.Front(fx.Hwnd, "the full-screen game fixture could not take the foreground");
            BarOverGame(guard, h, dir);
            Press(guard, h, "bar.downloads", dir);
            guard.Require(Host.Until(() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, ShelfTitle)), 5000), "the shelf did not open over the game. Log:\n" + Tail(dir));
            var w = Host.Uia.FromHandle(FrameProbe.Find(app.Proc.Id, ShelfTitle));
            var row = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("dl.row.0")), 8000);
            Assert.IsNotNull(row, "the shelf lists nothing during the rest. Log:\n" + Tail(dir));
            StringAssert.StartsWith(row!.Name, "notes.txt");
            Assert.IsTrue(FrameProbe.LogHas(dir, "downloads: woken for a press on the bar", 1000), "no line says that the feature was woken. Log:\n" + Tail(dir));
            Host.Screenshot("frame-game-downloads");
            Press(guard, h, "bar.downloads", dir);
            Assert.IsTrue(FrameProbe.LogHas(dir, "downloads: the panel that woke it is closed; it rests again", 5000), "the feature did not go back to resting. Log:\n" + Tail(dir));
            guard.Require(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, ShelfTitle)), 3000), "the shelf is still up");
            guard.Front(fx.Hwnd, "the game could not be brought back to the front");
            GameHasTheKeys(guard, fx, 0x4E, "after the shelf closed");
            FrameProbe.CursorAway();
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
