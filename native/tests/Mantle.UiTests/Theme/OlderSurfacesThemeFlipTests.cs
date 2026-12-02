using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Theme;

/// <summary>
/// The older Mantle.App surfaces through a LIVE theme flip, one case each: the volume pop-up (OSD), a banner (Toasts), the
/// desktop right-click menu, the Downloads shelf and the bar's three islands, plus the calendar (a bar pop-up other than
/// Downloads: the pop-up host's in-place re-theme and the panel's own repaint, CalPanel.Theme). Each now draws with brushes it OWNS
/// (Shell/Levitate/OwnedInk.cs, the rule the R3 windows took in ThemeFlipTests): written into a button's Resources once,
/// when the button is made, and repainted IN PLACE on a theme change. Each case starts pinned dark (--theme=dark and
/// theme.json, as ThemeFlipTests since edef990b), opens its surface the way the other UI tests do, then goes dark -> light
/// -> dark through theme.set {mode} from a second start (--test-theme). Per step, in this order (so a run on a base that
/// lacks the --test line still says whether the ink on SCREEN was stale):
/// <list type="bullet">
/// <item>ALIVE: the app runs, the surface's window is the same hwnd and visible, and its log has no exception and no
/// refused re-dress.</item>
/// <item>PIXELS (not the bar): the ink of a text of its own (the OSD's number, the banner's title, the menu's first row,
/// the shelf's empty heading) is the LIGHT side of its pixels in dark and the DARK side in light, read only where the
/// point is the surface's own window (WindowFromPoint).</item>
/// <item>BRUSHES: its --test theme line gives the colours its live brushes hold now (a text ink, a second ink and a
/// button's hover fill read back from the button's own Resources; the bar: its "bar islands inks" line), which must be the
/// theme's Theme/Tokens.xaml Lg* (OSD, Toasts, the menu) or Theme/Levitate.xaml LvBar* values (Downloads, the bar).</item>
/// </list>
/// </summary>
[TestClass]
public class OlderSurfacesThemeFlipTests
{
    // Theme/Tokens.xaml (Lg*) and Theme/Levitate.xaml (LvBar*), dark then light
    static readonly Dictionary<string, (string Dark, string Light)> Tok = new()
    {
        ["LgInk"] = ("#FFECECEA", "#FF0B0E1A"),
        ["LgInk2"] = ("#FFA9AAA7", "#FF333A4E"),
        ["LgInk3"] = ("#FF75767A", "#FF5B6478"),
        ["LgHover"] = ("#9E28292B", "#0F0B0E1A"),
        ["LgPress"] = ("#9E3E3F42", "#1A0B0E1A"),
        ["LvBarInk"] = ("#FFEEF6F7", "#FF0F1E21"),
        ["LvBarInk2"] = ("#C2E6F2F4", "#C20F1E21"),
        ["LvBarFillHover"] = ("#12FFFFFF", "#0D000000"),
    };
    static string V(string key, bool dark) => dark ? Tok[key].Dark : Tok[key].Light;

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "", Profile = "";
        public Dictionary<string, string> Env = new();
        public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch (IOException) { return ""; } } }
        public void Dispose() { Host.Kill(Proc); }
    }

    [DataTestMethod]
    [DataRow("osd")]
    [DataRow("toasts")]
    [DataRow("deskmenu")]
    [DataRow("downloads")]
    [DataRow("calendar")]
    [DataRow("media")]
    [DataRow("notifs")]
    [DataRow("qs")]
    [DataRow("more")]
    [DataRow("bar")]
    public void An_older_surface_stays_open_and_repaints_its_own_ink_through_a_live_theme_flip(string surface)
    {
        Host.Guard();
        Win32.DpiAware();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        string profile = "uitest-inkflip-" + surface;
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-" + profile + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        File.WriteAllText(Path.Combine(ud, "theme.json"), "{\n  \"mode\": \"dark\"\n}\n");
        string? dlDir = null;
        var env = new Dictionary<string, string> { ["MANTLE_TEST_VISIBLE"] = "1" };   // visible, so the real pixels can be read
        switch (surface)
        {
            case "osd": env["MANTLE_TEST_OSD"] = "{\"level\":62}"; break;   // osd.testShow holds it up (no fade)
            case "toasts": env["MANTLE_TEST_TOASTS"] = "[{\"cmd\":\"testShow\",\"n\":1,\"sticky\":true,\"title\":\"Theme flip\",\"body\":\"The ink follows the theme.\"}]"; break;   // sticky: it waits
            case "deskmenu": env["MANTLE_TEST_DESKTOP"] = Mantle.UiTests.Desktop.DesktopSurfaceTests.Fixture; break;
            case "downloads":
                dlDir = Path.Combine(Path.GetTempPath(), "mantle-dl-inkflip-" + Guid.NewGuid().ToString("N")[..8]);   // empty: never the real Downloads
                Directory.CreateDirectory(dlDir);
                env["MANTLE_DOWNLOADS_DIR"] = dlDir;
                break;
            case "calendar":   // CalendarTests' frozen clock and made-up events (nothing from Google)
                env["MANTLE_TEST_CAL_NOW"] = Mantle.UiTests.Calendar.CalendarTests.Now.ToString(System.Globalization.CultureInfo.InvariantCulture);
                env["MANTLE_TEST_GCAL"] = Mantle.UiTests.Calendar.CalendarTests.Fixture;
                break;
            case "media":   // MediaTests' made-up sessions (nothing from Windows' media sessions or Spotify)
                env["MANTLE_TEST_MEDIA"] = Mantle.UiTests.Media.MediaTests.Fixture;
                break;
            case "notifs":   // NotificationsTests' made-up list (nothing from Windows' notifications)
                env["MANTLE_TEST_NOTIFS"] = Mantle.UiTests.Notifications.NotificationsTests.Toasts();
                break;
            case "qs":   // QuickSettingsTests' made-up readings (nothing read from Windows)
                env["MANTLE_TEST_QS"] = Mantle.UiTests.QuickSettings.QuickSettingsTests.Fixture;
                break;
        }
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        try
        {
            using var app = new App { Proc = Host.Track(Process.Start(psi)!), Ud = ud, Profile = profile, Env = env };
            Assert.IsTrue(Host.Until(() => app.Proc.HasExited || Win32.WindowsOf(app.Proc.Id, BarApp.WindowTitle).Count > 0, 30000) && !app.Proc.HasExited, "the bar never came up:\n" + Tail(app.Log));
            Assert.IsTrue(Host.Until(() => app.Log.Contains("theme: Mantle is dark"), 8000), "the app never said it is dark:\n" + Tail(app.Log));
            IntPtr bar = Win32.WindowsOf(app.Proc.Id, BarApp.WindowTitle).First();

            // open the surface the way its own UI tests do; the window and the pixel probe that are its own
            // the theme lines said before it opened describe the surface without its content (the OSD's number is
            // "dead" text-2 before the made-up reading, OsdSurface.cs:371; the banners hold no kept brush before the first
            // card, so their line says "(none)", ToastsSurface.SetTheme): step 0 reads only a line said after it opened.
            // Counted once Open has seen the surface's own open line (the start's theme lines come ~70 ms after
            // "theme: Mantle is dark", so a count taken before Open missed them: night-1201 run 46602007376)
            var (title, probe, said, prefix) = Open(app, surface, bar);
            int saidBeforeOpen = Count(app.Log, said("dark"));
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (h = Win32.WindowsOf(app.Proc.Id, title).FirstOrDefault()) != IntPtr.Zero && Win32.IsWindowVisible(h), 8000), $"no visible '{title}' window:\n" + Tail(app.Log));
            var wa = Screen(h);
            FlaUI.Core.Input.Mouse.Position = new Point(wa.Left + wa.Width / 2, wa.Top + wa.Height / 3);   // no hover on any probe
            Thread.Sleep(1200);

            var sides = new List<string>();
            int step = 0;
            foreach (var mode in new[] { "dark", "light", "dark" })
            {
                bool dark = mode == "dark";
                int before = Count(app.Log, said(mode));
                if (step > 0)
                {
                    int asked = Count(app.Log, $"mantle: test-theme {mode}: ok");
                    Second(app, "--test-theme=" + mode);
                    Assert.IsTrue(Host.Until(() => Count(app.Log, $"mantle: test-theme {mode}: ok") > asked, 8000), $"theme.set {mode} did not answer ok:\n" + Tail(app.Log));
                    Thread.Sleep(900);   // the repaint reaches the screen
                }

                // alive
                Assert.IsFalse(app.Proc.HasExited, $"the app exited at the {mode} step ({step})");
                Assert.IsTrue(Win32.IsWindow(h), $"the {surface} window 0x{h.ToInt64():X} is gone at the {mode} step ({step})");
                Assert.IsTrue(Win32.IsWindowVisible(h), $"the {surface} window is not visible at the {mode} step ({step})");
                Assert.AreEqual(h, Win32.WindowsOf(app.Proc.Id, title).FirstOrDefault(), $"the {surface} is not the same window any more at the {mode} step ({step})");
                var bad = app.Log.Split('\n').Where(l => l.Contains(prefix, StringComparison.Ordinal)
                    && (l.Contains("Exception", StringComparison.Ordinal) || l.Contains("was not dressed again", StringComparison.Ordinal))).ToArray();
                Assert.AreEqual(0, bad.Length, $"the {surface} logged a failure:\n" + string.Join("\n", bad));

                // pixels: the ink on screen is the theme's side (the bar's islands are read through their line only)
                if (probe != null)
                {
                    var (side, how) = InkSide(h, probe);
                    Console.WriteLine($"step {step} ({mode}) {surface}: pixels {how}");
                    Assert.AreNotEqual("none", side, $"the {surface}'s text shows no ink on screen at the {mode} step: {how}");
                    Assert.AreEqual(dark ? "light" : "dark", side, $"the {surface}'s ink is the {side} side of its pixels in {mode}: STALE INK, it did not repaint ({how})");
                    sides.Add(side);
                }

                // brushes: the colours its live brushes hold, from its own --test line
                // (the start's line is said when the surface first takes its theme, which may be before this case could
                // subscribe to anything: it is checked when it is there; each flip's fresh line is required)
                if (step > 0)
                    Assert.IsTrue(Host.Until(() => Count(app.Log, said(mode)) > before, 5000), $"the {surface} never said it took the {mode} theme (no fresh \"{said(mode)}\" line):\n" + Tail(app.Log));
                else if (!Host.Until(() => Count(app.Log, said(mode)) > saidBeforeOpen, 3000))
                {
                    Console.WriteLine($"step 0 ({mode}) {surface}: no first-theme line since it opened ({saidBeforeOpen} said before; not required; the flips' lines are)");
                    step++;
                    continue;
                }
                string line = app.Log.Split('\n').Last(l => l.Contains(said(mode), StringComparison.Ordinal)).Trim();
                Console.WriteLine($"step {step} ({mode}) {surface}: {line[line.IndexOf(said(mode), StringComparison.Ordinal)..]}");
                foreach (var (what, want) in Wants(surface, dark))
                {
                    StringAssert.Contains(line, what + " " + want, $"the {surface}'s {what} does not hold the {mode} value {want}");
                }
                step++;
            }
            if (sides.Count > 0) Console.WriteLine($"{surface}: ink side by step (dark, light, dark): {string.Join(", ", sides)}");
            Assert.IsFalse(app.Proc.HasExited, "the app exited during the flip");
        }
        finally
        {
            if (dlDir != null) try { Directory.Delete(dlDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// The surface opened: its window's title, its pixel probe (null: none), its --test theme line for a mode, and the
    /// log prefix its failures carry.
    static (string Title, Func<AutomationElement, bool>? Probe, Func<string, string> Said, string Prefix) Open(App app, string surface, IntPtr bar)
    {
        switch (surface)
        {
            case "osd":
                Second(app, "--test-surface=show:osd");
                Assert.IsTrue(Host.Until(() => app.Log.Contains("osd: shown (testShow, volume 62"), 8000), "the pop-up was not shown:\n" + Tail(app.Log));
                return ("Mantle volume", e => Id(e) == "num", m => "osd: theme " + m + ":", "osd: ");
            case "toasts":
                Assert.IsTrue(Host.Until(() => app.Log.Contains("toasts: listening"), 15000), "the toasts surface did not start:\n" + Tail(app.Log));
                Second(app, "--test-surface=show:toasts");
                Assert.IsTrue(Host.Until(() => Regex.IsMatch(app.Log, @"card \d+ arrived"), 8000), "the banner did not arrive:\n" + Tail(app.Log));
                return ("Mantle notifications", e => Id(e).StartsWith("title-", StringComparison.Ordinal), m => "toasts: theme " + m + ":", "toasts: ");
            case "deskmenu":
                Host.LogContains(() => app.Log, "desktop: shown as an ordinary window", "the desktop layer is up", 15000);
                // the start holds the UI thread for a while once the sidecar is up (DesktopSurfaceTests): open after it
                Host.LogContains(() => app.Log, "topbar: shown (sidecar ready)", "the start never finished (the top bar never showed)", 15000);
                Second(app, "--test-surface=show:deskmenu");
                Host.LogContains(() => app.Log, "desktop: menu opened at", "the menu opens through the test road", 8000);
                return ("Mantle desktop menu", e => Id(e) == "deskmenu.wallpaper", m => "desktop: menu theme " + m + ":", "desktop: ");
            case "downloads":
                Assert.IsTrue(Host.Until(() => app.Log.Contains("downloads: 0 items, 0 new [start]"), 15000), "the first read did not happen:\n" + Tail(app.Log));
                var btn = Host.Until(() => Host.Uia.FromHandle(bar).FindFirstDescendant(cf => cf.ByAutomationId("bar.downloads")), 8000);
                Assert.IsNotNull(btn, "the bar has no bar.downloads");
                var r = btn!.BoundingRectangle;
                ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2);
                Assert.IsTrue(Host.Until(() => app.Log.Contains("downloads: the shelf opened"), 5000), "the shelf did not open:\n" + Tail(app.Log));
                return ("Mantle pop-up: Downloads", e => Id(e) == "dl.empty.big", m => "downloads: theme " + m + ":", "downloads: ");
            case "calendar":
                // a bar pop-up other than Downloads: the pop-up host's re-theme plus the panel's own repaint (CalPanel.Theme)
                Assert.IsTrue(Host.Until(() => app.Log.Contains("cal: gcal.events arrived ("), 15000), "the host never attached the calendar:\n" + Tail(app.Log));
                var clock = Host.Until(() => Host.Uia.FromHandle(bar).FindFirstDescendant(cf => cf.ByAutomationId("bar.clock")), 8000);
                Assert.IsNotNull(clock, "the bar has no bar.clock");
                var cr = clock!.BoundingRectangle;
                ZOrder.Click(cr.Left + cr.Width / 2, cr.Top + cr.Height / 2);
                // CalendarTests' fallback: a click the start's busy UI thread missed is pressed through UIA once
                if (!Host.Until(() => app.Log.Contains("cal: the calendar opened ("), 2500) && clock.Patterns.Invoke.IsSupported) clock.Patterns.Invoke.Pattern.Invoke();
                Assert.IsTrue(Host.Until(() => app.Log.Contains("cal: the calendar opened ("), 5000), "the calendar did not open:\n" + Tail(app.Log));
                return ("Mantle pop-up: Calendar", e => Id(e) == "cal.time", m => "cal: theme " + m + ":", "cal: ");
            case "media":
                Assert.IsTrue(Host.Until(() => app.Log.Contains("media: the chip shows Spotify (playing)"), 15000), "the made-up session never reached the chip:\n" + Tail(app.Log));
                var chip = Host.Until(() => Host.Uia.FromHandle(bar).FindFirstDescendant(cf => cf.ByAutomationId("bar.media.chip")), 8000);
                Assert.IsNotNull(chip, "the bar has no bar.media.chip");
                var mr = chip!.BoundingRectangle;
                ZOrder.Click(mr.Left + mr.Width / 2, mr.Top + mr.Height / 2);
                Assert.IsTrue(Host.Until(() => app.Log.Contains("media: the card opened"), 5000), "the media card did not open:\n" + Tail(app.Log));
                return ("Mantle pop-up: Now playing", e => Id(e) == "media.card.title", m => "media: theme " + m + ":", "media: ");
            case "notifs":
                Assert.IsTrue(Host.Until(() => app.Log.Contains("notifs: a --test run with MANTLE_TEST_NOTIFS: 4 made-up notifications"), 15000), "the made-up list was not taken:\n" + Tail(app.Log));
                var bell = Host.Until(() => Host.Uia.FromHandle(bar).FindFirstDescendant(cf => cf.ByAutomationId("bar.notifications")), 8000);
                Assert.IsNotNull(bell, "the bar has no bar.notifications");
                var nr = bell!.BoundingRectangle;
                ZOrder.Click(nr.Left + nr.Width / 2, nr.Top + nr.Height / 2);
                Assert.IsTrue(Host.Until(() => app.Log.Contains("notifs: the panel opened ("), 5000), "the notification centre did not open:\n" + Tail(app.Log));
                // the probe: the Spark card (no unread dot, its title in --lg-ink); the head is --lg-ink-3, too faint to read
                return ("Mantle pop-up: Notifications", e => Id(e) == "notifs.card.101", m => "notifs: theme " + m + ":", "notifs: ");
            case "qs":
                Assert.IsTrue(Host.Until(() => app.Log.Contains("qs: a --test run with MANTLE_TEST_QS"), 15000), "the made-up readings were not taken:\n" + Tail(app.Log));
                var vol = Host.Until(() => Host.Uia.FromHandle(bar).FindFirstDescendant(cf => cf.ByAutomationId("bar.volume")), 8000);
                Assert.IsNotNull(vol, "the bar has no bar.volume");
                var vr = vol!.BoundingRectangle;
                ZOrder.Click(vr.Left + vr.Width / 2, vr.Top + vr.Height / 2);
                Assert.IsTrue(Host.Until(() => app.Log.Contains("qs: the panel opened from bar.volume"), 5000), "quick settings did not open:\n" + Tail(app.Log));
                return ("Mantle pop-up: Quick settings", e => Id(e) == "qs.power", m => "qs: theme " + m + ":", "qs: ");
            case "more":
                // the real menu (MANTLE_TEST_POPUPS unset); its rows are the run's own, read from nothing outside it
                var more = Host.Until(() => Host.Uia.FromHandle(bar).FindFirstDescendant(cf => cf.ByAutomationId("bar.more")), 15000);
                Assert.IsNotNull(more, "the bar has no bar.more");
                var mo = more!.BoundingRectangle;
                ZOrder.Click(mo.Left + mo.Width / 2, mo.Top + mo.Height / 2);
                Assert.IsTrue(Host.Until(() => app.Log.Contains("more: the menu opened ("), 5000), "the More list did not open:\n" + Tail(app.Log));
                return ("Mantle pop-up: More", e => Id(e) == "more.who", m => "more: theme " + m + ":", "more: ");
            default:   // the bar: its islands are up from the start
                return (BarApp.WindowTitle, null, m => "bar islands inks (" + m + "):", "bar islands");
        }
    }

    /// What the --test line must say in a theme: (the words before the colour, the colour).
    static IEnumerable<(string What, string Want)> Wants(string surface, bool dark) => surface switch
    {
        // the number is the text ink (level 62: not dead), the device text-2; the glyph's hover fill (not muted): --lg-press in dark, --lg-hover in light
        "osd" => new[] { ("number ink", V("LgInk", dark) + ","), ("device ink", V("LgInk2", dark)), ("glyph hover", dark ? Tok["LgPress"].Dark : Tok["LgHover"].Light) },
        "toasts" => new[] { ("text ink", V("LgInk", dark) + ","), ("text-2 ink", V("LgInk2", dark)), ("Close hover", V("LgHover", dark)) },
        "deskmenu" => new[] { ("row ink", V("LgInk", dark) + ","), ("glyph ink", V("LgInk2", dark)), ("row hover", V("LgHover", dark)) },
        "downloads" => new[] { ("text ink", V("LvBarInk", dark) + ","), ("text-2 ink", V("LvBarInk2", dark)), ("hover", V("LvBarFillHover", dark)) },
        // the big time is --lg-ink, the long date --lg-ink-2 (CalPanel.PaintClock)
        "calendar" => new[] { ("time ink", V("LgInk", dark) + ","), ("date ink", V("LgInk2", dark)) },
        // the track title is --lg-ink, the artist --lg-ink-2 (the fixture has an artist and album)
        "media" => new[] { ("title ink", V("LgInk", dark) + ","), ("artist ink", V("LgInk2", dark)) },
        // the head is --lg-ink-3, a card's body --lg-ink-2 (NotifPanel)
        "notifs" => new[] { ("head ink", V("LgInk3", dark) + ","), ("body ink", V("LgInk2", dark)) },
        // the islands look (the default): the footer is text-2, the volume label text (Theme/Levitate.xaml LvBar*)
        "qs" => new[] { ("footer ink", V("LvBarInk2", dark) + ","), ("volume label ink", V("LvBarInk", dark)) },
        // the test-copy line is --lg-ink-3, the Settings item's label --lg-ink-2 (BarWindow.More.cs)
        "more" => new[] { ("text ink", V("LgInk3", dark) + ","), ("item ink", V("LgInk2", dark)) },
        _ => new[] { ("text", V("LvBarInk", dark) + ","), ("text-2", V("LvBarInk2", dark) + ","), ("hover", V("LvBarFillHover", dark) + ",") },
    };

    /// The text's ink side on screen (ThemeFlipTests.InkSide's rule): among the probe's pixels (its rect less 2 px), "light"
    /// when the brightest is further above the median than the darkest is below it, "dark" the other way, "none" when
    /// neither is 40 levels (of 255) from the median; read only when the window itself is at the probe's corners and centre.
    static (string Side, string How) InkSide(IntPtr h, Func<AutomationElement, bool> probe)
    {
        var root = Host.Uia.FromHandle(h);
        var el = Host.Until(() => root.FindAllDescendants().FirstOrDefault(probe), 4000);
        if (el == null) return ("none", "no probe element in the window");
        var r = el.BoundingRectangle;
        var box = new Rectangle(r.X + 2, r.Y + 2, Math.Max(4, r.Width - 4), Math.Max(4, r.Height - 4));
        foreach (var p in new[] { new Point(box.Left, box.Top), new Point(box.Right - 1, box.Top), new Point(box.Left, box.Bottom - 1), new Point(box.Right - 1, box.Bottom - 1), new Point(box.Left + box.Width / 2, box.Top + box.Height / 2) })
        {
            IntPtr top = GetAncestor(WindowFromPoint(p), 2);
            if (top != h) return ("none", $"{Id(el)} at {box} is under '{Win32.Title(top)}' at {p}");
        }
        var px = Win32.Grab(box.X, box.Y, box.Width, box.Height);
        var lum = new double[px.Length / 4];
        for (int i = 0; i < lum.Length; i++) lum[i] = 0.114 * px[4 * i] + 0.587 * px[4 * i + 1] + 0.299 * px[4 * i + 2];
        var sorted = lum.OrderBy(x => x).ToArray();
        double med = sorted[sorted.Length / 2], lo = sorted[0], hi = sorted[^1];
        double up = hi - med, down = med - lo;
        string side = Math.Max(up, down) < 40 ? "none" : up > down ? "light" : "dark";
        return (side, $"{Id(el)} {box}: median {med:0}, darkest {lo:0}, brightest {hi:0} -> {side} ink");
    }

    /// A second start in the same profile and environment (hands its ask to the running app, then exits).
    static void Second(App app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={app.Ud}", "--theme=dark", arg }) psi.ArgumentList.Add(a);   // the same start line, as ThemeFlipTests' second starts
        foreach (var (k, v) in app.Env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), $"the second start ({arg}) did not exit");
    }

    static Rectangle Screen(IntPtr h)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromWindow(h, 2), ref mi);
        return Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
    }

    /// An element's AutomationId, "" when it has none (never throws for an element that does not support it).
    static string Id(AutomationElement e) => e.Properties.AutomationId.ValueOrDefault ?? "";

    static int Count(string s, string part) { int n = 0, i = 0; while ((i = s.IndexOf(part, i, StringComparison.Ordinal)) >= 0) { n++; i += part.Length; } return n; }

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(40));

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
}
