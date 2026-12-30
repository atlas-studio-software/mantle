using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.WindowClose;

/// <summary>A plain window of the test's own, one flat colour, on a thread of its own. It can take the keyboard like any other
/// window, so when the window in front of it goes, Windows turns to this one and nothing else comes over it.</summary>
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
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint bgr);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandleW(IntPtr name);

    const uint WS_POPUP = 0x80000000, NoSizeMoveActivate = 0x0001 | 0x0002 | 0x0010, Show = 0x0040, Hidden = 0x0080;

    readonly Thread _thread;
    readonly WndProc _proc;   // held: Windows calls it for as long as the window lives
    IntPtr _hwnd;

    public IntPtr Hwnd => _hwnd;

    /// Made hidden, in physical pixels.
    public PlainWindow(Color c, Rectangle r)
    {
        Host.Guard();
        _proc = Proc;
        using var made = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            IntPtr inst = GetModuleHandleW(IntPtr.Zero), brush = CreateSolidBrush((uint)(c.R | c.G << 8 | c.B << 16));
            string cls = "MantleTestPlain" + Guid.NewGuid().ToString("N")[..8];
            var wc = new WNDCLASS { proc = _proc, inst = inst, brush = brush, name = cls };
            RegisterClassW(ref wc);
            _hwnd = CreateWindowExW(0, cls, "", WS_POPUP, r.X, r.Y, r.Width, r.Height, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            made.Set();
            if (_hwnd != IntPtr.Zero) while (GetMessageW(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(ref m);
            UnregisterClassW(cls, inst);
            DeleteObject(brush);
        }) { IsBackground = true, Name = "plain test window" };
        _thread.Start();
        Assert.IsTrue(made.Wait(5000) && _hwnd != IntPtr.Zero, "the test's own plain window could not be made");
    }

    static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l)
    {
        if (m == Win32.WM_CLOSE) { DestroyWindow(h); return IntPtr.Zero; }
        if (m == 0x0002 /* WM_DESTROY */) PostQuitMessage(0);
        return DefWindowProcW(h, m, w, l);
    }

    /// Shown right behind `front`, which keeps the keyboard.
    public void Behind(IntPtr front) => Assert.IsTrue(SetWindowPos(_hwnd, front, 0, 0, 0, 0, NoSizeMoveActivate | Show), "the test's plain window could not be put behind the one under test");
    /// Shown over everything, taking no keyboard.
    public void OnTop() => Assert.IsTrue(SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NoSizeMoveActivate | Show), "the test's plain window could not be put on top");
    public void Hide() => SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, NoSizeMoveActivate | 0x0004 | Hidden);

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) Win32.PostMessageW(_hwnd, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(3000);
    }
}
