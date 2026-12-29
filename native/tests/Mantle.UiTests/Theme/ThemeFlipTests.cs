using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Theme;

/// <summary>
/// The R3 windows through a LIVE theme flip (r3-all fix, the Engineering Manager's t_c24578 on the CEO's word t_bf1e84).
/// Run 46519094348 lost Mantle's task manager at its first open (COMException 0x800F0902: its theme pass wrote a
/// Button's Resources keys on a window that had its content). Here Mantle's task manager, Settings and the notes pad are
/// ALL open (each by a second start's surface.show, the road Win+I and the others take) and the theme goes dark -> light
/// -> dark the way the app's own theme change happens: theme.set {mode} from a second start (--test-theme, the call a
/// page makes). Per window and per step:
/// <list type="bullet">
/// <item>ALIVE: the same hwnd still exists and is visible, the app is running, and the app's log has no "did not open",
/// no exception and no refused re-dress from that window.</item>
/// <item>REPAINTED, read two ways: (1) the window's own --test line gives the colours its live brushes hold now (the
/// task manager's and Settings' title and Close ink, the pad's New note and Delete ink, read back from the button's own
/// ButtonForeground resource), which must be the theme's LvBar* values (Theme/Levitate.xaml); (2) the real composited
/// pixels of one of its buttons (Close, Close, New note: a glyph in LvBarInk2 on the island): the glyph's ink must be the
/// LIGHT side of its pixels in dark and the DARK side in light, and flip back. The pixels are read only where the point
/// is the window's own (WindowFromPoint), never through another window.</item>
/// </list>
/// </summary>
[TestClass]
public class ThemeFlipTests
{
    const string Profile = "uitest-themeflip";

    // Theme/Levitate.xaml's LvBarInk / LvBarInk2, dark and light
    const string DarkInk = "#FFEEF6F7", DarkInk2 = "#C2E6F2F4", LightInk = "#FF0F1E21", LightInk2 = "#C20F1E21";

    sealed record Win(string Name, string Title, string Shown, string Line, string Probe, string Fallback);

