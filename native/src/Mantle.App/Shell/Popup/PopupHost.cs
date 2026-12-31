using System;
using System.Collections.Generic;
using Mantle.App.Native;
using Mantle.App.Shell.Glass;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ToolTipService = Microsoft.UI.Xaml.Controls.ToolTipService;

namespace Mantle.App.Shell.Popups;

/// What a pop-up kind is: its key (bar.js keys: qs, cal, media, more, dl, notifs, jl:&lt;app&gt;, ...), its size in
/// DIP, whether it takes the keyboard, whether it is instant (parked between opens), and whether a switch to
/// another app closes it (`away`). `Levitate` (lane r12-levitate-host): the pop-up wears the levitated look, which the
/// host gives it whole (PopupHost / PopupWindow, Mantle.Core PopupLevitate): the frost, the dim and the film under its
/// body, rounded 14, 12 DIP above the bar, at most the monitor height less 80, and the pop-up / lift-in motion. A kind
/// that does not ask keeps today's look (each panel moves over in its own stage). `Pressable`: what a click on a part of the
/// body that is no Button does, for the clicks of a new window's first moments (Shell/Host/EarlyClicks; null = nothing).
internal sealed record PopupKind(string Key, string Name, double WidthDip, double HeightDip, bool Focusable, bool Instant, bool Away, Func<UIElement> Body, bool Levitate = false, string? LogAs = null,
    Func<DependencyObject, Action?>? Pressable = null)
{
    /// What the log calls it: a pop-up named after an app is logged by its kind only (main.js popKind, BAR-413).
    public string LogName => LogAs ?? Name;
}

/// The surface gate and the open/close state machine of the bar's pop-ups (WIN-014, BAR-375, BAR-376):
///  - ONE pop-up at a time; opening another replaces it in place (no exit, room handed on);
///  - per open: hidden -> opening -> shown. The LAST intent wins: a second open while opening joins the first,
///    a close while opening cancels the show, an open while shown only brings it forward;
///  - its own button again closes it (toggle); a toggle within 600 ms of an outside-click close of the same
///    pop-up is the same click and does not reopen it;
///  - while one is open: the bar stays up (WIN-019), the outside watch is armed (WIN-017), and a click outside,
///    Esc, or (for `away` kinds) another app coming to the front closes it (BAR-394, BAR-396, BAR-411);
///  - the bar hiding closes it (BAR-024); opening one on a hidden bar reveals the bar (BAR-406).
internal sealed class PopupHost
{
    enum St { Hidden, Opening, Shown }
    public const int SameClickMs = 600;
    public const double GapDip = 7, InsetDip = 8;

    readonly BarWindow _bar;
    readonly DispatcherQueue _q;
    readonly PopupWatch? _watch;
    readonly string _watchWhy;
    readonly bool _watchAway;
    readonly Dictionary<string, PopupWindow> _parked = new();
    PopupWindow? _win;
    PopupKind? _kind;
    St _st = St.Hidden;
    int _seq;
    string? _outsideKey; long _outsideAt; Win32.POINT _outsidePt;
    string? _awayKey; long _awayAt = -1, _anchorPressAt = -1;   // closed because the keyboard or the front went elsewhere; the last press on a pop-up's button, until its click
    IntPtr _fgAtOpen, _fgHook;
    Win32.WinEventProc? _fgProc;

    public PopupHost(BarWindow bar, bool watch, string watchWhy, bool away)
    {
        _bar = bar; _q = bar.DispatcherQueue; _watchWhy = watchWhy; _watchAway = away;
        _watch = watch ? new PopupWatch(_q, OnClick, Esc, Host.Log.Line) : null;
        bar.HoldsBar = () => _st != St.Hidden;
        bar.Hiding += why => Close("the bar went down");
        Host.Log.Line("pop-ups: " + (watch ? "the outside watch arms while one is open" : "no outside watch: " + watchWhy));
    }

