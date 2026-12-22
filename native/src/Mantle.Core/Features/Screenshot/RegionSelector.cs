using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Screenshot;

public enum PickMode { Area, Window, Monitor }

/// <summary>What was picked: physical, clamped to the monitor. Kind: area / window / desktop / monitor. Via: pointer / keyboard.</summary>
public sealed record PickResult(PxRect Rect, string Kind, long Hwnd, string Via);

/// <summary>What a pick surface draws. Selection null = no hole. Inset: the ring goes inside the edge (Window, Monitor).
/// Crosshair null = no guides. Selecting: a drag or an anchored keyboard selection is on (hint and bar fade out).</summary>
public sealed record PickView(PxRect? Selection, ViewRect? Hole, bool Inset, ViewPoint? Crosshair, bool Selecting);

/// <summary>
/// Picking an area, a window or a whole monitor on ONE page that covers one monitor: the state machine of
/// ui/screenshot/overlay.js, with no drawing, no window and nothing about screenshots, so the screen recorder uses the same
/// one. Feed it the pointer and the keys; <see cref="View"/> says what to draw; the call that completes a pick returns it,
/// once (<see cref="Done"/> afterwards). Points are the page's own units (DIP).
/// </summary>
public sealed class RegionSelector
{
    readonly PxRect _mon;
    readonly IReadOnlyList<PickWindow> _windows;
    ViewSize _view;
    ViewPoint? _pointer, _anchor, _keys;
    bool _pressed;                                       // the left button went down on the page

    public RegionSelector(PxRect monitor, ViewSize view, IReadOnlyList<PickWindow>? windows = null, PickMode mode = PickMode.Area, (int X, int Y)? cursor = null)
    {
        _mon = monitor; _view = view; _windows = windows ?? Array.Empty<PickWindow>(); Mode = mode;
        // the guides and the window highlight are right before the first move; a pointer on another monitor is ignored (SHOT-013)
        if (cursor is { } c && monitor.Holds(c.X, c.Y))
        {
            var r = RegionGeometry.ToView(new PxRect(c.X, c.Y, 0, 0), monitor, view);
            _pointer = new ViewPoint(r.X, r.Y);
        }
    }

    public PickMode Mode { get; private set; }
    public bool Done { get; private set; }
    /// The keyboard crosshair has taken over from the pointer.
    public bool ByKeys => _keys != null;
    public bool Selecting => _anchor != null;

    /// A mode change drops a drag or an anchor in progress (SHOT-037).
    public void SetMode(PickMode mode) { if (Done) return; Mode = mode; Drop(); }

    public void Resize(ViewSize view) { if (view.W > 0 && view.H > 0) _view = view; }

    void Drop() { _anchor = null; _pressed = false; }
    ViewPoint Clamp(ViewPoint p) => new(Math.Clamp(p.X, 0, Math.Max(0, _view.W - 1)), Math.Clamp(p.Y, 0, Math.Max(0, _view.H - 1)));
    ViewPoint? At => _keys ?? _pointer;

    /// The pointer moved. While dragging it stretches the selection; else it takes over from the keyboard crosshair (SHOT-052).
    public void Move(ViewPoint p)
    {
        if (Done) return;
        if (_pointer == p) return;                       // a synthetic move under a still pointer must not steal the crosshair
        _pointer = p;
        _keys = null;                                    // an anchor set by the keyboard stays: the pointer stretches it now
    }

    /// The left button went down on the page (never call it for a press on the page's own buttons).
    public void Press(ViewPoint p)
    {
        if (Done) return;
        _keys = null; _pointer = p; _pressed = true;
        if (Mode == PickMode.Area) _anchor = p;
    }

    /// The left button came up. A press that did not start on the page picks nothing (SHOT-041).
    public PickResult? Release(ViewPoint p)
    {
        if (Done || !_pressed) return null;
        _pointer = p;
        if (Mode != PickMode.Area) { Drop(); return Finish(Target(p), "pointer"); }
        var r = RegionGeometry.ToPhysical(RegionGeometry.Norm(_anchor!.Value, p), _mon, _view);
        Drop();
        return RegionGeometry.IsCapture(r) ? Finish(new PickWindow(0, "area", r), "pointer") : null;    // a click picks nothing (SHOT-026)
    }

    /// The right button. True = it dropped a selection in progress and the page stays; false = cancel (SHOT-053, 054).
    public bool RightPress()
    {
        if (Done) return true;
        if (Mode != PickMode.Area || _anchor == null) return false;
        Drop();
        return true;
    }

    /// Capture was lost (another window took the pointer): the drag ends, nothing is picked.
    public void LostPointer() { if (_pressed) Drop(); }

    /// An arrow key: 1 unit, 10 with Shift, from the pointer or the centre, kept on the page (SHOT-049).
    public void Nudge(int dx, int dy, bool shift)
    {
        if (Done || _pressed) return;
        var p = At ?? new ViewPoint(Math.Round(_view.W / 2), Math.Round(_view.H / 2));
        int step = shift ? 10 : 1;
        _keys = Clamp(new ViewPoint(p.X + dx * step, p.Y + dy * step));
    }

    /// Enter or Space. In Area the first anchors, the second picks; else it picks the target (SHOT-050, 051).
    public PickResult? Confirm()
    {
        if (Done || _pressed) return null;
        var p = At ?? new ViewPoint(Math.Round(_view.W / 2), Math.Round(_view.H / 2));
        if (Mode != PickMode.Area) return Finish(Target(p), "keyboard");
        if (_anchor == null) { _keys = p; _anchor = p; return null; }
        var r = RegionGeometry.ToPhysical(RegionGeometry.Norm(_anchor.Value, p), _mon, _view);
        if (!RegionGeometry.IsCapture(r)) return null;   // still anchored: the arrows can stretch it
        Drop();
        return Finish(new PickWindow(0, "area", r), "keyboard");
    }

    PickWindow Target(ViewPoint p)
    {
        if (Mode == PickMode.Monitor) return new PickWindow(0, "monitor", _mon);
        var (x, y) = RegionGeometry.ToPixel(p, _mon, _view);
        return RegionGeometry.WindowAt(_windows, x, y, _mon);
    }

    PickResult? Finish(PickWindow w, string via)
    {
        // a window can hang off the monitor: the whole window is picked (the capture clips it to the desktop)
        Done = true;
        return new PickResult(w.Rect, w.Kind, w.Hwnd, via);
    }

    public PickView View
    {
        get
        {
            if (Mode == PickMode.Area)
            {
                if (_anchor == null || At is not { } at) return new PickView(null, null, false, At, false);
                var sel = RegionGeometry.ToPhysical(RegionGeometry.Norm(_anchor.Value, at), _mon, _view);
                // drawn from the physical rect, so the hole is exactly what will be picked (SHOT-060)
                return new PickView(sel, RegionGeometry.ToView(sel, _mon, _view), false, null, true);
            }
            if (Mode == PickMode.Window && At is null) return new PickView(null, null, true, null, false);
            var t = Target(At ?? default);
            return new PickView(t.Rect, RegionGeometry.ToView(t.Rect, _mon, _view), true, null, false);
        }
    }
}
