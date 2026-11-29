// TopBarIslands.cs - the top bar's islands look in numbers (lane r18-topbar-islands): apps-r3/mantle-bar panels/top.css
// and look.css (the same in apps-r3/light-mantle). On the bar's ground: the menus (the Mantle mark, the app's bold
// name, its menus), the computer stats, the tools (timer, notes). Since r19-topbar-stats (the owner, 2026-11-28) none of
// them is an island: each sits in a bare host in the island's place and size, with no LevitatePanel (TopBarSurface.
// Islands.cs). The prototype's band is 12 + 32 DIP; native's band is Mantle.Core TopBarRules.BarDip (28, the app bar
// Core reserves), so the islands keep the prototype's sides, gaps, padding, radii and type and are fitted to the band
// in height: 2 DIP of ground above and below, the buttons 2 DIP inside the island, as the prototype's 28 in its 32.
//
// Pure C# (no WinUI): Mantle.Core.Tests compiles this file in as a link (TopBarIslandsSpecTests pins every number
// against the CSS line it comes from).
using System;

namespace Mantle.App.Surfaces.TopBar;

internal static class TopBarIslands
{
    // ---- the prototype, as it is (top.css; look.css :root)
    /// .tb top / left / right: var(--gap), 12 (look.css --gap).
    public const double ProtoAir = 12;
    /// .tb height 32; .tb > .island height 32.
    public const double ProtoIslandH = 32;
    /// .tb .btn height 28.
    public const double ProtoBtnH = 28;
    /// .tb gap 6: between the islands.
    public const double Between = 6;
    /// .tb > .island padding 0 4.
    public const double PadX = 4;
    /// .tb > .island gap 4: between the buttons in an island.
    public const double InnerGap = 4;
    /// .tb .btn padding 0 8.
    public const double BtnPadX = 8;
    /// .tb-tool width 28, padding 0.
    public const double ToolW = 28;
    /// .island border-radius var(--r-isl), 12.
    public const double Radius = 12;
    /// .btn border-radius var(--r-m), 8.
    public const double BtnRadius = 8;
    /// .tb .btn font-size var(--fs-s), 13 (both themes).
    public const double TitleFs = 13;
    /// .tb-st .k font-size var(--fs-2xs) 11, weight 600, letter-spacing .02em (WinUI: 20 thousandths of an em).
    public const double StatKeyFs = 11;
    public const int StatKeySpacing = 20;
    /// .tb-st .v font-size var(--fs-xs), 12.
    public const double StatValFs = 12;
    /// .tb-t.mark svg 16 x 16; .ic 16 x 16 (the tools' glyphs).
    public const double Icon = 16;
    /// .tb-t.bold max-width 240 (the app's bold name).
    public const double BoldMaxW = 240;

    // ---- native, fitted to the band
    /// The band's sides: the prototype's 12 from the screen's left and right edges.
    public const double Side = ProtoAir;
    /// A button's inset in its island, top and bottom: (32 - 28) / 2 = 2.
    public const double BtnInset = (ProtoIslandH - ProtoBtnH) / 2;
    /// The ground above and below the islands in native's band (the prototype's 12 does not fit a 28 DIP band).
    public const double VAir = 2;

    /// An island's height in a band <paramref name="band"/> DIP tall (24 in 28).
    public static double IslandH(double band) => Math.Max(2 * BtnInset + 1, band - 2 * VAir);

    /// A button's height in that band (20 in 28).
    public static double BtnH(double band) => IslandH(band) - 2 * BtnInset;

    /// The room the menus island's buttons have (DIP) in a bar <paramref name="barW"/> wide, with the stats and tools
    /// hosts <paramref name="statsW"/> and <paramref name="toolsW"/> wide (their padding included; the stats host keeps the
    /// island's padding though it has no island): the sides, the menus
    /// island's own padding and the two gaps between the islands taken off.
    public static double LeftRoom(double barW, double statsW, double toolsW) => barW - 2 * Side - 2 * PadX - 2 * Between - statsW - toolsW;
}
