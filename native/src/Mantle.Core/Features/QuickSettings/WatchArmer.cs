using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>What one try at arming a watch did: armed, refused with why, or refused for good (an older sidecar).</summary>
public readonly record struct ArmTry(bool Ok, string? Why, bool Final)
{
    public static readonly ArmTry Armed = new(true, null, false);
    public static ArmTry Refused(string? why) => new(false, why, false);
    public static readonly ArmTry Never = new(false, null, true);
}

/// <summary>
/// Arms the sidecar's watches and tries a failed one again after 2, 5, 15 and 60 s (main.js makeWatchArmer): one timeout
/// must not freeze a readout until the next restart. A newer arm of the same name replaces an older one's tries; while
/// something blocks it (the sidecar is down, Mantle is quitting) nothing is tried, as the next start arms it again.
/// </summary>
public sealed class WatchArmer
{
    public static readonly int[] RetrySeconds = { 2, 5, 15, 60 };

    readonly IHostScheduler _host;
    readonly Action<string> _log;
    readonly Func<string?> _blocked;
    readonly Dictionary<string, Func<Task<ArmTry>>> _arms = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _run = new(StringComparer.Ordinal);
    readonly Dictionary<string, IDisposable> _waiting = new(StringComparer.Ordinal);

    public WatchArmer(IHostScheduler host, Action<string> log, Func<string?> blocked) { _host = host; _log = log; _blocked = blocked; }

    /// The watches waiting for another try.
    public IReadOnlyCollection<string> Pending => _waiting.Keys;

    public Task ArmAsync(string name, Func<Task<ArmTry>> arm)
    {
        _arms[name] = arm;
        int run = _run[name] = _run.GetValueOrDefault(name) + 1;
        if (_waiting.Remove(name, out var t)) t.Dispose();
        return TryAsync(name, run, 1);
    }

    /// Every watch asked for so far, armed again (after a sleep: the sidecar may have lost them without saying so).
    public async Task RearmAllAsync()
    {
        var all = new List<Task>();
        foreach (var kv in new List<KeyValuePair<string, Func<Task<ArmTry>>>>(_arms)) all.Add(ArmAsync(kv.Key, kv.Value));
        await Task.WhenAll(all).ConfigureAwait(true);
    }

    async Task TryAsync(string name, int run, int tries)
    {
        if (_blocked() != null) return;
        ArmTry r;
        try { r = await _arms[name]().ConfigureAwait(true); }
        catch (Exception e) { r = ArmTry.Refused(PlatformWords.Why(e)); }
        if (_run[name] != run) return;   // a newer arm took over
        if (r.Ok) {
            if (tries > 1) _log($"mantle: the {name} watch is armed (it took {tries} tries)");
            return;
        }
        if (r.Final || _blocked() != null) return;
        string why = string.IsNullOrWhiteSpace(r.Why) ? "it did not say why" : r.Why!;
        if (tries > RetrySeconds.Length) {
            _log($"mantle: the {name} watch could not be armed after {tries} tries ({why}); it is tried again when the sidecar restarts or the PC wakes");
            return;
        }
        int s = RetrySeconds[tries - 1];
        _log($"mantle: the {name} watch did not arm ({why}); trying again in {s} s (retry {tries} of {RetrySeconds.Length})");
        _waiting[name] = _host.Delay(TimeSpan.FromSeconds(s), () => {
            _waiting.Remove(name);
            if (_run[name] == run) _ = TryAsync(name, run, tries + 1);
        });
    }
}

/// <summary>
/// After a gap (a wake, an unlock) the readouts are read again 3 s after the last sign of it and once more 20 s after;
/// signs close together make one round, their reasons joined (main.js gapReread).
/// </summary>
public sealed class GapReader
{
    public static readonly int[] PassSeconds = { 3, 20 };

    readonly IHostScheduler _host;
    readonly Action<int, string> _pass;
    readonly List<string> _whys = new();
    readonly List<IDisposable> _timers = new();

    public GapReader(IHostScheduler host, Action<int, string> pass) { _host = host; _pass = pass; }

    public void Trigger(string why)
    {
        foreach (var t in _timers) t.Dispose();
        _timers.Clear();
        if (!_whys.Contains(why)) _whys.Add(why);
        for (int i = 0; i < PassSeconds.Length; i++) {
            int pass = i;
            _timers.Add(_host.Delay(TimeSpan.FromSeconds(PassSeconds[i]), () => {
                string all = string.Join(" and ", _whys);
                bool last = pass == PassSeconds.Length - 1;
                if (last) { _whys.Clear(); _timers.Clear(); }
                _pass(pass, pass == 0 ? all : $"{all}, {PassSeconds[pass]} s on");
            }));
        }
    }
}
