using System;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.TopBar;

// Lane r18-topbar-islands: the top bar as THREE islands on its ground (apps-r3/mantle-bar panels/top.css, the numbers are
// TopBarIslands): the menus (the Mantle mark, the app's bold name, its menus), the computer stats and the tools (timer,
// notes). Every run but MANTLE_TEST_GLASS=electron; there the strip stays exactly as before and nothing here runs.
//  - The ground is the strip's GlassLayer (ground: true): the sharp still x (1 - Dim), never raised (look-sync v2 "The
//    ground has no raise"); no light bottom line over the picture. Readability is the islands' own: each wears a
//    LevitatePanel (frost by size, dim, the v2.1 film or the light lift, separation; the sheen on hover only), exactly as
//    the bottom bar's islands (BarWindow.Islands.cs), placed from its layout on every size, move, show and theme change.
//  - Inks: Theme/Levitate.xaml's LvBar* set through IslandsInk (dark and light), the focus ring in the islands accent.
//    Text is LvBarInk / LvBarInk2 (no text-3 for words that must read). The dropdowns keep their own look.
//  - No float shadow: the window is the 28 DIP band, so a shadow under the islands would be cut at its bottom edge.
//  - r19-topbar-stats (the owner, 2026-11-28, "like the old Mantle"): the computer stats have NO island. They sit
//    straight on the ground in a bare host (topbar.stats: no LevitatePanel, no frost, dim, film, separation or sheen,
//    clear background, no radius), in the island's place and size so nothing else on the bar moves. The ground under
//    them stays the picture x (1 - Dim) (look-sync v2 "The ground has no raise"); the stats keep LvBarInk / LvBarInk2.
//    Two islands remain: the menus and the tools.
internal sealed partial class TopBarSurface
{
    bool _islands;                                  // the islands look (not MANTLE_TEST_GLASS=electron)
    UiaGrid? _isLeft, _isTools;
    UiaGrid? _statsHost;                            // the stats on the ground (no island)
    StackPanel _tools = null!;                      // the tools island's buttons (the electron face keeps them in _right)
    LevitatePanel? _lvLeft, _lvTools;
    string _islandsSaid = "", _islandInksSaid = "";

