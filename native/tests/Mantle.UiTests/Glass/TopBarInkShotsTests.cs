using System.Drawing;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>
/// Lane r19-topbar-stats (the EM t_72eab1): pictures of the bare top bar with its per-item ink, over two PUBLIC stand-in
/// stills from the repo's own assets/backgrounds (Unsplash License, assets/backgrounds/CREDITS.md), one bright and one
/// dark, in both themes, at the look-sync seed Dim 0.20. Never the owner's wallpaper, APPDATA, Pictures or Desktop: the
/// still is handed through a throwaway LOOK_SYNC_DIR. Each picture is the top bar's band cropped from the screen and lands
/// in the UI output folder (Host.OutDir: native/out/ui) as topbar-ink-&lt;bright|dark&gt;-&lt;theme&gt;.png.
/// The bright one is fog-flow (its top strip, cover-fit to 1920 x 1080: luma 174-228), the dark one night-fjord (18-68).
/// Checks: the bar painted that still at Dim 0.20 with no raise, the ink was decided over it, nothing is levitated.
/// </summary>
public sealed partial class GlassTests
{
    [TestMethod]
    [DataRow("bright", "fog-flow.jpg", "light")]
    [DataRow("bright", "fog-flow.jpg", "dark")]
    [DataRow("dark", "night-fjord.jpg", "light")]
    [DataRow("dark", "night-fjord.jpg", "dark")]
    public void Top_bar_ink_pictures_over_a_public_bright_and_dark_still_in_both_themes(string kind, string file, string theme)
    {
        FrameProbe.CursorAway();
        string still = Path.Combine(Host.RepoRoot, "assets", "backgrounds", file);
        Assert.IsTrue(File.Exists(still), "the public stand-in still is missing: " + still);
        string dir = FrameProbe.NewDir("ink-" + kind + "-" + theme);
        string lookDir = Path.Combine(Path.GetTempPath(), "mantle-ink-" + kind + "-" + theme + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(lookDir);
        string esc = still.Replace("\\", "\\\\");
        File.WriteAllText(Path.Combine(lookDir, "look.json"),
            "{\"schema\":1,\"rev\":3,\"writer\":{\"app\":\"quartz\",\"pid\":1,\"at\":\"2026-11-28T00:00:00.000Z\"},\"look\":{" +
            "\"glass\":{\"v\":{\"dark\":{\"dim\":0.2,\"panel\":0},\"light\":{\"dim\":0.2,\"panel\":0},\"render\":\"picture\"},\"rev\":2,\"by\":\"quartz\"}}," +
            "\"desktop\":{\"rev\":3,\"ok\":true,\"id\":\"test:" + kind + "\",\"type\":\"picture\",\"title\":\"" + kind + "\",\"still\":\"" + esc + "\",\"by\":\"mantle\"}}");
        var env = new Dictionary<string, string> { ["LOOK_SYNC_DIR"] = lookDir, ["MANTLE_TEST_GLASS"] = "", ["MANTLE_TEST_TOPBAR"] = "app=npp&stats=ok", ["MANTLE_TEST_HOVER"] = "1" };
        using var app = BarApp.Launch("ink-" + kind + "-" + theme + "-" + Guid.NewGuid().ToString("N")[..4], theme: theme, wait: false, env: env, extra: new[] { "--bench-out=" + dir });
        int pid = app.Proc.Id;
        Host.Started(() => FrameProbe.Log(dir));
        Host.LogContains(() => FrameProbe.Log(dir), "topbar: shown (", "the top bar was never shown", 20000);
        IntPtr bar = Host.Until(() => FrameProbe.Find(pid, "Mantle top bar") is var h && FrameProbe.Showing(h) ? (object)h : null, 5000) is IntPtr b ? b : IntPtr.Zero;
        Assert.AreNotEqual(IntPtr.Zero, bar, "no top bar window:\n" + Tail(dir));
        Host.LogContains(() => FrameProbe.Log(dir), "glass top bar: painted the desktop still", "the top bar did not paint the stand-in still:\n" + Tail(dir), 10000);
        StringAssert.Matches(FrameProbe.Log(dir), new Regex(@"glass top bar: painted the desktop still [^\r\n]*tint " + theme + @" 0\.20 \(the ground: Dim only, no raise\)"));
        Host.LogContains(() => FrameProbe.Log(dir), "topbar: ink (", "the top bar never decided its items' ink over the still:\n" + Tail(dir), 8000);
        StringAssert.DoesNotMatch(FrameProbe.Log(dir), new Regex(@"levitate top bar "), "the top bar laid levitated layers");
        foreach (Match m in Regex.Matches(FrameProbe.Log(dir), @"topbar: ink[^\r\n]*")) Console.WriteLine(m.Value);
        Thread.Sleep(600);   // the re-draw after a side change has landed

        Assert.IsTrue(FrameProbe.GetWindowRect(bar, out var r), "no top bar rect");
        var band = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        string png = Path.Combine(Host.OutDir, "topbar-ink-" + kind + "-" + theme + ".png");
        var shot = FlaUI.Core.Capturing.Capture.Rectangle(band);
        shot.ToFile(png);
        Assert.IsTrue(File.Exists(png) && new FileInfo(png).Length > 0, "the picture was not written: " + png);
        Console.WriteLine($"picture: {png} ({band.Width}x{band.Height} px, {kind} still {file}, {theme})");

        // Every item's PAINTED ink, read from this shot, must not be beaten by the other side by the hysteresis or more
        // (the CEO's review of rebuild 1, t_cc3a28: dark-light passed while every item wore the dark ink on a dark ground).
        var ids = Regex.Matches(FrameProbe.Log(dir), @"(topbar\.[a-z0-9.]+) (?:light|dark)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.IsTrue(ids.Count > 0, "no item ids in the ink line:\n" + Tail(dir));
        var win = Host.Uia.FromHandle(bar);
        var bad = new List<string>();
        int seen = 0;
        foreach (var id in ids)
        {
            var el = win.FindFirstDescendant(cf => cf.ByAutomationId(id));
            if (el == null) continue;
            var ir = el.BoundingRectangle;
            int x0 = Math.Max(0, ir.Left - band.Left), x1 = Math.Min(band.Width, ir.Right - band.Left);
            if (x1 - x0 < 4) continue;
            var v = ShotInk(shot.Bitmap, x0, x1);
            seen++;
            Console.WriteLine($"ink seen: {id} {v.Painted} (light {v.Light:0.00}:1, dark {v.Dark:0.00}:1)");
            if (v.Painted == null) { bad.Add(id + ": no ink could be seen on it (the ink matches its ground)"); continue; }
            double mine = v.Painted == "light" ? v.Light : v.Dark, other = v.Painted == "light" ? v.Dark : v.Light;
            if (other - mine >= ShotHyst) bad.Add($"{id}: wears the {v.Painted} ink at {mine:0.00}:1 but the other side reads {other:0.00}:1");
        }
        Assert.IsTrue(seen > 0, "no item could be found on the bar to check its ink");
        Assert.AreEqual(0, bad.Count, $"{kind} still, {theme} theme: items wear the worse ink:\n" + string.Join("\n", bad));
        Assert.IsFalse(app.Proc.HasExited, "the app exited while the picture was taken");
    }

    // ---- reading an item's ink from a shot (no Mantle.Core here: the contract's inks and the WCAG sums written out)

    const double ShotHyst = 0.5;   // TopBarInk.Hyst: a side is kept within this, so only a bigger loss is a fault
    static readonly (int R, int G, int B) ShotLight = (0xEE, 0xF6, 0xF7), ShotDark = (0x0F, 0x1E, 0x21);

    /// Columns [x0, x1) of the bar shot: the GROUND is the top 3 and bottom 3 rows (no glyph reaches them on the 28 DIP
    /// bar), the INK the middle half. The painted side is the ink whose near-colour share grows most from the ground rows
    /// to the middle rows (null when neither grows by 1 % : nothing readable was painted). Each side's figure is the
    /// contract's: per ground sample the contrast of that ink over it, then the worst tenth (ceil(n / 10)-th lowest).
    static (string? Painted, double Light, double Dark) ShotInk(Bitmap bmp, int x0, int x1)
    {
        int h = bmp.Height;
        var ground = new List<Color>();
        foreach (int y in new[] { 0, 1, 2, h - 3, h - 2, h - 1 })
            for (int x = x0; x < x1; x++) ground.Add(bmp.GetPixel(x, y));
        var mid = new List<Color>();
        for (int y = h / 4; y < h - h / 4; y++)
            for (int x = x0; x < x1; x++) mid.Add(bmp.GetPixel(x, y));
        double dl = ShotNear(mid, ShotLight) - ShotNear(ground, ShotLight), dd = ShotNear(mid, ShotDark) - ShotNear(ground, ShotDark);
        string? painted = Math.Max(dl, dd) < 0.01 ? null : dl >= dd ? "light" : "dark";
        return (painted, ShotFigure(ground, ShotLight), ShotFigure(ground, ShotDark));
    }

    static double ShotNear(List<Color> px, (int R, int G, int B) ink) =>
        px.Count == 0 ? 0 : px.Count(c => Math.Sqrt(ShotSq(c.R - ink.R) + ShotSq(c.G - ink.G) + ShotSq(c.B - ink.B)) < 40) / (double)px.Count;

    static double ShotSq(double v) => v * v;

    static double ShotFigure(List<Color> ground, (int R, int G, int B) ink)
    {
        double li = ShotLum(ink.R, ink.G, ink.B);
        var c = ground.Select(g => { double lg = ShotLum(g.R, g.G, g.B); return (Math.Max(li, lg) + 0.05) / (Math.Min(li, lg) + 0.05); }).OrderBy(v => v).ToArray();
        return c.Length == 0 ? double.NaN : c[Math.Max(0, (int)Math.Ceiling(c.Length / 10.0) - 1)];
    }

    static double ShotLum(double r, double g, double b) => 0.2126 * ShotLin(r) + 0.7152 * ShotLin(g) + 0.0722 * ShotLin(b);

    static double ShotLin(double v) { v /= 255; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
}
