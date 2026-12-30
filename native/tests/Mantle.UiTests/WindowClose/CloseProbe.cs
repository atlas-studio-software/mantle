using System.Diagnostics;
using System.Drawing;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.WindowClose;

/// <summary>
/// What is on the screen where a window is, read as fast as this PC can while the window closes (or opens): five blocks of
/// 8 x 8 (centre, and one near each edge) over a plain window of a known colour. A window that leaves its frame behind for a
/// moment shows there as a white (or black) block, or as one that is not the colour behind although the island has gone.
///
/// Each read is two strips off the composed screen (a row and a column through the middle). Expected: 20 to 60 reads a second on
/// a PC with a graphics card, 12 to 30 on the hosted runners, which draw in software; the test's output says how many it got. A run that
/// read too seldom to see the moment in question ends Inconclusive, never passed.
/// </summary>
internal sealed class CloseProbe : IDisposable
{
    /// Neither white, black, nor any colour Mantle draws.
    static readonly Color Backdrop = Color.FromArgb(24, 146, 92);
    static readonly string[] Names = { "centre", "left", "right", "top", "bottom" };
    const int B = 8, Near = 14;
    /// The island is clear 200 ms into the 300 ms way out, so a read this close before the window went shows the bare window.
    const int Seldom = 70;

    readonly record struct Px(double R, double G, double B)
    {
        public bool White => R >= 236 && G >= 236 && B >= 236;
        public bool Black => R <= 4 && G <= 4 && B <= 4;
        public bool Is(Color c, double by) => Math.Abs(R - c.R) <= by && Math.Abs(G - c.G) <= by && Math.Abs(B - c.B) <= by;
        public override string ToString() => $"{R:0},{G:0},{B:0}";
    }
    sealed record Read(double From, double To, Px[] At, bool Up);

    readonly IntPtr _h;
    readonly string _what;
    readonly Rectangle _r;
    readonly PlainWindow _behind;
    readonly Px[] _rest;
    readonly Stopwatch _clock = Stopwatch.StartNew();

    /// The window stands still, open, in front. Puts the colour behind it and proves that a white window there would be seen.
    public CloseProbe(IntPtr h, string what)
    {
        Win32.DpiAware();
        (_h, _what, _r) = (h, what, ShotApp.RectOf(h));
        Assert.IsTrue(_r.Width > 200 && _r.Height > 200, $"{what} is only {_r}");
        _behind = new PlainWindow(Backdrop, Rectangle.Inflate(_r, 24, 24));
        try
        {
            _behind.Behind(h);
            Thread.Sleep(300);
            _rest = Take();
            Say("at rest: " + Show(_rest));
            Assert.IsTrue(_rest.Any(p => !p.White), $"every block of {what} is white at rest, so a white one while it closes says nothing: {Show(_rest)}");
            SeesWhite();
        }
        catch { _behind.Dispose(); throw; }
    }

    /// A white window of the test's own, there for a tenth of a second: every block has to catch it. Then it is as before.
    void SeesWhite()
    {
        using var white = new PlainWindow(Color.White, _r);
        var reads = While(() => { white.OnTop(); Thread.Sleep(100); white.Hide(); Thread.Sleep(200); }, () => true);
        for (int i = 0; i < Names.Length; i++)
            if (!reads.Any(r => r.At[i].White))
                TooSeldom(reads, $"a white window that was up for 100 ms was not seen at the {Names[i]}");
    }

    /// <summary>Press what closes the window; it is watched from before the press until a second after it is gone.</summary>
    public void Closes(Action press)
    {
        double pressed = 0;
        bool gone = false;
        var reads = While(() =>
        {
            Thread.Sleep(100);
            pressed = _clock.Elapsed.TotalMilliseconds;
            press();
            gone = Host.Until(() => !Win32.IsWindowVisible(_h), 6000, 10);
            Thread.Sleep(1000);
        }, () => Win32.IsWindowVisible(_h));
        if (!gone) Assert.Fail($"{_what} stayed after its close button");

        int off = reads.FindIndex(r => !r.Up);
        Assert.IsTrue(off > 0 && off < reads.Count - 1, "the reads do not cover the moment the window went");
        Say($"gone {reads[off].To - pressed:0} ms after the press began; the last reads before and the first after: " +
            string.Join(" | ", reads.Skip(Math.Max(0, off - 6)).Take(9).Select(r => $"{r.From - reads[off].To:0} ms {(r.Up ? "up" : "gone")} {Show(r.At)}")));

        NoBareFrame(reads);
        // the island is clear before the window goes: what is there then is what is behind it, not a frame of either colour
        var last = reads[off - 1];
        if (reads[off].To - last.From > Seldom) TooSeldom(reads, "nothing was read in the last moment before the window went");
        All(last, "was still on the screen without its island", 30);
        // and once it is gone nothing of it is left (one frame for the screen to be drawn)
        foreach (var r in reads.Skip(off + 1).Where(r => r.From - reads[off].To >= 50)) All(r, $"was gone for {r.From - reads[off].To:0} ms", 10);

        void All(Read r, string when, double by)
        {
            for (int i = 0; i < Names.Length; i++)
                if (!r.At[i].Is(Backdrop, by))
                {
                    Host.Screenshot("close-" + _what);
                    Assert.Fail($"{_what}: when the window {when}, its {Names[i]} was {r.At[i]}, not the {Backdrop.R},{Backdrop.G},{Backdrop.B} behind it; all: {Show(r.At)}");
                }
        }
    }

