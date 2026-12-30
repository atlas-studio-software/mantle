// WallpapersSurface.Frame.cs - the header, the news under it, the tabs, chips and credit round the grid, and where each part
// goes at each width. Every element is made once with the window; a draw only writes what changed.
using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Wallpapers.Window;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Mantle.App.Surfaces.WallpapersIsland;

internal sealed partial class WallpapersSurface
{
    /// The gutter round the panes, the side's width, and the width under which the side goes below the grid (WALL-020).
    const double Gutter = 16, SideDip = 340, StackUnder = 880;
    const string IconPath = "M2 3h12v10H2zM2 10.5l3.5-3.5 3 3 2-2L14 11.5M10.5 5.6v.01";
    const string GlyphWarn = "\uE7BA";

    TextBlock _subtitle = null!, _viewNote = null!, _creditWords = null!, _emptyTitle = null!, _emptyText = null!, _newsWords = null!, _newsGlyph = null!;
    StackPanel _adds = null!, _news = null!, _newsLines = null!, _warnings = null!, _empty = null!;
    Border _newsPlate = null!, _paneHair = null!;
    Grid _body = null!, _views = null!, _left = null!, _over = null!, _foot = null!;
    Wrap _chips = null!;
    TaskButton _maxBtn = null!, _shuffle = null!, _undo = null!, _emptyAdd = null!, _emptyLink = null!, _creditLink = null!;
    readonly TaskButton[] _tabs = new TaskButton[2];
    readonly TextBlock[] _tabWords = new TextBlock[2];
    ScrollViewer _side = null!;
    bool _stacked;
    string _chipsAre = "", _newsAre = "", _warningsAre = "";

    Grid Body()
    {
        var g = new Grid { RowDefinitions = { new() { Height = new GridLength(HeaderDip) }, new() { Height = GridLength.Auto }, new() } };
        g.Children.Add(Header());
        g.Children.Add(TaskUi.At(News(), 1));
        _body = new Grid { ColumnDefinitions = { new(), new() { Width = new GridLength(1) }, new() { Width = new GridLength(SideDip) } }, RowDefinitions = { new(), new() { Height = new GridLength(0) }, new() { Height = new GridLength(0) } } };
        _body.Children.Add(Left());
        _paneHair = new Border { Background = _ui.B("LvBarHair") };
        _body.Children.Add(TaskUi.At(_paneHair, 0, 1));
        _side = new ScrollViewer { Content = Side(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false };
        TaskUi.Named(_side, "About the wallpaper", "walls.side");
        _body.Children.Add(TaskUi.At(_side, 0, 2));
        g.Children.Add(TaskUi.At(_body, 2));
        _over = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_over, 3);
        g.Children.Add(_over);
        _stacked = false;
        _chipsAre = _newsAre = _warningsAre = "";
        return g;
    }

    /// Nothing of a window that is gone is kept.
    void ForgetFrame()
    {
        CloseMenu(false);
        DrawDrop(false);
        ForgetGrid();
        ForgetEditor();
        ForgetSide();
    }

    // ---- the header ----

