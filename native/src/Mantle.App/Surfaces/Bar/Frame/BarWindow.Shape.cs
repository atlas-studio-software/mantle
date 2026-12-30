using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Screenshot;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App;

/// The bar's window ends at its islands: a click above them or between two of them goes to the app under it. The float shadow
/// round them is a picture in a window of its own that no click ever meets (ClickThroughPicture), right under the bar and
/// drawn at the bar's own pose while it rises and sinks. The islands look only; the electron face keeps its whole window.
///   At rest the shape is each island, rounded, and one pixel round it (the half-covered pixels of its corners).
///   While the bar moves, and for a moment after an island changed its size, each island's shape is a box round everywhere it
///   is on the way, so nothing that is drawn is ever cut off. No box is higher than the islands at rest.
public sealed partial class BarWindow
{
    const double PathRoom = 2;       // DIP: the spring goes 1.5 % past its end
    const int SettleShapeMs = 100;   // an island's new size is on the screen well before this

    readonly record struct Pose(double Down, double Scale, double Opacity);
    static readonly Pose RestPose = new(0, 1, 1), DownPose = new(DownY, DownS, 0);
    static readonly Bezier FadeInEase = new(.2, 0, 0, 1), FadeOutEase = new(.4, 0, 1, 1), SinkEase = new(.3, 0, .8, .15);

    ClickThroughPicture? _barShade;
    int _shadeW, _shadeH;             // px of the picture drawn; 0: none yet
    double _shadeScale = -1, _shadeDown;
    IslandRect[] _islandBoxes = Array.Empty<IslandRect>();   // where the islands rest, DIP from the band's top left
    string _shapeKey = "";
    bool _shapeSaid, _shapeFailed, _barShadeFailed;
    DispatcherQueueTimer? _shapeTimer;
    Pose _poseFrom = RestPose, _pose = RestPose;
    bool _poseUp = true, _poseFades, _poseRuns;
    double _poseAt;
    List<double>? _shadeMs;           // a --test run: what the shadow took of each frame of this move, ms

    void SetUpShape()
    {
        if (FrameMode == "hover") _pose = _poseFrom = DownPose;   // nothing shows before the first reveal
        if (!Host.Quiet) _barShade = new ClickThroughPicture("Mantle shadow (bar)");
        if (_barShade != null && Host.Args.Kind == Mantle.Core.RunKind.Test) _shadeMs = new(64);
        Closed += (_, _) => { StopPose(); _shapeTimer?.Stop(); _barShade?.Dispose(); _barShade = null; };
    }

    // ------------------------------------------------------------------ the shape
    /// From LayoutIslands: where the islands rest now.
    void ShapeIslands(BarIslandsLayout l, bool noDock)
    {
        var now = noDock ? new[] { l.Left, l.Right } : new[] { l.Left, l.Dock, l.Right };
        var before = _islandBoxes;
        _islandBoxes = now;
        if (_poseRuns) { CutToPath(); return; }
        if (before.Length != now.Length || before.AsSpan().SequenceEqual(now)) { CutToRest(); return; }
        // both sizes until the new one is on the screen
        var both = new List<Win32.RECT>();
        for (int i = 0; i < now.Length; i++) both.Add(Around(Px(before[i], RestPose, 1), Px(now[i], RestPose, 1)));
        Cut(both, 0);
        Timer(ref _shapeTimer, SettleShapeMs, () => { if (!_poseRuns) CutToRest(); });
    }

    void CutToRest()
    {
        var at = new List<Win32.RECT>();
        foreach (var b in _islandBoxes) at.Add(Px(b, RestPose, 1));
        Cut(at, (int)Math.Round(BarIslands.Radius * _scale) + 1);
    }

    /// From the pose the bar has to the one it is going to.
    void CutToPath()
    {
        int room = (int)Math.Ceiling(PathRoom * _scale);
        var to = _poseUp || _poseFades ? RestPose : DownPose;
        var at = new List<Win32.RECT>();
        foreach (var b in _islandBoxes) at.Add(Around(Px(b, _pose, room), Px(b, to, room)));
        Cut(at, 0);
    }

