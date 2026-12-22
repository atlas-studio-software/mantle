using System;
using System.Threading.Tasks;

namespace Mantle.Core.Args;

/// <summary>
/// main.js askProtocolAge (CORE-018, LAU-275): is the sidecar new enough to be trusted with the shell? A ping with no answer is
/// asked again after 2, 5 and 15 s and is never read as an old exe. All calls come on one thread, the caller's.
/// </summary>
/// <param name="ask">one ping (ProcessPlatform.ProtocolAgeAsync)</param>
/// <param name="gone">Mantle is quitting or paused, so nobody wants the answer</param>
/// <param name="wait">the pause before the next ask, in ms</param>
/// <param name="waiting">the shell pieces say why nothing has happened yet</param>
public sealed class FirstPing(Func<ValueTask<(bool Current, bool? DpiAware, bool Answered, string Reason)>> ask, Func<bool> gone, Func<int, Task> wait,
    Action<string> waiting, Action<string> log)
{
    int _gen;

    /// The answer, or the reason there is none after the last ask. Null: a newer sidecar start, a quit or a pause came first; do nothing.
    public async Task<(bool Current, bool? DpiAware, bool Answered, string Reason)?> AskAsync()
    {
        int gen = ++_gen;
        bool Stale() => gen != _gen || gone();
        for (int n = 0; ; n++) {
            var age = await ask().ConfigureAwait(true);
            if (Stale()) return null;
            var v = StartWake.Ping(age.Current, age.Answered, age.Reason, n);
            if (v.Next is StartWake.PingNext.Go or StartWake.PingNext.Old) {
                if (n > 0) log($"mantle: the sidecar answered its ping on ask {n + 1}: {age.Reason}");
                return age;
            }
            if (v.Next == StartWake.PingNext.GiveUp) return age with { Reason = v.Reason };
            log("mantle: " + v.Reason);
            waiting(v.Reason);
            await wait(v.WaitMs).ConfigureAwait(true);
            if (Stale()) return null;
        }
    }
}
