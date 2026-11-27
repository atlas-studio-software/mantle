using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.App.Surfaces.TopBar;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// <summary>
/// Lane r18-topbar-islands: the top bar's islands numbers (Mantle.App/Surfaces/TopBar/TopBarIslands.cs, compiled in as a
/// link) against the approved prototype, apps-r3/mantle-bar panels/top.css and look.css (light-mantle's top.css is the
/// same file). Plan v0.2's prototype-spec numeric checks in unit: the numbers, never a pixel compare. Plus source checks
/// of the host (TopBarSurface.Islands.cs): every island is a LevitatePanel with its whole layer list, text reads in
/// LvBarInk / LvBarInk2 (never text-3), and the electron face keeps the strip.
/// </summary>
public class TopBarIslandsSpecTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string TopBarDir => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App", "Surfaces", "TopBar"));
    static string Src(string file) => File.ReadAllText(Path.Combine(TopBarDir, file));

    [Fact]
    public void The_prototype_numbers_are_top_css()
    {
        Assert.Equal(12, TopBarIslands.ProtoAir);       // top.css 4: .tb top / left / right var(--gap); look.css 47: --gap 12px
        Assert.Equal(32, TopBarIslands.ProtoIslandH);   // top.css 4: .tb height 32px; 9: .tb > .island height 32px
        Assert.Equal(28, TopBarIslands.ProtoBtnH);      // top.css 15: .tb .btn height 28px
        Assert.Equal(6, TopBarIslands.Between);         // top.css 5: .tb gap 6px
        Assert.Equal(4, TopBarIslands.PadX);            // top.css 9: .tb > .island padding 0 4px
        Assert.Equal(4, TopBarIslands.InnerGap);        // top.css 9: .tb > .island gap 4px
        Assert.Equal(8, TopBarIslands.BtnPadX);         // top.css 15: .tb .btn padding 0 8px
        Assert.Equal(28, TopBarIslands.ToolW);          // top.css 21: .tb-tool width 28px; padding 0
        Assert.Equal(12, TopBarIslands.Radius);         // look.css 88: .island border-radius var(--r-isl); 36: --r-isl 12px
        Assert.Equal(8, TopBarIslands.BtnRadius);       // look.css 101: .btn border-radius var(--r-m); 36: --r-m 8px
        Assert.Equal(13, TopBarIslands.TitleFs);        // top.css 15: font-size var(--fs-s); look.css 12: --fs-s 13px
        Assert.Equal(11, TopBarIslands.StatKeyFs);      // top.css 24: .tb-st .k var(--fs-2xs); look.css 12: 11px
        Assert.Equal(20, TopBarIslands.StatKeySpacing); // top.css 24: letter-spacing .02em (WinUI thousandths of an em)
        Assert.Equal(12, TopBarIslands.StatValFs);      // top.css 25: .tb-st .v var(--fs-xs); look.css 12: 12px
        Assert.Equal(16, TopBarIslands.Icon);           // top.css 18: .tb-t.mark svg 16px; look.css 74: .ic 16px
        Assert.Equal(240, TopBarIslands.BoldMaxW);      // top.css 16: .tb-t.bold max-width 240px
    }

    [Fact]
    public void Native_fits_the_islands_to_its_28_DIP_band_with_the_prototypes_inset()
    {
        Assert.Equal(28, TopBarRules.BarDip);                       // Core's band (the app bar it reserves)
        Assert.Equal(TopBarIslands.ProtoAir, TopBarIslands.Side);   // the sides stay the prototype's 12
        Assert.Equal(2, TopBarIslands.BtnInset);                    // (32 - 28) / 2: a button 2 inside its island
        Assert.Equal(2, TopBarIslands.VAir);
        Assert.Equal(24, TopBarIslands.IslandH(TopBarRules.BarDip));
        Assert.Equal(20, TopBarIslands.BtnH(TopBarRules.BarDip));
        // a band as tall as the prototype's island plus native's air gives back the prototype's 28 DIP buttons
        Assert.Equal(TopBarIslands.ProtoBtnH, TopBarIslands.IslandH(TopBarIslands.ProtoIslandH + 2 * TopBarIslands.VAir) - 2 * TopBarIslands.BtnInset);
        // the islands fit inside the band, ground above and below
        Assert.True(TopBarIslands.VAir + TopBarIslands.IslandH(TopBarRules.BarDip) + TopBarIslands.VAir <= TopBarRules.BarDip);
        Assert.True(TopBarIslands.IslandH(TopBarRules.BarDip) / 2 >= TopBarIslands.Radius, "the radius 12 must fit the 24 DIP island");
    }

    [Theory]
    [InlineData(1920, 600, 60)]
    [InlineData(1366, 640, 60)]
    [InlineData(1280, 0, 0)]
    public void The_menus_room_takes_off_the_sides_its_padding_the_two_gaps_and_the_other_islands(double barW, double statsW, double toolsW)
    {
        double want = barW - 12 - 12 - 4 - 4 - 6 - 6 - statsW - toolsW;
        Assert.Equal(want, TopBarIslands.LeftRoom(barW, statsW, toolsW));
    }

    [Fact]
    public void The_host_lays_one_levitate_panel_per_island_with_its_whole_layer_list()
    {
        string code = Src("TopBarSurface.Islands.cs");
        Assert.Single(Regex.Matches(code, @"new LevitatePanel\("));
        Assert.Contains("var layers = lev.Layers;", code);
        Assert.DoesNotMatch(new Regex(@"\blev\.(Picture|Dim|Film|Sep|Sheen)\b"), code);
        foreach (var id in new[] { "topbar.island.left", "topbar.island.stats", "topbar.island.tools" })
            Assert.Contains("\"" + id + "\"", code);
        // placed from the layout, hovered, themed, put down and released like the bottom bar's islands
        foreach (var call in new[] { ".Place(_hwnd, _isLeft, _dark)", ".Place(_hwnd, _isStats, _dark)", ".Place(_hwnd, _isTools, _dark)", "lev.Hover(true)", "lev.Hover(false)", ".Theme(_dark)", ".Down()", ".Release()" })
            Assert.Contains(call, code);
        string bar = Src("TopBarSurface.cs");
        Assert.Contains("if (!Mantle.App.Shell.Glass.DesktopGlass.ElectronLook) BuildIslands();", bar);
        Assert.Contains("if (Mantle.App.Shell.Glass.DesktopGlass.ElectronLook) return;", bar);   // MakeGlass: the electron face keeps its strip
    }

    [Fact]
    public void Island_text_reads_in_LvBarInk_or_LvBarInk2_never_text_3()
    {
        string code = Src("TopBarSurface.Islands.cs");
        var map = Regex.Match(code, @"static string LvFor\(string lg\) => lg switch\s*\{(?<arms>[^}]*)\}");
        Assert.True(map.Success, "no LvFor map in TopBarSurface.Islands.cs");
        string arms = map.Groups["arms"].Value;
        Assert.Contains("\"LgInk\" => \"LvBarInk\"", arms);
        Assert.Contains("\"LgInk2\" => \"LvBarInk2\"", arms);
        Assert.Contains("\"LgInk3\" => \"LvBarInk2\"", arms);
        Assert.Contains("\"LgHover\" => \"LvBarFillHover\"", arms);
        Assert.Contains("\"LgPress\" => \"LvBarFillOn\"", arms);   // top.css .tb .btn.on: fill-2
        Assert.DoesNotContain("LvBarInk3", code);
        Assert.DoesNotContain("LvBarInk4", code);
        // the strip's own text goes through Sb (the islands' twin), not Br, so no Lg ink is left on an island
        string bar = Src("TopBarSurface.cs");
        foreach (var lg in new[] { "LgInk", "LgInk2", "LgInk3", "LgWarn", "LgHover", "LgPress" })
            Assert.DoesNotContain("Br(\"" + lg + "\")", bar);
    }
}