    /// A box of the band in the window's pixels at this pose (Root's own transform: about the middle of the band's bottom).
    Win32.RECT Px(IslandRect b, Pose p, int room)
    {
        double cx = _pillW / 2, cy = BarGeometry.BarHNow, s = _scale;
        double X(double x) => (cx + (x - cx) * p.Scale) * s + (_pillPx.Left - _winPx.X);
        double Y(double y) => (cy + (y - cy) * p.Scale + p.Down) * s + (_pillPx.Top - _winPx.Y);
        return new Win32.RECT {
            Left = (int)Math.Floor(X(b.X)) - room, Top = (int)Math.Floor(Y(b.Y)) - room,
            Right = (int)Math.Ceiling(X(b.X + b.W)) + room, Bottom = (int)Math.Ceiling(Y(b.Y + b.H)) + room };
    }

    static Win32.RECT Around(Win32.RECT a, Win32.RECT b) => new() {
        Left = Math.Min(a.Left, b.Left), Top = Math.Min(a.Top, b.Top), Right = Math.Max(a.Right, b.Right), Bottom = Math.Max(a.Bottom, b.Bottom) };

    void Cut(List<Win32.RECT> boxes, int radius)
    {
        string key = radius + ":" + string.Join(" ", boxes.ConvertAll(FrameNative.Rect));
        if (key == _shapeKey || boxes.Count == 0) return;
        IntPtr all = CreateRectRgn(0, 0, 0, 0);
        bool ok = all != IntPtr.Zero;
        foreach (var r in boxes) {
            // CreateRoundRectRgn leaves out its last row and column
            IntPtr one = radius > 0 ? CreateRoundRectRgn(r.Left, r.Top, r.Right + 1, r.Bottom + 1, radius * 2, radius * 2) : CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            ok = ok && one != IntPtr.Zero && CombineRgn(all, all, one, 2 /* RGN_OR */) != 0;
            if (one != IntPtr.Zero) DeleteObject(one);
        }
        if (ok && SetWindowRgn(_hwnd, all, true) != 0) {   // Windows owns the region from here
            _shapeKey = key;
            if (!_shapeSaid) { _shapeSaid = true; Host.Log.Line($"bar shape: the window ends at its islands ({key}): a click beside them goes to the app under it"); }
            return;
        }
        if (all != IntPtr.Zero) DeleteObject(all);
        // no shape at all rather than an old one that cuts an island off
        SetWindowRgn(_hwnd, IntPtr.Zero, true);
        _shapeKey = "";
        if (!_shapeFailed) { _shapeFailed = true; Host.Log.Line("bar shape: Windows did not take it, so the window stays whole: a click beside the islands stays with the bar"); }
    }

    /// A point of the bar itself, to ask Windows what is over it: the middle of the band, or the M when no island is there.
    Win32.POINT PointOnBar()
    {
        double mid = _pillW / 2;
        bool on = _islandBoxes.Length == 0;
        foreach (var b in _islandBoxes) on |= mid > b.X + 4 && mid < b.X + b.W - 4;
        return new Win32.POINT {
            X = on ? (_g.Pill.Left + _g.Pill.Right) / 2 : _g.Pill.Left + (int)((_islandBoxes[0].X + _islandBoxes[0].W / 2) * _scale),
            Y = (_g.Pill.Top + _g.Pill.Bottom) / 2 };
    }

    // ------------------------------------------------------------------ the bar's pose while it moves
    /// From Animate, with the compositor's own curves: the shadow goes with the islands and the shape has room for them.
    void PoseGoes(bool up, bool fromHidden)
    {
        if (!BarGeometry.Islands) return;
        var now = PoseNow();
        _poseFades = ReducedMotion;
        if (_poseFades) now = now with { Down = 0, Scale = 1 };
        else if (up && fromHidden) now = DownPose with { Opacity = now.Opacity };
        (_poseFrom, _pose, _poseUp, _poseAt) = (now, now, up, BarFollow.Now);
        _shapeTimer?.Stop();
        _shadeMs?.Clear();
        if (!_poseRuns) { _poseRuns = true; CompositionTarget.Rendering += PoseFrame; }
        CutToPath();
        TimedShade();
    }