    /// The band as three islands, from Build (before the first render): _left, _right and _tools become their contents.
    void BuildIslands()
    {
        _islands = true;
        double band = TopBarRules.BarDip;
        _bar.Children.Clear();
        _bar.ColumnDefinitions.Clear();
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // .tb-left, then margin-left auto
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // .tb-stats
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // .tb-tools
        _bar.Padding = new Thickness(TopBarIslands.Side, 0, TopBarIslands.Side, 0);
        _bar.ColumnSpacing = TopBarIslands.Between;
        _left.Spacing = TopBarIslands.InnerGap;
        _right.Spacing = TopBarIslands.InnerGap;
        Grid.SetColumn(_right, 0);
        _tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = TopBarIslands.InnerGap };
        _isLeft = Island("topbar.island.left", "Menus island", "menus", _left, 0, HorizontalAlignment.Left, band, out _lvLeft);
        _statsHost = OnGround("topbar.stats", "Computer stats", _right, 1, HorizontalAlignment.Right, band);
        _isTools = Island("topbar.island.tools", "Tools island", "tools", _tools, 2, HorizontalAlignment.Right, band, out _lvTools);
        _left.HorizontalAlignment = HorizontalAlignment.Left;
    }

    /// One island: its levitated layers under its content, the hover sheen from the pointer.
    UiaGrid Island(string id, string name, string what, StackPanel content, int col, HorizontalAlignment align, double band, out LevitatePanel lv)
    {
        var r = new CornerRadius(Math.Min(TopBarIslands.Radius, TopBarIslands.IslandH(band) / 2));
        var g = new UiaGrid
        {
            Height = TopBarIslands.IslandH(band), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = align,
            Margin = new Thickness(0, TopBarIslands.VAir, 0, 0), CornerRadius = r,
            Background = ClearBrush(),   // clear but hit-testable, so the sheen follows the whole island
        };
        AutomationProperties.SetAutomationId(g, id);
        AutomationProperties.SetName(g, name);
        Grid.SetColumn(g, col);
        var lev = new LevitatePanel("top bar " + what + " island", r);
        var layers = lev.Layers;
        for (int i = 0; i < layers.Length; i++) g.Children.Insert(i, layers[i]);   // Picture, Dim, Film, Sep, Sheen, then the content
        content.Margin = new Thickness(TopBarIslands.PadX, 0, TopBarIslands.PadX, 0);
        content.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(content);
        g.PointerEntered += (_, _) => lev.Hover(true);
        g.PointerExited += (_, _) => lev.Hover(false);
        g.SizeChanged += (_, _) => PlaceIslands(what + " changed size");
        _bar.Children.Add(g);
        lv = lev;
        return g;
    }

    /// The stats' host (r19-topbar-stats): the island's place and size, nothing of its look. No levitated layers, a clear
    /// background (hit-testable, so a click between two stats still lands on the bar), square, no hover sheen.
    UiaGrid OnGround(string id, string name, StackPanel content, int col, HorizontalAlignment align, double band)
    {
        var g = new UiaGrid
        {
            Height = TopBarIslands.IslandH(band), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = align,
            Margin = new Thickness(0, TopBarIslands.VAir, 0, 0), Background = ClearBrush(),
        };
        AutomationProperties.SetAutomationId(g, id);
        AutomationProperties.SetName(g, name);
        Grid.SetColumn(g, col);
        content.Margin = new Thickness(TopBarIslands.PadX, 0, TopBarIslands.PadX, 0);
        content.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(content);
        g.SizeChanged += (_, _) => PlaceIslands("stats changed size");
        _bar.Children.Add(g);
        return g;
    }

    /// After the window is made: a move places the islands' frost again (the ground's own move is MakeGlass's).
    void IslandsMade()
    {
        if (!_islands) return;
        _win.AppWindow.Changed += (_, e) => { if (e.DidPositionChange) PlaceIslands("the window moved"); };
        _ctx.Log.Line("top bar look: two islands, the stats on the ground (lanes r18-topbar-islands, r19-topbar-stats), the ground at Dim; MANTLE_TEST_GLASS=electron keeps the strip");
    }

    /// The islands' frost lined up with where they are on the screen now (cheap when nothing moved: LevitatePanel.Place).
    void PlaceIslands(string why)
    {
        if (!_islands || !_shown || _isLeft == null || _statsHost == null || _isTools == null) return;
        _lvLeft?.Place(_hwnd, _isLeft, _dark);
        _lvTools?.Place(_hwnd, _isTools, _dark);
        string said = FormattableString.Invariant(
            $"menus {_isLeft.ActualOffset.X:0.#}+{_isLeft.ActualWidth:0.#}, stats on the ground {_statsHost.ActualOffset.X:0.#}+{_statsHost.ActualWidth:0.#}, tools {_isTools.ActualOffset.X:0.#}+{_isTools.ActualWidth:0.#}, ")
            + FormattableString.Invariant($"{_isLeft.ActualHeight:0.#} tall at {_isLeft.ActualOffset.Y:0.#} in a {_bar.ActualWidth:0.#} DIP band (radius {_isLeft.CornerRadius.TopLeft:0.#})");
        if (said != _islandsSaid) { _islandsSaid = said; _ctx.Log.Line($"islands ({why}): {said}"); }
    }

    /// The theme changed: the frost's dim and film follow, and the inks are said once per theme.
    void IslandsTheme()
    {
        if (!_islands) return;
        _lvLeft?.Theme(_dark);
        _lvTools?.Theme(_dark);
        PlaceIslands("the theme changed");
        var acc = IslandsInk.Accent(_dark, _ctx.Log.Line);
        string inks = $"islands inks ({(_dark ? "dark" : "light")}): text {Hex(Sb("LgInk"))}, text-2 {Hex(Sb("LgInk2"))}, warn {Hex(Sb("LgWarn"))}, " +
            $"hover {Hex(Sb("LgHover"))}, open {Hex(Sb("LgPress"))}, accent {Hex(acc.Acc)}";
        if (inks != _islandInksSaid) { _islandInksSaid = inks; _ctx.Log.Line(inks); }
    }

    void IslandsDown() { _lvLeft?.Down(); _lvTools?.Down(); }
    void IslandsRelease() { _lvLeft?.Release(); _lvTools?.Release(); }

    /// The strip's brush for an Lg key: its LvBar* twin in the islands look (Theme/Levitate.xaml through IslandsInk), the
    /// key itself on the electron face.
    Brush Sb(string lg) => _islands ? IslandsInk.Token(_dark, LvFor(lg), _ctx.Log.Line) : Br(lg);

    /// The islands' ink for a strip key (look.css .tb .btn color var(--text), .tb-st .k var(--text-2); hover fill-1, an
    /// open title or stat fill-2, top.css .tb .btn.on).
    static string LvFor(string lg) => lg switch
    {
        "LgInk" => "LvBarInk",
        "LgInk2" => "LvBarInk2",
        "LgInk3" => "LvBarInk2",   // a disabled title still has to read: text-2, never text-3
        "LgWarn" => "LvBarWarn",
        "LgHover" => "LvBarFillHover",
        "LgPress" => "LvBarFillOn",
        _ => "LvBarInk",
    };

    /// The keyboard focus ring's brush (TOP-028): the islands accent, or LgAcc on the electron face.
    Brush RingBrush() => _islands ? IslandsInk.AccentBrush(_dark, _ctx.Log.Line) : Br("LgAcc");

    static string Hex(global::Windows.UI.Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    static string Hex(Brush b) => b is SolidColorBrush s ? Hex(s.Color) : b.GetType().Name;
}
