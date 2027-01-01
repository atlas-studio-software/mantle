using System;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The keyboard around the launcher (main.js showLauncher / hideLauncher and lib/surface-gate.js): who had it before, whether
/// Windows really gave it, what is said and watched when it did not, and handing it back. Also what the launcher follows
/// while it is up or parked: the display, Mantle's helper, and the index's background rebuild.
/// </summary>
internal sealed partial class LauncherSurface
{
    const int KeyboardWatchMs = 50, AfterLossMs = 200;
    const string WinKeyOpens = "the Win key";                            // what App calls the open by a tap of the Win key

    IntPtr _kbPrev;                                                       // the window in front when it was asked open; zero = none, or Mantle's own
    DispatcherQueueTimerLike? _kbTimer;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _kbPoll;
    PopupWatch? _outside;                                                 // presses and Esc anywhere, only while it has no keyboard
    bool _refused;                                                        // a test's Windows, which refuses every ask
    bool _had, _full, _lost, _keysDue;                                    // this open: it was in front; a full-screen app was; the front was lost; the line is to take the keys
    int _asks;                                                            // how often it asked again in this open
    double _watchMs;                                                      // who is in front is looked at until then (ms since the open)
    double _lostMs = -1;                                                  // when it lost the front it had (ms since the open); -1 = it has not
    string? _how;                                                         // Windows' answer to the last of them
    Task<(Focus.Asked Got, bool Had)>? _front;                            // the ask that is out, one at a time
    readonly bool[] _pressed = new bool[0xFF], _heldAtOpen = new bool[0xFF];   // by virtual key; only ever read as "did the user do something"
    bool _clicked;                                                        // a mouse button went down outside the launcher
    FirstClicks? _first;                                                  // this open's first second: the presses another program read before this one
    double OpenForMs => System.Diagnostics.Stopwatch.GetElapsedTime(_openTs).TotalMilliseconds;
    string? _noKeyboard;                                                  // the note in the footer; null = it has the keyboard

