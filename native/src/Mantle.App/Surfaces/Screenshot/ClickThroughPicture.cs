using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>
/// A picture on the screen that is only seen: no click, wheel or hover ever reaches it, in any app under it. For the shadow round
/// a window whose own shape ends at its edge: a WinUI window can let only its own thread's windows have the clicks on its empty
/// parts, a layered WS_EX_TRANSPARENT window lets everybody. It never takes the front or the keyboard and is in no window list.
/// UI thread only.
/// </summary>
internal sealed partial class ClickThroughPicture : IDisposable
{
    const uint GW_HWNDPREV = 3, ULW_ALPHA = 2, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80;
    const uint Keep = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE;

    IntPtr _h, _dc, _bmp, _old;
    int _w, _hgt, _x, _y;
    byte _alpha;
    bool _drawn;

    public ClickThroughPicture(string name)
    {
        const long ex = Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
        _h = CreateWindowExW((uint)ex, "Static", name, unchecked((uint)Win32.WS_POPUP), 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    public IntPtr Hwnd => _h;
    public bool Visible { get; private set; }

    /// <paramref name="px"/>: w x h premultiplied BGRA. Seen at the next <see cref="Put"/>.
    public bool Picture(byte[] px, int w, int h)
    {
        if (_h == IntPtr.Zero) return false;
        Free();
        var info = new BITMAPINFO { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        _dc = CreateCompatibleDC(IntPtr.Zero);
        if (_dc == IntPtr.Zero) return false;
        _bmp = CreateDIBSection(_dc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (_bmp == IntPtr.Zero || bits == IntPtr.Zero) { Free(); return false; }
        Marshal.Copy(px, 0, bits, w * h * 4);
        _old = SelectObject(_dc, _bmp);
        (_w, _hgt, _drawn) = (w, h, false);
        return true;
    }

    /// At this place (physical px), this strong (0 to 1), right under <paramref name="under"/>. False: Windows did not draw it.
    public bool Put(int x, int y, double alpha, IntPtr under)
    {
        if (_bmp == IntPtr.Zero) return false;
        byte a = (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        if (!_drawn || x != _x || y != _y || a != _alpha)
        {
            var at = new Win32.POINT { X = x, Y = y }; var size = new Win32.POINT { X = _w, Y = _hgt }; var from = default(Win32.POINT);
            var blend = new BLEND { Alpha = a, Format = 1 /* AC_SRC_ALPHA */ };
            if (!UpdateLayeredWindow(_h, IntPtr.Zero, ref at, ref size, _posedDc != IntPtr.Zero ? _posedDc : _dc, ref from, 0, ref blend, ULW_ALPHA)) return false;
            (_x, _y, _alpha, _drawn) = (x, y, a, true);
        }
        if (!Visible) { Visible = true; Win32.SetWindowPos(_h, under, 0, 0, 0, 0, Keep | SWP_SHOWWINDOW); }
        else Under(under);
        return true;
    }

    /// Whatever put the other window on top: it stays right under it. True: it had to be put back.
    public bool Under(IntPtr other)
    {
        if (!Visible || Win32.GetWindow(_h, GW_HWNDPREV) == other) return false;
        Win32.SetWindowPos(_h, other, 0, 0, 0, 0, Keep);
        return true;
    }

    public void Hide()
    {
        if (!Visible) return;
        Visible = false;
        Win32.SetWindowPos(_h, IntPtr.Zero, 0, 0, 0, 0, Keep | Win32.SWP_NOZORDER | SWP_HIDEWINDOW);
    }

    void Free()
    {
        FreePosed();
        if (_dc != IntPtr.Zero) { if (_old != IntPtr.Zero) SelectObject(_dc, _old); DeleteDC(_dc); }
        if (_bmp != IntPtr.Zero) DeleteObject(_bmp);
        _dc = _bmp = _old = IntPtr.Zero;
    }

    public void Dispose()
    {
        Visible = false;
        Free();
        if (_h != IntPtr.Zero) DestroyWindow(_h);
        _h = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public int Size, Width, Height; public short Planes, Bits; public int Compression, SizeImage, XPels, YPels, Used, Important, Color; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr screen, ref Win32.POINT at, ref Win32.POINT size, IntPtr dc, ref Win32.POINT from, uint key, ref BLEND blend, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
}
