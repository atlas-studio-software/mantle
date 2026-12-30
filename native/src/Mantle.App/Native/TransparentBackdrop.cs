// TransparentBackdrop.cs - a fully see-through window background, so the window can be bigger than
// the pill (room for the light theme's soft shadow above it and the 14 DIP lift below) and show
// nothing but the pill. WinUI 3 has no AllowsTransparency; a SystemBackdrop whose brush is a fully
// transparent system-compositor colour brush gives a per-pixel transparent window (the approach the
// WinUIEx library's TransparentTintBackdrop uses).
using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Native;

internal sealed partial class TransparentBackdrop : SystemBackdrop
{
    static Windows.UI.Composition.Compositor? s_compositor;
    static IntPtr s_dqController;   // kept for the life of the process

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        EnsureSystemDispatcherQueue();
        s_compositor ??= new Windows.UI.Composition.Compositor();
        target.SystemBackdrop = s_compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        target.SystemBackdrop = null;
        base.OnTargetDisconnected(target);
    }

    // A clear brush follows no backdrop configuration. WinUI's base handler throws when it is called with
    // no target, which happened on a theme change after a full GC and took the whole app down (found by the
    // osd-toasts lane, runs 42775032765..42779579180). Handle it here and never pass it on.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot) { }

    // The brush alone left the window painted white (light) / black (dark) on the runner (spike run 2):
    // the HWND's redirection surface is still erased with the theme colour under the XAML content.
    // Extending the DWM frame over the whole client area and erasing with black (alpha 0 in the
    // frame) makes those pixels see-through, so only what XAML draws shows.
    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int l, r, t, b; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);
    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Win32.RECT r);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr hdc, ref Win32.RECT r, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    static SubclassProc? s_subclass;   // kept alive: Windows calls it

    public static string MakeSeeThrough(IntPtr hwnd)
    {
        var m = new MARGINS { l = -1, r = -1, t = -1, b = -1 };
        int hr = DwmExtendFrameIntoClientArea(hwnd, ref m);
        return $"frame extended (hr 0x{hr:X8}), erase subclass {(Subclass(hwnd, IntPtr.Zero) ? "on" : "FAILED")}";
    }

    /// <summary>The same for a window that keeps the system's border (resize grips, shadow, round corners). The frame spread over the
    /// client area is no way there: for a window with a frame Windows draws it, one solid sheet in the caption's colour, and that
    /// was a white or black rectangle wherever the island was not (measured: a caption asked to be magenta made the sheet magenta).
    /// With no frame under it the window's own surface shows, and Windows takes that as solid too. So: the smallest frame that
    /// keeps the shadow, and "see-through by its own alpha" for a region outside the window, which is what makes Windows read the
    /// surface's alpha (0, from the black erase) without blurring anything. False = refused, with Windows' answer.</summary>
    public static bool MakeFramedSeeThrough(IntPtr hwnd, out int hr)
    {
        hr = ClearGround(hwnd);
        return Subclass(hwnd, new IntPtr(1)) && hr >= 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct BLURBEHIND { public uint flags; public int enable; public IntPtr region; public int onMaximized; }
    [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref BLURBEHIND b);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

    static int ClearGround(IntPtr hwnd)
    {
        var m = new MARGINS { l = 1, r = 1, t = 1, b = 1 };
        int hr = DwmExtendFrameIntoClientArea(hwnd, ref m);
        IntPtr outside = CreateRectRgn(-2, -2, -1, -1);
        var b = new BLURBEHIND { flags = 1 | 2 /* DWM_BB_ENABLE | DWM_BB_BLURREGION */, enable = 1, region = outside };
        int hr2 = DwmEnableBlurBehindWindow(hwnd, ref b);
        DeleteObject(outside);                                              // Windows keeps its own copy
        return hr < 0 ? hr : hr2;
    }

    /// <paramref name="framed"/>: 1 = ClearGround is this window's, and is done again when Windows forgets it.
    static bool Subclass(IntPtr hwnd, IntPtr framed)
    {
        s_subclass ??= (h, msg, wp, lp, id, data) => {
            // No non-client area at all: the client is the whole window. The presenter keeps putting
            // WS_DLGFRAME back (CI runs 1-2), which left a 3 px frame: the pill sat 3 px right and low
            // in UIA and the window edge drew a line. Answering WM_NCCALCSIZE with 0 removes it.
            if (msg == 0x0083 /* WM_NCCALCSIZE */ && wp != IntPtr.Zero) return IntPtr.Zero;
            if (msg == 0x0014 /* WM_ERASEBKGND */) {
                if (GetClientRect(h, out var rc)) FillRect(wp, ref rc, GetStockObject(4 /* BLACK_BRUSH */));
                return new IntPtr(1);
            }
            if (msg == 0x031E /* WM_DWMCOMPOSITIONCHANGED */ && data != IntPtr.Zero) ClearGround(h);   // Windows forgets both then
            return DefSubclassProc(h, msg, wp, lp);
        };
        return SetWindowSubclass(hwnd, s_subclass, new UIntPtr(1), framed);
    }

    // Windows.UI.Composition needs a Windows.System dispatcher queue on this thread; WinUI 3 only
    // creates its own (Microsoft.UI.Dispatching) one.
    [StructLayout(LayoutKind.Sequential)]
    struct DispatcherQueueOptions { public int dwSize; public int threadType; public int apartmentType; }
    [DllImport("CoreMessaging.dll")]
    static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

    static void EnsureSystemDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() != null || s_dqController != IntPtr.Zero) return;
        var o = new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2 /* current */, apartmentType = 2 /* STA */ };
        CreateDispatcherQueueController(o, out s_dqController);
    }
}
