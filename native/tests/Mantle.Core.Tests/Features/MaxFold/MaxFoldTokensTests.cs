using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.MaxFold;
using Mantle.Core.Features.Unfold;
using Xunit;
using M = Mantle.Core.Features.MaxFold.MaxFoldTokens;

namespace Mantle.Core.Tests.Features.MaxFold;

// The tokens and config halves of lib/features/maxfold.test.js (realTokens, syntheticTokens, configChecks), case by case.
public class MaxFoldTokensTests
{
    static readonly MaxFoldNumbers Real = M.Read(UnfoldTokens.Text, UnfoldTokens.ThemeText);
    static void Near(double want, double? got, double eps = 1e-3) { Assert.NotNull(got); Assert.InRange(got!.Value, want - eps, want + eps); }

    [Fact]
    public void Mantles_own_tokens_need_no_fallback_and_give_the_quick_240_ms()
    {
        Assert.Empty(Real.Fallbacks);
        Assert.Equal(240, Real.Ms);
        Assert.Equal(UnfoldTokens.QuickMs, Real.Ms);
    }

    [Fact]
    public void The_curve_resolves_through_the_bars_spring_and_overshoots()
    {
        Assert.Equal("--unfold-in", Real.CurveFrom);
        Assert.Equal(41, Real.Curve.Length);
        Assert.Equal((0d, 0.0208, 1d), (Real.Curve[0], Real.Curve[1], Real.Curve[40]));
        Near(1.0151, Real.Curve.Max(), 1e-4);
    }

    [Fact]
    public void The_tint_and_the_blur_come_from_the_unfolds_own_names()
    {
        Assert.Equal(("--unfold-tint", new M.Rgb(0x44, 0x36, 0xE8)), (Real.TintFrom, Real.Tint));
        Assert.Equal("tokens", Real.BlurFrom);
        Near(0.0077, Real.BlurFrac, 1e-4);
    }

    [Fact]
    public void The_dark_root_is_kept_apart_from_the_plain_one()
    {
        const string css = ":root { --lg-acc: #4436E8 } :root[data-theme=\"dark\"] { --lg-acc: #9fb4cc }";
        Assert.Equal("#4436E8", M.RootVars(css)["--lg-acc"]);
        Assert.Equal("#9fb4cc", M.RootVars(css, sel => sel == ":root[data-theme=\"dark\"]")["--lg-acc"]);
    }

    [Fact]
    public void Empty_texts_fall_back_for_every_value_and_say_each_in_words()
    {
        var t = M.Read("", "");
        Assert.Equal((240, "fallback", "fallback", "fallback", 0.012), (t.Ms, t.CurveFrom, t.TintFrom, t.BlurFrom, t.BlurFrac));
        Assert.Equal(new M.Rgb(0x44, 0x36, 0xE8), t.Tint);
        Assert.Equal(4, t.Fallbacks.Count);
        Assert.All(t.Fallbacks, l => Assert.Contains(", so ", l));
        Assert.Equal((41, 0d, 1d), (t.Curve.Length, t.Curve[0], t.Curve[40]));
        Near(0.875, t.Curve[20]);
    }

    [Fact]
    public void Seconds_comments_other_rules_and_var_chains_are_read_as_css_reads_them()
    {
        const string unfold = """
            /* c { --unfold-quick-ms: 9999ms } */
            :root { --unfold-quick-ms: .3s; --unfold-quick-blur: 12px; --unfold-full-blur: 12px;
                    --unfold-in: var(--nope, var(--curve-b)); --unfold-tint: var(--brand); }
            .other { --unfold-quick-ms: 100ms; }
            """;
        const string theme = """
            :root { --curve-b: cubic-bezier(0, 0, .58, 1); --brand: rgb(10, 20, 30); --lg-acc: #fff; }
            :root[data-theme="dark"] { --brand: #000; }
            """;
        var t = M.Read(unfold, theme);
        Assert.Equal(300, t.Ms);
        Assert.Equal("--unfold-in", t.CurveFrom);
        Near(M.ParseCubicBezier("ease-out")![20], t.Curve[20]);
        Assert.Equal((0d, 1d), (t.Curve[0], t.Curve[40]));
        Assert.Equal(("--unfold-tint", new M.Rgb(10, 20, 30)), (t.TintFrom, t.Tint));
        Near(0.018, t.BlurFrac);   // equal blurs: capped by clamp(2q/f, .3, 1)
        Near(0.0054, M.Read(":root{--unfold-quick-blur:1px;--unfold-full-blur:100px}", "").BlurFrac);   // its floor
    }

    [Fact]
    public void Bad_values_fall_back_one_by_one_in_words()
    {
        var t = M.Read(":root{--unfold-quick-ms: fast; --unfold-in: bounce(1); --unfold-tint: notacolour; --unfold-quick-blur: 6em; --unfold-full-blur: 18px}",
            ":root{--m-spring: linear(0, 0.5 25%, 1); --lg-acc: #abc}");
        Assert.Equal(240, t.Ms);
        Assert.Contains(t.Fallbacks, l => l.Contains("--unfold-quick-ms is not a duration"));
        Assert.Equal("--m-spring", t.CurveFrom);
        Near(0.5, M.SampleCurve(t.Curve, 0.25));
        Near(0.75, M.SampleCurve(t.Curve, 0.625));
        Assert.Equal(("--lg-acc", new M.Rgb(0xaa, 0xbb, 0xcc)), (t.TintFrom, t.Tint));
        Assert.Equal(0.012, t.BlurFrac);
        Assert.Contains(t.Fallbacks, l => l.Contains("blur"));
    }