    public string? OpenKey => _st == St.Hidden ? null : _kind?.Key;
    public string State => _st.ToString().ToLowerInvariant();

    /// A pop-up closed, however it closed (its button, an outside click, Esc, another pop-up, the bar hiding):
    /// (key, why). Raised once per open, after the state is hidden (quick settings lets its watches go here).
    public event Action<string, string>? Closed;

    /// The open no-focus pop-up that holds the keyboard on its own ask lost it to another window: its key.
    public event Action<string>? KeyboardLost;

    /// A pop-up is on screen (its first frame painted, its state shown): its key. A no-focus pop-up asks for the keyboard
    /// here, not on the open (the window is still being made then, so the ask is refused as "not open").
    public event Action<string>? OnScreen;

    FrameworkElement? _anchor;

    /// The open pop-up's button has its tooltip put aside: it would open over the pop-up it belongs to (seen on the
    /// strip's menu and the bell's panel). What a painter sets meanwhile is kept and shown again after the close.
    sealed class Hushed { public required FrameworkElement El; public object? Tip; public long Token; public bool Own; }
    Hushed? _hushed;

    void HushTip(FrameworkElement el)
    {
        if (_hushed?.El == el) return;   // closed and opened again before the tip came back
        UnhushTip();
        var h = new Hushed { El = el, Tip = ToolTipService.GetToolTip(el) };
        void Aside() { h.Own = true; ToolTipService.SetToolTip(el, null); h.Own = false; }
        h.Token = el.RegisterPropertyChangedCallback(ToolTipService.ToolTipProperty, (_, _) => {
            if (h.Own) return;
            h.Tip = ToolTipService.GetToolTip(el);
            if (h.Tip != null) Aside();
        });
        _hushed = h;
        if (h.Tip != null) Aside();
    }

    void UnhushTip()
    {
        if (_hushed is not { } h) return;
        _hushed = null;
        h.El.UnregisterPropertyChangedCallback(ToolTipService.ToolTipProperty, h.Token);
        if (h.Tip != null) ToolTipService.SetToolTip(h.El, h.Tip);
    }
    PopupWindow? _kbWin;
    IntPtr _kbPrev;

    /// The bar's theme changed: the OPEN pop-up takes it in place (its root's theme, as Open sets it, and a levitated
    /// one's frost: LevitatePanel.Place with the new theme repaints its dim and film). Before this, an open pop-up kept
    /// the old theme until it was opened again. A parked or closed one takes the theme when it opens (Open).
    public void Retheme(bool dark)
    {
        if (_st == St.Hidden || _win == null || _kind == null) return;
        _win.Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _win.Lift(_bar.Geometry.Monitor, _bar.Geometry.Scale, dark);
        Host.Log.Line($"pop-up {_kind.LogName}: took the {(dark ? "dark" : "light")} theme in place");
    }

    /// The height (DIP) the open pop-up has now; 0 when this one is not open.
    public double HeightOf(string key) => _st != St.Hidden && _kind?.Key == key ? _kind.HeightDip : 0;

    /// Electron's `bar.popover {height}` re-ask: the open pop-up of <paramref name="key"/> takes a new height, its
    /// bottom kept 7 DIP above the pill (a view that changes, a note that arrives late), and a new width when one is
    /// given (a content-sized pop-up, re-centred on its anchor). False when it is not open.
    public bool Resize(string key, double heightDip, double widthDip = double.NaN)
    {
        if (_st == St.Hidden || _win == null || _kind == null || _kind.Key != key || _anchor == null) return false;
        double w = double.IsNaN(widthDip) ? _kind.WidthDip : widthDip;
        if (Math.Abs(_kind.HeightDip - heightDip) < 0.5 && Math.Abs(_kind.WidthDip - w) < 0.5) return true;
        _kind = _kind with { HeightDip = heightDip, WidthDip = w };
        var at = Place(_kind, _anchor);
        _win.Place(at, _bar.Geometry.Scale);
        _win.Lift(_bar.Geometry.Monitor, _bar.Geometry.Scale, _bar.Dark);
        BarMotion.Pop(at);
        Host.Log.Line($"pop-up {_kind.LogName}: resized to {Math.Round(heightDip)} DIP high" + (double.IsNaN(widthDip) ? "" : $", {Math.Round(w)} DIP wide"));
        return true;
    }

