using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Mantle.App.Surfaces.TopBar;

/// <summary>
/// --test only, a diagnosis (r3-all run 46513358930, TopBarMenuTests:83: the injected Down keys never reached the open
/// menu): every key the bar's root sees, handled or not (so a key OnKey drops is seen too), with where the XAML focus is,
/// whether a menu is open and which window is in front; and every activation change of the bar's window. Live runs log
/// none of it.
/// </summary>
internal sealed partial class TopBarSurface
{
    void TraceKeys()
    {
        _root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, e) => SawKey("PreviewKeyDown", e)), true);
        _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) => SawKey("KeyDown", e)), true);
        _root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) => SawKey("KeyUp", e)), true);
        _win.Activated += (_, e) => _ctx.Log.Line($"key trace: window {e.WindowActivationState}; in front: {InFront()}");
        Mantle.App.Shell.Windowing.KeyProbe.Install(_win, _hwnd, _root, "topbar");   // THROWAWAY
        _ctx.Log.Line("key trace: on (--test): every key the bar's root sees, handled or not");
    }

    void SawKey(string kind, KeyRoutedEventArgs e)
    {
        var f = _root.XamlRoot != null ? FocusManager.GetFocusedElement(_root.XamlRoot) as DependencyObject : null;
        _ctx.Log.Line($"key trace: {kind} {e.Key} (vk 0x{(int)e.Key:X2}) handled {(e.Handled ? "yes" : "no")}; from {Aid(e.OriginalSource as DependencyObject)}; " +
                      $"focus {Aid(f)}; menu {(_open == null ? "none" : "open")}; in front: {InFront()}");
    }

    /// The foreground window: the top bar, another Mantle window or another app's, with its pid, class and title.
    string InFront()
    {
        IntPtr fg = Mantle.App.Native.Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return "no window";
        Mantle.App.Native.Win32.GetWindowThreadProcessId(fg, out uint pid);
        string who = fg == _hwnd ? "the top bar" : pid == (uint)Environment.ProcessId ? "another Mantle window" : "another app's window";
        return $"{who} 0x{fg.ToInt64():X} (pid {pid}, class {Mantle.App.Native.Win32.ClassName(fg)}, '{Mantle.App.Native.Win32.WindowText(fg)}')";
    }
}
