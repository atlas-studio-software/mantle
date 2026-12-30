using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Popups;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Platform;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.Osd;

namespace Mantle.App.Surfaces.Osd;

// Where the pop-up stands (lib/features/osd.js spot/position, lib/bar-follow.js): bottom centre of the display the pointer is
// on, its low spot being the work area's bottom, lifted clear of the bar while the bar is up and resting on the hidden pill
// while it is not; it glides with the bar as every pop-up of the bar's corner does (BarFollow). While it is shown one timer
// looks every 120 ms whether the display moved under it, and with the panel open whether another app came to the front.
// Hidden: no timer, no hook, no frame callback. Sizes are DIP; only SetWindowPos is told physical px.
internal sealed partial class OsdSurface
{
    const int PeekMs = 120, SeenMs = 120;

    Win32.POINT _pt;                      // the pointer at the last show: its display is the pop-up's
    double _w = PillW + 2 * M, _h = RowH + 2 * M, _goes;
    (double Mid, double Bottom)? _fixed;  // --test: the spot MANTLE_TEST_OSD asked for, physical px
    string _lastSize = "", _screen = "";
    DispatcherQueueTimerHandle? _peek, _seenTimer;
    readonly LowWindow _at = new();
    BarFollower? _follow;
    PopupWatch? _pop;
    IntPtr _fg;
    int _putBack;   // --test: how often the shadow was put back since the last show

