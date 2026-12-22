using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.ScreenRec;

/// <summary>One window the picker may offer, front one first. Rect is its visible frame.</summary>
public sealed record RecPickWindow(string Hwnd, RecRect Rect);

/// <summary>What was picked.</summary>
public sealed record RecPicked(string Kind, RecRect Rect, string? Hwnd = null);

public enum RecPickDid { Nothing, Changed, Picked, Cancelled }

/// <summary>The picker's thinking, with no window in it: drag an area, click a window, Enter (or a click on the desktop) for a
/// screen, Esc or the right button to leave. Pixels are the virtual screen's physical ones. The overlay only draws
/// <see cref="Shown"/> and <see cref="Words"/>.
/// The Screenshots overlay has its own selection; this is the small one recording needs until the two are joined.</summary>
public sealed class RecPicker
{
    public const int DragPx = 6;
    public const string Hint = "Drag an area or click a window to record it · Enter for this screen · Esc to cancel";

    readonly IReadOnlyList<RecPickWindow> _wins;
    readonly IReadOnlyList<RecRect> _screens;
    (int X, int Y)? _down;
    bool _dragging;

    public RecPicker(IReadOnlyList<RecPickWindow> windows, IReadOnlyList<RecRect> screens)
    {
        if (screens.Count == 0) throw new ArgumentException("no screens", nameof(screens));
        _wins = windows;
        _screens = screens;
        Screen = screens[0];
        Shown = Screen;
    }

    /// <summary>The bright part: the area being dragged, or the window or screen a click would take.</summary>
    public RecRect Shown { get; private set; }
    /// <summary>The screen the pointer is on; while dragging, the one the drag began on.</summary>
    public RecRect Screen { get; private set; }
    public string Kind { get; private set; } = "screen";
    public string? Hwnd { get; private set; }
    public RecPicked? Result { get; private set; }
    public bool TooSmall { get; private set; }
    public string Words => TooSmall ? $"Too small to record: drag at least {ScreenRecCore.MinSide} × {ScreenRecCore.MinSide}" : _dragging ? $"{Shown.W} × {Shown.H}" : Hint;

    public RecPickDid Move(int x, int y)
    {
        if (Result != null) return RecPickDid.Nothing;
        (RecRect, string, string?, bool) was = (Shown, Kind, Hwnd, TooSmall);
        if (_down is { } d) {
            if (!_dragging && Math.Abs(x - d.X) < DragPx && Math.Abs(y - d.Y) < DragPx) return RecPickDid.Nothing;
            _dragging = true;
            Kind = "region";
            Hwnd = null;
            // one recording is one screen: the area stays on the screen the drag began on
            int px = Math.Clamp(x, Screen.X, Screen.X + Screen.W), py = Math.Clamp(y, Screen.Y, Screen.Y + Screen.H);
            Shown = new(Math.Min(d.X, px), Math.Min(d.Y, py), Math.Abs(px - d.X), Math.Abs(py - d.Y));
            TooSmall = false;
        } else {
            Hover(x, y);
        }
        return was == (Shown, Kind, Hwnd, TooSmall) ? RecPickDid.Nothing : RecPickDid.Changed;
    }

    public RecPickDid Down(int x, int y)
    {
        if (Result != null) return RecPickDid.Nothing;
        TooSmall = false;
        Hover(x, y);
        _down = (x, y);
        _dragging = false;
        return RecPickDid.Changed;
    }

    public RecPickDid Up(int x, int y)
    {
        if (Result != null || _down == null) return RecPickDid.Nothing;
        Move(x, y);
        bool dragged = _dragging;
        _down = null;
        _dragging = false;
        if (dragged && (Shown.W < ScreenRecCore.MinSide || Shown.H < ScreenRecCore.MinSide)) {
            Hover(x, y);
            TooSmall = true;
            return RecPickDid.Changed;
        }
        Result = new(Kind, Shown, Hwnd);
        return RecPickDid.Picked;
    }

    /// <summary>Enter: the whole screen under the pointer.</summary>
    public RecPickDid Enter()
    {
        if (Result != null || _dragging) return RecPickDid.Nothing;
        _down = null;
        Result = new("screen", Screen);
        return RecPickDid.Picked;
    }

    /// <summary>Esc or the right button: first let go of a drag, then leave.</summary>
    public RecPickDid Back(int x, int y)
    {
        if (Result != null) return RecPickDid.Nothing;
        if (!_dragging) return RecPickDid.Cancelled;
        _dragging = false;
        _down = null;
        Hover(x, y);
        return RecPickDid.Changed;
    }

    void Hover(int x, int y)
    {
        foreach (RecRect s in _screens) if (In(s, x, y)) { Screen = s; break; }
        foreach (RecPickWindow w in _wins) {
            if (!In(w.Rect, x, y)) continue;
            // the bright part stays on this screen; the recorder takes the whole window
            (Kind, Hwnd, Shown) = ("window", w.Hwnd, w.Rect);
            return;
        }
        (Kind, Hwnd, Shown) = ("screen", null, Screen);
    }

    static bool In(RecRect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.W && y < r.Y + r.H;
}
