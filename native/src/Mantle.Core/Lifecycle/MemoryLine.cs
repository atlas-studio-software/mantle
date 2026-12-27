using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Mantle.Core.Lifecycle;

/// One program's memory in MB, or why it is not known.
public readonly record struct MemoryOf(double PrivateMb, double WorkingSetMb, string? Why = null);

/// <summary>
/// CORE-020, LOG-019 (main.js logMemory): one line 30 s after start and one every 30 min, so a slow leak is in the log
/// before anybody looks for it. Native is one process, so the line has Mantle's own private memory and working set, the
/// managed heap in it, and each helper program. Between two lines there is one waiting timer and nothing else; while
/// Mantle rests for a game there is not even that. Host thread; never throws.
/// </summary>
public sealed class MemoryLine : IDisposable
{
    public static readonly TimeSpan First = TimeSpan.FromSeconds(30), Every = TimeSpan.FromMinutes(30);

    readonly IHostScheduler _host;
    readonly Func<int, MemoryOf> _read;
    readonly Func<double> _heapMb;
    readonly Func<IEnumerable<(string Name, int? Pid)>> _helpers;
    readonly Action<string> _log;
    readonly int _self;
    IDisposable? _next;
    bool _started, _wroteFirst, _rest, _ended;

    /// <param name="helpers">The helper programs by a fixed name; no pid = not running.</param>
    /// <param name="read">One process's memory (null = Windows is asked).</param>
    public MemoryLine(IHostScheduler host, Func<IEnumerable<(string Name, int? Pid)>> helpers, Action<string> log,
        Func<int, MemoryOf>? read = null, Func<double>? heapMb = null, int? self = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _read = read ?? Ask;
        _heapMb = heapMb ?? (() => GC.GetTotalMemory(false) / 1048576.0);
        _self = self ?? Environment.ProcessId;
    }

    public void Start() { if (_started || _ended) return; _started = true; Arm(); }

    /// A game rest: no timer, no line. The wake starts the wait again.
    public void Rest(bool on)
    {
        if (_rest == on) return;
        _rest = on;
        if (on) { _next?.Dispose(); _next = null; }
        else if (_started && !_ended) Arm();
    }

    void Arm()
    {
        _next?.Dispose(); _next = null;
        if (_rest) return;
        _next = _host.Delay(_wroteFirst ? Every : First, () => {
            if (_ended || _rest) return;
            Write(_wroteFirst ? "every 30 min" : "30 s after start");
            _wroteFirst = true;
            Arm();
        });
    }

    /// The line, now.
    public void Write(string tag) => _log($"mantle: memory ({tag}): {Text()}");

    public string Text()
    {
        var parts = new List<string> { $"Mantle pid {_self}: {Say(Read(_self))}, managed heap {Heap()}" };
        try { parts.AddRange(_helpers().Select(h => h.Pid is { } pid ? $"{h.Name} pid {pid}: {Say(Read(pid))}" : $"{h.Name}: not running")); }
        catch (Exception e) { parts.Add($"the helper programs could not be listed ({e.GetType().Name})"); }
        return string.Join(" | ", parts);
    }

    MemoryOf Read(int pid) { try { return _read(pid); } catch (Exception e) { return new(0, 0, e.GetType().Name); } }
    string Heap() { try { return Mb(_heapMb()); } catch (Exception e) { return $"unknown ({e.GetType().Name})"; } }
    static string Say(MemoryOf m) => m.Why is { } why ? $"unknown ({why})" : $"private {Mb(m.PrivateMb)}, working set {Mb(m.WorkingSetMb)}";
    static string Mb(double v) => v.ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    static MemoryOf Ask(int pid)
    {
        try {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return new(p.PrivateMemorySize64 / 1048576.0, p.WorkingSet64 / 1048576.0);
        }
        catch (ArgumentException) { return new(0, 0, "it has ended"); }
    }

    public void Dispose() { _ended = true; _next?.Dispose(); _next = null; }
}
