using System;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Launcher;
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
        if (!_refuseKeys && Win32.GetForegroundWindow() == _hwnd) { FocusNow(); verdict(true); return; }
        _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardCheckMs, () =>
        {
            _kbTimer = null;
            if (!_shown || open != _seq) return;
            if (Win32.GetForegroundWindow() == _hwnd) { FocusNow(); verdict(true); return; }
            if (!_refuseKeys) Focus.Raise(_hwnd);
            _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardSettleMs, () =>
            {
                _kbTimer = null;
                if (!_shown || open != _seq) return;
                bool has = Win32.GetForegroundWindow() == _hwnd;
                if (has) FocusNow(); else Refused();
                verdict(has);
            });
        });
    }

    void Refused()
    {
        static bool Down(int vk) => (FrameNative.GetAsyncKeyState(vk) & 0x8001) != 0;
        var watch = new OutsideWatch(Down(1), Down(2), Down(4), Down(0x1B));
        _noKeyboard = true;
        Redraw();
        _kbPoll = _ctx.Dispatcher.CreateTimer();
        _kbPoll.Interval = TimeSpan.FromMilliseconds(KeyboardWatchMs);
        _kbPoll.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (Win32.GetForegroundWindow() == _hwnd) { KeyboardArrived(); return; }
            FrameNative.GetCursorPos(out var c);
            FrameNative.GetWindowRect(_hwnd, out var w);
            bool inside = c.X >= w.Left && c.X < w.Right && c.Y >= w.Top && c.Y < w.Bottom;
            if (watch.Tick(Down(1), Down(2), Down(4), Down(0x1B), inside) is { } close) Close(close == "Esc" ? "esc" : "blur");
        };
        _kbPoll.Start();
    }

    void KeyboardArrived()
    {
        FocusNow();
        if (!_noKeyboard) return;
        KeyboardDone();
        Redraw();
        _ctx.Log.Line("the keyboard arrived");
    }

    void KeyboardDone()
    {
        _kbTimer?.Stop(); _kbTimer = null;
        _kbPoll?.Stop(); _kbPoll = null;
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

    /// The question's own answer first, else the chosen row.
    void FocusNow()
    {
        if (!_takeKeys || _refuseKeys || !_shown || _win == null) return;
        if (_phase == "confirm") { _keep.Focus(FocusState.Programmatic); return; }
        foreach (var r in _rows) if (r.Id == _sel) r.Focus(FocusState.Programmatic);
    }
}