    Grid Header()
    {
        var g = new Grid { ColumnDefinitions = { new(), new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gutter + 4, 0, 0, 0), Spacing = 8 };
        var icon = _ui.Line(IconPath, 16);
        icon.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(icon);
        var title = _ui.T(WallpapersWindow.Title, 14, semi: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(TaskUi.Named(title, WallpapersWindow.Title, "walls.title"));
        _subtitle = _ui.T("", 12, "LvBarInk2");
        _subtitle.VerticalAlignment = VerticalAlignment.Center;
        _subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(_subtitle, "walls.subtitle");
        left.Children.Add(_subtitle);
        g.Children.Add(left);

        _adds = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 8, Margin = new Thickness(8, 0, 12, 0) };
        _adds.Children.Add(Tip(_ui.Pill(WallpapersWindow.AddText, "walls.add", () => PickFiles()), WallpapersWindow.AddTip));
        _adds.Children.Add(Tip(_ui.Pill(WallpapersWindow.AddFolderText, "walls.addFolder", () => PickFolder()), WallpapersWindow.AddFolderTip));
        g.Children.Add(TaskUi.At(_adds, 0, 1));

        var caption = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Spacing = 2 };
        _maxBtn = _ui.Round(TaskUi.GlyphMax, "Maximise", "walls.maximise", ToggleMax, font: 10);
        caption.Children.Add(_ui.Round(TaskUi.GlyphMin, WallpapersWindow.MinimiseTip, "walls.minimise", MinimizeWindow, font: 10));
        caption.Children.Add(_maxBtn);
        caption.Children.Add(_ui.Round(TaskUi.GlyphClose, WallpapersWindow.CloseTip, "walls.close", () => CloseNow("its close button"), font: 10));
        g.Children.Add(TaskUi.At(caption, 0, 2));
        return g;
    }

    void DrawMax()
    {
        if (_maxBtn.Plate.Child is TextBlock t) t.Text = _ownMax ? TaskUi.GlyphBack : TaskUi.GlyphMax;
        TaskUi.Named(_maxBtn, _ownMax ? "Restore" : "Maximise", "walls.maximise", _ownMax ? "Restore" : "Maximise");
    }

    static T Tip<T>(T e, string words) where T : FrameworkElement
    {
        if (ToolTipService.GetToolTip(e) as string != words) ToolTipService.SetToolTip(e, words.Length > 0 ? words : null);
        return e;
    }

    /// Words that changed are written; an empty line takes no room.
    static void Say(TextBlock t, string words)
    {
        if (t.Text != words) t.Text = words;
        Seen(t, words.Length > 0);
    }

    static void Seen(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }

    /// A line with a warning sign before it: warn ink, never a coloured bar (WALL-015).
    /// <param name="id">Goes on the words: UI Automation never sees an id on a plain Grid.</param>
    Grid WarnLine(string words, double size = 12, string id = "")
    {
        var g = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() } };
        var sign = _ui.G(GlyphWarn, 12, "LvBarWarn");
        sign.VerticalAlignment = VerticalAlignment.Top;
        sign.Margin = new Thickness(0, 2, 0, 0);
        g.Children.Add(sign);
        var said = _ui.T(words, size, "LvBarWarn", wrap: true);
        if (id != "") TaskUi.Named(said, words, id);
        g.Children.Add(TaskUi.At(said, 0, 1));
        return g;
    }

    // ---- the news ----

    StackPanel News()
    {
        _warnings = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed, Margin = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetAutomationId(_warnings, "walls.warnings");
        _newsGlyph = _ui.G(GlyphWarn, 12, "LvBarWarn");
        _newsGlyph.VerticalAlignment = VerticalAlignment.Top;
        _newsGlyph.Margin = new Thickness(0, 6, 0, 0);
        _newsWords = _ui.T("", 13, wrap: true);
        AutomationProperties.SetAutomationId(_newsWords, "walls.news");
        AutomationProperties.SetLiveSetting(_newsWords, AutomationLiveSetting.Polite);
        _newsLines = new StackPanel { Spacing = 2 };
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 4), Children = { _newsWords, _newsLines } };
        _undo = LinkButton("walls.undo", 13);
        _undo.VerticalAlignment = VerticalAlignment.Top;
        _undo.Act = () => _model?.Undo();
        var x = _ui.Round(TaskUi.GlyphClose, WallpapersWindow.DismissTip, "walls.news.close", () => _model?.DismissNotice(), 24, 9);
        x.VerticalAlignment = VerticalAlignment.Top;
        x.Margin = new Thickness(0, 1, 0, 0);
        var line = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        line.Children.Add(_newsGlyph);
        line.Children.Add(TaskUi.At(words, 0, 1));
        line.Children.Add(TaskUi.At(_undo, 0, 2));
        line.Children.Add(TaskUi.At(x, 0, 3));
        _newsPlate = new Border { CornerRadius = new CornerRadius(8), Background = _ui.B("LvBarSunk"), Padding = new Thickness(12, 5, 6, 5), Child = line, Visibility = Visibility.Collapsed };
        _news = new StackPanel { Spacing = 8, Margin = new Thickness(Gutter, 0, Gutter, 12), Visibility = Visibility.Collapsed, Children = { _warnings, _newsPlate } };
        return _news;
    }

    /// Accent words that do something: Undo, Reset, a photographer's name.
    TaskButton LinkButton(string id, double size = 12)
    {
        var b = new TaskButton(_ui, 6, AutomationControlType.Hyperlink) { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        b.Words = _ui.T("", size, OwnedInk.AccentKey);
        b.Plate.Padding = new Thickness(4, 3, 4, 3);
        b.Plate.Child = b.Words;
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    static void Link(TaskButton b, string words, string? name = null)
    {
        if (b.Words!.Text != words) b.Words.Text = words;
        if (AutomationProperties.GetName(b) != (name ?? words)) AutomationProperties.SetName(b, name ?? words);
    }

    void DrawNews(WallpapersShow v)
    {
        string warn = string.Join('\n', v.Warnings);
        if (warn != _warningsAre)
        {
            _warningsAre = warn;
            _warnings.Children.Clear();
            foreach (var w in v.Warnings) _warnings.Children.Add(WarnLine(w));
        }
        Seen(_warnings, v.Warnings.Count > 0);
        var n = v.Notice;
        Seen(_newsPlate, n != null);
        Seen(_news, n != null || v.Warnings.Count > 0);
        if (n == null) { _newsAre = ""; return; }
        if (n.Words != _newsAre)
        {
            _newsAre = n.Words;
            _newsWords.Inlines.Clear();
            if (n.Strong != "") _newsWords.Inlines.Add(new Run { Text = n.Strong + (n.Text != "" ? " " : ""), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            if (n.Text != "") _newsWords.Inlines.Add(new Run { Text = n.Text });
            _newsLines.Children.Clear();
            foreach (var l in n.Lines) _newsLines.Children.Add(_ui.T(l, 12, "LvBarInk2", wrap: true));
            Seen(_newsLines, n.Lines.Count > 0);
            TaskUi.Live(_newsWords, n.Words);
        }
        Seen(_newsGlyph, n.Bad);
        Seen(_undo, n.Undo != null);
        if (n.Undo is { } u) { Link(_undo, u.Text, u.Name); _undo.Off = !u.Enabled; }
    }

    // ---- the left pane ----

    Grid Left()
    {
        _left = new Grid { Margin = new Thickness(Gutter, 0, 0, 0), RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto }, new(), new() { Height = GridLength.Auto } } };
        _views = new Grid { Height = 32, Margin = new Thickness(0, 0, Gutter, 12) };
        var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        for (int i = 0; i < 2; i++)
        {
            var view = i == 0 ? WallpaperView.Library : WallpaperView.BuiltIn;
            var b = new TaskButton(_ui, 6, AutomationControlType.TabItem) { Height = 28, Act = () => _model?.Switch(view) };
            b.Words = _tabWords[i] = _ui.T("", 13);
            b.Words.HorizontalAlignment = HorizontalAlignment.Center;
            b.Plate.Padding = new Thickness(12, 0, 12, 0);
            b.Plate.Child = b.Words;
            AutomationProperties.SetAutomationId(b, i == 0 ? "walls.tab.library" : "walls.tab.builtin");
            _tabs[i] = b;
            seg.Children.Add(b);
        }
        _views.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = _ui.B("LvBarSunk"), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, Child = seg });
        _shuffle = _ui.Pill("Shuffle", "walls.shuffle", () => _model?.Shuffle());
        _shuffle.HorizontalAlignment = HorizontalAlignment.Right;
        _views.Children.Add(_shuffle);
        _left.Children.Add(_views);

        _chips = new Wrap { Gap = 6, Margin = new Thickness(0, 0, Gutter, 12), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_chips, "Categories");
        _left.Children.Add(TaskUi.At(_chips, 1));
        _viewNote = _ui.T("", 12, "LvBarInk2", wrap: true);
        _viewNote.Margin = new Thickness(0, 0, Gutter, 12);
        AutomationProperties.SetAutomationId(_viewNote, "walls.viewnote");
        _left.Children.Add(TaskUi.At(_viewNote, 2));

        _left.Children.Add(TaskUi.At(GridPart(), 3));
        _emptyTitle = _ui.T("", 16, semi: true, wrap: true);
        _emptyTitle.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetAutomationId(_emptyTitle, "walls.empty");
        _emptyText = _ui.T("", 13, "LvBarInk2", wrap: true);
        _emptyText.TextAlignment = TextAlignment.Center;
        _emptyAdd = Primary(_ui.Pill("", "walls.empty.add", () => PickFiles(), height: 32));
        _emptyAdd.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyLink = LinkButton("walls.empty.link", 13);
        _emptyLink.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyLink.Act = () => _model?.EmptyLink();
        _empty = new StackPanel { Spacing = 8, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Gutter, 24), Visibility = Visibility.Collapsed };
        _emptyAdd.Margin = new Thickness(0, 8, 0, 0);
        foreach (var e in new UIElement[] { _emptyTitle, _emptyText, _emptyAdd, _emptyLink }) _empty.Children.Add(e);
        _left.Children.Add(TaskUi.At(_empty, 3));

        _creditWords = _ui.T("", 12, "LvBarInk2");
        _creditWords.TextTrimming = TextTrimming.CharacterEllipsis;
        _creditWords.VerticalAlignment = VerticalAlignment.Center;
        _creditLink = LinkButton("walls.credit");
        _creditLink.Margin = new Thickness(-4, 0, 0, 0);
        _foot = new Grid { Height = 36, Margin = new Thickness(0, 0, Gutter, 0), Children = { _creditWords, _creditLink } };
        _left.Children.Add(TaskUi.At(_foot, 4));
        return _left;
    }

    /// The one button that carries the accent (WALL-015).
    TaskButton Primary(TaskButton b)
    {
        b.Fills(OwnedInk.AccentKey, OwnedInk.AccentKey);
        b.Words!.Foreground = _ui.B(OwnedInk.AccentOnKey);
        return b;
    }

    static void Put(TaskButton b, WallpaperButton? v)
    {
        Seen(b, v != null);
        if (v == null) return;
        Link(b, v.Text);
        Tip(b, v.Tip);
        b.Off = !v.Enabled;
    }

    void DrawViews(WallpapersShow v)
    {
        Seen(_views, v.Tabs.Count > 0);
        for (int i = 0; i < 2 && i < v.Tabs.Count; i++)
        {
            var t = v.Tabs[i];
            var b = _tabs[i];
            Link(b, t.Text);
            Tip(b, t.Tip);
            b.Checked = t.On;
            b.IsTabStop = t.On;                                             // the two are one stop: the arrows do the rest (WALL-024)
            b.Fills(t.On ? "LvBarFillStrong" : "", t.On ? "LvBarFillStrong" : "LvBarFillHover");
            var weight = t.On ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            if (_tabWords[i].FontWeight.Weight != weight.Weight) _tabWords[i].FontWeight = weight;
        }
        Put(_shuffle, v.Shuffle);
        string names = string.Join('\n', v.Chips.Select(c => c.Name));
        if (names != _chipsAre)
        {
            _chipsAre = names;
            _chips.Children.Clear();
            foreach (var c in v.Chips)
            {
                string name = c.Name;
                _chips.Children.Add(_ui.Pill(name, "walls.chip." + name.ToLowerInvariant().Replace(' ', '-'), () => _model?.PickChip(name), height: 26));
            }
        }
        Seen(_chips, v.Chips.Count > 0);
        for (int i = 0; i < v.Chips.Count; i++)
        {
            var b = (TaskButton)_chips.Children[i];
            bool on = v.Chips[i].On;
            b.Checked = on;
            b.Fills(on ? "LvBarFillStrong" : "", on ? "LvBarFillStrong" : "LvBarFillHover");
            var ink = _ui.B(on ? "LvBarInk" : "LvBarInk2");
            if (!ReferenceEquals(b.Words!.Foreground, ink)) b.Words.Foreground = ink;
        }
        Say(_viewNote, v.ViewNote);
    }

    void DrawFoot(WallpapersShow v)
    {
        Seen(_foot, v.Credit != null && !_stacked);                         // kept, never asked of the link: its Parent is null until the window is laid out
        if (v.Credit is not { } c) return;
        Seen(_creditLink, c.Id != null);
        Seen(_creditWords, c.Id == null);
        if (c.Id is { } id) { Link(_creditLink, c.Text); Tip(_creditLink, c.Tip); _creditLink.Act = () => _model?.OpenCredit(id); }
        else Say(_creditWords, c.Text);
    }

    void DrawEmpty(WallpaperEmpty? e)
    {
        Seen(_empty, e != null);
        if (e == null) return;
        Say(_emptyTitle, e.Title);
        Say(_emptyText, e.Text);
        Seen(_emptyAdd, e.Add != null);
        if (e.Add != null) Link(_emptyAdd, e.Add);
        Seen(_emptyLink, e.Link != null);
        if (e.Link != null) Link(_emptyLink, e.Link);
    }

    // ---- all of it ----

    void Draw(WallpapersWindow m)
    {
        var v = m.Show;
        Say(_subtitle, v.Subtitle);
        DrawNews(v);
        DrawViews(v);
        DrawFoot(v);
        DrawEmpty(v.Empty);
        DrawGrid(v);
        DrawSide(v);
        if (!ReferenceEquals(m.Editor, _built)) BuildEditor(m.Editor);
        else DrawEditor();
        DrawDrop(v.Dropping);
    }

    /// There is no library to show: why, in the middle of the window.
    void Nothing(string why)
    {
        why = char.ToUpperInvariant(why[0]) + why[1..].TrimEnd('.') + ".";
        DrawEmpty(new WallpaperEmpty("The wallpapers are not here yet", why));
        Seen(_views, false);
        Seen(_foot, false);
        DrawSide(new WallpapersShow());
        _ctx.Log.Line("no library to show yet: " + why);
    }

    /// The window's size moved: under 880 the side goes below the grid, half and half (WALL-020).
    void Sized()
    {
        double w = _root.ActualWidth;
        if (w <= 0) return;
        bool stack = w <= StackUnder;
        if (stack != _stacked)
        {
            _stacked = stack;
            _body.ColumnDefinitions[1].Width = new GridLength(stack ? 0 : 1);
            _body.ColumnDefinitions[2].Width = new GridLength(stack ? 0 : SideDip);
            _body.RowDefinitions[1].Height = new GridLength(stack ? 1 : 0);
            _body.RowDefinitions[2].Height = stack ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            TaskUi.At(_paneHair, stack ? 1 : 0, stack ? 0 : 1);
            TaskUi.At(_side, stack ? 2 : 0, stack ? 0 : 2);
            if (_model is { } m) { DrawFoot(m.Show); DrawSide(m.Show); }
        }
        _root.DispatcherQueue.TryEnqueue(DragRegions);                      // after this layout: the strip goes by where things are
    }

    // ---- the keyboard ----

    static bool Held(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_menu != null) { MenuKey(e); return; }
        if (_model is not { } m)
        {
            if (e.Key == VirtualKey.Escape && _shown) { e.Handled = true; CloseNow("Esc"); }
            return;
        }
        if (Held(VirtualKey.Control) || Held(VirtualKey.Menu) || Held(VirtualKey.Shift)) return;
        WallpaperKey? key = e.Key switch
        {
            VirtualKey.Left => WallpaperKey.Left, VirtualKey.Right => WallpaperKey.Right, VirtualKey.Up => WallpaperKey.Up, VirtualKey.Down => WallpaperKey.Down,
            VirtualKey.Home => WallpaperKey.Home, VirtualKey.End => WallpaperKey.End, VirtualKey.Enter => WallpaperKey.Enter,
            VirtualKey.Delete => WallpaperKey.Delete, VirtualKey.Escape => WallpaperKey.Escape, _ => null,
        };
        if (key is not { } k) return;
        var at = _root.XamlRoot is { } x ? FocusManager.GetFocusedElement(x) : null;
        var place = at is TextBox ? WallpaperPlace.Typing : at is TaskButton { Tag: Tile } ? WallpaperPlace.Grid
            : at is TaskButton b && _tabs.Contains(b) ? WallpaperPlace.Tabs : WallpaperPlace.Elsewhere;
        bool held = e.KeyStatus.WasKeyDown;
        if (place != WallpaperPlace.Grid) { if (m.Key(k, place, _columns, held)) e.Handled = true; return; }
        // A key can be handed over before a click that came first. So a card's key waits for the input that is already here:
        // Delete right after a click is about the card he clicked, never about the one before it.
        e.Handled = true;
        _root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (_shown && ReferenceEquals(m, _model)) m.Key(k, WallpaperPlace.Grid, _columns, held); });
    }

    void KeyboardTo(WallpaperGoTo to)
    {
        if (!_shown) return;
        if (to.Card is { } id && FocusCard(id)) return;
        var tab = _tabs[to.View == WallpaperView.Library ? 0 : 1];
        if (!tab.Focus(FocusState.Keyboard)) tab.DispatcherQueue.TryEnqueue(() => tab.Focus(FocusState.Keyboard));
    }

    // ---- files over the window ----
}

/// <summary>Children side by side, going on to the next line when there is no more room.</summary>
internal sealed partial class Wrap : Panel
{
    public double Gap { get; init; } = 8;

    protected override Size MeasureOverride(Size room) => Lay(room.Width, null);
    protected override Size ArrangeOverride(Size room) { Lay(room.Width, (c, r) => c.Arrange(r)); return room; }

    Size Lay(double width, Action<UIElement, Rect>? put)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var c in Children)
        {
            if (put == null) c.Measure(new Size(width, double.PositiveInfinity));
            var s = c.DesiredSize;
            if (s.Width == 0 && s.Height == 0) continue;
            if (x > 0 && x + s.Width > width + .5) { x = 0; y += line + Gap; line = 0; }
            put?.Invoke(c, new Rect(x, y, Math.Min(s.Width, width), s.Height));
            widest = Math.Max(widest, x + s.Width);
            x += s.Width + Gap;
            line = Math.Max(line, s.Height);
        }
        return new Size(widest, y + line);
    }
}
