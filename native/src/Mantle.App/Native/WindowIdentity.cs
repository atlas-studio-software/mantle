using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;

namespace Mantle.App.Native;

/// <summary>A window's own picture and its own group on the taskbar and Mantle's bar (its AppUserModelID), so a pin of it and
/// its open window are one button. Used by Mantle Files and the task manager.</summary>
static class WindowIdentity
{
    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid iid, out IntPtr store);
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropValue { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Text; }

    /// <summary>Sets both. False = the icon file (icons\ next to the exe) is not there, for the window to say. Anything else that
    /// fails is logged: the window works without it.</summary>
    public static unsafe bool Set(AppWindow window, IntPtr hwnd, string iconFile, string appId, Action<string> log)
    {
        string icon = Path.Combine(AppContext.BaseDirectory, "icons", iconFile);
        bool there = File.Exists(icon);                                     // SetIcon says nothing when the file is not there
        try { if (there) window.SetIcon(icon); }
        catch (Exception e) { log($"the window's icon was not set ({e.GetType().Name})"); }
        int hr = SHGetPropertyStoreForWindow(hwnd, new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), out IntPtr store);
        if (hr >= 0 && store != IntPtr.Zero)
        {
            var key = new PropKey { Set = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), Id = 5 };   // PKEY_AppUserModel_ID
            var value = new PropValue { Type = 31, Text = Marshal.StringToCoTaskMemUni(appId) };
            var v = *(IntPtr**)store;
            hr = ((delegate* unmanaged<IntPtr, PropKey*, PropValue*, int>)v[6])(store, &key, &value);
            if (hr >= 0) hr = ((delegate* unmanaged<IntPtr, int>)v[7])(store);
            Marshal.FreeCoTaskMem(value.Text);
            ((delegate* unmanaged<IntPtr, uint>)v[2])(store);
        }
        if (hr < 0) log($"the window's taskbar identity was not set (0x{hr:X8})");
        return there;
    }
}