    /// The bar has arrived (Animate's own end).
    void PoseArrived()
    {
        if (!_poseRuns) return;
        StopPose();
        _pose = _poseUp ? RestPose : _poseFades ? RestPose with { Opacity = 0 } : DownPose;
        if (_poseUp) CutToRest();
        PutBarShade();
        if (_shadeMs is not { Count: > 0 } ms) return;
        ms.Sort();
        Host.Log.Line(FormattableString.Invariant($"bar shadow ({(_poseUp ? "up" : "down")}): {ms.Count} frames, median {ms[ms.Count / 2]:0.00} ms, worst {ms[^1]:0.00} ms of each on the shadow"));
        ms.Clear();
    }

    void StopPose()
    {
        if (!_poseRuns) return;
        _poseRuns = false;
        CompositionTarget.Rendering -= PoseFrame;
    }

    void PoseFrame(object? sender, object e)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        _pose = PoseNow();
        TimedShade();
    }

    void TimedShade()
    {
        long t = _shadeMs == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        PutBarShade();
        _shadeMs?.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }

    Pose PoseNow()
    {
        if (!_poseRuns) return _pose;
        double ms = BarFollow.Now - _poseAt;
        if (_poseFades) return _poseFrom with { Opacity = Mix(_poseFrom.Opacity, _poseUp ? 1 : 0, Math.Clamp(ms / FadeOnlyMs, 0, 1)) };
        var to = _poseUp ? RestPose : DownPose;
        double k = _poseUp ? SpringAt(ms / RevealMs) : SinkEase.Y(ms / HideMs);
        double o = _poseUp ? FadeInEase.Y(ms / (RevealMs * FadeK)) : FadeOutEase.Y(ms / HideMs);
        return new(Mix(_poseFrom.Down, to.Down, k), Mix(_poseFrom.Scale, to.Scale, k), Mix(_poseFrom.Opacity, to.Opacity, o));
    }

    static double Mix(double a, double b, double k) => a + (b - a) * k;

    static double SpringAt(double t)
    {
        double at = Math.Clamp(t, 0, 1) * (Spring.Length - 1);
        int i = Math.Min((int)at, Spring.Length - 2);
        return Mix(Spring[i], Spring[i + 1], at - i);
    }

    // ------------------------------------------------------------------ the shadow
    /// The shadow drawn for the islands as they rest, w x h px of the window. From DrawIslandShadow.
    void ShadeDrawn(byte[] px, int w, int h)
    {
        if (_barShade == null) return;   // a quiet run: nothing of the bar is seen
        if (!_barShade.Picture(px, w, h)) { BarShadeFailed(); return; }
        (_shadeW, _shadeH, _shadeScale) = (w, h, -1);
        PutBarShade();
    }

    /// Right under the bar, where it is and as strong as it is at this moment.
    void PutBarShade()
    {
        if (_barShade == null || _shadeW == 0) return;
        if (_pose.Opacity <= 0.001 || !Win32.IsWindowVisible(_hwnd)) { _barShade.Hide(); return; }
        // drawn for another screen size or scale: not shown until its own is there
        if (Math.Abs(_shadeW - _winPx.Width) > 2 || Math.Abs(_shadeH - _winPx.Height) > 2) { _barShade.Hide(); return; }
        bool ok = true;
        if (_pose.Scale != _shadeScale || _pose.Down != _shadeDown) {
            double cx = _shadeW / 2.0, cy = (BarGeometry.ShadowTop + BarGeometry.BarHNow) * _scale;
            ok = _barShade.Pose(_pose.Scale, cx, cy, _pose.Down * _scale);
            (_shadeScale, _shadeDown) = (_pose.Scale, _pose.Down);
        }
        if (!ok || !_barShade.Put(_winPx.X, _winPx.Y, _pose.Opacity, _hwnd)) { _barShade.Hide(); BarShadeFailed(); }
    }

    /// From the window's own messages: shown, hidden, moved or put on top (WM_WINDOWPOSCHANGED), its shadow with it.
    void ShapeHeard(uint msg)
    {
        if (msg == 0x0047 && !Mantle.Core.Lifecycle.UiExitGate.App.Closed) PutBarShade();
    }

    void BarShadeFailed()
    {
        if (_barShadeFailed) return;
        _barShadeFailed = true;
        Host.Log.Line("bar shape: the shadow round the islands was not drawn by Windows");
    }

    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr to, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
}
