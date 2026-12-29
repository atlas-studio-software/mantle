using System;
using System.Collections.Generic;
using System.Globalization;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.TaskManagerWindow;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace Mantle.App.Surfaces.Player;

/// <summary>The player's pictures: one stroke family on a 16 x 16 grid. Parts are split by '|'; '#' = filled; "2.2:" = that wide a line.</summary>
internal static class PlayerIcons
{
    const string Vol = "#M2.5 6h2.5l3.5-3v10L5 10H2.5z", Loop = "M3 7V6a2 2 0 0 1 2-2h8M11 2l2 2-2 2M13 9v1a2 2 0 0 1-2 2H3M5 14l-2-2 2-2";
    static readonly Dictionary<string, string> P = new()
    {
        ["play"] = "#M5 3.5v9l7.5-4.5z", ["pause"] = "2.2:M5 3.5v9M11 3.5v9",
        ["prev"] = "1.8:M4 3.5v9|#M12.5 3.5v9L5.5 8z", ["next"] = "1.8:M12 3.5v9|#M3.5 3.5v9l7-4.5z",
        ["shuffle"] = "M2 4.5h2.5c3 0 4 7 7 7H14M2 11.5h2.5c1.2 0 2-1 2.6-2.2M9 6.6c.6-1.1 1.4-2.1 2.5-2.1H14M12 2.5l2 2-2 2M12 9.5l2 2-2 2",
        ["repeat"] = Loop, ["repeat1"] = Loop + "|1.3:M7.5 6.8L8.6 6v4",
        ["high"] = Vol + "|M11 5.5a3.5 3.5 0 0 1 0 5M12.8 3.6a6 6 0 0 1 0 8.8", ["low"] = Vol + "|M11 5.5a3.5 3.5 0 0 1 0 5", ["mute"] = Vol + "|M11 6l3.5 4M14.5 6L11 10",
        ["full"] = "M2.5 6V2.5H6M10 2.5h3.5V6M13.5 10v3.5H10M6 13.5H2.5V10", ["unfull"] = "M6 2.5V6H2.5M13.5 6H10V2.5M10 13.5V10h3.5M2.5 10H6v3.5",
        ["cc"] = "M3.5 3h9a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2h-9a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z|M7 6.6a1.9 1.9 0 1 0 0 2.8M12 6.6a1.9 1.9 0 1 0 0 2.8",
        ["music"] = "M6 12V3.5l7-1.5V10|M2.5 12a1.8 1.8 0 1 0 3.6 0a1.8 1.8 0 1 0-3.6 0z|M9.5 10a1.8 1.8 0 1 0 3.6 0a1.8 1.8 0 1 0-3.6 0z",
        ["mini"] = "M3 2.5h10a1.5 1.5 0 0 1 1.5 1.5v8a1.5 1.5 0 0 1-1.5 1.5H3a1.5 1.5 0 0 1-1.5-1.5V4A1.5 1.5 0 0 1 3 2.5z|#M8 8h5v4H8z", ["expand"] = "M9.5 2.5h4v4M13.5 2.5L8.5 7.5M6.5 13.5h-4v-4M2.5 13.5l5-5",
        ["x"] = "M4.5 4.5l7 7M11.5 4.5l-7 7", ["video"] = "M3 3.5h6a1.5 1.5 0 0 1 1.5 1.5v6A1.5 1.5 0 0 1 9 12.5H3A1.5 1.5 0 0 1 1.5 11V5A1.5 1.5 0 0 1 3 3.5z|M10.5 7l4-2.5v7l-4-2.5",
        ["list"] = "M2.5 4h11M2.5 8h7M2.5 12h5M12 9.5v4.5M9.8 11.8h4.4", ["queue"] = "M2.5 4h11M2.5 8h11M2.5 12h6|#M11 10.5v3.5l3-1.75z",
        ["open"] = "M2 12.5V4a1 1 0 0 1 1-1h3.2l1.5 1.5H13a1 1 0 0 1 1 1V7|M2 12.5L4 7.5h11l-2 5z", ["now"] = "M2 8a6 6 0 1 0 12 0a6 6 0 1 0-12 0z|#M6.6 5.5v5l4-2.5z",
        ["alert"] = "M8 2L14.5 13.5h-13z|1.8:M8 6.5v3.2M8 11.6v.1", ["check"] = "1.8:M3 8.5L6.5 12L13 4.5",
    };

