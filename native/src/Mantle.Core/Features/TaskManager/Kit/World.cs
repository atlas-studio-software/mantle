using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>The machine's memory, in bytes.</summary>
public sealed record MemUse(double Used, double Total)
{
    public double? Pct => Total > 0 ? World.Clamp(100 * Used / Total) : null;
}

/// <summary>A process's part of the graphics card, and the engine it keeps busiest.</summary>
public sealed record GpuUse(double Pct, string? Engine);

/// <summary>The last list of a window that is gone, with the CPU column and the memory it had.</summary>
public sealed record LastSeen(TaskSnapshot Snap, IReadOnlyDictionary<string, double> Cpu, MemUse? Mem);

/// <summary>The numbers every page shares. Only the shell writes them; a missing one says why.</summary>
public sealed class World
{
    /// Nothing was asked of the graphics card on this page.
    public const string GpuElsewhere = "GPU use is read on the Processes, Performance and Users pages";
    public const string NotYet = "not read yet (the first sample is on its way)";
    public const string NetNeedsAdmin = "per-app network use needs Windows' event tracing as administrator. Set up administrator access to see it (Windows asks once)";

    internal World(TaskMgrActs acts) { Acts = acts; }

    /// The strict road: Close, Force and Trim by row, and what became of each.
    public TaskMgrActs Acts { get; }
    public TaskSnapshot? Snap { get; private set; }
    /// The sample before, or null right after the window was away: never a rate over minutes nobody watched.
    public TaskSnapshot? Prev { get; private set; }
    /// The list is still the one of the window before: good to look at, but nothing is counted or decided from it.
    public bool Old { get; private set; }
    public TaskGroups Built => Acts.Built;
    /// Percent of the whole machine, by <see cref="TaskProc.Key"/>.
    public IReadOnlyDictionary<string, double> Cpu { get; private set; } = new Dictionary<string, double>();
    /// Bytes read and written each second, by <see cref="TaskProc.Key"/>. Null = there is no earlier sample to compare with.
    public IReadOnlyDictionary<string, double>? Io { get; private set; }

    public double? CpuTotal { get; private set; }
    public MemUse? Mem { get; private set; }
    public double? DiskTotal { get; private set; }
    public string? DiskWhy { get; private set; } = NotYet;
    public double? NetTotal { get; private set; }
    public string? NetTotalWhy { get; private set; } = NotYet;
    public double? GpuTotal { get; private set; }
    public string? GpuWhy { get; private set; } = GpuElsewhere;

    /// By pid. Null = not read, and <see cref="GpuWhy"/> says why.
    public IReadOnlyDictionary<int, GpuUse>? Gpu { get; private set; }
    /// Bytes each second, by pid. Null = not read, and <see cref="NetWhy"/> says why.
    public IReadOnlyDictionary<int, double>? Net { get; private set; }
    public string? NetWhy { get; private set; } = NetNeedsAdmin;

    /// The process, if it is still the same one: a number Windows gave to another program is not.
    public TaskProc? Find(int pid, string? created)
    {
        if (Snap is null) return null;
        foreach (var p in Snap.Procs) if (p.Pid == pid && (created is null || p.Created == created)) return p;
        return null;
    }

    internal static double Clamp(double v) => Math.Round(Math.Clamp(v, 0, 100), 1, MidpointRounding.AwayFromZero);

    internal void PutOld(LastSeen l)
    {
        (Old, Snap, Cpu, Mem) = (true, l.Snap, l.Cpu, l.Mem);
        Acts.Update(l.Snap);
    }

    internal LastSeen? Last => Snap is { } s ? new(s, Cpu, Mem) : null;

    internal void Put(TaskSnapshot snap, JsonElement raw, bool stale)
    {
        Old = false;
        if (stale) Acts.Forget();
        Prev = stale ? null : Snap;
        Snap = snap;
        Acts.Update(snap);
        Cpu = TaskMgrCore.CpuMap(Prev, snap);
        Io = Rates(Prev, snap);
        var cpu = TaskMgrCore.MachineCpu(Prev, snap);
        CpuTotal = cpu is { } c ? Clamp(c) : null;
        Mem = Json.Obj(raw, "mem") is { } m && Json.Num(m, "total") is > 0 and var total && Json.Num(m, "used") is { } used ? new MemUse(used, total) : null;
    }

