using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>
/// One send in flight, only the newest value waiting, at least <c>minGapMs</c> between starts (ui/bar/qs-send.js). The
/// value already in flight is not sent again and drops what waits; the last value sent well is not repeated. Used from one
/// thread; <c>onIdle</c> runs when the last send answered and nothing waits.
/// </summary>
public sealed class LatestSender<T>
{
    readonly Func<T, Task<bool>> _send;
    readonly Action<TimeSpan, Action> _later;
    readonly Func<double> _now;
    readonly double _gap;
    readonly Action? _onIdle;
    bool _inFlight, _pending, _timer, _hasLast, _lastOk;
    T _wanted = default!, _last = default!;
    double _sentAt = double.NegativeInfinity;

    public LatestSender(Func<T, Task<bool>> send, Action<TimeSpan, Action> later, Func<double> nowMs, double minGapMs = 0, Action? onIdle = null)
    {
        _send = send; _later = later; _now = nowMs; _gap = minGapMs; _onIdle = onIdle;
    }

    public bool Busy => _inFlight || _pending;

    /// False when there was nothing new to send.
    public bool Push(T v)
    {
        bool same = _hasLast && EqualityComparer<T>.Default.Equals(v, _last);
        if (!_inFlight && !_pending && same && _lastOk) return false;
        if (_inFlight && same) { _pending = false; return false; }
        _wanted = v;
        _pending = true;
        Pump();
        return true;
    }

    void Pump()
    {
        if (_inFlight || !_pending) return;
        double wait = _gap - (_now() - _sentAt);
        if (wait > 0) {
            if (_timer) return;
            _timer = true;
            _later(TimeSpan.FromMilliseconds(wait), () => { _timer = false; Pump(); });
            return;
        }
        _pending = false;
        _inFlight = true;
        _sentAt = _now();
        _hasLast = true;
        _last = _wanted;
        _lastOk = false;
        _ = RunAsync(_last);
    }

    async Task RunAsync(T v)
    {
        bool ok;
        try { ok = await _send(v).ConfigureAwait(true); }
        catch (Exception) { ok = false; }   // the send says its own failure; the value may be sent again
        _inFlight = false;
        _lastOk = ok;
        Pump();
        if (!_inFlight && !_pending) _onIdle?.Invoke();
    }
}
