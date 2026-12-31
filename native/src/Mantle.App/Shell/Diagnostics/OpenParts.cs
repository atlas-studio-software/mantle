using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Diagnostics;

/// <summary>--test only: what an opening spends the UI thread on. <see cref="Mark"/> names the part that has just ended; <see cref="End"/>
/// writes them in one line, "parts of ...: Build 12, new Window 8 = 90 ms", and for the next <see cref="AfterMs"/> ms a thread
/// of its own asks the UI thread for an answer again and again: "after ...: held 44 ms at +3", the layouts and drawings no handler's own time
/// shows. Everywhere else there is no such object (<see cref="Of"/> gives null) and every call is a null check.</summary>
internal sealed class OpenParts
{
    const int AfterMs = 500, SayMs = 12;

    readonly string _what;
    readonly Action<string> _log;
    readonly DispatcherQueue _q;
    readonly StringBuilder _said = new();
    readonly long _from = Stopwatch.GetTimestamp();
    long _last;

    OpenParts(string what, Action<string> log, DispatcherQueue q) { _what = what; _log = log; _q = q; _last = _from; }

    public static OpenParts? Of(bool test, string what, Action<string> log, DispatcherQueue q) => test ? new(what, log, q) : null;

    static string Ms(double ms) => ms.ToString("0.#", CultureInfo.InvariantCulture);

    /// The part that ends here (UI thread). One under half a millisecond is not said.
    public void Mark(string part)
    {
        long now = Stopwatch.GetTimestamp();
        double ms = Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
        _last = now;
        if (ms >= .5) _said.Append(_said.Length > 0 ? ", " : "").Append(part).Append(' ').Append(Ms(ms));
    }

    /// Something that happened inside a part, by its time from the start.
    public void Note(string what) => _said.Append(_said.Length > 0 ? ", " : "").Append('[').Append(what).Append(" at ").Append(Ms(Stopwatch.GetElapsedTime(_from).TotalMilliseconds)).Append(']');

    public void End()
    {
        Mark("the rest");
        _log($"parts of {_what}: {_said} = {Ms(Stopwatch.GetElapsedTime(_from).TotalMilliseconds)} ms");
        new Thread(After) { IsBackground = true, Name = "open parts" }.Start();
    }

    void After()
    {
        long from = Stopwatch.GetTimestamp();
        var held = new StringBuilder();
        double most = 0;
        using var ran = new AutoResetEvent(false);
        while (Stopwatch.GetElapsedTime(from).TotalMilliseconds is var at && at < AfterMs)
        {
            long t0 = Stopwatch.GetTimestamp();
            if (!_q.TryEnqueue(DispatcherQueuePriority.High, () => { try { ran.Set(); } catch (ObjectDisposedException) { } })) return;
            if (!ran.WaitOne(5000)) break;
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            most = Math.Max(most, ms);
            if (ms >= SayMs) held.Append(held.Length > 0 ? ", " : "").Append(Ms(ms)).Append(" ms at +").Append(Ms(at));
            Thread.Sleep(1);
        }
        _log($"after {_what}: held {(held.Length > 0 ? held.ToString() : "never " + SayMs + " ms")} (longest {Ms(most)} ms)");
    }
}