    static readonly Win[] Wins =
    {
        new("task manager", "Mantle Task Manager", "taskmgr: shown (", "taskmgr: theme ", "taskmgr.close", "taskmgr.title"),
        new("Settings", "Mantle Settings", "settings: shown", "settings: theme ", "settings.close", "settings.title"),
        new("notes pad", "Quick notes", "notes: shown (", "notes: theme ", "notes.new", "notes.delete"),
    };

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "";
        public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch (IOException) { return ""; } } }
        public void Dispose() { Host.Kill(Proc); }
    }

    [TestMethod]
    public void Task_manager_Settings_and_the_notes_pad_stay_open_and_repaint_through_a_live_theme_flip()
    {
        Host.Guard();
        Win32.DpiAware();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + Profile + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        File.WriteAllText(Path.Combine(ud, "theme.json"), "{\n  \"mode\": \"dark\"\n}\n");
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        // --theme=dark: the run starts dark whatever the look-sync seed says (run 46525665188: the seed's "theme system" turned a
        // theme.json-only dark start light 6 ms later, on a light runner); theme.set still flips a pinned run (TopBarSurfaceTests' "topbar-strip" run, --theme=light then --test-theme=dark)
        foreach (var a in new[] { "--test", $"--profile-name={Profile}", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";   // visible, so the windows' real pixels can be read
        using var app = new App { Proc = Host.Track(Process.Start(psi)!), Ud = ud };
        Assert.IsTrue(Host.Until(() => app.Proc.HasExited || Win32.WindowsOf(app.Proc.Id, BarApp.WindowTitle).Count > 0, 30000) && !app.Proc.HasExited, "the bar never came up:\n" + Tail(app.Log));
        Host.Started(() => app.Log);
        Assert.IsTrue(Host.Until(() => app.Log.Contains("theme: Mantle is dark"), 8000), "the app never said it is dark:\n" + Tail(app.Log));

        // all three open, each the way a user opens it (surface.show -> its feature's open)
        var hwnd = new Dictionary<string, IntPtr>();
        foreach (var w in Wins)
        {
            string target = w.Probe.Split('.')[0];
            Second(app, "--test-surface=show:" + target);
            Assert.IsTrue(Host.Until(() => app.Log.Contains(w.Shown), 10000), $"the {w.Name} never said it was shown:\n" + Tail(app.Log));
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (h = Win32.WindowsOf(app.Proc.Id, w.Title).FirstOrDefault()) != IntPtr.Zero, 5000), $"no visible '{w.Title}' window");
            hwnd[w.Name] = h;
        }
        // the task manager is a normal window, centred like Settings: move it to the left of the work area, so each
        // window's probe is its own on screen (the pad is always on top, at the top right; Settings is a plain window)
        var wa = WorkArea(hwnd["task manager"]);
        SetWindowPos(hwnd["task manager"], IntPtr.Zero, wa.Left + 12, wa.Top + 48, 0, 0, 0x0001 /* NOSIZE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);
        FlaUI.Core.Input.Mouse.Position = new Point(wa.Left + 300, wa.Bottom - 120);   // no hover on any probe
        Thread.Sleep(1200);

        var sign = new Dictionary<string, List<string>>();
        foreach (var w in Wins) sign[w.Name] = new List<string>();
        int step = 0;
        foreach (var mode in new[] { "dark", "light", "dark" })
        {
            bool dark = mode == "dark";
            if (step > 0)
            {
                var before = Wins.ToDictionary(w => w.Name, w => Count(app.Log, w.Line + mode + ":"));
                int asked = Count(app.Log, $"mantle: test-theme {mode}: ok");
                Second(app, "--test-theme=" + mode);
                Assert.IsTrue(Host.Until(() => Count(app.Log, $"mantle: test-theme {mode}: ok") > asked, 8000), $"theme.set {mode} did not answer ok:\n" + Tail(app.Log));
                foreach (var w in Wins)
                    Assert.IsTrue(Host.Until(() => Count(app.Log, w.Line + mode + ":") > before[w.Name], 5000), $"the {w.Name} never said it took the {mode} theme (no fresh \"{w.Line}{mode}:\" line):\n" + Tail(app.Log));
                Thread.Sleep(900);   // the repaint reaches the screen
            }
            else Assert.IsTrue(Wins.All(w => app.Log.Contains(w.Line + mode + ":")), "a window never said its first theme:\n" + Tail(app.Log));

            foreach (var w in Wins)
            {
                IntPtr h = hwnd[w.Name];
                // alive
                Assert.IsFalse(app.Proc.HasExited, $"the app exited at the {mode} step ({step})");
                Assert.IsTrue(Win32.IsWindow(h), $"the {w.Name}'s window 0x{h.ToInt64():X} is gone at the {mode} step ({step})");
                Assert.IsTrue(Win32.IsWindowVisible(h), $"the {w.Name}'s window is not visible at the {mode} step ({step})");
                Assert.AreEqual(h, Win32.WindowsOf(app.Proc.Id, w.Title).FirstOrDefault(), $"the {w.Name} is not the same window any more at the {mode} step ({step})");
                // the window's own lines only: the helper's "quick settings: the volume read failed" (a PC with no sound card) is not Settings'
                string prefix = "mantle-native: " + w.Line[..w.Line.IndexOf(':')] + ": ";
                var bad = app.Log.Split('\n').Where(l => l.Contains(prefix, StringComparison.Ordinal)
                    && (l.Contains("did not open", StringComparison.Ordinal) || l.Contains("Exception", StringComparison.Ordinal) || l.Contains("was not dressed again", StringComparison.Ordinal))).ToArray();
                Assert.AreEqual(0, bad.Length, $"the {w.Name} logged a failure:\n" + string.Join("\n", bad));

                // repainted (1): the colours its live brushes hold, from its own --test line
                string said = app.Log.Split('\n').Last(l => l.Contains(w.Line + mode + ":", StringComparison.Ordinal)).Trim();
                Console.WriteLine($"step {step} ({mode}) {w.Name}: {said[(said.IndexOf(w.Line, StringComparison.Ordinal))..]}");
                string ink = dark ? DarkInk : LightInk, ink2 = dark ? DarkInk2 : LightInk2;
                if (w.Name == "notes pad")
                {
                    StringAssert.Contains(said, "New note ink " + ink2, $"the notes pad's New note does not draw with the {mode} LvBarInk2");
                    StringAssert.Contains(said, "Delete ink " + ink2, $"the notes pad's Delete does not draw with the {mode} LvBarInk2");
                }
                else
                {
                    StringAssert.Contains(said, "title ink " + ink + ",", $"the {w.Name}'s title does not draw with the {mode} LvBarInk");
                    StringAssert.Contains(said, "Close ink " + ink2, $"the {w.Name}'s Close does not draw with the {mode} LvBarInk2 (its ButtonForeground resource)");
                }

                // repainted (2): the real pixels of its button glyph: the ink is the light side in dark, the dark side in light
                var (side, how) = InkSide(h, w);
                Console.WriteLine($"step {step} ({mode}) {w.Name}: pixels {how}");
                Assert.AreNotEqual("none", side, $"the {w.Name}'s glyph shows no ink on screen at the {mode} step: {how}");
                Assert.AreEqual(dark ? "light" : "dark", side, $"the {w.Name}'s glyph ink is the {side} side of its pixels in {mode}: it did not repaint ({how})");
                sign[w.Name].Add(side);
            }
            step++;
        }
        foreach (var w in Wins) Console.WriteLine($"{w.Name}: glyph ink by step (dark, light, dark): {string.Join(", ", sign[w.Name])}");
        Assert.IsFalse(app.Proc.HasExited, "the app exited during the flip");
    }

    /// <summary>The glyph's ink side on screen: among the pixels of the probe element (its rect less 2 px), "light" when the
    /// brightest pixel is further above the median than the darkest is below it, "dark" the other way, "none" when neither
    /// is 40 levels (of 255) from the median. The probe is the window's button (else its fallback element), read only
    /// when the window itself is what lies at the probe's corners and centre.</summary>
    static (string Side, string How) InkSide(IntPtr h, Win w)
    {
        var root = Host.Uia.FromHandle(h);
        foreach (var id in new[] { w.Probe, w.Fallback })
        {
            var el = Host.Until(() => root.FindFirstDescendant(cf => cf.ByAutomationId(id)), 3000);
            if (el == null) continue;
            var r = el.BoundingRectangle;
            var box = new Rectangle(r.X + 2, r.Y + 2, Math.Max(4, r.Width - 4), Math.Max(4, r.Height - 4));
            string? cover = Covering(h, box);
            if (cover != null) { Console.WriteLine($"{w.Name}: {id} at {box} is under {cover}; trying the next probe"); continue; }
            var px = Win32.Grab(box.X, box.Y, box.Width, box.Height);
            var lum = new double[px.Length / 4];
            for (int i = 0; i < lum.Length; i++) lum[i] = 0.114 * px[4 * i] + 0.587 * px[4 * i + 1] + 0.299 * px[4 * i + 2];
            var sorted = lum.OrderBy(x => x).ToArray();
            double med = sorted[sorted.Length / 2], lo = sorted[0], hi = sorted[^1];
            double up = hi - med, down = med - lo;
            string side = Math.Max(up, down) < 40 ? "none" : up > down ? "light" : "dark";
            return (side, $"{id} {box}: median {med:0}, darkest {lo:0}, brightest {hi:0} -> {side} ink");
        }
        return ("none", "no probe of its own on screen (" + w.Probe + ", " + w.Fallback + ")");
    }

    /// What lies over the box (its corners and centre) when it is not the window itself: words, else null.
    static string? Covering(IntPtr h, Rectangle b)
    {
        foreach (var p in new[] { new Point(b.Left, b.Top), new Point(b.Right - 1, b.Top), new Point(b.Left, b.Bottom - 1), new Point(b.Right - 1, b.Bottom - 1), new Point(b.Left + b.Width / 2, b.Top + b.Height / 2) })
        {
            IntPtr top = GetAncestor(WindowFromPoint(p), 2);
            if (top != h) return $"'{Win32.Title(top)}' at {p}";
        }
        return null;
    }

    /// A second start in the same profile (hands its ask to the running app, then exits).
    static void Second(App app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={Profile}", $"--user-data={app.Ud}", "--theme=dark", arg }) psi.ArgumentList.Add(a);   // the same start line, as TopBarSurfaceTests' second starts
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), $"the second start ({arg}) did not exit");
    }

    static Rectangle WorkArea(IntPtr h)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromWindow(h, 2), ref mi);
        return Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
    }

    static int Count(string s, string part) { int n = 0, i = 0; while ((i = s.IndexOf(part, i, StringComparison.Ordinal)) >= 0) { n++; i += part.Length; } return n; }

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(40));

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
}
