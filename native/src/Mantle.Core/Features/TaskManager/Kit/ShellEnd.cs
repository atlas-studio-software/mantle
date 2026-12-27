using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.TaskManager.Kit;

// A person's own End task: it ends what it names, as Windows' own does. Nothing else in Mantle comes this way: Close, Trim
// and what the games page frees stay on World.Acts, which refuses more.
public sealed partial class TaskShell
{
    public const string NotEnded = "Not ended";
    /// What is said when Windows took the order and the process is there all the same.
    public const string StillThere = "Windows was told to end it, but it is still running";
    private static readonly TimeSpan EndTime = TimeSpan.FromSeconds(12), LookAgain = TimeSpan.FromSeconds(3);

    /// <summary>Why nobody can end this one, not even Windows' own Task Manager; null for every other process.</summary>
    public static string? WhyNeverEnded(int pid, string? file) =>
        pid <= 4 || file?.ToLowerInvariant() is "system" or "registry" or "secure system" or "memory compression" or "idle"
            ? "Windows does not let anyone end this" : null;

    /// <summary>
    /// Ends the processes named, now. The first is the main one, and each goes by its number and the time it started. When all
    /// that the main one started is among them, the whole tree is ended in one go, so what it starts meanwhile goes too; a
    /// program with a row of its own is never taken along. Then the ones still there, one by one. The helper program's
    /// question for a Windows, critical or Mantle process is shown first, and not again for the next one of the same kind;
    /// a critical one asks every time. <paramref name="late"/> hears it when one is still there three seconds later.
    /// </summary>
    public async ValueTask<OpAnswer> EndAsync(IReadOnlyList<(int Pid, string Created)> procs, Action<OpAnswer>? late = null)
    {
        var agreed = new HashSet<string>(StringComparer.Ordinal);
        ValueTask<OpAnswer> End((int Pid, string Created) p, bool tree) =>
            Calls.DoAsync(Op.On("taskmgr.endpid", p.Pid, p.Created, new JsonObject { ["tree"] = tree, ["force"] = true })
                with { OkWord = "End process", Timeout = EndTime, Agreed = agreed }, Asks);

        var here = procs.Where(p => World.Find(p.Pid, p.Created) is not null).ToList();
        if (here.Count == 0) return OpAnswer.No(TaskCalls.Gone);

        var left = here;
        var bad = new List<OpAnswer>();
        OpAnswer? dry = null;
        if (here.Count > 1 && here[0] == procs[0] && TreeIsWithin(here))
        {
            var a = await End(here[0], true).ConfigureAwait(true);
            if (a.Cancelled || a.DryRun) return a;
            var ended = Ended(a);
            await RefreshAsync().ConfigureAwait(true);
            left = here.Where(p => !ended.Contains(p.Pid) && World.Find(p.Pid, p.Created) is not null).ToList();
        }
        foreach (var p in left)
        {
            // it went by itself, or its number is another program's by now
            if (World.Find(p.Pid, p.Created) is null) continue;
            var a = await End(p, false).ConfigureAwait(true);
            if (a.Cancelled) { _ = RefreshAsync(); return a; }
            if (a.DryRun) dry ??= a;
            else if (!a.Ok && !WasGone(a)) bad.Add(a);
        }
        if (dry is not null && bad.Count == 0) return dry;
        _ = RefreshAsync();
        if (bad.Count > 0)
        {
            var one = bad.FirstOrDefault(b => b.NeedsAdmin) ?? bad[0];
            var head = here.Count == 1 || bad.Count == here.Count ? NotEnded : $"{bad.Count} of {here.Count} processes were not ended";
            return one with { Reason = $"{head}: {one.Reason ?? MutedWords}" };
        }
        if (late is not null) Host.Clock.Later(LookAgain, () => _ = LookAgainAsync(here, late));
        return OpAnswer.Yes;
    }

    private async Task LookAgainAsync(IReadOnlyList<(int Pid, string Created)> procs, Action<OpAnswer> late)
    {
        await RefreshAsync().ConfigureAwait(true);
        // nobody is looking, or there is no fresh list: nothing is claimed
        if (!Watching || _list.State != ReadState.Ready) return;
        var still = procs.Count(p => World.Find(p.Pid, p.Created) is not null);
        if (still == 0) return;
        Host.Log($"task manager: {still} of {procs.Count} ended process(es) still there");
        late(OpAnswer.No($"{(procs.Count == 1 || still == procs.Count ? NotEnded : $"{still} of {procs.Count} processes were not ended")}: {StillThere}"));
    }

    /// All that the first one started, by the last sample, is among these: a parent younger than its child is not its parent.
    private bool TreeIsWithin(IReadOnlyList<(int Pid, string Created)> procs)
    {
        if (World.Snap is not { } snap) return false;
        var ours = procs.ToHashSet();
        var tree = new Dictionary<int, string> { [procs[0].Pid] = procs[0].Created };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var p in snap.Procs)
            {
                if (tree.ContainsKey(p.Pid) || !tree.TryGetValue(p.Ppid, out var parent) || TaskMgrCore.Newer(parent, p.Created)) continue;
                if (!ours.Contains((p.Pid, p.Created))) return false;
                tree[p.Pid] = p.Created;
                grew = true;
            }
        }
        return true;
    }

    private static bool WasGone(OpAnswer a) => a.Reason is { } why && (why.Contains("no longer running", StringComparison.Ordinal)
        || why.Contains("now a different process", StringComparison.Ordinal) || why.Contains("it exited while", StringComparison.Ordinal));

    /// The ones Windows took the order for. They may be in the list a moment longer.
    private static HashSet<int> Ended(OpAnswer a)
    {
        var ended = new HashSet<int>();
        if (a.Result.ValueKind != JsonValueKind.Object || (!a.Ok && Json.Str(a.Result, "how") != "terminate")) return ended;
        ended.UnionWith(Pids("pids"));
        ended.ExceptWith(Pids("failed"));
        return ended;

        IEnumerable<int> Pids(string name)
        {
            if (!a.Result.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) yield break;
            foreach (var e in list.EnumerateArray())
            {
                var n = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("pid", out var p) ? p : e;
                if (n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var pid)) yield return pid;
            }
        }
    }
}
