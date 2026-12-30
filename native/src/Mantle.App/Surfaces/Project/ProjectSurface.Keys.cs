using System;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Clipboard;
using Mantle.App.Surfaces.Launcher;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Mantle.App.Surfaces.Project;

/// <summary>
/// The pop-up's keyboard: its keys, and getting the keyboard at all. Windows may refuse a window the foreground, so 80 ms
/// after it came up it is checked, asked for once more, and checked again; still refused, the pop-up says so, and then Esc
/// and a click outside are watched for so it never stays. Closed, it hands the keyboard back to the window that had it.
/// </summary>
internal sealed partial class ProjectSurface
{
    /// --test only: "1" lets a visible test pop-up take the keyboard, "refused" plays Windows refusing it.
    public const string KeysEnv = "MANTLE_TEST_PROJECT_KEYS";
    const int KeyboardCheckMs = 80, KeyboardSettleMs = 120, KeyboardWatchMs = 50;
    const string NoKeyboard = "Windows did not give this the keyboard. Click a choice, or click here first.";

    bool _takeKeys, _refuseKeys, _noKeyboard;
    IntPtr _prev;
    DispatcherQueueTimerLike? _kbTimer;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _kbPoll;
    PopupWatch? _outside;

    void KeysMode()
    {
        string? keys = _ctx.Test && !Mantle.App.Host.Quiet ? Environment.GetEnvironmentVariable(KeysEnv) : null;
        _takeKeys = !_ctx.Test || keys is "1" or "refused";
        _refuseKeys = keys == "refused";
    }

    // ---- the keys (ui/project/project.js) ----

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!_shown) return;
        bool again = e.KeyStatus.WasKeyDown, asking = _phase == "confirm";
        switch (e.Key)
        {
            case VirtualKey.Escape:
                if (!again) { if (asking) Finish(false); else Close("esc"); }
                break;
            case VirtualKey.Down or VirtualKey.Right when !asking: Move("step", 1); break;
            case VirtualKey.Up or VirtualKey.Left when !asking: Move("step", -1); break;
            case VirtualKey.Home when !asking: Move("to", "home"); break;
            case VirtualKey.End when !asking: Move("to", "end"); break;
            case VirtualKey.Enter or VirtualKey.Space:
                if (again) break;                                          // the key that opened or picked, still held
                object? on = FocusManager.GetFocusedElement(_root.XamlRoot);
                if (asking) { if (ReferenceEquals(on, _revert)) Finish(false); else Finish(true); }
                else if (ReferenceEquals(on, _cast)) CastNow();
                else if (_sel is { } id) Pick(id);
                break;
            default: return;                                               // Tab and the rest are Windows'
        }
        e.Handled = true;
    }

    void Move(string how, JsonNode to) { if (_phase == "choose") _ = _ctx.CallAsync("project.move", new JsonObject { [how] = to }); }

    // ---- the keyboard itself ----

    void KeyboardBefore()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        _prev = pid == (uint)Environment.ProcessId ? IntPtr.Zero : fg;
    }

    void KeyboardCheck(int open, Action<bool> verdict)
    {
        if (!_takeKeys) { verdict(true); return; }                         // not asked for (test): nothing to say
        if (!_refuseKeys && Win32.GetForegroundWindow() == _hwnd) { FocusUnlessMoved(); verdict(true); return; }
        _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardCheckMs, () =>
        {
            _kbTimer = null;
            if (!_shown || open != _seq) return;
            if (Win32.GetForegroundWindow() == _hwnd) { FocusUnlessMoved(); verdict(true); return; }
            if (!_refuseKeys) Focus.Raise(_hwnd);
            _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardSettleMs, () =>
            {
                _kbTimer = null;
                if (!_shown || open != _seq) return;
                bool has = Win32.GetForegroundWindow() == _hwnd;
                if (has) FocusUnlessMoved(); else Refused();
                verdict(has);
            });
        });
    }

    void Refused()
    {
        _noKeyboard = true;
        Redraw();
        _kbPoll = _ctx.Dispatcher.CreateTimer();
        _kbPoll.Interval = TimeSpan.FromMilliseconds(KeyboardWatchMs);
        _kbPoll.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (Win32.GetForegroundWindow() == _hwnd) { KeyboardArrived(); _front?.Look(); }
        };
        _kbPoll.Start();
        // the bar pop-ups' own watch: it hears every press. A look at the buttons now and then misses a click shorter than the
        // gap when another program has read that button in between, and the pop-up stayed with nobody to close it
        _outside ??= new PopupWatch(_ctx.Dispatcher, PressedAt, () => { if (_shown && _noKeyboard) Close("esc"); }, _ctx.Log.Line);
        _outside.Arm(_hwnd);
    }

    void PressedAt(string button, Win32.POINT at)
    {
        if (!_shown || !_noKeyboard) return;
        FrameNative.GetWindowRect(_hwnd, out var w);
        if (at.X < w.Left || at.X >= w.Right || at.Y < w.Top || at.Y >= w.Bottom) Close("blur");
    }

    void KeyboardArrived()
    {
        FocusUnlessMoved();
        if (!_noKeyboard) return;
        KeyboardDone();
        Redraw();
        _ctx.Log.Line("the keyboard arrived");
    }

    void KeyboardDone()
    {
        _kbTimer?.Stop(); _kbTimer = null;
        _kbPoll?.Stop(); _kbPoll = null;
        _outside?.Disarm();
        _noKeyboard = false;
    }

    /// Back to the window that had it, only while the pop-up still holds it; never to Windows' own taskbar.
    void KeyboardBack()
    {
        KeyboardDone();
        IntPtr prev = _prev;
        _prev = IntPtr.Zero;
        if (prev == IntPtr.Zero || !_takeKeys || Win32.GetForegroundWindow() != _hwnd) return;
        if (!Win32.IsWindow(prev) || !Win32.IsWindowVisible(prev) || Win32.IsCloaked(prev) || Win32.ClassName(prev) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return;
        if (!Win32.SetForegroundWindow(prev)) _ctx.Log.Line("Windows refused to hand the keyboard back to the window that had it");
    }

    object? _focusAtOpen;   // a button that has the focus as the pop-up opens (its first FocusNow was refused) is not the user's choice

    /// Once the window has the keyboard: not when the user is on one of its buttons already (Cast, Revert), whose place an
    /// Enter would then miss. Only the chosen row is a tab stop, so a row never counts as moved on.
    void FocusUnlessMoved()
    {
        if (_win != null && _root.XamlRoot is { } xr && FocusManager.GetFocusedElement(xr) is ClipButton on && !ReferenceEquals(on, _focusAtOpen)) return;
        FocusNow();
    }

    /// The question's own answer first, else the chosen row.
    void FocusNow()
    {
        if (!_takeKeys || _refuseKeys || !_shown || _win == null) return;
        if (_phase == "confirm") { _keep.Focus(FocusState.Programmatic); return; }
        foreach (var r in _rows) if (r.Id == _sel) r.Focus(FocusState.Programmatic);
    }
}
