using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.BarShell;

/// <summary>
/// The bar is placed again after a live start (BAR-151, CORE-017; main.js applyLive): at 300 ms, 1.5 s and 6 s, because
/// Windows may still be moving its own taskbar and the work area then. Each time without asking first whether it is
/// needed: a move that quietly did not take looks just like a move that was never needed. Three one-shots, no poll. A new
/// start (the sidecar came back) begins them again; an end, or Windows being put back, stops them. One thread only.
/// </summary>
public sealed class BarSettle
{
    public static readonly (int Ms, string Why)[] Times = { (300, "300 ms after start"), (1500, "1.5 s after start"), (6000, "6 s after start") };

    readonly HostClock _clock;
    readonly Action<string> _place;
    readonly Func<bool> _ended;
    readonly List<IDisposable> _waiting = new();

    /// <paramref name="ended"/>: Mantle is on its way out, or Windows was put back; nothing is moved from then on.
    public BarSettle(HostClock clock, Action<string> place, Func<bool> ended) { _clock = clock; _place = place; _ended = ended; }

    public void Start()
    {
        Stop();
        if (_ended()) return;
        foreach (var (ms, why) in Times) _waiting.Add(_clock.Later(TimeSpan.FromMilliseconds(ms), () => Due(why)));
    }

    public void Stop()
    {
        foreach (var t in _waiting) t.Dispose();
        _waiting.Clear();
    }

    void Due(string why)
    {
        if (_ended()) { Stop(); return; }
        _place(why);
    }
}
