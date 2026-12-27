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
/// The bare top bar's numbers (Mantle.App/Surfaces/TopBar/TopBarIslands.cs, compiled in as a link). Since r19-topbar-stats
/// (the CEO for the owner, 2026-11-28: "like the old mantle") they are ELECTRON Mantle's top bar on ~/mantle origin/master
/// 6f5735bb: ui/topbar/topbar.css and ui/shared/glass-light.css, one pin per number with its line; they replace r18's
/// apps-r3 prototype pins (top.css / look.css). Plan v0.2's spec checks in unit: the numbers, never a pixel compare. Plus
/// source checks of the host (TopBarSurface.Islands.cs, TopBarSurface.cs): no islands, every group in a bare host on the
/// ground with Electron's sides and gaps, text in LvBarInk / LvBarInk2 (never text-3), and the electron face keeps the
/// strip.
/// </summary>
public class TopBarIslandsSpecTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string TopBarDir => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App", "Surfaces", "TopBar"));
    static string Src(string file) => File.ReadAllText(Path.Combine(TopBarDir, file));

    [Fact]
    public void The_numbers_are_Electron_Mantles_top_bar_on_master()
    {
        Assert.Equal(28, TopBarIslands.Band);           // topbar.css:14 --tb-h 28px
        Assert.Equal(TopBarRules.BarDip, TopBarIslands.Band);   // = Core's band (the app bar it reserves): no difference
        Assert.Equal(8, TopBarIslands.Side);            // topbar.css:33 #bar padding 0 8px
        Assert.Equal(10, TopBarIslands.GroupGap);       // topbar.css:32 #bar gap 10px
        Assert.Equal(0, TopBarIslands.LeftGap);         // topbar.css:123 #left: no gap
        Assert.Equal(2, TopBarIslands.RightGap);        // topbar.css:124 #right gap 2px
        Assert.Equal(22, TopBarIslands.BtnH);           // topbar.css:130 .t height 22px
        Assert.Equal(9, TopBarIslands.BtnPadX);         // topbar.css:130 .t padding 0 9px
        Assert.Equal(6, TopBarIslands.BtnRadius);       // topbar.css:130 var(--lg-r-ctl); glass-light.css:187 (:331 dark) 6px
        Assert.Equal(600, TopBarIslands.BoldWeight);    // topbar.css:134 .t.bold font-weight 600
        Assert.Equal(8, TopBarIslands.GlyphPadX);       // topbar.css:137 .t.glyph padding 0 8px
        Assert.Equal(14, TopBarIslands.Glyph);          // topbar.css:138 .t.glyph svg 14px
        Assert.Equal(8, TopBarIslands.MorePadX);        // topbar.css:136 .t.more padding 0 8px
        Assert.Equal(14, TopBarIslands.MoreFs);         // topbar.css:136 .t.more font-size 14px
        Assert.Equal(7, TopBarIslands.ToolPadX);        // topbar.css:303 .t.tool padding 0 7px (beats :137 by order)
        Assert.Equal(4, TopBarIslands.TimerGap);        // topbar.css:304 the timer's margin-left 4px
        Assert.Equal(12.5, TopBarIslands.TextFsLight);  // topbar.css:22 body font-size 12.5px
        Assert.Equal(13, TopBarIslands.TextFsDark);     // topbar.css:280 dark body font-size 13px
        Assert.Equal(12.5, TopBarIslands.TextFs(false));
        Assert.Equal(13, TopBarIslands.TextFs(true));
        Assert.Equal(8, TopBarIslands.StatPadX);        // topbar.css:145 .st padding 0 8px
        Assert.Equal(5, TopBarIslands.StatGap);         // topbar.css:145 .st gap 5px
        Assert.Equal(11, TopBarIslands.StatKeyFs);      // topbar.css:148 .st .k font-size 11px (weight 600)
        Assert.Equal(20, TopBarIslands.StatKeySpacing); // topbar.css:148 letter-spacing .02em (WinUI thousandths of an em)
        Assert.Equal(11.5, TopBarIslands.PausedFs);     // topbar.css:156 .paused font-size 11.5px
        Assert.Equal(8, TopBarIslands.PausedPadX);      // topbar.css:156 .paused padding 0 8px
        // centred in the band (topbar.css:32 align-items: center): 3 DIP above and below the 22 DIP buttons
        Assert.Equal(3, TopBarIslands.ItemTop(TopBarRules.BarDip));
        Assert.Equal(TopBarRules.BarDip, TopBarIslands.ItemTop(TopBarRules.BarDip) * 2 + TopBarIslands.BtnH);
    }

    [Theory]
    [InlineData(1920, 610, 62)]
    [InlineData(1366, 650, 62)]
    [InlineData(1280, 0, 0)]
    public void The_menus_room_takes_off_the_two_sides_and_the_measured_hosts_with_their_gaps(double barW, double statsW, double toolsW)
    {
        double want = barW - 8 - 8 - statsW - toolsW;
        Assert.Equal(want, TopBarIslands.LeftRoom(barW, statsW, toolsW));
    }

    [Fact]
    public void The_dark_strip_and_menu_sizes_and_when_the_titles_are_fitted_again_TOP_200_TOP_009()
    {
        Assert.Equal((11.5, 12.0), (TopBarIslands.WordsFs(false), TopBarIslands.WordsFs(true)));
        Assert.Equal((1.5, 1.6), (TopBarIslands.IconStroke(false), TopBarIslands.IconStroke(true)));
        Assert.Equal((20.0, 24.0), (TopBarIslands.NameBoxH(false), TopBarIslands.NameBoxH(true)));
        Assert.Equal((6.0, 10.0), (TopBarIslands.NameBoxPadX(false), TopBarIslands.NameBoxPadX(true)));
        Assert.Equal((4.0, 6.0), (TopBarIslands.NameBoxRadius(false), TopBarIslands.NameBoxRadius(true)));
        Assert.Equal((5.0, 4.0), (TopBarIslands.StatBoxPad(false), TopBarIslands.StatBoxPad(true)));
        Assert.False(TopBarIslands.RefitFor(500, 500));
        Assert.False(TopBarIslands.RefitFor(500, 520));   // a figure lost a digit: nothing moves
        Assert.True(TopBarIslands.RefitFor(500, 499));    // the stats grew: the titles would run under them
        Assert.True(TopBarIslands.RefitFor(500, 600));    // a stat went: the menus in "»" may fit again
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
    public void The_menus_stats_and_tools_sit_on_the_ground_with_Electrons_sides_gaps_and_buttons()
    {
        // each group in a host with no LevitatePanel and so no frost, dim, film, separation or sheen; the whole band tall,
        // its buttons centred; 8 DIP sides, 10 DIP between the menus and the stats, 2 DIP between the stats and the tools
        string code = Src("TopBarSurface.Islands.cs");
        Assert.Contains("_menusHost = OnGround(\"topbar.menus\", \"Menu bar\", \"menus\", _left, 0, HorizontalAlignment.Left, band, 0);", code);
        Assert.Contains("_statsHost = OnGround(\"topbar.stats\", \"Computer stats\", \"stats\", _right, 1, HorizontalAlignment.Right, band, TopBarIslands.GroupGap);", code);
        Assert.Contains("_toolsHost = OnGround(\"topbar.tools\", \"Tools\", \"tools\", _tools, 2, HorizontalAlignment.Right, band, TopBarIslands.RightGap);", code);
        Assert.Equal(3, Regex.Matches(code, @"= OnGround\(").Count);
        Assert.Contains("_bar.Padding = new Thickness(TopBarIslands.Side, 0, TopBarIslands.Side, 0);", code);
        Assert.Contains("_bar.ColumnSpacing = 0;", code);
        Assert.Contains("_left.Spacing = TopBarIslands.LeftGap;", code);
        Assert.Contains("_right.Spacing = TopBarIslands.RightGap;", code);
        Assert.Contains("Spacing = TopBarIslands.RightGap };", code);   // the tools' own row
        var host = Regex.Match(code, @"UiaGrid OnGround\((?<body>.*?)\n    \}", RegexOptions.Singleline);
        Assert.True(host.Success, "no OnGround in TopBarSurface.Islands.cs");
        string body = host.Groups["body"].Value;
        Assert.DoesNotContain("LevitatePanel", body);
        Assert.DoesNotContain("Layers", body);
        Assert.DoesNotContain("Hover", body);
        Assert.DoesNotContain("CornerRadius", body);
        foreach (var part in new[] { "Height = band", "Margin = new Thickness(gap, 0, 0, 0)", "Background = ClearBrush()", "content.Margin = new Thickness(0);", "content.VerticalAlignment = VerticalAlignment.Center;" })
            Assert.Contains(part, body);
        // nothing raises the ground under them: no tint, film or guard of their own (look-sync v2 "The ground has no raise")
        foreach (var raise in new[] { "Film", "Tint", "Guard", "Shadow" })
            Assert.DoesNotContain(raise, body);
        // the buttons, glyphs and type: Electron's, through TopBarIslands (TopBarSurface.cs)
        string bar = Src("TopBarSurface.cs");
        foreach (var part in new[] {
            "b.CornerRadius = new CornerRadius(_islands ? TopBarIslands.BtnRadius : Dbl(\"LgRCtl\", 6))",
            "b.FontSize = _islands ? TopBarIslands.TextFs(_dark) : _dark ? 13 : 12.5",
            "b.Height = TopBarIslands.BtnH; b.Padding = new Thickness(TopBarIslands.BtnPadX, 0, TopBarIslands.BtnPadX, 0);",
            "b.Padding = new Thickness(TopBarIslands.GlyphPadX, 0, TopBarIslands.GlyphPadX, 0); b.Content = Glyph(GlyphPath, TopBarIslands.Glyph,",
            "b.Padding = new Thickness(TopBarIslands.StatPadX, 0, TopBarIslands.StatPadX, 0);",
            "Spacing = TopBarIslands.StatGap };",
            "if (_islands) v.FontSize = TopBarIslands.TextFs(_dark);",
            "Glyph(TimerPath, TopBarIslands.Glyph,",
            "Glyph(NotePath, TopBarIslands.Glyph,",
            "tool.Padding = new Thickness(TopBarIslands.ToolPadX, 0, TopBarIslands.ToolPadX, 0);",
            "timer.Margin = new Thickness(TopBarIslands.TimerGap, 0, 0, 0);",
            "FontSize = TopBarIslands.WordsFs(_dark)",
            "FontSize = _islands ? TopBarIslands.TextFs(_dark) : _dark ? 13 : 12.5 };   // 1ch",
        })
            Assert.Contains(part, bar);
        Assert.DoesNotContain("BoldMaxW", bar);   // Electron caps no title (the app's name gives way through Fit)
        // the menus room takes the measured stats and tools hosts off (their margins are their gaps)
        Assert.Contains("TopBarIslands.LeftRoom(_root.ActualWidth, _statsHost.DesiredSize.Width, _toolsHost.DesiredSize.Width)", bar);
    }

    [Fact]
    public void A_stat_value_has_tabular_digits_like_Electrons_st()
    {
        // topbar.css:145 .st { font-variant-numeric: tabular-nums } -> Tabular() (TopBarSurface.cs, since 1239a718): the
        // value is a Run with Typography NumeralAlignment.Tabular; a refusal is logged once and the cell keeps its MinWidth
        string bar = Src("TopBarSurface.cs");
        Assert.Contains("var run = Tabular(\"\");", bar);                       // made once per stat key (MakeCell)
        Assert.Contains("return new Cell { B = b, K = k, V = run, T = v };", bar);
        Assert.Contains("if (cell.V.Text != c.Value) cell.V.Text = c.Value;", Regex.Match(bar, @"void StyleCell\(.*?\n    \}", RegexOptions.Singleline).Value);   // a redraw keeps the Run too
        Assert.Contains("if (cell.V.Text != c.Value) cell.V.Text = c.Value;", bar);   // the 1 s sample keeps the same Run
        var fn = Regex.Match(bar, @"Microsoft\.UI\.Xaml\.Documents\.Run Tabular\(string text\)(?<body>.*?)\n    \}", RegexOptions.Singleline);
        Assert.True(fn.Success, "no Tabular(string) in TopBarSurface.cs");
        string body = fn.Groups["body"].Value;
        Assert.Contains("Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(run, FontNumeralAlignment.Tabular);", body);
        Assert.Contains("if (!_tabularSaid) { _tabularSaid = true; _ctx.Log.Line(", body);
        Assert.Contains("bool _tabularSaid;", bar);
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
        Assert.Contains("IslandsInk.Token(side == InkSide.Light, LvFor(lg), _ctx.Log.Line)", ink);   // hover / pressed fills only
        Assert.Contains("var r = _plan.Decide(l.Ground, l.Alpha, check, items);", ink);           // Core InkPlan over the laid picture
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
        Assert.Contains("v.Foreground = Ib(sid, ink);", bar);                                   // a stat cell's value, restyled
        Assert.Contains("cell.T.Foreground = Ib(\"topbar.stat.\" + c.Key, ink);", bar);          // the 1 s sample: words only, same side
        Assert.Contains("_glass.Relaid += why => { GlassSaid(); Inks(why); };", bar);                              // decided again when the ground is
        Assert.Contains("Inks(\"the layout changed: \" + why);", Code("TopBarSurface.Islands.cs"));
        // a side is kept per item id and read before anything is drawn
        string ink = Code("TopBarSurface.Ink.cs");
        Assert.Contains("InkSide SideOf(string id) => _plan.SideOf(id) ?? (_glass?.Laid is null ? TopBarInk.ThemeSide(_dark) : InkSide.Light);", ink);
        Assert.DoesNotMatch(new Regex(@"DispatcherTimer|ThreadPoolTimer|\.Tick\b|CompositionTarget"), ink);   // never per frame
        Assert.Contains("if (!r.Decided) return;", ink);   // nothing moved (a theme change over the same ground): nothing re-drawn
    }

    /// look-sync topbar-ink 09fce99: every text and icon on the bare bar is the full-strength ink of its side (no ink-2),
    /// a warn role the side's warn ink; the notes button's warn dot counts as a warn ink.
    [Fact]
    public void Every_bar_text_and_icon_is_full_strength_ink_and_a_warn_role_the_warn_pair()
    {
        string ink = Code("TopBarSurface.Ink.cs");
        Assert.Contains("\"LgInk\" or \"LgInk2\" or \"LgInk3\" => InkBrush(side, false),", ink);
        Assert.Contains("\"LgWarn\" => InkBrush(side, true),", ink);
        Assert.Contains("var c = TopBarInk.InkOf(side, warn);", ink);
        Assert.DoesNotContain("LvBarInk", ink);   // no LvBarInk / LvBarInk2 token for an item's words
        Assert.Contains("(id == \"topbar.tool.notes\" && TopBarModel.NotesButton(_notesView).Bad)", ink);
        Assert.Contains("Inks(\"the notes button's warn ink changed\");", Code("TopBarSurface.Notes.cs"));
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
