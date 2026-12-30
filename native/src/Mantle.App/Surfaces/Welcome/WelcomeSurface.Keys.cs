using System;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Clipboard;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Welcome;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Mantle.App.Surfaces.Welcome;

/// <summary>
/// The welcome's keyboard: the page's keys (Core's <see cref="WelcomeFlow.Key"/>), a focus ring that shows only after a key was
/// used, and one second try for the keyboard when Windows did not give it. Refused again, a click in the card gives it.
/// </summary>
internal sealed partial class WelcomeSurface
{
    /// --test only: "1" lets a visible test window take the keyboard.
    public const string KeysEnv = "MANTLE_TEST_WELCOME_KEYS";
    const int KeyboardSettleMs = 120;

    bool _takeKeys, _ring;
    IntPtr _prev;
    DispatcherQueueTimerLike? _kbTimer;

    void KeysMode() => _takeKeys = !_ctx.Test || (!Mantle.App.Host.Quiet && Environment.GetEnvironmentVariable(KeysEnv) == "1");

    static bool Held(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!_shown) return;
        Ring(true);
        object? on = FocusManager.GetFocusedElement(_root.XamlRoot);
        if (e.Key is VirtualKey.Enter or VirtualKey.Space && on is ClipButton b)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) b.Run();                          // a held key presses once
            return;
        }
        string? key = e.Key switch
        {
            VirtualKey.Escape => "Escape", VirtualKey.Enter => "Enter",
            VirtualKey.Right => "ArrowRight", VirtualKey.Left => "ArrowLeft",
            VirtualKey.PageDown => "PageDown", VirtualKey.PageUp => "PageUp",
            _ => null,
        };
        if (key == null) return;                                           // Tab and the rest are Windows'
        bool alt = Held(VirtualKey.Menu), ctrl = Held(VirtualKey.Control), win = Held(VirtualKey.LeftWindows) || Held(VirtualKey.RightWindows);
        if (alt || ctrl || win) return;
        e.Handled = true;
        if (e.KeyStatus.WasKeyDown) return;
        Did(_flow.Key(key, alt, ctrl, win, on is ClipButton));
    }

    /// The ring: off until a key is used, off again on a click. Read by WinUI when the focus moves, so it is moved in place.
    void Ring(bool on)
    {
        if (_ring == on) return;
        _ring = on;
        foreach (var b in Buttons()) b.UseSystemFocusVisuals = on;
        if (on && _root.XamlRoot is { } x && FocusManager.GetFocusedElement(x) is ClipButton now) now.Focus(FocusState.Keyboard);
    }

    // ---- getting the keyboard, and giving it back ----

    void KeyboardBefore()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        _prev = pid == (uint)Environment.ProcessId ? IntPtr.Zero : fg;
    }

    void KeyboardCheck(int open, Action<bool, string?> verdict)
    {
        if (!_takeKeys) { verdict(true, null); return; }
        if (Win32.GetForegroundWindow() == _hwnd) { verdict(true, null); NextHasIt(open); return; }
        _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, WelcomeHost.FocusCheckMs, () =>
        {
            _kbTimer = null;
            if (!_shown || open != _seq) return;
            if (Win32.GetForegroundWindow() == _hwnd) { verdict(true, null); NextHasIt(open); return; }
            string said = Focus.Raise(_hwnd);
            _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardSettleMs, () =>
            {
                _kbTimer = null;
                if (!_shown || open != _seq) return;
                bool has = Win32.GetForegroundWindow() == _hwnd;
                if (has) NextHasIt(open);
                verdict(has, has ? null : said);
            });
        });
    }

    /// The keyboard on Next. A card not laid out yet refuses it without a word (a slow PC), so it is looked at again until
    /// one of its buttons has it, at most 3 s.
    void NextHasIt(int open, int left = 15)
    {
        if (!_shown || open != _seq || Win32.GetForegroundWindow() != _hwnd) return;
        if (_root.XamlRoot is { } x && FocusManager.GetFocusedElement(x) is ClipButton) return;
        FocusOn("next");
        if (left > 0) _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, WelcomeHost.FocusCheckMs, () => { _kbTimer = null; NextHasIt(open, left - 1); });
    }

    void KeyboardDone() { _kbTimer?.Stop(); _kbTimer = null; }

    /// Back to the window that had it, only while the welcome still holds it; never to Windows' own taskbar.
    void KeyboardBack()
    {
        KeyboardDone();
        IntPtr prev = _prev;
        _prev = IntPtr.Zero;
        if (prev == IntPtr.Zero || !_takeKeys || Win32.GetForegroundWindow() != _hwnd) return;
        if (!Win32.IsWindow(prev) || !Win32.IsWindowVisible(prev) || Win32.IsCloaked(prev) || Win32.ClassName(prev) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return;
        if (!Win32.SetForegroundWindow(prev)) _ctx.Log.Line("Windows refused to hand the keyboard back to the window that had it");
    }

    // ---- moving the card by its head (Electron's card drags by any empty spot of it) ----

    (int X, int Y, int L, int T)? _drag;

    void DragStart(object sender, PointerRoutedEventArgs e)
    {
        Ring(false);
        var at = e.GetCurrentPoint(_panelGrid);
        if (!_shown || !at.Properties.IsLeftButtonPressed || at.Position.Y > DragH || OnButton(e.OriginalSource)) return;
        if (!FrameNative.GetCursorPos(out var c) || !FrameNative.GetWindowRect(_hwnd, out var w) || !_panelGrid.CapturePointer(e.Pointer)) return;
        _drag = (c.X, c.Y, w.Left, w.Top);
    }

    void DragMove(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not { } d || !FrameNative.GetCursorPos(out var c)) return;
        int x = d.L + c.X - d.X, y = d.T + c.Y - d.Y;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Glass(x / _scale + Room.Left - _at.X, y / _scale + Room.Top - _at.Y);
    }

    void DragEnd(object sender, PointerRoutedEventArgs e) => _drag = null;

    static bool OnButton(object? from)
    {
        for (var o = from as DependencyObject; o != null; o = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o)) if (o is ClipButton) return true;
        return false;
    }
}
