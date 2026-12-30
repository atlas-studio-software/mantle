using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.Core.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App.Surfaces.Osd;

/// <summary>
/// A CSS <c>box-shadow</c> list drawn exactly as Chromium means it, into a bitmap: each layer is the element's rounded
/// rectangle moved by (dx, dy), grown by spread (radius + spread, never below 0), blurred by a Gaussian of
/// sigma = blur / 2 (the CSS rule), all in the layer's colour; layers over each other (the first on top); and nothing
/// under the element itself (a box-shadow is clipped to outside its border box).
/// </summary>
/// <remarks>
/// Why not Composition's DropShadow (the bar's road): its BlurRadius is not CSS's blur. Measured on the OSD pairs
/// (run 42767286777, vol-62-light): the CSS 28 px layer showed as a hard, dark band under the pill, 0x13-0x18 darker
/// than the desktop all the way to the window's edge, where Chromium's is down to 0x02. A bitmap of the real formula
/// is a few ms once per size and theme, and matches. Shared by the OSD and the toast cards (lane native-osd-toasts).
/// </remarks>
internal static class CssShadow
{
    /// One layer: offset, blur, spread in DIP; its colour (straight alpha 0-1).
    public readonly record struct Layer(double Dx, double Dy, double Blur, double Spread, byte R, byte G, byte B, double A);

    /// One element (DIP, in the bitmap's space) with its corner radius.
    public readonly record struct Box(double X, double Y, double W, double H, double Radius);

    /// glass-light.css light --lg-shadow: 0 1px 1px rgba(14,18,38,.05), 0 10px 28px -12px rgba(14,18,38,.22), 0 26px 56px -28px rgba(14,18,38,.30).
    public static readonly Layer[] LightLg =
    {
        new(0, 1, 1, 0, 14, 18, 38, .05),
        new(0, 10, 28, -12, 14, 18, 38, .22),
        new(0, 26, 56, -28, 14, 18, 38, .30),
    };

    /// glass-light.css dark --lg-drop-dn: 0 2px 6px rgba(0,0,0,.30), 0 12px 32px rgba(0,0,0,.32).
    public static readonly Layer[] DarkDropDn =
    {
        new(0, 2, 6, 0, 0, 0, 0, .30),
        new(0, 12, 32, 0, 0, 0, 0, .32),
    };

