using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.ScreenRec;

/// <summary>What recording's window (the control) is made of: a bare see-through topmost window, and opening the
/// saved file.</summary>
internal static class RecWindow
{
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);

    public static IntPtr Shape(Window win, ISurfaceContext ctx, bool noActivate)
    {
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        win.AppWindow.SetPresenter(p);
        win.AppWindow.IsShownInSwitchers = false;
        win.SystemBackdrop = new SeeThroughBackdrop(ctx.Log.Line);
        IntPtr h = WinRT.Interop.WindowNative.GetWindowHandle(win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(h, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(h, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        WindowKinds.Frameless(h);
        WindowKinds.StripFrame(h);
        long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_LAYERED | (noActivate ? Win32.WS_EX_NOACTIVATE : 0);
        if (Host.Quiet) ex |= Win32.WS_EX_TRANSPARENT;   // a quiet test window neither draws nor takes a click
        Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(ex));
        Win32.SetLayeredWindowAttributes(h, 0, (byte)(Host.Quiet ? 0 : 255), Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(h);
        return h;
    }

    /// <summary>Keep a window out of every capture, and read it back: a control that is in the recording must be said, not assumed.</summary>
    public static void HideFromCapture(IntPtr h, ISurfaceContext ctx)
    {
        // a test that wants a picture of the control says so
        if (ctx.Test && Environment.GetEnvironmentVariable("MANTLE_REC_TEST_SHOW") == "1") { ctx.Log.Line("test: the control is left in captures"); return; }
        FrameNative.SetWindowDisplayAffinity(h, FrameNative.WDA_EXCLUDEFROMCAPTURE);
        bool ok = GetWindowDisplayAffinity(h, out uint got) && got == FrameNative.WDA_EXCLUDEFROMCAPTURE;
        ctx.Log.Line(ok ? "the control is left out of captures" : $"Windows would not leave the control out of captures (affinity {got}): it may be seen in a screen recording");
    }

    /// <summary>Open the file, or show it in its folder. Null, or why not.</summary>
    public static string? Open(string path, bool folder)
    {
        try {
            ProcessStartInfo psi = folder
                ? new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"") { UseShellExecute = false }
                : new(path) { UseShellExecute = true };
            using Process? p = Process.Start(psi);
            return null;
        } catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) {
            return PlatformWords.Why(e);
        }
    }
}