    /// <summary>
    /// Q-W6: a no-focus pop-up that needs typing (the Wi-Fi password) takes the keyboard ON ITS OWN ASK, only while
    /// the field is in use: WS_EX_NOACTIVATE comes off, the window in front is remembered and the pop-up is raised
    /// (WIN-015's ladder). <see cref="GiveBackKeyboard"/> (or the close) puts NOACTIVATE back and, if the pop-up still
    /// holds the foreground, hands it to the remembered window. Another window taking focus meanwhile raises
    /// <see cref="KeyboardLost"/> and focus is NOT dragged back (the user went there on purpose).
    /// </summary>
    public (bool Ok, string Words) TakeKeyboard(string key)
    {
        if (_st != St.Shown || _win == null || _kind?.Key != key) return (false, "the pop-up is not open");
        if (Host.Quiet) return (false, "a quiet test window never takes the keyboard from whoever is at the machine");
        var w = _win;
        if (_kbWin == w && Win32.GetForegroundWindow() == w.Hwnd) return (true, "it already has the keyboard");
        IntPtr fg = Win32.GetForegroundWindow();
        _kbPrev = fg != w.Hwnd ? fg : IntPtr.Zero;
        NoActivate(w, false);
        string r = Focus.Raise(w.Hwnd);
        if (Win32.GetForegroundWindow() != w.Hwnd) {
            NoActivate(w, true);
            Host.Log.Line($"pop-up {w.LogName}: could not take the keyboard ({r})");
            return (false, "Windows did not let the pop-up take the keyboard (" + r + ")");
        }
        _kbWin = w;
        Host.Log.Line($"pop-up {w.LogName}: took the keyboard on its own ask ({r}); the window in front is handed it back afterwards");
        return (true, r);
    }

    public void GiveBackKeyboard(string why)
    {
        var w = _kbWin;
        if (w == null) return;
        _kbWin = null;
        NoActivate(w, true);
        bool held = Win32.GetForegroundWindow() == w.Hwnd;
        var (to, toWhat) = BackTarget(_kbPrev);
        bool back = held && to != IntPtr.Zero && Win32.SetForegroundWindow(to);
        Host.Log.Line($"pop-up {w.LogName}: gave the keyboard back ({why}){(back ? ", to " + toWhat : held ? "; " + toWhat + " could not be raised" : "; another window already had it")}");
        _kbPrev = IntPtr.Zero;
    }

