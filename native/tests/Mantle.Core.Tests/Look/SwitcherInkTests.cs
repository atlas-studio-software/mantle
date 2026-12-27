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

namespace Mantle.Core.Tests.Look;

/// <summary>
/// SWI-100: every text on the Alt+Tab panel and on its notice reads at 4.5:1, dark and light. Worked out from the tokens
/// (Theme/Levitate.xaml) on the hardest panel the legibility film leaves: a dark panel at luminance .066, a light one at
/// .386 (LevitateTokens.FilmTarget / LightFilmTarget), in many hues, with the fills that lie under the text on top.
/// The second test holds the switcher's source to the inks measured here.
/// </summary>
public class SwitcherInkTests
{
    const double Need = 4.5;

    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string Src(string rel) => File.ReadAllText(Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App", rel)));

    static Dictionary<string, uint> Tokens(string theme)
    {
        string xaml = Src("Theme/Levitate.xaml");
        int at = xaml.IndexOf("x:Key=\"" + theme + "\"", StringComparison.Ordinal);
        string dict = xaml[at..xaml.IndexOf("</ResourceDictionary>", at, StringComparison.Ordinal)];
        return Regex.Matches(dict, "x:Key=\"(LvBar\\w+)\" Color=\"#([0-9A-F]{8})\"")
            .ToDictionary(m => m.Groups[1].Value, m => uint.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    static double[] Over(double[] under, uint argb, double opacity = 1)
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

    // what is written | its ink | the fills under it, bottom first ("LvBarSunk" is the preview's well: .35 of it in dark)
    [Theory]
    [InlineData("a tile's title, the foot line, the notice's text", "LvBarInk2", "")]
    [InlineData("the empty line, the notice's title", "LvBarInk", "")]
    [InlineData("a hovered tile's title", "LvBarInk", "LvBarFillHover")]
    [InlineData("a pressed tile's title", "LvBarInk", "LvBarFillPressed")]
    [InlineData("the chosen tile's title", "LvBarInk", "LvBarFillOn")]
    [InlineData("the chosen tile's title, pressed", "LvBarInk", "LvBarFillOn,LvBarFillPressed")]
    [InlineData("a chip", "LvBarInk", "LvBarFillHover")]
    [InlineData("a hovered tile's chip", "LvBarInk", "LvBarFillHover,LvBarFillHover")]
    [InlineData("the chosen tile's chip", "LvBarInk", "LvBarFillOn,LvBarFillHover")]
    [InlineData("why there is no preview", "LvBarInk", "LvBarSunk")]
    [InlineData("why there is no preview, on the chosen tile", "LvBarInk", "LvBarFillOn,LvBarSunk")]
    [InlineData("an app's letter", "LvBarTileInk", "LvBarTile")]
    [InlineData("an app's letter, on the chosen tile", "LvBarTileInk", "LvBarFillOn,LvBarTile")]
    public void SWI_100_every_text_reads_on_the_hardest_panel_the_film_leaves(string what, string ink, string fills)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            var t = Tokens(theme);
            double worst = double.MaxValue;
            foreach (var panel in Panels(theme == "Dark" ? LevitateTokens.FilmTarget : LevitateTokens.LightFilmTarget))
            {
                var under = panel;
                foreach (var f in fills.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    under = Over(under, t[f], f == "LvBarSunk" && theme == "Dark" ? 0.35 : 1);
                worst = Math.Min(worst, GlassAdapt.Contrast(Lum(Over(under, t[ink])), Lum(under)));
            }
            Assert.True(worst >= Need, FormattableString.Invariant($"{what} reads at only {worst:0.00}:1 in {theme}"));
        }
    }

    [Fact]
    public void SWI_100_the_switcher_writes_with_the_inks_measured()
    {
        string tiles = Src("Surfaces/Switcher/SwitcherSurface.Tiles.cs"), note = Src("Surfaces/Switcher/SwitcherSurface.Notice.cs");
        Assert.Contains("_title.Foreground = Selected || _down || _over ? _ink : _ink2;", tiles);
        Assert.Matches(@"_why = new TextBlock \{[^\n]*Foreground = _ink,", tiles);
        Assert.Matches(@"_chipText = new TextBlock \{[^\n]*Foreground = _ink,", tiles);
        Assert.DoesNotContain("_chipText.Foreground", tiles);                 // nor a warn ink later
        Assert.Matches(@"_letter = new TextBlock \{[^\n]*Foreground = ink\.Of\(""LvBarTileInk""\)", tiles);
        Assert.Matches(@"Text = Words\.Empty,[^\n]*Foreground = _ink\.Of\(""LvBarInk""\)", tiles);
        Assert.Contains("_well.Opacity = _dark ? 0.35 : 1;", tiles);
        Assert.Contains("_noteTitle = Line(14, 20, \"LvBarInk\");", note);
        Assert.Contains("_noteText = Line(12, 16, \"LvBarInk2\");", note);
        // the quiet ink stays on the bare panel only: the title at rest and the foot
        Assert.Equal(2, Regex.Matches(tiles, @"Foreground = (?:_ink2\b|_ink\.Of\(""LvBarInk2""\))|\? _ink : _ink2;").Count);
    }
}
