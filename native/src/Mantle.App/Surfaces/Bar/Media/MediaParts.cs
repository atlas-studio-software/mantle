using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Surfaces.Bar.Media;

/// <summary>--test only: what one "media" payload costs the UI thread, in one line: "media parts: text 9, chip 3 = 12 ms, gc 0".
/// For the next <see cref="AfterMs"/> ms a thread of its own asks the UI thread for an answer again and again, and says the longest
/// wait: the pictures, layouts and drawings that follow outside the handler. In a real run there is no such object and every
/// call is a null check.</summary>
internal sealed class MediaParts
{
    const int AfterMs = 400, SayMs = 12;
    readonly Action<string> _log;
    readonly DispatcherQueue _q;
    readonly StringBuilder _said = new();
    readonly long _from = Stopwatch.GetTimestamp();
    readonly double _gc = Gc();
    long _last;

    MediaParts(Action<string> log, DispatcherQueue q) { _log = log; _q = q; _last = _from; }
    public static MediaParts? Of(bool test, Action<string> log, DispatcherQueue q) => test ? new(log, q) : null;

    static double Gc() => GC.GetTotalPauseDuration().TotalMilliseconds;
    static string Ms(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

    /// The part that ends here (UI thread). A tenth of a millisecond is the least that is said.
    public void Mark(string part)
    {
        long now = Stopwatch.GetTimestamp();
        double ms = Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
        _last = now;
        if (ms >= .1) _said.Append(_said.Length > 0 ? ", " : "").Append(part).Append(' ').Append(Ms(ms));
    }

    /// <paramref name="drawn"/>: false for a payload that changed nothing on screen.
    public void End(bool drawn)
    {
        Mark("rest");
        string line = $"media parts{(drawn ? "" : " (nothing new)")}: {_said} = {Ms(Stopwatch.GetElapsedTime(_from).TotalMilliseconds)} ms, gc {Ms(Gc() - _gc)}";
        new Thread(() => After(line)) { IsBackground = true, Name = "media parts" }.Start();
    }

    void After(string line)
    {
        double gc = Gc(), most = 0;
        long from = Stopwatch.GetTimestamp();
        var held = new StringBuilder();
        using var ran = new AutoResetEvent(false);
        while (Stopwatch.GetElapsedTime(from).TotalMilliseconds is var at && at < AfterMs) {
            long t0 = Stopwatch.GetTimestamp();
            if (!_q.PostUi("media parts", DispatcherQueuePriority.High, () => { try { ran.Set(); } catch (ObjectDisposedException) { } })) return;
            if (!ran.WaitOne(5000)) break;
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            most = Math.Max(most, ms);
            if (ms >= SayMs) held.Append(' ').Append(Ms(ms)).Append(" at +").Append(Ms(at));
            Thread.Sleep(1);
        }
        _log($"{line}; after it: longest {Ms(most)} ms{(held.Length > 0 ? " (" + held.ToString().Trim() + ")" : "")}, gc {Ms(Gc() - gc)}");
    }
}
