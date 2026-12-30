using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Screenshot;
using Mantle.Core.Features.Emoji;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Mantle.App.Surfaces.Emoji;

/// <summary>
/// The grid: about 1,900 emoji of which only the rows in view (and one more each way) are cells, used again as it scrolls;
/// one ring that springs to the chosen one. And what the keys and a pick do.
/// </summary>
internal sealed partial class EmojiSurface
{
    const double GridW = 344, HeadH = 24, HeadGap = 4, LineH = 24, CellH = 40, KaoH = 36, KaoGap = 4, Ahead = 40;
    const int QueryMax = 40, StaggerMax = 32, StaggerMs = 9;

    sealed record Part(string Id, string Name, IReadOnlyList<EmojiItem> Items, string? Line = null);
    readonly record struct Spot(double X, double Y, double W, double H, double SecTop);

    readonly List<EmojiItem> _flat = new();
    readonly List<Spot> _spots = new();
    readonly List<(string Id, double Top)> _tops = new();
    readonly Dictionary<int, EmojiCell> _live = new();
    readonly Stack<EmojiCell> _free = new();
    readonly List<TextBlock> _labels = new();
    List<int[]> _rows = new();
    ScrollViewer _scroll = null!;
    Canvas _canvas = null!;
    LauncherGrid _list = null!;
    Border _ring = null!;
    string _tab = "emoji", _query = "", _app = "", _drawn = "";
    List<string> _recents = new(), _appPicks = new();
    int _tone, _sel = -1;
    double _offset;
    string? _lockCat, _untold;
    bool _lockDone, _ringSet, _stagger;
    EmojiAnchor? _pointerAt;  // on the screen: the panel itself opens and moves under a pointer that rests

    void GridGone()
    {
        _flat.Clear(); _spots.Clear(); _tops.Clear(); _live.Clear(); _free.Clear(); _labels.Clear(); _rows = new();
        _tab = "emoji"; _query = ""; _drawn = ""; _sel = -1; _offset = 0; _lockCat = null; _lockDone = _ringSet = _stagger = false;
    }

    FrameworkElement GridPart()
    {
        _ring = new Border { CornerRadius = new CornerRadius(8), Background = _fill2, BorderBrush = _accent, BorderThickness = new Thickness(2), Opacity = 0, IsHitTestVisible = false };
        ElementCompositionPreview.SetIsTranslationEnabled(_ring, true);
        _canvas = new Canvas { Width = GridW, Margin = new Thickness(8, 0, 8, 8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _canvas.Children.Add(_ring);
        _scroll = new ScrollViewer
        {
            Content = _canvas, IsTabStop = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _scroll.ViewChanged += (_, e) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            _offset = _scroll.VerticalOffset;
            Realise(_offset);
            if (_lockCat != null)
            {
                if (_lockDone) { _lockCat = null; _lockDone = false; }     // the reader moved it after the click landed
                else { _lockDone = !e.IsIntermediate; return; }
            }
            Current(false);
        };
        _scroll.SizeChanged += (_, _) => { if (_flat.Count > 0) Realise(_offset); };
        _list = new LauncherGrid(AutomationControlType.List);
        AutomationProperties.SetAutomationId(_list, "emoji.list");
        _list.Children.Add(_scroll);

        _emptyT = Words("emoji.empty.t", 14, _inkBrush, strong: true);
        _emptyT.TextWrapping = TextWrapping.Wrap; _emptyT.TextAlignment = TextAlignment.Center;
        _emptyX = Words("emoji.empty.x", 12, _ink2);
        _emptyX.Text = "Try another word."; _emptyX.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetLiveSetting(_emptyT, AutomationLiveSetting.Polite);
        _empty = new StackPanel { Spacing = 4, Padding = new Thickness(16, 32, 16, 32), Visibility = Visibility.Collapsed };
        _empty.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(14), Background = _fill1, Margin = new Thickness(0, 0, 0, 8), Child = Icon("search", 20, _ink2) });
        _empty.Children.Add(_emptyT); _empty.Children.Add(_emptyX);
        _list.Children.Add(_empty);
        return _list;
    }

    // ---- what is drawn ----

    /// An open: the Emoji tab, an empty search, the first cell. It is drawn again only when something in it changed.
    void Fill(JsonElement p)
    {
        _untold = null;
        _recents = Strings(Get(p, "recents"));
        _appPicks = Strings(Get(p, "appPicks"));
        _app = Str(p, "app") ?? "";
        _tone = EmojiModel.ClampTone(Get(p, "tone"));
        Seen(_toneRow, false);
        ShowTone();
        bool same = _tab == "emoji" && _query.Length == 0;
        _tab = "emoji"; _query = "";
        View(instant: true, onlyIfNew: same);
    }

