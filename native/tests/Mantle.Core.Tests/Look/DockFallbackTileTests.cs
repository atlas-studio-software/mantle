using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Look.Levitate;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// Lane dock-fallback-20 (EM t_9a331e, the Product Designer's option B): in the islands look the dock's letter tile (an
/// app with no icon) is 20 x 20 with radius 5 and its letter 10 / 600 with no extra spacing, set by BarWindow.Islands.cs
/// IslandCell on the cell's icon grid. Everything else keeps the cell template's tile: BarWindow.xaml's 24 x 24 grid,
/// radius 6, letter 12.5 / 600 with spacing 20 (the classic strip; +N and the launcher draw their own). Read as source
/// (this project does not see Mantle.App).
public class DockFallbackTileTests
{
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string App(string rel) => Regex.Replace(File.ReadAllText(Path.Combine(NativeDir(), "src", "Mantle.App", rel)), @"//[^\r\n]*", "");

    static string Body(string code, string name)
    {
        var m = Regex.Match(code, @"\bvoid\s+" + Regex.Escape(name) + @"\s*\([^)]*\)\s*\{");
        Assert.True(m.Success, "no method " + name);
        int depth = 1, i = m.Index + m.Length;
        for (; i < code.Length && depth > 0; i++) { if (code[i] == '{') depth++; else if (code[i] == '}') depth--; }
        return code.Substring(m.Index, i - m.Index);
    }

    [Fact]
    public void The_islands_dock_tile_is_20_with_radius_5_and_a_10_600_letter()
    {
        Assert.Equal(20.0, BarIslands.CellIcon);
        string islands = App(Path.Combine("Surfaces", "Bar", "Frame", "BarWindow.Islands.cs"));
        Assert.Matches(@"const double DockTileRadius = 5, DockLetterSize = 10;", islands);
        string cell = Body(islands, "IslandCell");
        foreach (var must in new[] {
            "icon.Width = BarIslands.CellIcon;",
            "icon.Height = BarIslands.CellIcon;",
            "icon.CornerRadius = new CornerRadius(DockTileRadius);",
            "tile.CornerRadius = new CornerRadius(DockTileRadius);",
            "letter.FontSize = DockLetterSize;",
            "letter.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;",
            "letter.CharacterSpacing = 0;",
        })
            Assert.True(cell.Contains(must, StringComparison.Ordinal), "IslandCell does not set: " + must);
        Assert.Contains("if (!BarGeometry.Islands) return;", cell);   // islands mode only
    }

    [Fact]
    public void The_cell_templates_own_tile_stays_24_radius_6_and_12_5_600()
    {
        string xaml = File.ReadAllText(Path.Combine(NativeDir(), "src", "Mantle.App", "BarWindow.xaml"));
        Assert.Contains("<Grid Width=\"24\" Height=\"24\" CornerRadius=\"6\">", xaml);
        Assert.Contains("<TextBlock Text=\"{x:Bind Letter, Mode=OneWay}\" FontSize=\"12.5\" FontWeight=\"SemiBold\" CharacterSpacing=\"20\"", xaml);
        Assert.Contains("<Image Source=\"{x:Bind Icon, Mode=OneWay}\" Width=\"24\" Height=\"24\"", xaml);
    }
}
