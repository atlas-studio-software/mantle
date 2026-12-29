// WallpapersSurface.Acts.cs - what floats over the window (a card's menu, a list's choices, a colour, the drop card) and what
// leaves it: Windows' file and folder boxes, files dropped on it, a photographer's page.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Wallpapers.Window;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Mantle.App.Surfaces.WallpapersIsland;

internal sealed partial class WallpapersSurface
{
    const double Edge = 6;

    sealed record MenuLine(string Text, string Keys, bool? Tick, bool Enabled, Action Act, string Id = "");
    sealed record Floating(LevitatePanel Lev, LauncherGrid Box);
    /// One thing is open at a time. A menu has lines; a card (the colour) keeps its own keys and has none.
    sealed class OpenMenuState
    {
        public required Floating Card;
        public required FrameworkElement By;
        public required IReadOnlyList<TaskButton> Lines;
        public Point? At;
        public Action? Closed;
        /// The wallpaper it is the menu of; null for a list or a colour of the editor.
        public string? About;
    }

    OpenMenuState? _menu;
    Floating? _dropCard;

    Floating Float(string name, FrameworkElement content, AutomationControlType type, string title, string id)
    {
        var r = new CornerRadius(8);
        var f = new Floating(new LevitatePanel("walls " + name, r), new LauncherGrid(type) { CornerRadius = r, TabFocusNavigation = KeyboardNavigationMode.Cycle });
        foreach (var l in f.Lev.Layers) f.Box.Children.Add(l);
        f.Box.Children.Add(new Border { CornerRadius = r, Background = _ui.B("LvBarFillHover"), IsHitTestVisible = false });
        f.Box.Children.Add(content);
        f.Box.Children.Add(new Border { CornerRadius = r, BorderThickness = new Thickness(1), BorderBrush = _ui.B("LvBarHair"), IsHitTestVisible = false });
        TaskUi.Named(f.Box, title, id);
        f.Lev.Theme(_dark);
        f.Box.SizeChanged += (_, _) => PlaceOver();
        f.Box.PointerPressed += (_, e) => e.Handled = true;                 // never through to what is under it
        _over.Children.Add(f.Box);
        _over.Visibility = Visibility.Visible;
        DragRegions();
        var pop = LevitateMotion.Reduced() ? new[] { new Track("opacity", 0, 1, 120, 0, LevitateTokens.Ease) } : Motion.PopIn;
        LevitateMotion.Play(f.Box, pop, null, 0, 0);
        return f;
    }

    void Unfloat(Floating f)
    {
        f.Lev.Release();
        _over.Children.Remove(f.Box);
        if (_menu != null || _dropCard != null) return;
        _over.Children.Clear();
        _over.Visibility = Visibility.Collapsed;
        _over.IsHitTestVisible = true;
        DragRegions();
    }

    // ---- menus ----

    /// The menu of a card (right-click, the menu key): it picks the card, so the words are the ones of the side.
    void CardMenu(string id, TaskButton by, Point? at)
    {
        if (_model is not { } m) return;
        m.Pick(id);
        var d = m.Show.Details;
        if (d.Id != id) return;
        var lines = new List<MenuLine>();
        if (d.Set is { } s) lines.Add(new(s.Text, s.Enabled ? "Enter" : "", null, s.Enabled, () => _model?.Set(id), "walls.menu.set"));
        if (d.Pause is { } p) lines.Add(new(p.Text, "", null, p.Enabled, () => _model?.TogglePause(), "walls.menu.pause"));
        if (d.Credit?.Id is { } credit) lines.Add(new("Open the photo's page", "", null, true, () => _model?.OpenCredit(credit), "walls.menu.credit"));
        if (d.Remove is { } r) lines.Add(new(r.Text, "Delete", null, r.Enabled, () => _model?.Remove(id, keyboardInGrid: true), "walls.menu.remove"));
        if (lines.Count == 0) return;
        OpenMenu("walls.menu", d.Title, by, at, lines);
        if (_menu is { } menu && ReferenceEquals(menu.By, by)) menu.About = id;
    }

