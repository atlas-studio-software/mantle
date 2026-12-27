using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Unfold;

/// <summary>What the painter paints on. Used by the painter's thread only.</summary>
public interface IUnfoldCanvas : IDisposable
{
    /// Everything that is done once for a picture. The answer is what the window shows (the App's swap chain).
    nint Prepare(ScreenPicture picture, double scale);
    /// What one full frame costs, in ms, measured while preparing; 0 = next to nothing (the graphics card).
    double CostMs { get; }
    /// Draws one frame and hands it to the display, to stay for this many of the display's own frames.
    void Draw(UnfoldFrame frame, int refreshes);
    /// Waits until the display can take the next frame; false = it did not say so in time.
    bool WaitTurn(int ms);
}

/// <summary>The canvas could not do it. The message is the whole reason, in words for the screen and the log.</summary>
public sealed class UnfoldCanvasException : Exception, Platform.ISaid
{
    public UnfoldCanvasException(string reason, string? detail = null) : base(reason) => Detail = detail;
    /// Windows' code, or what the shader compiler said of Mantle's own drawing code: for the log.
    public string? Detail { get; }
    /// Any error as the log may hold it: our own words, or only the kind of somebody else's.
    public static string ForLog(Exception e) => e is not UnfoldCanvasException own ? Platform.PlatformWords.Kind(e) : own.Detail is { } d ? $"{own.Message} ({d})" : own.Message;
}

/// <summary>
/// Paints one picture's movement on its own thread, so a busy UI thread costs no frame. The first frame is drawn before
/// <see cref="Ready"/> answers and stays until the first <see cref="Run"/>. Nobody waits for the thread: it lets the
/// canvas go itself, once told to <see cref="Stop"/>, when nobody told it anything for too long, or on an error.
/// </summary>
public sealed class UnfoldPainter
{
    /// Longer than any cover stands (<see cref="UnfoldTimes.CoverMax"/>).
    static readonly TimeSpan Forgotten = TimeSpan.FromMilliseconds(UnfoldTimes.CoverMax + 60_000);
    const int TurnMs = 100;

    sealed record Move(int Ms, Func<UnfoldFrame, double, UnfoldFrame> Frame, TaskCompletionSource<UnfoldStats?> Ended);

    readonly Func<IUnfoldCanvas> _make;
    ScreenPicture? _picture;   // only until the canvas has it: kept, it would stay in memory for as long as the painter
    readonly double _scale, _stepMs;
    readonly Func<double> _now;
    readonly TaskCompletionSource<nint> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly AutoResetEvent _wake = new(false);
    readonly object _lock = new();
    UnfoldFrame _at;
    Move? _next;
    bool _stop, _hold, _over;
    Exception? _error;

