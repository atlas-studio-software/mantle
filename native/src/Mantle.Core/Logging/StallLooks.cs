using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Logging;

/// How the scheduler had a thread at one look.
public enum StallThread { Unknown, Blocked, Ready }

/// One look at a held thread, <paramref name="AtMs"/> after the job it holds up was queued; <paramref name="Why"/> is Windows' reason for a wait (KWAIT_REASON).
public readonly record struct StallLook(double AtMs, StallThread Thread, int Why = -1);

/// A stretch of a stall, in ms after the job was queued.
public readonly record struct StallSpan(double From, double To);

public enum StallVerdict { Fine, Held, NotJudged }

/// <summary>
/// Whether a held UI thread was held by Mantle or by a PC with no processor time to give (the start-up stall meter, Mantle.App's
/// Shell/Diagnostics/StallMeter.cs, and its test). A blocked thread and a computing one are Mantle's; one that could run and
/// was given no processor is not. The looking thread can stand still itself, and then it sees nothing: a time in which it AND a
/// thread of another process stood still is the whole PC's; one in which only Mantle's stood still is a hold of Mantle's process.
/// What nothing explains counts as Mantle's.
/// </summary>
public static class StallLooks
{
    /// A KTHREAD_STATE: running, or in one of the queues for a processor, is ready; waiting is blocked; anything else is not known.
    public static StallThread Of(int state) => state switch { 1 or 2 or 3 or 7 => StallThread.Ready, 5 => StallThread.Blocked, _ => StallThread.Unknown };

    /// <summary>How long the thread could run and got no processor (ms, never below 0 or over the stall). Only the time between two
    /// looks that both found it ready counts, the last look standing next to the job's own run, when it ran for certain. All its
    /// processor time in the stall comes off that, and so does every pause of the runtime's (a collection stops the looking thread
    /// too, so no look can see one).</summary>
    public static double NoProcessorMs(double heldMs, double cpuMs, double pausedMs, IReadOnlyList<StallLook> looks)
    {
        double none = Ready(heldMs, looks).Sum(s => s.To - s.From) - cpuMs - pausedMs;
        return none <= 0 ? 0 : none > heldMs ? heldMs : none;
    }

    /// The stretches between two looks that both found the thread ready, the last one up to the job's own run.
    public static List<StallSpan> Ready(double heldMs, IReadOnlyList<StallLook> looks)
    {
        var ready = new List<StallSpan>();
        for (int i = 0; i < looks.Count; i++) {
            var next = i + 1 < looks.Count ? looks[i + 1] : new StallLook(heldMs, StallThread.Ready);
            if (looks[i].Thread == StallThread.Ready && next.Thread == StallThread.Ready && next.AtMs > looks[i].AtMs) ready.Add(new(looks[i].AtMs, next.AtMs));
        }
        return ready;
    }

    /// How long after queueing a job may run for the UI thread to count as free all the while it was being queued.
    public const double AtOnceMs = 20;

    /// <summary>How much of a stall is not Mantle's (ms, never below 0 or over the stall): the thread was ready without a processor
    /// (<paramref name="ready"/>); the meter's thread in Mantle and the witness in another process both stood still; or the time went
    /// into queueing the job (<paramref name="queueMs"/>), which then ran at once. No stretch counts twice, and the thread's
    /// processor time and the runtime's pauses come off, as in <see cref="NoProcessorMs"/>. A job that ran before the queueing
    /// returned says nothing about when it went in, so that time needs the witness.</summary>
    public static double NotMantlesMs(double heldMs, double cpuMs, double pausedMs, double queueMs, IReadOnlyList<StallSpan> ready, IReadOnlyList<StallSpan> meterStill, IReadOnlyList<StallSpan> witnessStill)
    {
        var spans = new List<StallSpan>(ready);
        foreach (var m in meterStill)
            foreach (var w in witnessStill) spans.Add(new(System.Math.Max(m.From, w.From), System.Math.Min(m.To, w.To)));
        if (queueMs <= heldMs && heldMs - queueMs <= AtOnceMs) spans.Add(new(0, queueMs));
        double sum = 0, upTo = 0;
        foreach (var s in spans.OrderBy(s => s.From)) {
            double from = System.Math.Max(s.From, upTo), to = System.Math.Min(s.To, heldMs);
            if (to > from) { sum += to - from; upTo = to; }
        }
        double none = sum - cpuMs - pausedMs;
        return none <= 0 ? 0 : none;
    }

    /// Held for the limit or longer is Mantle's fault, unless what is left without the time that is not Mantle's is under it.
    public static StallVerdict Judge(double heldMs, double notMantlesMs, double limitMs) =>
        heldMs < limitMs ? StallVerdict.Fine : heldMs - notMantlesMs >= limitMs ? StallVerdict.Held : StallVerdict.NotJudged;

    /// "12 looks: 3 blocked (a page from disk 2, a wait it asked for 1), 9 ready, 0 unknown".
    public static string Words(IReadOnlyList<StallLook> looks)
    {
        var blocked = looks.Where(l => l.Thread == StallThread.Blocked).ToList();
        string why = blocked.Count == 0 ? "" : " (" + string.Join(", ", blocked.GroupBy(l => Reason(l.Why)).OrderByDescending(g => g.Count()).Select(g => g.Key + " " + g.Count())) + ")";
        return $"{looks.Count} look(s): {blocked.Count} blocked{why}, {looks.Count(l => l.Thread == StallThread.Ready)} ready, {looks.Count(l => l.Thread == StallThread.Unknown)} unknown";
    }

    static string Reason(int why) => why switch {
        0 or 7 => "a file or a driver", 2 or 9 => "a page from disk", 4 or 11 => "a sleep", 5 or 12 => "suspended", 6 => "a wait it asked for",
        13 => "a window message", 15 => "a queue", 17 => "another process' answer", 27 or 28 or 29 or 34 => "a lock in Windows", 37 => "a lock inside Mantle", _ => "reason " + why,
    };
}
