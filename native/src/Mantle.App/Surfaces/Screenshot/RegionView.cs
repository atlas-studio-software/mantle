using System;
using System.Numerics;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.Screenshot;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>
/// Draws a region pick over a whole monitor and nothing else: the dim with its hole, the ring, the two guides and the size
/// pill. It knows a <see cref="PickView"/> (Core's RegionSelector.View) and the monitor; it does not know what a pick is for, so
/// the screenshot overlay and the recorder's area pick can both use it.
/// <para>The dim, ring and guides are composition sprites, not XAML elements: a pointer move changes a few offsets and sizes on
/// the compositor, with no layout pass, and each edge lands on a whole physical pixel at any scale. The hole is cut from the
/// PHYSICAL selection when there is one, so what is clear is exactly what is captured.</para>
/// </summary>
internal sealed partial class RegionView : Grid
{
    /// The dim over the frozen picture and the light lines, the same in both themes: they sit on the picture, not on Mantle's glass.
    static readonly global::Windows.UI.Color DimInk = Ink(0x0B, 0x0E, 0x1A, .42);
    static global::Windows.UI.Color White(double a) => Ink(255, 255, 255, a);
    static global::Windows.UI.Color Ink(byte r, byte g, byte b, double a) => new() { A = (byte)Math.Round(a * 255), R = r, G = g, B = b };

    readonly Canvas _marks = new() { IsHitTestVisible = false };
    readonly SpriteVisual[] _dim = new SpriteVisual[4], _light = new SpriteVisual[4], _accent = new SpriteVisual[4], _guide = new SpriteVisual[2];
    readonly ContainerVisual _root, _ring;
    readonly CompositionColorBrush _lightInk, _accentInk;

    readonly ShotIsland _pill;
    readonly TextBlock _size;
    readonly Run _figures = new();
    readonly Ellipse _dot;
    readonly TranslateTransform _at = new();
    readonly OwnedInk _ink;
    PxRect _mon;
    double _scale = 1;
    bool _dark, _pillUp;
    string _said = "";

