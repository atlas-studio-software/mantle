using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.TaskManager;

/// <summary>One process in a sidecar <c>taskmgr.snapshot</c> (sidecar/TaskMgr.cs Snapshot :294-297). <paramref name="Created"/> is
/// the FILETIME as a decimal string; <paramref name="Pws"/> the private working set (bytes); <paramref name="Cpu"/> its CPU time (100 ns).</summary>
public sealed record TaskProc(int Pid, int Ppid, string Created, string File, string? Path, string? Desc, int Session, long Pws, long Cpu,
    int Windows, int Hung, string? Title)
{
    /// pid|created: a reused pid is a different key.
    public string Key => $"{Pid}|{Created}";
    /// Bytes read and written so far. Null = Windows did not say.
    public double? Io { get; init; }
    public bool Suspended { get; init; }
    /// How many of each it has. Null = the snapshot did not say.
    public double? Threads { get; init; }
    public double? Handles { get; init; }
}

/// <summary>One <c>taskmgr.snapshot</c>: <paramref name="T"/> in ms, <paramref name="Idle"/> the Idle process's CPU time (-1 = not read),
/// <paramref name="ParentPid"/> the process that started the sidecar (Mantle).</summary>
public sealed record TaskSnapshot(double T, int Cpus, long Idle, int ParentPid, IReadOnlyList<TaskProc> Procs)
{
    /// <summary>taskmgr.snapshot's result as the sidecar writes it. A missing or malformed field reads as 0 / null, never a throw.</summary>
    public static TaskSnapshot Parse(JsonElement r)
    {
        static long L(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number
            ? (v.TryGetInt64(out var l) ? l : (long)v.GetDouble()) : 0;
        static double? D(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        static string? S(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var procs = new List<TaskProc>();
        if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("procs", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
                procs.Add(new TaskProc((int)L(p, "pid"), (int)L(p, "ppid"), S(p, "created") ?? "", S(p, "file") ?? "", S(p, "path"), S(p, "desc"),
                    (int)L(p, "session"), L(p, "pws"), L(p, "cpu"), (int)L(p, "windows"), (int)L(p, "hung"), S(p, "title"))
                {
                    Io = D(p, "io"), Threads = D(p, "threads"), Handles = D(p, "handles"),
                    Suspended = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("suspended", out var sus) && sus.ValueKind == JsonValueKind.True,
                });
        var t = r.ValueKind == JsonValueKind.Object && r.TryGetProperty("t", out var tv) && tv.ValueKind == JsonValueKind.Number ? tv.GetDouble() : 0;
        var idle = r.ValueKind == JsonValueKind.Object && r.TryGetProperty("idle", out var iv) && iv.ValueKind == JsonValueKind.Number ? L(r, "idle") : -1;
        return new TaskSnapshot(t, (int)L(r, "cpus"), idle, (int)L(r, "parentPid"), procs);
    }
}

public sealed record TaskMember(int Pid, string Created, string File, long Mem, double Cpu, int Windows);

/// <summary>One row: an app, its root process and its children (_taskmgr-core.js buildGroups :193-218).</summary>
public sealed record TaskGroup(string Key, string Identity, string Name, string File, string? Path, int Root, string Created, long Mem, double Cpu,
    int Count, int Windows, bool Hung, string? Title, string Kind, string? Protected, bool Game, string? HandledBy, bool Elevated,
    IReadOnlyList<(int Pid, string Created)> Procs, IReadOnlyList<TaskMember> Members);

/// <summary>What a row offers (_taskmgr-core.js actionsFor :228-232).</summary>
public sealed record TaskActions(bool Close, bool Force, bool Trim, string? Why);

public sealed record TaskGroups(IReadOnlyList<TaskGroup> Groups, TaskGroup? Mantle, IReadOnlyDictionary<string, TaskGroup> ByKey);

/// <summary>
/// Round 3c (TM, Core half): the task manager's decisions, PURE, ported for FUNCTION from Electron master 6f5735bb
/// lib/features/_taskmgr-core.js (never its look). One row per app, sorted by memory (the sum of its processes' private
/// working sets); a launcher (Explorer, the service hosts, Mantle) never adopts its children; a game is its own row; a
/// parent younger than its child (a reused pid) adopts nothing; Mantle's own row is its main exe, that exe's children, its
/// sidecar and what the sidecar runs. Nothing here can close anything.
/// </summary>
public static class TaskMgrCore
{
    public const long Mb = 1048576;

    /// Windows' own processes (lower case), the same list as sidecar TaskMgr.cs SystemNames (_taskmgr-core.js :23-27).
    public static readonly IReadOnlySet<string> SystemNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "system", "registry", "secure system", "memory compression", "idle", "smss.exe", "csrss.exe", "wininit.exe",
        "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe", "svchost.exe", "dwm.exe", "fontdrvhost.exe", "msmpeng.exe", "nissrv.exe",
        "securityhealthservice.exe", "sihost.exe", "ctfmon.exe", "audiodg.exe", "taskmgr.exe", "conhost.exe", "runtimebroker.exe",
        "startmenuexperiencehost.exe", "shellexperiencehost.exe", "searchhost.exe", "textinputhost.exe", "applicationframehost.exe",
        "dllhost.exe", "userinit.exe", "wudfhost.exe", "spoolsv.exe",
    };

    /// Whose children are apps in their own right (:28).
    public static readonly IReadOnlySet<string> Launchers = new HashSet<string>(StringComparer.Ordinal)
        { "explorer.exe", "svchost.exe", "services.exe", "wininit.exe", "winlogon.exe", "userinit.exe", "sihost.exe", "smss.exe" };

    static readonly Regex AntiCheat = new("^(vgc|vgtray|vgk|vanguard|EasyAntiCheat|EAAntiCheat|BEService|BattlEye|FACEIT)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex GameClient = new("^(Riot|League)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Lively = new("^Lively", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Spotify = new(@"^Spotify\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Sidecar = new(@"^Mantle\.Sidecar\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Valorant = new("^VALORANT", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string Low(string? s) => (s ?? "").ToLowerInvariant();

    /// <summary>FILETIME strings compared as numbers (:48-50 newer): is <paramref name="a"/> later than <paramref name="b"/>? Non-digits count as 0.</summary>
    public static bool Newer(string? a, string? b)
    {
        static string D(string? s) { var t = (s ?? "").TrimStart('0'); return t.All(char.IsAsciiDigit) ? t : ""; }
        var x = D(a); var y = D(b);
        return x.Length != y.Length ? x.Length > y.Length : string.CompareOrdinal(x, y) > 0;
    }

    /// <summary>Is this file a game (:55-62): game mode's run list or known games, its "a game" names, or VALORANT*.</summary>
    public static bool IsGame(string? file)
    {
        var f = file ?? "";
        return GameModePlan.RunExes.Any(g => GameModePlan.SameFile(g, f)) || GameModePlan.KnownGames.Any(g => GameModePlan.SameFile(g, f))
            || GameModePlan.GameNames.IsMatch(f) || Valorant.IsMatch(f);
    }

    /// The app's identity across ticks: its exe path (lower case), else its file name (:65).
    public static string IdentityOf(TaskProc p) => p.Path != null ? Low(p.Path) : "file:" + Low(p.File);

    /// "Google Chrome" (the exe's description), else the file without .exe (:68-71).
    public static string NameOf(TaskProc p)
    {
        if (!string.IsNullOrWhiteSpace(p.Desc)) return p.Desc.Trim();
        var f = string.IsNullOrEmpty(p.File) ? $"pid {p.Pid}" : p.File;
        return Regex.Replace(f, @"\.exe$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>Why this ROOT's row may never be closed, in the row's words, or null (:77-89 protectedWhy). Round 3c, spec over
    /// Electron (apps-r3/native/TASK-MANAGER.md "Protected"): the short lines "Windows needs this", "Mantle can't close itself
    /// here", "Anti-cheat: close the game first"; the three rows the spec does not word (Lively, a game's client, another
    /// Mantle) got lines in the same short form.</summary>
    public static string? ProtectedWhy(TaskProc root, bool mantleRoot, IEnumerable<TaskProc>? members)
    {
        if (mantleRoot) return MantleWhy;
        var f = Low(root.File);
        if (root.Pid <= 4 || root.Session == 0) return WindowsWhy;
        if (f == "explorer.exe") return WindowsWhy;
        if (SystemNames.Contains(f)) return WindowsWhy;
        if (Lively.IsMatch(root.File)) return "Your wallpaper app: Mantle leaves it running";
        if (AntiCheat.IsMatch(root.File)) return AntiCheatWhy;
        if (GameClient.IsMatch(root.File) && !IsGame(root.File)) return "A game's client: Mantle leaves it running";
        if ((members ?? Array.Empty<TaskProc>()).Any(m => Sidecar.IsMatch(m.File))) return "Another Mantle: close it from its tray";
        return null;
    }

    public const string WindowsWhy = "Windows needs this", MantleWhy = "Mantle can't close itself here", AntiCheatWhy = "Anti-cheat: close the game first";

    /// <summary>CPU % per process key between two snapshots; a process new in <paramref name="cur"/> has none (:94-104 cpuMap).</summary>
    public static IReadOnlyDictionary<string, double> CpuMap(TaskSnapshot? prev, TaskSnapshot? cur)
    {
        var out_ = new Dictionary<string, double>(StringComparer.Ordinal);
        if (prev == null || cur == null || !(cur.T > prev.T)) return out_;
        var span = (cur.T - prev.T) * 10000 * Math.Max(1, cur.Cpus);
        var before = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var p in prev.Procs) before[p.Key] = p.Cpu;
        foreach (var p in cur.Procs)
            if (before.TryGetValue(p.Key, out var b) && p.Cpu >= b) out_[p.Key] = Math.Min(100, 100.0 * (p.Cpu - b) / span);
        return out_;
    }

    /// <summary>The machine's CPU % from the Idle process's time (:112-117 machineCpu), one decimal; null when unknown.</summary>
    public static double? MachineCpu(TaskSnapshot? prev, TaskSnapshot? cur)
    {
        if (prev == null || cur == null || !(cur.T > prev.T) || prev.Idle < 0 || cur.Idle < prev.Idle) return null;
        var span = (cur.T - prev.T) * 10000 * Math.Max(1, cur.Cpus);
        var busy = 100 * (1 - (cur.Idle - prev.Idle) / span);
        return Math.Round(Math.Max(0, Math.Min(100, busy)) * 10, MidpointRounding.AwayFromZero) / 10;
    }

    static double R1(double v) => Math.Round(v * 10, MidpointRounding.AwayFromZero) / 10;

    /// <summary>The rows (:124-222 buildGroups): sorted by memory, biggest first, ties by name in plain code-unit order.
    /// <paramref name="mantlePid"/> = Mantle's own process (0: the snapshot's parentPid, the one that started the sidecar).</summary>
    public static TaskGroups BuildGroups(TaskSnapshot? snap, TaskSnapshot? prev, int mantlePid = 0)
    {
        var procs = (snap?.Procs ?? Array.Empty<TaskProc>()).Where(p => p != null && p.Pid > 0).ToList();
        var byPid = new Dictionary<int, TaskProc>();
        foreach (var p in procs) byPid[p.Pid] = p;
        var cpu = CpuMap(prev, snap);
        var mPid = mantlePid != 0 ? mantlePid : snap?.ParentPid ?? 0;
        byPid.TryGetValue(mPid, out var mantleMain);
        var mantleFile = mantleMain != null ? Low(mantleMain.File) : null;

        TaskProc? ParentOf(TaskProc p) =>
            byPid.TryGetValue(p.Ppid, out var q) && q.Pid != p.Pid && !Newer(q.Created, p.Created) ? q : null;

        var inMantle = new Dictionary<int, bool>();
        bool MantleMember(TaskProc p)
        {
            if (mantleMain == null) return false;
            if (inMantle.TryGetValue(p.Pid, out var known)) return known;
            inMantle[p.Pid] = false;   // a parent loop (pid reuse) ends here, not in a stack overflow
            var v = false;
            if (p.Pid == mantleMain.Pid) v = true;
            else
            {
                var q = ParentOf(p);
                if (q != null && MantleMember(q))
                {
                    string qf = Low(q.File), f = Low(p.File);
                    v = (q.Pid == mantleMain.Pid && (f == mantleFile || Sidecar.IsMatch(p.File))) || (q.Pid != mantleMain.Pid && (f == qf || Sidecar.IsMatch(q.File)));
                }
            }
            inMantle[p.Pid] = v;
            return v;
        }

        var rootMemo = new Dictionary<int, TaskProc>();
        TaskProc RootOf(TaskProc p, int depth)
        {
            if (rootMemo.TryGetValue(p.Pid, out var known)) return known;
            var r = p;
            if (MantleMember(p)) r = mantleMain!;
            else if (!IsGame(p.File) && depth < 64)
            {
                var q = ParentOf(p);
                var launcher = q != null && (Launchers.Contains(Low(q.File)) || q.Session == 0 || SystemNames.Contains(Low(q.File)) || (mantleMain != null && MantleMember(q)));
                if (q != null && !launcher) r = RootOf(q, depth + 1);
            }
            rootMemo[p.Pid] = r;
            return r;
        }

        var groups = new Dictionary<int, (TaskProc Root, List<TaskProc> Members)>();
        var order = new List<int>();
        foreach (var p in procs)
        {
            var r = RootOf(p, 0);
            if (!groups.TryGetValue(r.Pid, out var g)) { g = (r, new List<TaskProc>()); groups[r.Pid] = g; order.Add(r.Pid); }
            g.Members.Add(p);
        }
        var out_ = new List<TaskGroup>();
        TaskGroup? mantle = null;
        foreach (var pid in order)
        {
            var (root, members) = groups[pid];
            var isMantle = mantleMain != null && root.Pid == mantleMain.Pid;
            var mem = members.Sum(m => Math.Max(0, m.Pws));
            var c = members.Sum(m => cpu.TryGetValue(m.Key, out var x) ? x : 0);
            var windows = members.Sum(m => m.Windows);
            var hung = members.Sum(m => m.Hung > 0 ? m.Hung : 0);
            var prot = ProtectedWhy(root, isMantle, members);
            var game = !isMantle && members.Any(m => IsGame(m.File));
            var titled = members.FirstOrDefault(m => m.Windows > 0 && !string.IsNullOrEmpty(m.Title));
            var kind = isMantle ? "mantle"
                : prot != null && (root.Session == 0 || SystemNames.Contains(Low(root.File)) || root.Pid <= 4) ? "windows"
                : windows > 0 ? "app" : "background";
            var g = new TaskGroup(root.Key, IdentityOf(root), isMantle ? "Mantle" : NameOf(root), root.File, root.Path, root.Pid, root.Created,
                mem, R1(c), members.Count, windows, windows > 0 && hung >= windows, titled?.Title, kind, prot, game,
                Spotify.IsMatch(root.File) ? "spotify" : null, root.Path == null && root.Session != 0 && prot == null,
                members.Select(m => (m.Pid, m.Created)).ToArray(),
                members.Select(m => new TaskMember(m.Pid, m.Created, m.File, Math.Max(0, m.Pws), R1(cpu.TryGetValue(m.Key, out var x) ? x : 0), m.Windows))
                    .OrderByDescending(m => m.Mem).ToArray());
            if (isMantle) mantle = g;
            out_.Add(g);
        }
        // stable, as JS sort is: biggest first, ties by name in plain code-unit order
        var sorted = out_.OrderByDescending(g => g.Mem).ThenBy(g => g.Name, StringComparer.Ordinal).ToArray();
        return new TaskGroups(sorted, mantle, sorted.ToDictionary(g => g.Key, StringComparer.Ordinal));
    }

    /// <summary>Which actions a row offers, and why not the others (:228-232 actionsFor).</summary>
    public static TaskActions ActionsFor(TaskGroup? g)
    {
        if (g == null) return new(false, false, false, "it is no longer running");
        if (g.Protected != null) return new(false, false, false, g.Protected);
        return new(true, true, !g.Game, g.Game ? "A game: Mantle never trims a game (it would stutter)" : null);
    }

    /// <summary>Round 3c, spec over Electron (:304-307 mb wrote "1,234 MB"): "312 MB" under 1 GB, "1.42 GB" from 1 GB (1024 MB,
    /// counted on the rounded MB, so 1023.6 MB is "1.00 GB", never "1024 MB"); "—" for a negative.</summary>
    public static string MbText(long bytes)
    {
        if (bytes < 0) return "—";
        double mb = Math.Round((double)bytes / Mb, MidpointRounding.AwayFromZero);
        return mb >= 1024
            ? ((double)bytes / (Mb * 1024)).ToString("0.00", global::System.Globalization.CultureInfo.InvariantCulture) + " GB"
            : mb.ToString("0", global::System.Globalization.CultureInfo.InvariantCulture) + " MB";
    }

    /// Whole MB for the log (taskmgr.js:78 mbNum).
    public static long MbNum(long bytes) => (long)Math.Round((double)Math.Max(0, bytes) / Mb, MidpointRounding.AwayFromZero);
}
