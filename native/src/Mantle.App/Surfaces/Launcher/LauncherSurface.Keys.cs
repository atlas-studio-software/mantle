using System;
using Mantle.App.Native;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Frame;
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
    const int KeyboardCheckMs = 80, KeyboardSettleMs = 120, KeyboardWatchMs = 50;

    IntPtr _kbPrev;                                                       // the window in front when it was asked open; zero = none, or Mantle's own
    DispatcherQueueTimerLike? _kbTimer;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _kbPoll;
    PopupWatch? _outside;                                                 // presses and Esc anywhere, only while it has no keyboard
    string? _noKeyboard;                                                  // the note in the footer; null = it has the keyboard

    /// Before the show. True: a test asks for a Windows that refuses the keyboard ("keyboard" in its answers).
    bool KeyboardBefore()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        _kbPrev = pid == (uint)Environment.ProcessId ? IntPtr.Zero : fg;
        return _answers != null && Faked("keyboard") is { } k && !Bool(k, "ok");
    }

    /// 80 ms after the show: has it the keyboard? ONE retry if not, 120 ms to settle, then the verdict (LAU-022/268).
    void KeyboardCheck()
    {
        KeyboardDone();
        long open = _openTs;
        _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardCheckMs, () =>
        {
            _kbTimer = null;
            if (!_shown || open != _openTs) return;
            if (Win32.GetForegroundWindow() == _hwnd) { LineTakesKeys("80 ms after the show"); return; }
            bool refused = _answers != null && Faked("keyboard") is { } k && !Bool(k, "ok");
            string how = refused ? "Windows refused the foreground change" : Focus.Raise(_hwnd);
            if (!refused) LineTakesKeys("the second ask");                 // in this turn: the next key already finds the line
            _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardSettleMs, () =>
            {
                _kbTimer = null;
                if (!_shown || open != _openTs) return;
                if (Win32.GetForegroundWindow() == _hwnd) { _ctx.Log.Line("got the keyboard on the second ask"); LineTakesKeys("the second ask"); return; }
                KeyboardRefused(how.StartsWith("Windows", StringComparison.Ordinal) ? how : null);
            });
        });
    }

    /// The search line has the keyboard whenever the launcher is in front (LAU-046). That takes two things: the cursor (XAML's
    /// focus) and Windows' own keyboard focus on the window XAML reads its keys from (<see cref="KeysToTheLine"/>). With a
    /// game in front Windows gives the front only on the second ask, long after XAML gave the line its cursor, so the
    /// cursor alone says nothing: the window was in front, the line had its cursor, and neither a letter nor Escape reached
    /// it. Looked at on the show, when the line is loaded, when the window is activated, at both looks at the keyboard and
    /// when it arrives late; nothing is done, or said, while both are right.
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

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetFocus();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsChild(IntPtr parent, IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    const string InputClass = "InputSiteWindowClass";                      // the window under the content's site that gets its keys

    /// In front, Windows sends the keys to the window of this thread that has its focus. On the content's input window they
    /// reach the line; on any other (the frame round it, or none) they are lost. Read, and moved there only when it is not.
    void KeysToTheLine(string when)
    {
        if (Win32.GetForegroundWindow() != _hwnd) return;                   // not in front: the keys are another app's
        IntPtr site = FindWindowExW(_hwnd, IntPtr.Zero, Mantle.App.Shell.Hosting.EarlyClicks.SiteClass, null);
        IntPtr input = site == IntPtr.Zero ? IntPtr.Zero : FindWindowExW(site, IntPtr.Zero, InputClass, null);
        IntPtr to = input != IntPtr.Zero ? input : site, had = GetFocus();
        if (to == IntPtr.Zero) { _ctx.Log.Line("the window has no input window yet, so its keys have nowhere to go (" + when + ")"); return; }
        if (had == to || IsChild(to, had)) return;
        SetFocus(to);
        if (_q.FocusState == Microsoft.UI.Xaml.FocusState.Unfocused) _q.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        IntPtr now = GetFocus();
        string was = had == IntPtr.Zero ? "no window" : had == _hwnd ? "the launcher's frame" : "a " + Win32.ClassName(had);
        _ctx.Log.Line((now == to || IsChild(to, now) ? "the keys now go to the search line" : "the keys could not be sent to the search line") + "; " + was + " had them (" + when + ")");
    }

    /// The window lost the front (LAU-025). Another app's window has it: close. One of Mantle's own, or none: look again when
    /// this turn is over. A window Mantle makes takes the front for a moment and gives it back in the same call (the top bar,
    /// made again when a game ends, closed the launcher that way and left the user's typing to the game).
    void Blurred()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        if (fg != IntPtr.Zero && fg != _hwnd && pid != (uint)Environment.ProcessId) { Hide("blur"); return; }
        long open = _openTs;
        bool queued = _ctx.Dispatcher.PostUi("launcher focus", () =>
        {
            if (!_shown || open != _openTs) return;
            if (Win32.GetForegroundWindow() != _hwnd) { Hide("blur"); return; }
            _ctx.Log.Line("another of Mantle's windows took the front and gave it back: it stays");
            LineTakesKeys("the front came back");
        });
        if (!queued) Hide("blur");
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
        FrameNative.GetWindowRect(_hwnd, out var w);
        if (at.X < w.Left || at.X >= w.Right || at.Y < w.Top || at.Y >= w.Bottom) Hide("a click outside");
    }

    /// The window was activated (a click in it, or Windows gave it late): the note goes and the watch stops (LAU-024).
    void KeyboardArrived()
    {
        if (_noKeyboard == null) return;
        KeyboardDone();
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
        IntPtr prev = _kbPrev;
        _kbPrev = IntPtr.Zero;
        if (rest || why == "launched" || prev == IntPtr.Zero || (_ctx.Test && !_keys)) return;
        if (Win32.GetForegroundWindow() != _hwnd) return;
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
