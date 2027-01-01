using System.Runtime.InteropServices;
using System.Text;

namespace Mantle.UiTests;

/// <summary>The few Win32 calls the tests need to judge real window state (foreground, minimized, monitor).</summary>
internal static class Win32
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)]
    struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder b, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);

    public const uint WM_CLOSE = 0x0010;

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll", SetLastError = true)] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);

    /// <summary>BGRA bytes of a screen rectangle as DWM shows it (SRCCOPY | CAPTUREBLT: layered windows included). Windows can
    /// refuse a picture now and then; it is asked again, and a picture that never comes is a failure that says so, not a black one.</summary>
    public static byte[] Grab(int x, int y, int w, int h) =>
        TryGrab(x, y, w, h) ?? throw new InvalidOperationException($"Windows gave no picture of the screen at {x},{y} {w} x {h}, asked for half a second");

    /// <summary>The same, null when no picture came: for a thread that films, where a throw would end the whole run.</summary>
    public static byte[]? TryGrab(int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return new byte[w * h * 4];
        var t = System.Diagnostics.Stopwatch.StartNew();
        for (int refused = 0; ; refused++)
        {
            byte[]? px = GrabOnce(x, y, w, h, out string why);
            if (px != null && refused > 0) Console.WriteLine($"GRAB {x},{y} {w} x {h}: refused {refused} times, came after {t.ElapsedMilliseconds} ms");
            if (px != null) return px;
            if (refused == 0 || t.ElapsedMilliseconds > 500) Console.WriteLine($"GRAB {x},{y} {w} x {h}: refused at {DateTime.Now:HH:mm:ss.fff} ({why})");
            if (t.ElapsedMilliseconds > 500) return null;
            Thread.Sleep(4);
        }
    }

    static byte[]? GrabOnce(int x, int y, int w, int h, out string why)
    {
        IntPtr s = GetDC(IntPtr.Zero), m = CreateCompatibleDC(s), b = CreateCompatibleBitmap(s, w, h);
        why = s == 0 ? "no screen DC" : m == 0 ? "no memory DC" : b == 0 ? "no bitmap" : "";
        try
        {
            if (why.Length > 0) return null;
            IntPtr old = SelectObject(m, b);
            bool drawn = BitBlt(m, 0, 0, w, h, s, x, y, 0x00CC0020 | 0x40000000);
            int error = Marshal.GetLastPInvokeError();
            SelectObject(m, old);
            if (!drawn) { why = $"BitBlt, error {error}"; return null; }
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var bits = new byte[w * h * 4];
            int lines = GetDIBits(m, b, 0, (uint)h, bits, ref bi, 0);
            if (lines == h) return bits;
            why = $"GetDIBits gave {lines} of {h} lines";
            return null;
        }
        finally { if (b != 0) DeleteObject(b); if (m != 0) DeleteDC(m); if (s != 0) ReleaseDC(IntPtr.Zero, s); }
    }

    public static void DpiAware() => SetProcessDpiAwarenessContext(new IntPtr(-4));   // per-monitor v2: physical px

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder b, int n);
    public static string ClassOf(IntPtr h)
    {
        var b = new StringBuilder(256);
        GetClassNameW(h, b, b.Capacity);
        return b.ToString();
    }
    public static int PidOf(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return (int)pid; }

    public static string Title(IntPtr h)
    {
        var b = new StringBuilder(512);
        GetWindowTextW(h, b, b.Capacity);
        return b.ToString();
    }

    /// <summary>Visible top-level windows of a process, optionally only those with this exact title. <paramref name="hidden"/>: the
    /// hidden ones too (a panel that is kept after its close).</summary>
    public static List<IntPtr> WindowsOf(int pid, string? title = null, bool hidden = false)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint p);
            if (p == (uint)pid && (hidden || IsWindowVisible(h)) && (title == null || Title(h) == title)) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Every visible top-level window with a title (to close what a test opened).</summary>
    public static List<IntPtr> VisibleTitled()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (IsWindowVisible(h) && Title(h).Length > 0) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    public static RECT MonitorRect(IntPtr h)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromWindow(h, 2), ref mi);
        return mi.rcMonitor;
    }

    /// <summary>OS-managed auto-hide for the runner's own taskbar, so it never covers the bar the tests click.</summary>
    /// <paramref name="handOff"/> false: only the setting, nothing else (a test that sets up a taskbar kept up on purpose).
    public static void TaskbarAutoHide(bool on, bool handOff = true)
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = FindWindowW("Shell_TrayWnd", null), lParam = new IntPtr(on ? 1 : 2) };
        SHAppBarMessage(0x0000000A, ref d);
        // an auto-hidden taskbar still stays up while it holds the foreground (it gets it when the window in front goes
        // away) or the pointer rests on it (a click on the bar leaves it there): hand the foreground to the runner's
        // desktop and move the pointer off, so it drops off the bar (docs/lanes/flakes.md)
        if (!on || !handOff || d.hWnd == IntPtr.Zero) return;
        if (GetForegroundWindow() == d.hWnd) ZOrder.Foreground(FindWindowW("Progman", null));
        if (GetWindowRect(d.hWnd, out var r) && GetCursorPos(out var p) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom)
            SetCursorPos((r.Left + r.Right) / 2, r.Top / 2);
    }
    /// Windows' own "Automatically hide the taskbar" switch, read only.
    public static bool TaskbarOnAutoHide()
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return (SHAppBarMessage(0x00000004, ref d).ToInt64() & 1) != 0;
    }
    /// The runner's own taskbar is up: more than the strip of 2 px an auto-hidden one leaves is on the screen.
    public static bool TaskbarUp()
    {
        var h = FindWindowW("Shell_TrayWnd", null);
        return h != IntPtr.Zero && GetWindowRect(h, out var r) && MonitorRect(h).Bottom - r.Top > 4;
    }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    /// Whether this machine has a battery, read the way the bar reads it (BarWindow.Islands.cs IslandPower: BatteryFlag
    /// 128 = none, 255 = unknown, both "no battery"), with the words for an Assert.Inconclusive when it has none.
    public static (bool Has, string Why) Battery()
    {
        if (!GetSystemPowerStatus(out var p)) return (false, "Windows did not say whether there is a battery");
        if ((p.BatteryFlag & 128) != 0) return (false, "this machine reports no battery");
        if (p.BatteryFlag == 255) return (false, "Windows does not know whether there is a battery");
        return (true, "ok");
    }
}
