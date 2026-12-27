using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.Core.Features.TaskManager;

namespace Mantle.Core.Features.RamReclaim;

/// <summary>What a piece uses now: how many processes, and their private memory in whole MB.</summary>
public sealed record RamUse(bool Running, int Count, long Mb);

/// <summary>Memory per piece (lib/features/_ramreclaim-core.js measure): its root processes by file name plus every child under
/// them. A child older than its parent is not its child: the parent's number was used again.</summary>
public static class RamMemory
{
    public static RamUse Of(IReadOnlyList<TaskProc> procs, RamPiece piece)
    {
        var kids = procs.ToLookup(p => p.Ppid);
        var seen = new HashSet<int>();
        var todo = new Stack<TaskProc>(procs.Where(p => piece.Procs.Contains(p.File, StringComparer.OrdinalIgnoreCase)));
        long bytes = 0;
        while (todo.TryPop(out var p))
        {
            if (!seen.Add(p.Pid)) continue;
            bytes += Math.Max(0, p.Pws);
            foreach (var c in kids[p.Pid])
                if (!(Born(c) < Born(p))) todo.Push(c);
        }
        return new(seen.Count > 0, seen.Count, (long)Math.Round(bytes / (double)TaskMgrCore.Mb, MidpointRounding.AwayFromZero));
    }

    /// Null (never "older") when Windows did not say.
    static long? Born(TaskProc p) => long.TryParse(p.Created, NumberStyles.None, CultureInfo.InvariantCulture, out var t) ? t : null;
}
