using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Osd;

/// <summary>
/// The pop-up's level, 0 to 100 (osd.css .level): a 6 px track, its fill and a 14 px round thumb that stays inside the
/// track. A press takes it there and holds it until the button is let go; a screen reader and a test read and set it.
/// </summary>
internal sealed partial class OsdRange : Grid
{
    readonly Border _track, _fill;
    readonly Ellipse _knob;
    readonly TranslateTransform _at = new();
    double _value;

    /// The user asked for this level.
    public Action<int>? Set;
    /// The pointer took it (true) or let go (false).
    public Action<bool>? Held;
    /// False: nothing to set now, so a press does nothing.
    public bool Live = true;
    public bool Dragging { get; private set; }

    public OsdRange(Brush clear)
    {
        Height = 14; VerticalAlignment = VerticalAlignment.Center; Background = clear;
        _track = new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        _fill = new Border { Height = 6, CornerRadius = new CornerRadius(3, 0, 0, 3), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        _knob = new Ellipse { Width = 14, Height = 14, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = _at };
        Children.Add(_track); Children.Add(_fill); Children.Add(_knob);
        SizeChanged += (_, _) => Draw();
        PointerPressed += (_, e) => {
            if (!Live || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            Dragging = true;
            CapturePointer(e.Pointer);
            Held?.Invoke(true);
            To(e.GetCurrentPoint(this).Position.X);
        };
        PointerMoved += (_, e) => { if (Dragging) To(e.GetCurrentPoint(this).Position.X); };
        PointerReleased += (_, _) => { ReleasePointerCaptures(); LetGo(); };
        PointerCaptureLost += (_, _) => LetGo();
        PointerCanceled += (_, _) => LetGo();
    }

    public double Value
    {
        get => _value;
        set { double v = Math.Clamp(value, 0, 100); if (v == _value) return; _value = v; Draw(); }
    }

    public void Ink(Brush track, Brush fill, Brush knob, Brush edge)
    {
        if (!ReferenceEquals(_track.Background, track)) _track.Background = track;
        if (!ReferenceEquals(_fill.Background, fill)) _fill.Background = fill;
        if (!ReferenceEquals(_knob.Fill, knob)) _knob.Fill = knob;
        if (!ReferenceEquals(_knob.Stroke, edge)) _knob.Stroke = edge;
    }

    public void LetGo()
    {
        if (!Dragging) return;
        Dragging = false;
        Held?.Invoke(false);
    }

    void To(double x)
    {
        int v = (int)Math.Round(Math.Clamp((x - 7) / Math.Max(1, ActualWidth - 14), 0, 1) * 100);
        if (v != (int)_value) Set?.Invoke(v);
    }

    internal void Ask(double v) { if (Live) Set?.Invoke((int)Math.Round(Math.Clamp(v, 0, 100))); }

    void Draw()
    {
        double w = ActualWidth;
        if (w <= 0) return;
        double p = _value / 100;
        _fill.Width = Math.Max(0, w * p);
        _fill.CornerRadius = p >= 1 ? new CornerRadius(3) : new CornerRadius(3, 0, 0, 3);
        _at.X = (w - 14) * p;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new OsdRangePeer(this);
}

internal sealed partial class OsdRangePeer : FrameworkElementAutomationPeer, IRangeValueProvider
{
    readonly OsdRange _of;
    public OsdRangePeer(OsdRange of) : base(of) { _of = of; }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    protected override string GetClassNameCore() => "OsdRange";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override object GetPatternCore(PatternInterface p) => p == PatternInterface.RangeValue ? this : base.GetPatternCore(p);

    public bool IsReadOnly => !_of.Live;
    public double Value => _of.Value;
    public double Minimum => 0;
    public double Maximum => 100;
    public double SmallChange => 2;
    public double LargeChange => 10;
    public void SetValue(double value)
    {
        if (!_of.Live) throw new ElementNotEnabledException();
        _of.Ask(value);
    }
}
