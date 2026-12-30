using System;
using System.Threading.Tasks;
using Mantle.Core.Features;

namespace Mantle.Core.Platform;

/// <summary>A switch to a window that Windows seemed to refuse. The helper looks at the front window the moment it asked, and
/// Windows may be a little later, above all with a dialog the app has open: the window that was asked for, or one that belongs to
/// it, in front a moment later is a switch that worked. So is one whose answer came too late: the window may well be there.</summary>
public static class LateSwitch
{
    /// How long after "Windows kept another window in front", or after no answer in time, the front window is looked at again, and how often.
    public const int WaitMs = 300, StepMs = 50;
    const string KeptFront = "Windows kept another window in front";   // the helper's words (sidecar/Desktops.cs Activate)

    /// <summary>Whether it worked after all. <paramref name="inFront"/>: the window in front is this one (its handle in digits) or
    /// belongs to it; asked only for that one refusal or when <paramref name="timedOut"/> (the helper did not answer in time),
    /// and never in a test run. <paramref name="stopped"/>: nobody waits for the answer any more.</summary>
    public static async Task<bool> CameAfterAll(string? hwnd, string? refusal, bool timedOut, Func<string, bool>? inFront, HostClock clock, bool test, Func<bool>? stopped = null)
    {
        if (test || hwnd is null || inFront is null || !timedOut && refusal?.StartsWith(KeptFront, StringComparison.Ordinal) != true) return false;
        for (int waited = 0; ; waited += StepMs)
        {
            if (inFront(hwnd)) return true;
            if (waited >= WaitMs || stopped?.Invoke() == true) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(StepMs), clock.Time).ConfigureAwait(true);
        }
    }
}