    /// Hidden: put back to what the next open starts with, so a warm open has nothing to draw.
    void Hidden()
    {
        if (_win == null || _noteOnly) return;
        _tab = "emoji"; _query = "";
        Seen(_toneRow, false);
        Unsay();
        View(instant: true, onlyIfNew: true);
    }

    string Key() => string.Join('\u001F', new[] { _tab, EmojiModel.Norm(_query), _tab == "emoji" ? _tone.ToString() : "",
        _tab == "emoji" && _query.Length == 0 ? string.Join('\u001E', _recents) + "\u001F" + _app + "\u001F" + string.Join('\u001E', _appPicks) : "" });

    IReadOnlyList<EmojiSection> Sections() { var c = EmojiCatalog.Load(); return _tab == "symbols" ? c.Symbols : _tab == "kaomoji" ? c.Kaomoji : c.Emoji; }

    List<Part> Parts()
    {
        var cat = EmojiCatalog.Load();
        var parts = new List<Part>();
        if (EmojiModel.Norm(_query).Length > 0) { parts.Add(new Part("results", "", EmojiModel.Search(Sections(), _query, EmojiModel.SearchLimit))); return parts; }
        if (_tab == "emoji")
        {
            var own = EmojiModel.RecentItems(_appPicks, cat);
            if (_app.Length > 0 && own.Count >= EmojiPicks.AppRowMin) parts.Add(new Part("app", "Used in " + _app, own.Take(EmojiPicks.AppRowMax).ToList()));
            var recent = EmojiModel.RecentItems(_recents, cat);
            parts.Add(new Part("recent", EmojiModel.GroupLabel["recent"], recent, recent.Count == 0 ? "The emoji you pick show up here." : null));
        }
        foreach (var s in Sections()) parts.Add(new Part(s.Id, _tab == "emoji" && EmojiModel.GroupLabel.TryGetValue(s.Id, out var label) ? label : s.Name, s.Items));
        return parts;
    }

