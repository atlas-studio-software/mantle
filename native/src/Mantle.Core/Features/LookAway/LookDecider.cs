using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.LookAway;

internal enum Verdict { Ignored, Away, Looking, Between }

internal enum Want { Nothing, Cover, Reveal }

internal readonly record struct Judged(Verdict Verdict, string Why);

internal readonly record struct Wanted(Want Want, string Why);

/// <summary>How far a head may turn or tilt from the user's usual pose, in degrees.</summary>
internal readonly record struct TurnLimit(double Yaw, double Pitch)
{
    public static readonly TurnLimit Small = new(18, 15), Normal = new(25, 20);

    /// <summary>"small", "normal" or "never" (null: a turn never counts). Anything else is normal.</summary>
    public static TurnLimit? Of(string? turn) => turn switch { "small" => Small, "never" => null, _ => Normal };
}

/// <summary>
/// When is the user looking away, and when is he back? Pure: no camera, no timer, every call takes the time in
/// milliseconds (Electron's lib/features/_lookaway-core.js, rule for rule).
/// <list type="bullet">
/// <item>Away: no face, a face much smaller than his usual one (someone behind him), or his head turned or tilted too far from HIS usual pose.</item>
/// <item>Usual pose: the median of recent pictures where he was looking. Until there is one, only "no face" is away.</item>
/// <item>Cover: away for the whole delay, no key or mouse for a while (either one starts the delay again), and a fresh picture.</item>
/// <item>Reveal: the first picture where he looks again, or any pause.</item>
/// <item>After something else took the cover down, no new cover until he has looked and then looked away again.</item>
/// <item>The first moments after the camera starts are ignored: its first pictures are dark, and dark is no face.</item>
/// </list>
/// </summary>
internal sealed class LookDecider
{
    /// <summary>Away this long before the blur (the option), and what a turned head means (the option).</summary>
    public long DelayMs { get; set; } = 1500;
    public string Turn { get; set; } = "normal";

    /// <summary>No blur this soon after a key or the mouse.</summary>
    public long QuietMs { get; init; } = 3000;
    /// <summary>Pictures this soon after the camera started are not trusted.</summary>
    public long WarmupMs { get; init; } = 1200;
    /// <summary>A picture older than this decides nothing.</summary>
    public long StaleMs { get; init; } = 1600;

    private const double MinSize = 0.5, StillLooking = 0.75;
    private const int Keep = 40, MinKeep = 4, RelearnFrom = 5, RelearnOf = 8;

    private readonly record struct Seen(double? Yaw, double? Pitch, double Size);

    internal readonly record struct UsualPose(double? Yaw, double? Pitch, double Size, int Pictures);

    private string _paused = "not started";   // empty while watching
    private long? _startedAt, _awaySince;
    private long _lastInput = long.MinValue / 2;
    private (long At, Verdict Verdict, string Why)? _last;
    private bool _covered, _needFresh;
    private readonly List<Seen> _looks = [], _relearn = [];

    public string Paused => _paused;
    public bool Covered => _covered;
    public bool NeedsFreshLook => _needFresh;
    public long? AwaySince => _awaySince;
    public (Verdict Verdict, string Why)? Last => _last is { } l ? (l.Verdict, l.Why) : null;

    /// <summary>His usual pose, or null while it is still being learned.</summary>
    public UsualPose? Usual => _looks.Count < MinKeep ? null : new UsualPose(Median(_looks, 0), Median(_looks, 1), Median(_looks, 2) ?? 0, _looks.Count);

    /// <summary>The camera started, or started again after a pause.</summary>
    public void Start(long now) { _paused = ""; _startedAt = now; _last = null; _awaySince = null; }

    /// <summary>The camera is off. If the cover is up, <see cref="Tick"/> now asks to take it down.</summary>
    public void Pause(string reason) { _paused = reason.Length > 0 ? reason : "paused"; _startedAt = null; _last = null; _awaySince = null; }

    /// <summary>A key or the mouse was used at this time.</summary>
    public void Input(long at)
    {
        if (at <= _lastInput) return;
        _lastInput = at;
        if (_awaySince < at) _awaySince = at;   // he is here: the delay starts again
    }

    /// <summary>One picture's answer.</summary>
    public Judged See(in Sight s, long now)
    {
        if (_paused.Length > 0 || _startedAt is not { } started) return new(Verdict.Ignored, "paused");
        if (now - started < WarmupMs) return new(Verdict.Ignored, "camera warming up");
        Judged j = Judge(s);
        if (_needFresh && now - _lastInput < QuietMs && s is { Face: true, Yaw: not null, Pitch: not null } && j.Why != TooSmall)
        {
            // he took the cover down and works on in this pose: if it holds steady it IS his usual pose now (he sat back,
            // or moved the laptop). Looking at the keyboard while typing never gets here.
            _relearn.Add(new Seen(s.Yaw, s.Pitch, s.Size));
            if (_relearn.Count > RelearnOf) _relearn.RemoveAt(0);
            if (_relearn.Count >= RelearnFrom && Steady())
            {
                _looks.Clear(); _looks.AddRange(_relearn); _relearn.Clear();
                j = Judge(s);
                j = j with { Why = j.Why + " (his usual pose was learned again)" };
            }
        }
        _last = (now, j.Verdict, j.Why);
        if (j.Verdict == Verdict.Looking)
        {
            _looks.Add(new Seen(s.Yaw, s.Pitch, s.Size));
            if (_looks.Count > Keep) _looks.RemoveAt(0);
            _awaySince = null; _needFresh = false; _relearn.Clear();
        }
        else if (j.Verdict == Verdict.Away) _awaySince ??= Math.Max(now, _lastInput);
        return j;
    }

