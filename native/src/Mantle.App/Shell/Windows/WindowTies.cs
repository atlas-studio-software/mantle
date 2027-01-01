// WindowTies.cs - what a window's closing lets go of (lane n-mem).
//
// Windows' own objects behind a window (its AppWindow, its XamlRoot) are outside the garbage collector's sight: a handler on one of
// them holds what the handler holds, and that holds the window again, so a closed window stayed in memory for good with
// everything drawn in it (about 35 handles and 2 to 14 MB each time). Handlers put on through here come off when the window
// closes, and then the window lets go of its content and its backdrop too, off the screen: WindowFrame.Close has hidden it by then,
// and a window that something else closes (a second Alt+F4 while it fades) is hidden here first, or its bare frame would flash.
// UI thread only.
using System;
using System.Collections.Generic;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Mantle.App.Shell.Windowing;

internal sealed class WindowTies
{
    readonly Window _win;
    readonly string _kind;
    readonly IntPtr _hwnd;
    readonly List<Action> _off = new();

    /// <summary>Follows a window that was just made, until it closes.</summary>
    public WindowTies(Window win, string kind)
    {
        (_win, _kind, _hwnd) = (win, kind, WinRT.Interop.WindowNative.GetWindowHandle(win));
        Diagnostics.MemoryMeter.Made(kind, win);
        win.Closed += OnClosed;
        CaptionWatch.Watch(_hwnd);
        Activated((_, _) => CaptionWatch.Watch(_hwnd));
        Changed((_, e) => { if (e.DidPresenterChange) CaptionWatch.Watch(_hwnd); });   // back from full screen it has new ones
    }

    public void Activated(TypedEventHandler<object, WindowActivatedEventArgs> on) { _win.Activated += on; _off.Add(() => _win.Activated -= on); }
    public void Changed(TypedEventHandler<AppWindow, AppWindowChangedEventArgs> on) { var a = _win.AppWindow; a.Changed += on; _off.Add(() => a.Changed -= on); }
    public void Closing(TypedEventHandler<AppWindow, AppWindowClosingEventArgs> on) { var a = _win.AppWindow; a.Closing += on; _off.Add(() => a.Closing -= on); }
    /// <summary>On another screen, or Windows' scale changed. Known once the content is loaded.</summary>
    public void Screen(FrameworkElement root, TypedEventHandler<XamlRoot, XamlRootChangedEventArgs> on)
    {
        XamlRoot? x = null;
        RoutedEventHandler loaded = (_, _) => { if (x != null || root.XamlRoot is not { } now) return; x = now; x.Changed += on; };
        root.Loaded += loaded;
        _off.Add(() => { root.Loaded -= loaded; if (x != null) x.Changed -= on; x = null; });
    }

    /// <summary>What else comes off when it closes.</summary>
    public void Also(Action off) => _off.Add(off);

    void OnClosed(object sender, WindowEventArgs e)
    {
        _win.Closed -= OnClosed;
        foreach (var off in _off) Try(off);
        _off.Clear();
        Try(() => WindowFrame.Hide(_hwnd));
        // A window with the system's border and no title bar gets a hidden child window for its caption buttons, and that one outlives it
        // (16 drawing surfaces, 16 memory sections and a heap each time). Without the border Windows takes the child away again,
        // but not while a screen reader may still hold it: that would end Mantle (CaptionWatch.cs).
        if (CaptionWatch.MayGo(_hwnd)) Try(() => { if (_win.AppWindow?.Presenter is OverlappedPresenter { HasBorder: true } p) p.SetBorderAndTitleBar(false, false); });
        else Host.Log.Line($"window ties: {_kind}: a screen reader, or another program that reads windows, asked for its hidden caption buttons, so they stay until Mantle ends");
        Try(() => _win.SystemBackdrop = null);
        Try(() => _win.Content = null);
        Diagnostics.MemoryMeter.Closed(_win);
    }

    /// <summary>For a surface that keeps its last window's parts in fields until the next one is made: the parts let go of what is in them, so
    /// the pictures, rows and drawings go with the window. Emptied, not cleared, so a late answer finds a part it may still write to.</summary>
    public static void Empty(params ReadOnlySpan<UIElement?> parts)
    {
        foreach (var part in parts)
            switch (part)
            {
                case Panel p: p.Children.Clear(); break;
                case Border b: b.Child = null; break;
                case ContentControl c: c.Content = null; break;
            }
    }

    void Try(Action what)
    {
        try { what(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        { Host.Log.Line($"window ties: {_kind}: something was not let go of (0x{e.HResult:X8})"); }
    }
}
