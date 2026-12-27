using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.Spotify;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = global::Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Bar.Media;

/// <summary>
/// The Spotify part of the now-playing card (ui/bar/spotify.js, in the floating look): a head row that opens it, Up next
/// and Library, the like / shuffle / repeat tools, one list, the search box and More. It only draws a
/// <see cref="SpotView"/> and hands every press to the <see cref="SpotifyCard"/>, which holds the words and the rules.
/// The list is rebuilt only when what it shows changed, so a hover, the focus and the scroll survive the 8 s refresh.
/// Colours are the card's tokens, read again on every paint. UI thread only. Ids: media.spot.*.
/// </summary>
internal sealed class SpotifySection
{
    const double RowH = 40, Art = 32;
    /// The islands look (panels/media.css .spq): PanelInk.Islands, fixed for the run.
    static bool Lv => PanelInk.Islands;
    /// The small lines' size.
    static double Sm => Lv ? 11 : 11.5;

    public readonly StackPanel Root = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    readonly Border _rule = new() { Height = 1, Margin = new Thickness(0, 0, 0, 8) };
    readonly Button _head, _idle, _warnBtn, _tabQueue, _tabLib, _heart, _shuffle, _repeat, _clear, _more, _window, _quit;
    readonly TextBlock _headName = T(13), _hint = T(Sm), _pause = T(Sm), _noteShut = T(Sm), _noteOpen = T(Sm), _warn = T(Sm), _typing = T(Sm), _folded = T(Sm),
        _line = T(Sm), _problem = T(Sm), _fine = T(Sm), _game = T(Sm), _autoMore = T(Sm), _autoFail = T(Sm);
    readonly Border _headIco = new() { Width = 16, Height = 16 }, _headChev = new() { Width = 12, Height = 12 }, _searchIco = new() { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _body = new(), _list = new(), _tools = new() { Orientation = Orientation.Horizontal, Spacing = Lv ? 4 : 2 }, _moreBox = new() { Padding = new Thickness(12, 4, 12, 0) },
        _moreBtns = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 4) };
    readonly Grid _bar = new() { Margin = new Thickness(0, 4, 0, 8), Height = 28 }, _warnRow = new() { Margin = new Thickness(12, 8, 0, 0), ColumnSpacing = 8 },
        _box = new() { Height = 36, Margin = new Thickness(0, 8, 0, 0), CornerRadius = new CornerRadius(8), Padding = Lv ? new Thickness(10, 0, 2, 0) : new Thickness(12, 0, 4, 0), ColumnSpacing = 8 };   // the islands box keeps 2 of it for its focus ring
    readonly ScrollViewer _scroll = Scroller(), _moreScroll = Scroller();
    readonly TextBox _q;
    readonly Switch _gameClose, _gameBack, _auto;

    readonly SpotifyCard _card;
    readonly Func<string, Brush> _b;
    // the hover and press fills the button template reads: one brush each for the section, recoloured per paint
    readonly SolidColorBrush _hover = new(), _press = new(), _none = new();
    // the islands look: the fill of the row the keyboard is on, a pill's fills and an accent pill's
    readonly SolidColorBrush _keyed = new(), _pillOver = new(), _pillPress = new(), _accOver = new(), _accPress = new();
    readonly Dictionary<string, SolidColorBrush> _field = new(StringComparer.Ordinal);

    sealed record Drawn(SpotRow Row, Button Main, Grid Box, StackPanel Tools, FrameworkElement Tick, FrameworkElement Words);
    readonly List<Drawn> _rows = new();
    readonly Dictionary<string, ImageSource> _pics = new(StringComparer.Ordinal);
    string _sig = "", _typed = "", _rove = "";
    bool _dark, _clearGone;

    /// The search box wants the keyboard (a click or Tab into it). The bar answers with <see cref="SpotifyCard.Typing"/>.
    public Action? WantKeys;

    public SpotifySection(SpotifyCard card, Func<string, Brush> token)
    {
        _card = card; _b = token;
        Uia(Root, "media.spot", "Spotify");
        Root.Children.Add(_rule);

        // head: glyph, name, hint, chevron (36 high)
        var head = Cols(8, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
        _headName.Text = "Spotify"; _headName.FontWeight = FontWeights.Medium;
        _hint.TextAlignment = TextAlignment.Right;
        Uia(_hint, "media.spot.hint", "");
        Put(head, 0, _headIco); Put(head, 1, _headName); Put(head, 2, _hint); Put(head, 3, _headChev);
        _head = Flat("media.spot.head", head);
        _head.Height = 36; if (Lv) _head.CornerRadius = new CornerRadius(8); _head.Padding = new Thickness(8, 0, 8, 0); _head.HorizontalAlignment = HorizontalAlignment.Stretch;
        _head.Click += (_, _) => _card.Toggle();
        Root.Children.Add(_head);

        Line(_pause, "media.spot.pause", new Thickness(8, 0, 8, 2));
        Root.Children.Add(_pause);
        _idle = Pill("media.spot.liked", true);
        _idle.Margin = new Thickness(8, 6, 0, 0);
        Root.Children.Add(_idle);
        Line(_noteShut, "media.spot.note", new Thickness(8, 6, 8, 0));
        Root.Children.Add(_noteShut);
        Root.Children.Add(_body);

        // the bar: two tabs and the player's three tools
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Lv ? 4 : 2 };
        Uia(tabs, "media.spot.tabs", "Spotify lists");
        _tabQueue = Tab("media.spot.tab.queue", "tab:queue"); _tabLib = Tab("media.spot.tab.lib", "tab:lib");
        tabs.Children.Add(_tabQueue); tabs.Children.Add(_tabLib);
        _bar.Children.Add(tabs);
        _heart = Tool("media.spot.like", "like"); _shuffle = Tool("media.spot.shuffle", "shuffle"); _repeat = Tool("media.spot.repeat", "repeat");
        _tools.Children.Add(_heart); _tools.Children.Add(_shuffle); _tools.Children.Add(_repeat);
        Put(_bar, 1, _tools);
        _body.Children.Add(_bar);

        // the list
        Uia(_list, "media.spot.list", "Spotify");
        _scroll.Content = _list;
        _list.PreviewKeyDown += ListKey;
        _body.Children.Add(_scroll);

        // the search box
        _box.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _box.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _box.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _q = SearchBox();
        _clear = Flat("media.spot.clear", null);
        _clear.Width = _clear.Height = 28; _clear.VerticalAlignment = VerticalAlignment.Center;
        Name(_clear, "Clear the search", SpotifyCardView.ClearTip);
        _clear.Click += (_, _) => { _card.ClearSearch(); _q.Focus(FocusState.Programmatic); };
        Put(_box, 0, _searchIco); Put(_box, 1, _q); Put(_box, 2, _clear);
        _body.Children.Add(_box);
        Line(_typing, "media.spot.typing", new Thickness(12, 6, 8, 0));
        _body.Children.Add(_typing);
        Line(_noteOpen, "media.spot.note", new Thickness(12, 8, 8, 0));
        _body.Children.Add(_noteOpen);

        // Spotify's window is showing or nobody watches it: a line and its fix
        _warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Line(_warn, "media.spot.warn", new Thickness(0)); _warn.VerticalAlignment = VerticalAlignment.Center;
        _warnBtn = Pill("media.spot.warn.act");
        _warnRow.Children.Add(_warn); Put(_warnRow, 1, _warnBtn);
        _body.Children.Add(_warnRow);
        Line(_folded, "media.spot.folded", new Thickness(12, 8, 8, 0));
        _body.Children.Add(_folded);

        // More
        _more = Flat("media.spot.more", null);
        if (Lv) _more.CornerRadius = new CornerRadius(8);
        _more.Height = 28; _more.Padding = new Thickness(12, 0, 8, 0); _more.Margin = new Thickness(0, 4, 0, 0); _more.HorizontalAlignment = HorizontalAlignment.Left;
        _more.Click += (_, _) => _card.Do("more");
        _body.Children.Add(_more);
        Line(_line, "media.spot.line", new Thickness(0)); Line(_problem, "media.spot.problem", new Thickness(0, 4, 0, 0)); Line(_fine, "media.spot.fine", new Thickness(0, 4, 0, 0));
        Line(_game, "media.spot.game", new Thickness(0, 4, 0, 0)); Line(_autoMore, "media.spot.auto.line", new Thickness(0, 4, 0, 0)); Line(_autoFail, "media.spot.auto.fail", new Thickness(0, 4, 0, 0));
        _window = Pill("media.spot.window"); _quit = Pill("media.spot.quit");
        _moreBtns.Children.Add(_window); _moreBtns.Children.Add(_quit);
        _gameClose = new Switch(this, "media.spot.gameclose", "gameclose"); _gameBack = new Switch(this, "media.spot.gameback", "revive"); _auto = new Switch(this, "media.spot.autopause", "autopause");
        foreach (var e in new FrameworkElement[] { _line, _moreBtns, _problem, _fine, _gameClose.Root, _gameBack.Root, _game, _auto.Root, _autoMore, _autoFail }) _moreBox.Children.Add(e);
        _moreScroll.Content = _moreBox;
        _body.Children.Add(_moreScroll);
    }

    // ------------------------------------------------------------------ paint

    public void Paint(SpotView v, bool dark)
    {
        Root.Visibility = Vis(v.Show);
        if (!v.Show) return;
        bool flip = dark != _dark;
        _dark = dark;
        _hover.Color = Ink("LgHover"); _press.Color = Ink("LgPress");
        if (Lv)
        {
            _keyed.Color = _pillOver.Color = Ink("LvBarFillOn"); _pillPress.Color = Ink("LvBarFillHover");
            var acc = Ink("LgAcc");
            acc.A = 230; _accOver.Color = acc;
            acc.A = 204; _accPress.Color = acc;
        }
        _rule.Background = _b("LgDivider");
        _headName.Foreground = _b("LgInk");
        _headIco.Child = MediaPics.Glyph("queue", 16, _b("LgInk2"));
        _headChev.Child = MediaPics.Glyph(v.Open ? "up" : "down", 12, _b("LgInk3"));
        Say(_hint, v.Hint, "", v.HintBad ? "LgWarn" : "LgInk3");
        Name(_head, v.Hint != "" ? "Spotify · " + v.Hint : "Spotify", v.HeadTip);
        AutomationProperties.SetItemStatus(_head, v.Open ? "open" : "shut");
        Say(_pause, v.Pause, v.PauseTip, v.PauseBad ? "LgDanger" : "LgInk3");
        PaintPill(_idle, v.Idle, "play", true);
        Say(_noteShut, v.Open ? "" : v.Note, v.NoteRaw, v.NoteBad ? "LgDanger" : "LgInk2");
        _body.Visibility = Vis(v.Open);
        if (!v.Open) { Drop(); return; }

        _bar.Visibility = _box.Visibility = Vis(v.Connected);
        PaintTab(_tabQueue, v.QueueTab); PaintTab(_tabLib, v.LibTab);
        _libStop = v.LibTab is { On: true }; TabStop();
        PaintTool(_heart, v.Heart, v.Heart is { On: true } ? "hearted" : "heart", false);
        PaintTool(_shuffle, v.Shuffle, "shuffle", false);
        PaintTool(_repeat, v.Repeat, "repeat", v.RepeatOne);
        PaintList(v.Items, flip);
        if (v.Connected) PaintSearch(v);
        Say(_typing, v.Connected ? v.Typing : "", "", "LgWarn");
        Say(_noteOpen, v.Note, v.NoteRaw, v.NoteBad ? "LgDanger" : "LgInk2");
        _warnRow.Visibility = Vis(v.Warn != "");
        Say(_warn, v.Warn, v.WarnRaw, "LgWarn");
        PaintPill(_warnBtn, v.WarnAct, "", false);
        PaintMore(v);
    }

    void PaintMore(SpotView v)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = v.More?.Text ?? "", FontSize = 12, FontWeight = Lv ? FontWeights.Medium : FontWeights.Normal, Foreground = _b("LgInk2"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(MediaPics.Glyph(v.MoreOpen ? "up" : "down", 12, _b("LgInk3")));
        if (v.MoreFlag) row.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = _b("LgWarn"), VerticalAlignment = VerticalAlignment.Center });
        _more.Content = row;
        _more.Visibility = Vis(v.More != null);
        Name(_more, v.More?.Text ?? "", v.More?.Tip ?? "");
        AutomationProperties.SetItemStatus(_more, (v.MoreOpen ? "open" : "shut") + (v.MoreFlag ? "; flag" : ""));
        _moreScroll.Visibility = Vis(v.MoreOpen);
        if (!v.MoreOpen) return;
        Say(_line, v.Line, v.LineTip, "LgInk2");
        _moreBtns.Visibility = Vis(v.Window != null || v.Quit != null);
        PaintPill(_window, v.Window, "", false); PaintPill(_quit, v.Quit, "", false);
        Say(_problem, v.Problem, v.ProblemRaw, "LgDanger");
        Say(_fine, v.Fine, "", "LgInk3");
        _gameClose.Paint(v.GameClose); _gameBack.Paint(v.GameBack);
        Say(_game, v.Game, "", v.GameBad ? "LgDanger" : "LgInk3");
        _auto.Paint(v.Auto);
        Say(_autoMore, v.AutoMore, "", "LgInk3");
        Say(_autoFail, v.AutoFail, "", "LgDanger");
    }

    void PaintTab(Button b, SpotAct? a)
    {
        b.Visibility = Vis(a != null);
        if (a == null) return;
        b.Content = new TextBlock { Text = a.Text, FontSize = Lv ? 12 : 12.5, FontWeight = FontWeights.Medium, Foreground = _b(a.On ? "LgInk" : "LgInk2") };
        b.Background = a.On && !Lv ? _b("LgTile") : _none;   // .spq-tab.on: the text ink is what says it
        Name(b, a.Text, a.Tip);
        AutomationProperties.SetItemStatus(b, a.On ? "on" : "off");
    }

    /// A tool that cannot act is dimmed, not dead: its tooltip says why, so it stays under the pointer.
    void PaintTool(Button b, SpotAct? a, string glyph, bool one)
    {
        b.Visibility = Vis(a != null);
        if (a == null) return;
        var g = MediaPics.Glyph(glyph, 16, _b(Lv && !a.Enabled ? "LvBarInk4" : a.On ? "LgAcc" : "LgInk2"));
        if (one)
        {
            var both = new Grid { Width = 16, Height = 16 };
            both.Children.Add(g);
            both.Children.Add(new TextBlock { Text = "1", FontSize = 7.5, FontWeight = FontWeights.Bold, Foreground = _b("LgAcc"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            b.Content = both;
        }
        else b.Content = g;
        b.Opacity = a.Busy ? .55 : a.Enabled || Lv ? 1 : .45;
        Name(b, a.Text, a.Tip);
        AutomationProperties.SetItemStatus(b, Status(a) + (one ? "; one" : ""));
    }

    void PaintPill(Button b, SpotAct? a, string glyph, bool primary)
    {
        b.Visibility = Vis(a != null);
        if (a == null) return;
        b.Tag = a.Id;
        var ink = _b(a.Armed ? "LgDanger" : primary ? "LgAccOn" : "LgInk");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (glyph != "") row.Children.Add(MediaPics.Glyph(glyph, 12, ink));
        row.Children.Add(new TextBlock { Text = a.Text, FontSize = 12, FontWeight = Lv ? FontWeights.Medium : FontWeights.Normal, Foreground = ink });
        b.Content = row;
        b.Background = primary && !a.Armed ? _b("LgAcc") : _b("LgTile");
        b.BorderThickness = new Thickness(a.Armed && !Lv ? 1 : 0);
        b.BorderBrush = a.Armed ? _b("LgDanger") : _none;
        b.Opacity = a.Busy ? .55 : 1;
        Name(b, a.Text, a.Tip);
        AutomationProperties.SetItemStatus(b, Status(a));
    }
    static string Status(SpotAct a) => (a.Enabled ? "" : "off; ") + (a.On ? "on" : a.Armed ? "armed" : "ready") + (a.Busy ? "; busy" : "");

    // ------------------------------------------------------------------ the list

    void PaintList(IReadOnlyList<SpotItem> items, bool flip)
    {
        var sig = SpotifyCardView.Sig(items);
        if (sig == _sig && !flip) return;
        _sig = sig;
        int at = _rows.FindIndex(r => r.Main.FocusState != FocusState.Unfocused);
        string key = at >= 0 ? _rows[at].Row.Key : "";
        _rows.Clear(); _list.Children.Clear();
        foreach (var i in items)
        {
            if (i.Section != "") _list.Children.Add(Words(i.Section, Sm, "LgInk2", new Thickness(12, 8, 8, 4), true));
            else if (i.Fine != "") _list.Children.Add(Words(i.Fine, Sm, "LgInk3", new Thickness(12, 8, 8, 4), false));
            else if (i.Block != null) _list.Children.Add(Block(i.Block));
            else if (i.Row != null) _list.Children.Add(Row(i.Row));
            else _list.Children.Add(Waiting());
        }
        Rove(_rows.Find(r => r.Row.Key == _rove) ?? _rows.FirstOrDefault());
        // a removed row hands the focus to the one that took its place
        if (at >= 0 && _rows.Count > 0) Take((_rows.Find(r => r.Row.Key == key) ?? _rows[Math.Min(at, _rows.Count - 1)]).Main, FocusState.Programmatic);
    }

    TextBlock Words(string text, double size, string ink, Thickness pad, bool strong)
    {
        var t = T(size);
        t.Text = text; t.Foreground = _b(ink); t.Padding = pad; t.TextWrapping = TextWrapping.Wrap;
        if (strong) t.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetName(t, text);
        return t;
    }

    Grid Waiting()
    {
        var g = new Grid { Height = RowH, Padding = new Thickness(12, 0, 8, 0), ColumnSpacing = 12, Opacity = .6 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Art) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new Border { Width = Art, Height = Art, CornerRadius = new CornerRadius(6), Background = _b("LgTile") });
        Put(g, 1, new Border { Width = 120, Height = 8, CornerRadius = new CornerRadius(4), Background = _b("LgTile"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        return g;
    }

    StackPanel Block(SpotBlock k)
    {
        var s = new StackPanel { Padding = Lv ? new Thickness(16, 32, 16, 32) : new Thickness(16, 20, 16, 20), HorizontalAlignment = HorizontalAlignment.Center, Spacing = Lv ? 4 : 6 };
        Uia(s, "media.spot.state", k.Head);
        if (k.Icon != "")
            s.Children.Add(new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(Lv ? 12 : 10), Background = _b("LgTile"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, Lv ? 8 : 6),
                Child = MediaPics.Glyph(k.Icon, Lv ? 20 : 18, _b(k.Bad ? "LgWarn" : "LgInk2")),
            });
        var head = Words(k.Head, Lv ? 14 : 13, k.Dim ? "LgInk2" : "LgInk", default, true); head.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetAutomationId(head, "media.spot.state.head");
        s.Children.Add(head);
        if (k.Line != "")
        {
            var line = Words(k.Line, 12, "LgInk2", default, false); line.TextAlignment = TextAlignment.Center;
            AutomationProperties.SetAutomationId(line, "media.spot.state.line");
            if (k.Raw != "" && k.Raw != k.Line) { ToolTipService.SetToolTip(line, k.Raw); AutomationProperties.SetHelpText(line, k.Raw); }
            s.Children.Add(line);
        }
        if (k.Act is { } a)
        {
            var b = Pill("media.spot.state.act", k.Primary && !a.Armed);
            b.HorizontalAlignment = HorizontalAlignment.Center; b.Margin = new Thickness(0, 6, 0, 0);
            PaintPill(b, a, "", k.Primary);
            s.Children.Add(b);
        }
        return s;
    }

    Grid Row(SpotRow r)
    {
        var box = new Grid { Height = RowH, CornerRadius = new CornerRadius(8), Background = _none };
        var pic = new Border { Width = Art, Height = Art, CornerRadius = new CornerRadius(r.Round ? Art / 2 : 6), Background = _b(Lv && r.Liked ? "LvBarFillOn" : "LgTile") };
        pic.Child = MediaPics.Glyph(r.Liked ? "hearted" : r.Kind is "playlist" or "album" ? "queue" : "note", 16, _b(r.Liked ? "LgAcc" : "LgInk3"));
        if (r.PicTip != "") ToolTipService.SetToolTip(pic, r.PicTip);
        if (r.Image != "") Picture(pic, r);
        var name = T(Lv ? 13 : 12.5); name.Text = r.Name; name.TextTrimming = TextTrimming.CharacterEllipsis; name.Foreground = _b(r.Current ? "LgAcc" : "LgInk");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(name);
        if (r.Sub != "") { var sub = T(11); sub.Text = r.Sub; sub.TextTrimming = TextTrimming.CharacterEllipsis; sub.Foreground = _b("LgInk3"); words.Children.Add(sub); }
        var line = Cols(12, new GridLength(Art), new GridLength(1, GridUnitType.Star));
        line.Children.Add(pic); Put(line, 1, words);

        var main = Flat("media.spot.row", line);
        main.HorizontalAlignment = HorizontalAlignment.Stretch; main.VerticalAlignment = VerticalAlignment.Stretch; main.Padding = new Thickness(12, 0, 8, 0);
        main.Resources["ButtonBackgroundPointerOver"] = _none;   // the whole row lights, not the button in it
        main.UseSystemFocusVisuals = false;   // the row's own: the fill and the accent tick
        main.IsTabStop = false; main.Opacity = r.Busy ? .55 : 1;
        Name(main, r.Say, r.Tip);
        AutomationProperties.SetItemStatus(main, (r.Current ? "current" : "") + (r.Busy ? "; busy" : ""));
        main.Click += (_, _) => _card.Play(r);
        box.Children.Add(main);

        var tick = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = _b("LgAcc"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 0, 0), IsHitTestVisible = false, Opacity = 0 };
        box.Children.Add(tick);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Opacity = 0 };
        // The tools take a press from the start, not only once they show: a move and a press can come in one go, and the
        // press would fall through to the row and play it. A finger never sees them, so its tap on their place plays the row.
        bool finger = false;
        foreach (var a in r.Tools)
        {
            var t = Flat("media.spot.row." + a.Id, MediaPics.Glyph(a.Id switch { "up" => "up", "down" => "down", "remove" => "x", _ => a.On ? "check" : "plus" }, 14, _b(Lv && !a.Enabled && !a.On ? "LvBarInk4" : a.On ? "LgAcc" : "LgInk2")));
            t.Width = t.Height = 28; t.IsTabStop = false; t.AllowFocusOnInteraction = false;   // the row's keys do the same (its tooltip says which)
            t.Opacity = a.Enabled || a.On || Lv ? 1 : .35;
            Name(t, a.Text + ": " + r.Name, a.Tip);
            AutomationProperties.SetItemStatus(t, Status(a));
            var act = a;
            t.Click += (_, _) => { if (finger) _card.Play(r); else if (act.Enabled) _card.Tool(r, act.Id); };
            tools.Children.Add(t);
        }
        box.Children.Add(tools);

        var d = new Drawn(r, main, box, tools, tick, words);
        bool over = false;
        // Exits bubble up from the row's own children: only a pointer outside the row has left it, else going from the
        // words to a tool would hide the tools and the press would play the row.
        box.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, e) => { finger = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch; if (over) return; over = true; Lit(d, true); }), true);
        box.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, e) => {
            var p = e.GetCurrentPoint(box).Position;
            if (p.X >= 0 && p.Y >= 0 && p.X < box.ActualWidth && p.Y < box.ActualHeight) return;
            over = false; Lit(d, Keyed(main));
        }), true);
        main.GotFocus += (_, _) => { Rove(d); Lit(d, over || Keyed(main)); };
        main.LostFocus += (_, _) => { d.Tick.Opacity = 0; Lit(d, over); };
        _rows.Add(d);
        return box;
    }
    static bool Keyed(Button b) => b.FocusState is FocusState.Keyboard or FocusState.Programmatic;

    /// Hover or keyboard focus: the fill and the row's own tools, which take their room from the words only then.
    void Lit(Drawn d, bool on)
    {
        d.Box.Background = !on ? _none : Lv && Keyed(d.Main) ? _keyed : _hover;
        d.Tools.Opacity = on ? 1 : 0;
        d.Words.Margin = new Thickness(0, 0, on ? d.Row.Tools.Count * 28 : 0, 0);
        d.Tick.Opacity = Keyed(d.Main) ? 1 : 0;
    }

    /// The list is one Tab stop: the row last walked to.
    void Rove(Drawn? to)
    {
        _rove = to?.Row.Key ?? "";
        foreach (var r in _rows) r.Main.IsTabStop = ReferenceEquals(r, to);
    }

    async void Picture(Border box, SpotRow r)
    {
        if (!_pics.TryGetValue(r.Image, out var img))
        {
            if (await MediaPics.Load(r.Image) is not { } got) return;   // the kind's glyph stays
            _pics[r.Image] = img = got;
        }
        box.Child = new Image { Source = img, Width = Art, Height = Art, Stretch = Stretch.UniformToFill };
    }

    /// The card or the section shut: the rows and their pictures are let go.
    public void Drop()
    {
        if (_sig == "" && _pics.Count == 0) return;
        _sig = ""; _rove = ""; _rows.Clear(); _list.Children.Clear(); _pics.Clear();
    }

    // ------------------------------------------------------------------ keys

    void ListKey(object sender, KeyRoutedEventArgs e)
    {
        int i = _rows.FindIndex(r => ReferenceEquals(r.Main, e.OriginalSource));
        if (i < 0) return;
        var row = _rows[i].Row;
        string tool = e.Key switch
        {
            VirtualKey.Up when e.KeyStatus.IsMenuKeyDown => "up",
            VirtualKey.Down when e.KeyStatus.IsMenuKeyDown => "down",
            VirtualKey.Delete or VirtualKey.Back => "remove",
            VirtualKey.Enter when Shift() => "add",
            _ => "",
        };
        if (tool != "")
        {
            e.Handled = true;
            if (row.Tools.Any(t => t.Id == tool && t.Enabled)) _card.Tool(row, tool);
            return;
        }
        int to = e.Key switch { VirtualKey.Up => i - 1, VirtualKey.Down => i + 1, VirtualKey.Home => 0, VirtualKey.End => _rows.Count - 1, _ => int.MinValue };
        if (to == int.MinValue) return;
        e.Handled = true;
        if (to < 0) { if (_typed != "") _q.Focus(FocusState.Keyboard); return; }
        GoTo(Math.Min(to, _rows.Count - 1));
    }
    void GoTo(int i)
    {
        if (i < 0 || i >= _rows.Count) return;
        Take(_rows[i].Main, FocusState.Keyboard);
        _rows[i].Box.StartBringIntoView();
    }
    /// WinUI gives no focus to a control that is no Tab stop, so it is made one first; the one left behind stops being one
    /// when the focus has moved (Rove, TabStop).
    static void Take(Button b, FocusState how) { b.IsTabStop = true; b.Focus(how); }
    static bool Shift() => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// What Esc would undo here: whether the focus is in a search with text, and whether it is inside More.
    public (bool Search, bool More) Near()
    {
        var at = Root.XamlRoot != null ? FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject : null;
        bool more = false;
        for (var d = at; d != null; d = VisualTreeHelper.GetParent(d)) if (ReferenceEquals(d, _moreBox) || ReferenceEquals(d, _more)) { more = true; break; }
        return (ReferenceEquals(at, _q) && _q.Text != "", more);
    }

    // ------------------------------------------------------------------ the search box

    public void FocusSearch() => _q.Focus(FocusState.Programmatic);

    TextBox SearchBox()
    {
        var q = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = Lv ? 13 : 12.5, BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, Background = _none,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, PlaceholderText = SpotifyCardView.SearchHint, MaxLength = SpotifyCard.QueryMax,
        };
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
                     "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
            q.Resources[k] = _field[k] = new SolidColorBrush();
        q.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        Uia(q, "media.spot.search", SpotifyCardView.SearchName);
        q.TextChanged += (_, _) =>
        {
            NoTemplateClear();
            if (q.Text == _typed) return;
            _typed = q.Text;
            _card.Search(_typed);
        };
        q.GotFocus += (_, _) => { _box.BorderBrush = _b("LgAcc"); WantKeys?.Invoke(); };
        q.LostFocus += (_, _) => _box.BorderBrush = Lv ? _none : _b("LgEdgeOut");
        q.Tapped += (_, _) => WantKeys?.Invoke();
        q.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; _card.SearchNow(); }
            else if (e.Key == VirtualKey.Down && _rows.Count > 0) { e.Handled = true; GoTo(0); }
        };
        return q;
    }

    void PaintSearch(SpotView v)
    {
        _box.Background = _b("LgField"); _box.BorderThickness = new Thickness(Lv ? 2 : 1);
        _box.BorderBrush = _q.FocusState != FocusState.Unfocused ? _b("LgAcc") : Lv ? _none : _b("LgEdgeOut");
        _searchIco.Child = MediaPics.Glyph("search", 14, _b("LgInk3"));
        foreach (var (k, brush) in _field)
            if (k.Contains("Foreground", StringComparison.Ordinal)) brush.Color = Ink(k.Contains("Placeholder", StringComparison.Ordinal) ? "LgInk3" : "LgInk");
        if (v.Typed != _typed) { _typed = v.Typed; _q.Text = v.Typed; }
        _clear.Content = MediaPics.Glyph("x", 12, _b("LgInk2"));
        _clear.Visibility = Vis(v.Typed != "");
    }

    /// The TextBox template's own clear button would stand beside ours.
    void NoTemplateClear()
    {
        if (_clearGone || Named(_q, "DeleteButton") is not FrameworkElement b) return;
        b.Width = 0; b.MinWidth = 0; b.Margin = new Thickness(0); b.Opacity = 0; b.IsHitTestVisible = false;
        if (b is Control c) c.IsTabStop = false;
        _clearGone = true;
    }
    static DependencyObject? Named(DependencyObject d, string name)
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is FrameworkElement fe && fe.Name == name) return c;
            if (Named(c, name) is { } hit) return hit;
        }
        return null;
    }

    // ------------------------------------------------------------------ how tall it is

    /// The card is measured with the list at its full wish first, then fitted (<see cref="SpotifyCardView.Fit"/>).
    /// <paramref name="need"/> measures the card; <paramref name="sources"/> is the source list, folded away (and said) when both do not fit.
    public void Fit(Func<double> need, FrameworkElement sources, double width)
    {
        _folded.Visibility = Visibility.Collapsed;
        _moreScroll.Height = double.NaN;
        if (Root.Visibility != Visibility.Visible || _body.Visibility != Visibility.Visible) return;
        Say(_folded, SpotifyCardView.Folded, SpotifyCardView.FoldedTip, "LgInk3");
        _folded.Measure(new global::Windows.Foundation.Size(width, double.PositiveInfinity));
        double foldedLine = _folded.DesiredSize.Height;
        _folded.Visibility = Visibility.Collapsed;
        List<double> tops = new(), heights = new();
        double content = 0;
        foreach (var c in _list.Children)
        {
            c.Measure(new global::Windows.Foundation.Size(width, double.PositiveInfinity));
            tops.Add(content); heights.Add(c.DesiredSize.Height);
            content += c.DesiredSize.Height;
        }
        _scroll.Height = 0;
        double rest = need();
        var (list, fold) = SpotifyCardView.Fit(rest, sources.Visibility == Visibility.Visible ? sources.DesiredSize.Height : 0, foldedLine, content, tops, heights);
        _scroll.Height = list;
        if (fold) { sources.Visibility = Visibility.Collapsed; _folded.Visibility = Visibility.Visible; }
        // More open on a small list: its own part scrolls, so nothing falls off the card
        if (_moreScroll.Visibility != Visibility.Visible || need() - SpotifyCardView.RoomMax is not (> 0 and var over)) return;
        _moreScroll.Height = Math.Max(SpotifyCardView.ListMin, _moreScroll.DesiredSize.Height - over);
    }

    // ------------------------------------------------------------------ parts

    /// One option: its words and a switch (32x18), pressed anywhere on the row.
    sealed class Switch
    {
        public readonly Button Root;
        readonly SpotifySection _of;
        readonly TextBlock _text = T(Lv ? 12 : 12.5);
        readonly Border _track = new() { Width = 32, Height = 18, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(Lv ? 0 : 1) }, _knob = new() { Width = Lv ? 14 : 12, Height = Lv ? 14 : 12, CornerRadius = new CornerRadius(Lv ? 7 : 6), Margin = new Thickness(2, 0, 2, 0) };
        bool _can;

        public Switch(SpotifySection of, string id, string act)
        {
            _of = of;
            var g = Cols(8, new GridLength(1, GridUnitType.Star), GridLength.Auto);
            _text.TextTrimming = TextTrimming.CharacterEllipsis;
            _track.Child = _knob;
            Put(g, 0, _text); Put(g, 1, _track);
            Root = of.Flat(id, g, still: true);
            Root.Height = Lv ? 36 : 32; Root.HorizontalAlignment = HorizontalAlignment.Stretch; Root.Padding = new Thickness(0);
            Root.Click += (_, _) => { if (_can) of._card.Do(act); };
        }

        public void Paint(SpotAct? a)
        {
            Root.Visibility = Vis(a != null);
            if (a == null) return;
            _can = a.Enabled;
            _text.Text = a.Text; _text.Foreground = _of._b(Lv ? "LgInk2" : "LgInk");
            _track.Background = _of._b(a.On ? "LgAcc" : Lv ? "LvBarFillOn" : "LgTile"); _track.BorderBrush = a.On ? _of._none : _of._b("LgEdgeOut");
            _knob.Background = _of._b(a.On ? "LgAccOn" : "LgInk2");
            _knob.HorizontalAlignment = a.On ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Root.Opacity = a.Enabled ? 1 : .55;
            Name(Root, a.Text, a.Tip);
            AutomationProperties.SetItemStatus(Root, Status(a));
        }
    }

    /// The two tabs are one Tab stop: the chosen one (Up next while a search stands in for both). One that has the focus
    /// keeps it.
    bool _libStop;
    void TabStop()
    {
        if (_tabQueue == null || _tabLib == null) return;
        _tabLib.IsTabStop = _libStop || _tabLib.FocusState != FocusState.Unfocused;
        _tabQueue.IsTabStop = !_libStop || _tabQueue.FocusState != FocusState.Unfocused;
    }

    Button Tab(string id, string act)
    {
        var b = Flat(id, null, still: true);
        b.Height = 28; b.Padding = new Thickness(12, 0, 12, 0);
        b.Click += (_, _) => _card.Do(act);
        b.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
            e.Handled = true;
            var other = ReferenceEquals(b, _tabQueue) ? _tabLib : _tabQueue;
            _card.Do(ReferenceEquals(other, _tabQueue) ? "tab:queue" : "tab:lib");
            Take(other!, FocusState.Keyboard);
        };
        b.LostFocus += (_, _) => TabStop();
        return b;
    }

    Button Tool(string id, string act)
    {
        var b = Flat(id, null);
        b.Width = b.Height = 28;
        b.Click += (_, _) => _card.Do(act);   // one that cannot act answers with its reason
        return b;
    }

    /// A small filled button. Its action is its Tag, set as it is painted: one that swaps (open / hide the window) needs no second button.
    /// <paramref name="accent"/>: it is drawn on the accent, so in the islands look its hover is the accent's too.
    Button Pill(string id, bool accent = false)
    {
        var b = Flat(id, null);
        if (Lv)
        {
            b.CornerRadius = new CornerRadius(14);
            b.Resources["ButtonBackgroundPointerOver"] = accent ? _accOver : _pillOver; b.Resources["ButtonBackgroundPressed"] = accent ? _accPress : _pillPress;
        }
        b.Height = 28; b.Padding = new Thickness(12, 0, 12, 0); b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Click += (_, _) => { if (b.Tag is string act) _card.Do(act); };
        return b;
    }

    /// <paramref name="still"/>: no fill on hover in the islands look (.spq-tab, .spq-apsw).
    Button Flat(string id, object? content, bool still = false)
    {
        var b = new Button
        {
            Content = content, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, BorderThickness = new Thickness(0), Background = _none, CornerRadius = new CornerRadius(6), HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        if (content == null) b.HorizontalContentAlignment = HorizontalAlignment.Center;
        still &= Lv;
        b.Resources["ButtonBackgroundPointerOver"] = still ? _none : _hover; b.Resources["ButtonBackgroundPressed"] = still ? _none : _press;
        b.Resources["ButtonBorderBrushPointerOver"] = _none; b.Resources["ButtonBorderBrushPressed"] = _none;
        Uia(b, id, "");
        return b;
    }

    static Grid Cols(double gap, params GridLength[] widths)
    {
        var g = new Grid { ColumnSpacing = gap };
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }
    static void Put(Grid g, int col, FrameworkElement e) { Grid.SetColumn(e, col); e.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(e); }

    static ScrollViewer Scroller() => new()
    {
        HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false,
    };

    static void Line(TextBlock t, string id, Thickness margin) { t.Margin = margin; t.TextWrapping = TextWrapping.Wrap; t.Visibility = Visibility.Collapsed; Uia(t, id, ""); }

    /// An empty line is not drawn. A tooltip is set only when it says more than the line does.
    void Say(TextBlock t, string text, string tip, string ink)
    {
        t.Text = text; t.Foreground = _b(ink); t.Visibility = Vis(text != "");
        var more = tip != text ? tip : "";
        ToolTipService.SetToolTip(t, more != "" ? more : null);
        AutomationProperties.SetName(t, text); AutomationProperties.SetHelpText(t, more);
    }

    static void Name(FrameworkElement e, string name, string tip)
    {
        ToolTipService.SetToolTip(e, tip != "" ? tip : null);
        AutomationProperties.SetName(e, name); AutomationProperties.SetHelpText(e, tip);
    }

    global::Windows.UI.Color Ink(string token) => _b(token) is SolidColorBrush s ? s.Color : default;
    static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
    static TextBlock T(double size) => new() { FontSize = size, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI Variable, Segoe UI") };
    static void Uia(FrameworkElement e, string id, string name) { AutomationProperties.SetAutomationId(e, id); AutomationProperties.SetName(e, name); }
}