    public static FrameworkElement Make(TaskUi ui, string name, double size = 16, string ink = "LvBarInk")
    {
        var g = new Grid { Width = 16, Height = 16 };
        var box = new Viewbox { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = g };
        AutomationProperties.SetAccessibilityView(box, AccessibilityView.Raw);
        foreach (string part in P[name].Split('|'))
        {
            bool fill = part[0] == '#';
            int c = part.IndexOf(':');
            var p = new Path { Data = LauncherGlyphs.PathData(fill ? part[1..] : part[(c + 1)..]) };
            if (fill) p.Fill = ui.B(ink);
            else
            {
                p.Stroke = ui.B(ink);
                p.StrokeThickness = c < 0 ? 1.4 : double.Parse(part[..c], CultureInfo.InvariantCulture);
                p.StrokeStartLineCap = p.StrokeEndLineCap = PenLineCap.Round;
                p.StrokeLineJoin = PenLineJoin.Round;
            }
            g.Children.Add(p);
        }
        return box;
    }
}

/// <summary>The seek line and the volume line: a 4 px track, its filled part and a knob on hover. It draws a share of its width and
/// tells what the pointer does; the model decides what that means.</summary>
internal sealed partial class PlayerSlider : ContentControl
{
    readonly Border _track, _fill, _knob;
    readonly Grid _g = new();
    double _value;
    bool _drag, _in;

    public Action<double>? Down, Move, SetTo;
    public Action? Up, Lost;
    /// Where the pointer is over it (share, x), null when it left.
    public Action<double?, double>? Hover;
    public double Max = 1, Small = 0.05;

    public PlayerSlider(TaskUi ui)
    {
        _track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = ui.B("LvBarFillStrong"), VerticalAlignment = VerticalAlignment.Center };
        _fill = new Border { Height = 4, Width = 0, CornerRadius = new CornerRadius(2), Background = ui.B(Mantle.App.Shell.Levitate.OwnedInk.AccentKey), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        _knob = new Border { Height = 12, Width = 12, CornerRadius = new CornerRadius(6), Background = ui.B("LvBarInk"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0 };
        _g.Background = ui.B("");
        foreach (var e in new[] { _track, _fill, _knob }) { AutomationProperties.SetAccessibilityView(e, AccessibilityView.Raw); _g.Children.Add(e); }
        Content = _g;
        Height = 20;
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = true; UseSystemFocusVisuals = true; FocusVisualPrimaryThickness = new Thickness(2); FocusVisualSecondaryThickness = new Thickness(0);
        FocusVisualPrimaryBrush = ui.B(Mantle.App.Shell.Levitate.OwnedInk.AccentKey);
        SizeChanged += (_, _) => Draw();
        GotFocus += (_, _) => Knob(); LostFocus += (_, _) => Knob();
        PointerEntered += (_, _) => { _in = true; Knob(); };
        PointerExited += (_, _) => { _in = false; Knob(); Hover?.Invoke(null, 0); };
        PointerPressed += (_, e) => {
            if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
            _drag = true; e.Handled = true; Knob();
            Focus(FocusState.Pointer);   // the arrows then belong to the bar that was clicked, as in the Electron player
            Down?.Invoke(At(e.GetCurrentPoint(this).Position.X));
        };
        PointerMoved += (_, e) => {
            if (!IsEnabled) return;
            double x = e.GetCurrentPoint(this).Position.X, f = At(x);
            Hover?.Invoke(f, Math.Clamp(x, 0, ActualWidth));
            if (_drag) Move?.Invoke(f);
        };
        PointerReleased += (_, e) => { if (!_drag) return; _drag = false; ReleasePointerCapture(e.Pointer); Knob(); Up?.Invoke(); };
        PointerCaptureLost += (_, _) => { if (!_drag) return; _drag = false; Knob(); Lost?.Invoke(); };
    }

    double At(double x) => ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1);

