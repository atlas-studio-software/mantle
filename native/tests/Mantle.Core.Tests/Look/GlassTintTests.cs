using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.App.Shell.Glass;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// <summary>
/// Lane r18-topbar-islands: look-sync v2 "The ground has no raise". Mantle.App/Shell/Glass/GlassTint.cs is compiled into
/// this project as a link (it is pure C#), so these tests run the app's own tint decision: the top bar's strip (the ground)
/// is exactly Dim in rgb(9, 10, 11) on any still and the native guard is never asked; every other GlassLayer user keeps the guard's
/// raise and the wash colours; and only TopBarSurface passes the ground option.
/// </summary>
public class GlassTintTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string AppDir => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App"));

    /// A bright, even still (BGRA): white ink would not read on it at Dim, so the guard raises the tint over it.
    static GuardRows Bright(bool dark, out byte[] bgra, int w = 480, int h = 300)
    {
        bgra = new byte[w * h * 4];
        for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 232; bgra[i + 1] = 236; bgra[i + 2] = 238; bgra[i + 3] = 255; }
        return NativeGuard.Rows(bgra, w, h, 1, dark);
    }

    static WashResult Shared(double dim) => new(dim, "auto", false, false, "no desktop picture from Mantle", dim, null, "Automatic: " + dim.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void The_top_bar_ground_on_a_bright_still_is_exactly_Dim_and_the_guard_is_not_asked()
    {
        var rows = Bright(true, out _);
        var shared = Shared(0.30);
        int asked = 0;
        Func<WashResult> raise = () => { asked++; return NativeGuard.ForWindow(shared, rows, 0, 28); };
        // the premise: over this still the guard raises a window's tint (the seam: 0.30 raised to well over Dim)
        Assert.True(NativeGuard.ForWindow(shared, rows, 0, 28).Alpha > 0.30 + 1e-9);
        var g = GlassTint.For(shared, true, raise);
        Assert.Equal(0.30, g.Alpha);
        Assert.Equal(0.30, g.Dim);
        Assert.False(g.Raised);
        Assert.False(g.Guarded);
        Assert.Equal("auto", g.Mode);
        Assert.Equal(GlassTint.GroundWords, g.Text);
        Assert.Equal("the ground: Dim only, no raise", g.Text);
        Assert.Equal(0, asked);
    }

    [Theory]
    [InlineData(0.20)]
    [InlineData(0.30)]
    [InlineData(0.55)]
    [InlineData(0.90)]
    public void The_ground_is_Dim_in_both_themes_even_when_the_shared_wash_is_raised(double dim)
    {
        foreach (bool dark in new[] { true, false }) {
            var rows = Bright(dark, out _);
            // a shared answer already raised (a published top band): the ground still takes Dim, not the raise
            var raised = new WashResult(Math.Min(0.88, dim + 0.2), "auto", true, true, "raised", dim, null, "Automatic: raised");
            Assert.Equal(dim, GlassTint.For(raised, true, () => NativeGuard.ForWindow(raised, rows, 0, 28)).Alpha);
            var manual = new WashResult(dim, "manual", false, false, "Dim is set by hand", dim, null, "Manual");
            Assert.Equal(dim, GlassTint.For(manual, true, null).Alpha);
            Assert.Equal("manual", GlassTint.For(manual, true, null).Mode);
        }
    }

    [Fact]
    public void A_non_island_GlassLayer_user_on_the_same_bright_still_keeps_the_guards_raise()
    {
        var rows = Bright(true, out _);
        var shared = Shared(0.30);
        // a pop-up 300 DIP tall lower down: its own band, raised as before
        var want = NativeGuard.ForWindow(shared, rows, 40, 300);
        var w = GlassTint.For(shared, false, () => NativeGuard.ForWindow(shared, rows, 40, 300));
        Assert.True(w.Alpha > 0.30 + 1e-9, $"the pop-up's tint {w.Alpha:0.00} was not raised over a bright still");
        Assert.Equal(want, w);
        Assert.True(w.Raised);
        // the top bar's old band (140 DIP at the top) raises too: what the ground no longer takes
        Assert.True(GlassTint.For(shared, false, () => NativeGuard.ForWindow(shared, rows, 0, 28)).Alpha > 0.30 + 1e-9);
        // no picture yet: the shared answer as it is
        Assert.Same(shared, GlassTint.For(shared, false, null));
    }

    [Fact]
    public void The_ground_is_the_wash_in_both_themes_and_every_other_layer_keeps_the_wash_colours()
    {
        Assert.Equal(((byte)9, (byte)10, (byte)11), GlassTint.Rgb(true, true, LookHost.DarkBar, LookHost.LightFill));
        Assert.Equal(((byte)9, (byte)10, (byte)11), GlassTint.Rgb(true, false, LookHost.DarkBar, LookHost.LightFill));
        Assert.Equal(((byte)9, (byte)10, (byte)11), GlassTint.Rgb(false, true, LookHost.DarkBar, LookHost.LightFill));
        Assert.Equal(((byte)255, (byte)255, (byte)255), GlassTint.Rgb(false, false, LookHost.DarkBar, LookHost.LightFill));
    }

    /// The bar over a black, a white and a middle picture is what Helm and Quartz paint there: picture x (1 - Dim) +
    /// rgb(9, 10, 11) x Dim, laid in 8 bits, in both themes; and the ink reads that same ground.
    [Theory]
    [InlineData(0.20, 2, 2, 2)]
    [InlineData(0.30, 3, 3, 3)]
    [InlineData(0.90, 8, 9, 10)]
    public void The_ground_at_Dim_is_the_apps_colour_and_the_ink_reads_it(double dim, int r, int g, int b)
    {
        foreach (bool dark in new[] { true, false }) {
            var tint = GlassTint.For(Shared(dim), true, null);
            var c = GlassTint.Rgb(true, dark, LookHost.DarkBar, LookHost.LightFill);
            double a = NativeGuard.Alpha8(tint.Alpha);
            (int, int, int) Lay(int p) => ((int)Math.Round(p * (1 - a) + c.R * a), (int)Math.Round(p * (1 - a) + c.G * a), (int)Math.Round(p * (1 - a) + c.B * a));
            Assert.Equal((r, g, b), Lay(0));
            foreach (int p in new[] { 0, 128, 255 }) {
                var ink = InkGround.Flat(new Rgb(p, p, p), 40).Under(0, 40, a);
                Assert.All(ink, s => Assert.Equal(Lay(p), ((int)Math.Round(s.R), (int)Math.Round(s.G), (int)Math.Round(s.B))));
            }
        }
    }

    [Fact]
    public void The_islands_dim_layer_is_the_same_wash()
    {
        Assert.Equal((LevitateTokens.WashR, LevitateTokens.WashG, LevitateTokens.WashB), GlassTint.GroundRgb);
        Assert.Contains("_dim.Color = Rgba(LevitateTokens.WashR, LevitateTokens.WashG, LevitateTokens.WashB, dim);",
            File.ReadAllText(Path.Combine(AppDir, "Shell", "Levitate", "LevitatePanel.cs")));
    }

    /// Every `new GlassLayer(...)` call in Mantle.App, its whole argument text (parentheses balanced), by file.
    static List<(string File, string Call)> Calls()
    {
        var all = new List<(string, string)>();
        var start = new Regex(@"new\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)*GlassLayer\(");
        foreach (var f in Directory.GetFiles(AppDir, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)) {
            if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            string code = File.ReadAllText(f);
            foreach (Match m in start.Matches(code)) {
                int depth = 1, i = m.Index + m.Length;
                for (; i < code.Length && depth > 0; i++) { if (code[i] == '(') depth++; else if (code[i] == ')') depth--; }
                all.Add((Path.GetFileName(f), code.Substring(m.Index, i - m.Index)));
            }
        }
        return all;
    }

    [Fact]
    public void Only_TopBarSurface_passes_the_ground_option_and_GlassLayer_takes_its_tint_from_GlassTint()
    {
        var calls = Calls();
        // today's users: the top bar, pop-ups, the OSD, toasts and GlassBox (menus, desktop panes, the desktop menu)
        Assert.True(calls.Count >= 5, "found only " + calls.Count + " GlassLayer constructions: " + string.Join(", ", calls.Select(c => c.File)));
        var ground = calls.Where(c => Regex.IsMatch(c.Call, @"\bground\s*:\s*true\b")).Select(c => c.File).ToArray();
        Assert.Equal(new[] { "TopBarSurface.cs" }, ground);
        // no other user names the option at all (a positional true would slip past the check above)
        foreach (var c in calls.Where(c => c.File != "TopBarSurface.cs")) {
            Assert.DoesNotMatch(new Regex(@"\bground\b"), c.Call);   // a word: the OSD's and toasts' Background is not it
            Assert.False(Regex.IsMatch(c.Call, @",\s*true\s*\)\s*$"), c.File + " passes a bare true as the last GlassLayer argument: " + c.Call);
        }
        Assert.Contains(calls, c => c.File == "TopBarSurface.cs" && c.Call.Contains("\"top bar\"", StringComparison.Ordinal));
        string layer = File.ReadAllText(Path.Combine(AppDir, "Shell", "Glass", "GlassLayer.cs"));
        Assert.Contains("bool ground = false)", layer);
        Assert.Contains("GlassTint.For(shared, _ground, raise)", layer);
        Assert.Contains("GlassTint.Rgb(_ground, _dark, LookHost.DarkBar, LookHost.LightFill)", layer);
        // the guard is reached only through the raise GlassTint may skip
        Assert.Single(Regex.Matches(layer, @"NativeGuard\.ForWindow\("));
    }
}
