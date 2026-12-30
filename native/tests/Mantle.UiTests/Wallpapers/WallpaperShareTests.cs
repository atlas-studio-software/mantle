using System.Drawing;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>The wallpaper's picture everywhere else: under the dark glass (Shell/Glass/DesktopUnder.cs) and in look.json for Helm and
/// Quartz (Shell/Glass/DesktopPublish.cs). Which picture, when and why is Core's (GlassKeeperTests, WallpaperSourceTests, WallStillTests,
/// WindowsFollowTests).</summary>
[TestClass]
public class WallpaperShareTests
{
    static readonly Color Green = Color.FromArgb(40, 150, 80), Purple = Color.FromArgb(120, 50, 160), Red = Color.FromArgb(190, 40, 40);

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Clean()
    {
        if (TestContext.CurrentTestOutcome is not (UnitTestOutcome.Passed or UnitTestOutcome.Inconclusive) && Host.Allowed) Host.Screenshot("walls-failed-" + TestContext.TestName);
        Host.KillAll();
    }

    [TestMethod]
    public void The_dark_bar_shows_the_wallpaper_of_the_library_under_its_glass()
    {
        using var w = Walls.Up("glass-dark", "dark", null, ("p1", "picture", "a.png", Walls.Png(Green)), ("p2", "picture", "b.png", Walls.Png(Purple)));
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        Host.LogContains(() => w.Log, "glass: the glass now shows the library's still", "this run shares nothing, so the library is asked", 15000);
        Rectangle bar = Island(w);
        Assert.IsTrue(Host.Until(() => Walls.At(bar) is var c && c.G > c.R + 5 && c.G > c.B + 5, 8000), $"the green comes through the bar's glass, the screen has {Walls.At(bar)}:\n{Glass(w)}");

        w.Do("set p2");
        w.Is("picture running p2 loaded 1", "the other one took over");
        Assert.IsTrue(Host.Until(() => Walls.At(bar) is var c && c.R > c.G + 5 && c.B > c.G + 5, 12000), $"the bar follows to the purple one, the screen has {Walls.At(bar)}:\n{Glass(w)}");
        Host.Screenshot("walls-glass-dark");

        foreach (string line in w.Log.Split('\n').Where(l => l.Contains("glass") || l.Contains("levitate")))
            Assert.IsFalse(line.Contains("Made up") || line.Contains("a.png") || line.Contains("b.png") || line.Contains(@"wallpapers\library"), "the log names no title, file or path: " + line);
    }

    [TestMethod]
    public void The_light_bar_asks_for_nothing()
    {
        using var w = Walls.Up("glass-light", "light", null, ("p1", "picture", "a.png", Walls.Png(Green)), ("p2", "picture", "b.png", Walls.Png(Purple)));
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        w.Do("set p2");
        w.Is("picture running p2 loaded 1", "the other one took over");
        Thread.Sleep(6000);   // longer than the 3 s a shared still is waited for
        Assert.IsFalse(w.Log.Contains("glass: the glass now shows"), "nothing dark is up, so nothing is chosen:\n" + Glass(w));
        Assert.IsFalse(w.Log.Contains("the library's still") || w.Log.Contains("the wallpaper's still"), "and no still is asked for:\n" + Glass(w));
    }