    public RegionView(OwnedInk ink, int number, Action<string> log)
    {
        _ink = ink;
        _dark = ink.Dark;
        IsHitTestVisible = false;
        var c = ElementCompositionPreview.GetElementVisual(_marks).Compositor;
        _root = c.CreateContainerVisual();
        _ring = c.CreateContainerVisual();
        _lightInk = c.CreateColorBrush(White(.92));
        _accentInk = c.CreateColorBrush();
        var dim = c.CreateColorBrush(DimInk);
        var guide = c.CreateColorBrush(White(.55));
        Fill(_dim, dim, _root); Fill(_guide, guide, _root);
        _root.Children.InsertAtTop(_ring);
        Fill(_light, _lightInk, _ring); Fill(_accent, _accentInk, _ring);
        ElementCompositionPreview.SetElementChildVisual(_marks, _root);
        Children.Add(_marks);

        _dot = new Ellipse { Width = 7, Height = 7, Fill = ink.Of("LgDanger"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), Visibility = Visibility.Collapsed };
        _size = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ink.Of("LvBarInk"), VerticalAlignment = VerticalAlignment.Center };
        _size.Inlines.Add(_figures);
        // tabular figures go on the Run: the runner refused them on a TextBlock (see TopBarSurface.Tabular). A refusal costs a wobble, never the overlay
        try { Typography.SetNumeralAlignment(_figures, FontNumeralAlignment.Tabular); }
        catch (Exception e) when (e is InvalidCastException or System.Runtime.InteropServices.COMException) { log($"size readout: tabular figures refused ({PlatformWords.Kind(e)})"); }
        AutomationProperties.SetAutomationId(_size, "shot.size");
        AutomationProperties.SetName(_size, "Size");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(12, 0, 12, 0), Height = 28 };
        row.Children.Add(_dot); row.Children.Add(_size);
        _pill = new ShotIsland($"screenshot size {number}", 14, AutomationControlType.Group, row, log, shadow: false)
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
            RenderTransform = _at, Visibility = Visibility.Collapsed,
        };
        Children.Add(_pill);
        Theme(_dark);

        void Fill(SpriteVisual[] v, CompositionBrush b, ContainerVisual into)
        {
            for (int i = 0; i < v.Length; i++) { v[i] = c.CreateSpriteVisual(); v[i].Brush = b; into.Children.InsertAtTop(v[i]); }
        }
    }

    /// The monitor this view covers, and its scale.
    public void Fit(PxRect monitor, double scale) { _mon = monitor; _scale = scale; _pillUp = false; }

    public void Theme(bool dark)
    {
        _dark = dark;
        _accentInk.Color = _record ? _ink.Of("LgDanger").Color : _ink.Of(OwnedInk.AccentKey).Color;
        _pill.Theme(dark);
    }

    bool _record;

    /// Recording: the ring turns red and the size leads with a red dot.
    public void Record(bool on)
    {
        _record = on;
        _dot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Theme(_dark);
    }

    /// Nothing picked: the whole monitor dim.
    public void Clear() => Draw(null, null);

    /// Draws a pick. <paramref name="v"/> null = only the dim.
    public void Draw(PickView? v, PxRect? selection)
    {
        int w = _mon.W, h = _mon.H;
        PxRect? hole = selection is { } s
            ? new PxRect(s.X - _mon.X, s.Y - _mon.Y, s.W, s.H)
            : v?.Hole is { } o ? new PxRect(R(o.X), R(o.Y), Math.Max(1, R(o.W)), Math.Max(1, R(o.H))) : null;
        if (hole is { } k)
        {
            // clamp the cut to the monitor, so no strip gets a negative side
            int l = Math.Clamp(k.X, 0, w), t = Math.Clamp(k.Y, 0, h), r = Math.Clamp(k.Right, l, w), b = Math.Clamp(k.Bottom, t, h);
            Put(_dim[0], 0, 0, w, t); Put(_dim[1], 0, b, w, h - b); Put(_dim[2], 0, t, l, b - t); Put(_dim[3], r, t, w - r, b - t);
            int one = Px(1);
            bool inset = v?.Inset == true;
            _lightInk.Color = White(inset ? .85 : .92);
            if (inset) { Frame(_accent, l, t, r, b, 0, Px(2)); Frame(_light, l, t, r, b, Px(2), one); }          // inside: accent 2, then white 1
            else { Frame(_light, l, t, r, b, -one, one); Frame(_accent, l, t, r, b, -2 * one, one); }            // outside: white 1, then accent 1
        }
        else
        {
            Put(_dim[0], 0, 0, w, h);
            for (int i = 1; i < 4; i++) Put(_dim[i], 0, 0, 0, 0);
        }
        _ring.IsVisible = hole != null;

        bool lines = v?.Crosshair is not null;
        if (v?.Crosshair is { } p)
        {
            int one = Px(1);
            Put(_guide[0], Math.Min(R(p.X), w - one), 0, one, h);
            Put(_guide[1], 0, Math.Min(R(p.Y), h - one), w, one);
        }
        _guide[0].IsVisible = _guide[1].IsVisible = lines;

        Size(hole, selection, v);
    }

    /// A frame of four strips: <paramref name="inset"/> px inside the hole's edge (negative = outside it), <paramref name="n"/> px thick.
    void Frame(SpriteVisual[] f, int l, int t, int r, int b, int inset, int n)
    {
        l += inset; t += inset; r -= inset; b -= inset;
        if (r <= l || b <= t) { foreach (var x in f) Put(x, 0, 0, 0, 0); return; }
        n = Math.Min(n, Math.Max(1, Math.Min(r - l, b - t)));
        Put(f[0], l, t, r - l, n);
        Put(f[1], l, b - n, r - l, n);
        Put(f[2], l, t + n, n, Math.Max(0, b - t - 2 * n));
        Put(f[3], r - n, t + n, n, Math.Max(0, b - t - 2 * n));
    }

    int R(double dip) => (int)Math.Round(dip * _scale, MidpointRounding.AwayFromZero);
    int Px(double dip) => Math.Max(1, (int)Math.Round(dip * _scale));

    void Put(SpriteVisual v, int x, int y, int w, int h)
    {
        v.Offset = new Vector3((float)(x / _scale), (float)(y / _scale), 0);
        v.Size = new Vector2((float)(w / _scale), (float)(h / _scale));
    }

    /// The size pill: "W x H" in physical pixels, 8 px outside the pick, on the page (RegionGeometry.LabelSpot). Not for a pick
    /// too small to capture.
    void Size(PxRect? hole, PxRect? selection, PickView? v)
    {
        if (hole is not { } k || selection is not { } s || !RegionGeometry.IsCapture(s))
        {
            if (_pillUp) { _pillUp = false; _pill.Visibility = Visibility.Collapsed; _pill.Down(); }
            return;
        }
        string text = RegionGeometry.SizeText(s.W, s.H);
        if (text != _said) { _said = text; _figures.Text = text; AutomationProperties.SetName(_size, text); }
        if (!_pillUp) _pill.Visibility = Visibility.Visible;
        _pill.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double lw = _pill.DesiredSize.Width, lh = Math.Max(28, _pill.DesiredSize.Height);
        var view = new ViewSize(_mon.W / _scale, _mon.H / _scale);
        var at = RegionGeometry.LabelSpot(new ViewRect(k.X / _scale, k.Y / _scale, k.W / _scale, k.H / _scale), view, lw, lh);
        _at.X = Math.Round(at.X * _scale) / _scale;
        _at.Y = Math.Round(at.Y * _scale) / _scale;
        // The glass is chosen once per pick, where the pill first shows: following every move would re-weigh its legibility
        // (and its log line) per pointer event for a picture nobody can tell apart.
        if (!_pillUp) { _pillUp = true; _pill.Glass(view.W, view.H, _at.X, _at.Y, Math.Max(lw, 104), lh, _dark); }
    }

    public string SizeShown => _pillUp ? _said : "";

    public void Release() { ElementCompositionPreview.SetElementChildVisual(_marks, null); _pill.Release(); _root.Dispose(); }
}