    void Place(bool fresh)
    {
        FrameNative.GetCursorPos(out _pt);
        Measure();
        if (TestAt() is { } a)
        {
            double s = Win32.GetDpiForWindow(_hwnd) / 96.0;
            _scale = s;
            _fixed = (a.X + Math.Ceiling(_w * s) / 2, a.Y + Math.Ceiling(_h * s));
        }
        else
        {
            _fixed = null;
            var at = Where();
            if (at.Spot.Below != _below) { _below = at.Spot.Below; Arrange(); Paint(); Measure(); at = Where(); }
            _screen = at.Screen;
        }
        Put();
        _goes = _at.Target;
        IntPtr over = Win32.GetForegroundWindow();
        if (over == _hwnd) over = IntPtr.Zero;
        if (fresh)
        {
            QuietShow.Show(_win!, _hwnd, FrontKind.Never, "osd");
            WindowKinds.StripFrame(_hwnd);
            _putBack = 0;
        }
        // EVERY show, first or not: a pop-up already up can have been sunk since (osd.js raise)
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "osd", over, (ok, why) => { if (_ctx.Test) _ctx.Log.Line(ok ? "raised: on top of everything" + (over != IntPtr.Zero ? " (above the app in front)" : "") : "raised: NOT on top: " + why); });
        PutShade();
        _lastSize = "";
        Report();
        _glass?.Up(_dark);   // lined up where it was placed, the tint of its theme over its own rows
        Peek();
    }

    void Measure()
    {
        _pane.Measure(new global::Windows.Foundation.Size(_pane.Width, double.PositiveInfinity));
        _w = _pane.Width + 2 * M;
        _h = Math.Ceiling(_pane.DesiredSize.Height);   // includes the 18 DIP margin each side
    }

    /// The spot for the size it has now, on the pointer's display, in that display's DIP.
    LowWindow.Place Where() => LowWindow.At(_pt, _w, _h);

    void Put()
    {
        if (_fixed is { } f)
        {
            double s = _scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
            int w = (int)Math.Ceiling(_w * s), h = (int)Math.Ceiling(_h * s);
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, (int)Math.Round(f.Mid - w / 2.0), (int)(f.Bottom - h), w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        }
        else { _scale = _at.Find(_pt, _w, _h).Scale; _at.Put(_hwnd); }
        Shape();
        PutShade();
        _glass?.Moved("placed", say: false);
    }

    /// osd.size: what the pane drew (w x h in DIP with the margin), so the feature's state and the test log know. The window
    /// follows the pane (the panel opened or closed, a why line came), its edge at the bar staying where it is.
    void Report()
    {
        if (!_shown || _pane.ActualWidth <= 0) return;
        double w = Math.Ceiling(_pane.ActualWidth + 2 * M), h = Math.Ceiling(_pane.ActualHeight + 2 * M);
        string key = w + "x" + h;
        if (key == _lastSize) return;
        _lastSize = key;
        if (w != _w || h != _h) { _w = w; _h = h; Put(); }
        GetWindowRect(_hwnd, out var r);
        _ = _ctx.CallAsync("osd.size", new JsonObject { ["w"] = w, ["h"] = h, ["open"] = _open, ["at"] = $"{r.Left},{r.Top}" });
    }

    // ------------------------------------------------------------------ while it is up

    void Peek()
    {
        _peek?.Dispose(); _peek = null;
        if (!_shown) return;
        _peek = new DispatcherQueueTimerHandle(_ctx.Dispatcher, PeekMs, Peek);
        if (_shade?.Under(_hwnd) == true && _ctx.Test && _putBack++ < 20) _ctx.Log.Line("osd: its shadow was put back under it");   // whatever was put on top since
        (_follow ??= new BarFollower("the volume pop-up", WithBar)).On = true;
        if (_fixed == null)
        {
            var at = Where();
            if (at.Screen != _screen || at.Spot.Below != _below)
            {
                _ctx.Log.Line("the display changed under it: placed again");
                Place(fresh: false);
                return;
            }
        }
        LookAway();
    }

    /// The bar comes or goes under it (or was measured again): one step of the glide they all share.
    void WithBar(bool measured)
    {
        if (!_shown || _fixed != null) return;
        double from = _goes;
        if (measured) Put();
        else if (_at.Put(_hwnd, moving: true)) { PutShade(); _glass?.Moved("placed", say: false); }
        if (Math.Abs(_at.Target - from) <= 0.5) return;
        _goes = _at.Target;
        if (_ctx.Test) _ctx.Log.Line(FormattableString.Invariant($"glide {(_goes > from ? "up" : "down")} with the bar: {from:0} to {_goes:0} DIP"));
    }

    void StopPlace()
    {
        if (_follow != null) _follow.On = false;
        _peek?.Dispose(); _peek = null;
        _seenTimer?.Dispose(); _seenTimer = null;
    }

    // ------------------------------------------------------------------ what closes the open panel

    /// The panel is a pop-up of the bar's (the pill alone is a flash and is left alone): Esc from whichever app has the
    /// keyboard, a click outside it and another app coming to the front close it. A --test run watches nothing of the user's
    /// unless the test asks for it.
    void WatchOutside()
    {
        _fg = Win32.GetForegroundWindow();
        if (_ctx.Test && !Host.Args.Has("test-popwatch")) return;
        _pop ??= new PopupWatch(_ctx.Dispatcher,
            (_, at) => { if (_open && !OnPane(at)) CloseBy("closed by a click outside", "a click outside it"); },
            () => { if (_open) CloseBy("closed with Esc", "Esc was pressed"); }, _ctx.Log.Line);
        _pop.Arm();
    }

    void UnwatchOutside() => _pop?.Disarm();

    void LookAway()
    {
        if (!_open || (_ctx.Test && !Host.Args.Has("test-popwatch-away"))) return;
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _fg) return;
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return;
        CloseBy("closed, another app came to the front", "another app came to the front");
    }

    void CloseBy(string said, string why) { _ctx.Log.Line("app volumes: " + said); Hide(why); }

    /// On the pane itself: the see-through room round it counts as outside.
    bool OnPane(Win32.POINT p)
    {
        if (!GetWindowRect(_hwnd, out var r)) return false;
        double m = M * Win32.GetDpiForWindow(_hwnd) / 96.0;
        return p.X >= r.Left + m && p.X < r.Right - m && p.Y >= r.Top + m && p.Y < r.Bottom - m;
    }

    // ------------------------------------------------------------------ seen, not asked

    /// The bar's click is answered with what the user sees, looked up a moment after the open where he looks: the window
    /// visible, on the display, drawn, the panel open, and nothing in front of its middle. Covered once: raised and looked up again.
    void CheckSeen(int seq, bool again = false)
    {
        _seenTimer?.Dispose();
        _seenTimer = new DispatcherQueueTimerHandle(_ctx.Dispatcher, SeenMs, () =>
        {
            _seenTimer = null;
            if (Host.Quiet) { Seen(seq, null, "a quiet test window is not looked up"); return; }
            string? hidden = Hidden(out bool covered);
            if (covered && !again)
            {
                WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "osd");
                _shade?.Under(_hwnd);
                CheckSeen(seq, true);
                return;
            }
            Seen(seq, hidden == null, hidden ?? (again ? "on top after a second raise" : "on top"));
        });
    }

    void Seen(int seq, bool? seen, string why)
    {
        var a = new JsonObject { ["seq"] = seq, ["why"] = why };
        if (seen is { } s) a[s ? "seen" : "hidden"] = true;
        _ = _ctx.CallAsync("osd.seen", a);
    }

    string? Hidden(out bool covered)
    {
        covered = false;
        if (!_shown) return "it was closed again before it could be checked";
        if (!Win32.IsWindowVisible(_hwnd) || !GetWindowRect(_hwnd, out var r)) return "Windows did not show the pop-up window";
        if (_pane.Opacity <= 0) return "the pop-up window is fully see-through";
        var c = new Win32.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        if (Win32.MonitorFromPoint(c, 0) == IntPtr.Zero) return "the pop-up window is off the screen";
        if (!_open) return "the pop-up page did not draw the app list";
        IntPtr top = FrameNative.WindowFromPoint(c);
        if (top != IntPtr.Zero && Win32.GetAncestor(top, 2 /* GA_ROOT */) is var root && root != IntPtr.Zero) top = root;
        if (top == _hwnd) return null;
        covered = true;
        if (top == IntPtr.Zero) return "Windows found nothing of it at its own centre";
        Win32.GetWindowThreadProcessId(top, out uint pid);
        return (pid == (uint)Environment.ProcessId ? "another Mantle window" : "another window") + " stayed in front of it";
    }

    // ------------------------------------------------------------------ a test's own spot

    (int X, int Y)? TestAt()
    {
        if (!_ctx.Test || TestSpec() is not JsonObject o || o["at"] is not JsonArray a || a.Count != 2) return null;
        try { return ((int)a[0]!.GetValue<double>(), (int)a[1]!.GetValue<double>()); } catch (Exception) { return null; }
    }
    /// --test: a bar that is not there, [x, y, w, h] in physical px. One at the top makes the pop-up open downwards.
    OsdRect? TestBar()
    {
        if (!_ctx.Test || TestSpec() is not JsonObject o || o["bar"] is not JsonArray a || a.Count != 4) return null;
        try { return new OsdRect(a[0]!.GetValue<double>(), a[1]!.GetValue<double>(), a[2]!.GetValue<double>(), a[3]!.GetValue<double>()); } catch (Exception) { return null; }
    }
    static JsonObject? TestSpec()
    {
        var raw = Environment.GetEnvironmentVariable("MANTLE_TEST_OSD");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonNode.Parse(raw) as JsonObject; } catch (System.Text.Json.JsonException) { return null; }
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
}