    [TestMethod]
    public void A_window_lies_on_the_wallpaper_in_the_dark_and_a_change_of_theme_asks_only_when_it_is_dark()
    {
        using var w = Walls.Up("glass-window", "dark", null, ("p1", "picture", "a.png", Walls.Png(Green)), ("p2", "picture", "b.png", Walls.Png(Purple)));
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        w.Second("--test-surface=show:settings");
        Host.LogContains(() => w.Log, "levitate settings: frost", "the window has the picture under it", 15000);
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => (h = Win32.WindowsOf(w.Proc.Id, "Mantle Settings").FirstOrDefault()) != IntPtr.Zero, 5000), "the Settings window is up");
        Assert.IsTrue(GetWindowRect(h, out var r), "its place");
        var top = new Rectangle(r.Left + (r.Right - r.Left) / 2, r.Top + 5, 4, 4);   // the empty strip over everything in it
        Assert.IsTrue(Host.Until(() => Walls.At(top) is var c && c.G > c.R + 5 && c.G > c.B + 5, 8000), $"the green comes through the window, the screen has {Walls.At(top)}:\n{Glass(w)}");

        int Shows() => w.Log.Split("glass: the glass now shows").Length - 1;
        w.Second("--test-theme=light");
        Host.LogContains(() => w.Log, "mantle: test-theme light: ok", "the theme is light", 8000);
        int before = Shows();
        w.Do("set p2");
        w.Is("picture running p2 loaded 1", "the other one took over");
        Assert.AreEqual(before, Shows(), "in light nothing asks for the wallpaper's picture:\n" + Glass(w));

        w.Second("--test-theme=dark");
        Assert.IsTrue(Host.Until(() => Shows() > before, 10000), "dark again: a fresh picture is asked for:\n" + Glass(w));
        Assert.IsTrue(Host.Until(() => Walls.At(top) is var c && c.R > c.G + 5 && c.B > c.G + 5, 10000), $"and it is the new wallpaper's, the screen has {Walls.At(top)}:\n{Glass(w)}");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);

    [TestMethod]
    public void The_wallpaper_is_shared_with_its_fit_and_Windows_is_left_alone()
    {
        string windows = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-walls-windows-" + Guid.NewGuid().ToString("N")[..6] + ".png");
        File.WriteAllBytes(windows, Walls.Png(Red));   // stands for Windows' own picture, which a test never reads
        try {
            using var w = Walls.Up("shared", "dark", new Dictionary<string, string> { ["MANTLE_TEST_WALLPAPER"] = windows }, ("p1", "picture", "a.png", Walls.Png(Green, 300, 900)));
            var first = Shared(w, r => (string?)r["ok"]?.ToJsonString() == "true", "with none picked, Windows' own picture is shared");
            Near(first, 0.5, Red, "Windows' own");

            w.Do("set p1");
            w.Is("picture running p1 loaded 1", "the picture is on the desktop");
            var mine = Shared(w, r => (string?)r["id"] == "p1", "the wallpaper of the library is shared");
            Near(mine, 0.5, Green, "the wallpaper");
            Near(mine, 0.03, Green, "it fills the width: Fit is Cover");
            byte[] file = File.ReadAllBytes((string)mine["still"]!);
            int table = file.AsSpan().IndexOf(new byte[] { 0xFF, 0xDB });   // a JPEG's first number table: its first step is 3 at quality 90
            Assert.IsTrue(table > 0 && file[table + 5] == 3, $"the still is a JPEG of quality 90, its first step is {(table > 0 ? file[table + 5] : -1)}");
            Host.LogContains(() => w.Log, "Test run: Windows' wallpaper is left alone", "Windows is not changed", 8000);
            Host.LogContains(() => w.Log, "Test run: the lock screen is left alone", "nor the lock screen", 8000);
            Rectangle bar = Island(w);
            Assert.IsTrue(Host.Until(() => Walls.At(bar) is var c && c.G > c.R + 5 && c.G > c.B + 5, 12000), $"it lies under the dark glass too, the screen has {Walls.At(bar)}:\n{Glass(w)}");

            string before = (string)mine["still"]!;
            w.Do("prop p1 scaler 2");
            var fitted = Shared(w, r => (string?)r["id"] == "p1" && (string?)r["still"] != before, "another fit is another picture");
            Near(fitted, 0.5, Green, "the middle");
            using var jpg = new Bitmap((string)fitted["still"]!);
            Color edge = jpg.GetPixel((int)(jpg.Width * 0.03), jpg.Height / 2);
            Assert.IsFalse(Walls.Near(edge, Green, 40), $"Contain: a tall picture leaves the sides free, there is {edge}");
        } finally { try { File.Delete(windows); } catch (IOException) { } }
    }

    static string Glass(Walls w) => string.Join('\n', w.Log.Split('\n').Where(l => l.Contains("glass") || l.Contains("levitate") || l.Contains("desktop:")).TakeLast(25));

    /// look.json's desktop record of this run, once it is as wanted.
    static JsonObject Shared(Walls w, Func<JsonObject, bool> want, string why)
    {
        string file = Path.Combine(w.Ud, "look-sync", "look.json");
        var got = Host.Until(() => {
            try {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonNode.Parse(fs)?["desktop"] is JsonObject r && want(r) && (string?)r["still"] is { } s && File.Exists(s) ? r : null;
            } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
        }, 25000);
        Assert.IsNotNull(got, why + ":\n" + Glass(w));
        return got!;
    }

    static void Near(JsonObject record, double x, Color want, string why)
    {
        using var jpg = new Bitmap((string)record["still"]!);
        Color c = jpg.GetPixel((int)(jpg.Width * x), jpg.Height / 2);
        Assert.IsTrue(Walls.Near(c, want, 10), $"{why}: the shared still has {c} there, wanted {want}");
    }

    /// Where the bar's right island is on the screen, from its own log line (DIP on the monitor).
    static Rectangle Island(Walls w)
    {
        var m = Host.Until(() => Regex.Matches(w.Log, @"levitate bar right island: frost [^\r\n]*?: (\d+)x(\d+) DIP at \((-?\d+), (-?\d+)\) on (\d+)x(\d+)").LastOrDefault(), 12000);
        Assert.IsNotNull(m, "the bar's island never took the picture:\n" + Glass(w));
        double N(int i) => double.Parse(m!.Groups[i].Value, CultureInfo.InvariantCulture);
        double s = Walls.ScreenW / N(5);
        return Rectangle.Inflate(new Rectangle((int)(N(3) * s), (int)(N(4) * s), (int)(N(1) * s), (int)(N(2) * s)), -6, -6);
    }
}
