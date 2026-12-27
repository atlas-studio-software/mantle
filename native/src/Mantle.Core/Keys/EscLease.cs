using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.Core.Keys;

/// <summary>
/// KEY-029 (lib/popwatch.js, the Esc half): while a pop-up is open the sidecar keeps a bare Esc from the app in front
/// (<c>hotkey {op:'popwatch', on:true, leaseMs, hwnd, nav:false}</c>) and says so with the event <c>popwatch</c>. It is a
/// lease: the sidecar lets go by itself 8 s after the last renewal, so nothing Mantle does or fails to do can keep the
/// key for longer. Renewed every 2.5 s while something is open; with nothing open there is no timer and no call.
/// <para>One call at a time: "off" is never sent past an "on" that is still on its way, and an "on" that answers after
/// the pop-up closed is followed by "off" at once.</para>
/// Host thread only, <see cref="Esc"/> included; never throws.
/// </summary>
public sealed class EscLease
{
    public const int LeaseMs = 8000;
    public static readonly TimeSpan Renew = TimeSpan.FromMilliseconds(2500), CallTimeout = TimeSpan.FromMilliseconds(4000);
    /// A pop-up is asked whether it is still there only once it has had time to appear.
    public const double SettleMs = 1000;

    readonly IPlatform _p;
    readonly IHostScheduler _host;
    readonly Func<long> _front;
    readonly Action<string> _log;
    readonly Dictionary<object, (Func<bool>? Up, double At)> _open = new();
    IDisposable? _tick;
    bool _busy, _again, _held, _game;
    long _sentFront;
    readonly HashSet<string> _said = new();

    /// <param name="front">Mantle's own window that has the keyboard, or 0: the sidecar leaves an Esc for it to it.</param>
    public EscLease(IPlatform platform, IHostScheduler host, Func<long> front, Action<string>? log = null)
    {
        _p = platform ?? throw new ArgumentNullException(nameof(platform));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _front = front ?? throw new ArgumentNullException(nameof(front));
        _log = log ?? (_ => { });
        _p.On("popwatch", OnEvent);
        _p.OnReady(() => { _held = false; if (Wanted) Go(); });   // a new sidecar keeps nothing yet
    }

    /// The sidecar kept (or, in a test run, saw) a bare Esc while something is open.
    public event Action? Esc;

    bool Wanted => _open.Count > 0 && !_game;

    /// <summary>A pop-up opened. <paramref name="up"/> says whether it is still there: one that went without closing is
    /// let go at the next renewal.</summary>
    public void Open(object who, Func<bool>? up = null)
    {
        _open[who] = (up, _host.NowMs);
        if (Wanted) Go();
    }

    /// It closed, however it closed.
    public void Close(object who) { if (_open.Remove(who)) Go(); }

    /// A game runs: Esc is the game's, whatever is open. Pop-ups still close on it, they just do not keep it.
    public void Game(bool on) { if (_game == on) return; _game = on; Go(); }

    /// Another window came to the front: the sidecar has to know whether it is one of Mantle's.
    public void FrontChanged() { if (Wanted && Front() != _sentFront) Go(); }

    void Go()
    {
        _tick?.Dispose(); _tick = null;
        if (Wanted) _tick = _host.Delay(Renew, Tick);
        _ = PumpAsync();
    }

    void Tick()
    {
        foreach (var (who, one) in _open.ToArray())
            if (one.Up is { } up && _host.NowMs - one.At >= SettleMs && !Still(up)) {
                _open.Remove(who);
                Say("a pop-up went away without closing, so Esc is no longer kept for it");
            }
        Go();
    }

    static bool Still(Func<bool> up) { try { return up(); } catch (Exception) { return false; } }
    long Front() { try { return _front(); } catch (Exception) { return 0; } }

    async Task PumpAsync()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try {
            do {
                _again = false;
                if (!_p.Status.Ready) { _held = false; break; }   // its hooks went with it; OnReady asks again
                if (Wanted) {
                    _held = true;   // from here on it may be held, whatever the answer
                    var args = new JsonObject { ["op"] = "popwatch", ["on"] = true, ["leaseMs"] = LeaseMs, ["hwnd"] = _sentFront = Front(), ["nav"] = false };
                    var r = await _p.CallAsync("hotkey", args, CallTimeout);
                    if (!r.Ok) Say($"Esc also reaches the app in front while a pop-up is open: {r.Error}");
                    if (!Wanted) _again = true;
                } else if (_held) {
                    _held = false;
                    var r = await _p.CallAsync("hotkey", new JsonObject { ["op"] = "popwatch", ["on"] = false }, CallTimeout);
                    if (!r.Ok) Say($"the sidecar did not confirm that it let Esc go ({r.Error}); it does so by itself within {LeaseMs / 1000} s");
                }
            } while (_again);
        }
        catch (Exception e) { Say("Esc could not be asked for: " + e.GetType().Name); }
        finally { _busy = false; }
    }

    void OnEvent(PlatformEvent e)
    {
        if (e.Body.ValueKind != JsonValueKind.Object || !e.Body.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String) return;
        if (op.GetString() == "esc") { if (_open.Count > 0) Esc?.Invoke(); return; }
        // the lease ran out or the hook failed: the next renewal asks again, so a hook that keeps failing is not asked in a loop
        if (op.GetString() == "off" && Wanted && e.Body.TryGetProperty("why", out var w) && w.ValueKind == JsonValueKind.String && w.GetString() != "asked")
            Say($"the sidecar let Esc go while a pop-up is open ({w.GetString()})");
    }

    /// Each line once per run, not once per renewal.
    void Say(string line) { if (_said.Count < 20 && _said.Add(line)) _log("pop-up watch: " + line); }
}

/// <summary>One press of a key can arrive on two roads, Mantle's own hook and the sidecar's event: whichever comes first
/// counts, and the other road's copy of it does not.</summary>
public sealed class OnePress
{
    public const double SameMs = 250;
    string? _road;
    double _at;

    public bool Take(string road, double nowMs)
    {
        if (_road != null && _road != road && nowMs - _at < SameMs) return false;
        _road = road; _at = nowMs;
        return true;
    }
}