    /// Before the show. True: a test asks for a Windows that refuses the keyboard ("keyboard" in its answers).
    bool KeyboardBefore()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        _kbPrev = pid == (uint)Environment.ProcessId ? IntPtr.Zero : fg;
        _had = _lost = _clicked = false;
        _asks = 0; _how = null; _lostMs = -1;
        _full = FullScreen(fg);
        ReadKeys(opening: true);
        FirstClicksDone();
        if (!_full) _first = FirstClicks.Start(_ctx.Dispatcher, _ctx.Log.Line);   // never a hook while a game is in front
        return _refused = _answers != null && Faked("keyboard") is { } k && !Bool(k, "ok");
    }

    /// What came of the ask in the show itself. `own`: Mantle sent the last input, or had no need to.
    void FirstAsk(bool own)
    {
        _had = Win32.GetForegroundWindow() == _hwnd;
        if (!_had) _ctx.Log.Line("Windows refused the front on the open" + (own ? "" : " and took no input from Mantle"));
    }

    /// After the show: who is in front, looked at for the first second (LAU-022/268). Over a full-screen app the first look is
    /// at 80 ms, when a game that gives way has done so.
    void KeyboardCheck()
    {
        KeyboardDone();
        _keysDue = true;
        _watchMs = FrontHold.HoldMs;
        if (_had || _full) { LookIn(FrontHold.FullScreenFirstMs); return; }
        AskAgain(new FrontSeen(OpenForMs, FrontIs.Other, UserAct.None, false, _asks));   // at once: the next letter may be on its way
    }

    void LookIn(int ms)
    {
        long open = _openTs;
        _kbTimer?.Stop();
        _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, ms, () => { _kbTimer = null; if (_shown && open == _openTs) Look(); });
    }

    /// The one look at who is in front; what it means is FrontHold's to say.
    void Look()
    {
        if (_noKeyboard != null) return;                                   // said already: the watch on the front has it from here
        ReadKeys(opening: false);
        IntPtr fg = Win32.GetForegroundWindow();
        double ms = OpenForMs;
        var front = Whose(fg);
        if (front == FrontIs.Ours)
        {
            _had = true;
            if (_lost) _ctx.Log.Line($"in front again {ms:0} ms after the open: it stays");
            if (_lost || _keysDue) LineTakesKeys(_lost ? "the front came back" : "the first look after the show");
            _lost = _keysDue = false;
            _lostMs = -1;
            if (ms < _watchMs) LookIn(FrontHold.SettleMs);
            return;
        }
        _full |= front == FrontIs.Other && FullScreen(fg);
        if (_full) FirstClicksDone();
        if (_had && _lostMs < 0) _lostMs = ms;
        var seen = new FrontSeen(ms, front, FrontHold.Act(_clicked, _pressed), _had, _asks, _full, _lostMs);
        var what = FrontHold.Decide(seen);
        // an ask that is out has not been answered yet, and a full-screen app is not asked before its time
        if (what is FrontDo.Ask or FrontDo.SayNoKeyboard && ms < FrontHold.HoldMs && (_front is { IsCompleted: false } || (_full && ms < FrontHold.FullScreenFirstMs))) what = FrontDo.LookAgain;
        switch (what)
        {
            case FrontDo.Ask: AskAgain(seen); break;
            case FrontDo.SayNoKeyboard: KeyboardRefused(_how?.StartsWith("Windows", StringComparison.Ordinal) == true ? _how : null); break;
            case FrontDo.Close:
                _ctx.Log.Line($"the front is with {(front == FrontIs.Other ? "another app" : front == FrontIs.Mantle ? "another of Mantle's windows" : "no window")} {ms:0} ms after the open, {(seen.Act == UserAct.None ? "with no click or key of the user" : "after a click or key of the user")}: it closes");
                Hide(_had ? "blur" : seen.Act switch { UserAct.Click => "a click outside", UserAct.Escape => "Esc", _ => "blur" });
                break;
            default: LookIn(FrontHold.GraceMs); break;
        }
    }

    /// Asks Windows for the front on a thread that is not this one: it can wait for the app that has it (Focus.Ask).
    void AskAgain(FrontSeen seen)
    {
        if (_front is not { IsCompleted: false })
        {
            long open = _openTs;
            _ctx.Log.Line(FrontHold.Words(seen, ++_asks));
            bool Still() => System.Threading.Volatile.Read(ref _shown) && System.Threading.Volatile.Read(ref _openTs) == open;
            IntPtr h = _hwnd;
            _front = _refused ? Task.FromResult((new Focus.Asked("Windows refused the foreground change", IntPtr.Zero, 0, 0), false)) : Task.Run(() =>
            {
                var got = Still() ? Focus.Ask(h, Still) : new Focus.Asked("no longer wanted", IntPtr.Zero, 0, 0);
                return (got, Win32.GetForegroundWindow() == h);
            });
            _ = FrontCameAsync(open, _front);
        }
        LookIn(_full ? FrontHold.FullScreenSettleMs : FrontHold.SettleMs);
    }

    async Task FrontCameAsync(long open, Task<(Focus.Asked Got, bool Had)> ask)
    {
        var (got, had) = await ask;
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        bool ours = Win32.GetForegroundWindow() == _hwnd;
        if (_shown && open == _openTs)
        {
            _had |= had || ours;
            _how = got.How;
            _ctx.Log.Line($"asked for the front again, answered {OpenForMs:0} ms after the open: {got.How}");
            if (!ours) return;                                             // the next look says what now
            _lostMs = -1;
            Mantle.App.Shell.Windowing.KeysHome.Raised(_hwnd);
            LineTakesKeys("an ask for the front");                         // in this turn: the next key already finds the line
        }
        // It closed while the app in front was still being waited for: a put-away window must not keep the keys.
        else if (!_shown && ours && got.Before != _hwnd) HandBack(got.Before, "the front came after the close");
    }

    FrontIs Whose(IntPtr fg)
    {
        if (fg == _hwnd) return FrontIs.Ours;
        if (fg == IntPtr.Zero) return FrontIs.Nobody;
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        return pid == (uint)Environment.ProcessId ? FrontIs.Mantle : FrontIs.Other;
    }

    /// A game or an app without a frame fills its display (the bar's own rule), and it is not Windows' desktop or taskbar.
    static bool FullScreen(IntPtr h)
    {
        if (h == IntPtr.Zero || Win32.ClassName(h) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        var mi = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFO>() };
        IntPtr mon = FrameNative.MonitorFromWindow(h, 2 /* NEAREST */);
        if (mon == IntPtr.Zero || !Win32.GetMonitorInfoW(mon, ref mi) || !FrameNative.GetWindowRect(h, out var r)) return false;
        static BarBox Box(Win32.RECT b) => new(b.Left, b.Top, b.Right, b.Bottom);
        return RevealGate.Covers(FrameNative.IsZoomed(h), Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64(), Box(r), Box(mi.rcMonitor));
    }

    /// What went down since the open: Windows keeps "pressed since the last read" for every key, and at the open that is read
    /// away. For the mouse buttons the first second's own note counts too. Which key it was is never said anywhere.
    void ReadKeys(bool opening)
    {
        for (int vk = 1; vk < _pressed.Length; vk++)
        {
            short s = FrameNative.GetAsyncKeyState(vk);
            bool down = s < 0;
            if (opening) { _pressed[vk] = false; _heldAtOpen[vk] = down; continue; }
            if (_heldAtOpen[vk]) { _heldAtOpen[vk] = down; continue; }      // the press that opened it, still held or just let go
            if (!down && (s & 1) == 0) continue;
            if (!FrontHold.IsButton(vk)) _pressed[vk] = true;
            else if (!_clicked) _clicked = FrameNative.GetCursorPos(out var at) && !Inside(at);
        }
        if (!opening) ReadFirstClicks();
    }

    /// A press is noted before any window hears of it, so a front lost to a click always finds it here.
    void ReadFirstClicks()
    {
        while (!_clicked && _first?.Next(out var at) == true) _clicked = !Inside(at);
        if (_clicked) FirstClicksDone();
    }

    void FirstClicksDone() { _first?.Stop(); _first = null; }

    bool Inside(Win32.POINT at)
    {
        FrameNative.GetWindowRect(_hwnd, out var w);
        return at.X >= w.Left && at.X < w.Right && at.Y >= w.Top && at.Y < w.Bottom;
    }

    /// The search line has the keyboard whenever the launcher is in front (LAU-046). That takes two things: the cursor (XAML's
    /// focus) and Windows' own keyboard focus on the window XAML reads its keys from (<see cref="KeysToTheLine"/>). With a
    /// game in front Windows gives the front only on the second ask, long after XAML gave the line its cursor, so the
    /// cursor alone says nothing: the window was in front, the line had its cursor, and neither a letter nor Escape reached
    /// it. Looked at on the show, when the line is loaded, when the window is activated, at the first look, after every ask and
    /// when it comes back or arrives late; nothing is done, or said, while both are right.
    void LineTakesKeys(string when)
    {
        if (!_shown || (_ctx.Test && !_keys)) return;
        if (_q.FocusState == Microsoft.UI.Xaml.FocusState.Unfocused)
        {
            if (!_q.Focus(Microsoft.UI.Xaml.FocusState.Programmatic)) { _ctx.Log.Line("the search line cannot take the cursor yet (" + when + ")"); return; }
            _ctx.Log.Line("the search line took the cursor (" + when + ")");
        }
        KeysToTheLine(when);
    }

    /// The window was activated: the cursor now, Windows' focus once this turn is over (Windows is still handing the focus
    /// round while it tells the window so).
    void LineTakesKeysOnActivated()
    {
        if (!_shown || (_ctx.Test && !_keys)) return;
        if (_q.FocusState == Microsoft.UI.Xaml.FocusState.Unfocused) _q.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        long open = _openTs;
        _ctx.Dispatcher.PostUi("launcher keys", () => { if (open == _openTs) LineTakesKeys("the window was activated"); });
    }

    /// Windows' half (the shared rule, KeysHome); the cursor again when it moved, because XAML may have dropped it.
    void KeysToTheLine(string when)
    {
        if (Mantle.App.Shell.Windowing.KeysHome.Bring(_hwnd, "the search line") is not { } said) return;
        if (_q.FocusState == Microsoft.UI.Xaml.FocusState.Unfocused) _q.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        _ctx.Log.Line(said + " (" + when + ")");
    }

    /// Windows says the window is no longer the active one (LAU-025). Another app's window in front: looked at now. This one
    /// still, one of Mantle's own, or none: when this turn is over, and for a moment after it. A window Mantle makes takes the
    /// front for a moment and gives it back in the same call (the top bar, made again when a game ends, closed the launcher
    /// that way and left the user's typing to the game), and an app that takes the front can be told so after this window is.
    void Blurred()
    {
        if (_noKeyboard != null) return;
        double ms = OpenForMs;
        _ctx.Log.Line($"the front was lost {ms:0} ms after the open");
        _lost = true;
        _lostMs = ms;
        ReadFirstClicks();
        _watchMs = Math.Max(_watchMs, ms + AfterLossMs);
        if (Whose(Win32.GetForegroundWindow()) == FrontIs.Other) { Look(); return; }
        long open = _openTs;
        if (!_ctx.Dispatcher.PostUi("launcher focus", () => { if (_shown && open == _openTs) Look(); })) Hide("blur");
    }

    void KeyboardRefused(string? why)
    {
        _kbPoll = _ctx.Dispatcher.CreateTimer();
        _kbPoll.Interval = TimeSpan.FromMilliseconds(KeyboardWatchMs);
        _kbPoll.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (Win32.GetForegroundWindow() == _hwnd) { KeyboardArrived(); LineTakesKeys("it came in front late"); }   // a click can bring it in front with no Activated: it was already its thread's active window
        };
        _kbPoll.Start();
        // the bar pop-ups' watch hears every press; a look at the buttons now and then missed one another program had read
        _outside ??= new PopupWatch(_ctx.Dispatcher, PressedAt, () => { if (_shown && _noKeyboard != null) Hide("Esc"); }, _ctx.Log.Line);
        _outside.Arm(_hwnd);
        _noKeyboard = LauncherWords.NoKeyboard(why, watching: true);
        _ctx.Log.Line("no keyboard: " + (why ?? "Windows kept it on the app in front") + "; a click outside or Esc closes it");
        Footer();
    }

    void PressedAt(string button, Win32.POINT at)
    {
        if (!_shown || _noKeyboard == null) return;
        if (!Inside(at)) Hide("a click outside");
    }

    /// The window was activated (a click in it, or Windows gave it late): the note goes and the watch stops (LAU-024).
    void KeyboardArrived()
    {
        if (_noKeyboard == null || Win32.GetForegroundWindow() != _hwnd) return;   // active, but not in front yet: the watch sees it come
        KeyboardDone();
        _had = true;
        _ctx.Log.Line("the keyboard arrived");
        _q.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        Footer();
    }

    void KeyboardDone()
    {
        _kbTimer?.Stop(); _kbTimer = null;
        _kbPoll?.Stop(); _kbPoll = null;
        _outside?.Disarm();
        _noKeyboard = null;
    }

    /// The close: back to the window that had it, only while this one still holds it; not after a launch (the new app gets
    /// it) and not for a game (LAU-029/271). Windows' own taskbar is never handed it (it would come up over the bar).
    void KeyboardBack(string why, bool rest)
    {
        KeyboardDone();
        FirstClicksDone();
        IntPtr prev = _kbPrev;
        _kbPrev = IntPtr.Zero;
        if (rest || why == "launched" || prev == IntPtr.Zero || (_ctx.Test && !_keys)) return;
        if (Win32.GetForegroundWindow() == _hwnd) HandBack(prev, null);
    }

    /// `late`: why now, when it is not the close itself.
    void HandBack(IntPtr prev, string? late)
    {
        if (late != null) _ctx.Log.Line(late);
        if (!Win32.IsWindow(prev) || !Win32.IsWindowVisible(prev) || Win32.IsCloaked(prev)) { _ctx.Log.Line("the keyboard was not handed back: the window that had it is gone or hidden"); return; }
        if (Win32.ClassName(prev) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") { _ctx.Log.Line("the keyboard was not handed back: Windows' taskbar had it"); return; }
        _ctx.Log.Line(Win32.SetForegroundWindow(prev) ? "gave the keyboard back to the window that had it" : "Windows refused to hand the keyboard back to the window that had it");
    }

    // ------------------------------------------------------------------ Mantle's helper (LAU-080)

    /// The sidecar's status (set by App's launcher block); the rows' icons come from it.
    public static Func<PlatformStatus>? Helper { get; set; }
    static event Action? HelperMoved;
    public static void HelperChanged() => HelperMoved?.Invoke();

    LauncherLine? HelperLine()
    {
        if (_answers != null && Faked("helper") is { } f) return LauncherWords.Helper(Bool(f, "ok"), Bool(f, "starting"), Str(f, "reason"));
        return Helper?.Invoke() is { } s ? LauncherWords.Helper(s.Ready, s.State == PlatformState.Starting, s.Reason) : null;
    }

    // ------------------------------------------------------------------ the index's background rebuild (LAU-018)

    readonly IndexFreshen _fresh = new();
    DispatcherQueueTimerLike? _freshTimer;

    void Freshen()
    {
        if (!_fresh.Due(NowMs)) return;
        _freshTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, IndexFreshen.AfterMs, async () =>
        {
            _freshTimer = null;
            string before = IndexFreshen.Counts(_sources);
            var r = await Call("apps.index", new System.Text.Json.Nodes.JsonObject { ["refresh"] = true });
            if (!r.Ok) { _ctx.Log.Line("the index could not be rebuilt in the background: " + r.Error); return; }   // the rows there are still work
            if (Service is not { } svc || IndexFreshen.Counts(svc.Current.Sources) == before) return;
            _ctx.Log.Line("the index changed" + (_shown ? "; searched again" : ""));
            if (_shown) RunSearch(_q.Text, 0);
        });
    }

    // ------------------------------------------------------------------ the display (LAU-003/266)

    [System.Runtime.InteropServices.DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd, FrameNative.SubclassProc proc, UIntPtr id);
    FrameNative.SubclassProc? _dispProc;                                  // kept: comctl32 holds a bare pointer to it
    DispatcherQueueTimerLike? _dispTimer;

    void WatchDisplay()
    {
        HelperMoved += HelperNow;
        _dispProc = (h, msg, wp, lp, id, data) =>
        {
            if (msg is 0x007E or 0x02E0) _ctx.Dispatcher.TryEnqueue(() => Recentre(msg == 0x007E ? "the display changed" : "the scale changed"));
            return FrameNative.DefSubclassProc(h, msg, wp, lp);
        };
        FrameNative.SetWindowSubclass(_hwnd, _dispProc, new UIntPtr(0x4D4C), IntPtr.Zero);
    }

    void UnwatchDisplay()
    {
        HelperMoved -= HelperNow;
        FirstClicksDone();
        _dispTimer?.Stop();
        if (_dispProc != null) RemoveWindowSubclass(_hwnd, _dispProc, new UIntPtr(0x4D4C));
    }

    void HelperNow() { if (_shown) Footer(); }

    /// An open launcher goes to the middle of the main display as it is now: at once, and again when a burst has settled.
    /// A parked one is placed by its next open.
    void Recentre(string why)
    {
        if (!_shown) return;
        Glass(Place());
        _ctx.Log.Line("re-centred: " + why);
        _dispTimer?.Stop();
        _dispTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, 400, () => { _dispTimer = null; if (_shown) Glass(Place()); });
    }
}
