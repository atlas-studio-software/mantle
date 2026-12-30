using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mantle.UiTests.Calendar;
using Mantle.UiTests.Clipboard;
using Mantle.UiTests.Desktop;
using Mantle.UiTests.Screenshot;

namespace Mantle.UiTests;

/// The FIRST show of each of Mantle's pop-ups over a full-screen window of another app: the pop-up is really drawn, and
/// the full-screen window never stops being the one in front. A reading at the end is not enough (WinUI's Activate takes the
/// front, and handing it back a moment later has already minimised a real game), so the window counts its own
/// deactivations (Host.Fixture.LostFront) and that count must not move.
///
/// Windows refuses the front to an app in the background, which would hide a window that asks for it. So right before each
/// show the test, which had the last input, lets the app under test take the front (AllowSetForegroundWindow), the way a
/// person's own click or key does.
///
/// And a count that never moves proves nothing by itself. So each test ends with its own control: the same window, in the same
/// state, is put in front ON PURPOSE (--test-surface=front:&lt;title&gt;), and the full-screen window has to count that. If it
/// does not, the test could not have seen the fault, and it ends Inconclusive with the reason, never passed.
[TestClass]
public sealed class FrontKeptTests
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool AllowSetForegroundWindow(int pid);

    [TestCleanup]
    public void Cleanup() => Host.KillAll();

    /// What QuietShow says when Windows put a window in front although it was shown without that.
    const string Net = "Windows put it in front although";

    static Dictionary<string, string> Env(params (string Key, string Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(40));

    /// <param name="ready">the log line that says the surface listens; "" = the start being over is enough</param>
    static void Launched(string which, string title, Dictionary<string, string> env, string ready, string arg)
    {
        Win32.DpiAware();
        string dir = FrameProbe.NewDir("front-" + which);
        using var app = BarApp.Launch("front-" + which, "light", env: env, extra: new[] { "--bench-out=" + dir });
        if (ready.Length > 0) Assert.IsTrue(FrameProbe.LogHas(dir, ready, 20000), $"the {which} never said \"{ready}\". Log:\n" + Tail(FrameProbe.Log(dir)));
        Over(app, which, title, () => FrameProbe.Log(dir), () => ClipboardSurfaceTests.Second(app, arg));
    }

    /// The full-screen window in front, the show, and what may not happen to it.
    static void Over(BarApp app, string which, string title, Func<string> log, Action show)
    {
        using var fx = new Host.Fixture("Mantle full-screen fixture", 200, 200, Host.Fixture.Native);
        FrameProbe.MakeFullscreen(fx.Hwnd);
        FrameProbe.CursorAway();
        using var guard = new ForegroundGuard("front-" + which, app.Proc.Id, fx.Proc.Id);
        guard.Front(fx.Hwnd, "the full-screen fixture could not take the foreground");
        Thread.Sleep(700);                                                   // the bar has moved out of its way by now
        int sw = FrameProbe.ScreenW, sh = FrameProbe.ScreenH;
        IntPtr h = IntPtr.Zero;
        guard.Require(!Up(app, title, out _, out _), $"\"{title}\" was already up before its first show");
        byte[] before = Win32.Grab(0, 0, sw, sh);
        int lost = fx.LostFront;
        int logged = log().Length;
        Console.WriteLine($"{which}: the app may take the front: {AllowSetForegroundWindow(app.Proc.Id)}; the fixture had lost it {lost} times");

        show();

        Win32.RECT r = default;
        guard.Require(Host.Until(() => Up(app, title, out h, out r), 10000), $"\"{title}\" did not come up. Log:\n" + Tail(log()));
        double share = 0;
        bool drawn = Host.Until(() => (share = Changed(before, sw, sh, r)) >= 0.05, 5000);
        Host.Screenshot("front-kept-" + which);
        Thread.Sleep(1200);                                                  // the second raise and the entrance are over
        string since = log(); since = since.Length > logged ? since[logged..] : since;
        Console.WriteLine($"{which}: {share:P0} of its rectangle changed; the fixture lost the front {fx.LostFront - lost} times");

        if (s_old) { OldRoad(app, which, title, log, fx, lost, since); return; }   // THROWAWAY
        guard.Require(fx.LostFront == lost, $"the first show of \"{title}\" took the front from the full-screen window {fx.LostFront - lost} times. Log:\n" + Tail(since));
        guard.Require(Win32.GetForegroundWindow() == fx.Hwnd, $"the full-screen window is not in front after \"{title}\" came up. Log:\n" + Tail(since));
        Assert.IsFalse(since.Contains(Net, StringComparison.Ordinal), $"\"{title}\" was put in front and handed it back. Log:\n" + Tail(since));
        Assert.IsTrue(drawn, $"\"{title}\" is up but nothing of it is drawn: {share:P1} of its rectangle changed. Log:\n" + Tail(since));
        Control(app, which, title, log, fx);
    }

    /// The control: that window put in front on purpose, and the full-screen window counts it.
    static void Control(BarApp app, string which, string title, Func<string> log, Host.Fixture fx)
    {
        if (!Up(app, title, out _, out _)) Assert.Inconclusive($"\"{title}\" was already gone again, so nothing shows that the full-screen window would have counted it taking the front");
        int lost = fx.LostFront;
        bool may = AllowSetForegroundWindow(app.Proc.Id);
        string asked = $"mantle: test-surface front:{title}: ";
        ClipboardSurfaceTests.Second(app, "--test-surface=front:" + title);
        Host.Until(() => log().Contains(asked, StringComparison.Ordinal), 5000);
        bool counted = Host.Until(() => fx.LostFront > lost, 3000);
        string said = log().Split('\n').LastOrDefault(l => l.Contains(asked, StringComparison.Ordinal))?.Trim() ?? "the app never answered";
        Console.WriteLine($"{which}: control: Windows lets the app take the front: {may}; {said}; the fixture counted {fx.LostFront - lost}");
        if (!counted)
            Assert.Inconclusive($"nothing took the front, but this run cannot tell: \"{title}\" put in front on purpose was not counted by the full-screen window either ({said}; Windows lets the app take the front: {may})");
    }

    // THROWAWAY from here: the road before step 113, for the record of what it did
    static bool s_old;
    static void OldRoad(BarApp app, string which, string title, Func<string> log, Host.Fixture fx, int lost, string since)
    {
        Console.WriteLine($"OLD {which}: the fixture lost the front {fx.LostFront - lost} times; in front now: [{Win32.ClassOf(Win32.GetForegroundWindow())}] '{Win32.Title(Win32.GetForegroundWindow())}'; the front may still be given: {AllowSetForegroundWindow(app.Proc.Id)}");
        foreach (var l in log().Split('\n').Where(l => l.Contains("old show", StringComparison.Ordinal))) Console.WriteLine($"OLD {which}: app: {l.Trim()}");
        ZOrder.Foreground(fx.Hwnd);
        try { Control(app, which, title, log, fx); } catch (AssertInconclusiveException e) { Console.WriteLine($"OLD {which}: control: {e.Message}"); }
    }

    [TestMethod]
    [DataRow("osd")] [DataRow("ontop")] [DataRow("banner")] [DataRow("emoji")] [DataRow("deskmenu")] [DataRow("shotcard")]
    public void Probe_the_old_road(string which)
    {
        Environment.SetEnvironmentVariable("MANTLE_TEST_OLDSHOW", "1"); s_old = true;
        try
        {
            switch (which)
            {
                case "osd": The_volume_pop_up_leaves_a_full_screen_window_in_front(); break;
                case "ontop": The_keep_on_top_notice_leaves_a_full_screen_window_in_front(); break;
                case "banner": A_banner_leaves_a_full_screen_window_in_front(); break;
                case "emoji": The_emoji_panel_leaves_a_full_screen_window_in_front(); break;
                case "deskmenu": The_desktop_menu_leaves_a_full_screen_window_in_front(); break;
                default: The_screenshot_card_leaves_a_full_screen_window_in_front(); break;
            }
        }
        catch (Exception e) { Console.WriteLine($"OLD {which}: stopped: {e.GetType().Name} {e.Message.Split('\n')[0]}"); }
        finally { Environment.SetEnvironmentVariable("MANTLE_TEST_OLDSHOW", null); s_old = false; }
    }

    /// Its window, visible and with some of it on the screen (a hidden or parked one is not up).
    static bool Up(BarApp app, string title, out IntPtr h, out Win32.RECT r)
    {
        r = default;
        foreach (var w in Win32.WindowsOf(app.Proc.Id, title))
        {
            if (!FrameProbe.Showing(w) || !FrameProbe.GetWindowRect(w, out r)) continue;
            var on = Rectangle.Intersect(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), new Rectangle(0, 0, FrameProbe.ScreenW, FrameProbe.ScreenH));
            if (on.Width > 20 && on.Height > 20) { h = w; return true; }
        }
        h = IntPtr.Zero;
        return false;
    }

    /// The share of the pixels inside `r` that are not what they were in the picture of the whole screen.
    static double Changed(byte[] before, int sw, int sh, Win32.RECT r)
    {
        var a = Rectangle.Intersect(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), new Rectangle(0, 0, sw, sh));
        if (a.Width <= 0 || a.Height <= 0) return 0;
        byte[] now = Win32.Grab(a.X, a.Y, a.Width, a.Height);
        int n = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                int i = (y * a.Width + x) * 4, j = ((a.Y + y) * sw + a.X + x) * 4;
                if (Math.Abs(now[i] - before[j]) + Math.Abs(now[i + 1] - before[j + 1]) + Math.Abs(now[i + 2] - before[j + 2]) > 12) n++;
            }
        return n / (double)(a.Width * a.Height);
    }

    [TestMethod]
    public void The_volume_pop_up_leaves_a_full_screen_window_in_front() =>
        Launched("osd", "Mantle volume", Env(("MANTLE_TEST_OSD", "{\"level\":62,\"ms\":20000}")), "", "--test-surface=show:osd");

    [TestMethod]
    public void The_keep_on_top_notice_leaves_a_full_screen_window_in_front() =>
        Launched("ontop", "Mantle keep on top",
                 Env(("MANTLE_TEST_ONTOP_FAKE", "1"), ("MANTLE_TEST_ONTOP_SHOW", """{"did":"pinned","text":"Kept on top: Notes","reason":null,"tone":"","hint":"Press again to stop"}""")),
                 "listening for keep-on-top results", "--test-surface=show:ontop");

    [TestMethod]
    public void A_banner_leaves_a_full_screen_window_in_front() =>
        Launched("banner", "Mantle notifications",
                 Env(("MANTLE_TEST_TOASTS", """[{"cmd":"testShow","n":1,"title":"First banner","body":"A made-up banner over a full-screen window.","sticky":true}]""")),
                 "", "--test-surface=show:toasts");

    [TestMethod]
    public void The_emoji_panel_leaves_a_full_screen_window_in_front() =>
        Launched("emoji", "Mantle emoji", Env(), "told the emoji feature the panel is ready", "--test-chord=Win+.");

    [TestMethod]
    public void The_desktop_menu_leaves_a_full_screen_window_in_front() =>
        Launched("deskmenu", "Mantle desktop menu", Env(("MANTLE_TEST_DESKTOP", DesktopSurfaceTests.Fixture)), "topbar: shown (", "--test-surface=show:deskmenu");

    [TestMethod]
    public void The_screenshot_card_leaves_a_full_screen_window_in_front()
    {
        using var card = new ShotCardApp("frontcard", ShotCardApp.Steps(ShotCardApp.Capture(ShotCardApp.Cut)), "light");
        Over(card.App, "shotcard", ShotCardApp.Title, () => card.Log, card.Step);
    }
}

public sealed partial class HoverTests
{
    /// The bar's own pop-ups are the one kind a person opens with a press while the game is in front. The press on the bar
    /// and the pop-up it opens both leave the game where it is.
    [TestMethod]
    public void The_calendar_pressed_open_over_a_game_never_takes_the_front_from_it()
    {
        var (app, h, dir, game, guard) = InGame("gamefront", new Dictionary<string, string> { ["MANTLE_TEST_GCAL"] = CalendarTests.Fixture });
        using var _ = app; using var fx = game; using var g = guard;
        BarOverGame(guard, h, dir);
        int lost = fx.LostFront;
        Press(guard, h, "bar.clock", dir);
        const string title = "Mantle pop-up: Calendar";
        var w = Host.Uia.FromHandle(Opened(app, guard, title, dir));
        Assert.IsNotNull(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("cal.panel")), 3000), "the pop-up has no cal.panel");
        Thread.Sleep(1200);
        Host.Screenshot("front-kept-calendar");
        guard.Require(fx.LostFront == lost && Win32.GetForegroundWindow() == fx.Hwnd, $"the calendar took the front from the game {fx.LostFront - lost} times. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
    }
}
