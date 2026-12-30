using System;

namespace Mantle.Core.Features;

/// <summary>
/// lib/features/settings.js and taskmgr.js, prewarmSoon: one window made ahead and kept hidden while its keep-ready switch is
/// on, so its key only has to show it. It is made a minute after the start, two seconds after the switch
/// goes on, never while a listed game is in front (<see cref="Game"/>), and waits for a quiet moment: a busy PC is asked again every 30 s, six times, then it is made anyway. The switch
/// going off lets the hidden window go at once. A kind whose hidden window is used up by its key (Files) says so with
/// <see cref="Used"/> and gets another. One that names <see cref="Parts.Short"/> is also let go when the PC runs short of memory,
/// and asked for again ten minutes later. Made once per window kind; host thread only.
/// </summary>
public sealed class KeepReadyWindow : IDisposable
{
    public static readonly TimeSpan AfterStart = TimeSpan.FromSeconds(60), AfterSwitch = TimeSpan.FromSeconds(2),
        AfterUse = TimeSpan.FromSeconds(4), AfterShort = TimeSpan.FromMinutes(10),
        Again = TimeSpan.FromSeconds(30), Sample = TimeSpan.FromSeconds(1);
    public const int Tries = 6;
    public const double Busy = 60;

    /// <summary>What it works with. <paramref name="Keep"/> hears whether a closed window is to be hidden instead of
    /// destroyed; <paramref name="Make"/> makes the hidden one (null = asked, else why not); <paramref name="Drop"/> lets a hidden one go
    /// and leaves a shown one alone; <paramref name="Cpu"/> is the PC's busy share since it was last asked, 0 to 100; <paramref name="Short"/> is whether memory is short now, and
    /// <paramref name="WhenShort"/> calls back once, on any thread, when it gets short (null = there is no such signal).</summary>
    public sealed record Parts(Action<bool> Keep, Func<string?> Make, Action<string> Drop, Func<double> Cpu,
        Func<bool>? Short = null, Func<Action, IDisposable?>? WhenShort = null);

    readonly string _surface;
    readonly KeepReady _switches;
    readonly HostClock _clock;
    readonly Parts _p;
    readonly Action<string> _log;
    readonly IDisposable _off;
    IDisposable? _timer, _low;
    int _tries;
    bool _on, _resting, _game, _due, _done;   // _due: one is to be made and is not yet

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

    /// Mantle rests (--test-rest only): its windows are destroyed with every other surface; the hidden one is made again after.
    public void Rest(bool on)
    {
        if (_done || on == _resting) return;
        _resting = on;
        Stop();
        if (!_on) return;
        if (on) Guarded(() => _p.Drop("a game runs"));
        else Soon(AfterStart);
    }

    /// A listed game came to the front or left it: none is made meanwhile, and one that was due is made a minute after. The
    /// one already there stays, and memory is still watched.
    public void Game(bool on)
    {
        if (_done || on == _game) return;
        _game = on;
        if (!_due) return;
        _timer?.Dispose(); _timer = null;
        if (on || _resting) return;
        _tries = 0;
        _timer = _clock.Later(AfterStart, Look);
    }

    /// The hidden window was taken by its key, or there was none to take: another is made, once this one has had a moment.
    public void Used() { if (!_done && _on) Soon(AfterUse); }

    void Shorted()
    {
        if (_done || !_on || _low == null) return;                          // it came as the switch, a rest or the exit had already let it go
        Stop();
        _log($"keep ready: {_surface} is let go: this PC is short of memory");
        Guarded(() => _p.Drop("this PC is short of memory"));
        Soon(AfterShort);
    }

    void Soon(TimeSpan wait)
    {
        Stop();
        _tries = 0;
        _due = true;
        if (!_resting && !_game) _timer = _clock.Later(wait, Look);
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
            bool tight = false;
            if (_p.Short != null) Guarded(() => tight = _p.Short());
            if (tight)
            {
                _log($"keep ready: {_surface} was not made ahead (this PC is short of memory); it opens fresh");
                Soon(AfterShort);
                return;
            }
            _due = false;
            string? why = null;
            Guarded(() => why = _p.Make());
            if (why != null) _log($"keep ready: {_surface} was not made ahead ({why}); it opens fresh");
            else if (_p.WhenShort != null) Guarded(() => _low = _p.WhenShort(() => _clock.Post(Shorted)));
        });
    }

    void Guarded(Action act)
    {
        try { act(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _log($"keep ready: {_surface}: {e.GetType().Name}"); }
    }

    void Stop() { _due = false; _timer?.Dispose(); _timer = null; _low?.Dispose(); _low = null; }

    public void Dispose() { _done = true; Stop(); _off.Dispose(); }
}
