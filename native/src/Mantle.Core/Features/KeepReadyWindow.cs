using System;

namespace Mantle.Core.Features;

/// <summary>
/// lib/features/settings.js and taskmgr.js, prewarmSoon: one window made ahead and kept hidden while its keep-ready switch is
/// on, so its key only has to show it. It is made a minute after the start (or after a game), two seconds after the switch
/// goes on, and waits for a quiet moment: a busy PC is asked again every 30 s, six times, then it is made anyway. The switch
/// going off lets the hidden window go at once. Made once per window kind; host thread only.
/// </summary>
public sealed class KeepReadyWindow : IDisposable
{
    public static readonly TimeSpan AfterStart = TimeSpan.FromSeconds(60), AfterSwitch = TimeSpan.FromSeconds(2),
        Again = TimeSpan.FromSeconds(30), Sample = TimeSpan.FromSeconds(1);
    public const int Tries = 6;
    public const double Busy = 60;

    /// <summary>What it works with. <paramref name="Keep"/> hears whether a closed window is to be hidden instead of
    /// destroyed; <paramref name="Make"/> makes the hidden one (null = asked, else why not); <paramref name="Drop"/> lets a hidden one go
    /// and leaves a shown one alone; <paramref name="Cpu"/> is the PC's busy share since it was last asked, 0 to 100.</summary>
    public sealed record Parts(Action<bool> Keep, Func<string?> Make, Action<string> Drop, Func<double> Cpu);

    readonly string _surface;
    readonly KeepReady _switches;
    readonly HostClock _clock;
    readonly Parts _p;
    readonly Action<string> _log;
    readonly IDisposable _off;
    IDisposable? _timer;
    int _tries;
    bool _on, _resting, _done;

    public KeepReadyWindow(string surface, KeepReady switches, HostClock clock, Parts parts, Action<string>? log = null)
    {
        (_surface, _switches, _clock, _p, _log) = (surface, switches, clock, parts, log ?? (_ => { }));
        _off = switches.OnChange((s, on) => { if (s == _surface) Turned(on); });
        _on = switches.Get(surface);
        _p.Keep(_on);
        if (_on) Soon(AfterStart);
    }

    void Turned(bool on)
    {
        if (_done || on == _on) return;
        _on = on;
        _p.Keep(on);
        Stop();
        if (on) Soon(AfterSwitch);
        else Guarded(() => _p.Drop("keep ready is off"));
    }

    /// A game started or ended. Its windows are destroyed with every other surface; the hidden one is made again after.
    public void Rest(bool on)
    {
        if (_done || on == _resting) return;
        _resting = on;
        Stop();
        if (!on && _on) Soon(AfterStart);
    }

    void Soon(TimeSpan wait)
    {
        Stop();
        _tries = 0;
        if (!_resting) _timer = _clock.Later(wait, Look);
    }

    // the share is measured over one second, so a short peak at the wrong moment does not count
    void Look()
    {
        Guarded(() => _p.Cpu());
        _timer = _clock.Later(Sample, () =>
        {
            double cpu = 0;
            Guarded(() => cpu = _p.Cpu());
            _timer = null;
            if (cpu >= Busy && ++_tries <= Tries) { _timer = _clock.Later(Again, Look); return; }
            string? why = null;
            Guarded(() => why = _p.Make());
            if (why != null) _log($"keep ready: {_surface} was not made ahead ({why}); it opens fresh");
        });
    }

    void Guarded(Action act)
    {
        try { act(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _log($"keep ready: {_surface}: {e.GetType().Name}"); }
    }

    void Stop() { _timer?.Dispose(); _timer = null; }

    public void Dispose() { _done = true; Stop(); _off.Dispose(); }
}
