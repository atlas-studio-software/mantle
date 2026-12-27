// TopBarIslands.cs - the bare top bar's geometry in numbers (lanes r18-topbar-islands, r19-topbar-stats). Since r19 (the
// CEO for the owner, 2026-11-28: "like the old mantle") these are ELECTRON Mantle's top bar numbers, read from ~/mantle
// origin/master 6f5735bb (ui/topbar/topbar.css, ui/shared/glass-light.css), not the apps-r3 prototype's: no islands, the
// menus, the stats and the tools straight on the ground. A CSS px of Electron's bar is a DIP here (Electron's page zoom
// is the monitor's scale), and Electron's band (--tb-h 28) is native's TopBarRules.BarDip 28, so every number is taken
// as it is; the 22 DIP buttons are centred in the 28 DIP band, 3 DIP above and below (#bar align-items: center).
// The class keeps its r18 name (the Core tests link this file by name).
//
// Pure C# (no WinUI): Mantle.Core.Tests compiles this file in as a link (TopBarIslandsSpecTests pins every number
// against the Electron line it comes from).
using System;

namespace Mantle.App.Surfaces.TopBar;

internal static class TopBarIslands
{
    /// topbar.css:14 --tb-h 28px, the band (= Core TopBarRules.BarDip).
    public const double Band = 28;
    /// topbar.css:33 #bar padding 0 8px: the bar's left and right sides.
    public const double Side = 8;
    /// topbar.css:32 #bar gap 10px: between the left (menus) and the right (stats and tools).
    public const double GroupGap = 10;
    /// topbar.css:123 #left has no gap: the titles touch (their own 9 px padding is the air).
    public const double LeftGap = 0;
    /// topbar.css:124 #right gap 2px: between the stats, and between the last stat and the tools.
    public const double RightGap = 2;
    /// topbar.css:130 .t height 22px.
    public const double BtnH = 22;
    /// topbar.css:130 .t padding 0 9px (a menu title, the app's bold name).
    public const double BtnPadX = 9;
    /// topbar.css:130 .t border-radius var(--lg-r-ctl); glass-light.css:187 (and :331 in dark) --lg-r-ctl 6px.
    public const double BtnRadius = 6;
    /// topbar.css:134 .t.bold font-weight 600 (the app's name): WinUI SemiBold.
    public const int BoldWeight = 600;
    /// topbar.css:137 .t.glyph padding 0 8px (the Mantle mark).
    public const double GlyphPadX = 8;
    /// topbar.css:138 .t.glyph svg 14 x 14 (the Mantle mark and the tools' glyphs).
    public const double Glyph = 14;
    /// topbar.css:136 .t.more padding 0 8px, font-size 14px.
    public const double MorePadX = 8, MoreFs = 14;
    /// topbar.css:303 .t.tool padding 0 7px (after .t.glyph's 0 8px at :137, so it wins: the tools are .t.glyph.tool).
    public const double ToolPadX = 7;
    /// topbar.css:304 .t.tool[data-tool="timer"] margin-left 4px.
    public const double TimerGap = 4;
    /// topbar.css:22 body font-size 12.5px (light) and :280 13px (dark): the titles, the app's name and the stat values
    /// (.st .v sets no size of its own, :149).
    public const double TextFsLight = 12.5, TextFsDark = 13;
    /// topbar.css:145 .st padding 0 8px, gap 5px (between a stat's key and its value).
    public const double StatPadX = 8, StatGap = 5;
    /// topbar.css:148 .st .k font-size 11px, weight 600, letter-spacing .02em (WinUI: 20 thousandths of an em).
    public const double StatKeyFs = 11;
    public const int StatKeySpacing = 20;
    /// topbar.css:156 .paused font-size 11.5px, padding 0 8px.
    public const double PausedFs = 11.5, PausedPadX = 8;

    /// The text size for the theme in effect (topbar.css:22, :280).
    public static double TextFs(bool dark) => dark ? TextFsDark : TextFsLight;

    /// topbar.css:156 .paused, :158 .warn 11.5px; the dark block 12px (TOP-200).
    public static double WordsFs(bool dark) => dark ? 12 : PausedFs;
    /// The glyphs' round strokes: 1.5, dark 1.6 (TOP-200).
    public static double IconStroke(bool dark) => dark ? 1.6 : 1.5;
    /// The name box in a menu: light 20 tall, 6 px sides, 4 px corners; dark 24, 10, 6 (TOP-200).
    public static double NameBoxH(bool dark) => dark ? 24 : 20;
    public static double NameBoxPadX(bool dark) => dark ? 10 : 6;
    public static double NameBoxRadius(bool dark) => dark ? 6 : 4;
    /// A stat's dropdown: padding 5, dark 4 (Helm's menu, TOP-188).
    public static double StatBoxPad(bool dark) => dark ? 4 : 5;

    /// TOP-009: whether the titles must be fitted again: less room than they were fitted to (they would run under the
    /// stats), or clearly more (a menu in "»" may fit again). A few DIP more is a figure's own breathing.
    public static bool RefitFor(double fittedRoom, double roomNow) => roomNow < fittedRoom - 0.5 || roomNow > fittedRoom + 24;

    /// A button's inset from the band's top (and bottom): (28 - 22) / 2 = 3 (#bar align-items: center, topbar.css:32).
    public static double ItemTop(double band) => Math.Max(0, (band - BtnH) / 2);

    /// The room the menus' buttons have (DIP) in a bar <paramref name="barW"/> wide, with the stats and tools hosts
    /// <paramref name="statsW"/> and <paramref name="toolsW"/> wide AS MEASURED (a DesiredSize carries the host's margin:
    /// the stats' 10 DIP group gap, the tools' 2 DIP): the two 8 DIP sides taken off as well.
    public static double LeftRoom(double barW, double statsW, double toolsW) => barW - 2 * Side - statsW - toolsW;
}
