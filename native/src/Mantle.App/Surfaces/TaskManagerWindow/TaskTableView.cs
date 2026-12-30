using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Notifications;
using Mantle.App.Surfaces.Files;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager.Kit;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>
/// The one list of the task manager: every page's table is drawn by this. The kit hands it a flat list of lines that keep their
/// objects from tick to tick; an ItemsRepeater makes elements for the lines in view only, and a sample writes into those. The
/// repeater's own items are only places in the list ("line 7"), so a new order moves no element: each writes the line that is
/// now at its place, and only if that line or its place changed.
/// </summary>
internal sealed partial class TaskTableView
{
    const double Side = 8;
    readonly TaskUi _ui;
    readonly TaskShell _shell;
    readonly TaskPage _page;
    readonly ITaskTable _t;
    readonly Action<Action> _post;
    readonly Action _focusSearch;
    readonly ObservableCollection<object> _places = new();
    readonly Dictionary<UIElement, TaskRow> _rows = new();
    readonly Dictionary<int, TaskRow> _live = new();
    readonly Dictionary<string, ImageSource?> _pics = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _picsAsked = new(StringComparer.OrdinalIgnoreCase);
    readonly Grid _heads = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly TranslateTransform _headShift = new();
    readonly ItemsRepeater _rep;
    readonly TaskRowFactory _maker;
    readonly ScrollViewer _scroll;
    readonly TaskList _list;
    readonly List<HeadView> _headViews = new();
    string? _question;
    TaskRow? _questionRow;
    bool _over, _on;
    (string Key, long At) _lastTap;
    int _sought;

    public Grid Root { get; } = new();
    /// Heads and their pixel widths, as every row reads them.
    public IReadOnlyList<Head> Heads { get; private set; } = Array.Empty<Head>();
    public double[] Widths { get; private set; } = Array.Empty<double>();
    public string ColumnsId { get; private set; } = "";
    public int WidthsId { get; private set; }
    public double Total { get; private set; }
    public int NameAt { get; private set; }
    /// The last pointer was a finger: there is no hover, so the row's buttons always show.
    public bool Touch { get; private set; }
    public bool HasKeys { get; private set; }
    /// Where the pointer last asked for a menu, in the list's window; null = it was the keyboard.
    public global::Windows.Foundation.Point? MenuAt { get; private set; }

    public TaskTableView(TaskUi ui, TaskShell shell, TaskPage page, Action<Action> post, Action focusSearch)
    {
        _ui = ui; _shell = shell; _page = page; _t = page.Table!; _post = post; _focusSearch = focusSearch;
        Root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new());
        _heads.RenderTransform = _headShift;
        var headBox = new Grid { Padding = new Thickness(Side, 0, Side, 0), Children = { _heads } };
        headBox.SizeChanged += (_, _) => headBox.Clip = new RectangleGeometry { Rect = new(0, 0, headBox.ActualWidth, headBox.ActualHeight) };
        headBox.RightTapped += (_, e) => { e.Handled = true; MenuAt = e.GetPosition(null); _shell.ShowHeadMenu(); };

