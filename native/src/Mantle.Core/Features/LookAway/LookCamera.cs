using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.LookAway;

/// <summary>What the camera sends: the size and the pictures a second it was opened with.</summary>
public readonly record struct LookVideo(int Width, int Height, double Fps);

/// <summary>Reads one picture. Its memory is only good during the call.</summary>
public delegate void LookAtPicture(in LookFrame picture);

/// <summary>A camera problem in the user's words.</summary>
/// <param name="detail">For the log only: the kind and code of the error behind it, never its text.</param>
public sealed class LookCameraException(string words, string? detail = null) : Exception(words), ISaid
{
    public string? Detail { get; } = detail;

    /// Any other error becomes <paramref name="words"/>, with the face model's own words behind them; of a foreign one only the kind goes to the log.
    public static LookCameraException From(string words, Exception e) => e is FaceModelException own ? new($"{words}: {own.Message}") : new(words, PlatformWords.Kind(e));

    public const string Failed = "the camera failed";
    public const string Refused = "Windows or Mantle did not allow the camera (Settings > Privacy & security > Camera)";
    public const string None = "no camera was found";
    public const string Busy = "the camera would not start (another app may hold it, or its driver failed)";
    public const string NoVideo = "the camera gave no video";
    public const string Silent = "the camera stopped sending frames";
    public const string Gone = "the camera was taken away (unplugged, or Windows stopped it)";
}

/// <summary>
/// One opened camera, video only. Every call comes on the camera's own thread. A problem is thrown as a
/// <see cref="LookCameraException"/>. Dispose lets the camera go (its light goes off); it throws when it could not.
/// </summary>
public interface ILookSource : IDisposable
{
    /// <summary>Opens the camera at about this size and speed. Called once.</summary>
    LookVideo Open(int width, int height, int fps);

    /// <summary>Waits for a picture newer than the last one, at most this long or until <paramref name="wake"/> is set. True: there is one.</summary>
    bool Wait(TimeSpan most, WaitHandle wake);

    /// <summary>Shows the newest picture to <paramref name="look"/> (null: nobody looks) and closes it at once.</summary>
    void Take(LookAtPicture? look);
}

internal enum LookSay { Watching, Seen, Failed, Stopped }

/// <summary>What the camera's thread tells the feature: numbers and words, never a picture.</summary>
/// <param name="Detail">With <see cref="LookSay.Failed"/>: for the log only.</param>
/// <param name="Released">With <see cref="LookSay.Stopped"/>: the camera was really let go.</param>
internal readonly record struct LookNews(LookSay What, Sight Sight = default, LookVideo Video = default, string? Reason = null, bool Released = true, string? Detail = null);

internal readonly record struct LookStats(long Frames, long Looked, long Rejected, double? MeanMs, double? P95Ms);

/// <summary>One start of the camera, used once. Nothing here blocks or throws.</summary>
internal interface ILookCamera
{
    void Start(int width, int height, int hz, Action<LookNews> say);
    void Rate(int hz);
    /// <summary>Ends it, also while it is still opening. The last news is <see cref="LookSay.Stopped"/>.</summary>
    void Stop();
    LookStats Stats { get; }
}

/// <summary>How long the newest 200 looks took: their mean, and the time 95 in 100 stay under (LKA-024).</summary>
internal sealed class LookTimes
{
    public const int Keep = 200;
    private readonly List<double> _ms = new(Keep);
    private int _at;

    public void Add(double ms) { if (_ms.Count < Keep) _ms.Add(ms); else _ms[_at++ % Keep] = ms; }

    public (double? Mean, double? P95) Read()
    {
        if (_ms.Count == 0) return (null, null);
        double[] t = [.. _ms];
        Array.Sort(t);
        double sum = 0;
        foreach (double x in t) sum += x;
        return (Math.Round(sum / t.Length, 1), Math.Round(t[Math.Min(t.Length - 1, (int)(t.Length * 0.95))], 1));
    }
}

/// <summary>
/// Which pictures to look at: so many a second whatever the camera's own speed. One is due when it comes within half a
/// picture of its moment; after a stall the count starts again from now, so there is no burst (Electron's due()).
/// </summary>
internal struct LookPace
{
    private double _last, _gap, _next;
    private bool _any;