    /// 0 to 1.
    public double Value { get => _value; set { value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0; if (value == _value) return; _value = value; Draw(); } }

    void Draw()
    {
        double w = Math.Round(_value * ActualWidth, 1);
        if (_fill.Width == w) return;
        _fill.Width = w;
        _knob.Margin = new Thickness(Math.Clamp(w - 6, 0, Math.Max(0, ActualWidth - 12)), 0, 0, 0);
    }
    void Knob() => _knob.Opacity = IsEnabled && (_drag || _in || FocusState == FocusState.Keyboard) ? 1 : 0;

    protected override AutomationPeer OnCreateAutomationPeer() => new PlayerSliderPeer(this);
}

internal sealed partial class PlayerSliderPeer : FrameworkElementAutomationPeer, IRangeValueProvider
{
    readonly PlayerSlider _of;
    public PlayerSliderPeer(PlayerSlider of) : base(of) { _of = of; }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    protected override string GetClassNameCore() => "PlayerSlider";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override object GetPatternCore(PatternInterface p) => p == PatternInterface.RangeValue ? this : base.GetPatternCore(p);
    public bool IsReadOnly => _of.SetTo is null || !_of.IsEnabled;
    public double Value => _of.Value * _of.Max;
    public double Minimum => 0;
    public double Maximum => _of.Max;
    public double SmallChange => _of.Small * _of.Max;
    public double LargeChange => _of.Max / 10;
    public void SetValue(double value)
    {
        if (!_of.IsEnabled) throw new ElementNotEnabledException();
        if (_of.Max > 0) _of.SetTo?.Invoke(Math.Clamp(value / _of.Max, 0, 1));
    }
}

/// <summary>
/// A long list or a wall of cards. Only what is in view exists: cells are reused as it scrolls, so ten thousand songs cost what
/// twenty do. Tab goes to the list once; the arrows move inside it.
/// </summary>
internal sealed class PlayerTiles
{
    public ScrollViewer View { get; }
    readonly LauncherGrid _list = new(AutomationControlType.List);
    readonly Canvas _canvas = new() { VerticalAlignment = VerticalAlignment.Top };   // it has a height of its own, and a stretched child with one is centred: a short list hung half way down
    readonly Func<TaskButton> _make;
    readonly Action<TaskButton, int> _bind;
    readonly double _min, _gapX, _gapY;
    readonly Func<double, double> _tall;
    readonly SortedDictionary<int, TaskButton> _live = new();
    readonly Stack<TaskButton> _spare = new();
    int _count, _cols = 1, _here;
    double _w, _h = 1;