        _maker = new TaskRowFactory(this);
        _rep = new ItemsRepeater { ItemsSource = _places, ItemTemplate = _maker, Layout = new StackLayout(), HorizontalAlignment = HorizontalAlignment.Left, VerticalCacheLength = 0.5 };
        _rep.ElementPrepared += (_, e) => { if (_rows.TryGetValue(e.Element, out var r)) { _live[e.Index] = r; Fill(r, e.Index); } };
        _rep.ElementClearing += (_, e) => { if (_rows.TryGetValue(e.Element, out var r)) { if (_live.TryGetValue(r.Index, out var at) && at == r) _live.Remove(r.Index); r.Clear(); } };
        _rep.ElementIndexChanged += (_, e) => { if (_rows.TryGetValue(e.Element, out var r)) { _live.Remove(e.OldIndex); _live[e.NewIndex] = r; Fill(r, e.NewIndex); } };
        _scroll = new ScrollViewer
        {
            Content = _rep, Padding = new Thickness(Side, 0, Side, 8), IsTabStop = false,
            HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _scroll.ViewChanged += (_, _) => _headShift.X = -_scroll.HorizontalOffset;
        _scroll.SizeChanged += (_, _) => Measure();
        _list = new TaskList(ui) { Content = _scroll };
        TaskUi.Named(_list, page.ListWords, "taskmgr.list");
        _list.GotFocus += (_, _) => Keys();
        _list.LostFocus += (_, _) => Keys();
        _list.KeyDown += OnKey;
        _list.CharacterReceived += (_, e) =>
        {
            if (!ReferenceEquals(FocusManager.GetFocusedElement(_list.XamlRoot), _list) || e.Character <= ' ') return;
            if (_t.Letter(e.Character, Environment.TickCount64)) { e.Handled = true; Reveal(); }
        };
        _list.PointerEntered += (_, _) => { _over = true; Hold(); };
        _list.PointerExited += (_, _) => { _over = false; Hold(); };
        _list.PointerCanceled += (_, _) => { _over = false; Hold(); };
        _list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            bool touch = e.Pointer.PointerDeviceType == PointerDeviceType.Touch;
            if (touch == Touch) return;
            Touch = touch;
            foreach (var r in _live.Values) r.Tools();
        }), true);
        Root.Children.Add(TaskUi.At(headBox, 0));
        Root.Children.Add(TaskUi.At(_list, 1));
    }

    /// The page came on screen, or left it. While it is off nothing is drawn.
    public void Show(bool on)
    {
        if (_on == on) return;
        _on = on;
        if (on) { _t.Changed += OnChanged; Measure(); Places(); PatchAll(); HeadsNow(); Sought(); }
        else { _t.Changed -= OnChanged; _over = false; _t.Held = false; }
    }

    /// A kept window comes back: its last list is laid out now, whole, not in the frames after the first. How it stands, in numbers.
    public string Whole()
    {
        Root.UpdateLayout();
        Measure();
        Root.UpdateLayout();
        Pictures();
        return $"{_live.Count} of {_t.Items.Count} rows stand, columns {Total:0} wide in {_scroll.ActualWidth:0} x {_scroll.ActualHeight:0}";
    }

    /// The page is gone for good. The list holds the maker of its rows where the garbage collector cannot look, and the maker holds this
    /// view with every row and picture (about 9 MB for each window that was closed), so the maker lets go of the view here. The list
    /// keeps its maker: it refuses a template that is null with an ArgumentException.
    public void LetGo()
    {
        Show(false);
        _rep.ItemsSource = null;
        _maker.Forget();
        _scroll.Content = null;
        _list.Content = null;
        Root.Children.Clear();
        _rows.Clear(); _live.Clear(); _pics.Clear(); _headViews.Clear(); _questionRow = null;
    }

    /// Rows keep their places while the pointer is on them (TM-085); called again after a menu let go.
    public void Hold() { if (_on && !(_shell.Menu != null && !_over)) _t.Held = _over || _shell.Menu != null; }

    public void Focus() => _list.Focus(FocusState.Programmatic);
    public bool Focused => HasKeys;

    /// The row of the open menu, for a menu the keyboard asked for.
    public FrameworkElement? RowOf(string? key)
    {
        foreach (var r in _live.Values) if (r.Item?.Key == key) return r.Cell;
        return null;
    }

    /// New pictures may have come.
    public void Pictures() { foreach (var r in _live.Values) if (r.NeedsPicture) r.Picture(); }

    void OnChanged(TableChange c)
    {
        if (!_on) return;
        // a question on a row is over: the list takes the keys while its buttons still stand, for XAML drops them with the button that has them
        if (_question != null && AskedAt() < 0 && FocusLost()) Focus();
        if (c.Heads) { Measure(); HeadsNow(); }
        if (c.Order) { Places(); PatchAll(); }
        else if (c.Items.Count > 0)
            foreach (var (i, r) in new List<KeyValuePair<int, TaskRow>>(_live)) if (r.Item is { } item && item.Version != r.Version) Fill(r, i);
        Question();
        Sought();
    }

    /// The page chose a row the person did not press ("Go to details"): it is brought on screen, once the new lines are laid out.
    void Sought()
    {
        if (_sought == _t.Sought) return;
        _sought = _t.Sought;
        _post(() => { if (_on) { _rep.UpdateLayout(); Reveal(); } });
    }

    void Places()
    {
        int n = _t.Items.Count;
        while (_places.Count > n) _places.RemoveAt(_places.Count - 1);
        while (_places.Count < n) _places.Add(_places.Count);
    }

    void PatchAll() { foreach (var (i, r) in new List<KeyValuePair<int, TaskRow>>(_live)) Fill(r, i); }

    void Fill(TaskRow r, int i)
    {
        if (i < 0 || i >= _t.Items.Count) return;                        // it is on its way out
        r.Fill(_t.Items[i], i);
    }

    /// The row that asks something, or -1.
    int AskedAt() { for (int i = 0; i < _t.Items.Count; i++) if (_t.Items[i].Note?.No != null) return i; return -1; }

    /// A question on a row takes the keys when it appears, its No first, and gives them back to the list when it goes.
    void Question()
    {
        int at = AskedAt();
        var asked = at < 0 ? null : _t.Items[at];
        if (asked == null)
        {
            if (_question == null) return;
            _question = null; _questionRow = null;
            _post(() => { if (_question == null && _on && FocusLost()) Focus(); });
            return;
        }
        var row = _live.GetValueOrDefault(at);
        if (asked.Key == _question && row != null && ReferenceEquals(row, _questionRow)) return;
        bool fresh = asked.Key != _question;
        _question = asked.Key;
        _questionRow = row;
        _post(() =>
        {
            if (!_on || _question == null || (!fresh && !FocusLost())) return;
            if (fresh) Reveal(at);
            _questionRow = _live.GetValueOrDefault(at);
            _questionRow?.FocusNo();
        });
    }

    /// Nothing on this page has the keys any more: the element that had them went away.
    bool FocusLost()
    {
        if (_list.XamlRoot is not { } root) return false;
        var now = FocusManager.GetFocusedElement(root) as DependencyObject;
        if (now is null or ScrollViewer or Microsoft.UI.Xaml.Controls.Primitives.Popup) return true;
        for (var e = now; e != null; e = VisualTreeHelper.GetParent(e)) if (ReferenceEquals(e, _list)) return true;
        return false;
    }

    void Keys()
    {
        bool has = _list.XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), _list);
        if (has && _t.Selected == null && _t.Items.Count > 0 && _list.FocusState == FocusState.Keyboard) _t.Press(TableKey.Home, 1);
        if (HasKeys == has) return;
        HasKeys = has;
        foreach (var r in _live.Values) r.Ring();
        if (has) TellSelected();
    }

    void TellSelected()
    {
        if (_t.Selected is { } s && RowOf(s.Key) is { } e) FrameworkElementAutomationPeer.FromElement(e)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    void OnKey(object _, KeyRoutedEventArgs e)
    {
        if (!ReferenceEquals(FocusManager.GetFocusedElement(_list.XamlRoot), _list)) return;    // a button in the row has them
        bool shift = Down(VirtualKey.Shift), ctrl = Down(VirtualKey.Control), alt = Down(VirtualKey.Menu);
        TableKey? key = e.Key switch
        {
            VirtualKey.Up => TableKey.Up, VirtualKey.Down => TableKey.Down, VirtualKey.Home => TableKey.Home, VirtualKey.End => TableKey.End,
            VirtualKey.PageUp => TableKey.PageUp, VirtualKey.PageDown => TableKey.PageDown, VirtualKey.Left => TableKey.Left, VirtualKey.Right => TableKey.Right,
            VirtualKey.Enter => TableKey.Enter, VirtualKey.Delete => TableKey.Delete, VirtualKey.Application => TableKey.Menu,
            VirtualKey.F10 when shift => TableKey.Menu, _ => null,
        };
        if (key == null || ctrl || alt) return;
        e.Handled = true;
        var was = _t.Selected;
        if (key == TableKey.Up && was != null && FirstRow() == was.Key && _page.Search) { _focusSearch(); return; }
        switch (_t.Press(key.Value, Math.Max(1, (int)(_scroll.ViewportHeight / TaskRow.High) - 1)))
        {
            case TableAsk.Moved: Reveal(); break;
            case TableAsk.Enter: _ = _shell.EnterAsync(); break;
            case TableAsk.Delete when shift && was != null: Force(was); break;
            case TableAsk.Delete: _ = _shell.EndTaskAsync(); break;
            case TableAsk.Menu when _t.Selected is { } s: MenuAt = null; Reveal(); _shell.ShowRowMenu(s.Key); break;
        }
    }

    /// Shift+Delete is the row's red button, where a page has one.
    void Force(TableItem row)
    {
        foreach (var b in _page.RowButtons(row)) if (b.Danger && b.CanPress) { _ = _shell.PickAsync(b.Do, row); return; }
        _ = _shell.EndTaskAsync();
    }

    string? FirstRow()
    {
        foreach (var i in _t.Items) if (i.Kind == ItemKind.Row) return i.Key;
        return null;
    }

    public static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    public void Reveal()
    {
        if (_t.Selected is not { } s) return;
        for (int i = 0; i < _t.Items.Count; i++) if (ReferenceEquals(_t.Items[i], s)) { Reveal(i); break; }
        TellSelected();
    }

    void Reveal(int i)
    {
        if (i < 0 || i >= _places.Count) return;
        if (_live.TryGetValue(i, out var here) && here.Cell.ActualHeight > 0)
        {
            double y = here.Cell.TransformToVisual(_scroll).TransformPoint(default).Y;
            if (y >= 0 && y + here.Cell.ActualHeight <= _scroll.ViewportHeight) return;
        }
        var e = _rep.GetOrCreateElement(i);
        _rep.UpdateLayout();
        e.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, TargetRect = new(_scroll.HorizontalOffset, 0, 1, Math.Max(TaskRow.High, (e as FrameworkElement)?.ActualHeight ?? 0)) });
    }

    // ---- a row's own asks

    public void Tapped(TableItem item, bool chevron)
    {
        MenuAt = null;
        _list.Focus(FocusState.Pointer);
        long now = Environment.TickCount64;
        bool twice = _lastTap.Key == item.Key && now - _lastTap.At < 500;
        _lastTap = twice ? default : (item.Key, now);
        if (item.Kind == ItemKind.Loading) return;
        if (item.Kind == ItemKind.Group || chevron) { _t.Toggle(item.Key); return; }
        _t.Select(item.Key);
        if (twice && item.CanOpen) _t.Toggle(item.Key);
    }

    public void Menu(TableItem item, global::Windows.Foundation.Point at)
    {
        if (item.Kind != ItemKind.Row) return;
        _list.Focus(FocusState.Pointer);
        _t.Select(item.Key);
        MenuAt = at;
        _shell.ShowRowMenu(item.Key);
    }

    public void Pick(TableItem item) => _t.Select(item.Key);
    public void Toggle(TableItem item) => _t.Toggle(item.Key);
    public IReadOnlyList<MenuItem> Buttons(TableItem item) => _page.RowButtons(item);
    public void Do(string id, TableItem item) => _ = _shell.PickAsync(id, item);

    public ImageSource? PictureOf(string path, out string? why)
    {
        why = null;
        if (_pics.TryGetValue(path, out var pic)) return pic;
        var look = _shell.Icons.Of(path);
        why = look.Why;
        if (look.Data is { } data && _picsAsked.Add(path)) _ = Load(path, data);
        return null;
    }

    async System.Threading.Tasks.Task Load(string path, string data)
    {
        try { _pics[path] = await BarLook.Pic(data, _ui.Log); }
        catch (Exception e) { _pics[path] = null; _ui.Log($"a row's picture was not drawn ({e.GetType().Name})"); }
        if (_on) Pictures();
    }

    // ---- columns and their heads

    void Measure()
    {
        var heads = _t.Heads;
        double room = Math.Max(0, _scroll.ActualWidth - 2 * Side), sum = 0;
        int flex = -1;
        for (int i = 0; i < heads.Count; i++) { sum += heads[i].Width; if (heads[i].Flex && flex < 0) flex = i; }
        var w = new double[heads.Count];
        for (int i = 0; i < w.Length; i++) w[i] = heads[i].Width + (i == flex && room > sum ? room - sum : 0);
        double total = Math.Max(sum, flex >= 0 ? room : sum);
        string id = "";
        foreach (var h in heads) id += h.Id + (h.Number ? "#" : "") + "|";
        bool columns = id != ColumnsId, widths = columns || !w.AsSpan().SequenceEqual(Widths);
        Heads = heads;
        if (!widths) return;
        Widths = w; Total = total; ColumnsId = id; WidthsId++; NameAt = Math.Max(0, flex);
        _rep.Width = _heads.Width = total;
        if (columns) MakeHeads();
        for (int i = 0; i < w.Length; i++) _heads.ColumnDefinitions[i].Width = new GridLength(w[i]);
        foreach (var r in _live.Values) r.Columns();
    }

    void MakeHeads()
    {
        _heads.Children.Clear(); _heads.ColumnDefinitions.Clear(); _headViews.Clear();
        for (int i = 0; i < Heads.Count; i++)
        {
            _heads.ColumnDefinitions.Add(new());
            var h = new HeadView(this, _ui, Heads[i]);
            _headViews.Add(h);
            _heads.Children.Add(TaskUi.At(h.Root, 0, i));
        }
        _ui.Anchor("head", _heads);
        HeadsNow();
    }

    void HeadsNow()
    {
        bool totals = false;
        foreach (var h in Heads) if (h.Total?.Text != null) totals = true;
        _heads.Height = totals ? 44 : 28;
        for (int i = 0; i < _headViews.Count && i < Heads.Count; i++) _headViews[i].Fill(Heads[i]);
    }

    /// One heading: press sorts, its right edge sizes the column, twice puts the width back.
    sealed class HeadView
    {
        public readonly Grid Root = new();
        readonly TaskButton _b;
        readonly TextBlock _title, _total, _arrow;
        readonly TaskUi _ui;
        Head? _was;

        public HeadView(TaskTableView view, TaskUi ui, Head h)
        {
            _ui = ui;
            _title = ui.T(h.Title, 12, "LvBarInk2", semi: true);
            _total = ui.T("", 13, "LvBarInk", semi: true);
            _arrow = ui.G(TaskUi.GlyphUp, 8, "LvBarInk2");
            var side = h.Number ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _total.HorizontalAlignment = side;
            // the name has the room the arrow leaves and no more: too long for its column it keeps its start and ends in "..."
            GridLength arrow = GridLength.Auto, name = new(1, GridUnitType.Star);
            var line = new Grid { HorizontalAlignment = side, ColumnDefinitions = { new() { Width = h.Number ? arrow : name }, new() { Width = h.Number ? name : arrow } } };
            _arrow.Margin = h.Number ? new Thickness(0, 0, 5, 0) : new Thickness(5, 0, 0, 0);     // gone with the arrow
            line.Children.Add(TaskUi.At(_title, 0, h.Number ? 1 : 0)); line.Children.Add(TaskUi.At(_arrow, 0, h.Number ? 0 : 1));
            _title.IsTextTrimmedChanged += (_, _) => Tips();
            _b = new TaskButton(ui, 6, AutomationControlType.HeaderItem) { Act = () => view._t.SortBy(h.Id) };
            _b.Plate.Padding = new Thickness(8, 0, 8, 0);
            _b.Plate.Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _total, line } };
            Root.Children.Add(TaskUi.Named(_b, h.Title, "taskmgr.head." + h.Id));
            var grip = new FilesGrip { HorizontalAlignment = HorizontalAlignment.Right, IsDoubleTapEnabled = true };
            double from = 0, width = 0;
            bool drag = false;
            grip.PointerPressed += (_, e) =>
            {
                var p = e.GetCurrentPoint(view.Root);
                if (!p.Properties.IsLeftButtonPressed) return;
                e.Handled = drag = grip.CapturePointer(e.Pointer);
                from = p.Position.X;
                width = view.Widths[Grid.GetColumn(Root)];
            };
            grip.PointerMoved += (_, e) => { if (drag) { e.Handled = true; view._t.Resize(h.Id, width + e.GetCurrentPoint(view.Root).Position.X - from); } };
            grip.PointerReleased += (_, e) => { if (drag) { drag = false; e.Handled = true; grip.ReleasePointerCapture(e.Pointer); } };
            grip.PointerCaptureLost += (_, _) => drag = false;
            grip.Tapped += (_, e) => e.Handled = true;
            grip.DoubleTapped += (_, e) => { e.Handled = true; view._t.ResetWidth(h.Id); };
            Root.Children.Add(grip);
        }

        public void Fill(Head h)
        {
            if (_was == h) return;
            _was = h;
            string total = h.Total?.Text ?? "";
            if (_title.Text != h.Title) _title.Text = h.Title;
            if (_total.Text != total) _total.Text = total;
            _total.Visibility = total.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _total.Foreground = _ui.B(h.Total?.High == true ? "LvBarWarn" : "LvBarInk");
            _arrow.Visibility = h.Sorted == 0 ? Visibility.Collapsed : Visibility.Visible;
            _arrow.Text = h.Sorted > 0 ? TaskUi.GlyphUp : TaskUi.GlyphDown;
            Tips();
            AutomationProperties.SetName(_b, (total.Length > 0 ? $"{h.Title} {total}" : h.Title) + (h.Sorted == 0 ? "" : h.Sorted > 0 ? ", sorted up" : ", sorted down"));
        }

        void Tips()
        {
            if (_was is not { } h) return;
            string tip = h.TipFor(_title.IsTextTrimmed);
            if (ToolTipService.GetToolTip(_b) as string != tip) ToolTipService.SetToolTip(_b, tip.Length > 0 ? tip : null);
        }
    }

    /// The repeater's row maker: a row that left the view is used again for the next one that enters it.
    sealed partial class TaskRowFactory : IElementFactory
    {
        TaskTableView? _view;
        readonly Stack<TaskRow> _spare = new();
        public TaskRowFactory(TaskTableView view) { _view = view; }

        /// The page is gone: no row is made or kept from here on. The list may still ask, and gets an empty place.
        public void Forget() { _view = null; _spare.Clear(); }

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            if (_view is not { } view) return new Border();
            if (_spare.TryPop(out var r)) return r.Cell;
            r = new TaskRow(view, view._ui);
            view._rows[r.Cell] = r;
            return r.Cell;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (_view is { } view && view._rows.TryGetValue(args.Element, out var r)) _spare.Push(r);
        }
    }
}

