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
/// LvBarInk / LvBarInk2 (never text-3), and the electron face keeps the strip. Since r19-topbar-stats there are no
/// islands: the menus, the stats and the tools sit on the ground in bare hosts in the islands' place.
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
    public void The_top_bar_has_no_islands_and_lays_no_levitated_layers()
    {
        // r19-topbar-stats (the owner, 2026-11-28, two screenshots: the islands behind the menus, the stats and the buttons
        // gone, "like the old Mantle"); r18-topbar-islands had one LevitatePanel per island
        string code = Src("TopBarSurface.Islands.cs");
        Assert.DoesNotContain("new LevitatePanel(", code);
        Assert.DoesNotMatch(new Regex(@"\.Layers\b|\blev\.|Hover\(|_lv[A-Z]"), code);
        Assert.DoesNotMatch(new Regex(@"topbar\.island\."), code);
        Assert.DoesNotMatch(new Regex(@"_is(Left|Stats|Tools)\b"), code);
        foreach (var f in new[] { "TopBarSurface.cs", "TopBarSurface.Motion.cs", "TopBarSurface.Menus.cs", "TopBarSurface.Stats.cs" })
            Assert.DoesNotContain("new LevitatePanel(", Src(f));
    }

    [Fact]
    public void The_menus_stats_and_tools_sit_on_the_ground_in_bare_hosts_in_the_islands_place()
    {
        // each group in a host with no LevitatePanel and so no frost, dim, film, separation or sheen; in the island's place
        // and size (IslandH, VAir, PadX, the sides and gaps), so no control moves
        string code = Src("TopBarSurface.Islands.cs");
        Assert.Contains("_menusHost = OnGround(\"topbar.menus\", \"Menus\", \"menus\", _left, 0, HorizontalAlignment.Left, band);", code);
        Assert.Contains("_statsHost = OnGround(\"topbar.stats\", \"Computer stats\", \"stats\", _right, 1, HorizontalAlignment.Right, band);", code);
        Assert.Contains("_toolsHost = OnGround(\"topbar.tools\", \"Tools\", \"tools\", _tools, 2, HorizontalAlignment.Right, band);", code);
        Assert.Equal(3, Regex.Matches(code, @"= OnGround\(").Count);
        Assert.Contains("_bar.Padding = new Thickness(TopBarIslands.Side, 0, TopBarIslands.Side, 0);", code);
        Assert.Contains("_bar.ColumnSpacing = TopBarIslands.Between;", code);
        var host = Regex.Match(code, @"UiaGrid OnGround\((?<body>.*?)\n    \}", RegexOptions.Singleline);
        Assert.True(host.Success, "no OnGround in TopBarSurface.Islands.cs");
        string body = host.Groups["body"].Value;
        Assert.DoesNotContain("LevitatePanel", body);
        Assert.DoesNotContain("Layers", body);
        Assert.DoesNotContain("Hover", body);
        Assert.DoesNotContain("CornerRadius", body);
        foreach (var part in new[] { "Height = TopBarIslands.IslandH(band)", "Margin = new Thickness(0, TopBarIslands.VAir, 0, 0)", "Background = ClearBrush()", "new Thickness(TopBarIslands.PadX, 0, TopBarIslands.PadX, 0)" })
            Assert.Contains(part, body);
        // nothing raises the ground under them: no tint, film or guard of their own (look-sync v2 "The ground has no raise")
        foreach (var raise in new[] { "Film", "Tint", "Guard", "Shadow" })
            Assert.DoesNotContain(raise, body);
        // the menus room still takes the stats and tools hosts off
        Assert.Contains("TopBarIslands.LeftRoom(_root.ActualWidth, _statsHost.DesiredSize.Width, _toolsHost.DesiredSize.Width)", Src("TopBarSurface.cs"));
    }

    /// The code of a file with its comments taken out (so a comment that names what is not done does not count).
    static string Code(string file) => Regex.Replace(Src(file), @"//[^\r\n]*", "");

    [Fact]
    public void No_layer_is_painted_behind_any_item_the_ink_alone_carries_it()
    {
        // look-sync DRAFT topbar-ink 9905d43 / CONTRACT:382: no film, separation, tint, scrim or shadow behind an item; the
        // per-item ink code changes inks only and reads the decoded picture, never the screen
        string ink = Code("TopBarSurface.Ink.cs");
        foreach (var no in new[] { "Background", "Opacity", "Shadow", "new Border", "Rectangle", "Film", "Tint", "Scrim", "LevitatePanel", "Separation" })
            Assert.DoesNotContain(no, ink);
        foreach (var capture in new[] { "RenderTargetBitmap", "CopyFromScreen", "BitBlt", "PrintWindow", "GraphicsCapture" })
            Assert.DoesNotContain(capture, ink);
        Assert.Contains("IslandsInk.Token(SideOf(id) == InkSide.Light, LvFor(lg), _ctx.Log.Line)", ink);
        Assert.Contains("TopBarInk.Pick(l.Ground.Under(x0, x1, l.Alpha)", ink);
        // and nothing in the hosts either (OnGround: a clear background only)
        string hosts = Code("TopBarSurface.Islands.cs");
        Assert.Single(Regex.Matches(hosts, @"Background\s*="));
        Assert.Contains("Background = ClearBrush()", hosts);
    }

    [Fact]
    public void Every_items_ink_goes_through_the_side_it_wears_so_a_redrawn_item_starts_on_its_last_ink()
    {
        foreach (var f in new[] { "TopBarSurface.cs", "TopBarSurface.Menus.cs", "TopBarSurface.Stats.cs", "TopBarSurface.Motion.cs" })
            Assert.DoesNotContain("Sb(", Code(f));
        string bar = Code("TopBarSurface.cs");
        Assert.Contains("Step(\"ink\", () => b.Foreground = Ib(id, \"LgInk\"));", bar);
        Assert.Contains("Foreground = Ib(sid, ink) };", bar);                                   // a stat cell's value, drawn
        Assert.Contains("cell.T.Foreground = Ib(\"topbar.stat.\" + c.Key, ink);", bar);          // the 1 s sample: words only, same side
        Assert.Contains("_glass.Relaid += why => Inks(why);", bar);                              // decided again when the ground is
        Assert.Contains("Inks(\"the layout changed: \" + why);", Code("TopBarSurface.Islands.cs"));
        // a side is kept per item id and read before anything is drawn
        string ink = Code("TopBarSurface.Ink.cs");
        Assert.Contains("InkSide SideOf(string id) => _side.TryGetValue(id, out var s) ? s : TopBarInk.ThemeSide(_dark);", ink);
        Assert.DoesNotMatch(new Regex(@"DispatcherTimer|ThreadPoolTimer|\.Tick\b|CompositionTarget"), ink);   // never per frame
    }

    [Fact]
    public void The_host_keeps_its_electron_face_switch()
    {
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
