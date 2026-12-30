using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;

namespace Mantle.App.Surfaces.Screenshot;

// The same picture drawn smaller about a point and lower, for a window whose content scales as it comes and goes.
internal sealed partial class ClickThroughPicture
{
    IntPtr _posedDc, _posedBmp, _posedOld, _posedBits;

    /// Scaled about (cx, cy) and moved down, px of the picture; seen at the next <see cref="Put"/>. Scale 1 and 0 down is the
    /// picture itself. False: Windows did not draw it.
    public bool Pose(double scale, double cx, double cy, double down)
    {
        if (_bmp == IntPtr.Zero) return false;
        _drawn = false;
        if (Math.Abs(scale - 1) < 1e-4 && Math.Abs(down) < 0.05) { FreePosed(); return true; }
        if (_posedDc == IntPtr.Zero) {
            var info = new BITMAPINFO { Size = 40, Width = _w, Height = -_hgt, Planes = 1, Bits = 32 };
            _posedDc = CreateCompatibleDC(IntPtr.Zero);
            if (_posedDc == IntPtr.Zero) return false;
            _posedBmp = CreateDIBSection(_posedDc, ref info, 0, out _posedBits, IntPtr.Zero, 0);
            if (_posedBmp == IntPtr.Zero || _posedBits == IntPtr.Zero) { FreePosed(); return false; }
            _posedOld = SelectObject(_posedDc, _posedBmp);
        }
        GdiFlush();
        unsafe { new Span<byte>((void*)_posedBits, _w * _hgt * 4).Clear(); }
        int x0 = (int)Math.Round(cx - cx * scale), x1 = (int)Math.Round(cx + (_w - cx) * scale);
        int y0 = (int)Math.Round(cy - cy * scale + down), y1 = (int)Math.Round(cy + (_hgt - cy) * scale + down);
        return AlphaBlend(_posedDc, x0, y0, x1 - x0, y1 - y0, _dc, 0, 0, _w, _hgt, new BLEND { Alpha = 255, Format = 1 /* AC_SRC_ALPHA */ });
    }

    void FreePosed()
    {
        if (_posedDc != IntPtr.Zero) { if (_posedOld != IntPtr.Zero) SelectObject(_posedDc, _posedOld); DeleteDC(_posedDc); }
        if (_posedBmp != IntPtr.Zero) DeleteObject(_posedBmp);
        _posedDc = _posedBmp = _posedOld = _posedBits = IntPtr.Zero;
    }

    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, BLEND blend);
}