/// The list itself: the one stop of the Tab key, which holds the keys for the chosen row.
internal sealed partial class TaskList : ContentControl
{
    public TaskList(TaskUi ui)
    {
        IsTabStop = true; UseSystemFocusVisuals = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        Background = ui.B("");
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new TaskListPeer(this);
}

internal sealed partial class TaskListPeer : FrameworkElementAutomationPeer
{
    public TaskListPeer(TaskList l) : base(l) { }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
    protected override string GetClassNameCore() => "TaskList";
    protected override bool IsControlElementCore() => true;
}

/// <summary>One line on screen: a row, a group's heading, or "Loading...". It is made once and written into from then on.</summary>
internal sealed class TaskRow
{
    public const double High = 32, Strip = 40;
    const double LitRest = 0.12, LitHover = 0.18;
    static readonly double[] Heat = { 0, 0.035, 0.07, 0.11, 0.16, 0.22 };
    readonly TaskTableView _view;
    readonly TaskUi _ui;
    readonly Grid _line = new() { Height = High };
    readonly Border _ring;
    readonly TaskButton _open;
    readonly TextBlock _chevron, _name, _note, _letter;
    readonly Border _pic;
    readonly Image _img = new() { Width = 20, Height = 20 };
    readonly Grid _first = new() { ColumnSpacing = 8 };
    readonly StackPanel _marks = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    readonly List<(Border Box, TextBlock Words, StackPanel? Marks)> _cells = new();
    Grid? _strip;
    TextBlock? _stripWords;
    StackPanel? _stripTools;
    RowNote? _stripFor;
    string _columns = "", _toolsFor = "", _marksFor = "";
    int _widths = -1;
    double _toolsWide;
    bool _hover, _wide;

