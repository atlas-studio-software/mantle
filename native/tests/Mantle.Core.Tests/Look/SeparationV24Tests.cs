using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Mantle.Core.Look.Levitate;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// <summary>
/// look-sync v2.4 "continuous separation" (CONTRACT "2026-11-28: v2.4: continuous separation", IN FORCE at look-sync
/// fa53d5f; the CEO t_04d046 via the EM t_88de4a). separation-v24.json next to this file is look-sync's
/// test/fixtures/separation-v24.json at fa53d5f, byte for byte (rev 2, 161 cases, git blob c27488b7; written by look-sync's
/// separation-v24.gen.js from its own separation(), so it is the reference, not an independent check): alpha and sep
/// exactly, S within 1e-6. The other facts are look-sync's test/separation-v24.test.js at fa53d5f, ported: the bound,
/// Quartz's cliffs, the two-tone known limit, v2.3 outside the bands, and text contrast first.
/// </summary>
public class SeparationV24Tests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static JsonDocument Load(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Here(), name)));

    /// The v2.3 vectors v2.4 changes on purpose (CONTRACT v2.4 "What changes (7 v2.3 vectors)"), theme + ": " + name.
    internal static readonly string[] Changed =
    {
        "dark: SEPARATION.md worked example #1E3A3E", "dark: SEPARATION.md worked example #2D3C42", "dark: grey 128 at Dim 0.5",
        "dark: seeded random 1", "dark: seeded random 2", "light: grey 230 at Dim 0.2",
        "dark: SEPARATION.md second fallback: 34 x #101418 + 6 x #9AA4AC at Dim 0",
    };

    const double StepA = 0.04, StepS = 0.02, Eps = 1e-9;
    /// Dim 0 .. .80 every .05, as look-sync's test writes it: Math.round(i * 5) / 100.
    static readonly double[] Dims = Enumerable.Range(0, 17).Select(i => i * 5 / 100.0).ToArray();
    static double[][] Grey(int g) => Enumerable.Range(0, 40).Select(_ => new double[] { g, g, g }).ToArray();
    static double[][] TwoTone(int n, int spot, int g) => Enumerable.Range(0, 40).Select(i => i < n ? new double[] { spot, spot, spot } : new double[] { g, g, g }).ToArray();

    static double[][] Samples(JsonElement v) =>
        v.GetProperty("samples").EnumerateArray().Select(s => s.EnumerateArray().Select(c => c.GetDouble()).ToArray()).ToArray();

    [Fact]
    public void Every_shared_v24_vector_passes_all_161()
    {
        using var doc = Load("separation-v24.json");
        var root = doc.RootElement;
        Assert.Equal("2", root.GetProperty("rev").GetRawText());   // v24's generator writes rev as a number
        var sep = root.GetProperty("separate");
        Assert.Equal(Separate.Target, sep.GetProperty("target").GetDouble());
        Assert.Equal(Separate.SplitDark, sep.GetProperty("splitDark").GetDouble());
        Assert.Equal(Separate.SplitLight, sep.GetProperty("splitLight").GetDouble());
        Assert.Equal(Separate.Step, sep.GetProperty("step").GetDouble());
        Assert.Equal(Separate.Max, sep.GetProperty("max").GetDouble());
        Assert.Equal(Separate.BandDark, sep.GetProperty("bandDark").GetDouble());
        Assert.Equal(Separate.BandLight, sep.GetProperty("bandLight").GetDouble());
        Assert.Equal(Separate.BandCheck, sep.GetProperty("bandCheck").GetDouble());
        Assert.Equal(Separate.BandGain, sep.GetProperty("bandGain").GetDouble());
        Assert.Equal(9, sep.EnumerateObject().Count());   // no constant the port does not have
        var vectors = root.GetProperty("vectors").EnumerateArray().ToArray();
        Assert.Equal(161, vectors.Length);
        int passed = 0, v23 = 0, band = 0;
        var fails = new List<string>();
        foreach (var v in vectors) {
            string theme = v.GetProperty("theme").GetString()!, name = v.GetProperty("name").GetString()!;
            string at = theme + ": " + name;
            var r = Legibility.Separation(Samples(v), v.GetProperty("dim").GetDouble(), theme);
            double wantAlpha = v.GetProperty("alpha").GetDouble(), wantSep = v.GetProperty("sep").GetDouble(), wantS = v.GetProperty("S").GetDouble();
            if (r.Alpha != wantAlpha) fails.Add($"{at} alpha: want {wantAlpha}, got {r.Alpha}");
            if (r.Sep != wantSep) fails.Add($"{at} sep: want {wantSep}, got {r.Sep}");
            if (!(r.S.HasValue && Math.Abs(r.S.Value - wantS) <= 1e-6)) fails.Add($"{at} S: want {wantS}, got {r.S}");
            Assert.Equal(Separate.RgbFor(theme), r.SepRgb);
            passed++;
            if (name.StartsWith("v2.3: ", StringComparison.Ordinal)) v23++; else if (name.StartsWith("band", StringComparison.Ordinal)) band++;
        }
        Assert.True(fails.Count == 0, fails.Count + " of 161 vectors failed:\n" + string.Join("\n", fails));
        Assert.Equal((161, 76, 85), (passed, v23, band));
    }

    /// The 7 v2.3 vectors v2.4 changes: each differs from its v2.3 answer and is exactly v2.4's (alpha, sep, S rounded).
    [Theory]
    [InlineData("dark", "SEPARATION.md worked example #1E3A3E", 0.0, 0.08, 1.275849)]
    [InlineData("dark", "SEPARATION.md worked example #2D3C42", 0.04, 0.06, 1.168411)]
    [InlineData("dark", "SEPARATION.md second fallback: 34 x #101418 + 6 x #9AA4AC at Dim 0", 0.72, 0.04, 1.037268)]
    [InlineData("dark", "grey 128 at Dim 0.5", 0.28, 0.0, 1.256076)]
    [InlineData("dark", "seeded random 1", 0.16, 0.02, 1.109545)]
    [InlineData("dark", "seeded random 2", 0.0, 0.04, 1.125696)]
    [InlineData("light", "grey 230 at Dim 0.2", 0.24, 0.04, 1.077547)]
    public void The_7_changed_v23_vectors_take_their_v24_answer(string theme, string name, double alpha, double sep, double s)
    {
        Assert.Contains(theme + ": " + name, Changed);
        using var doc = Load("separation-v23.json");
        var v = doc.RootElement.GetProperty("vectors").EnumerateArray().Single(x => x.GetProperty("theme").GetString() == theme && x.GetProperty("name").GetString() == name);
        var r = Legibility.Separation(Samples(v), v.GetProperty("dim").GetDouble(), theme);
        Assert.True(r.Alpha != v.GetProperty("alpha").GetDouble() || r.Sep != v.GetProperty("sep").GetDouble(), name + " should change from v2.3");
        Assert.Equal(alpha, r.Alpha);
        Assert.Equal(sep, r.Sep);
        Assert.True(Math.Abs(r.S!.Value - s) <= 1e-6, $"{name} S: want {s}, got {r.S}");
    }

    [Fact]
    public void Outside_the_bands_v24_is_v23_exactly_69_of_76()
    {
        using var doc = Load("separation-v23.json");
        int same = 0, changed = 0;
        foreach (var v in doc.RootElement.GetProperty("vectors").EnumerateArray()) {
            string theme = v.GetProperty("theme").GetString()!, key = theme + ": " + v.GetProperty("name").GetString();
            var r = Legibility.Separation(Samples(v), v.GetProperty("dim").GetDouble(), theme);
            if (Changed.Contains(key)) { Assert.True(r.Alpha != v.GetProperty("alpha").GetDouble() || r.Sep != v.GetProperty("sep").GetDouble(), key + " should change"); changed++; continue; }
            Assert.True(r.Alpha == v.GetProperty("alpha").GetDouble(), key + " alpha");
            Assert.True(r.Sep == v.GetProperty("sep").GetDouble(), key + " sep");
            Assert.True(Math.Abs(r.S!.Value - v.GetProperty("S").GetDouble()) <= 1e-6, key + " S");
            same++;
        }
        Assert.Equal((69, 7), (same, changed));
    }

    /// THE BOUND: over every flat grey 0..255, Dim 0..80 every .05 and both themes, one grey of picture moves the film by at
    /// most .04 and the lift / shade by at most .02.
    [Fact]
    public void The_bound_one_grey_moves_the_film_at_most_04_and_the_lift_or_shade_at_most_02()
    {
        double worstA = 0, worstS = 0;
        foreach (var t in new[] { "dark", "light" })
            foreach (var d in Dims) {
                SeparationResult? p = null;
                for (int g = 0; g <= 255; g++) {
                    var r = Legibility.Separation(Grey(g), d, t);
                    if (p != null) {
                        string at = $"{t} Dim {d} grey {g - 1}->{g}: {p.Alpha}/{p.Sep} -> {r.Alpha}/{r.Sep}";
                        Assert.True(Math.Abs(r.Alpha - p.Alpha) <= StepA + Eps, at);
                        Assert.True(Math.Abs(r.Sep - p.Sep) <= StepS + Eps, at);
                        worstA = Math.Max(worstA, Math.Abs(r.Alpha - p.Alpha)); worstS = Math.Max(worstS, Math.Abs(r.Sep - p.Sep));
                    }
                    p = r;
                }
            }
        Assert.True(worstA > 0 && worstS > 0, "the sweep never moved");
    }

    [Theory]
    [InlineData("dark", 65, 66)]
    [InlineData("light", 244, 245)]
    public void The_cliffs_Quartz_found_at_Dim_020_are_gone(string theme, int a, int b)
    {
        var p = Legibility.Separation(Grey(a), 0.2, theme);
        var r = Legibility.Separation(Grey(b), 0.2, theme);
        Assert.True(Math.Abs(r.Alpha - p.Alpha) <= StepA + Eps && Math.Abs(r.Sep - p.Sep) <= StepS + Eps,
            $"{theme} {a}->{b}: {p.Alpha}/{p.Sep} -> {r.Alpha}/{r.Sep}");
    }

    /// Two-tone pictures: the film never moves by more than .04 per grey; a lift step above .02 happens only on a full .72
    /// film, and there are exactly 6 of them, worst .04 (CONTRACT v2.4 "Known limit: 6 steps, worst .04 lift").
    [Fact]
    public void Two_tone_pictures_keep_the_film_bound_and_the_known_limit_is_6_lift_steps_of_at_most_04()
    {
        int sepJumps = 0; double worstS = 0;
        foreach (var t in new[] { "dark", "light" })
            foreach (var d in new[] { 0.0, 0.2, 0.5 })
                foreach (var spot in new[] { 0, 64, 128, 192, 255 })
                    foreach (var n in new[] { 2, 4, 6, 12, 19 }) {
                        SeparationResult? p = null;
                        for (int g = 0; g <= 255; g++) {
                            var r = Legibility.Separation(TwoTone(n, spot, g), d, t);
                            if (p != null) {
                                Assert.True(Math.Abs(r.Alpha - p.Alpha) <= StepA + Eps, $"{t} Dim {d} {n}x{spot} grey {g}");
                                double ds = Math.Abs(r.Sep - p.Sep);
                                if (ds > StepS + Eps) { sepJumps++; Assert.Equal(LevitateTokens.FilmCap, Math.Max(r.Alpha, p.Alpha)); }
                                worstS = Math.Max(worstS, ds);
                            }
                            p = r;
                        }
                    }
        Assert.Equal(6, sepJumps);
        Assert.True(worstS <= 2 * StepS + Eps, "worst lift step " + worstS);
    }

    /// Text contrast still wins: where the check itself held the guard sample at its target, the finished island does too.
    [Fact]
    public void The_guard_sample_never_crosses_the_check_target_where_the_check_held_it()
    {
        static double[] One(double[] c, double a, (byte R, byte G, byte B) k) => new[] { c[0] * (1 - a) + k.R * a, c[1] * (1 - a) + k.G * a, c[2] * (1 - a) + k.B * a };
        static double Lum(double[] c) => Legibility.L(new Rgb(c[0], c[1], c[2]));
        foreach (var t in new[] { "dark", "light" })
            foreach (var d in new[] { 0.0, 0.2, 0.5 })
                foreach (var (n, spot) in new[] { (0, 0), (6, 255), (6, 0), (19, 128) })
                    for (int g = 0; g <= 255; g += 3) {
                        var s = TwoTone(n, spot, g);
                        var r = Legibility.Separation(s, d, t);
                        var seen = s.Select(c => c.Select(v => v * (1 - d)).ToArray()).Select((c, i) => (c, l: Lum(c), i)).ToList();
                        var sorted = t == "light"
                            ? seen.OrderBy(x => x.l).ThenBy(x => x.i).ToList()
                            : seen.OrderByDescending(x => x.l).ThenBy(x => x.i).ToList();
                        var guard = sorted[4].c;
                        var f = Legibility.FilmRgb(t);
                        double l0 = Lum(One(guard, Legibility.LiftAlpha(s, d, t), f)), l = Lum(One(One(guard, r.Alpha, f), r.Sep, r.SepRgb));
                        string at = $"{t} {d} {n}x{spot} {g}";
                        if (t == "light") { if (l0 >= LevitateTokens.LightFilmTarget) Assert.True(l >= LevitateTokens.LightFilmTarget - 1e-12, at); }
                        else if (l0 <= LevitateTokens.FilmTarget) Assert.True(l <= LevitateTokens.FilmTarget + 1e-12, at);
                    }
    }

    [Fact]
    public void The_band_constants_are_the_contracts()
    {
        Assert.Equal((0.5, 0.1, 0.12, 0.2), (Separate.BandDark, Separate.BandLight, Separate.BandCheck, Separate.BandGain));
        Assert.Equal(0.0585, Separate.SplitDark * (1 + Separate.BandDark), 12);   // the dark band's far edge
        Assert.Equal(0.45, Separate.SplitLight - Separate.BandLight, 12);         // the light band's far edge
    }
}