    void OpenMenu(string id, string title, TaskButton by, Point? at, IReadOnlyList<MenuLine> items)
    {
        if (_menu is { } open)
        {
            CloseMenu(true);
            if (ReferenceEquals(open.By, by) && at == null) return;         // pressed again: it closes
        }
        var list = new StackPanel { Margin = new Thickness(4) };
        var lines = new List<TaskButton>();
        bool ticks = items.Any(i => i.Tick != null);
        foreach (var i in items)
        {
            var b = new TaskButton(_ui, 6, AutomationControlType.MenuItem) { Height = 32, UseSystemFocusVisuals = false, Off = !i.Enabled };
            b.Words = _ui.T(i.Text, 13);
            var keys = _ui.T(i.Keys, 12, "LvBarInk3");
            var tick = _ui.G(i.Tick == true ? TaskUi.GlyphTick : "", 11);
            b.Plate.Padding = new Thickness(4, 0, 10, 0);
            b.Plate.Child = new Grid
            {
                ColumnDefinitions = { new() { Width = new GridLength(ticks ? 26 : 6) }, new(), new() { Width = GridLength.Auto } }, ColumnSpacing = 4,
                Children = { tick, TaskUi.At(b.Words, 0, 1), TaskUi.At(keys, 0, 2) },
            };
            var act = i.Act;
            b.Act = () => { CloseMenu(true); act(); };
            b.PointerEntered += (_, _) => b.Focus(FocusState.Pointer);       // one line is lit, the mouse's or the keys'
            b.GotFocus += (_, _) => b.Fills("LvBarFillHover");
            b.LostFocus += (_, _) => b.Fills("");
            TaskUi.Named(b, i.Text, i.Id != "" ? i.Id : id + "." + lines.Count);
            if (i.Tick is { } on) AutomationProperties.SetItemStatus(b, on ? "Picked" : "");
            lines.Add(b);
            list.Children.Add(b);
        }
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        Open(id, title, by, at, scroll, AutomationControlType.Menu, lines, null);
        var first = lines.FirstOrDefault(b => AutomationProperties.GetItemStatus(b) == "Picked") ?? lines.FirstOrDefault(b => !b.Off);
        if (first != null) _root.DispatcherQueue.TryEnqueue(() => { if (_menu?.Lines.Contains(first) == true) first.Focus(FocusState.Keyboard); });
    }

    void OpenCard(string id, string title, FrameworkElement by, FrameworkElement content, Action closed)
    {
        CloseMenu(false);
        Open(id, title, by, null, content, AutomationControlType.Pane, Array.Empty<TaskButton>(), closed);
        _root.DispatcherQueue.TryEnqueue(() => { if (_menu is { } m && ReferenceEquals(m.By, by) && FocusManager.FindFirstFocusableElement(content) is Control c) c.Focus(FocusState.Programmatic); });
    }

    void Open(string id, string title, FrameworkElement by, Point? at, FrameworkElement content, AutomationControlType type, IReadOnlyList<TaskButton> lines, Action? closed)
    {
        var away = new Border { Background = _ui.B("") };                   // under it: a press beside it closes it
        away.PointerPressed += (_, e) => { e.Handled = true; CloseMenu(true); };
        _over.Children.Add(away);
        var card = Float("menu", content, type, title, id);
        card.Box.HorizontalAlignment = HorizontalAlignment.Left;
        card.Box.VerticalAlignment = VerticalAlignment.Top;
        if (type == AutomationControlType.Menu)
        {
            card.Box.MinWidth = Math.Max(180, at == null ? by.ActualWidth : 0);
            card.Box.MaxWidth = 340;
        }
        _menu = new OpenMenuState { Card = card, By = by, Lines = lines, At = at, Closed = closed };
        PlaceOver();
    }

    void CloseMenu(bool giveFocusBack)
    {
        if (_menu is not { } m) return;
        _menu = null;
        var away = _over.Children.OfType<Border>().FirstOrDefault();
        if (away != null) _over.Children.Remove(away);
        Unfloat(m.Card);
        if (giveFocusBack && m.By is Control { IsLoaded: true } c) c.Focus(FocusState.Programmatic);
        m.Closed?.Invoke();
    }