    /// The layers round every box (w x h physical px, <paramref name="scale"/> px per DIP) into <paramref name="px"/>
    /// (w x h x 4 bytes or more), on ANY thread and never on the UI thread: the three Gaussians are plain arithmetic, and
    /// they held it for ~0.8 s at start on a CI runner (lane native-r8-startup). The bitmap is then made there with
    /// <see cref="FromPixels"/>; <see cref="Later"/> is both, for a picture nobody keeps.
    /// <remarks>
    /// No garbage: the working planes are unmanaged memory, freed before return, and the BGRA bytes go through a rented
    /// or kept buffer. The first version allocated ~90 bytes per pixel on the managed heap (about 9 MB per OSD size, more
    /// per toast card), which brought the first full garbage collection to the first seconds of a run; after a full
    /// collection a theme change stopped Mantle (see SeeThroughBackdrop: the windows' backdrop handler is then called
    /// with no target; CI run 42777700651 forced one collection with no shadow code and crashed 4 of 4).
    /// </remarks>
    public static void Into(byte[] px, int w, int h, double scale, IReadOnlyList<Box> boxes, IReadOnlyList<Layer> layers)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        Pixels(w, h, scale, boxes, layers, px.AsSpan(0, w * h * 4));
    }

    /// The bitmap of pixels made by <see cref="Into"/> (UI thread): one copy.
    public static WriteableBitmap FromPixels(byte[] px, int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("shadows", new WriteableBitmap(w, h));
        px.CopyTo(0, bmp.PixelBuffer, 0, w * h * 4);
        bmp.Invalidate();
        return bmp;
    }

    /// <summary>The picture, drawn on a pool thread and handed to <paramref name="landed"/> on the UI thread: the bitmap, or
    /// null and why it could not be drawn. The caller asks itself there whether it still wants this one.</summary>
    /// <param name="what">What the picture is for ("the desktop menu's shadow"), as the exit gate's log names it.</param>
    /// <param name="within">The window the picture is seen in, in the picture's space, when it is too small for the whole shadow
    /// (see <see cref="Fade"/>).</param>
    public static void Later(DispatcherQueue q, string what, int w, int h, double scale, Box[] boxes, Layer[] layers, Action<WriteableBitmap?, string> landed, Box? within = null)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        _ = Task.Run(() =>
        {
            byte[]? px = null;
            string why = "";
            try { px = ArrayPool<byte>.Shared.Rent(w * h * 4); Into(px, w, h, scale, boxes, layers); if (within is { } win) Fade(px, w, h, scale, boxes[0], win); }
            catch (Exception e) { why = PlatformWords.Why(e); }
            q.PostUi(what, () =>
            {
                var bmp = why.Length == 0 ? FromPixels(px!, w, h) : null;
                if (px != null) ArrayPool<byte>.Shared.Return(px);
                landed(bmp, why);
            });
        });
    }

    /// A shadow that is wider than the room its window has round the panel would stop there in a straight line: it goes down
    /// to nothing between the panel's edge and the window's instead, on each side by the room there is.
    static void Fade(byte[] px, int w, int h, double scale, Box panel, Box window)
    {
        static double[] Line(int n, double scale, double from, double size, double wfrom, double wsize)
        {
            var k = new double[n];
            for (int i = 0; i < n; i++)
            {
                double at = (i + .5) / scale, near = from - at, far = at - (from + size);
                double t = near > 0 ? near / Math.Max(1, from - wfrom) : far > 0 ? far / Math.Max(1, wfrom + wsize - from - size) : 0;
                t = Math.Min(1, t);
                k[i] = 1 - t * t * (3 - 2 * t);
            }
            return k;
        }
        double[] kx = Line(w, scale, panel.X, panel.W, window.X, window.W), ky = Line(h, scale, panel.Y, panel.H, window.Y, window.H);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double k = kx[x] * ky[y];
                if (k >= 1) continue;
                int i = (y * w + x) * 4;   // premultiplied: all four alike
                for (int c = 0; c < 4; c++) px[i + c] = (byte)Math.Round(px[i + c] * k);
            }
    }

    /// How long a shadow that comes after its panel takes to come in: about the panel's own fade.
    public const int ArriveMs = 120;

    /// A shadow whose panel is on the screen already comes in with a short fade instead of standing there from one frame to
    /// the next. Opacity only, so it is the same with Windows' animation effects off. The picture's own visual: whatever
    /// moves or fades the panel is on an element above it.
    public static void Arrive(Image picture)
    {
        var v = ElementCompositionPreview.GetElementVisual(picture);
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.Duration = TimeSpan.FromMilliseconds(ArriveMs);
        a.InsertKeyFrame(0, 0);
        a.InsertKeyFrame(1, 1, v.Compositor.CreateLinearEasingFunction());
        v.StartAnimation("Opacity", a);
    }

    /// The premultiplied BGRA pixels (w x h) into px: the planes live in one unmanaged block.
    static unsafe void Pixels(int w, int h, double scale, IReadOnlyList<Box> boxes, IReadOnlyList<Layer> layers, Span<byte> px)
    {
        int n = w * h;
        const int Planes = 7;   // a r g b (the stack), m (a layer), t (the blur's pass), inside
        double* block = (double*)NativeMemory.AllocZeroed((nuint)n * Planes, (nuint)sizeof(double));
        try
        {
            var a = new Span<double>(block, n); var r = new Span<double>(block + n, n); var g = new Span<double>(block + 2 * n, n);
            var b = new Span<double>(block + 3 * n, n); var m = new Span<double>(block + 4 * n, n); var t = new Span<double>(block + 5 * n, n);
            var inside = new Span<double>(block + 6 * n, n);
            // the stack: alpha and premultiplied colour, drawn bottom layer first (CSS paints the first layer on top)
            for (int li = layers.Count - 1; li >= 0; li--)
            {
                var L = layers[li];
                m.Clear();
                bool any = false;
                foreach (var bx in boxes)
                {
                    double sw = bx.W + 2 * L.Spread, sh = bx.H + 2 * L.Spread;
                    if (sw <= 0 || sh <= 0) continue;   // a spread that eats the shape leaves no shadow (CSS)
                    double rad = Math.Max(0, Math.Min(Math.Min(bx.Radius, Math.Min(bx.W, bx.H) / 2) + L.Spread, Math.Min(sw, sh) / 2));
                    Fill(m, w, h, (bx.X - L.Spread + L.Dx) * scale, (bx.Y - L.Spread + L.Dy) * scale, sw * scale, sh * scale, rad * scale);
                    any = true;
                }
                if (!any) continue;
                Blur(m, t, w, h, L.Blur / 2 * scale);
                for (int i = 0; i < n; i++)
                {
                    double s = m[i] * L.A;
                    if (s <= 0) continue;
                    a[i] = s + a[i] * (1 - s);
                    r[i] = L.R / 255.0 * s + r[i] * (1 - s); g[i] = L.G / 255.0 * s + g[i] * (1 - s); b[i] = L.B / 255.0 * s + b[i] * (1 - s);
                }
            }
            // nothing under the elements themselves
            foreach (var bx in boxes) Fill(inside, w, h, bx.X * scale, bx.Y * scale, bx.W * scale, bx.H * scale, Math.Min(bx.Radius, Math.Min(bx.W, bx.H) / 2) * scale);
            for (int i = 0; i < n; i++)
            {
                double k = 1 - Math.Min(1, inside[i]);
                px[i * 4 + 0] = B255(b[i] * k); px[i * 4 + 1] = B255(g[i] * k); px[i * 4 + 2] = B255(r[i] * k); px[i * 4 + 3] = B255(a[i] * k);
            }
        }
        finally { NativeMemory.Free(block); }
    }

    static byte B255(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255)));

    /// Coverage of a rounded rectangle (anti-aliased by its signed distance), max-ed into m.
    static void Fill(Span<double> m, int w, int h, double x, double y, double rw, double rh, double rad)
    {
        double cx = x + rw / 2, cy = y + rh / 2, hx = rw / 2 - rad, hy = rh / 2 - rad;
        int x0 = Math.Max(0, (int)Math.Floor(x - 1)), x1 = Math.Min(w - 1, (int)Math.Ceiling(x + rw + 1));
        int y0 = Math.Max(0, (int)Math.Floor(y - 1)), y1 = Math.Min(h - 1, (int)Math.Ceiling(y + rh + 1));
        for (int j = y0; j <= y1; j++)
            for (int i = x0; i <= x1; i++)
            {
                double qx = Math.Abs(i + .5 - cx) - hx, qy = Math.Abs(j + .5 - cy) - hy;
                double outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2)) + Math.Min(Math.Max(qx, qy), 0) - rad;
                double c = Math.Max(0, Math.Min(1, .5 - outside));
                if (c > m[j * w + i]) m[j * w + i] = c;
            }
    }

    /// A separable Gaussian (sigma in px) of m, with t as the between-passes plane; sigma under .2 px is no blur.
    static void Blur(Span<double> m, Span<double> t, int w, int h, double sigma)
    {
        if (sigma < .2) return;
        int rad = (int)Math.Ceiling(sigma * 3);
        Span<double> k = 2 * rad + 1 <= 512 ? stackalloc double[2 * rad + 1] : new double[2 * rad + 1];
        double sum = 0;
        for (int i = -rad; i <= rad; i++) { k[i + rad] = Math.Exp(-(i * i) / (2 * sigma * sigma)); sum += k[i + rad]; }
        for (int i = 0; i < k.Length; i++) k[i] /= sum;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                double s = 0;
                for (int q = -rad; q <= rad; q++) { int x = i + q; if (x >= 0 && x < w) s += m[j * w + x] * k[q + rad]; }
                t[j * w + i] = s;
            }
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                double s = 0;
                for (int q = -rad; q <= rad; q++) { int y = j + q; if (y >= 0 && y < h) s += t[y * w + i] * k[q + rad]; }
                m[j * w + i] = s;
            }
    }
}
