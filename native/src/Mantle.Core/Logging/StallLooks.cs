using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Logging;

/// How the scheduler had a thread at one look.
public enum StallThread { Unknown, Blocked, Ready }

/// One look at a held thread, <paramref name="AtMs"/> after the job it holds up was queued; <paramref name="Why"/> is Windows' reason for a wait (KWAIT_REASON).
public readonly record struct StallLook(double AtMs, StallThread Thread, int Why = -1);

public enum StallVerdict { Fine, Held, NoProcessor }

/// <summary>
/// Whether a held UI thread was held by Mantle or by a PC with no processor time to give (the start-up stall meter, Mantle.App's
/// Shell/Diagnostics/StallMeter.cs, and its test). A blocked thread and a computing one are Mantle's; one that could run and
/// was given no processor is not. What was not seen counts as Mantle's.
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
        double ready = 0;
        for (int i = 0; i < looks.Count; i++) {
            var next = i + 1 < looks.Count ? looks[i + 1] : new StallLook(heldMs, StallThread.Ready);
            if (looks[i].Thread == StallThread.Ready && next.Thread == StallThread.Ready && next.AtMs > looks[i].AtMs) ready += next.AtMs - looks[i].AtMs;
        }
        double none = ready - cpuMs - pausedMs;
        return none <= 0 ? 0 : none > heldMs ? heldMs : none;
    }

    /// Held for the limit or longer is Mantle's fault, unless what is left without the time it got no processor is under it.
    public static StallVerdict Judge(double heldMs, double noProcessorMs, double limitMs) =>
        heldMs < limitMs ? StallVerdict.Fine : heldMs - noProcessorMs >= limitMs ? StallVerdict.Held : StallVerdict.NoProcessor;

    /// "12 looks: 3 blocked (a page from disk 2, a wait it asked for 1), 9 ready, 0 unknown".
    public static string Words(IReadOnlyList<StallLook> looks)
    {
        var blocked = looks.Where(l => l.Thread == StallThread.Blocked).ToList();
        string why = blocked.Count == 0 ? "" : " (" + string.Join(", ", blocked.GroupBy(l => Reason(l.Why)).OrderByDescending(g => g.Count()).Select(g => g.Key + " " + g.Count())) + ")";
        return $"{looks.Count} look(s): {blocked.Count} blocked{why}, {looks.Count(l => l.Thread == StallThread.Ready)} ready, {looks.Count(l => l.Thread == StallThread.Unknown)} unknown";
    }

    static string Reason(int why) => why switch {
        0 or 7 => "a file or a driver", 2 or 9 => "a page from disk", 4 or 11 => "a sleep", 5 or 12 => "suspended", 6 => "a wait it asked for",
        13 => "a window message", 15 => "a queue", 17 => "another process' answer", 27 or 28 or 29 or 34 => "a lock in Windows", _ => "reason " + why,
    };
}