    /// <param name="first">Drawn before anything is shown.</param>
    /// <param name="stepMs">One frame of this display.</param>
    /// <param name="now">The time in ms (tests); null = the real one.</param>
    public UnfoldPainter(Func<IUnfoldCanvas> make, ScreenPicture picture, double scale, UnfoldFrame first, double stepMs = 1000 / 60.0, Func<double>? now = null)
    {
        _make = make; _picture = picture; _scale = scale; _at = first; _stepMs = stepMs;
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed.TotalMilliseconds);
        new Thread(Work) { IsBackground = true, Name = "unfold", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// The first frame is drawn: what to show. Fails with <see cref="UnfoldCanvasException"/>; cancelled when stopped first.
    public Task<nint> Ready => _ready.Task;
    /// From the start of the thread to the canvas, and to the first frame.
    public UnfoldPrep? Prep { get; private set; }

    /// <summary>A movement of <paramref name="ms"/>, in place of the one that runs. Its frames get where that one was, and 0 to 1.</summary>
    /// <returns>Answered when it ended, was held or was replaced; null = it never started.</returns>
    public Task<UnfoldStats?> Run(int ms, Func<UnfoldFrame, double, UnfoldFrame> frame)
    {
        var ended = new TaskCompletionSource<UnfoldStats?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_error != null) return Task.FromException<UnfoldStats?>(_error);
            if (_stop || _over) return Task.FromResult<UnfoldStats?>(null);
            _next?.Ended.TrySetResult(null);
            _next = new Move(ms, frame, ended);
            _hold = false;
        }
        Wake();
        return ended.Task;
    }

    /// The frame that is on the screen stays; no further one is drawn.
    public void Hold()
    {
        lock (_lock) { _hold = true; _next?.Ended.TrySetResult(null); _next = null; }
        Wake();
    }

    /// Any thread, never waits.
    public void Stop()
    {
        lock (_lock) { _stop = true; _next?.Ended.TrySetResult(null); _next = null; }
        Wake();
    }

    void Wake() { try { _wake.Set(); } catch (ObjectDisposedException) { /* the thread ended on its own */ } }
    bool Interrupted { get { lock (_lock) return _stop || _hold || _next != null; } }

    void Work()
    {
        IUnfoldCanvas? canvas = null;
        Move? move = null;
        try
        {
            double began = _now();
            canvas = _make();
            double made = _now() - began;
            nint shown = canvas.Prepare(_picture!, _scale);
            _picture = null;
            double built = _now() - began;
            var stride = new UnfoldStride(canvas.CostMs, _stepMs);
            canvas.Draw(_at, 1);
            Prep = new UnfoldPrep(made, built - made, _now() - began);
            lock (_lock) if (_stop) return;
            _ready.TrySetResult(shown);
            while (true)
            {
                lock (_lock)
                {
                    if (_stop) return;
                    (move, _next) = (_next, null);
                    if (move != null) _hold = false;
                }
                if (move == null) { if (!_wake.WaitOne(Forgotten)) return; continue; }
                move.Ended.TrySetResult(Paint(canvas, move, stride));
            }
        }
        catch (Exception e)
        {
            lock (_lock) _error = e;
            _ready.TrySetException(e);
            move?.Ended.TrySetException(e);
        }
        finally
        {
            Move? left;
            lock (_lock) { _over = true; (left, _next) = (_next, null); }
            if (_error != null) left?.Ended.TrySetException(_error); else left?.Ended.TrySetResult(null);
            _ready.TrySetCanceled();
            _ = _ready.Task.Exception;   // looked at: nobody has to wait for it
            try { canvas?.Dispose(); } catch (Exception) { /* the device is gone already */ }
            _wake.Dispose();
        }
    }

    UnfoldStats? Paint(IUnfoldCanvas canvas, Move move, UnfoldStride stride)
    {
        var beat = new UnfoldBeat(stride.StepMs);
        var pace = new UnfoldPace(stride.StepMs);
        UnfoldFrame from = _at;
        double start = double.NaN, last = double.NaN;
        stride.Rest();
        while (!Interrupted)
        {
            canvas.WaitTurn(TurnMs);
            if (Interrupted) break;
            double now = _now();
            if (double.IsNaN(start)) start = now;
            double t = Math.Min(1, beat.Next(now - start) / move.Ms);
            if (now - start >= move.Ms) t = 1;   // the last frame is never owed
            _at = move.Frame(from, t);
            bool slower = !double.IsNaN(last) && stride.Slower(now - last);
            last = now;
            canvas.Draw(_at, stride.Refreshes);
            double drawn = _now() - now;
            pace.Frame(now - start, drawn);
            if (t >= 1) break;
            if (slower) { beat.Rate(stride.StepMs); pace.Rate(stride.StepMs); }   // this frame stays longer: the next is due later
            // A display that takes every frame at once (asleep, not attached) must not make this a busy loop.
            if (pace.Last is { } gap && gap < 1 && drawn < 1) Thread.Sleep(2);
        }
        return pace.Stats() is { } s ? s with { Every = stride.Refreshes } : null;
    }
}