    public FilesCell Cell { get; }
    public TableItem? Item { get; private set; }
    public int Index { get; private set; } = -1;
    public int Version { get; private set; } = -1;
    public bool NeedsPicture { get; private set; }

    public TaskRow(TaskTableView view, TaskUi ui)
    {
        _view = view; _ui = ui;
        Cell = new FilesCell(AutomationControlType.ListItem, 6) { HorizontalAlignment = HorizontalAlignment.Left };
        _chevron = ui.G(TaskUi.GlyphRight, 9, "LvBarInk2");
        _open = new TaskButton(ui, 4) { Width = 18, Height = 18, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Act = () => { if (Item is { } i) _view.Tapped(i, true); } };
        _open.Plate.Child = _chevron;
        AutomationProperties.SetAutomationId(_open, "taskmgr.row.open");
        _letter = ui.T("", 11, "LvBarInk2", semi: true);
        _letter.HorizontalAlignment = HorizontalAlignment.Center;
        _pic = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
        _name = ui.T("");
        _note = ui.T("", 12, "LvBarInk2");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_note, "taskmgr.row.note");       // the same words' other place is under the row
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto }) _first.ColumnDefinitions.Add(new() { Width = w });
        _first.Children.Add(TaskUi.At(_open, 0, 0)); _first.Children.Add(TaskUi.At(_pic, 0, 1)); _first.Children.Add(TaskUi.At(_name, 0, 2));
        _first.Children.Add(TaskUi.At(_note, 0, 3)); _first.Children.Add(TaskUi.At(_marks, 0, 4)); _first.Children.Add(TaskUi.At(_tools, 0, 5));
        _ring = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), BorderBrush = ui.B(OwnedInk.AccentKey), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        var all = new Grid { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        Grid.SetRowSpan(_ring, 2);
        all.Children.Add(_line); all.Children.Add(_ring);
        Cell.Plate.Child = all;
        Cell.Pick = () => { if (Item is { } i) _view.Pick(i); };
        Cell.IsOn = () => Item?.Selected == true;
        Cell.HasKeys = () => Item?.Selected == true && _view.HasKeys;
        Cell.Act = () => { if (Item is not { } i) return; if (i.CanOpen || i.Kind == ItemKind.Group) _view.Toggle(i); else _view.Pick(i); };
        Cell.PointerEntered += (_, _) => { _hover = true; Tools(); };
        Cell.PointerExited += (_, _) => { _hover = false; Tools(); };
        Cell.Tapped += (_, e) => { e.Handled = true; if (Item is { } i) _view.Tapped(i, false); };
        Cell.RightTapped += (_, e) => { e.Handled = true; if (Item is { } i) _view.Menu(i, e.GetPosition(null)); };
    }

    public void Clear() { Item = null; Index = -1; Version = -1; _hover = false; NeedsPicture = false; Cell.NotIn(); }

    public void Fill(TableItem item, int index)
    {
        bool other = !ReferenceEquals(Item, item);
        Index = index;
        if (!other && Version == item.Version && _columns == _view.ColumnsId && _widths == _view.WidthsId) return;
        Item = item; Version = item.Version;
        Columns();
        bool group = item.Kind == ItemKind.Group, row = item.Kind == ItemKind.Row;
        _first.Margin = new Thickness(6 + Math.Max(0, item.Depth) * 20, 0, 6, 0);
        _open.Opacity = item.CanOpen || group ? 1 : 0;
        _open.IsHitTestVisible = item.CanOpen || group;
        Set(_chevron, item.Open ? TaskUi.GlyphDown : TaskUi.GlyphRight);
        AutomationProperties.SetName(_open, item.Open ? "Close" : "Open");
        AutomationProperties.SetItemStatus(Cell, item.CanOpen || group ? item.Open ? "open" : "closed" : "");
        if (AutomationProperties.GetAutomationId(Cell) != Id(item)) AutomationProperties.SetAutomationId(Cell, Id(item));

        var cells = item.Cells;
        var first = row && _view.NameAt < cells.Count ? cells[_view.NameAt] : Words(item.Title);
        Set(_name, first.Text.Length > 0 ? first.Text : item.Title);
        _name.FontWeight = group ? Microsoft.UI.Text.FontWeights.SemiBold : row ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Normal;
        _name.Foreground = _ui.B(item.Kind == ItemKind.Loading ? "LvBarInk2" : item.Lit ? "LvBarWarn" : "LvBarInk");
        Tip(_name, first.Tip);
        MarksOf(first.Mark);
        Picture(other);

        string said = _name.Text;
        for (int i = 0; i < _cells.Count; i++)
        {
            if (i == _view.NameAt) continue;
            var c = row && i < cells.Count ? cells[i] : Other(item, i);
            var (box, words, _) = _cells[i];
            Set(words, c.Text);
            words.Foreground = _ui.B(c.Missing ? "LvBarInk3" : "LvBarInk");
            Tip(box, c.Tip);
            box.Background = c.Heat > 0 ? _ui.B("LvBarInk", Heat[Math.Min(c.Heat, Heat.Length - 1)]) : _ui.B("");
            if (c.Text.Length > 0) said += $", {_view.Heads[i].Title} {(c.Missing ? "not known" : c.Text)}";
        }
        NoteOf(item);
        if (item.Note is { } n) said += ". " + n.Text;
        if (AutomationProperties.GetName(Cell) != said) AutomationProperties.SetName(Cell, said);
        // a program that is not responding: the whole row, and the chosen row still looks chosen
        if (item.Lit && !item.Selected) Cell.Fill(_ui.B("LvBarWarn", LitRest), _ui.B("LvBarWarn", LitHover));
        else Cell.Fill(item.Selected ? _ui.B("LvBarFillOn") : _ui.B(""), item.Kind == ItemKind.Loading ? _ui.B("") : _ui.B(item.Selected ? "LvBarFillOn" : "LvBarFillHover"));
        Ring();
        Tools();
    }

    static string Id(TableItem i) => i.Kind switch { ItemKind.Group => "taskmgr.group", ItemKind.Loading => "taskmgr.row.loading", _ => "taskmgr.row" };
    static Core.Features.TaskManager.Kit.Cell Words(string words) => new(words, null, false, 0, null);
    static Core.Features.TaskManager.Kit.Cell Other(TableItem item, int i) => item.Kind == ItemKind.Group && i < item.Cells.Count ? item.Cells[i] : Words("");

    public void Ring() => _ring.Visibility = Item?.Selected == true && _view.HasKeys ? Visibility.Visible : Visibility.Collapsed;

    /// The columns came, went or were sized.
    public void Columns()
    {
        if (_columns != _view.ColumnsId)
        {
            _columns = _view.ColumnsId; _widths = -1;
            _line.Children.Clear(); _line.ColumnDefinitions.Clear(); _cells.Clear();
            for (int i = 0; i < _view.Heads.Count; i++)
            {
                _line.ColumnDefinitions.Add(new());
                var words = _ui.T("", 13);
                var box = new Border { Padding = new Thickness(8, 0, 8, 0), Child = words };
                if (_view.Heads[i].Number) { words.HorizontalAlignment = HorizontalAlignment.Right; words.TextAlignment = TextAlignment.Right; Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(words, FontNumeralAlignment.Tabular); }
                _cells.Add((box, words, null));
                if (i != _view.NameAt) _line.Children.Add(TaskUi.At(box, 0, i));
            }
            _line.Children.Add(TaskUi.At(_first, 0, _view.NameAt));
        }
        if (_widths == _view.WidthsId) return;
        _widths = _view.WidthsId;
        Cell.Width = _view.Total;
        for (int i = 0; i < _view.Widths.Length && i < _line.ColumnDefinitions.Count; i++) _line.ColumnDefinitions[i].Width = new GridLength(_view.Widths[i]);
    }

    public void Picture() => Picture(true);

    void Picture(bool fresh)
    {
        NeedsPicture = false;
        if (Item is not { Kind: ItemKind.Row, Icon: { } path }) { _pic.Visibility = Visibility.Collapsed; _pic.Child = null; return; }
        _pic.Visibility = Visibility.Visible;
        if (!fresh && _pic.Child != null) return;
        var pic = path.Length > 0 ? _view.PictureOf(path, out _) : null;
        if (pic != null) { _img.Source = pic; _pic.Background = null; if (_pic.Child != _img) _pic.Child = _img; return; }
        NeedsPicture = path.Length > 0;
        _pic.Background = _ui.B("LvBarFillOn");
        Set(_letter, _name.Text.Length > 0 ? _name.Text[..1].ToUpperInvariant() : "");
        if (_pic.Child != _letter) _pic.Child = _letter;
    }

    void MarksOf(Mark? m)
    {
        string id = m is null ? "" : m.Icon + m.Tip;
        if (id == _marksFor) return;
        _marksFor = id;
        _marks.Children.Clear();
        if (m is null) return;
        var g = new Grid { Background = _ui.B(""), Children = { _ui.Line(m.Icon, 14, "LvBarOk") } };
        ToolTipService.SetToolTip(g, m.Tip);
        _marks.Children.Add(g);
    }

    /// What a name keeps of its column at least, beside the buttons.
    const double NameRoom = 72;
    /// Beside the name and the buttons: the row's margins, the chevron, the picture and the gaps between the six parts.
    const double FirstRest = 12 + 18 + 20 + 5 * 8;

    /// Close and Force, on the row that is pointed at or chosen (always, for a finger). In a column too narrow for them and the
    /// name they stay away: they came up under the pointer in the name's place, so a click meant to choose the row closed the
    /// app. The command bar, the row's menu and Delete still end it there.
    public void Tools()
    {
        bool show = Item is { Kind: ItemKind.Row } i && (_hover || i.Selected || _view.Touch) && i.Note?.No == null;
        if (!show) { if (_tools.Visibility == Visibility.Visible) _tools.Visibility = Visibility.Collapsed; return; }
        var items = _view.Buttons(Item!);
        string id = "";
        foreach (var b in items) id += b.Do + "|" + b.Label + "|" + b.Off + "|" + b.Tip + "\n";
        if (id != _toolsFor)
        {
            _toolsFor = id;
            _tools.Children.Clear();
            foreach (var b in items)
            {
                string act = b.Do;
                var p = _ui.Pill(b.Label, "taskmgr.row." + act, () => { if (Item is { } now) _view.Do(act, now); }, b.Danger, 24);
                p.IsTabStop = false;                                       // the list has the keys: Delete and Shift+Delete
                p.Off = b.Off != null;
                if ((b.Off ?? b.Tip) is { } tip) ToolTipService.SetToolTip(p, tip);
                _tools.Children.Add(p);
            }
            _tools.Visibility = Visibility.Visible;                        // what is collapsed measures nothing
            _tools.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            _toolsWide = _tools.DesiredSize.Width;
        }
        double column = _view.NameAt < _view.Widths.Length ? _view.Widths[_view.NameAt] : 0;
        if (column - FirstRest - Math.Max(0, Item!.Depth) * 20 - _toolsWide < NameRoom) { _tools.Visibility = Visibility.Collapsed; return; }
        foreach (var c in _tools.Children) if (c is TaskButton p) AutomationProperties.SetName(p, $"{p.Words?.Text} {_name.Text}");
        _tools.Visibility = Visibility.Visible;
    }

    void NoteOf(TableItem item)
    {
        var n = item.Note;
        bool wide = n?.Under == true;
        string inline = n != null && !wide ? n.Text : "";
        if (_note.Text != inline)
        {
            _note.Text = inline;
            _note.Foreground = _ui.B(n?.Look == NoteLook.Good ? "LvBarOk" : "LvBarInk2");
            if (inline.Length > 0) FrameworkElementAutomationPeer.FromElement(_note)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        _note.Visibility = inline.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!wide) { if (_wide) { _wide = false; _stripFor = null; _strip!.Visibility = Visibility.Collapsed; } return; }
        if (_strip == null)
        {
            _stripWords = _ui.T("", 12);
            AutomationProperties.SetLiveSetting(_stripWords, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(_stripWords, "taskmgr.row.note");
            _stripTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            _strip = new Grid { Height = Strip, ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Left, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
            _strip.Children.Add(_stripWords); _strip.Children.Add(TaskUi.At(_stripTools, 0, 1));
            ((Grid)Cell.Plate.Child).Children.Add(TaskUi.At(_strip, 1));
        }
        _wide = true;
        _strip.Visibility = Visibility.Visible;
        _strip.Margin = new Thickness(_first.Margin.Left + 26, 0, 6, 0);
        if (_stripFor == n) return;
        _stripFor = n;
        Set(_stripWords!, n!.Text);
        Tip(_stripWords!, n.Text);
        _stripWords!.Foreground = _ui.B(n.Look == NoteLook.Bad ? "LvBarDown" : "LvBarInk");
        _stripWords.MaxWidth = Math.Max(160, _view.Root.ActualWidth - 330);
        _stripTools!.Children.Clear();
        if (n.No is { } no) _stripTools.Children.Add(_ui.Pill(n.NoLabel ?? "No", "taskmgr.row.no", () => { if (Item is { } i) _view.Do(no, i); }));
        if (n.Do is { } yes) _stripTools.Children.Add(_ui.Pill(n.DoLabel ?? "Yes", "taskmgr.row.yes", () => { if (Item is { } i) _view.Do(yes, i); }, n.Danger));
        FrameworkElementAutomationPeer.FromElement(_stripWords)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// The question's No.
    public void FocusNo() { if (_stripTools is { Children: { Count: > 0 } c } && c[0] is Control b) b.Focus(FocusState.Keyboard); }

    static void Set(TextBlock t, string words) { if (t.Text != words) t.Text = words; }
    static void Tip(FrameworkElement e, string? tip) { if (ToolTipService.GetToolTip(e) as string != tip) ToolTipService.SetToolTip(e, tip); }
}
