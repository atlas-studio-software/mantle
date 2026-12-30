using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mantle.UiTests;

/// <summary>What one part of the screen looked like while something moved: every picture that differs from the one before it,
/// with the time it was taken. It is read by its pixels against a plain ground, and saved as one tall picture to look at.</summary>
internal sealed class FilmStrip
{
    public sealed record Frame(double Ms, byte[] Px);

    public readonly Rectangle Area;
    public readonly List<Frame> Frames = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Thread _thread;
    volatile bool _stop;

    /// The time on the clock its pictures are stamped by.
    public double Now => _clock.Elapsed.TotalMilliseconds;
    /// The newest picture, also while it still films.
    public Frame Newest { get { lock (Frames) return Frames[^1]; } }

    public FilmStrip(Rectangle area)
    {
        Area = area;
        var first = new ManualResetEventSlim();
        _thread = new Thread(() => {
            byte[]? last = null;
            while (!_stop && Frames.Count < 400)
            {
                byte[]? px = Win32.TryGrab(area.X, area.Y, area.Width, area.Height);
                if (px == null) continue;
                if (last == null || !px.AsSpan().SequenceEqual(last)) lock (Frames) Frames.Add(new Frame(Now, last = px));
                first.Set();
                Thread.Sleep(4);
            }
        }) { IsBackground = true };
        _thread.Start();
        first.Wait(3000);
    }

    /// Ends once nothing has changed for `quiet` ms (or after `max`), and keeps the pictures.
    public FilmStrip Done(int quiet = 500, int max = 4000)
    {
        var t = Stopwatch.StartNew();
        int n = -1; long since = 0;
        while (t.ElapsedMilliseconds < max)
        {
            if (Frames.Count != n) { n = Frames.Count; since = t.ElapsedMilliseconds; }
            else if (t.ElapsedMilliseconds - since >= quiet) break;
            Thread.Sleep(20);
        }
        _stop = true;
        _thread.Join(3000);
        return this;
    }

    public Color At(Frame f, int x, int y) { int i = ((y - Area.Y) * Area.Width + x - Area.X) * 4; return Color.FromArgb(f.Px[i + 2], f.Px[i + 1], f.Px[i]); }

    public static int Off(Color a, Color b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    /// The first x from the left, in one row, where the picture is not the ground; -1 for none.
    public int Left(Frame f, int y, Color ground, int over = 12)
    {
        for (int x = Area.Left; x < Area.Right; x++) if (Off(At(f, x, y), ground) > over) return x;
        return -1;
    }

    /// The runs of rows, in one column, where the picture is not the ground: (top, bottom), bottom not included.
    public List<(int Top, int Bottom)> Runs(Frame f, int x, Color ground, int over = 12)
    {
        var runs = new List<(int, int)>();
        int from = -1;
        for (int y = Area.Top; y <= Area.Bottom; y++)
        {
            bool on = y < Area.Bottom && Off(At(f, x, y), ground) > over;
            if (on && from < 0) from = y;
            if (!on && from >= 0) { runs.Add((from, y)); from = -1; }
        }
        return runs;
    }

    /// One tall picture of up to `count` frames spread over the strip, for a person to look at.
    public void Save(string name, int count = 10)
    {
        try
        {
            var pick = Frames.Count <= count ? Frames : Enumerable.Range(0, count).Select(i => Frames[i * (Frames.Count - 1) / (count - 1)]).ToList();
            if (pick.Count == 0) return;
            using var bmp = new Bitmap(Area.Width, (Area.Height + 6) * pick.Count, PixelFormat.Format32bppRgb);
            var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int i = 0; i < pick.Count; i++)
                for (int y = 0; y < Area.Height; y++)
                    Marshal.Copy(pick[i].Px, y * Area.Width * 4, d.Scan0 + (i * (Area.Height + 6) + y) * d.Stride, Area.Width * 4);
            bmp.UnlockBits(d);
            Directory.CreateDirectory(Host.OutDir);
            bmp.Save(Path.Combine(Host.OutDir, name + ".png"), ImageFormat.Png);
        }
        catch (Exception e) when (e is ExternalException or IOException or ArgumentException) { }   // the picture is for looking; the numbers decide
    }

    /// Where one window's edge stood over time: every change, with its time.
    public static List<(double Ms, int V)> Watch(Func<int> read, Func<bool> until, int max)
    {
        var list = new List<(double, int)>();
        var t = Stopwatch.StartNew();
        while (t.ElapsedMilliseconds < max)
        {
            int v = read();
            if (list.Count == 0 || list[^1].Item2 != v) list.Add((t.Elapsed.TotalMilliseconds, v));
            if (until()) break;
            Thread.Sleep(3);
        }
        return list;
    }
}
