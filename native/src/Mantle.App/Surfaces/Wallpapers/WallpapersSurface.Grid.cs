// WallpapersSurface.Grid.cs - the cards. Only the rows on the screen, one row above and below, and the card that holds the Tab
// stop exist; a card that scrolls away gives its elements to the next one and lets its picture go.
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
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.WallpapersIsland;

internal sealed partial class WallpapersSurface
{
    /// Between two cards, the narrowest card, the air inside one, and the height of its two lines of words.
    const double Gap = 12, CardMin = 196, CardPad = 6, CardWords = 8 + 18 + 16 + 4;

    /// One card's elements. They outlive the card they show.
    sealed class Tile
    {
        public required TaskButton Button;
        public required Border Thumb, Photo, Ring, Mark;
        public required TextBlock Wait, Title, Chip, Line, Sign;
        public WallpaperTile? Shown;
        public int At = -1;
        public string? File;                                                // the picture it has or has asked for
        public int Wide;
    }

    ScrollViewer _scroll = null!;
    Canvas _canvas = null!;
    IReadOnlyList<WallpaperTile> _cards = Array.Empty<WallpaperTile>();
    readonly Dictionary<string, int> _at = new(StringComparer.Ordinal);
    readonly Dictionary<string, Tile> _live = new(StringComparer.Ordinal);
    readonly Stack<Tile> _spare = new();
    readonly List<Border> _ghosts = new();
    int _columns = 1, _made;
    double _tileW, _tileH;
    DispatcherQueueTimer? _picT;

    ScrollViewer GridPart()
    {
        _canvas = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _scroll = new ScrollViewer
        {
            Content = _canvas, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false, TabFocusNavigation = KeyboardNavigationMode.Once,
        };
        AutomationProperties.SetAutomationId(_scroll, "walls.grid");
        var mine = _scroll;
        _scroll.SizeChanged += (_, _) => { if (ReferenceEquals(mine, _scroll) && _shown) Realise(); };
        _scroll.ViewChanged += (_, _) => { if (ReferenceEquals(mine, _scroll) && _shown) Realise(); };
        return _scroll;
    }

    void ForgetGrid()
    {
        _picT?.Stop();
        foreach (var t in _live.Values.Concat(_spare)) t.Photo.Background = null;
        _live.Clear(); _spare.Clear(); _at.Clear(); _ghosts.Clear();
        _cards = Array.Empty<WallpaperTile>();
        _made = 0;
        ForgetPictures();
    }

    void DrawGrid(WallpapersShow v)
    {
        _cards = v.Tiles;
        _at.Clear();
        for (int i = 0; i < _cards.Count; i++) _at[_cards[i].Id] = i;
        if (AutomationProperties.GetName(_scroll) != v.GridName) AutomationProperties.SetName(_scroll, v.GridName);
        Ghosts(_cards.Count == 0 ? v.Waiting : 0);
        Realise();
    }