    /// The keyboard went to Mantle's own window while the pop-up held it: on the close it goes back to the window
    /// that had it, if a Mantle window still has the foreground.
    void HandBackFromOwn(string why)
    {
        IntPtr prev = _kbPrev, fg = Win32.GetForegroundWindow();
        _kbPrev = IntPtr.Zero;
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        var (to, toWhat) = BackTarget(prev);
        bool back = pid == (uint)Environment.ProcessId && to != IntPtr.Zero && Win32.SetForegroundWindow(to);
        Host.Log.Line($"pop-up: gave the keyboard back ({why}){(back ? ", from Mantle's own window to " + toWhat : "; another window already had it")}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetShellWindow();

    /// Where the keyboard goes back to, and its words. Windows' own taskbar is never it: handed the foreground, it comes
    /// up over Mantle's bar (an auto-hidden one stays up while it holds it, and takes the next presses on the bar), the
    /// case of a PC or CI runner that shows it. Nor is a window that is gone, hidden or cloaked. Those fall back to the
    /// desktop (the shell's window), which is what has the keyboard when no app does; no desktop: nothing is raised.
    /// (NeverFront asks here too.)
    internal static (IntPtr Hwnd, string Words) BackTarget(IntPtr prev)
    {
        string why;
        if (prev == IntPtr.Zero) why = "no window had it";
        else if (!Win32.IsWindow(prev) || !Win32.IsWindowVisible(prev) || Win32.IsCloaked(prev)) why = "the window that had it is gone or hidden";
        else if (Win32.ClassName(prev) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") why = "the window that had it was Windows' taskbar";
        else return (prev, "the window that had it");
        IntPtr desk = GetShellWindow();
        return desk != IntPtr.Zero && desk != prev && Win32.IsWindow(desk) ? (desk, $"the desktop ({why})") : (IntPtr.Zero, $"nothing ({why}, and there is no desktop window)");
    }

    static void NoActivate(PopupWindow w, bool on)
    {
        long ex = Win32.GetWindowLongPtr(w.Hwnd, Win32.GWL_EXSTYLE).ToInt64();
        ex = on ? ex | Win32.WS_EX_NOACTIVATE : ex & ~(long)Win32.WS_EX_NOACTIVATE;
        Win32.SetWindowLongPtr(w.Hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
    }

    void OnActivated(PopupWindow w, WindowActivatedEventArgs e)
    {
        if (_kbWin != w || e.WindowActivationState != WindowActivationState.Deactivated) return;
        _kbWin = null;
        NoActivate(w, true);
        // Mantle's own window (a press on the bar): the remembered window still gets the keyboard back on the close;
        // another app: the user went there on purpose, so nothing is dragged back
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        bool own = fg != IntPtr.Zero && pid == (uint)Environment.ProcessId;
        if (!own) _kbPrev = IntPtr.Zero;
        _kbToApp = fg != IntPtr.Zero && !own;
        Host.Log.Line($"pop-up {w.LogName}: " + (own ? "Mantle's own window took the keyboard; the window that had it gets it back on the close" : "another window took the keyboard; it is not dragged back"));
        KeyboardLost?.Invoke(w.Key);
    }

    bool _kbToApp;   // KeyboardLost: another app's window took it, not one of Mantle's own (or none yet)

    /// <summary>
    /// BAR-401: a pop-up that closes when it loses the keyboard, asked from <see cref="KeyboardLost"/>. Another app has it:
    /// closed now. The bar has it: a press on the bar took it, and that press decides (<see cref="Toggle"/> on its button,
    /// <see cref="BarPressed"/> elsewhere). Closed on the way down, the pop-up was already gone when the same press reached its
    /// button on the way up, which opened it again: the button could never close it. Which window has it is only settled
    /// after this turn, so it is looked at then; another Mantle window, or none, closes the pop-up.
    /// The bar can also come to the front without a press (a screen reader or UI Automation puts the focus on one of its
    /// buttons, Alt+Esc, or Windows picks it when a window goes): no press will decide then, and the pop-up would stay with
    /// nobody's keyboard. So with no press seen it is looked at once more a moment later, and closed.
    /// </summary>
    public void CloseOnKeyboardLost(string key)
    {
        const string why = "another window took focus";
        if (_st == St.Hidden || _kind?.Key != key) return;
        if (_kbToApp) { CloseAway(why); return; }
        int seq = _seq;
        bool queued = _q.PostUi("pop-up keyboard", () => {
            if (_st == St.Hidden || seq != _seq || _kbWin != null) return;   // closed, replaced or typing again since
            IntPtr fg = Win32.GetForegroundWindow();
            if (_win != null && fg == _win.Hwnd) {
                // a window Mantle makes can take the front and give it back in one call (all of them are made again when a
                // rest ends): nobody went anywhere, so the pop-up stays, with its keyboard
                _kbWin = _win;
                NoActivate(_win, false);
                Host.Log.Line($"pop-up {_win.LogName}: another of Mantle's windows took the keyboard and gave it back; it stays");
                return;
            }
            if (fg != _bar.Hwnd) { CloseAway(why); return; }
            if (PressDecides()) return;
            _barLook?.Stop();
            _barLook = DispatcherQueueTimerLike.After(_q, BarPressLateMs, () => {
                _barLook = null;
                if (_st == St.Hidden || seq != _seq || _kbWin != null || PressDecides()) return;
                if (_win != null && Win32.GetForegroundWindow() == _win.Hwnd) return;   // the user is back in it
                CloseAway("the bar took the keyboard without a press");
            });
        });
        if (!queued) CloseAway(why);
    }

    const int HeldPressMs = 5000;                        // a press on a button held longer than this is not matched to its click
    const int BarPressMs = 1000, BarPressLateMs = 300;   // a press this fresh took the keyboard; how long one may still be on its way
    long _barPressAt = -BarPressMs;                      // the last press seen on the bar (OnClick, BarPressed)
    DispatcherQueueTimerLike? _barLook;

    bool PressDecides()
    {
        if (Environment.TickCount64 - _barPressAt >= BarPressMs) return false;
        Host.Log.Line($"pop-up {_kind?.LogName ?? "?"}: a press on the bar took the keyboard; the press decides");
        return true;
    }

    public void Toggle(PopupKind kind, FrameworkElement anchor)
    {
        long press = _anchorPressAt >= 0 && Environment.TickCount64 - _anchorPressAt < HeldPressMs ? _anchorPressAt : -1;   // -1: no press (the keyboard, a screen reader)
        _anchorPressAt = -1;
        if (_st != St.Hidden && _kind?.Key == kind.Key) { Close("its button was clicked again"); return; }
        if (_st == St.Hidden && _outsideKey == kind.Key && Environment.TickCount64 - _outsideAt < SameClickMs && OnAnchor(anchor, _outsidePt)) {
            Host.Log.Line($"pop-up {kind.LogName}: not reopened (the click that closed it from outside was this same click)");
            _outsideKey = null;
            return;
        }
        // the press on the button can itself take the keyboard or the front away, and a busy moment (a game's rest ending) lets
        // that close the pop-up before the press is heard: the click that follows has done its job then, it opens nothing
        if (_st == St.Hidden && _awayKey == kind.Key && SameClick.Closed(press, _awayAt)) {
            Host.Log.Line($"pop-up {kind.LogName}: not reopened (the press on its button had already closed it)");
            _awayKey = null;
            return;
        }
        Open(kind, anchor);
    }

    public void Open(PopupKind kind, FrameworkElement anchor)
    {
        if (_st != St.Hidden && _kind?.Key == kind.Key) {
            if (_st == St.Shown && _win != null) WindowKinds.Raise(_win.Hwnd, _q, "pop-up " + kind.LogName, _fgAtOpen);   // brought forward
            return;   // opening: this open joins the first
        }
        bool inPlace = _st != St.Hidden;   // a levitated pop-up opening in place of another lifts in (PopupLevitate.Enter)
        if (_st != St.Hidden) CloseNow($"replaced by {kind.LogName}", motion: false);   // BAR-375/389: no exit, the room handed on
        if (!_bar.IsUp) _bar.Reveal("a pop-up opened");
        int seq = ++_seq;
        _barPressAt = Environment.TickCount64 - BarPressMs;   // the press that opens a pop-up is not one that decides about it
        _kind = kind; _st = St.Opening;
        _fgAtOpen = Win32.GetForegroundWindow();
        bool reused = _parked.TryGetValue(kind.Key, out var w);
        if (w == null) {
            w = new PopupWindow(kind.Key, kind.Name, kind.Focusable, kind.Instant, _bar.Dark, kind.Body(), kind.LogName, Levitated(kind));
            if (kind.Focusable) w.Root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Esc(); } };   // BAR-393
            if (kind.Instant) _parked[kind.Key] = w;
            var made = w;
            made.Win.Activated += (_, e) => OnActivated(made, e);
        }
        _anchor = anchor;
        HushTip(anchor);
        _win = w;
        w.Root.RequestedTheme = _bar.Dark ? ElementTheme.Dark : ElementTheme.Light;
        var at = Place(kind, anchor);
        w.Place(at, _bar.Geometry.Scale);
        w.Lift(_bar.Geometry.Monitor, _bar.Geometry.Scale, _bar.Dark);   // a levitated pop-up's frost, lined up (else nothing)
        w.Show();
        if (!reused) w.WatchEarly(kind.Pressable);   // in the turn of the show, so before any click can reach the window
        w.Enter(_bar.ReducedMotion, BarWindow.SpringCurve, inPlace);   // BAR-387/390; levitated: PopupLevitate.Enter
        BarMotion.Pop(at);   // what stands in the bar's corner makes room (BAR-127)
        Host.Log.Line($"pop-up {kind.LogName}: opening ({(reused ? "parked, uncloaked" : "a new window")}{(kind.Focusable ? ", takes the keyboard" : ", no focus")}"
            + (w.Levitate ? $", levitated: {(inPlace ? "lifts in" : "pops up")}" : "") + ")");
        if (reused && w.Painted) Shown(seq);
        else {
            void First(object? s, object e) { CompositionTarget.Rendering -= First; w.Painted = true; _q.TryEnqueue(() => Shown(seq)); }
            CompositionTarget.Rendering += First;
        }
    }

    void Shown(int seq)
    {
        if (seq != _seq || _st != St.Opening || _win == null || _kind == null) return;   // closed or replaced while opening
        _st = St.Shown;
        var w = _win; var k = _kind;
        WindowKinds.Raise(w.Hwnd, _q, "pop-up " + k.LogName, _fgAtOpen);   // WIN-011: on every show
        if (k.Focusable) {
            string r = Focus.Raise(w.Hwnd);   // WIN-015: ask, retry once through the attach ladder, else say so
            Host.Log.Line(Win32.GetForegroundWindow() == w.Hwnd ? $"pop-up {k.LogName}: has the keyboard ({r})"
                : $"pop-up {k.LogName}: could not take the keyboard ({r}); Esc and outside clicks still close it");
        }
        _watch?.Arm(w.Hwnd);
        if (_watch != null && k.Away && _watchAway) ArmAway();
        Host.Log.Line($"pop-up {k.LogName}: shown at {FrameNative.Rect(w.Rect)}" + (w.Levitate ? $", levitated ({w.LevitateState})" : ""));
        OnScreen?.Invoke(k.Key);
    }

    /// The outside-click close and this toggle were one click only if that click landed on the anchor itself.
    bool OnAnchor(FrameworkElement anchor, Win32.POINT pt)
    {
        try {
            var g = _bar.Geometry; double s = g.Scale;
            var p = anchor.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            int x = g.Window.Left + (int)Math.Round(p.X * s), y = g.Window.Top + (int)Math.Round(p.Y * s);
            return pt.X >= x && pt.X < x + anchor.ActualWidth * s && pt.Y >= y && pt.Y < y + anchor.ActualHeight * s;
        } catch (ArgumentException) { return false; }
    }

    /// A kind wears the levitated look when it asks for it, except in a MANTLE_TEST_GLASS=electron run (the Electron pairs
    /// compare today's look).
    static bool Levitated(PopupKind k) => k.Levitate && !DesktopGlass.ElectronLook;

    /// Placement (BAR-379, BAR-380): centred on its anchor, clamped 8 DIP inside the bar window, 7 DIP above the pill.
    /// A levitated pop-up (PopupLevitate.Place): 12 DIP above the pill, 12 inside the monitor, at most its height less 80.
    Win32.RECT Place(PopupKind k, FrameworkElement anchor)
    {
        var g = _bar.Geometry; double s = g.Scale;
        int w = (int)Math.Round(k.WidthDip * s), h = (int)Math.Round(k.HeightDip * s);
        double cx;
        try {
            var p = anchor.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(anchor.ActualWidth / 2, 0));
            cx = g.Window.Left + p.X * s;
        } catch (ArgumentException) { cx = (g.Pill.Left + g.Pill.Right) / 2.0; }
        if (Levitated(k)) {
            var m = g.Monitor;
            var b = PopupLevitate.Place((cx - m.Left) / s, k.WidthDip, k.HeightDip, (g.Pill.Top - m.Top) / s, (m.Right - m.Left) / s, (m.Bottom - m.Top) / s);
            int lx = m.Left + (int)Math.Round(b.X * s), lb = m.Top + (int)Math.Round(b.Bottom * s);
            int lw = (int)Math.Round(b.W * s), lh = (int)Math.Round(b.H * s);
            return new Win32.RECT { Left = lx, Top = lb - lh, Right = lx + lw, Bottom = lb };
        }
        int x = (int)Math.Round(cx - w / 2.0);
        x = Math.Max(g.Window.Left + (int)Math.Round(InsetDip * s), Math.Min(x, g.Window.Right - (int)Math.Round(InsetDip * s) - w));
        int bottom = g.Pill.Top - (int)Math.Round(GapDip * s);
        return new Win32.RECT { Left = x, Top = bottom - h, Right = x + w, Bottom = bottom };
    }

    /// Asked before Esc closes a pop-up, with its key: true when Esc undid something inside it, so it stays (BAR-988).
    public Func<string, bool>? EscFirst;
    long _escKept;

    void Esc()
    {
        if (_st == St.Hidden || _kind == null) return;
        // one press can arrive twice, from the keyboard watch and from the pop-up's own window: the second is the same press
        if (Environment.TickCount64 - _escKept < 120) return;
        if (EscFirst?.Invoke(_kind.Key) == true) { _escKept = Environment.TickCount64; return; }
        Close("Esc");
    }

    /// The bar moved or its parts did (BAR-233): the open pop-up goes back over its anchor.
    public void Reanchor(string why)
    {
        if (_st == St.Hidden || _win == null || _kind == null || _anchor == null) return;
        var r = Place(_kind, _anchor); var now = _win.Rect;
        if (Math.Abs(r.Left - now.Left) <= 1 && Math.Abs(r.Top - now.Top) <= 1 && Math.Abs(r.Right - now.Right) <= 1 && Math.Abs(r.Bottom - now.Bottom) <= 1) return;
        _win.Place(r, _bar.Geometry.Scale);
        BarMotion.Pop(r);
        _win.Lift(_bar.Geometry.Monitor, _bar.Geometry.Scale, _bar.Dark);
        Host.Log.Line($"pop-up {_kind.LogName}: put back over its button ({why})");
    }

    /// Closed because the keyboard or the front went elsewhere: maybe the press on the pop-up's own button did that (Toggle).
    void CloseAway(string why)
    {
        if (_st == St.Hidden) return;
        _awayKey = _kind?.Key; _awayAt = Environment.TickCount64;
        Close(why);
    }

    public void Close(string why) { if (_st != St.Hidden) CloseNow(why, motion: true); }

    /// Closed at once (state hidden, watches off); the window itself plays the exit (BAR-388) and is then parked
    /// or closed, unless there is nothing to see: replaced by another pop-up, or never painted (BAR-389).
    void CloseNow(string why, bool motion)
    {
        var w = _win; var k = _kind;
        bool painted = _st == St.Shown || (w?.Painted == true && _st == St.Opening);
        _st = St.Hidden; _seq++; _win = null;
        BarMotion.Pop(null);
        if (_kbWin != null) GiveBackKeyboard("the pop-up closed");
        else if (_kbPrev != IntPtr.Zero) HandBackFromOwn("the pop-up closed");
        _watch?.Disarm();
        DisarmAway();
        w?.EarlyOff();
        _barLook?.Stop(); _barLook = null;
        string fate = w?.Instant == true ? "parked" : "closed", end = fate;
        if (w != null) {
            if (motion && painted && Win32.IsWindowVisible(w.Hwnd)) {
                int ms = w.Levitate ? (int)Math.Round(Motion.TotalMs(PopupLevitate.Exit(_bar.ReducedMotion), false))
                    : _bar.ReducedMotion ? PopupWindow.ReducedMs : (int)Math.Round(PopupWindow.DurSMs * PopupWindow.LeaveK);
                w.Leave(_bar.ReducedMotion, () => { if (w.Instant) w.Park(); else w.Close(); Host.Log.Line($"pop-up {k?.LogName ?? "?"}: exit done, {fate}"); });
                end = w.Levitate ? $"levitated exit {ms} ms, then {fate}" : $"exit {ms} ms + {PopupWindow.LeaveTailMs} ms, then {fate}";
            } else {
                w.Rest();
                if (w.Instant) w.Park(); else w.Close();
                end = (w.Instant ? "parked" : "closed") + " at once";
            }
        }
        Host.Log.Line($"pop-up {k?.LogName ?? "?"}: closed ({why}), {end}");
        if (k != null) Closed?.Invoke(k.Key, why);
        // posted: a tooltip changed while XAML routes a PointerEntered crashes the app (BarWindow.Previews.cs)
        _q.PostUi("pop-up tooltip", () => { if (_st == St.Hidden || _hushed?.El != _anchor) UnhushTip(); });
    }

    /// The bar's own presses (BAR-392): one inside the bar but outside the pop-up's anchor closes it.
    public void BarPressed(DependencyObject? source, FrameworkElement? anchorOfOpen)
    {
        _barPressAt = Environment.TickCount64;                                 // before all else: an anchor's press counts too (BAR-401)
        bool onAnchor = false;
        for (var d = source; d != null && !onAnchor; d = VisualTreeHelper.GetParent(d))
            onAnchor = d == anchorOfOpen || (d is FrameworkElement f && _anchors.Contains(f));
        _anchorPressAt = onAnchor ? _barPressAt : -1;
        if (_st == St.Hidden) return;
        if (onAnchor) Host.Log.Line($"pop-up {_kind?.LogName ?? "?"}: open while a pop-up's button is pressed; its click decides");
        // BAR-392: no anchor counts as outside, not only the open one's: each toggles itself, and another
        // pop-up's anchor opens its pop-up in place of this one (BAR-375: replaced, no exit)
        if (onAnchor) return;
        Close("a press on the bar outside the pop-up");
    }

    readonly HashSet<FrameworkElement> _anchors = new();
    /// A bar element that opens a pop-up (BAR-392's anchor list: volume, network, battery, clock, bell, ...).
    public void Anchor(FrameworkElement el) => _anchors.Add(el);

    void OnClick(string what, Win32.POINT pt)
    {
        if (_st == St.Hidden || _win == null) return;
        if (FrameNative.Contains(_win.Rect, pt.X, pt.Y)) return;
        if (FrameNative.Contains(_bar.Geometry.Pill, pt.X, pt.Y)) { _barPressAt = Environment.TickCount64; return; }   // the bar handles its own presses
        _outsideKey = _kind?.Key; _outsideAt = Environment.TickCount64; _outsidePt = pt;
        Close($"a {what} click outside");
    }

    // BAR-396: a switch to another app closes it; Mantle's own windows and the window in front when it opened do not
    void ArmAway()
    {
        if (_fgHook != IntPtr.Zero) return;
        _fgProc ??= (hook, ev, hwnd, idObject, idChild, thread, time) => {
            if (hwnd == IntPtr.Zero || hwnd == _fgAtOpen) return;
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;
            _q.TryEnqueue(() => CloseAway("another app came to the front"));
        };
        _fgHook = Win32.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _fgProc, 0, 0, 0x2 /* OUTOFCONTEXT | SKIPOWNPROCESS */);
    }

    void DisarmAway()
    {
        if (_fgHook != IntPtr.Zero) Win32.UnhookWinEvent(_fgHook);
        _fgHook = IntPtr.Zero;
    }
}
