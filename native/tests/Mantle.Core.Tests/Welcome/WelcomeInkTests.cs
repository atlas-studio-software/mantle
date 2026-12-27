using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Xunit;
using CoreAccent = Mantle.Core.Look.Accent;

namespace Mantle.Core.Tests.Welcome;

/// <summary>
/// WEL-049: every text on the welcome cards reads at 4.5:1, dark and light. Worked out from the tokens (Theme/Levitate.xaml)
/// on the hardest panel the legibility film leaves (LevitateTokens.FilmTarget / LightFilmTarget) in many hues, with the fills
/// that lie under the text on top: never on a flat colour. The second test holds the card's source to the inks measured here.
/// </summary>
public class WelcomeInkTests
{
    const double Need = 4.5;

    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string Src(string rel) => File.ReadAllText(Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App", rel)));

    static Dictionary<string, uint> Tokens(string theme)
    {
        string xaml = Src("Theme/Levitate.xaml");
        int at = xaml.IndexOf("x:Key=\"" + theme + "\"", StringComparison.Ordinal);
        string dict = xaml[at..xaml.IndexOf("</ResourceDictionary>", at, StringComparison.Ordinal)];
        var t = Regex.Matches(dict, "x:Key=\"(LvBar\\w+)\" Color=\"#([0-9A-F]{8})\"")
            .ToDictionary(m => m.Groups[1].Value, m => uint.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        string low = theme.ToLowerInvariant();
        var acc = CoreAccent.Tokens(CoreAccent.BaseHue(CoreAccent.Islands, low), low, CoreAccent.Islands)!;       // as IslandsInk.Accent
        uint Rgb(string hex) => 0xFF000000 | uint.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        t["@accent"] = Rgb(acc.Acc); t["@accent-on"] = Rgb(acc.On);
        return t;
    }

    static double[] Over(double[] under, uint argb, double opacity)
    {
        double a = (argb >> 24) / 255.0 * opacity;
        return new[] { under[0] * (1 - a) + ((argb >> 16) & 255) * a, under[1] * (1 - a) + ((argb >> 8) & 255) * a, under[2] * (1 - a) + (argb & 255) * a };
    }

    static double Lum(double[] c) => GlassAdapt.Lum(c[0], c[1], c[2]);

    /// Panels of exactly this luminance in many hues: a colour mixed with white or black until it gets there.
    static IEnumerable<double[]> Panels(double lum)
    {
        double[] steps = { 0, 64, 128, 192, 255 };
        foreach (double r in steps) foreach (double g in steps) foreach (double b in steps)
        {
            double[] from = { r, g, b };
            bool dark = Lum(from) < lum;
            double to = dark ? 255 : 0, lo = 0, hi = 1;
            double[] Mix(double k) => from.Select(v => v * (1 - k) + to * k).ToArray();
            for (int i = 0; i < 40; i++) { double k = (lo + hi) / 2; if (Lum(Mix(k)) < lum == dark) lo = k; else hi = k; }
            yield return Mix(lo);
        }
    }

    // what is written | its ink | the fills under it, bottom first, each with its opacity where it is not 1
    [Theory]
    [InlineData("titles, names, what a key does", "LvBarInk", "")]
    [InlineData("a keycap, the corners' title and actions, the numbers, the test chip, Restore", "LvBarInk", "LvBarFillOn")]
    [InlineData("Restore, hovered", "LvBarInk", "LvBarFillStrong")]
    [InlineData("Restore, pressed; Skip and Back, pressed", "LvBarInk", "LvBarFillPressed")]
    [InlineData("Skip and Back, hovered", "LvBarInk", "LvBarFillHover")]
    [InlineData("the lead, the notes, the ways, the fine print, the counter", "LvBarInk2", "")]
    [InlineData("a failure", "LvBarWarn", "")]
    [InlineData("Next", "@accent-on", "@accent")]
    [InlineData("Next, hovered", "@accent-on", "@accent:0.9")]
    [InlineData("Next, pressed", "@accent-on", "@accent:0.8")]
    public void WEL_049_every_text_reads_on_the_hardest_panel_the_film_leaves(string what, string ink, string fills)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            var t = Tokens(theme);
            double worst = double.MaxValue;
            foreach (var panel in Panels(theme == "Dark" ? LevitateTokens.FilmTarget : LevitateTokens.LightFilmTarget))
            {
                var under = panel;
                foreach (var f in fills.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = f.Split(':');
                    under = Over(under, t[p[0]], p.Length > 1 ? double.Parse(p[1], CultureInfo.InvariantCulture) : 1);
                }
                worst = Math.Min(worst, GlassAdapt.Contrast(Lum(Over(under, t[ink], 1)), Lum(under)));
            }
            Assert.True(worst >= Need, FormattableString.Invariant($"{what} reads at only {worst:0.00}:1 in {theme}"));
        }
    }

    [Fact]
    public void WEL_049_the_cards_write_with_the_inks_measured()
    {
        string view = Src("Surfaces/Welcome/WelcomeSurface.View.cs");
        // the faint ink draws outlines and ticks; it never writes
        Assert.DoesNotMatch(@"Foreground = _ink3|Text\([^\n]*, _ink3", view);
        // what lies on a fill is written in the full ink
        foreach (var on in new[] { "WelcomeCards.TestChip, 11, _ink1", "l.Action, 13, _ink1", "WelcomeCards.CornersTitle, 13, _ink1", "how, 12, _ink1", "WelcomeCards.RestoreLabel, () => Did(_flow.RestoreClick()), _ink1" })
            Assert.Contains(on, view);
        int from = view.IndexOf("void DrawCorners()", StringComparison.Ordinal), to = view.IndexOf("// ---- card 3", from, StringComparison.Ordinal);
        Assert.DoesNotContain("_ink2", view[from..to]);
        // every ink the text helpers are handed is one of the four
        Assert.All(Regex.Matches(view, @"Foreground = (\w+)").Select(m => m.Groups[1].Value), v => Assert.Contains(v, new[] { "ink", "_ink1", "_ink2", "noteInk" }));
    }
}