    /// The sum of what is known of these processes; null when nothing is known of any, which is not 0.
    internal static double? Known(IReadOnlyDictionary<string, double> by, IEnumerable<string> keys)
    {
        double? sum = null;
        foreach (var k in keys) if (by.TryGetValue(k, out var v)) sum = (sum ?? 0) + v;
        return sum;
    }

    /// Bytes each second between two samples; only for a process that was in both and whose count did not fall.
    public static IReadOnlyDictionary<string, double>? Rates(TaskSnapshot? prev, TaskSnapshot cur)
    {
        if (prev is null || cur.T <= prev.T) return null;
        var before = new Dictionary<string, double>(prev.Procs.Count, StringComparer.Ordinal);
        foreach (var p in prev.Procs) if (p.Io is { } io) before[p.Key] = io;
        var secs = (cur.T - prev.T) / 1000;
        var rates = new Dictionary<string, double>(cur.Procs.Count, StringComparer.Ordinal);
        foreach (var p in cur.Procs)
            if (p.Io is { } now && before.TryGetValue(p.Key, out var then) && now >= then)
                rates[p.Key] = Math.Round((now - then) / secs, MidpointRounding.AwayFromZero);
        return rates;
    }

    internal void PutPerf(JsonElement r)
    {
        var totals = Json.Obj(r, "totals");
        var why = Json.Obj(r, "why");
        DiskTotal = totals is { } a && Json.Num(a, "disk") is { } d ? Clamp(d) : null;
        NetTotal = totals is { } b && Json.Num(b, "net") is { } n ? Clamp(n) : null;
        DiskWhy = DiskTotal is null ? (why is { } w ? Json.Str(w, "totals.disk") : null) ?? NotYet : null;
        NetTotalWhy = NetTotal is null ? (why is { } x ? Json.Str(x, "totals.net") : null) ?? NotYet : null;
    }

    internal void NoPerf(string why) { DiskTotal = NetTotal = null; DiskWhy = NetTotalWhy = why; }

    internal void PutGpu(JsonElement r)
    {
        var why = Json.Obj(r, "why");
        GpuTotal = Json.Obj(r, "totals") is { } t && Json.Num(t, "gpu") is { } g ? Clamp(g) : null;
        if (Json.Obj(r, "byPid") is { } by)
        {
            var map = new Dictionary<int, GpuUse>();
            foreach (var p in by.EnumerateObject())
                if (int.TryParse(p.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && Json.Num(p.Value, "pct") is { } pct)
                    map[pid] = new GpuUse(pct, Json.Str(p.Value, "engine"));
            Gpu = map;
        }
        else Gpu = null;
        GpuWhy = GpuTotal is not null && Gpu is not null ? null
            : (why is { } w ? Json.Str(w, "totals") ?? Json.Str(w, "gpu") : null) ?? "Windows gave no GPU reading this time";
    }

    internal void NoGpu(string why) { GpuTotal = null; Gpu = null; GpuWhy = why; }

    internal void PutNet(JsonElement r)
    {
        var map = new Dictionary<int, double>();
        if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
            foreach (var row in rows.EnumerateArray())
                if (Json.Num(row, "pid") is { } pid)
                    map[(int)pid] = map.GetValueOrDefault((int)pid) + (Json.Num(row, "sendBps") ?? 0) + (Json.Num(row, "recvBps") ?? 0);
        Net = map;
        NetWhy = null;
    }

    internal void NoNet(string why) { Net = null; NetWhy = why; }
}

/// <summary>Reading an answer: a field that is missing or of another kind is null, never a throw.</summary>
public static class Json
{
    public static JsonElement? Obj(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
    public static double? Num(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
    public static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    public static bool? Bool(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    /// The rows of a list; empty when there is none.
    public static IEnumerable<JsonElement> Rows(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in v.EnumerateArray()) yield return e;
    }
}