    void View(bool instant, bool onlyIfNew = false)
    {
        bool searching = EmojiModel.Norm(_query).Length > 0;
        int tab = Array.IndexOf(TabIds, _tab);
        MarkTab(tab, instant);
        string ask = "Search " + _tab;
        Put(_q, _query.Length > 0 ? _query : ask);
        _q.Foreground = _query.Length > 0 ? _inkBrush : _ink2;
        PutCaret();
        AutomationProperties.SetName(_q, _query.Length > 0 ? ask + ": " + _query : ask);
        AutomationProperties.SetName(_list, TabNames[tab]);
        Seen(_catBar, _tab == "emoji" && !searching);
        string key = Key();
        if (!onlyIfNew || key != _drawn)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _drawn = key;
            LayOut(Parts());
            Seen(_empty, searching && _flat.Count == 0);
            Seen(_scroll, !searching || _flat.Count > 0);
            if (searching && _flat.Count == 0) { Put(_emptyT, "Nothing called \u201C" + _query.Trim() + "\u201D"); Live(_emptyT); }
            _stagger = searching;
            Top();
            _stagger = false;
            if (_ctx.Test) _ctx.Log.Line($"drawn: {sw.Elapsed.TotalMilliseconds:0.0} ms, {_flat.Count} in the list, {_live.Count} cells");
        }
        else Top();
    }

    /// The start of a view: scrolled to the top, the first one chosen, its category marked.
    void Top()
    {
        _lockCat = null; _lockDone = false;
        _offset = 0;
        _scroll.ChangeView(null, 0, null, true);
        Realise(0);
        Choose(_flat.Count > 0 ? 0 : -1, jump: true);
        Current(true);
    }

    void LayOut(List<Part> parts)
    {
        foreach (var c in _live.Values) Park(c);
        _live.Clear();
        _flat.Clear(); _spots.Clear(); _tops.Clear();
        bool kao = _tab == "kaomoji";
        int cols = kao ? 2 : EmojiModel.Cols;
        double w = kao ? (GridW - KaoGap) / 2 : GridW / cols, h = kao ? KaoH : CellH, stepX = kao ? w + KaoGap : w, stepY = kao ? h + KaoGap : h;
        double y = 4;
        int label = 0;
        foreach (var part in parts)
        {
            double top = y;
            if (part.Name.Length > 0)
            {
                y += part == parts[0] ? 0 : HeadGap;
                Label(label++, part.Name, y, head: true);
                y += HeadH;
                _tops.Add((part.Id, top));
            }
            if (part.Line != null) { Label(label++, part.Line, y, head: false); y += LineH; }
            for (int i = 0; i < part.Items.Count; i++)
            {
                _flat.Add(part.Items[i]);
                _spots.Add(new Spot(i % cols * stepX, y + i / cols * stepY, w, h, i < cols ? top : -1));
            }
            y += (part.Items.Count + cols - 1) / cols * stepY;
        }
        for (; label < _labels.Count; label++) Seen(_labels[label], false);
        _rows = EmojiModel.Layout(parts.Select(p => p.Items.Count).ToList(), cols);
        _canvas.Height = y;
        _sel = -1;
        _ringSet = false;
    }

    void Label(int i, string text, double y, bool head)
    {
        if (i == _labels.Count) { var made = Words("", 12, _ink2); made.MaxWidth = GridW - 16; _labels.Add(made); _canvas.Children.Add(made); }
        var t = _labels[i];
        Put(t, text);
        t.FontWeight = head ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        AutomationProperties.SetHeadingLevel(t, head ? AutomationHeadingLevel.Level2 : AutomationHeadingLevel.None);
        Canvas.SetLeft(t, head ? 4 : 8);
        Canvas.SetTop(t, y + (head ? 2 : 3));
        Seen(t, true);
    }

    double ViewH => _scroll.ActualHeight > 0 ? _scroll.ActualHeight : 320;

    /// Cells for the rows in view at this offset and a row more each way; the others go back to the pool.
    void Realise(double offset)
    {
        double from = offset - Ahead, to = offset + ViewH + Ahead;
        List<int>? gone = null;
        foreach (var (i, _) in _live) if (_spots[i].Y + _spots[i].H < from || _spots[i].Y > to) (gone ??= new()).Add(i);
        if (gone != null) foreach (int i in gone) { Park(_live[i]); _live.Remove(i); }
        int lo = 0, hi = _rows.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; var s = _spots[_rows[mid][0]]; if (s.Y + s.H < from) lo = mid + 1; else hi = mid; }
        for (int r = lo; r < _rows.Count && _spots[_rows[r][0]].Y <= to; r++)
            foreach (int i in _rows[r]) if (!_live.ContainsKey(i)) _live[i] = Cell(i);
    }

    void Park(EmojiCell c)
    {
        Seen(c, false);
        c.Index = -1; c.Item = null;
        _free.Push(c);
    }

    EmojiCell Cell(int i)
    {
        if (!_free.TryPop(out var c))
        {
            c = new EmojiCell { Background = _clear };
            c.IsSelected = n => n >= 0 && n == _sel;
            c.Select = n => Choose(n);
            c.Pick = (n, shift) => Insert(n, _closeAfter != shift, "click");
            var cell = c;
            c.PointerMoved += (_, _) =>
            {
                // only a pointer that moved chooses: a list that scrolls, or a panel that opens, under a still one does not
                var now = Pointer();
                if (now == _pointerAt) return;
                _pointerAt = now;
                if (cell.Index >= 0 && cell.Index != _sel) Choose(cell.Index, scroll: false);
            };
            c.PointerPressed += (_, _) => { cell.Background = _press; LevitateMotion.Press(cell, 0.94); };
            void Up() { if (cell.Background == _press) { cell.Background = _clear; LevitateMotion.Release(cell, 0.94); } }
            c.PointerReleased += (_, _) => Up();
            c.PointerExited += (_, _) => Up();
            c.PointerCanceled += (_, _) => Up();
            c.PointerCaptureLost += (_, _) => Up();
            c.Tapped += (_, e) =>
            {
                e.Handled = true;
                bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (cell.Index >= 0) { Choose(cell.Index, scroll: false); cell.Pick(cell.Index, shift); }
            };
            _canvas.Children.Add(c);
        }
        var item = _flat[i];
        var s = _spots[i];
        c.Index = i; c.Item = item;
        c.Width = s.W; c.Height = s.H;
        Canvas.SetLeft(c, s.X); Canvas.SetTop(c, s.Y);
        bool emoji = item.Tab is not ("symbols" or "kaomoji"), kao = item.Tab == "kaomoji";
        c.Face.FontSize = kao ? 14 : 20;
        c.Face.FontFamily = emoji ? _emojiFont : _symbolFont;
        c.Face.Foreground = _inkBrush;
        c.Face.TextTrimming = TextTrimming.CharacterEllipsis;
        c.Face.MaxWidth = kao ? Math.Max(0, s.W - 16) : double.PositiveInfinity;
        Put(c.Face, EmojiModel.Display(item, _tone));
        AutomationProperties.SetAutomationId(c, "emoji.cell." + i);
        AutomationProperties.SetName(c, item.Name);
        ToolTipService.SetToolTip(c, item.Name);
        AutomationProperties.SetPositionInSet(c, i + 1);
        AutomationProperties.SetSizeOfSet(c, _flat.Count);
        Seen(c, true);
        if (_stagger && i < StaggerMax)
            LevitateMotion.Play(c, new[] { new Track("opacity", 0, 1, 160, i * StaggerMs, LevitateTokens.Ease) }, null, 0.5, 0.5);
        else ElementCompositionPreview.GetElementVisual(c).Opacity = 1;
        return c;
    }

    readonly FontFamily _emojiFont = new(EmojiFont), _symbolFont = new(SymbolFont);

    /// A new skin tone, on the cells in view (the others take it when they come).
    void Retone()
    {
        foreach (var c in _live.Values) if (c.Item != null) Put(c.Face, EmojiModel.Display(c.Item, _tone));
        if (_sel >= 0) Preview(_flat[_sel]);
        _drawn = Key();
    }

    // ---- the chosen one ----

    void Choose(int i, bool jump = false, bool scroll = true)
    {
        if (i >= _flat.Count) i = _flat.Count - 1;
        int was = _sel;
        _sel = i;
        if (i < 0) { _ring.Opacity = 0; _ringSet = false; Preview(null); return; }
        var s = _spots[i];
        if (_ring.Width != s.W) _ring.Width = s.W;
        if (_ring.Height != s.H) _ring.Height = s.H;
        var to = new Vector3((float)s.X, (float)s.Y, 0);
        var v = ElementCompositionPreview.GetElementVisual(_ring);
        if (jump || !_ringSet || !_shown || LevitateMotion.Reduced())
        {
            v.StopAnimation("Translation");
            v.Properties.InsertVector3("Translation", to);
        }
        else
        {
            var a = v.Compositor.CreateSpringVector3Animation();
            a.FinalValue = to;
            a.DampingRatio = 0.86f;
            a.Period = TimeSpan.FromMilliseconds(70);
            v.StartAnimation("Translation", a);
        }
        _ringSet = true;
        if (_ring.Opacity != 1) _ring.Opacity = 1;
        if (scroll && !jump) Bring(s);
        Preview(_flat[i]);
        if (was != i && _shown && _live.TryGetValue(i, out var c) && AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected))
            (FrameworkElementAutomationPeer.FromElement(c) ?? FrameworkElementAutomationPeer.CreatePeerForElement(c))?.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
    }

    /// Into view, with its section's heading when it is in the first row.
    void Bring(Spot s)
    {
        double top = s.SecTop >= 0 ? s.SecTop : s.Y - 4, view = ViewH, off = _offset;
        if (top < off) off = Math.Max(0, top);
        else if (s.Y + s.H > off + view - 4) off = s.Y + s.H - view + 8;
        if (off == _offset) return;
        _lockCat = null; _lockDone = false;
        _offset = off;
        _scroll.ChangeView(null, off, null, true);
        Realise(off);
    }

    // ---- categories ----

    void GoTo(string id)
    {
        int at = _tops.FindIndex(t => t.Id == id);
        if (at < 0) return;
        double to = Math.Min(_tops[at].Top, _scroll.ScrollableHeight);
        _lockCat = id;
        _lockDone = Math.Abs(to - _scroll.VerticalOffset) < 1;
        MarkCat(id, false);
        _scroll.ChangeView(null, to, null, LevitateMotion.Reduced());
    }

    void Current(bool instant)
    {
        if (_tab != "emoji" || EmojiModel.Norm(_query).Length > 0) return;
        string cur = "recent";
        foreach (var (id, top) in _tops) if (top <= _offset + 8) cur = id == "app" ? "recent" : id;
        MarkCat(cur, instant);
    }

    // ---- keys (from the helper's watch, or the panel's own keyboard) ----

    void OnKey(EmojiKey k)
    {
        var a = EmojiModel.KeyAction(k, _closeAfter);
        switch (a.Do)
        {
            case "close": Close("esc"); break;
            case "insert": Insert(_sel, a.Close, "key"); break;
            case "back": if (_query.Length > 0) SetQuery(_query[..^1]); break;
            case "clear": if (_query.Length > 0) SetQuery(""); break;
            case "tab": SetTab(TabIds[(Array.IndexOf(TabIds, _tab) + (a.Back ? 2 : 1)) % 3]); break;
            case "move": if (_flat.Count > 0) Choose(EmojiModel.Move(_rows, _sel, a.Key, Math.Max(1, (int)(ViewH / CellH) - 1))); break;
            case "type":
                if (_query.Length >= QueryMax || (a.Text == " " && _query.Length == 0)) break;
                SetQuery(_query + a.Text);
                break;
        }
    }

    void SetQuery(string q) { _query = q; View(instant: false); }

    void SetTab(string id)
    {
        if (id == _tab) return;
        _tab = id;
        Seen(_toneRow, false);
        View(instant: false);
    }

    static string? JsKey(VirtualKey k) => k switch
    {
        VirtualKey.Escape => "Escape", VirtualKey.Enter => "Enter", VirtualKey.Back => "Backspace", VirtualKey.Delete => "Delete", VirtualKey.Tab => "Tab",
        VirtualKey.Up => "ArrowUp", VirtualKey.Down => "ArrowDown", VirtualKey.Left => "ArrowLeft", VirtualKey.Right => "ArrowRight",
        VirtualKey.PageUp => "PageUp", VirtualKey.PageDown => "PageDown", VirtualKey.Home => "Home", VirtualKey.End => "End", _ => null,
    };

    static bool Held(VirtualKey k) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    void OwnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!_kbSelf || !_shown || JsKey(e.Key) is not { } key || Held(VirtualKey.Control) || Held(VirtualKey.Menu) || Held(VirtualKey.LeftWindows) || Held(VirtualKey.RightWindows)) return;
        e.Handled = true;
        Guarded("could not be drawn", () => OnKey(new EmojiKey(key, Held(VirtualKey.Shift))));
    }

    void OwnText(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (!_kbSelf || !_shown || e.Character < ' ' || e.Character == 127 || Held(VirtualKey.Control) || Held(VirtualKey.Menu)) return;
        e.Handled = true;
        Guarded("could not be drawn", () => OnKey(new EmojiKey(null, false, e.Character.ToString())));
    }

    // ---- a pick ----

    async void Insert(int i, bool close, string via)
    {
        if (!_shown || _noteOnly || i < 0 || i >= _flat.Count) return;
        string ch = EmojiModel.Display(_flat[i], _tone);
        if (_live.TryGetValue(i, out var cell))
            LevitateMotion.Play(cell, new[] { new Track("scale", 1.28, 1, 320, 0, LevitateTokens.Ease) }, null, 0.5, 0.5);
        var r = await _ctx.CallAsync("emoji.insert", new JsonObject { ["ch"] = ch, ["close"] = close, ["via"] = via });
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (!r.Ok) { _ctx.Log.Line("emoji.insert did not go through: " + r.Error); Note("It was not typed: Mantle could not reach the emoji feature."); return; }
        if (Get(r.Result, "recents").ValueKind == JsonValueKind.Array) _recents = Strings(Get(r.Result, "recents"));
        string reason = Str(r.Result, "reason") ?? "";
        if (Yes(r.Result, "typed") || Yes(r.Result, "dryRun") || reason.Length == 0) return;
        if (Yes(r.Result, "copy") && !_ctx.Test)
        {
            try { await new ShotClipboard(a => _ctx.Dispatcher.TryEnqueue(() => a())).WriteTextAsync(ch); }
            catch (InvalidOperationException)
            {
                _ctx.Log.Line("the pick could not be copied");
                reason = "It was not typed, and Windows did not let Mantle copy it either. Another app may be using the clipboard.";
            }
        }
        // the feature closes the panel for this: the reason is then a card by itself. Back on the UI thread (the clipboard is not)
        _ctx.Dispatcher.TryEnqueue(() => { if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed) Tell(reason); });
    }

    void Tell(string reason)
    {
        if (_ctx.Test) _ctx.Log.Line("a pick was not typed; the reason is shown");
        _untold = _shown && !_noteOnly ? reason : null;                    // its hide may still be on the way
        Note(reason);
    }
}
