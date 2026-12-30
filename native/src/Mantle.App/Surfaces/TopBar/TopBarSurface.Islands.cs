using System;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.TopBar;

// The top bar's three groups on its ground (Electron Mantle's top bar, ui/topbar/topbar.css on master; the numbers are TopBarIslands): the menus
// (the Mantle mark, the app's bold name, its menus), the computer stats and the tools (timer, notes). Every run but
// MANTLE_TEST_GLASS=electron; there the strip stays exactly as before and nothing here runs.
//  - Lane r18-topbar-islands drew each group as a levitated island. r19-topbar-stats (the owner, 2026-11-28, two
//    screenshots, "like the old Mantle") took all three islands away: every group sits straight on the bar's ground in a
//    bare host (topbar.menus, topbar.stats, topbar.tools). A host has no LevitatePanel, so no frost, dim, film,
//    separation or hover sheen; it has a clear background (still hit-testable) and no radius. The geometry is Electron
//    Mantle's bar (the CEO for the owner, 2026-11-28): 8 DIP sides, 10 DIP between the menus and the stats, 2 DIP between
//    the stats and the tools, every host the full 28 DIP band with its 22 DIP buttons centred (TopBarIslands).
//  - The ground is the strip's GlassLayer (ground: true): the sharp still at Dim over rgb(9, 10, 11), never raised (look-sync v2 "The
//    ground has no raise"); no light bottom line over the picture. Nothing else helps the words read (no tint, film,
//    shadow or halo of their own): readability is the per-item ink alone (TopBarSurface.Ink.cs, Core TopBarInk).
//  - Inks: Theme/Levitate.xaml's LvBar* set through IslandsInk (dark and light), the focus ring in the islands accent.
//    Text is LvBarInk / LvBarInk2 (no text-3 for words that must read). A button's own hover and open fills stay
//    (LvBarFillHover, LvBarFillOn). The dropdowns keep their own look.
internal sealed partial class TopBarSurface
{
    bool _islands;                                  // the new look (not MANTLE_TEST_GLASS=electron)
    UiaGrid? _menusHost, _statsHost, _toolsHost;    // the three groups on the ground (no islands)
    StackPanel _tools = null!;                      // the tools' buttons (the electron face keeps them in _right)
    string _islandsSaid = "", _islandInksSaid = "";

    /// The band as three groups on the ground, from Build (before the first render): _left, _right and _tools become
    /// their contents.
    void BuildIslands()
    {
        _islands = true;
        double band = TopBarRules.BarDip;
        _bar.Children.Clear();
        _bar.ColumnDefinitions.Clear();
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // .tb-left, then margin-left auto
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // .tb-stats
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // .tb-tools
        _bar.Padding = new Thickness(TopBarIslands.Side, 0, TopBarIslands.Side, 0);   // topbar.css:33 #bar padding 0 8px
        _bar.ColumnSpacing = 0;                                                         // the gaps are the hosts' own margins
        _left.Spacing = TopBarIslands.LeftGap;                                          // topbar.css:123 #left: no gap
        _right.Spacing = TopBarIslands.RightGap;                                        // topbar.css:124 #right gap 2px
        Grid.SetColumn(_right, 0);
        _tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = TopBarIslands.RightGap };
        _menusHost = OnGround("topbar.menus", "Menu bar", "menus", _left, 0, HorizontalAlignment.Left, band, 0);
        _menusHost.Role = Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.MenuBar;   // TOP-003
        _statsHost = OnGround("topbar.stats", "Computer stats", "stats", _right, 1, HorizontalAlignment.Right, band, TopBarIslands.GroupGap);   // topbar.css:32 #bar gap 10px
        _toolsHost = OnGround("topbar.tools", "Tools", "tools", _tools, 2, HorizontalAlignment.Right, band, TopBarIslands.RightGap);         // in #right: gap 2px
        _left.HorizontalAlignment = HorizontalAlignment.Left;
    }

    /// One group's host: the whole band tall, its buttons centred in it (#bar align-items: center), <paramref name="gap"/>
    /// DIP of air on its left. No levitated layers, a clear background (hit-testable, so a click between two buttons still
    /// lands on the bar), square, no hover sheen.
    UiaGrid OnGround(string id, string name, string what, StackPanel content, int col, HorizontalAlignment align, double band, double gap)
    {
        var g = new UiaGrid
        {
            Height = band, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = align,
            Margin = new Thickness(gap, 0, 0, 0), Background = ClearBrush(),
        };
        AutomationProperties.SetAutomationId(g, id);
        AutomationProperties.SetName(g, name);
        Grid.SetColumn(g, col);
        content.Margin = new Thickness(0);
        content.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(content);
        g.SizeChanged += (_, _) => { SayLayout(what + " changed size"); if (what != "menus") RefitSoon(); };   // TOP-009
        _bar.Children.Add(g);
        return g;
    }

    /// After the window is made: the layout line once it is shown (the ground's own move is MakeGlass's).
    void IslandsMade()
    {
        if (!_islands) return;
        _ctx.Log.Line("top bar look: no islands, the menus, stats and tools on the ground (lanes r18-topbar-islands, r19-topbar-stats), the ground at Dim; MANTLE_TEST_GLASS=electron keeps the strip");
    }

    /// Where the three groups are, said once per change (no layers to place: nothing runs at rest).
    void SayLayout(string why)
    {
        if (!_islands || !_shown || _menusHost == null || _statsHost == null || _toolsHost == null) return;
        string said = FormattableString.Invariant(
            $"menus {_menusHost.ActualOffset.X:0.#}+{_menusHost.ActualWidth:0.#}, stats {_statsHost.ActualOffset.X:0.#}+{_statsHost.ActualWidth:0.#}, tools {_toolsHost.ActualOffset.X:0.#}+{_toolsHost.ActualWidth:0.#}, ")
            + FormattableString.Invariant($"{_menusHost.ActualHeight:0.#} tall at {_menusHost.ActualOffset.Y:0.#} in a {_bar.ActualWidth:0.#} DIP band, on the ground");
        if (said != _islandsSaid) { _islandsSaid = said; _ctx.Log.Line($"groups ({why}): {said}"); Inks("the layout changed: " + why); }
    }

    /// The theme changed: the inks are said once per theme.
    void IslandsTheme()
    {
        if (!_islands) return;
        SayLayout("the theme changed");
        var acc = IslandsInk.Accent(_dark, _ctx.Log.Line);
        string inks = $"islands inks ({(_dark ? "dark" : "light")}): text {Hex(Sb("LgInk"))}, text-2 {Hex(Sb("LgInk2"))}, warn {Hex(Sb("LgWarn"))}, " +
            $"hover {Hex(Sb("LgHover"))}, open {Hex(Sb("LgPress"))}, accent {Hex(acc.Acc)}";
        if (inks != _islandInksSaid) { _islandInksSaid = inks; _ctx.Log.Line(inks); }
    }

    /// The strip's brush for an Lg key: its LvBar* twin in the new look (Theme/Levitate.xaml through IslandsInk), the
    /// key itself on the electron face.
    Brush Sb(string lg) => _islands ? IslandsInk.Token(_dark, LvFor(lg), _ctx.Log.Line) : Br(lg);

    /// The bar's ink for a strip key (look.css .tb .btn color var(--text), .tb-st .k var(--text-2); hover fill-1, an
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
