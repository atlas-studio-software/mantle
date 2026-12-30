using System.Drawing;
using System.Runtime.InteropServices;

namespace Mantle.UiTests;

/// <summary>A part of the screen, looked at again and again while something is pressed: what moved, what only faded, and
/// what was there at once. Only pictures that differ from the one before are kept.</summary>
internal static class Frames
{
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);

    /// <summary>The first picture is from before <paramref name="act"/>, the last from <paramref name="ms"/> after it began.</summary>
    public static List<byte[]> Burst(Rectangle r, int ms, Action act)
    {
        var kept = new List<byte[]> { Win32.Grab(r.X, r.Y, r.Width, r.Height) };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var t = new Thread(() =>
        {
            while (sw.ElapsedMilliseconds < ms)
            {
                var now = Win32.TryGrab(r.X, r.Y, r.Width, r.Height);
                if (now != null && Apart(now, kept[^1]) > 0.25) kept.Add(now);
                Thread.Sleep(2);
            }
        }) { IsBackground = true };
        t.Start();
        act();
        t.Join();
        return kept;
    }

    /// The mean difference of two pictures, 0..255.
    public static double Apart(byte[] a, byte[] b)
    {
        long s = 0;
        for (int i = 0; i < a.Length; i++) if ((i & 3) != 3) s += Math.Abs(a[i] - b[i]);
        return s * 4.0 / 3 / a.Length;
    }

    /// <summary>How much of the way from the first picture to the last cannot be told as one fade: near 0 when everything
    /// between them is the two laid over each other, more when something was at another place or size on the way.</summary>
    public static double Travel(List<byte[]> f)
    {
        byte[] from = f[0], to = f[^1];
        double most = 0;
        for (int n = 1; n < f.Count - 1; n++)
        {
            double up = 0, down = 0;
            for (int i = 0; i < from.Length; i++) if ((i & 3) != 3) { double d = to[i] - from[i]; up += d * (f[n][i] - from[i]); down += d * d; }
            if (down == 0) return 0;
            double a = up / down, rest = 0;
            for (int i = 0; i < from.Length; i++) if ((i & 3) != 3) { double d = f[n][i] - from[i] - a * (to[i] - from[i]); rest += d * d; }
            most = Math.Max(most, Math.Sqrt(rest / down));
        }
        return most;
    }

    /// <summary>The same where the page behind dims at once while the card on it fades in: everything that may happen in one
    /// place is allowed (the first picture, the last one and a plain colour, laid over each other in any strength), so what is
    /// left was at another place or size.</summary>
    public static double TravelOverDim(List<byte[]> f)
    {
        double[] from = Plain(f[0]), to = Plain(f[^1]);
        double down = 0, ff = Dot(from, from), tt = Dot(to, to), ft = Dot(from, to), most = 0;
        for (int i = 0; i < f[0].Length; i++) if ((i & 3) != 3) { double d = f[^1][i] - f[0][i]; down += d * d; }
        if (down == 0) return 0;
        double det = ff * tt - ft * ft;
        bool two = det > 1e-6 * ff * tt;                                       // else one of them is all one colour, or they are alike
        for (int n = 1; n < f.Count - 1; n++)
        {
            var now = Plain(f[n]);
            double nf = Dot(now, from), nt = Dot(now, to), rest = 0;
            double a = two ? (nf * tt - nt * ft) / det : tt > 0 ? 0 : ff > 0 ? nf / ff : 0, b = two ? (nt * ff - nf * ft) / det : tt > 0 ? nt / tt : 0;
            for (int i = 0; i < now.Length; i++) { double d = now[i] - a * from[i] - b * to[i]; rest += d * d; }
            most = Math.Max(most, Math.Sqrt(rest / down));
        }
        return most;

        static double Dot(double[] x, double[] y) { double s = 0; for (int i = 0; i < x.Length; i++) s += x[i] * y[i]; return s; }
        // the picture without its mean colour
        static double[] Plain(byte[] p)
        {
            var mean = new double[4];
            for (int i = 0; i < p.Length; i++) mean[i & 3] += p[i] * 4.0 / p.Length;
            var o = new double[p.Length];
            for (int i = 0; i < p.Length; i++) if ((i & 3) != 3) o[i] = p[i] - mean[i & 3];
            return o;
        }
    }

    /// Where a line of this colour as wide as half the picture lies: its first row, or -1.
    public static int Line(byte[] px, int w, Color c)
    {
        for (int y = 0; y < px.Length / 4 / w; y++)
        {
            int run = 0;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                run = Math.Abs(px[i] - c.B) + Math.Abs(px[i + 1] - c.G) + Math.Abs(px[i + 2] - c.R) < 60 ? run + 1 : 0;
                if (run >= w / 2) return y;
            }
        }
        return -1;
    }

    /// The most coloured pixel in the first rows of a picture, in its middle column.
    public static Color Edge(byte[] px, int w, int rows)
    {
        Color best = Color.Black; int top = -1;
        for (int y = 0; y < rows; y++)
        {
            int i = (y * w + w / 2) * 4, b = px[i], g = px[i + 1], r = px[i + 2], sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            if (sat > top) { top = sat; best = Color.FromArgb(r, g, b); }
        }
        return best;
    }

    /// Broad stripes of strong colours drawn over a window of the test's own.
    public static void Paint(IntPtr hwnd, int w, int h)
    {
        IntPtr dc = GetDC(hwnd);
        try
        {
            using var g = Graphics.FromHdc(dc);
            var c = new[] { Brushes.Crimson, Brushes.Gold, Brushes.SeaGreen, Brushes.RoyalBlue, Brushes.White, Brushes.DarkOrchid };
            for (int i = 0; i * 80 < w; i++) g.FillRectangle(c[i % c.Length], i * 80, 0, 80, h);
        }
        finally { ReleaseDC(hwnd, dc); }
    }
}
