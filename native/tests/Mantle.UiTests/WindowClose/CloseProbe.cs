using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.WindowClose;

/// <summary>
/// What is on the screen where a window is, read as fast as this PC can while the window closes (or opens): five blocks of
/// 8 x 8 (centre, and one near each edge) over a plain window of a known colour. A window that leaves its frame behind for a
/// moment shows there as a white (or black) block, or as one that is not the colour behind although the island has gone.
///
/// Each read is two strips off the composed screen (a row and a column through the middle); a hosted runner, which draws in
/// software, gets about 25 a second. Before the app's window is touched the probe proves itself with windows of the test's own:
/// the colour behind is read where nothing covers it, a white window comes and goes (how long the screen takes to show that is
/// measured), and a white window that is up for <see cref="Flash"/> ms is seen at every block, three times. A time when one
/// block missed it is said and done again, <see cref="Again"/> times at most: after that nothing is proven (Inconclusive).
/// A screen that shows everything late only shifts a flash: <see cref="_lag"/> is that delay, and what a read shows is
/// what was there that long before. A run that read too seldom to see such a flash ends Inconclusive, never passed.
///
/// No window is ever moved in the z-order, since Windows ignores a test that asks (<see cref="PlainWindow"/>): the colour behind
/// is an ordinary window, which comes in under the one in front, and what covers the app's window for the proof is made
/// always-on-top. Where they really stand is read back from Windows, and anything in between is named and fails the test.
/// Every step prints its numbers (CLOSE-PROBE lines).
/// </summary>
internal sealed class CloseProbe : IDisposable
{
    /// Neither white, black, nor any colour Mantle draws.
    internal static readonly Color Backdrop = Color.FromArgb(24, 146, 92);
    static readonly string[] Names = { "centre", "left", "right", "top", "bottom" };
    const int B = 8, Near = 14;
    /// The island is clear 200 ms into the 300 ms way out, so a read this close before the window went shows the bare window.
    const int Seldom = 70;
    /// The shortest white window the probe proves it can see, ms: what the fault left on the screen was about that.
    internal const int Flash = 100;
    /// How many times of the white window may be done over, in all.
    const int Again = 3;
    /// How long a change may take to reach the screen before the probe gives up, ms.
    const int Limit = 2000;