    /// min = the narrowest a cell gets (0 = one column); tall = a cell's height for its width.
    public PlayerTiles(string name, string id, double min, Func<double, double> tall, double gapX, double gapY, Func<TaskButton> make, Action<TaskButton, int> bind)
    {
        _min = min; _tall = tall; _gapX = gapX; _gapY = gapY; _make = make; _bind = bind;
        _list.Children.Add(_canvas);
        _list.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Once;
        TaskUi.Named(_list, name, id);
        View = new ScrollViewer { Content = _list, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) };
        View.ViewChanged += (_, _) => Fill(false);
        View.SizeChanged += (_, _) => Fill(false);
        _list.GotFocus += (_, _) => { foreach (var (i, b) in _live) if (b.FocusState != FocusState.Unfocused) { _here = i; return; } };
    }

    public int Count => _count;
    public int Columns => _cols;
    public IEnumerable<(int Index, TaskButton Cell)> Live { get { foreach (var (i, b) in _live) yield return (i, b); } }

    /// The things it shows changed: what is in view is written again, and the scroll stays where it can.
    public void Set(int count, bool top = false)
    {
        _count = count;
        if (_here >= count) _here = Math.Max(0, count - 1);
        if (top) { _here = 0; View.ChangeView(null, 0, null, true); }
        Fill(true);
    }

    void Fill(bool again)
    {
        double wide = View.ViewportWidth > 0 ? View.ViewportWidth : View.ActualWidth - 6;
        if (wide <= 0) return;
        _cols = _min <= 0 ? 1 : Math.Max(1, (int)((wide + _gapX) / (_min + _gapX)));
        double w = Math.Floor((wide - (_cols - 1) * _gapX) / _cols), h = Math.Ceiling(_tall(w));
        bool moved = w != _w || h != _h;
        _w = w; _h = h;
        int rows = (_count + _cols - 1) / _cols;
        double all = Math.Max(0, rows * (h + _gapY) - _gapY);
        if (_canvas.Height != all) _canvas.Height = all;
        double y = Math.Min(View.VerticalOffset, Math.Max(0, all - View.ViewportHeight));
        int first = Math.Max(0, (int)(y / (h + _gapY)) - 1) * _cols;
        int last = Math.Min(_count, ((int)((y + Math.Max(View.ViewportHeight, View.ActualHeight)) / (h + _gapY)) + 2) * _cols);
        List<int>? out_ = null;
        foreach (int i in _live.Keys) if (i < first || i >= last) (out_ ??= new()).Add(i);
        if (out_ != null) foreach (int i in out_) { var b = _live[i]; _live.Remove(i); b.Visibility = Visibility.Collapsed; _spare.Push(b); }
        for (int i = first; i < last; i++)
        {
            bool made = !_live.TryGetValue(i, out var b);
            if (made)
            {
                if (_spare.TryPop(out b!)) b.Visibility = Visibility.Visible; else { b = _make(); _canvas.Children.Add(b); }
                _live[i] = b!;
            }
            if (made || moved)
            {
                b!.Width = w; b.Height = h;
                Canvas.SetLeft(b, i % _cols * (w + _gapX)); Canvas.SetTop(b, i / _cols * (h + _gapY));
            }
            if (made || again)
            {
                AutomationProperties.SetPositionInSet(b!, i + 1); AutomationProperties.SetSizeOfSet(b!, _count);
                _bind(b!, i);
            }
        }
    }

    /// Up, Down, Home, End, Page keys, and Left and Right between cards. False = not its key.
    public bool Key(VirtualKey k)
    {
        if (_count == 0) return false;
        int page = Math.Max(1, (int)(View.ViewportHeight / (_h + _gapY))) * _cols;
        int to = k switch
        {
            VirtualKey.Up => _here - _cols, VirtualKey.Down => _here + _cols, VirtualKey.Home => 0, VirtualKey.End => _count - 1,
            VirtualKey.PageUp => Math.Max(0, _here - page), VirtualKey.PageDown => Math.Min(_count - 1, _here + page),
            VirtualKey.Left when _cols > 1 => _here - 1, VirtualKey.Right when _cols > 1 => _here + 1, _ => int.MinValue,
        };
        if (to == int.MinValue) return false;
        if (to >= 0 && to < _count) Focus(to);
        return true;
    }

    public bool Focus(int i)
    {
        if (i < 0 || i >= _count) return false;
        double top = i / _cols * (_h + _gapY), at = View.VerticalOffset, tall = View.ViewportHeight;
        if (top < at || top + _h > at + tall) { View.ChangeView(null, top < at ? top : top + _h - tall, null, true); View.UpdateLayout(); Fill(false); }
        if (!_live.TryGetValue(i, out var b)) return false;
        _here = i;
        return b.Focus(FocusState.Keyboard);
    }
    public int Here => _here;
}
