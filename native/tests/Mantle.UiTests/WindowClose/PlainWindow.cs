using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.WindowClose;

/// <summary>A plain window of the test's own, one flat colour, on a thread of its own. It can take the keyboard like any other
/// window, so when the window in front of it goes, Windows turns to this one and nothing else comes over it.
///
/// Where it stands is settled when it is made, and never asked for again: a test host without the foreground is told "done" by
/// SetWindowPos and nothing moves (<see cref="SayWhatMovingDoes"/> prints it; TopmostProbe.cs met the same). Made always-on-top,
/// it is over every ordinary window and over the always-on-top ones made before it; made ordinary, it comes in under the
/// window in front. After that it is only shown and hidden.</summary>
internal sealed class PlainWindow : IDisposable
{
    delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS { public uint style; public WndProc proc; public int clsExtra, wndExtra; public IntPtr inst, icon, cursor, brush; public string? menu; public string name; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClassW(string name, IntPtr inst);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] static extern IntPtr LoadCursorW(IntPtr inst, IntPtr name);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint bgr);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandleW(IntPtr name);

    const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x8, NoSizeMoveActivate = 0x0001 | 0x0002 | 0x0010, NoZOrder = 0x0004, Shown = 0x0040, Hidden = 0x0080, Asked = 0x8000 /* WM_APP */;

    readonly Thread _thread;
    readonly WndProc _proc;   // held: Windows calls it for as long as the window lives
    IntPtr _hwnd;
    Action? _asked;           // what the window's own thread is to do on Asked

    public IntPtr Hwnd => _hwnd;

    /// Runs once, on the window's own thread, while Windows tells it that it is no longer the active window: an app that is
    /// slow to answer that (a game that first gives the screen back).
    public Action? OnLeft;

    /// Made hidden, in physical pixels. Windows' own fade of a window that comes or goes is off: it is there, or it isn't.
    public PlainWindow(Color c, Rectangle r, bool topmost = false)
    {
        Host.Guard();
        _proc = Proc;
        using var made = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            IntPtr inst = GetModuleHandleW(IntPtr.Zero), brush = CreateSolidBrush((uint)(c.R | c.G << 8 | c.B << 16));
            string cls = "MantleTestPlain" + Guid.NewGuid().ToString("N")[..8];
            var wc = new WNDCLASS { proc = _proc, inst = inst, cursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512) /* IDC_ARROW: with none, the pointer of the window before stays */), brush = brush, name = cls };
            RegisterClassW(ref wc);
            _hwnd = CreateWindowExW(topmost ? WS_EX_TOPMOST : 0, cls, "", WS_POPUP, r.X, r.Y, r.Width, r.Height, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            int off = 1;
            if (_hwnd != IntPtr.Zero && DwmSetWindowAttribute(_hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref off, 4) is < 0 and int hr)
                Console.WriteLine($"CLOSE-PROBE the test's plain window keeps Windows' fade: refused (0x{hr:X8})");
            made.Set();
            if (_hwnd != IntPtr.Zero) while (GetMessageW(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(ref m);
            UnregisterClassW(cls, inst);
            DeleteObject(brush);
        }) { IsBackground = true, Name = "plain test window" };
        _thread.Start();
        Assert.IsTrue(made.Wait(5000) && _hwnd != IntPtr.Zero, "the test's own plain window could not be made");
    }

    IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l)
    {
        if (m == Asked) { Interlocked.Exchange(ref _asked, null)?.Invoke(); return IntPtr.Zero; }
        if (m == 0x0006 /* WM_ACTIVATE */ && (w.ToInt64() & 0xFFFF) == 0) Interlocked.Exchange(ref OnLeft, null)?.Invoke();
        if (m == Win32.WM_CLOSE) { DestroyWindow(h); return IntPtr.Zero; }
        if (m == 0x0002 /* WM_DESTROY */) PostQuitMessage(0);
        return DefWindowProcW(h, m, w, l);
    }

    /// Shown where it stands, taking no keyboard.
    public void Show() => Assert.IsTrue(SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, NoSizeMoveActivate | NoZOrder | Shown), "the test's plain window could not be shown");
    public void Hide() => SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, NoSizeMoveActivate | NoZOrder | Hidden);

    /// How Windows has it, for a message: no title.
    public string State()
    {
        DwmGetWindowAttribute(_hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, 4);
        return $"style 0x{GetWindowLongPtrW(_hwnd, -16).ToInt64():X8}, extended {Extended()}, {(Win32.IsWindowVisible(_hwnd) ? "visible" : "not visible")}, cloaked {cloaked}, at {Screenshot.ShotApp.RectOf(_hwnd)}";
    }

    /// <summary>What this PC does when it is asked to move a window of the test's in the z-order: to the always-on-top ones, from the
    /// window's own thread and from another, on a window that is up and as part of showing it; and under an older window. Small
    /// windows in a corner, one CLOSE-PROBE line each. It only prints: nothing here can fail a test.</summary>
    internal static void SayWhatMovingDoes()
    {
        try
        {
            IntPtr front = Win32.GetForegroundWindow();
            Console.WriteLine($"CLOSE-PROBE z-order: in front is {(front == IntPtr.Zero ? "no window" : $"{Win32.ClassOf(front)} ({(Win32.PidOf(front) == Environment.ProcessId ? "the test's" : "another program's")})")}; the test runs {(Environment.IsPrivilegedProcess ? "as administrator" : "without administrator rights")}");
            foreach (bool own in new[] { true, false })
                foreach (bool up in new[] { true, false })
                {
                    using var w = new PlainWindow(Color.Gray, new Rectangle(8, 8, 40, 40));
                    if (up) w.Show();
                    Console.WriteLine($"CLOSE-PROBE z-order: always-on-top asked from {(own ? "the window's own thread" : "another thread")}, {(up ? "window already up" : "shown by the same call")}: {w.Move(new IntPtr(-1), own)}");
                }
            using (var made = new PlainWindow(Color.Gray, new Rectangle(8, 8, 1, 1), topmost: true))
            {
                using var behind = new PlainWindow(Color.Gray, new Rectangle(8, 8, 40, 40));
                behind.Show();
                Console.WriteLine($"CLOSE-PROBE z-order: put behind a window made always-on-top (that one has {made.Extended()}): {behind.Move(made._hwnd, own: true)}");
                using (var made2 = new PlainWindow(Color.Gray, new Rectangle(8, 8, 1, 1), topmost: true))
                    Console.WriteLine($"CLOSE-PROBE z-order: put between two made always-on-top ({made2.Extended()}, {made.Extended()}, the later one {(ZOrder.IsAbove(made2._hwnd, made._hwnd) ? "over" : "under")} the other): {behind.Move(made2._hwnd, own: true)}");
                using var written = new PlainWindow(Color.Gray, new Rectangle(8, 8, 40, 40));
                SetWindowLongPtrW(written._hwnd, -20, new IntPtr(WS_EX_TOPMOST));
                string bit = written.Extended();
                written.Show();
                Console.WriteLine($"CLOSE-PROBE z-order: the bit written into a hidden window's style: {bit}, shown {written.Extended()}; then asked: {written.Move(new IntPtr(-1), own: true)}");
                using var owned = new PlainWindow(Color.Gray, new Rectangle(8, 8, 40, 40));
                owned.Show();
                SetWindowLongPtrW(owned._hwnd, -8 /* GWLP_HWNDPARENT */, made._hwnd);
                string own = owned.Extended(), top = owned.Move(IntPtr.Zero, own: true);
                SetWindowLongPtrW(owned._hwnd, -8, IntPtr.Zero);
                Console.WriteLine($"CLOSE-PROBE z-order: owned by a window made always-on-top: extended style {own}; then asked to the top: {top}; with no owner again {owned.Extended()}");
            }
            using var older = new PlainWindow(Color.Gray, new Rectangle(8, 8, 40, 40));
            using var newer = new PlainWindow(Color.Gray, new Rectangle(8, 8, 40, 40));
            older.Show();
            newer.Show();
            bool over = ZOrder.IsAbove(newer._hwnd, older._hwnd);
            string said = newer.Move(older._hwnd, own: true);
            Console.WriteLine($"CLOSE-PROBE z-order: under an older window: {said}; it was {(over ? "over" : "under")} that one and is {(ZOrder.IsAbove(newer._hwnd, older._hwnd) ? "over" : "under")} it now");
        }
        catch (Exception e) { Console.WriteLine("CLOSE-PROBE z-order: could not be tried: " + e.Message); }
    }

    string Move(IntPtr after, bool own)
    {
        string said = "its thread never got to it";
        void Do()
        {
            bool ok = SetWindowPos(_hwnd, after, 0, 0, 0, 0, NoSizeMoveActivate | Shown);
            int err = Marshal.GetLastWin32Error();
            said = $"returned {ok}, last error {err}, extended style straight after {Extended()}";
        }
        if (own)
        {
            var done = new ManualResetEventSlim();                         // not disposed: a late thread still sets it
            _asked = () => { try { Do(); } finally { done.Set(); } };
            Win32.PostMessageW(_hwnd, Asked, IntPtr.Zero, IntPtr.Zero);
            if (!done.Wait(3000)) return said;
        }
        else Do();
        Thread.Sleep(200);
        return $"{said}, 200 ms later {Extended()}";
    }
    string Extended() => $"0x{GetWindowLongPtrW(_hwnd, -20).ToInt64():X8}";

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) Win32.PostMessageW(_hwnd, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(3000);
    }
}
