using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One process on the Details page. Null is "not read" and never a made-up number: the cell shows a dash and
/// <see cref="Why"/>. Port of Electron's lib/features/_taskmgr-details.js#rowsFrom.</summary>
public sealed class DetailsRow
{
    public required int Pid { get; init; }
    public required string Created { get; init; }
    public required string Name { get; init; }
    /// A number Windows gives to another program is another row.
    public string Key => $"{Pid}|{Created}";

    public string? Status { get; init; }
    public string? User { get; init; }
    /// With the PC or the domain in front.
    public string? UserFull { get; init; }
    /// Percent of the whole machine since the last sample.
    public double? Cpu { get; init; }
    /// CPU time so far, in 100 ns.
    public double? CpuTime { get; init; }
    public double? CpuSeconds => CpuTime is { } t ? Math.Floor(t / 1e7) : null;
    public string? Arch { get; init; }
    public string? Desc { get; init; }
    public string? Path { get; init; }
    /// Empty = read, and it is not a packaged app.
    public string? PackageName { get; init; }
    public string? Cmdline { get; init; }
    public double? SessionId { get; init; }
    public double? Cycles { get; init; }
    public double? Ws { get; init; }
    public double? WsPeak { get; init; }
    public double? WsDelta { get; init; }
    public double? PrivateWs { get; init; }
    public double? SharedWs { get; init; }
    public double? Commit { get; init; }
    public double? PagedPool { get; init; }
    public double? NpPool { get; init; }
    public double? PageFaults { get; init; }
    public double? PfDelta { get; init; }
    public string? BasePriority { get; init; }
    public double? Handles { get; init; }
    public double? Threads { get; init; }
    public double? UserObjects { get; init; }
    public double? GdiObjects { get; init; }
    public double? IoReads { get; init; }
    public double? IoWrites { get; init; }
    public double? IoOther { get; init; }
    public double? IoReadBytes { get; init; }
    public double? IoWriteBytes { get; init; }
    public double? IoOtherBytes { get; init; }
    public string? OsContext { get; init; }
    public string? Platform { get; init; }
    public bool? Elevated { get; init; }
    public string? UacVirt { get; init; }
    public string? Dep { get; init; }
    public string? Enterprise { get; init; }
    public string? PowerThrottling { get; init; }
    public string? ShadowStack { get; init; }
    public bool? Efficiency { get; init; }
    public bool NeedsAdmin { get; init; }
    /// Why the fields in <see cref="Unread"/> have no value.
    public string? Why { get; init; }
    public IReadOnlyList<string> Unread { get; init; } = Array.Empty<string>();

    public bool Hung => Status == "Not responding";
    public string? UserAs(bool full) => full ? UserFull ?? User : User;
}

/// <summary>One answer of <c>taskmgr.details</c>.</summary>
/// <param name="T">When it was read, in ms.</param>
public sealed record DetailsSample(double? T, IReadOnlyList<DetailsRow> Rows)
{
    /// <summary>The answer as rows. CPU use and the two changes need the sample before; a process that was not in it (or a
    /// number now used by another one) has none.</summary>
    public static DetailsSample From(JsonElement answer, DetailsSample? before)
    {
        var t = Json.Num(answer, "t");
        var cpus = Json.Num(answer, "cpus") is > 0 and var n ? n : 1;
        // what the whole machine had to give in between, in 100 ns of CPU time
        var span = before?.T is { } then && t is { } now && now > then ? (now - then) * 1e4 * cpus : 0;
        var last = new Dictionary<string, DetailsRow>(StringComparer.Ordinal);
        foreach (var r in before?.Rows ?? Array.Empty<DetailsRow>()) last[r.Key] = r;
        return new DetailsSample(t, Json.Rows(answer, "rows").Select(r => Row(r, last, span)).OfType<DetailsRow>().ToArray());
    }

    private static DetailsRow? Row(JsonElement r, Dictionary<string, DetailsRow> last, double span)
    {
        if (Json.Num(r, "pid") is not { } id) return null;
        int pid = (int)id;
        var created = Json.Str(r, "created") ?? "";
        var was = last.GetValueOrDefault($"{pid}|{created}");
        double? N(string name) => Json.Num(r, name);
        string? S(string name) => Json.Str(r, name) is { Length: > 0 } s ? s : null;
        double? cpu = N("cpuTime100ns"), ws = N("ws"), faults = N("pageFaults");
        return new DetailsRow
        {
            Pid = pid, Created = created, Name = S("name") ?? "", Status = S("status"), User = S("user"), UserFull = S("userFull"),
            CpuTime = cpu, Cpu = span > 0 && was?.CpuTime is { } then && cpu is { } now ? World.Clamp((now - then) / span * 100) : null,
            Arch = S("arch"), Desc = S("desc"), Path = S("path"), PackageName = S("packageName"), Cmdline = S("cmdline"),
            SessionId = N("sessionId"), Cycles = N("cycles"), Ws = ws, WsPeak = N("wsPeak"), WsDelta = ws - was?.Ws,
            PrivateWs = N("privateWs"), SharedWs = N("sharedWs"), Commit = N("commit"), PagedPool = N("pagedPool"), NpPool = N("npPool"),
            PageFaults = faults, PfDelta = faults - was?.PageFaults, BasePriority = S("basePriority"), Handles = N("handles"), Threads = N("threads"),
            UserObjects = N("userObjects"), GdiObjects = N("gdiObjects"), IoReads = N("ioReads"), IoWrites = N("ioWrites"), IoOther = N("ioOther"),
            IoReadBytes = N("ioReadBytes"), IoWriteBytes = N("ioWriteBytes"), IoOtherBytes = N("ioOtherBytes"), OsContext = S("osContext"),
            Platform = S("platform"), Elevated = Json.Bool(r, "elevated"), UacVirt = S("uacVirt"), Dep = S("dep"), Enterprise = S("enterprise"),
            PowerThrottling = S("powerThrottling"), ShadowStack = S("shadowStack"), Efficiency = Json.Bool(r, "efficiency"),
            NeedsAdmin = Json.Bool(r, "needsAdmin") == true, Why = S("why"), Unread = Words(r, "unread"),
        };
    }

    private static string[] Words(JsonElement r, string name) =>
        r.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();

    /// <summary>What the plain list of processes knows, for when the full read did not work.</summary>
    public static IReadOnlyList<DetailsRow> Basic(World world)
    {
        if (world.Snap is not { } snap) return Array.Empty<DetailsRow>();
        return snap.Procs.Where(p => p.Pid > 0).Select(p => new DetailsRow
        {
            Pid = p.Pid, Created = p.Created, Name = p.File, Desc = p.Desc, Path = p.Path, SessionId = p.Session, PrivateWs = Math.Max(0, p.Pws),
            Threads = p.Threads, Handles = p.Handles,
            Status = p.Hung > 0 && p.Hung >= p.Windows ? "Not responding" : p.Suspended ? "Suspended" : "Running",
            Cpu = world.Cpu.TryGetValue(p.Key, out var cpu) ? World.Clamp(cpu) : null,
        }).ToArray();
    }
}
