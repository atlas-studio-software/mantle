using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Desktop;

/// <summary>
/// The desktop layer ([Surface("desktop")], Mantle.App/Surfaces/Desktop) and its menu ([Surface("deskmenu")], the test
/// road), and hot corners ([Feature("corners")]) through their self-test. Every run is --test with the test's own
/// profile: the layer is an ordinary window that is NEVER put under the icons (a dry run, logged), the right-click hook
/// is never armed, the corners never read or move the real cursor and every corner action is a dry run.
/// MANTLE_TEST_DESKTOP freezes the clock and the readings, so every runner draws the same panes.
/// </summary>
[TestClass]
public class DesktopSurfaceTests
{
    const string Title = "Mantle desktop", MenuTitle = "Mantle desktop menu";
    public const string Fixture = "{\"now\":\"2026-11-06T16:15:32\",\"stats\":{\"cpu\":7,\"memUsed\":20830591385,\"memTotal\":34359738368,\"battery\":{\"percent\":81,\"charging\":true},\"batteryReason\":\"ok\"}," +
        "\"mc\":\"connect ECONNREFUSED 127.0.0.1:7373\",\"strip\":[[\"Sidecar\",\"it exited (code 3), so Mantle cannot read the taskbar or the tray; restart Mantle\"],[\"Desktop layer\",\"the desktop layer could not go under the wallpaper, so it is floating as an ordinary window\"]],\"menuAt\":[300,200]}";

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "", Profile = "";
        public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch { return ""; } } }
        public void Dispose() { Host.Kill(Proc); }
    }

    static ProcessStartInfo Start(string profile, string ud, string theme, IDictionary<string, string>? env, params string[] extra)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", $"--user-data={ud}", $"--theme={theme}" }) psi.ArgumentList.Add(a);
        foreach (var a in extra) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_DESKTOP"] = Fixture;
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        return psi;
    }

    static App Launch(string profile, string theme = "light", IDictionary<string, string>? env = null)
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        var psi = Start(profile, ud, theme, env);
        psi.RedirectStandardOutput = false; psi.RedirectStandardError = false;
        var app = new App { Proc = Host.Track(Process.Start(psi)!), Ud = ud, Profile = profile };
        var h = Host.Until(() => app.Proc.HasExited ? (object)"exited" : Win32.WindowsOf(app.Proc.Id, Title) is { Count: > 0 } w ? w[0] : null, 30000);
        if (h is not IntPtr) Assert.Fail(h is string ? $"the app exited (code {app.Proc.ExitCode}) before its desktop layer appeared" : "no desktop layer window in 30 s");
        Host.Started(() => app.Log);
        return app;
    }

    static void Second(App app, params string[] extra)
    {
        using var p = Process.Start(Start(app.Profile, app.Ud, "light", null, extra))!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + string.Join(' ', extra) + ") did not exit in 15 s");
        Assert.AreEqual(0, p.ExitCode, "the second start (" + string.Join(' ', extra) + "): " + o.Result + e.Result);
    }

    static IntPtr Layer(App app) => Win32.WindowsOf(app.Proc.Id, Title).FirstOrDefault();

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);

    static AutomationElement Find(AutomationElement root, string id, int ms = 5000)
    {
        var el = Host.Until(() => root.FindFirstDescendant(cf => cf.ByAutomationId(id)), ms);
        Assert.IsNotNull(el, $"no element {id} in {ms} ms");
        return el!;
    }

    static void Keep(App app, string name)
    {
        var dir = Path.Combine(Host.OutDir, "..", "parity", "desktop");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"uitest-{name}-native-log.txt"), app.Log);
    }

    [TestMethod]
    public void Desktop_layer_is_made_shown_never_attached_placed_drawn_themed_and_parked()
    {
        Win32.DpiAware();
        using var app = Launch("uitest-desktop");
        try {
            Host.LogContains(() => app.Log, "desktop: shown as an ordinary window (a test run never puts it under the icons)", "the layer is shown at start", 15000);
            Host.LogContains(() => app.Log, "desktop: dry run (--test): would ask the sidecar to put the layer under the icons (desktop {hwnd}); nothing was sent, Explorer was not touched", "the attach is a dry run");
            Host.LogContains(() => app.Log, "deskmenu: dry run (--test): would arm the desktop right-click hook", "the right-click hook is never armed in --test", 15000);
            Host.LogContains(() => app.Log, "desktop: the clock is frozen at 4:15:32 PM (MANTLE_TEST_DESKTOP)", "the fixture's clock");
            IntPtr h = Layer(app);
            Assert.IsTrue(Win32.IsWindowVisible(h), "the layer is visible");
            Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "the layer never takes the foreground");
            double scale = Win32.GetDpiForWindow(h) / 96.0;
            GetWindowRect(h, out var wr);
            Assert.AreEqual(Math.Round(960 * scale), wr.Right - wr.Left, 2, "the test layer is 960 DIP wide");
            Assert.AreEqual(Math.Round(540 * scale), wr.Bottom - wr.Top, 2, "the test layer is 540 DIP tall");

            // the pane rects (physical px on screen): a 540 DIP window is "short" (desktop.css max-height 760): 30 / 22, 420 wide
            Host.LogContains(() => app.Log, "desktop: panes (physical px on screen): clock=", "the pane rects are reported", 10000);
            var m = Regex.Matches(app.Log, @"desktop: panes \(physical px on screen\): clock=(-?\d+),(-?\d+),(\d+),(\d+) stats=(-?\d+),(-?\d+),(\d+),(\d+) mc=(-?\d+),(-?\d+),(\d+),(\d+) strip=(-?\d+),(-?\d+),(\d+),(\d+)").Last();
            int G(int i) => int.Parse(m.Groups[i].Value);
            Assert.AreEqual(wr.Left + Math.Round(30 * scale), G(1), 2, "clock x");
            Assert.AreEqual(wr.Top + Math.Round(22 * scale), G(2), 2, "clock y");
            Assert.AreEqual(Math.Round(420 * scale), G(3), 2, "clock width");
            Assert.AreEqual(G(2) + G(4) + Math.Round(11 * scale), G(6), 2, "the System tile is 11 DIP under the clock");
            Assert.AreEqual(G(6) + G(8) + Math.Round(11 * scale), G(10), 2, "Mission Control is 11 DIP under the System tile");
            Assert.IsTrue(G(15) > 0 && G(16) > 0, "the strip has rows, so it is drawn");

            var win = Host.Uia.FromHandle(h);
            var clock = Find(win, "desktop.pane.clock");
            var b = clock.BoundingRectangle;
            Assert.AreEqual(G(1), b.X, 2, "UIA agrees with the reported clock x"); Assert.AreEqual(G(3), b.Width, 2, "UIA agrees with the clock width");
            Assert.AreEqual("4:15:32 PM", Find(win, "desktop.clock").Name, "the clock reads 12-hour with seconds");
            Assert.AreEqual("Friday, November 6", Find(win, "desktop.date").Name.Trim(), "the date line (en-US runner)");
            Assert.AreEqual("7%", Find(win, "desktop.cpu").Name);
            Assert.AreEqual("19.4 GB / 32.0 GB", Find(win, "desktop.mem").Name);
            Assert.AreEqual("81% · charging", Find(win, "desktop.battery").Name);
            StringAssert.StartsWith(Find(win, "desktop.mc.note").Name, "Mission Control offline: connect ECONNREFUSED 127.0.0.1:7373. Next check in 30 s.");
            StringAssert.StartsWith(Find(win, "desktop.strip.row.0").Name, "Sidecar — it exited (code 3)");
            StringAssert.StartsWith(Find(win, "desktop.strip.row.1").Name, "Desktop layer — the desktop layer could not go under");
            Assert.AreEqual("light", Find(win, "desktop.layer").Properties.ItemStatus.ValueOrDefault, "light at start");

            // the theme flips live
            Second(app, "--test-theme=dark");
            Host.LogContains(() => app.Log, "desktop: theme dark: the panes repainted", "the theme reaches the layer");
            Assert.IsTrue(Host.Until(() => Find(win, "desktop.layer").Properties.ItemStatus.ValueOrDefault == "dark", 3000), "the layer is dark");
            Second(app, "--test-theme=light");
            Host.LogContains(() => app.Log, "desktop: theme light: the panes repainted", "and back");

            // parked and shown again (the surface host's verbs)
            Second(app, "--test-surface=hide:desktop");
            Host.LogContains(() => app.Log, "desktop: parked, hidden", "parked");
            Host.LogContains(() => app.Log, "desktop: widgets resting: no clock tick, no System read and no Mission Control check while it is hidden", "a parked layer runs no widget timer");
            Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 3000), "parked = not visible");
            Assert.IsTrue(Win32.IsWindow(h), "parked, not destroyed");
            Second(app, "--test-surface=show:desktop");
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(h), 3000), "shown again");
            Assert.IsTrue(Host.Until(() => Regex.Matches(app.Log, "desktop: widgets awake").Count >= 2, 3000), "shown again, the widgets wake again");
            Host.Screenshot("desktop-layer-light");
        } finally { Keep(app, "desktop"); }
    }

    /// The panes' rects as last reported: clock, stats, mc, strip, four numbers each (physical px on screen).
    static int[]? Rects(App app) => Regex.Matches(app.Log, @"desktop: panes \(physical px on screen\): clock=(-?\d+),(-?\d+),(\d+),(\d+) stats=(-?\d+),(-?\d+),(\d+),(\d+) mc=(-?\d+),(-?\d+),(\d+),(\d+) strip=(-?\d+),(-?\d+),(\d+),(\d+)")
        .LastOrDefault() is { } m ? Enumerable.Range(1, 16).Select(i => int.Parse(m.Groups[i].Value)).ToArray() : null;

    /// DESK-035: a PC where Mission Control has never answered has no card about it, and nothing else moves but the strip, up.
    [TestMethod]
    public void The_Mission_Control_card_is_not_there_until_it_has_answered_once()
    {
        Win32.DpiAware();
        const string down = "\"mc\":\"connect ECONNREFUSED 127.0.0.1:7373\"";
        Dictionary<string, string> Env(string mc) => new() { ["MANTLE_TEST_DESKTOP"] = Fixture.Replace(down, mc + ",\"mcNever\":true") };
        int[] seen, never;
        using (var app = Launch("desk-mc-seen")) {
            seen = Host.Until(() => Rects(app) is { } r && r[11] > 0 && r[15] > 0 ? r : null, 15000)!;
            Assert.IsNotNull(seen, "the usual four cards are not there");
        }
        using (var app = Launch("desk-mc-never", "light", Env(down))) {
            never = Host.Until(() => Rects(app) is { } r && r[15] > 0 ? r : null, 15000)!;
            Assert.IsNotNull(never, "the strip was never drawn");
            IntPtr h = Layer(app);
            double scale = Win32.GetDpiForWindow(h) / 96.0;
            CollectionAssert.AreEqual(new[] { 0, 0, 0, 0 }, never[8..12], "the card still takes a place");
            CollectionAssert.AreEqual(seen[..8], never[..8], "the clock or the System card moved");
            Assert.AreEqual(never[5] + never[7] + Math.Round(11 * scale), never[13], 2, "the strip is 11 DIP under the System card");
            var win = Host.Uia.FromHandle(h);
            Find(win, "desktop.pane.stats");
            Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("desktop.pane.mc")), "a reader still finds the card");
            Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("desktop.mc.note")), "a reader still finds its words");
            Host.Screenshot("desktop-mc-never");
            Keep(app, "desktop-mc-never");
        }
        using (var app = Launch("desk-mc-first", "light", Env("\"mc\":\"ok\""))) {
            var r = Host.Until(() => Rects(app) is { } x && x[11] > 0 && x[15] > 0 ? x : null, 15000);
            Assert.IsNotNull(r, "it answered, but its card is not drawn");
            Assert.AreEqual(seen[9], r![9], 1, "the card is not in its usual place");
            Assert.AreEqual("live", Find(Host.Uia.FromHandle(Layer(app)), "desktop.pane.mc").Properties.ItemStatus.ValueOrDefault);
        }
    }

    /// The same with the real check: nothing at the address, then something that answers there, then a restart with nothing
    /// there again. In the cloud only: the address is the real one.
    [TestMethod]
    public void The_first_real_answer_brings_the_Mission_Control_card_and_a_restart_keeps_it()
    {
        LiveShell.CloudOnly();
        Win32.DpiAware();
        const string first = "Mission Control answered for the first time on this PC: its card shows from now on";
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-desk-mc-real-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        App Up()
        {
            var psi = Start("desk-mc-real", ud, "light", new Dictionary<string, string> { ["MANTLE_TEST_DESKTOP"] = "" });
            psi.RedirectStandardOutput = false; psi.RedirectStandardError = false;
            return new App { Proc = Host.Track(Process.Start(psi)!), Ud = ud, Profile = "desk-mc-real" };
        }
        static AutomationElement? Card(App app) => Host.Uia.FromHandle(Layer(app)).FindFirstDescendant(cf => cf.ByAutomationId("desktop.pane.mc"));
        using (var app = Up()) {
            Host.LogContains(() => app.Log, "topbar: shown (", "the start never finished", 30000);
            Second(app, "--test-surface=show:desktop");
            Assert.IsTrue(Host.Until(() => Rects(app) != null, 10000), "the cards are not drawn");
            Thread.Sleep(5000);   // longer than one check may take (4 s): it has had its answer, and it is no
            Assert.IsNull(Card(app), "nothing has ever answered, but the card is there");
            Second(app, "--test-surface=hide:desktop");
            using (new Answers(7373)) {
                Second(app, "--test-surface=show:desktop");   // shown again, it asks at once
                Host.LogContains(() => app.Log, first, "the first answer is not said", 10000);
                Assert.IsTrue(Host.Until(() => Rects(app) is { } r && r[11] > 0, 5000), "it answered, but its card is not drawn");
                Assert.AreEqual("live", Card(app)?.Properties.ItemStatus.ValueOrDefault);
            }
            Assert.IsTrue(Host.Until(() => Directory.GetFiles(ud, "deskmenu.json", SearchOption.AllDirectories).Any(f => Regex.IsMatch(File.ReadAllText(f), "\"mcSeen\"\\s*:\\s*true")), 5000), "the answer is not kept");
            Keep(app, "desktop-mc-real");
        }
        using (var app = Up()) {
            // the log may go on in the same file: only what this start wrote counts
            Assert.IsTrue(Host.Until(() => Regex.Matches(app.Log, @"topbar: shown \(").Count >= (app.Log.Contains(first) ? 2 : 1), 30000), "the second start never finished");
            Second(app, "--test-surface=show:desktop");
            Assert.IsTrue(Host.Until(() => Layer(app) != IntPtr.Zero && Card(app) != null, 10000), "after a restart the card is gone");
            StringAssert.StartsWith(Host.Until(() => Find(Host.Uia.FromHandle(Layer(app)), "desktop.mc.note").Name is { } n && n.StartsWith("Mission Control offline") ? n : null, 10000) ?? "", "Mission Control offline: ");
            Assert.IsTrue(Regex.Matches(app.Log, first).Count <= 1, "the first answer is said again");
        }
    }

    /// Something that answers every request on a local port with an empty page.
    sealed class Answers : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _at;
        public Answers(int port)
        {
            _at = new(System.Net.IPAddress.Loopback, port);
            _at.Start();
            _ = Task.Run(async () => {
                try {
                    while (true) {
                        using var c = await _at.AcceptTcpClientAsync();
                        var s = c.GetStream();
                        _ = await s.ReadAsync(new byte[4096]);
                        await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    }
                } catch (Exception) { /* stopped */ }
            });
        }
        public void Dispose() => _at.Stop();
    }

    /// DESK-075: more trouble than a short screen has room for. Only the list moves; its heading stays, and all of it is on the screen.
    [TestMethod]
    public void A_long_list_of_trouble_scrolls_under_its_heading_in_a_short_window()
    {
        Win32.DpiAware();
        string rows = string.Join(",", Enumerable.Range(1, 12).Select(i => $"[\"Piece {i}\",\"it stopped, so this part of Mantle is not there until it is started again\"]"));
        string many = Regex.Replace(Fixture, "\"strip\":\\[\\[.*?\\]\\]", "\"strip\":[" + rows + "]");
        Assert.AreNotEqual(Fixture, many, "the made-up desktop has no strip to fill");
        using var app = Launch("desk-long", "light", new Dictionary<string, string> { ["MANTLE_TEST_DESKTOP"] = many });
        Host.LogContains(() => app.Log, "desktop: panes (physical px on screen): clock=", "the panes are placed", 15000);
        IntPtr h = Layer(app);
        var win = Host.Uia.FromHandle(h);
        var list = Find(win, "desktop.strip.scroll");
        var scroll = list.Patterns.Scroll.Pattern;
        Assert.IsTrue(Host.Until(() => scroll.VerticallyScrollable.ValueOrDefault, 5000), "twelve rows fit in a short window: nothing to scroll");
        GetWindowRect(h, out var wr);
        var pane = Find(win, "desktop.pane.strip");
        Assert.IsTrue(pane.BoundingRectangle.Bottom <= wr.Bottom, $"the strip runs off the screen: it ends at {pane.BoundingRectangle.Bottom}, the desktop at {wr.Bottom}");
        var head = win.FindFirstDescendant(cf => cf.ByName("Needs attention").And(cf.ByControlType(ControlType.Text)));
        Assert.IsNotNull(head, "no heading");
        var headAt = head!.BoundingRectangle;
        Assert.IsTrue(headAt.Bottom <= list.BoundingRectangle.Top, "the heading is inside the part that scrolls");
        int first = Find(win, "desktop.strip.row.0").BoundingRectangle.Top;
        scroll.SetScrollPercent(-1, 100);
        Assert.IsTrue(Host.Until(() => scroll.VerticalScrollPercent.ValueOrDefault > 99, 3000), "the list does not scroll to its end");
        Assert.IsTrue(Host.Until(() => Find(win, "desktop.strip.row.11").BoundingRectangle.Bottom <= wr.Bottom, 3000), "the last row cannot be reached");
        Assert.AreNotEqual(first, Find(win, "desktop.strip.row.0").BoundingRectangle.Top, "the rows did not move");
        Assert.AreEqual(headAt, head.BoundingRectangle, "the heading moved with the list");
        Keep(app, "desktop-long");
    }

    [TestMethod]
    public void Desktop_menu_opens_placed_lists_its_rows_hides_the_widgets_and_keeps_a_failure_up()
    {
        Win32.DpiAware();
        using var app = Launch("uitest-deskmenu");
        try {
            Host.LogContains(() => app.Log, "desktop: shown as an ordinary window", "the layer is up", 15000);
            // once the sidecar is up, the start holds the UI thread for 0.5..2.3 s on CI (the bar's beat says so); the
            // menu opened inside that and UIA's first read of it waited past its 2 s connection timeout (run
            // 43827392539: the menu shown at 41.979, the thread back at 44.322, 2282 ms late). The top bar is shown on
            // that thread after it, so the menu is opened once the start is through (docs/lanes/flakes.md)
            Host.LogContains(() => app.Log, "topbar: shown (", "the start never finished (the top bar never showed)", 15000);
            IntPtr h = Layer(app);
            GetWindowRect(h, out var wr);
            Second(app, "--test-surface=show:deskmenu");
            Host.LogContains(() => app.Log, $"desktop: menu opened at", "the menu opens through the test road");
            var mm = Regex.Match(app.Log, @"desktop: menu opened at (-?\d+),(-?\d+) (\d+)x(\d+) px for the point (-?\d+),(-?\d+)");
            Assert.IsTrue(mm.Success);
            double scale = Win32.GetDpiForWindow(h) / 96.0;
            int px = int.Parse(mm.Groups[5].Value), py = int.Parse(mm.Groups[6].Value);
            Assert.AreEqual(wr.Left + 300, px); Assert.AreEqual(wr.Top + 200, py);
            Assert.AreEqual(px - Math.Round(20 * scale), int.Parse(mm.Groups[1].Value), 1, "the panel's corner is on the point (20 DIP margin)");
            Assert.AreEqual(py - Math.Round(20 * scale), int.Parse(mm.Groups[2].Value), 1, "right of and below it");
            IntPtr mh = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (mh = Win32.WindowsOf(app.Proc.Id, MenuTitle).FirstOrDefault()) != IntPtr.Zero && Win32.IsWindowVisible(mh), 3000), "the menu window is shown");
            Assert.AreNotEqual(mh, Win32.GetForegroundWindow(), "the menu never takes the foreground");
            var menu = Host.Uia.FromHandle(mh);
            string[] ids = { "deskmenu.wallpaper", "deskmenu.display", "deskmenu.personalize", "deskmenu.widgets", "deskmenu.settings" };
            string[] names = { "Change wallpaper", "Display settings", "Personalize", "Hide desktop widgets", "Mantle Settings" };
            for (int i = 0; i < ids.Length; i++) Assert.AreEqual(names[i], Find(menu, ids[i]).Name, ids[i]);
            Host.Screenshot("desktop-menu-light");

            // Hide desktop widgets: saved in the deskmenu feature's settings, the panes hidden in place, the menu closes
            Find(menu, "deskmenu.widgets").AsButton().Invoke();
            Host.LogContains(() => app.Log, "deskmenu: the desktop widgets are hidden (the desktop menu)", "the switch is saved");
            Host.LogContains(() => app.Log, "desktop: widgets hidden (the desktop menu)", "the panes hide");
            Host.LogContains(() => app.Log, "desktop: menu closed (a pick)", "a successful pick closes the menu");
            var layer = Host.Uia.FromHandle(h);
            Assert.IsTrue(Host.Until(() => Find(layer, "desktop.pane.clock").Properties.ItemType.ValueOrDefault == "widget hidden", 3000), "the clock pane is hidden in place");
            var file = Directory.GetFiles(app.Ud, "deskmenu.json", SearchOption.AllDirectories).FirstOrDefault();
            Assert.IsNotNull(file, "the switch is kept in features\\deskmenu.json (not the page's localStorage)");
            Assert.IsTrue(Regex.IsMatch(File.ReadAllText(file!), "\"widgets\"\\s*:\\s*\"off\""), "widgets: off is saved");

            // open again: the row now says Show; a row whose command is not there keeps the menu up with why
            Second(app, "--test-surface=show:deskmenu");
            Assert.IsTrue(Host.Until(() => (mh = Win32.WindowsOf(app.Proc.Id, MenuTitle).FirstOrDefault()) != IntPtr.Zero && Win32.IsWindowVisible(mh), 3000), "the menu is shown again");
            menu = Host.Uia.FromHandle(mh);
            Assert.AreEqual("Show desktop widgets", Find(menu, "deskmenu.widgets").Name);
            Find(menu, "deskmenu.wallpaper").AsButton().Invoke();
            Host.LogContains(() => app.Log, "desktop: menu: Change wallpaper:", "the row ran");
            if (Regex.IsMatch(app.Log, "desktop: menu: Change wallpaper: did not work")) {
                var note = Find(menu, "deskmenu.note");
                StringAssert.StartsWith(note.Name, "Change wallpaper did not work: ", "a failed row keeps the menu up with its reason");
                Assert.IsTrue(Win32.IsWindowVisible(mh), "the menu stays up after a failed row");
            }
            Second(app, "--test-surface=hide:deskmenu");
            Host.LogContains(() => app.Log, "desktop: menu closed", "closed through the test road");
        } finally { Keep(app, "deskmenu"); }
    }

    // ---- round 3 (lane native-r7-desktop-3): the menu keys, the remake, Explorer coming back, display changes ----

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] static extern bool CursorAt(out Pt p);
    [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, MouseInput[] inputs, int size);
    /// INPUT with its MOUSEINPUT (x64: the union starts at 8, 40 bytes in all).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct MouseInput { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public int Dx; [FieldOffset(12)] public int Dy; [FieldOffset(16)] public uint Data; [FieldOffset(20)] public uint Flags; [FieldOffset(24)] public uint Time; [FieldOffset(32)] public IntPtr Extra; }

    /// The app's hidden shell-watch window (never visible, so not in Win32.WindowsOf).
    static IntPtr ShellWatchOf(App app)
    {
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowExW(IntPtr.Zero, h, null, "Mantle shell watch")) != IntPtr.Zero)
            if (GetWindowThreadProcessId(h, out uint pid) != 0 && pid == (uint)app.Proc.Id) return h;
        return IntPtr.Zero;
    }

    /// A REAL pointer move (SendInput, absolute, 10 steps): WinUI hears pointer enter and exit only from real input.
    static void MoveTo(int x, int y)
    {
        CursorAt(out var from);
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        for (int i = 1; i <= 10; i++) {
            int px = from.X + (x - from.X) * i / 10, py = from.Y + (y - from.Y) * i / 10;
            var inp = new[] { new MouseInput { Type = 0, Dx = px * 65535 / (sw - 1), Dy = py * 65535 / (sh - 1), Flags = 0x0001 | 0x8000 } };
            SendInput(1, inp, Marshal.SizeOf<MouseInput>());
            Thread.Sleep(15);
        }
    }

    static string Sel(AutomationElement menu, string id) => Find(menu, id).Properties.ItemStatus.ValueOrDefault ?? "";

    [TestMethod]
    public void Desktop_menu_takes_Up_Down_Home_End_and_Enter_and_shares_one_highlight_with_the_mouse()
    {
        Win32.DpiAware();
        using var app = Launch("uitest-deskkeys", env: new Dictionary<string, string> { ["MANTLE_TEST_DESKMENU_KEYS"] = "1" });
        try {
            Host.LogContains(() => app.Log, "desktop: shown as an ordinary window", "the layer is up", 15000);
            Second(app, "--test-surface=show:deskmenu");
            // no key is sent unless the hook said it is armed (an unswallowed Enter would reach the runner's desktop)
            Host.LogContains(() => app.Log, "desktop: menu keys: Up, Down, Home, End and Enter are the menu's while it is open (MANTLE_TEST_DESKMENU_KEYS=1)", "the menu keys are armed");
            IntPtr mh = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (mh = Win32.WindowsOf(app.Proc.Id, MenuTitle).FirstOrDefault()) != IntPtr.Zero && Win32.IsWindowVisible(mh), 3000), "the menu window is shown");
            var menu = Host.Uia.FromHandle(mh);
            Assert.AreEqual("", Sel(menu, "deskmenu.wallpaper"), "no row highlighted on open");

            Keyboard.Type(VirtualKeyShort.DOWN);
            Host.LogContains(() => app.Log, "desktop: menu key down: Change wallpaper highlighted", "Down from none = the first row");
            Assert.IsTrue(Host.Until(() => Sel(menu, "deskmenu.wallpaper") == "selected", 2000), "and it is drawn and announced as highlighted");
            Keyboard.Type(VirtualKeyShort.UP);
            Host.LogContains(() => app.Log, "desktop: menu key up: Mantle Settings highlighted", "Up from the first wraps to the last, skipping separators");
            Keyboard.Type(VirtualKeyShort.HOME);
            Host.LogContains(() => app.Log, "desktop: menu key home: Change wallpaper highlighted", "Home");
            Keyboard.Type(VirtualKeyShort.END);
            Host.LogContains(() => app.Log, "desktop: menu key end: Mantle Settings highlighted", "End");
            Assert.AreNotEqual(mh, Win32.GetForegroundWindow(), "the menu never takes the foreground, keys or not");

            // the mouse takes the highlight and the keys go on from its row; leaving the menu clears it
            var r = Find(menu, "deskmenu.personalize").BoundingRectangle;
            MoveTo(r.X + r.Width / 2, r.Y + r.Height / 2);
            Assert.IsTrue(Host.Until(() => Sel(menu, "deskmenu.personalize") == "selected", 3000), "moving onto a row highlights it");
            Assert.AreEqual("", Sel(menu, "deskmenu.settings"), "one highlight: the keys' row let go");
            Keyboard.Type(VirtualKeyShort.DOWN);
            Host.LogContains(() => app.Log, "desktop: menu key down: Hide desktop widgets highlighted", "Down goes on from the mouse's row");
            var panel = Find(menu, "deskmenu.panel").BoundingRectangle;
            MoveTo(panel.X - 120, panel.Y + panel.Height / 2);
            Assert.IsTrue(Host.Until(() => Sel(menu, "deskmenu.widgets") == "", 3000), "leaving the menu clears the highlight");
            Keyboard.Type(VirtualKeyShort.DOWN);
            Assert.IsTrue(Host.Until(() => Regex.Matches(app.Log, "desktop: menu key down: Change wallpaper highlighted").Count >= 2, 3000), "after the mouse left, Down starts from none again");

            // Enter runs the highlighted row
            Keyboard.Type(VirtualKeyShort.END); Keyboard.Type(VirtualKeyShort.UP);
            Host.LogContains(() => app.Log, "desktop: menu key up: Hide desktop widgets highlighted", "End, Up");
            Keyboard.Type(VirtualKeyShort.ENTER);
            Host.LogContains(() => app.Log, "desktop: menu key Enter: runs Hide desktop widgets", "Enter runs the highlighted row");
            Host.LogContains(() => app.Log, "desktop: menu: Hide desktop widgets: done", "the row ran");
            Host.LogContains(() => app.Log, "desktop: menu closed (a pick)", "and the menu closed");

            // Enter with nothing highlighted closes it and runs nothing; a closed menu takes no keys
            Second(app, "--test-surface=show:deskmenu");
            Assert.IsTrue(Host.Until(() => Regex.Matches(app.Log, "desktop: menu keys: Up, Down").Count >= 2, 5000), "armed again for the new menu");
            Keyboard.Type(VirtualKeyShort.ENTER);
            Host.LogContains(() => app.Log, "desktop: menu key Enter with no row highlighted: closed, nothing run", "Enter with none closes");
            Host.LogContains(() => app.Log, "desktop: menu closed (Enter with no row highlighted)", "closed");
            Assert.IsFalse(Regex.IsMatch(app.Log, "desktop: menu: Show desktop widgets"), "nothing ran");
        } finally { Keep(app, "deskkeys"); }
    }

    [TestMethod]
    public void Desktop_layer_is_made_again_after_it_closes_and_hears_Explorer_come_back_and_display_changes()
    {
        Win32.DpiAware();
        using var app = Launch("uitest-deskremake");
        try {
            Host.LogContains(() => app.Log, "desktop: shown as an ordinary window", "the layer is up", 15000);
            Host.LogContains(() => app.Log, "desktop: listening for display changes and Explorer coming back (TaskbarCreated) on a hidden window of its own", "the shell watch is up");
            IntPtr watch = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (watch = ShellWatchOf(app)) != IntPtr.Zero, 3000), "the hidden shell-watch window is there");
            Assert.IsFalse(Win32.IsWindowVisible(watch), "and never shown");

            // Explorer came back: TaskbarCreated, posted to Mantle's own window only (never broadcast, Explorer never restarted)
            Win32.PostMessageW(watch, RegisterWindowMessageW("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
            Host.LogContains(() => app.Log, "desktop: Explorer is back (TaskbarCreated, 1 this run): a test run never touches the shell, so nothing is re-attached", "Explorer coming back is heard and said");
            Win32.PostMessageW(watch, RegisterWindowMessageW("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(500);
            Assert.IsFalse(app.Log.Contains("(TaskbarCreated, 2 this run)"), "one per 3 s (every Mantle window hears the same broadcast)");

            // a display change: a burst becomes one now and one more after 400 ms of quiet; a test layer is never resized
            var wh = new IntPtr((1080 << 16) | 1920);
            Win32.PostMessageW(watch, 0x007E, new IntPtr(32), wh);
            Win32.PostMessageW(watch, 0x007E, new IntPtr(32), wh);
            Win32.PostMessageW(watch, 0x007E, new IntPtr(32), wh);
            Host.LogContains(() => app.Log, "desktop: not sized (WM_DISPLAYCHANGE 1920x1080): a test run: its desktop layer is an ordinary small window, not one that covers the display", "the change is heard and the verdict said");
            Host.LogContains(() => app.Log, "desktop: not sized (WM_DISPLAYCHANGE 1920x1080 (end of a burst))", "the rest of the burst is one more", 3000);
            Assert.AreEqual(2, Regex.Matches(app.Log, @"desktop: not sized \(WM_DISPLAYCHANGE").Count, "three changes in a burst = two fits");

            // closed while Mantle runs: made again on the first back-off (1.5 s), shown as an ordinary window, drawn
            IntPtr old = Layer(app);
            Win32.PostMessageW(old, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            Host.LogContains(() => app.Log, "desktop: it closed while Mantle runs (its window closed): making a new one (1 of 5 in ten minutes)", "the close is seen and a remake planned");
            Host.LogContains(() => app.Log, "desktop: made again (1) after it closed; a test run never puts it under the icons", "made again", 6000);
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (h = Layer(app)) != IntPtr.Zero && h != old && Win32.IsWindowVisible(h), 3000), "a new, visible layer window");
            var layer = Host.Uia.FromHandle(h);
            Assert.AreEqual("4:15:32 PM", Find(layer, "desktop.clock").Name, "its clock has the fixture's time");
            Assert.AreEqual("2 things", Find(layer, "desktop.pane.strip").Properties.ItemStatus.ValueOrDefault, "its strip has the rows");
            Assert.IsTrue(Host.Until(() => Find(layer, "desktop.cpu").Name == "7%", 3000), "its System tile has the numbers");
            Host.Screenshot("desktop-layer-remade");
        } finally { Keep(app, "deskremake"); }
    }

    /// A plain window of another process (PowerShell WinForms), the fixture that sits over a widget.
    sealed class CoverForm : IDisposable
    {
        public readonly Process Proc;
        public readonly IntPtr Hwnd;
        public CoverForm(string title)
        {
            string ps = "Add-Type -AssemblyName System.Windows.Forms; Add-Type -AssemblyName System.Drawing; $f = New-Object System.Windows.Forms.Form; " +
                        $"$f.Text = '{title}'; $f.StartPosition = 'Manual'; $f.Location = New-Object System.Drawing.Point(1200, 600); " +
                        "$f.Size = New-Object System.Drawing.Size(240, 120); $f.BackColor = [System.Drawing.Color]::Gray; [System.Windows.Forms.Application]::Run($f)";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false };
            foreach (var a in new[] { "-NoProfile", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(ps)) }) psi.ArgumentList.Add(a);
            Proc = Host.Track(Process.Start(psi)!);
            var proc = Proc;
            var h = Host.Until(() => Win32.WindowsOf(proc.Id, title) is { Count: > 0 } w ? (object)w[0] : null, 30000, 200);
            if (h is not IntPtr hw) { Host.Kill(Proc); Assert.Fail("the fixture window did not appear in 30 s"); throw new InvalidOperationException(); }
            Hwnd = hw;
        }
        public void Dispose() => Host.Kill(Proc);
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    const uint SWP_NOACTIVATE = 0x0010;

    static string ItemType(AutomationElement win, string id) { try { return Find(win, id).Properties.ItemType.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
    static int Count(string log, string what) => Regex.Matches(log, Regex.Escape(what)).Count;
    static int Checks(string log) => Regex.Matches(log, @"desktop: cover check \d+ ").Count;

    /// DESK-092/093/096/098/103: a window of another app over the clock fades the clock only; minimised, moved away: back.
    /// The watch hears window events only: a resting desktop makes no check at all (no poll).
    [TestMethod]
    public void Widgets_step_aside_under_a_window_one_by_one_and_a_resting_desktop_costs_no_checks()
    {
        var app = Launch("desk-cover", "light", new Dictionary<string, string> { ["MANTLE_TEST_COVER"] = "1" });
        using var _ = app;
        try {
            Host.LogContains(() => app.Log, "desktop: widgets under windows: watching 4 widget(s) on window events only (no poll", "the watch is armed once the panes are reported", 15000);
            var m = Regex.Matches(app.Log, @"desktop: panes \(physical px on screen\): clock=(-?\d+),(-?\d+),(\d+),(\d+)").Last();
            int cx = int.Parse(m.Groups[1].Value), cy = int.Parse(m.Groups[2].Value), cw = int.Parse(m.Groups[3].Value), ch = int.Parse(m.Groups[4].Value);
            IntPtr layer = Layer(app);
            var win = Host.Uia.FromHandle(layer);
            Assert.AreEqual("widget", ItemType(win, "desktop.pane.clock"), "the clock shows before any window covers it");

            string title = "Cover " + Guid.NewGuid().ToString("N")[..6];
            using var cover = new CoverForm(title);
            // over the middle of the clock only (the System tile is 11 DIP under it)
            Assert.IsTrue(SetWindowPos(cover.Hwnd, IntPtr.Zero, cx + cw / 4, cy + ch / 4, cw / 2, ch / 2, SWP_NOACTIVATE), "the fixture window moves over the clock");
            Host.LogContains(() => app.Log, $"desktop: covered: clock (by {title})", "the clock is covered by the fixture window, and only the clock", 5000);
            Assert.IsTrue(Host.Until(() => ItemType(win, "desktop.pane.clock") == "widget covered", 3000), "the clock pane says covered");
            Assert.AreEqual("widget", ItemType(win, "desktop.pane.stats"), "each widget on its own: the System tile is not under it");
            Host.LogContains(() => app.Log, "desktop: the clock stopped ticking: a window covers it and its fade-out has finished", "DESK-103: parked once the fade is done", 3000);

            // minimised: back, and the clock ticks again
            ShowWindow(cover.Hwnd, 6 /* SW_MINIMIZE */);
            Assert.IsTrue(Host.Until(() => ItemType(win, "desktop.pane.clock") == "widget", 5000), "minimised, the clock comes back");
            Host.LogContains(() => app.Log, "desktop: the clock ticks again (uncovered)", "uncovered, the clock paints and ticks");

            // restored over it, then moved away
            // SW_RESTORE, then to the top: restored without activation it can come back UNDER the --test layer (an
            // ordinary window), and a window under the layer does not cover it (run 43053107615)
            ShowWindow(cover.Hwnd, 9 /* SW_RESTORE */);
            // To the top by taking the front, as a person's click on its taskbar button does: once the fixture was minimised the
            // layer can be the window in front, and Windows puts no other program's window over that one for the asking
            bool top = ZOrder.Foreground(cover.Hwnd);
            Assert.IsTrue(Host.Until(() => Count(app.Log, $"desktop: covered: clock (by {title})") >= 2, 5000), "restored over the clock: covered again. In front: '" +
                Win32.Title(Win32.GetForegroundWindow()) + $"' (the fixture {(top ? "took" : "never took")} the front), the fixture is {(ZOrder.IsAbove(cover.Hwnd, layer) ? "above" : "UNDER")} the layer");
            // it ticks on until its fade-out is done; moved away before that, it never stopped and never "ticks again"
            Assert.IsTrue(Host.Until(() => Count(app.Log, "desktop: the clock stopped ticking") >= 2, 5000), "covered again, the clock parks again");
            GetWindowRect(layer, out var lr);
            Assert.IsTrue(SetWindowPos(cover.Hwnd, IntPtr.Zero, lr.Right + 40, lr.Top, cw / 2, ch / 2, SWP_NOACTIVATE), "the fixture window moves away");
            Assert.IsTrue(Host.Until(() => Count(app.Log, "desktop: the clock ticks again (uncovered)") >= 2 && ItemType(win, "desktop.pane.clock") == "widget", 5000), "moved away, the clock comes back");

            // a resting desktop: once the settle check has run, no window event means no check at all
            Thread.Sleep(2500);
            int before = Checks(app.Log);
            Thread.Sleep(4000);
            int after = Checks(app.Log);
            Assert.IsTrue(after - before <= 1, $"{after - before} cover checks in 4 s with no window moving (a 2 s poll would make 2): {string.Join(" / ", Regex.Matches(app.Log, @"desktop: cover check \d+ [^\r\n]*").Select(m => m.Value).TakeLast(after - before))}");
            Console.WriteLine($"COVER: {after} checks in all; {after - before} in 4 s at rest");

            // parked: the watch stops (nothing shown, nothing watched)
            Second(app, "--test-surface=hide:desktop");
            Host.LogContains(() => app.Log, "desktop: widgets under windows: the watch stopped after", "parked, the watch stops", 5000);
        } finally { Keep(app, "desktop-cover"); }
    }

    [TestMethod]
    public void Hot_corners_self_test_every_corner_and_action_is_a_dry_run_and_the_real_cursor_is_never_used()
    {
        Win32.DpiAware();
        GetCursorPos(out var before);
        using var app = Launch("uitest-corners", env: new Dictionary<string, string> { ["MANTLE_CORNERS_SELFTEST"] = "1", ["MANTLE_CORNERS_TEST_GAME"] = "MantleNative.exe" });
        try {
            Host.LogContains(() => app.Log, "corners: stopped watching the corners: a test run never reads the real cursor", "the watch never reads the real cursor in --test", 15000);
            Host.LogContains(() => app.Log, "corners: SELFTEST: driving", "the self-test started", 15000);
            Assert.IsTrue(Host.Until(() => Regex.IsMatch(app.Log, "corners: SELFTEST (ok|FAILED)"), 90000), "the self-test finished in 90 s");
            string line = app.Log.Split('\n').Last(l => l.Contains("corners: SELFTEST ok") || l.Contains("corners: SELFTEST FAILED"));
            StringAssert.Contains(line, "corners: SELFTEST ok: 20 of 20 corner x action dry runs", line);
            StringAssert.Contains(line, "the game stand-in refused: MantleNative.exe is running (a known game)", line);
            StringAssert.Contains(app.Log, "corners: SELFTEST case br x desktop: DRY RUN (--test): would have called Shell.Application ToggleDesktop (IShellDispatch4)");
            StringAssert.Contains(app.Log, "corners: SELFTEST case tl x lock: DRY RUN (--test): would have called user32 LockWorkStation");
            GetCursorPos(out var after);
            Assert.AreEqual((before.X, before.Y), (after.X, after.Y), "the real cursor never moved");
        } finally { Keep(app, "corners"); }
    }

    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
}
