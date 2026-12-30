using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Desktop;

/// <summary>The desktop with Mantle as the shell, used with the mouse and the keyboard: only on the throwaway cloud PC.</summary>
[TestClass]
public class DesktopLiveTests
{
    const string Menu = "Mantle desktop menu";
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint how);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);

    static IntPtr View() => FindWindowExW(GetShellWindow(), IntPtr.Zero, "SHELLDLL_DefView", null);
    static IntPtr Icons() => FindWindowExW(View(), IntPtr.Zero, "SysListView32", null);
    internal static bool IconsShown() => Icons() is var i && i != IntPtr.Zero && Win32.IsWindowVisible(i);
    /// Windows' own "Show desktop icons" switch.
    internal static void ShowIcons(bool on)
    {
        if (IconsShown() == on) return;
        SendMessageW(View(), 0x111, (IntPtr)0x7402, IntPtr.Zero);
        Assert.IsTrue(Host.Until(() => IconsShown() == on, 5000), "Windows did not " + (on ? "show" : "hide") + " its desktop icons");
    }

    /// Mantle's layer, wherever it hangs under Windows' desktop.
    internal static IntPtr Layer(LiveShell m)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(GetDesktopWindow(), (h, _) => {
            if (Win32.PidOf(h) == m.Proc.Id && Win32.Title(h) == "Mantle desktop") { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static List<IntPtr> Menus(LiveShell m) => Win32.WindowsOf(m.Proc.Id, Menu);
    static int Count(LiveShell m, string what) => Regex.Matches(m.Log, Regex.Escape(what)).Count;
    static HashSet<IntPtr> ExplorerWindows()
    {
        int pid = Win32.PidOf(GetShellWindow());
        return Win32.WindowsOf(pid).ToHashSet();
    }

    /// The icon goes back to where it was, so a second pass on this PC starts from the same desktop. It never fails a test: it only says so.
    static void PutBack(AutomationElement list, AutomationElement icon, Rectangle was)
    {
        try
        {
            bool Home() => icon.BoundingRectangle is var q && Math.Abs(q.X - was.X) + Math.Abs(q.Y - was.Y) <= 60;
            if (Home()) return;
            var now = icon.BoundingRectangle;
            var from = new Point(now.X + now.Width / 2, now.Y + now.Height / 3);
            var to = new Point(was.X + was.Width / 2, was.Y + was.Height / 3);
            string top = Win32.ClassOf(FrameProbe.TopAt(from.X, from.Y));
            // never dropped onto another icon (that would put it in the Recycle Bin, or open it with an app), never dragged in another window
            if (top is not ("Progman" or "WorkerW")) Console.WriteLine($"the icon was not dragged back: a {top} window is over it");
            else if (list.FindAllChildren(cf => cf.ByControlType(ControlType.ListItem)).Any(i => i.BoundingRectangle.Contains(to))) Console.WriteLine("the icon was not dragged back: another icon is in its old place");
            else
            {
                Hand.Drag(from.X, from.Y, to.X, to.Y);
                if (!Host.Until(Home, 4000)) Console.WriteLine($"the icon did not go back: it is at {icon.BoundingRectangle}, it was at {was}");
            }
        }
        catch (Exception e) { Console.WriteLine("the icon was not put back: " + e.Message); }
    }

    static bool FrontIsMantle(LiveShell m) => Win32.PidOf(Win32.GetForegroundWindow()) == m.Proc.Id;

    /// Windows' own right-click menu: a new window of Explorer, or an old-style menu window of anybody's.
    static bool WindowsMenuCame(HashSet<IntPtr> before) => Host.Until(() => ExplorerWindows().Any(h => !before.Contains(h) && (FrameProbe.GetWindowRect(h, out var r) && r.Right - r.Left > 60 && r.Bottom - r.Top > 60)), 8000);

    static void OpensMantles(LiveShell m, int x, int y, string what)
    {
        int n = Count(m, "desktop: menu opened at");
        Hand.RightClick(x, y);
        Assert.IsTrue(Host.Until(() => Count(m, "desktop: menu opened at") > n && Menus(m).Count == 1, 8000), $"{what}: Mantle's menu did not come. {Host.InFront(m.Proc)}; the log's end: " + Tail(m));
        var o = Regex.Matches(m.Log, @"desktop: menu opened at (-?\d+),(-?\d+) (\d+)x(\d+) px for the point (-?\d+),(-?\d+)").Last();
        Assert.AreEqual(x, int.Parse(o.Groups[5].Value), 2, what + ": the menu's point across");
        Assert.AreEqual(y, int.Parse(o.Groups[6].Value), 2, what + ": the menu's point down");
    }

    static void Gone(LiveShell m, string what) => Assert.IsTrue(Host.Until(() => Menus(m).Count == 0, 4000), what + ": the menu is still there");
    static string Tail(LiveShell m) { var l = m.Log; return l.Length > 1200 ? l[^1200..] : l; }

    [TestMethod]
    [Timeout(600000)]
    public void As_the_shell_the_desktop_keeps_Windows_ways_and_the_right_click_menu_works_through_everything()
    {
        Win32.DpiAware();
        int W = FrameProbe.ScreenW, H = FrameProbe.ScreenH;
        bool iconsBefore = IconsShown();
        var size = ScreenSize.Now();
        using var fx = new Host.Fixture("Desk fixture", W / 2 - 100, 120, Host.Fixture.Native);
        FrameProbe.GetWindowRect(fx.Hwnd, out var fr);
        // left of the fixture
        int ex = 260, ey = H / 2;
        var parts = new Parts();
        bool restarted = false;   // Windows Explorer was ended under Mantle, and the layer's window with it
        bool taskbarUp = !Host.Until(() => !Win32.TaskbarUp(), 3000);   // up all the time, not on auto-hide
        Console.WriteLine("Windows' own taskbar before Mantle was started: " + (taskbarUp ? "up" : "on auto-hide"));
        using var m = new LiveShell("desk");
        try
        {
            Host.LogContains(() => m.Log, "desktop: under the icons", "the layer never went under the icons", 30000);
            Host.Until(() => Layer(m) != IntPtr.Zero, 5000);
            Host.Screenshot("desk-live-start");

            parts.Do("layer", () => {
                IntPtr h = Layer(m);
                Assert.AreNotEqual(IntPtr.Zero, h, "no layer window under the desktop");
                FrameProbe.GetWindowRect(h, out var r);
                Assert.AreEqual(new Rectangle(0, 0, W, H), Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), "the layer is the size of the main display");
                Assert.AreEqual(GetShellWindow(), GetAncestor(h, 2), "it hangs under Windows' desktop, so it has no taskbar button and is in no window list");
                // the fixture is in front: a click on it, then keys
                Hand.Click((fr.Left + fr.Right) / 2, (fr.Top + fr.Bottom) / 2);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == fx.Hwnd, 3000), "the fixture did not come to the front: " + Host.InFront(m.Proc));
                FrameProbe.Tap(0x41);
                Assert.IsTrue(Host.Until(() => fx.Keys.Contains(0x41), 3000), "the window in front did not get the key typed");
                // a click on a widget and one on the empty desktop: Windows' desktop comes to the front, never Mantle's layer
                var clock = Pane(m, "clock");
                foreach (var (x, y) in new[] { (clock.X + clock.Width / 2, clock.Y + clock.Height / 2), (ex, ey) })
                {
                    Hand.Click(x, y);
                    Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() != fx.Hwnd, 3000), "a click on the desktop left the window in front");
                    Assert.IsFalse(FrontIsMantle(m), "Mantle's layer took the keyboard: " + Host.InFront(m.Proc));
                }
                Hand.Click((fr.Left + fr.Right) / 2, (fr.Top + fr.Bottom) / 2);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == fx.Hwnd, 3000), "back to the window");
                FrameProbe.Tap(0x42);
                Assert.IsTrue(Host.Until(() => fx.Keys.Contains(0x42), 3000), "after a click on the desktop the window does not get the keys");
            });

            parts.Do("icons", () => {
                ShowIcons(true);
                var list = Host.Uia.FromHandle(Icons());
                var icon = Host.Until(() => list.FindFirstChild(cf => cf.ByControlType(ControlType.ListItem)), 5000);
                Assert.IsNotNull(icon, "the cloud PC's desktop has no icon to try");
                var r = icon!.BoundingRectangle;
                var was = r;
                int ix = r.X + r.Width / 2, iy = r.Y + r.Height / 3;
                Hand.Click(ix, iy);
                Assert.IsTrue(Host.Until(() => icon.Patterns.SelectionItem.Pattern.IsSelected.Value, 3000), "a click does not select the desktop icon");
                Host.Screenshot("desk-live-icon-selected");
                // Windows' own menu on an icon
                var before = ExplorerWindows();
                int n = Count(m, "desktop: menu opened at");
                Hand.RightClick(ix, iy);
                Assert.IsTrue(WindowsMenuCame(before), "a right-click on an icon brings no menu of Windows'");
                Host.Screenshot("desk-live-icon-menu");
                Assert.AreEqual(n, Count(m, "desktop: menu opened at"), "Mantle's menu came for an icon");
                FrameProbe.Tap(Hand.Esc); Thread.Sleep(400); FrameProbe.Tap(Hand.Esc);
                // dragged somewhere else (the cloud PC's icons may keep to a grid: any move counts)
                Thread.Sleep(600);
                try
                {
                    Hand.Drag(ix, iy, ix + 420, iy + 260);
                    bool moved = Host.Until(() => icon.BoundingRectangle is var q && Math.Abs(q.X - r.X) + Math.Abs(q.Y - r.Y) > 60, 4000);
                    Host.Screenshot("desk-live-icon-dragged");
                    Assert.IsTrue(moved, $"the icon did not move with the mouse (it is at {icon.BoundingRectangle}, it was at {r})");
                    // opened with a double click
                    before = ExplorerWindows();
                    var titled = Win32.VisibleTitled().ToHashSet();
                    r = icon.BoundingRectangle;
                    Hand.Click(r.X + r.Width / 2, r.Y + r.Height / 3); Hand.Click(r.X + r.Width / 2, r.Y + r.Height / 3);
                    var opened = Host.Until(() => Win32.VisibleTitled().Where(h => Win32.ClassOf(h) == "CabinetWClass" && !before.Contains(h)).Select(h => (object)h).FirstOrDefault(), 10000);
                    Host.Screenshot("desk-live-icon-opened");
                    if (opened == null)
                    {
                        // whatever it opened instead goes away again, or it covers the desktop for every test after this one
                        var others = Win32.VisibleTitled().Where(h => !titled.Contains(h) && Win32.PidOf(h) != m.Proc.Id).ToList();
                        string classes = string.Join(", ", others.Select(Win32.ClassOf));
                        foreach (var h in others) Win32.PostMessageW(h, Win32.WM_CLOSE, 0, 0);
                        Host.Until(() => !others.Any(h => Win32.IsWindow(h) && Win32.IsWindowVisible(h)), 5000);
                        Assert.Fail("a double click does not open the icon's folder window; new windows instead (their class): " + (others.Count == 0 ? "none" : classes));
                    }
                    Win32.PostMessageW((IntPtr)opened!, Win32.WM_CLOSE, 0, 0);
                    Host.Until(() => !Win32.IsWindow((IntPtr)opened!), 5000);
                }
                finally { PutBack(list, icon, was); }
            });

            parts.Do("win-d", () => {
                Assert.IsTrue(Win32.IsWindowVisible(fx.Hwnd) && !Win32.IsIconic(fx.Hwnd), "the fixture is up");
                Hand.Keys(Hand.Win, Hand.D);
                Assert.IsTrue(Host.Until(() => FrameProbe.TopAt((fr.Left + fr.Right) / 2, (fr.Top + fr.Bottom) / 2) != fx.Hwnd, 4000), "Win+D does not clear the desktop");
                Thread.Sleep(700);
                Host.Screenshot("desk-live-win-d");
                Assert.IsTrue(Win32.IsWindowVisible(Layer(m)), "Win+D took the widgets away");
                Hand.Keys(Hand.Win, Hand.D);
                Assert.IsTrue(Host.Until(() => FrameProbe.TopAt((fr.Left + fr.Right) / 2, (fr.Top + fr.Bottom) / 2) == fx.Hwnd, 4000), "Win+D again does not bring the window back");
            });

            parts.Do("alt-f4", () => {
                Hand.Click(ex, ey);
                Assert.IsTrue(Host.Until(() => Win32.PidOf(Win32.GetForegroundWindow()) == Win32.PidOf(GetShellWindow()), 3000), "a click on the desktop puts Windows' desktop in front: " + Host.InFront(m.Proc));
                var before = Win32.VisibleTitled().ToHashSet();
                Hand.Keys(Hand.Alt, Hand.F4);
                var dlg = Host.Until(() => Win32.VisibleTitled().Where(h => !before.Contains(h) && Win32.ClassOf(h) == "#32770").Select(h => (object)h).FirstOrDefault(), 6000);
                Host.Screenshot("desk-live-alt-f4");
                FrameProbe.Tap(Hand.Esc);
                Assert.IsNotNull(dlg, "Alt+F4 on the desktop does not bring Windows' Shut Down window");
                Assert.IsTrue(Host.Until(() => !Win32.IsWindow((IntPtr)dlg!) || !Win32.IsWindowVisible((IntPtr)dlg!), 4000), "Esc did not close it");
                Assert.IsFalse(m.Proc.HasExited, "Mantle ended");
            });

            ShowIcons(false);

            parts.Do("right-click", () => {
                OpensMantles(m, ex, ey, "the empty desktop");
                Thread.Sleep(500);
                Host.Screenshot("desk-live-menu");
                Assert.IsFalse(FrontIsMantle(m), "the menu took the front");
                FrameProbe.Tap(Hand.Esc);
                Gone(m, "Esc");
                OpensMantles(m, ex, ey, "the empty desktop again");
                Hand.Click(ex + 600, ey + 150);
                Gone(m, "a click beside it");
                // Shift: Windows' own
                int n = Count(m, "desktop: menu opened at");
                var before = ExplorerWindows();
                Hand.DownKey(Hand.Shift);
                try { Hand.RightClick(ex, ey); } finally { Hand.UpKey(Hand.Shift); }
                Assert.IsTrue(WindowsMenuCame(before), "Shift and a right-click bring no menu of Windows'");
                Host.Screenshot("desk-live-shift-menu");
                Assert.AreEqual(n, Count(m, "desktop: menu opened at"), "Mantle's menu came with Shift held");
                FrameProbe.Tap(Hand.Esc); Thread.Sleep(300); FrameProbe.Tap(Hand.Esc);
                // a window: its own business
                Hand.RightClick((fr.Left + fr.Right) / 2, (fr.Top + fr.Bottom) / 2);
                Thread.Sleep(900);
                Assert.AreEqual(n, Count(m, "desktop: menu opened at"), "Mantle's menu came for a click on a window");
            });

            parts.Do("two-in-a-row", () => {
                OpensMantles(m, ex, ey, "the first");
                OpensMantles(m, ex + 90, ey - 140, "the second");
                Assert.AreEqual(1, Menus(m).Count, "one menu only");
                FrameProbe.GetWindowRect(Menus(m)[0], out var r);
                Assert.IsTrue(Math.Abs(r.Left - (ex + 90)) < 40 && Math.Abs(r.Top - (ey - 140)) < 40, $"the menu is not at the second place ({r.Left},{r.Top})");
                Host.Screenshot("desk-live-second-menu");
                int keys = Count(m, "desktop: menu: ");
                FrameProbe.Tap(Hand.Down); Thread.Sleep(150); FrameProbe.Tap(Hand.Enter);
                Assert.IsTrue(Host.Until(() => Count(m, "desktop: menu: ") > keys, 5000), "Down and Enter ran no row: " + Tail(m));
                Host.LogContains(() => m.Log, "desktop: menu: Change wallpaper: done", "the row that ran is not the menu's own first one", 5000);
                Assert.AreEqual(keys + 1, Count(m, "desktop: menu: "), "one row, once");
                Thread.Sleep(1200);
                Host.Screenshot("desk-live-second-menu-ran");
                FrameProbe.Tap(Hand.Esc);
                Thread.Sleep(600);
            });

            parts.Do("times", () => {
                int first = Regex.Matches(m.Log, @"menu on screen after").Count;
                for (int i = 0; i < 20; i++) { OpensMantles(m, ex + i % 5 * 20, ey + i % 4 * 20, "open " + (i + 1)); FrameProbe.Tap(Hand.Esc); Gone(m, "Esc"); }
                var ms = Regex.Matches(m.Log, @"menu on screen after (\d+) ms, drawn after (\d+) ms").Skip(first).Select(x => int.Parse(x.Groups[2].Value, CultureInfo.InvariantCulture)).Order().ToList();
                Assert.AreEqual(20, ms.Count, "each open leaves one line with its times");
                Console.WriteLine($"MENU-TIMES drawn: median {ms[10]} ms, the 19th of 20 {ms[18]} ms, worst {ms[19]} ms (a PC with no graphics card): {string.Join(' ', ms)}");
            });

            parts.Do("resolution", () => {
                var other = ScreenSize.All().Where(s => s != size && s.Width >= 1024 && s.Height >= 720).OrderByDescending(s => s.Width * s.Height).Take(6).ToList();
                Console.WriteLine($"SCREEN {size}, others: {string.Join(' ', other)}");
                Assert.IsTrue(other.Count > 0, "the cloud PC has one screen size only");
                foreach (var s in new[] { other[^1], size })
                {
                    Assert.AreEqual(0, ScreenSize.Set(s), $"Windows did not change to {s}");
                    Fits(m, s, $"after the change to {s.Width} by {s.Height}");
                    Thread.Sleep(1500);
                    Host.Screenshot($"desk-live-size-{s.Width}x{s.Height}");
                }
                // the widgets stand at the top left: every distance and size of theirs grows with the scale
                Assert.AreEqual(100, FrameProbe.PrimaryScale(), "the cloud PC's scale before");
                var at100 = Pane(m, "clock");
                IntPtr old = Layer(m);
                string ok = FrameProbe.SetScale(125);
                Assert.IsTrue(ok.StartsWith("ok", StringComparison.Ordinal), "the scale did not change: " + ok);
                try {
                    Fits(m, size, "at 125 %");
                    bool big = Host.Until(() => ClockIs(m, at100, 1.25), 20000);
                    Host.Screenshot("desk-live-125");
                    Assert.IsTrue(big, $"at 125 % the clock is at {Pane(m, "clock")}, at 100 % it was at {at100}: {PanesLine(m)}; the log's end: {Tail(m)}");
                    Stands(m, old, "at 125 %");
                    OpensMantles(m, ex, ey, "at 125 %");
                    FrameProbe.Tap(Hand.Esc);
                    Gone(m, "Esc at 125 %");
                    old = Layer(m);
                }
                finally { FrameProbe.SetScale(100); }
                Fits(m, size, "back at 100 %");
                bool back = Host.Until(() => ClockIs(m, at100, 1), 20000);
                Host.Screenshot("desk-live-100-again");
                Assert.IsTrue(back, $"back at 100 % the clock is at {Pane(m, "clock")}, it was at {at100}: {PanesLine(m)}; the log's end: {Tail(m)}");
                Stands(m, old, "back at 100 %");
                // how long the widgets are away: from the first line to "shown"
                foreach (Match x in Regex.Matches(m.Log, @"[^\r\n]*desktop: (the scale changed from|shown |already the main display's size|sized to the main display)[^\r\n]*")) Console.WriteLine("SCALE " + x.Value);
                Thread.Sleep(1500);
            });

            parts.Do("helper", () => {
                var mine = m.Helpers();
                Assert.IsTrue(mine.Count > 0, "this Mantle has no helper program running");
                int strips = Count(m, "desktop: strip: "), panes = Count(m, "desktop: panes (");
                foreach (var p in mine) p.Kill();
                Assert.IsTrue(Host.Until(() => Regex.Matches(m.Log, @"desktop: strip: [^\r\n]*").Skip(strips).Any(x => !x.Value.Contains("hidden")), 15000), "no row came in the list on the desktop: " + Tail(m));
                Host.Screenshot("desk-live-strip-helper-gone");
                Assert.IsTrue(Host.Until(() => m.Helpers().Count > 0, 40000), "the helper did not come back by itself");
                Assert.IsTrue(Host.Until(() => Regex.Matches(m.Log, @"desktop: strip: [^\r\n]*").Last().Value is var l && !l.Contains("helper", StringComparison.OrdinalIgnoreCase) && !l.Contains("Sidecar"), 30000), "the row stayed after the helper came back: " + Tail(m));
                Assert.IsTrue(Host.Until(() => !Regex.Matches(m.Log, @"desktop: strip: [^\r\n]*").Last().Value.Contains("Taskbar watch"), 30000), "the list still says the taskbar is not watched after the helper came back: " + Tail(m));
                Assert.IsTrue(Host.Until(() => Count(m, "desktop: panes (") > panes, 5000), "the widgets' places were not told again");
                foreach (Match x in Regex.Matches(m.Log, @"desktop: strip: [^\r\n]*")) Console.WriteLine("STRIP " + x.Value);
                Thread.Sleep(800);
                Host.Screenshot("desk-live-strip-helper-back");
                OpensMantles(m, ex, ey, "after the helper came back");
                FrameProbe.Tap(Hand.Esc);
                Gone(m, "Esc");
            });

            parts.Do("explorer", () => {
                int old = Win32.PidOf(GetShellWindow()), panes = Count(m, "desktop: panes (");
                IntPtr was = Layer(m);
                using (var p = Process.GetProcessById(old)) { p.Kill(); p.WaitForExit(5000); }
                restarted = true;
                if (!Host.Until(() => GetShellWindow() != IntPtr.Zero, 20000)) Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
                Assert.IsTrue(Host.Until(() => GetShellWindow() is var s && s != IntPtr.Zero && Win32.PidOf(s) != old, 30000), "Windows Explorer did not come back");
                Assert.IsTrue(Host.Until(() => Layer(m) is var l && l != IntPtr.Zero && GetAncestor(l, 2) == GetShellWindow(), 40000), "the layer did not go under the new desktop: " + Tail(m));
                IntPtr now = Layer(m);
                Assert.AreNotEqual(was, now, "the layer is a new one");
                Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(now), 10000), "the new layer is not shown: " + Tail(m));
                Assert.IsTrue(Host.Until(() => Count(m, "desktop: panes (") > panes, 10000), "the new layer's widgets were not laid out: " + Tail(m));
                Assert.IsTrue(Host.Until(() => Host.Uia.FromHandle(now).FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Any(t => Regex.IsMatch(t.Name, @"^\d{1,2}:\d\d")), 10000), "the new layer has no clock");
                foreach (Match x in Regex.Matches(m.Log, @"desktop: panes \([^\r\n]*").Skip(panes)) {
                    Console.WriteLine("PANES " + x.Value);
                    Assert.IsFalse(x.Value.Contains("clock=0,0,0,0"), "the app told of widgets that lie nowhere: " + x.Value);
                }
                var clock = Pane(m, "clock");
                FrameProbe.GetWindowRect(now, out var nr);
                Assert.IsTrue(Rectangle.FromLTRB(nr.Left, nr.Top, nr.Right, nr.Bottom).Contains(clock) && clock.Width > 60, $"the new layer's clock is at {clock}");
                Host.Until(() => View() != IntPtr.Zero && Icons() != IntPtr.Zero, 10000);
                Thread.Sleep(3000);
                if (IconsShown()) ShowIcons(false);
                foreach (var h in Win32.VisibleTitled().Where(h => Win32.ClassOf(h) == "CabinetWClass")) Win32.PostMessageW(h, Win32.WM_CLOSE, 0, 0);
                Thread.Sleep(1000);
                OpensMantles(m, ex, ey, "after Windows Explorer was started again");
                Host.Screenshot("desk-live-after-explorer");
                FrameProbe.Tap(Hand.Esc);
                Gone(m, "Esc");
            });

            parts.Do("put-back", () => {
                int made = Count(m, "desktop: shown ");
                IntPtr h = Layer(m);
                Assert.AreNotEqual(IntPtr.Zero, h, "the layer is there before");
                m.PickInTray("Put Windows back (keep Mantle open)");
                Assert.IsTrue(Host.Until(() => !Win32.IsWindow(h) || GetAncestor(h, 2) != GetShellWindow() || !Win32.IsWindowVisible(h), 15000), "the layer still hangs under Windows' desktop: " + Tail(m));
                if (taskbarUp) Assert.IsTrue(Host.Until(Win32.TaskbarUp, 8000), "Windows' taskbar did not come back up");
                Thread.Sleep(4000);
                Host.Screenshot("desk-live-put-back");
                Assert.IsFalse(m.Proc.HasExited, "Mantle was to stay open");
                Assert.AreEqual(made, Count(m, "desktop: shown "), "the layer was made again while Windows is put back");
                IntPtr now = Layer(m);
                Assert.IsTrue(now == IntPtr.Zero || GetAncestor(now, 2) != GetShellWindow(), "the layer went back under the icons");
                // and a right-click is Windows' own again
                int n = Count(m, "desktop: menu opened at");
                var before = ExplorerWindows();
                Hand.RightClick(ex, ey);
                Assert.IsTrue(WindowsMenuCame(before), "with Windows put back, a right-click brings no menu of Windows'");
                Assert.AreEqual(n, Count(m, "desktop: menu opened at"), "with Windows put back, Mantle's menu still comes");
                FrameProbe.Tap(Hand.Esc); Thread.Sleep(300); FrameProbe.Tap(Hand.Esc);
            });
        }
        finally
        {
            if (FrameProbe.PrimaryScale() != 100) FrameProbe.SetScale(100);
            if (ScreenSize.Now() != size) ScreenSize.Back();
            m.Dispose();
            try { ShowIcons(iconsBefore); } catch (AssertFailedException e) { Console.WriteLine(e.Message); }
        }
        // ended the way a person ends it, after Explorer was started again under it: no crash on the way out
        parts.Do("quit", () => {
            Assert.IsTrue(m.Proc.HasExited, "Mantle still runs after --quit");
            Assert.AreEqual("0x00000000", "0x" + m.Proc.ExitCode.ToString("X8"), "Mantle's exit code after --quit (0xFFFFFFFF: it had to be ended by force)");
            if (restarted) Host.LogContains(() => m.Log, "exit: Windows Explorer took the desktop layer's window along, and WinUI cannot take such a window down; everything is put back, so the process ends here with exit code 0", "Mantle did not end the way it does after Windows Explorer took its layer along");
        });
        parts.Judge();
    }

    static string PanesLine(LiveShell m) => Regex.Matches(m.Log, @"desktop: panes \(physical px on screen\): [^\r\n]*").LastOrDefault()?.Value ?? "";

    /// The clock's left, top and width are the scale's times those at 100 %, and it was measured at that scale.
    static bool ClockIs(LiveShell m, Rectangle at100, double scale)
    {
        var c = Pane(m, "clock");
        bool Near(int now, int was) => Math.Abs(now - was * scale) <= 2;
        return Near(c.X, at100.X) && Near(c.Y, at100.Y) && Near(c.Width, at100.Width)
            && PanesLine(m).Contains("(scale " + scale.ToString("0.##", CultureInfo.InvariantCulture) + ",", StringComparison.Ordinal);
    }

    /// The layer is a new window, shown under Windows' desktop, and the one before it is gone.
    static void Stands(LiveShell m, IntPtr old, string when)
    {
        IntPtr h = Layer(m);
        Assert.AreNotEqual(IntPtr.Zero, h, when + ": no layer");
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 5000), when + ": the layer is not shown");
        Assert.AreEqual(GetShellWindow(), GetAncestor(h, 2), when + ": the layer is not under Windows' desktop");
        Assert.IsFalse(Win32.IsWindow(old), when + ": the layer from before the change is still there");
    }

    static Rectangle Pane(LiveShell m, string key)
    {
        var l = PanesLine(m);
        var g = Regex.Match(l, key + @"=(-?\d+),(-?\d+),(\d+),(\d+)");
        Assert.IsTrue(g.Success, $"the log does not say where the {key} is: " + l);
        int N(int i) => int.Parse(g.Groups[i].Value, CultureInfo.InvariantCulture);
        return new Rectangle(N(1), N(2), N(3), N(4));
    }

    static void Fits(LiveShell m, Size s, string when)
    {
        Rectangle at = default;
        bool ok = Host.Until(() => {
            FrameProbe.GetWindowRect(Layer(m), out var r);
            at = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return at == new Rectangle(Point.Empty, s);
        }, 12000);
        Assert.IsTrue(ok, $"{when} the layer is {at}, the screen {s}");
    }
}