    [Theory]
    [InlineData(":root{--unfold-in: var(--loop-a)} :root{--loop-a: var(--loop-b); --loop-b: var(--loop-a)}")]
    [InlineData(":root{--unfold-in: var(--missing)}")]
    public void A_var_cycle_or_an_unknown_var_ends_in_the_fallback(string css) => Assert.Equal("fallback", M.Read(css, "").CurveFrom);

    [Theory]
    [InlineData(":root{--x:1} :root{--x:2}", "2")]
    [InlineData("@media (min-width: 1px) { :root { --x: 3; } }", "3")]
    [InlineData("html, :root { --x: 4 }", "4")]
    public void Later_nested_and_listed_roots_are_read(string css, string want) => Assert.Equal(want, M.RootVars(css)["--x"]);

    [Fact]
    public void Durations_and_pixels()
    {
        Assert.Equal(new int?[] { 240, 240, null, null, null }, new[] { "240ms", ".24s", "240", "5ms", "9s" }.Select(M.ParseMs));
        Assert.Equal(new double?[] { 6, 0, null, null }, new[] { "6px", "0", "6em", "-2px" }.Select(M.ParsePx));
    }

    [Fact]
    public void Colours_in_every_form_the_theme_uses_and_junk()
    {
        Assert.Equal(new M.Rgb(255, 255, 255), M.ParseColor("#fff"));
        Assert.Equal(new M.Rgb(68, 54, 232), M.ParseColor("#4436E8"));
        Assert.Equal(new M.Rgb(68, 54, 232), M.ParseColor("#4436e880"));
        foreach (string v in new[] { "rgb(1,2,3)", "rgba(1, 2, 3, .5)", "rgb(1 2 3 / 50%)" }) Assert.Equal(new M.Rgb(1, 2, 3), M.ParseColor(v));
        Assert.Null(M.ParseColor("rgb(300,0,0)"));
        Assert.Null(M.ParseColor("indigo"));
    }

    [Fact]
    public void Curves()
    {
        foreach (string v in new[] { "linear(0)", "linear(0, x, 1)", "linear(0, 0.5 2, 1)", "linear(0, 9, 1)", "ease" }) Assert.Null(M.ParseLinear(v));
        Assert.Equal(new[] { 0, 0.25, 0.5, 0.75, 1 }, M.ParseLinear("linear(0, 1)", 5));
        Assert.Equal(new[] { 0.2, 0.2, 0.2, 0.6, 1 }, M.ParseLinear("linear(0, 0.2 0% 50%, 1)", 5));
        Assert.Null(M.ParseCubicBezier("cubic-bezier(2,0,1,1)"));
        Assert.Null(M.ParseCubicBezier("cubic-bezier(0,0,1)"));
        var lin = M.ParseCubicBezier("linear", 5)!;
        for (int i = 0; i < 5; i++) Near(i / 4d, lin[i]);
        var pts = new[] { 0, 0.5, 1 };
        Assert.Equal(new[] { 0, 1, 0.5, 0, 1 }, new[] { 0, 1, 0.5, -1, 2 }.Select(p => M.SampleCurve(pts, p)));
        Near(0.25, M.SampleCurve(pts, 0.25));
        Near(0.875, M.SampleCurve(null, 0.5));   // a bad list samples the fallback curve
    }

    [Fact]
    public void The_config_off_is_just_off_and_on_carries_every_key_with_its_default()
    {
        Assert.Equal("{\"on\":false}", M.BuildConfig(Real, false, true).ToJsonString());
        var on = M.BuildConfig(Real, true, false);
        Assert.Equal(new[] { "on", "ms", "curve", "blurFrac", "tint", "baseMix", "innerDark", "darkCap", "strips", "cover", "holdMs" }, on.Select(k => k.Key));
        Assert.Equal((true, 240, 41, 0.0077), ((bool)on["on"]!, (int)on["ms"]!, on["curve"]!.AsArray().Count, (double)on["blurFrac"]!));
        Assert.Equal("{\"r\":68,\"g\":54,\"b\":232}", on["tint"]!.ToJsonString());
        Assert.Equal("0 0 0.32 24 left 300", string.Join(' ', new[] { "baseMix", "innerDark", "darkCap", "strips", "cover", "holdMs" }.Select(k => on[k]!.ToString())));
        Assert.True((bool)M.BuildConfig(Real, true, true)["invisible"]!);
    }

    [Fact]
    public void The_panel_moves_on_a_slow_start_and_a_strong_ease_out_unless_its_own_curve_is_named()
    {
        static double[] Curve(JsonObject o) => o["curve"]!.AsArray().Select(v => (double)v!).ToArray();
        var duo = M.DuoCurve();
        int mid = Array.FindIndex(duo, v => v >= 0.5);
        var cfg = M.BuildConfig(Real, true, false);
        Assert.Equal(duo, Curve(cfg));
        Assert.Equal((41, 0d, 1d), (duo.Length, duo[0], duo[40]));
        Assert.True(duo[4] < 0.05 && mid > 8 && mid < 20 && duo[30] > 0.95, $"{duo[4]} {mid} {duo[30]}");
        Assert.Equal(Real.Curve, Curve(M.BuildConfig(Real with { CurveFrom = "--unfold-quick-in" }, true, false)));
        cfg["curve"]!.AsArray()[0] = 99;   // the config's list is a copy
        Assert.Equal(0, M.DuoCurve()[0]);
        Assert.Equal(0, Real.Curve[0]);
    }
}