    /// <summary>Open it again over the same colour; it is watched from before it is asked for until `open` returns.</summary>
    public void OpensAgain(Action open, Func<IntPtr> window)
    {
        var reads = While(() => { open(); Thread.Sleep(300); }, () => window() != IntPtr.Zero);
        Assert.AreEqual(_r, ShotApp.RectOf(window()), $"{_what} came back somewhere else, so what was read says nothing");
        Assert.IsTrue(reads.Any(r => r.Up), "it was never seen open");
        NoBareFrame(reads);
    }

    void NoBareFrame(List<Read> reads)
    {
        foreach (var r in reads)
            for (int i = 0; i < Names.Length; i++)
                if (r.At[i].White && !_rest[i].White || r.At[i].Black && !_rest[i].Black)
                    Assert.Fail($"{_what}: a {(r.At[i].White ? "white" : "black")} block at the {Names[i]} ({(r.Up ? "window up" : "window gone")}); at rest it is {_rest[i]}, behind it {Backdrop.R},{Backdrop.G},{Backdrop.B}. " +
                                $"{reads.Count(q => q.At[i].White || q.At[i].Black)} of {reads.Count} reads there were like that; all: {Show(r.At)}");
    }

    void TooSeldom(List<Read> reads, string why)
    {
        double gap = reads.Zip(reads.Skip(1), (a, b) => b.From - a.From).DefaultIfEmpty(0).Max();
        string s = $"{_what}: {why}; {reads.Count} reads, the longest wait between two {gap:0} ms";
        if (gap <= Seldom) Assert.Fail(s);
        Assert.Inconclusive(s + ": this PC reads its screen too slowly just now, so nothing was proven");
    }

    /// Reads on a thread of its own while `act` runs. Up is asked after the read: a read marked up was wholly taken with the window there.
    List<Read> While(Action act, Func<bool> up)
    {
        var reads = new List<Read>();
        bool stop = false;
        Exception? bad = null;
        var t = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    double from = _clock.Elapsed.TotalMilliseconds;
                    var at = Take();
                    bool there = up();
                    reads.Add(new Read(from, _clock.Elapsed.TotalMilliseconds, at, there));
                    Thread.Sleep(1);
                }
            }
            catch (Exception e) { bad = e; }
        }) { IsBackground = true, Name = "close probe", Priority = ThreadPriority.AboveNormal };
        t.Start();
        try { act(); }
        finally { Volatile.Write(ref stop, true); t.Join(5000); }
        if (bad != null) Assert.Fail("the screen could not be read: " + bad.Message);
        Assert.IsTrue(reads.Count > 1, "the screen was not read");
        double all = reads[^1].To - reads[0].From;
        Say($"{reads.Count} reads in {all:0} ms: {reads.Count * 1000 / all:0} a second, the longest wait between two {reads.Zip(reads.Skip(1), (a, b) => b.From - a.From).Max():0} ms");
        return reads;
    }

    Px[] Take()
    {
        int cx = (_r.Width - B) / 2, cy = (_r.Height - B) / 2;
        var row = Win32.Grab(_r.X, _r.Y + cy, _r.Width, B);
        var col = Win32.Grab(_r.X + cx, _r.Y, B, _r.Height);
        return new[] { Mean(row, _r.Width, cx, 0), Mean(row, _r.Width, Near, 0), Mean(row, _r.Width, _r.Width - Near - B, 0), Mean(col, B, 0, Near), Mean(col, B, 0, _r.Height - Near - B) };
    }

    static Px Mean(byte[] px, int width, int x, int y)
    {
        double r = 0, g = 0, b = 0;
        for (int j = y; j < y + B; j++)
            for (int i = x; i < x + B; i++) { int o = (j * width + i) * 4; b += px[o]; g += px[o + 1]; r += px[o + 2]; }
        return new Px(r / (B * B), g / (B * B), b / (B * B));
    }

    static string Show(Px[] at) => string.Join(" ", Names.Zip(at, (n, p) => n + " " + p));
    void Say(string s) => Console.WriteLine("CLOSE-PROBE " + _what + ": " + s);

    public void Dispose() => _behind.Dispose();
}