    /// Where the open menu goes: at the mouse, or under what opened it and over it when there is no room.
    void PlaceOver()
    {
        if (_dropCard is { } d) PlaceLev(d.Lev, d.Box);
        if (_menu is not { } m) return;
        double w0 = _root.ActualWidth, h0 = _root.ActualHeight;
        if (w0 <= 0) return;
        var box = m.Card.Box;
        box.MaxHeight = Math.Max(80, h0 - 2 * Edge);
        box.Measure(new Size(340, box.MaxHeight));
        double w = box.DesiredSize.Width - box.Margin.Left, h = box.DesiredSize.Height - box.Margin.Top, x = Edge, y = Edge;
        if (m.At is { } p) { x = p.X; y = p.Y; if (y + h > h0 - Edge) y = p.Y - h; }
        else if (m.By.IsLoaded)
        {
            var o = m.By.TransformToVisual(_root).TransformPoint(default);
            x = o.X;
            y = o.Y + m.By.ActualHeight + 4;
            if (y + h > h0 - Edge) y = o.Y - h - 4;
        }
        x = Math.Clamp(x, Edge, Math.Max(Edge, w0 - w - Edge));
        y = Math.Clamp(y, Edge, Math.Max(Edge, h0 - h - Edge));
        var to = new Thickness(Math.Round(x), Math.Round(y), 0, 0);
        if (box.Margin != to) box.Margin = to;
        _root.DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(_menu, m)) PlaceLev(m.Card.Lev, box); });
    }

    void ThemeOver()
    {
        _menu?.Card.Lev.Theme(_dark);
        _dropCard?.Lev.Theme(_dark);
        PlaceOver();
    }

    /// While a menu is open it has the keys; a card has only Esc.
    void MenuKey(KeyRoutedEventArgs e)
    {
        if (_menu is not { } m) return;
        if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseMenu(true); return; }
        if (m.Lines.Count == 0) return;
        if (e.Key is VirtualKey.Enter or VirtualKey.Space) return;          // the line's own
        e.Handled = true;
        if (e.Key == VirtualKey.Tab) { CloseMenu(true); return; }
        var can = m.Lines.Where(b => !b.Off).ToList();
        if (can.Count == 0) return;
        int at = can.FindIndex(b => b.FocusState != FocusState.Unfocused);
        int to = e.Key switch
        {
            VirtualKey.Down => (at + 1) % can.Count, VirtualKey.Up => at <= 0 ? can.Count - 1 : at - 1, VirtualKey.Home => 0, VirtualKey.End => can.Count - 1,
            >= VirtualKey.A and <= VirtualKey.Z or >= VirtualKey.Number0 and <= VirtualKey.Number9 => Starting(can, at, (char)e.Key), _ => -1,
        };
        if (to >= 0) can[to].Focus(FocusState.Keyboard);
    }

    /// The next line that starts with that letter.
    static int Starting(List<TaskButton> lines, int at, char letter)
    {
        for (int i = 1; i <= lines.Count; i++)
        {
            int n = (Math.Max(at, -1) + i) % lines.Count;
            if (lines[n].Words!.Text is { Length: > 0 } t && char.ToUpperInvariant(t[0]) == letter) return n;
        }
        return -1;
    }

    // ---- adding ----

    async void PickFiles()
    {
        if (_model is not { } m) return;
        try
        {
            var got = await WallpaperFileBox.Pick(_hwnd, WallpapersWindow.AddText, _ctx.Test);
            if (!ReferenceEquals(m, _model)) return;                        // closed while the box was open
            if (got.Reason is { } why) { _ctx.Log.Line("the file box did not open: " + why); m.AddFailed(why); }
            else if (got.Paths.Count > 0) m.Add(got.Paths);
        }
        catch (Exception e) { _ctx.Log.Line("adding files: " + e.GetType().Name); }
    }

    async void PickFolder()
    {
        if (_model is not { } m) return;
        try
        {
            IReadOnlyList<string> paths;
            string? why;
            if (_ctx.Test) { paths = WallpaperFileBox.Dry("MANTLE_TEST_WALLS_FOLDER"); why = paths.Count == 0 ? "a test Mantle opens no folder box" : null; }
            else (paths, why) = await Mantle.App.Surfaces.SettingsIsland.FolderDialog.PickSeveral(_hwnd, WallpapersWindow.AddFolderText, null);
            if (!ReferenceEquals(m, _model)) return;
            if (why != null) { _ctx.Log.Line("the folder box did not open: " + why); m.AddFailed(why); }
            else if (paths.Count > 0) m.Add(paths);
        }
        catch (Exception e) { _ctx.Log.Line("adding a folder: " + e.GetType().Name); }
    }

    /// Files over the window say so; dropped, they are added. Nothing dropped here ever opens (WALL-246).
    void TakeDrops(UIElement on)
    {
        on.AllowDrop = true;
        on.DragEnter += (_, e) => { Offer(e); _model?.DragEnter(Files(e)); };
        on.DragOver += (_, e) => Offer(e);
        on.DragLeave += (_, _) => _model?.DragLeave();
        on.Drop += async (_, e) =>
        {
            e.Handled = true;
            bool files = Files(e);
            var paths = new List<string?>();
            var wait = e.GetDeferral();
            try { if (files) foreach (var it in await e.DataView.GetStorageItemsAsync()) paths.Add(it.Path); }
            catch (Exception x) { _ctx.Log.Line("what was dropped could not be read (" + x.GetType().Name + ")"); }
            finally { wait.Complete(); }
            _model?.Drop(paths, files);
        };
    }

    static bool Files(DragEventArgs e) => e.DataView.Contains(StandardDataFormats.StorageItems);

    void Offer(DragEventArgs e)
    {
        e.Handled = true;
        bool yes = _model != null && Files(e);
        e.AcceptedOperation = yes ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (yes) { e.DragUIOverride.IsCaptionVisible = false; e.DragUIOverride.IsGlyphVisible = false; }
    }

    void DrawDrop(bool on)
    {
        if (on == (_dropCard != null)) return;
        if (!on)
        {
            var f = _dropCard!;
            _dropCard = null;
            Unfloat(f);
            return;
        }
        CloseMenu(false);
        var title = _ui.T(WallpapersWindow.DropTitle, 20, semi: true, wrap: true);
        title.TextAlignment = TextAlignment.Center;
        var text = _ui.T(WallpapersWindow.DropText, 13, "LvBarInk2", wrap: true);
        text.TextAlignment = TextAlignment.Center;
        var words = new StackPanel { Spacing = 8, MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { title, text } };
        var line = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = _ui.B(OwnedInk.AccentKey), Child = words };
        _dropCard = Float("drop", line, AutomationControlType.Pane, WallpapersWindow.DropTitle, "walls.drop");
        _dropCard.Box.IsHitTestVisible = false;                             // the drag stays the window's
        _dropCard.Box.Margin = new Thickness(Gutter);
        _over.IsHitTestVisible = false;
        var card = _dropCard;
        _root.DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(card, _dropCard)) PlaceLev(card.Lev, card.Box); });
    }

    // ---- a photographer's page ----

    void Browse(string url)
    {
        if (_model is not { } m) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) { m.PageFailed("its address is not a web page"); return; }
        if (_ctx.Test) { _ctx.Log.Line("a photo's page would open"); return; }
        if (InBrowser(u.AbsoluteUri, _ctx.Log.Line) is { } no) m.PageFailed(no);
    }

    /// His own browser. Null = it was asked for; else why not. Settings' gallery opens a photo's page with this too.
    internal static string? InBrowser(string page, Action<string> log)
    {
        try { using var p = Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); return null; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log("a photo's page did not open (" + e.GetType().Name + ")");
            return "Windows did not open the browser";
        }
    }
}
