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
        FlaUI.Core.Capturing.Capture.Rectangle(band).ToFile(png);
        Assert.IsTrue(File.Exists(png) && new FileInfo(png).Length > 0, "the picture was not written: " + png);
        Console.WriteLine($"picture: {png} ({band.Width}x{band.Height} px, {kind} still {file}, {theme})");
        Assert.IsFalse(app.Proc.HasExited, "the app exited while the picture was taken");
    }
}