/// <summary>
/// How many of the display's frames each drawn one stays for. A drawing that needs most of a frame or more comes now in
/// time and now a frame late, and that trembles; the same drawing at every second frame is even. So the processor's
/// drawing, whose cost is known beforehand, takes a rate it can hold with room to spare, on a display of any speed.
/// </summary>
public sealed class UnfoldStride
{
    /// The slowest there is, and how much of its time a frame may cost: the rest is for Windows and what else runs.
    public const int Most = 4;
    public const double Room = .7;
    const int Look = 6, TooMany = 3;
    readonly double _refresh;
    readonly Queue<double> _gaps = new();

    /// <param name="costMs">What a frame costs; 0 = nothing worth counting.</param>
    /// <param name="refreshMs">One frame of the display.</param>
    public UnfoldStride(double costMs, double refreshMs)
    {
        _refresh = refreshMs;
        Refreshes = 1;
        while (Refreshes < Most && costMs > Room * StepMs) Refreshes++;
    }

    public int Refreshes { get; private set; }
    public double StepMs => Refreshes * _refresh;

    /// A new movement: the wait before it says nothing about the drawing.
    public void Rest() => _gaps.Clear();

    /// <summary>
    /// One step slower when half of the last frames came late, now one and now another, and never faster again: going up and
    /// down is seen. Late but all at one beat is left alone: that is a display slower than it says, and the movement is even
    /// on it already; so is a display that changed its beat once.
    /// </summary>
    /// <param name="gapMs">Since the frame before.</param>
    public bool Slower(double gapMs)
    {
        _gaps.Enqueue(gapMs);
        if (_gaps.Count > Look) _gaps.Dequeue();
        if (_gaps.Count < Look || Refreshes >= Most) return false;
        if (_gaps.Count(g => g > 1.5 * StepMs) < TooMany) return false;
        if (_gaps.Zip(_gaps.Skip(1)).Count(p => Math.Abs(p.First - p.Second) > .5 * _refresh) < 2) return false;
        Refreshes++;
        _gaps.Clear();
        return true;
    }
}

/// <summary>How evenly the frames of one play came.</summary>
public sealed class UnfoldPace
{
    /// The first moments count apart: a hitch there is the picture still being got ready.
    public const double EarlyMs = 200;
    double _step;
    readonly List<(double At, double Gap, double Step)> _gaps = new();
    double _last = double.NaN, _drawMax;
    int _frames;

    /// <param name="stepMs">How long one drawn frame is meant to stay.</param>
    public UnfoldPace(double stepMs) => _step = stepMs;

    /// From here on; the frames before keep theirs.
    public void Rate(double stepMs) => _step = stepMs;

    public double? Last => _gaps.Count == 0 ? null : _gaps[^1].Gap;

    /// <param name="at">Since the play began, when the display could take this frame.</param>
    public void Frame(double at, double drawMs)
    {
        if (!double.IsNaN(_last)) _gaps.Add((_last, at - _last, _step));
        _last = at; _frames++;
        _drawMax = Math.Max(_drawMax, drawMs);
    }

    public UnfoldStats? Stats()
    {
        if (_gaps.Count == 0) return null;
        static int Lost((double At, double Gap, double Step) g) => g.Gap > 1.5 * g.Step ? Math.Max(1, (int)Math.Round(g.Gap / g.Step) - 1) : 0;
        var sorted = _gaps.Select(g => g.Gap).OrderBy(g => g).ToArray();
        var worst = _gaps.MaxBy(g => g.Gap);
        return new UnfoldStats(_frames, Round(sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * .95))]), _gaps.Sum(Lost),
            _gaps.Where(g => g.At < EarlyMs).Sum(Lost), Round(worst.Gap), Round(worst.At), DrawMax: Round(_drawMax));
    }

    static double Round(double v) => Math.Round(v, 1);
}