    public bool Due(double now, double hz)
    {
        if (_any)
        {
            double gap = Math.Clamp(now - _last, 5, 1000);
            _gap = _gap > 0 ? _gap * 0.8 + gap * 0.2 : gap;
        }
        (_any, _last) = (true, now);
        double period = 1000 / Math.Max(0.2, hz), slack = Math.Min(_gap / 2, period / 2);
        if (now < _next - slack) return false;
        _next = now - _next > period ? now + period : _next + period;
        return true;
    }
}

/// <summary>
/// The camera's own thread: opens it, looks at the pictures that are due, closes every other one unread, and lets the camera
/// go. Whatever goes wrong here ends this thread with a reason in words; Mantle goes on.
/// </summary>
/// <param name="make">Makes the camera, on the camera's thread.</param>
/// <param name="silentMs">No picture for this long = the camera failed.</param>
internal sealed class LookCamera(Func<ILookSource> make, int silentMs = 3000) : ILookCamera
{
    private const int Fps = 10;

    private readonly ManualResetEvent _wake = new(false);
    private readonly Lock _gate = new();
    private readonly LookTimes _times = new();
    private Action<LookNews> _say = static _ => { };
    private volatile int _hz;
    private volatile bool _stop;
    private int _width, _height, _started;
    private long _frames, _looked, _rejected;

    public void Start(int width, int height, int hz, Action<LookNews> say)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        (_width, _height, _hz, _say) = (width, height, hz, say);
        try { new Thread(Run) { IsBackground = true, Name = "Mantle look-away camera", Priority = ThreadPriority.BelowNormal }.Start(); }
        catch (Exception e)
        {
            say(new(LookSay.Failed, Reason: LookCameraException.Failed, Detail: PlatformWords.Kind(e)));
            say(new(LookSay.Stopped));
        }
    }

    public void Rate(int hz) => _hz = hz;

    public void Stop() { _stop = true; _wake.Set(); }

    public LookStats Stats
    {
        get
        {
            lock (_gate)
            {
                (double? mean, double? p95) = _times.Read();
                return new(_frames, _looked, _rejected, mean, p95);
            }
        }
    }

    private void Run()
    {
        ILookSource? source = null;
        FaceFinder? finder = null;
        bool released = true;
        try
        {
            try { finder = FaceFinder.Load(); }
            catch (Exception e) { throw LookCameraException.From("the face model could not load", e); }
            if (!_stop) { source = make(); Watch(source, finder); }
        }
        catch (Exception e)
        {
            LookCameraException own = e as LookCameraException ?? LookCameraException.From(LookCameraException.Failed, e);
            if (!_stop) _say(new(LookSay.Failed, Reason: own.Message, Detail: own.Detail));
        }
        finally
        {
            finder?.Forget();
            try { source?.Dispose(); } catch (Exception) { released = false; }
            _say(new(LookSay.Stopped, Released: released));
        }
    }

    private void Watch(ILookSource source, FaceFinder finder)
    {
        LookVideo video = source.Open(_width, _height, Fps);
        if (_stop) return;
        _say(new(LookSay.Watching, Video: video));

        Sight sight = default;
        double took = 0;
        LookAtPicture look = (in LookFrame picture) =>
        {
            long t = Stopwatch.GetTimestamp();
            try { sight = finder.Look(picture); }
            catch (Exception e) { throw LookCameraException.From("the face model failed on a frame", e); }
            took = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        };
        var pace = new LookPace();
        var clock = Stopwatch.StartNew();
        double last = 0;
        bool any = false;
        while (!_stop)
        {
            bool came;
            try { came = source.Wait(TimeSpan.FromMilliseconds(Math.Min(250, silentMs)), _wake); }
            catch (Exception e) when (e is not LookCameraException) { throw LookCameraException.From("the camera stream broke", e); }
            if (_stop) return;
            double now = clock.Elapsed.TotalMilliseconds;
            if (!came)
            {
                if (now - last >= silentMs) throw new LookCameraException(any ? LookCameraException.Silent : LookCameraException.NoVideo);
                continue;
            }
            (last, any) = (now, true);
            bool due = _hz > 0 && pace.Due(now, _hz);
            try { source.Take(due ? look : null); }
            catch (Exception e) when (e is not LookCameraException) { throw LookCameraException.From("the camera stream broke", e); }
            lock (_gate)
            {
                _frames++;
                if (due)
                {
                    _looked++; _rejected = finder.Rejected;
                    _times.Add(took);
                }
            }
            if (due && !_stop) _say(new(LookSay.Seen, sight));
        }
    }
}
