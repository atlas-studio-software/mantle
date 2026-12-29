using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>
/// One graph of the last minute: a frame, its squares, and its lines over their areas, the newest number at the right edge. It
/// draws a line again only when that line's numbers, its top or the size of the graph changed, and nothing in it runs by itself.
/// </summary>
internal sealed class PerfGraphView
{
    private sealed class Drawn
    {
        public required Polyline Line;
        public Polygon? Area;
        public PerfRing? Ring;
        public int Version = -1;
        public double Max = -1;
    }

    private readonly TaskUi _ui;
    private readonly Path _squares;
    private readonly Canvas _areas = new() { IsHitTestVisible = false }, _lines = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, Drawn> _drawn = new();
    private readonly int _cols, _rows;
    private IReadOnlyList<PerfTrace> _traces = Array.Empty<PerfTrace>();
    private double _w, _h;

    public LauncherGrid Root { get; }

    /// <paramref name="cols"/> = 0: no squares (the small ones in the list).
    public PerfGraphView(TaskUi ui, int cols, int rows)
    {
        _ui = ui; _cols = cols; _rows = rows;
        _squares = new Path { Stroke = ui.B(OwnedInk.AccentKey, .16), StrokeThickness = 1, IsHitTestVisible = false };
        Root = new LauncherGrid(AutomationControlType.Image) { Background = ui.B("LvBarSunk"), CornerRadius = new CornerRadius(3) };
        // On a canvas, like the lines: a path in the grid asks for the size of what is drawn in it. The squares are as tall as the graph,
        // and the page scrolls, so nothing holds the height: each drawing asked for a little more than the last, without an end.
        Root.Children.Add(new Canvas { IsHitTestVisible = false, Children = { _squares } }); Root.Children.Add(_areas); Root.Children.Add(_lines);
        Root.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = ui.B(OwnedInk.AccentKey, .45), CornerRadius = new CornerRadius(3), IsHitTestVisible = false });
        Root.SizeChanged += (_, e) => { _w = e.NewSize.Width; _h = e.NewSize.Height; Root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, _w, _h) }; Squares(); Draw(); };
    }

    public void Show(IReadOnlyList<PerfTrace> traces) { _traces = traces; Draw(); }

    private void Squares()
    {
        if (_cols == 0 || _w < 4 || _h < 4) return;
        var g = new GeometryGroup();
        for (int i = 1; i < _cols; i++) { double x = Math.Round(_w * i / _cols) + .5; g.Children.Add(new LineGeometry { StartPoint = new Point(x, 0), EndPoint = new Point(x, _h) }); }
        for (int i = 1; i < _rows; i++) { double y = Math.Round(_h * i / _rows) + .5; g.Children.Add(new LineGeometry { StartPoint = new Point(0, y), EndPoint = new Point(_w, y) }); }
        _squares.Data = g;
    }

    private void Draw()
    {
        if (_w < 2 || _h < 2) return;
        bool sized = _sizeDrawn != (_w, _h);
        _sizeDrawn = (_w, _h);
        foreach (var t in _traces)
        {
            if (!_drawn.TryGetValue(t.Id, out var d)) _drawn[t.Id] = d = Make(t);
            if (!sized && ReferenceEquals(d.Ring, t.Ring) && d.Version == t.Ring.Version && d.Max == t.Max) continue;
            d.Ring = t.Ring; d.Version = t.Ring.Version; d.Max = t.Max;
            var line = new PointCollection();
            for (int i = 0; i < PerfRing.Size; i++) line.Add(new Point(_w * i / (PerfRing.Size - 1), Y(t.Ring[i], t.Max)));
            d.Line.Points = line;
            if (d.Area is not { } area) continue;
            var filled = new PointCollection { new(0, _h) };
            foreach (var p in line) filled.Add(p);
            filled.Add(new Point(_w, _h));
            area.Points = filled;
        }
        if (_drawn.Count == _traces.Count) return;
        foreach (var gone in _drawn.Keys.Where(k => _traces.All(t => t.Id != k)).ToArray())   // kernel times switched off
        {
            _lines.Children.Remove(_drawn[gone].Line);
            if (_drawn[gone].Area is { } a) _areas.Children.Remove(a);
            _drawn.Remove(gone);
        }
    }

    private (double, double) _sizeDrawn;

    private double Y(double? value, double max) => _h - 1 - (_h - 2) * (max > 0 ? Math.Clamp((value ?? 0) / max, 0, 1) : 0);

    private Drawn Make(PerfTrace t)
    {
        var line = new Polyline { StrokeLineJoin = PenLineJoin.Round };
        Ink(_ui, line, t.Ink);
        _lines.Children.Add(line);
        Polygon? area = null;
        if (t.Fill) _areas.Children.Add(area = new Polygon { Fill = _ui.B(OwnedInk.AccentKey, .18) });
        return new Drawn { Line = line, Area = area };
    }

    /// The same three lines in a graph and beside the number they stand for.
    internal static void Ink(TaskUi ui, Shape line, PerfInk ink)
    {
        line.Stroke = ink == PerfInk.Kernel ? ui.B("LvBarInk2") : ui.B(OwnedInk.AccentKey);
        line.StrokeThickness = ink switch { PerfInk.Main => 1.25, PerfInk.Kernel => 1, _ => 1.15 };
        if (ink == PerfInk.Second) line.StrokeDashArray = new DoubleCollection { 4, 3 };
    }
}

/// <summary>A number in words, or a dash that says why, or Wi-Fi bars. It writes only what changed.</summary>
internal sealed class PerfWordView
{
    private readonly TaskUi _ui;
    private readonly StackPanel _bars = new() { Orientation = Orientation.Horizontal, Spacing = 2, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    private PerfWord? _now;
    public TextBlock Words { get; }
    public Grid Root { get; }

    public PerfWordView(TaskUi ui, double size, string ink = "LvBarInk", bool wrap = false)
    {
        _ui = ui;
        Words = ui.T("", size, ink, wrap: wrap);
        Root = new Grid { Background = ui.B(""), Children = { Words, _bars } };
    }

    public void Set(PerfWord w)
    {
        if (_now == w) return;
        _now = w;
        if (Words.Text != w.Show) Words.Text = w.Show;
        ToolTipService.SetToolTip(Root, w.Tip);
        AutomationProperties.SetName(Words, w.Text ?? $"Not known: {w.Why}");
        if (w.Bars is not { } n) { _bars.Visibility = Visibility.Collapsed; Words.Visibility = Visibility.Visible; return; }
        if (_bars.Children.Count == 0)
            for (int i = 0; i < 4; i++) _bars.Children.Add(new Border { Width = 3, Height = 4 + i * 3, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom });
        for (int i = 0; i < 4; i++) ((Border)_bars.Children[i]).Background = _ui.B("LvBarInk", i < n ? 1 : .25);
        AutomationProperties.SetName(_bars, w.Tip ?? "");
        _bars.Visibility = Visibility.Visible; Words.Visibility = Visibility.Collapsed;
    }
}
