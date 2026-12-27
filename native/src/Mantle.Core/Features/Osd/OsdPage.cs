using System;
using System.Collections.Generic;
using Mantle.Core.Features.Toasts;

namespace Mantle.Core.Features.Osd;

// Is there a pop-up to draw on at all (lib/features/osd.js pageDied, onHang, remake)? Electron's page can crash or
// stop responding; the native one can fail to be made, throw while it draws, or not answer a show. The rule is the
// same: while it is broken the volume keys are Windows' (its own pop-up then works), the pop-up is made again, at
// most MaxRemakes times in SpanMs, and past that the keys stay Windows' until Mantle restarts. Never an empty box.
public sealed class OsdPage
{
    public const int MaxRemakes = 3;
    public const int SpanMs = 10 * 60000;
    public const int AnswerMs = 2000;    // a show not drawn in this long: the keys go back to Windows at once
    public const int HangMs = 10000;     // ... and in this long: it is made again
    public const int LoadMs = 20000;     // a re-made pop-up that never said it is ready is made again

    readonly IToastClock _clock;
    readonly Action _changed, _back;
    readonly Action<int> _remake;
    readonly Action<string> _log;
    readonly List<double> _remakes = new();
    IDisposable? _t, _defer;
    string? _why, _gaveUp;
    bool _silent, _stopped;

    /// <param name="changed">Usable or not changed: say the health again.</param>
    /// <param name="remake">Make the surface's window again (which re-make this is).</param>
    /// <param name="back">A re-made or silent pop-up works again: check the keys, then they are Mantle's again.</param>
    public OsdPage(IToastClock clock, Action changed, Action<int> remake, Action back, Action<string> log)
    {
        _clock = clock; _changed = changed; _remake = remake; _back = back; _log = log;
    }

    /// <summary>A surface has answered in this run. Before that nothing is expected of it (a run with no windows).</summary>
    public bool Known { get; private set; }
    public int Remakes => _remakes.Count;
    public bool GaveUp => _gaveUp != null;

    /// <summary>Why the volume keys are Windows' because of the pop-up itself; null = it is fine.</summary>
    public string? Unhealthy =>
        _gaveUp ?? (_why != null ? $"the volume pop-up {_why}, so the volume keys went back to Windows while it is made again"
        : _silent ? "the volume pop-up stopped responding, so the volume keys went back to Windows until it answers" : null);

    /// <summary>Why a show is refused; null = it may show.</summary>
    public string? Refuse =>
        _gaveUp != null ? "the pop-up failed too often and is not made again" : _why != null ? "the pop-up is being made again" : null;

    /// <summary>The surface is made and can draw.</summary>
    public void Ready()
    {
        if (_stopped || _gaveUp != null) return;
        Known = true;
        bool was = _why != null || _silent;
        _why = null; _silent = false;
        _t?.Dispose(); _t = null;
        if (!was) return;
        _log("volume pop-up: it works again");
        _back();
    }

    /// <summary>A show went out: it must be drawn. Nothing waits while an earlier show is still unanswered.</summary>
    public void Asked()
    {
        if (_stopped || !Known || _why != null || _gaveUp != null || _t != null) return;
        _t = _clock.Later(AnswerMs, () =>
        {
            _silent = true;
            _log("volume pop-up: it did not draw a show; the volume keys are Windows' until it answers");
            _t = _clock.Later(HangMs - AnswerMs, () => { _t = null; Broke($"stopped responding for {HangMs / 1000} s"); });
            _changed();
        });
    }

    /// <summary>The surface drew what it was told (or was told to hide).</summary>
    public void Drawn()
    {
        if (_why != null) return;   // a last word from the window that is being replaced
        Ready();
    }

    /// <summary>It cannot be made, or threw while drawing.</summary>
    public void Broke(string why)
    {
        if (_stopped || _gaveUp != null || _defer != null) return;
        _t?.Dispose(); _t = null;
        _silent = false;
        double now = _clock.NowMs;
        _remakes.RemoveAll(t => now - t >= SpanMs);
        if (_remakes.Count >= MaxRemakes)
        {
            _gaveUp = $"the volume pop-up failed {_remakes.Count + 1} times in {SpanMs / 60000} minutes (last: it {why}), so the volume keys stay Windows’ until Mantle restarts";
            _why = null;
            _log($"volume pop-up: it {why} again; not made again ({MaxRemakes} re-makes in {SpanMs / 60000} min already), the volume keys stay Windows'");
            _changed();
            return;
        }
        _remakes.Add(now);
        _why = why;
        _log($"volume pop-up: it {why}; making it again (re-make {_remakes.Count} of {MaxRemakes} in {SpanMs / 60000} min)");
        _changed();
        int nth = _remakes.Count;
        // not from inside the failure itself: the surface is still unwinding
        _defer = _clock.Later(1, () =>
        {
            _defer = null;
            if (_stopped || _gaveUp != null) return;
            _t = _clock.Later(LoadMs, () => { _t = null; Broke($"was made again but was not ready in {LoadMs / 1000} s"); });
            _remake(nth);
        });
    }

    public void Stop() { _stopped = true; _t?.Dispose(); _defer?.Dispose(); _t = _defer = null; }
}