    /// Where the library is still being read: the shape of the cards to come.
    void Ghosts(int n)
    {
        while (_ghosts.Count > n) { _canvas.Children.Remove(_ghosts[^1]); _ghosts.RemoveAt(_ghosts.Count - 1); }
        while (_ghosts.Count < n)
        {
            var b = new Border { CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarSunk") };
            _ghosts.Add(b);
            _canvas.Children.Add(b);
        }
    }

    void Realise(double? offset = null)
    {
        double w = _scroll.ActualWidth - Gutter, view = _scroll.ActualHeight;
        if (w <= 0 || view <= 0) return;
        _columns = Math.Max(1, (int)Math.Floor((w + Gap) / (CardMin + Gap)));
        _tileW = Math.Floor((w - (_columns - 1) * Gap) / _columns);
        double photo = Math.Round((_tileW - 2 * CardPad) * 9 / 16);
        _tileH = CardPad + photo + CardWords;
        int rows = (_cards.Count + _columns - 1) / _columns;
        _canvas.Width = w;
        double high = Math.Max(0, rows * (_tileH + Gap)) + (rows > 0 ? 4 : 0);
        if (_canvas.Height != high) _canvas.Height = high;
        for (int i = 0; i < _ghosts.Count; i++)
        {
            _ghosts[i].Width = _tileW - 2 * CardPad; _ghosts[i].Height = photo;
            Canvas.SetLeft(_ghosts[i], CardPad + i % _columns * (_tileW + Gap)); Canvas.SetTop(_ghosts[i], CardPad + i / _columns * (_tileH + Gap));
        }

        double at = Math.Clamp(offset ?? _scroll.VerticalOffset, 0, Math.Max(0, high - view));
        int from = Math.Max(0, (int)Math.Floor(at / (_tileH + Gap)) - 1) * _columns;
        int to = Math.Min(_cards.Count, ((int)Math.Floor((at + view) / (_tileH + Gap)) + 2) * _columns);
        bool Wanted(int i) => i >= from && i < to || _cards[i].TabStop;

        List<string>? gone = null;
        foreach (var (id, t) in _live)
            if (!_at.TryGetValue(id, out int i) || !Wanted(i)) (gone ??= new()).Add(id);
        if (gone != null)
            foreach (string id in gone)
            {
                var t = _live[id];
                _live.Remove(id);
                LetPictureGo(t);
                t.Shown = null; t.At = -1;
                t.Button.Visibility = Visibility.Collapsed;
                t.Button.IsTabStop = false;
                _spare.Push(t);
            }
        for (int i = 0; i < _cards.Count; i++)
        {
            if (i < from && !_cards[i].TabStop) { continue; }
            if (i >= to && !_cards[i].TabStop) continue;
            if (!_live.TryGetValue(_cards[i].Id, out var t)) _live[_cards[i].Id] = t = _spare.Count > 0 ? _spare.Pop() : NewTile();
            Fill(t, _cards[i], i, photo);
        }
        PicturesSoon();
    }

    Tile NewTile()
    {
        _made++;
        var b = new TaskButton(_ui, 8, AutomationControlType.ListItem) { IsDoubleTapEnabled = true, IsHoldingEnabled = true };
        var wait = _ui.T("", 12, "LvBarInk3");
        wait.HorizontalAlignment = HorizontalAlignment.Center;
        var photo = new Border { CornerRadius = new CornerRadius(6) };
        var ring = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), BorderBrush = _ui.B(OwnedInk.AccentKey), Visibility = Visibility.Collapsed };
        var tick = _ui.G(TaskUi.GlyphTick, 10, OwnedInk.AccentOnKey);
        var mark = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = _ui.B(OwnedInk.AccentKey), Child = tick, Margin = new Thickness(0, 8, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
        };
        var thumb = new Border { CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarSunk"), Child = new Grid { Children = { wait, photo, ring, mark } } };
        var title = _ui.T("", 13);
        var chip = _ui.T("", 11, "LvBarInk3");
        var line = _ui.T("", 12, "LvBarInk2");
        var sign = _ui.G(GlyphWarn, 11, "LvBarWarn");
        sign.Margin = new Thickness(0, 0, 6, 0);                             // its own, not the column's: hidden, it leaves no gap before the line
        var words = new Grid
        {
            Margin = new Thickness(2, 8, 2, 0), ColumnSpacing = 8,
            ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, RowDefinitions = { new() { Height = new GridLength(18) }, new() { Height = new GridLength(16) } },
        };
        words.Children.Add(title);
        words.Children.Add(TaskUi.At(chip, 0, 1));
        var under = new Grid { ColumnDefinitions = { new() { Width = GridLength.Auto }, new() }, Children = { sign, TaskUi.At(line, 0, 1) } };
        Grid.SetColumnSpan(under, 2);
        words.Children.Add(TaskUi.At(under, 1));
        b.Plate.Padding = new Thickness(CardPad, CardPad, CardPad, 0);
        b.Plate.Child = new Grid { RowDefinitions = { new() { Height = GridLength.Auto }, new() }, Children = { thumb, TaskUi.At(words, 1) } };
        if (!LevitateMotion.Reduced()) b.Plate.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(120) };
        var t = new Tile { Button = b, Thumb = thumb, Photo = photo, Ring = ring, Mark = mark, Wait = wait, Title = title, Chip = chip, Line = line, Sign = sign };
        b.Tag = t;
        b.Act = () => { if (t.Shown is { } c) Take(t, c.Id); };
        // The mouse picks a card as it goes down: a key pressed right after the click is about this card, never about the one before it.
        // A finger may only be scrolling, so that waits for the tap.
        b.PointerPressed += (_, e) =>
        {
            var at = e.GetCurrentPoint(b);
            if (at.PointerDeviceType != PointerDeviceType.Touch && at.Properties.IsLeftButtonPressed && t.Shown is { } c) Take(t, c.Id);
        };
        b.DoubleTapped += (_, e) => { e.Handled = true; if (t.Shown is { } c) _model?.Set(c.Id); };
        b.GotFocus += (_, _) => { if (t.Shown is { } c && b.FocusState == FocusState.Keyboard) _model?.Pick(c.Id); };
        b.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (t.Shown is { } c) CardMenu(c.Id, b, e.TryGetPosition(_root, out var p) ? p : null);
        };
        _canvas.Children.Add(b);
        return t;
    }

    /// The card gets the keys and the details. XAML refuses the focus to what is no stop for Tab, so it is made one first.
    void Take(Tile t, string id)
    {
        t.Button.IsTabStop = true;
        t.Button.Focus(FocusState.Pointer);
        _model?.Pick(id);
    }

    void Fill(Tile t, WallpaperTile c, int i, double photo)
    {
        var b = t.Button;
        if (b.Width != _tileW) b.Width = _tileW;
        if (b.Height != _tileH) b.Height = _tileH;
        if (t.Thumb.Height != photo) t.Thumb.Height = photo;
        double x = i % _columns * (_tileW + Gap), y = i / _columns * (_tileH + Gap);
        if (Canvas.GetLeft(b) != x) Canvas.SetLeft(b, x);
        if (Canvas.GetTop(b) != y) Canvas.SetTop(b, y);
        Seen(b, true);
        if (t.At != i)
        {
            t.At = i;
            AutomationProperties.SetAutomationId(b, "walls.card." + i);
        }
        if (AutomationProperties.GetSizeOfSet(b) != _cards.Count) AutomationProperties.SetSizeOfSet(b, _cards.Count);
        AutomationProperties.SetPositionInSet(b, i + 1);
        if (ReferenceEquals(t.Shown, c)) return;
        if (t.Shown == c) { t.Shown = c; return; }
        t.Shown = c;
        TaskUi.Named(b, c.Name, "walls.card." + i);
        Tip(b, c.Tip);
        b.IsTabStop = c.TabStop;
        b.Fills(c.Focused ? "LvBarFillOn" : "", c.Focused ? "LvBarFillOn" : "LvBarFillHover");
        AutomationProperties.SetItemStatus(b, c.Tick ? "On the desktop" : "");
        Say(t.Title, c.Title);
        Say(t.Chip, c.Chip);
        if (t.Line.Text != c.Line) t.Line.Text = c.Line;
        var ink = _ui.B(c.Bad ? "LvBarWarn" : "LvBarInk2");
        if (!ReferenceEquals(t.Line.Foreground, ink)) t.Line.Foreground = ink;
        Seen(t.Sign, c.Bad);
        Seen(t.Ring, c.Tick);
        Seen(t.Mark, c.Tick);
        t.Photo.Opacity = c.Bad ? .45 : 1;
        if (t.Wait.Text != c.Placeholder) t.Wait.Text = c.Placeholder;
        if (t.File != c.Thumb) LetPictureGo(t);
    }

    double? TargetOf(int i)
    {
        double top = i / _columns * (_tileH + Gap), view = _scroll.ActualHeight, now = _scroll.VerticalOffset;
        if (top < now) return Math.Max(0, top - 4);
        return top + _tileH > now + view ? top + _tileH + 4 - view : null;
    }

    void ScrollToCard(string id)
    {
        if (!_shown || !_at.TryGetValue(id, out int i) || _tileH <= 0) return;
        if (TargetOf(i) is not { } to) return;
        _canvas.UpdateLayout();
        _scroll.ChangeView(null, to, null, true);
        Realise(to);
    }

    bool FocusCard(string id)
    {
        if (!_at.ContainsKey(id)) return false;
        ScrollToCard(id);
        if (!_live.TryGetValue(id, out var t)) { Realise(); if (!_live.TryGetValue(id, out t)) return false; }
        if (!t.Button.Focus(FocusState.Keyboard))
            t.Button.DispatcherQueue.TryEnqueue(() => { if (t.Shown?.Id == id && _shown && _model?.Focused == id) t.Button.Focus(FocusState.Keyboard); });
        return true;
    }

    /// Pictures are asked for a moment after the cards moved, so a fast scroll does not decode what only flies by.
    void PicturesSoon()
    {
        _picT ??= MakePicT();
        if (!_picT.IsRunning) _picT.Start();
    }

    DispatcherQueueTimer MakePicT()
    {
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(60);
        t.IsRepeating = false;
        t.Tick += (x, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            x.Stop();
            if (_shown) AskPictures();
        };
        return t;
    }
}