    private const string TooSmall = "a face too small to be him";

    /// <summary>"Between" is the band near the edge: it neither starts nor ends a look away.</summary>
    private Judged Judge(in Sight s)
    {
        if (!s.Face) return new(Verdict.Away, "no face");
        UsualPose? usual = Usual;
        if (usual is { Size: > 0 } big && s.Size > 0 && s.Size < big.Size * MinSize) return new(Verdict.Away, TooSmall);
        if (usual is not { } u) return new(Verdict.Looking, "face (not calibrated yet)");
        if (TurnLimit.Of(Turn) is not { } lim || s.Yaw is not { } yaw || s.Pitch is not { } pitch || u.Yaw is not { } y0 || u.Pitch is not { } p0) return new(Verdict.Looking, "face");
        double dy = Math.Abs(AngleDiff(yaw, y0)), dp = Math.Abs(AngleDiff(pitch, p0));
        if (dy > lim.Yaw) return new(Verdict.Away, "head turned");
        if (dp > lim.Pitch) return new(Verdict.Away, "head tilted");
        return dy <= lim.Yaw * StillLooking && dp <= lim.Pitch * StillLooking ? new(Verdict.Looking, "face") : new(Verdict.Between, "near the edge");
    }

    private bool Steady()
    {
        TurnLimit lim = TurnLimit.Of(Turn) ?? TurnLimit.Normal;
        double yaw = Median(_relearn, 0)!.Value, pitch = Median(_relearn, 1)!.Value;
        foreach (Seen r in _relearn) if (Math.Abs(AngleDiff(r.Yaw!.Value, yaw)) > lim.Yaw / 2 || Math.Abs(AngleDiff(r.Pitch!.Value, pitch)) > lim.Pitch / 2) return false;
        return true;
    }

    /// <summary>The cover went up or down: by us, or by something else (input does it).</summary>
    public void CoverChanged(bool covered, bool mine)
    {
        if (covered) { _covered = mine; return; }
        if (_covered && !mine) { _needFresh = true; _awaySince = null; }
        _covered = false;
    }

    /// <summary>What to do now, and why.</summary>
    public Wanted Tick(long now)
    {
        if (_paused.Length > 0) return new(_covered ? Want.Reveal : Want.Nothing, "paused: " + _paused);
        bool fresh = _last is { } l && now - l.At <= StaleMs;
        if (_covered) return fresh && _last!.Value.Verdict == Verdict.Looking ? new(Want.Reveal, "he looked back") : new(Want.Nothing, "covered, waiting for him to look back");
        if (!fresh) return new(Want.Nothing, _startedAt is { } s && now - s < WarmupMs ? "camera warming up" : "no fresh frame");
        if (_needFresh) return new(Want.Nothing, "shown again by input: waiting for a look, then a new look away");
        if (_last!.Value.Verdict != Verdict.Away || _awaySince is not { } since) return new(Want.Nothing, "looking");
        if (now - _lastInput < QuietMs) return new(Want.Nothing, "keyboard or mouse in use");
        return new(now - since < DelayMs ? Want.Nothing : Want.Cover, $"away for {now - since} ms ({_last.Value.Why})");
    }

    /// <summary>
    /// How long until <see cref="Tick"/> could ask for the cover with no new picture, or null when nothing is running up to it.
    /// </summary>
    public long? DueIn(long now) =>
        _paused.Length == 0 && !_covered && !_needFresh && _awaySince is { } since && _last is { Verdict: Verdict.Away }
            ? Math.Max(1, Math.Max(since + DelayMs, _lastInput + QuietMs) - now) : null;

    /// <summary>Pictures a second worth looking at: every one while covered (looking back must show the screen at once), few while he types.</summary>
    public int Rate(long now) => _paused.Length > 0 ? 0 : _covered ? 10 : now - _lastInput < QuietMs ? 1 : _awaySince is not null ? 4 : 3;

    /// <summary>The difference of two angles the short way round, above -180 and up to 180.</summary>
    internal static double AngleDiff(double a, double b)
    {
        double d = ((a - b) % 360 + 540) % 360 - 180;
        return d == -180 ? 180 : d;
    }

    private static double? Median(List<Seen> from, int which)
    {
        Span<double> x = stackalloc double[Keep + 1];
        int n = 0;
        foreach (Seen r in from) if ((which == 0 ? r.Yaw : which == 1 ? r.Pitch : r.Size) is { } v) x[n++] = v;
        return Median(x[..n]);
    }

    internal static double? Median(Span<double> x)
    {
        if (x.IsEmpty) return null;
        x.Sort();
        int m = x.Length / 2;
        return x.Length % 2 == 1 ? x[m] : (x[m - 1] + x[m]) / 2;
    }
}