    readonly record struct Px(double R, double G, double B)
    {
        public bool White => R >= 236 && G >= 236 && B >= 236;
        public bool Black => R <= 4 && G <= 4 && B <= 4;
        public bool Is(Color c, double by) => Math.Abs(R - c.R) <= by && Math.Abs(G - c.G) <= by && Math.Abs(B - c.B) <= by;
        public Color Colour => Color.FromArgb((int)Math.Round(R), (int)Math.Round(G), (int)Math.Round(B));
        public override string ToString() => $"{R:0},{G:0},{B:0}";
    }
    sealed record Read(double From, double To, Px[] At, bool Up) { public double Mid => (From + To) / 2; }
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);

    readonly IntPtr _h;
    readonly string _what;
    readonly Rectangle _r;
    readonly PlainWindow _behind;
    readonly Px[] _rest;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    Read? _latest;
    /// ms between a window coming or going and the screen's picture of it.
    double _lag;

    /// The window stands still, open, in front. Proves that a white window there would be seen, then that the colour is behind it.
    public CloseProbe(IntPtr h, string what)
    {
        Win32.DpiAware();
        (_h, _what, _r) = (h, what, ShotApp.RectOf(h));
        Assert.IsTrue(_r.Width > 200 && _r.Height > 200, $"{what} is only {_r}");
        _behind = new PlainWindow(Backdrop, Rectangle.Inflate(_r, 24, 24));
        timeBeginPeriod(1);   // else every pause between two reads is 15 ms
        try
        {
            // the same colour over the app's window: it has to be read as it is, at every block
            using var cover = new PlainWindow(Backdrop, Rectangle.Inflate(_r, 24, 24), topmost: true);
            Turn(cover, "the colour behind, with nothing over it", cover.Show, p => p.Is(Backdrop, 10), all: true);
            Say("that window, made always-on-top: " + cover.State());
            SeesWhite();
            _behind.Show();
            Stands("the colour behind, shown");
            Turn(cover, "the app's window, in front of that colour", cover.Hide, p => !p.Is(Backdrop, 30), all: false);
            Thread.Sleep(500);
            Stands("at rest");
            _rest = Take();
            Say("at rest: " + Show(_rest));
            Assert.IsTrue(_rest.Any(p => !p.White && !p.Is(Backdrop, 30)), $"every block of {what} is white or the colour behind at rest, so what is read while it closes says nothing: {Show(_rest)}; from the top: {Over()}");
        }
        catch { Dispose(); throw; }
    }

    /// A white window of the test's own over the colour behind. First as long as the screen needs, both ways; then, the window
    /// having been shown once, for a tenth of a second, until every block has caught it three times. The one read that fell in
    /// that tenth can show the test's own window half painted: that says nothing about Mantle, so such a time is done again and
    /// never fails the app. It hides no flash of Mantle's either: one white block in one read is enough there (NoBareFrame).
    void SeesWhite()
    {
        using var white = new PlainWindow(Color.White, _r, topmost: true);   // made after the colour, so over it
        Turn(white, "a white window, shown for the first time", white.Show, p => p.White, all: true);
        Say("the white window, made always-on-top: " + white.State());
        Turn(white, "the white window, hidden", white.Hide, p => p.Is(Backdrop, 10), all: true);

        List<double> came = new(), went = new();
        var missed = new List<string>();
        for (int n = 1; n <= 3 + missed.Count; n++)
        {
            double on = 0, off = 0;
            var reads = While(() =>
            {
                Thread.Sleep(100 + n * 13);                                // not in step with the reads
                on = At(white.Show);
                while (Now < on + Flash) Thread.Sleep(1);
                off = At(white.Hide);
                Host.Until(() => Volatile.Read(ref _latest) is { } r && r.From > off + 150 && r.At.All(p => p.Is(Backdrop, 10)), Limit, 5);
            }, () => true);
            var seen = Names.Select((_, i) => reads.Where(r => r.At[i].White).ToList()).ToArray();
            Say($"white for {off - on:0} ms, time {n}: " + string.Join(", ", Names.Select((name, i) => seen[i].Count == 0 ? name + " never" : $"{name} {seen[i].Count} read(s) from {seen[i][0].Mid - on:0} to {seen[i][^1].Mid - on:0} ms")));
            int blind = Array.FindIndex(seen, l => l.Count == 0);
            if (blind >= 0)
            {
                double gap = Gap(reads);
                string s = $"{_what}: a white window that was up for {off - on:0} ms was not seen at the {Names[blind]} (time {n}); {reads.Count} reads, the longest wait between two {gap:0} ms: " +
                           string.Join(" | ", reads.Where(r => r.Mid > on - 60 && r.Mid < off + 200).Select(r => $"{r.Mid - on:0} ms {Show(r.At)}"));
                missed.Add(s);
                if (missed.Count > Again) Assert.Inconclusive($"{n - missed.Count} of 3 white windows were seen at every block and {missed.Count} were not, so nothing was proven: " + string.Join(" || ", missed));
                Say("done again: " + s);
                continue;
            }
            if (Delay(reads, on, r => r.At.All(p => p.White)) is { } c) came.Add(c);
            if (Delay(reads, off, r => r.At.All(p => p.Is(Backdrop, 10))) is { } g) went.Add(g);
        }
        var both = came.Concat(went).OrderBy(d => d).ToList();
        Assert.IsTrue(both.Count > 0, "how late the screen shows a change could not be measured");
        _lag = Math.Max(0, both[both.Count / 2]);
        Say($"the screen is {_lag:0} ms behind (coming {string.Join(", ", came.Select(d => $"{d:0}"))}; going {string.Join(", ", went.Select(d => $"{d:0}"))})");
    }

    /// `act` changes what is on the screen; wait until every block (or any) shows it, and say how long that took.
    void Turn(PlainWindow w, string what, Action act, Func<Px, bool> there, bool all)
    {
        double at = 0;
        bool Shown(Read r) => all ? r.At.All(there) : r.At.Any(there);
        var reads = While(() =>
        {
            Thread.Sleep(80);
            at = At(act);
            Host.Until(() => Volatile.Read(ref _latest) is { } r && r.From >= at && Shown(r), Limit, 5);
        }, () => true);
        var after = reads.Where(r => r.Mid >= at).ToList();
        string blocks = string.Join(", ", Names.Select((name, i) => after.Find(r => there(r.At[i])) is { } r ? $"{name} after {r.Mid - at:0} ms" : name + " never"));
        if (after.Find(Shown) is { } done)
        {
            Say($"{what}: there after {done.Mid - at:0} ms ({blocks}); reads {Show(done.At)}");
            return;
        }
        Host.Screenshot("close-probe-" + _what);
        var held = after.Select(r => Show(r.At)).Distinct().ToList();
        Assert.Fail($"{_what}: {what} was not on the screen {Limit} ms after it was asked for ({blocks}). {after.Count} reads held {held.Count} picture(s), the first {(held.Count == 0 ? "none" : held[0])}, the last {(held.Count == 0 ? "none" : held[^1])}. " +
                    $"The test's window: {w.State()}. Over the five blocks, from the top: {Over()}");
    }

    /// How late the screen showed what was done at `at`: between the last read without it and the first with it.
    static double? Delay(List<Read> reads, double at, Func<Read, bool> shown)
    {
        int i = reads.FindIndex(r => r.Mid >= at && shown(r));
        return i < 1 ? null : (Math.Max(reads[i - 1].Mid, at) + reads[i].Mid) / 2 - at;
    }

    double Now => _clock.Elapsed.TotalMilliseconds;
    double At(Action act) { double a = Now; act(); return (a + Now) / 2; }
    static double Gap(IEnumerable<Read> reads) { var l = reads.ToList(); return l.Zip(l.Skip(1), (a, b) => b.Mid - a.Mid).DefaultIfEmpty(0).Max(); }

    /// The five blocks of a read, on the screen.
    Rectangle[] Blocks()
    {
        int cx = _r.X + (_r.Width - B) / 2, cy = _r.Y + (_r.Height - B) / 2;
        return new Rectangle[] { new(cx, cy, B, B), new(_r.X + Near, cy, B, B), new(_r.Right - Near - B, cy, B, B), new(cx, _r.Y + Near, B, B), new(cx, _r.Bottom - Near - B, B, B) };
    }

    sealed record Layer(IntPtr H, string Who, bool Cloaked);

    /// The visible windows over any of the five blocks, from the top, until both the one under test and the colour behind it have
    /// been met (one that is not up is not waited for): class and whose, never a title.
    List<Layer> Stack()
    {
        var blocks = Blocks();
        int app = Win32.PidOf(_h), n = 0;
        var wanted = new[] { _h, _behind.Hwnd }.Where(Win32.IsWindowVisible).ToHashSet();
        var l = new List<Layer>();
        for (IntPtr w = GetTopWindow(IntPtr.Zero); w != IntPtr.Zero && wanted.Count > 0 && n++ < 5000; w = GetWindow(w, 2 /* GW_HWNDNEXT */))
        {
            if (!Win32.IsWindowVisible(w) || !blocks.Any(ShotApp.RectOf(w).IntersectsWith)) continue;
            int pid = Win32.PidOf(w);
            string whose = w == _h ? "the window under test" : w == _behind.Hwnd ? "the colour behind" : pid == Environment.ProcessId ? "the test's" : pid == app ? "the app's" : "another program's";
            bool cloaked = FrameProbe.Cloaked(w);
            l.Add(new(w, $"{Win32.ClassOf(w)} ({whose}{(cloaked ? ", cloaked" : "")})", cloaked));
            wanted.Remove(w);
        }
        return l;
    }

    string Over()
    {
        var l = Stack();
        return l.Count == 0 ? "nothing" : string.Join(", ", l.Take(12).Select(x => x.Who)) + (l.Count > 12 ? $" and {l.Count - 12} more" : "");
    }

    /// The colour really is behind the window under test, with nothing to be seen between the two at any block.
    void Stands(string when)
    {
        var l = Stack();
        int top = l.FindIndex(x => x.H == _h), colour = l.FindIndex(x => x.H == _behind.Hwnd);
        var between = top >= 0 && colour > top ? l.Skip(top + 1).Take(colour - top - 1).Where(x => !x.Cloaked).ToList() : new();
        string wrong = top < 0 ? "the window under test is not there"
            : colour < 0 ? $"the colour that belongs behind it is not there ({_behind.State()})"
            : colour < top ? "the colour that belongs behind it came in over it"
            : between.Count > 0 ? "between it and the colour behind it stands " + string.Join(", ", between.Select(x => x.Who)) : "";
        string order = string.Join(", ", l.Select(x => x.Who));
        Say($"{when}, from the top: {order}");
        if (wrong.Length == 0) return;
        Host.Screenshot("close-probe-" + _what);
        Assert.Fail($"{_what}, {when}: {wrong}, so what is read there says nothing about the window. From the top: {order}");
    }

    /// <summary>Press what closes the window; it is watched from before the press until a second after it is gone.
    /// <paramref name="cutShort"/> = something ends the fade early, so what is there last may be half of the window, never a bare frame.</summary>
    public void Closes(Action press, bool cutShort = false)
    {
        double pressed = 0, up = 0, off = -1;
        var reads = While(() =>
        {
            Thread.Sleep(100);
            // a thread of its own: `press` may come back after the window has gone
            var watch = new Thread(() =>
            {
                for (double t = Now, end = t + 12000; t < end; t = Now)
                {
                    if (!Win32.IsWindowVisible(_h)) { off = t; return; }
                    up = t;
                    Thread.Sleep(1);
                }
            }) { IsBackground = true, Name = "close probe: gone" };
            watch.Start();
            pressed = Now;
            press();
            watch.Join(12500);
            Thread.Sleep(1000 + (int)_lag);
        }, () => Win32.IsWindowVisible(_h));
        if (off < 0) Assert.Fail($"{_what} stayed after its close button");
        Assert.IsTrue(up > 0, $"{_what} was gone before its close button was pressed");

        double gone = (up + off) / 2;
        double Shows(Read r) => r.Mid - _lag - gone;                       // when what it shows was so, from the moment the window went
        int at = reads.FindLastIndex(r => Shows(r) <= 0);
        Assert.IsTrue(at > 0 && at < reads.Count - 1, "the reads do not cover the moment the window went");
        var close = reads.Where(r => Shows(r) >= pressed - gone && Shows(r) <= 400).ToList();
        Say($"gone {gone - pressed:0} ms after the press began; {close.Count} reads from the press on, the longest wait between two {Gap(close):0} ms; what was there before and after it went: " +
            string.Join(" | ", reads.Skip(Math.Max(0, at - 6)).Take(10).Select(r => $"{Shows(r):0} ms {Show(r.At)}")));

        // half gone: one of the five places is neither what it was nor what is behind it
        int Half(Read r) => Enumerable.Range(0, Names.Length).FirstOrDefault(i => !r.At[i].Is(_rest[i].Colour, 6) && !r.At[i].Is(Backdrop, 6), -1);
        var half = close.Where(r => Half(r) >= 0).ToList();
        Faded = half.Count > 0;
        Say($"{half.Count} read(s) half way between what was there at rest and the colour behind" + (Faded ? $", from {Shows(half[0]) + gone - pressed:0} to {Shows(half[^1]) + gone - pressed:0} ms after the press: " + string.Join(" | ", half.Select(r => $"{Shows(r) + gone - pressed:0} ms {Names[Half(r)]} {r.At[Half(r)]}")) : ""));

        NoBareFrame(reads);
        if (Gap(close) > Flash) TooSeldom(close, $"a {Flash} ms flash could have slipped between two reads");
        // the island is clear before the window goes: what is there then is what is behind it, not a frame of either colour
        if (Shows(reads[at]) < -Seldom) TooSeldom(close, "nothing was read in the last moment before the window went");
        if (!cutShort) All(reads[at], "was still on the screen without its island", 30);
        // and once it is gone nothing of it is left (one frame for the screen to be drawn)
        var left = reads.Where(r => Shows(r) >= 60).ToList();
        Assert.IsTrue(left.Count > 0, "nothing was read after the window went");
        foreach (var r in left) All(r, $"was gone for {Shows(r):0} ms", 10);

        void All(Read r, string when, double by)
        {
            for (int i = 0; i < Names.Length; i++)
                if (!r.At[i].Is(Backdrop, by))
                {
                    Host.Screenshot("close-" + _what);
                    Assert.Fail($"{_what}: when the window {when}, its {Names[i]} was {r.At[i]}, not the {Backdrop.R},{Backdrop.G},{Backdrop.B} behind it; all: {Show(r.At)}; there now, from the top: {Over()}");
                }
        }
    }

    /// The last way out went by degrees: it was read at least once between all there and gone.
    public bool Faded { get; private set; }

    /// <summary>Open it again over the same colour; it is watched from before it is asked for until `open` returns.</summary>
    public void OpensAgain(Action open, Func<IntPtr> window)
    {
        var reads = While(() => { open(); Thread.Sleep(300 + (int)_lag); }, () => window() != IntPtr.Zero);
        Assert.AreEqual(_r, ShotApp.RectOf(window()), $"{_what} came back somewhere else, so what was read says nothing");
        int up = reads.FindIndex(r => r.Up);
        Assert.IsTrue(up >= 0, "it was never seen open");
        var opening = reads.Skip(Math.Max(0, up - 1)).ToList();
        Say($"open again: {opening.Count} reads since it was there, the longest wait between two {Gap(opening):0} ms; the first and the last: " +
            string.Join(" | ", opening.Take(8).Append(opening[^1]).Select(r => $"{r.Mid - reads[up].Mid:0} ms {Show(r.At)}")));
        NoBareFrame(reads);
        Assert.IsTrue(opening[^1].At.Any(p => !p.Is(Backdrop, 30)), $"{_what} is open and only the colour behind it was read: {Show(opening[^1].At)}; from the top: {Over()}");
        if (Gap(opening) > Flash) TooSeldom(opening, $"a {Flash} ms flash could have slipped between two reads");
    }

    void NoBareFrame(List<Read> reads)
    {
        foreach (var r in reads)
            for (int i = 0; i < Names.Length; i++)
                if (r.At[i].White && !_rest[i].White || r.At[i].Black && !_rest[i].Black)
                    Assert.Fail($"{_what}: a {(r.At[i].White ? "white" : "black")} block at the {Names[i]} ({(r.Up ? "window up" : "window gone")}); at rest it is {_rest[i]}, behind it {Backdrop.R},{Backdrop.G},{Backdrop.B}. " +
                                $"{reads.Count(q => q.At[i].White || q.At[i].Black)} of {reads.Count} reads there were like that; all: {Show(r.At)}");
    }

    void TooSeldom(List<Read> reads, string why) => Assert.Inconclusive(
        $"{_what}: {why}; {reads.Count} reads, the longest wait between two {Gap(reads):0} ms: this PC reads its screen too slowly just now, so nothing was proven");

    /// Reads on a thread of its own while `act` runs. Up is asked after the read: a read marked up was wholly taken with the window there.
    List<Read> While(Action act, Func<bool> up)
    {
        var reads = new List<Read>();
        Volatile.Write(ref _latest, null);
        bool stop = false;
        Exception? bad = null;
        var t = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    double from = Now;
                    var at = Take();
                    double taken = Now;
                    bool there = up();
                    var r = new Read(from, taken, at, there);
                    reads.Add(r);
                    Volatile.Write(ref _latest, r);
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
        Say($"{reads.Count} reads in {all:0} ms: {reads.Count * 1000 / all:0} a second, the longest wait between two {Gap(reads):0} ms");
        return reads;
    }

    Px[] Take()
    {
        int cx = (_r.Width - B) / 2, cy = (_r.Height - B) / 2;             // Blocks() says the same five places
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

    public void Dispose()
    {
        if (!_done) timeEndPeriod(1);
        _done = true;
        _behind.Dispose();
    }
    bool _done;
}
