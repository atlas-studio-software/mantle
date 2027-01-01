using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.TaskManager;

namespace Mantle.Core.Features.Usage;

/// <summary>The processor's own energy counters since some start: Time in ms, the rest in pWh. Null = not reported.</summary>
public sealed record PowerEnergy(bool Ok, double? Time, double? Pkg, double? Cores = null, double? Gfx = null, string? Reason = null);
/// <summary>Windows' Power Meter: what the PC draws now.</summary>
public sealed record PowerMeter(bool Ok, double? Mw);
/// <summary>Graphics time so far per process (100 ns).</summary>
public sealed record PowerGpu(bool Ok, IReadOnlyDictionary<int, double> ByPid, string? Reason = null);

/// <summary>Remaining in mWh, Rate in mW: below 0 = the battery is being drained.</summary>
public sealed record PowerBattery
{
    public bool Ok { get; init; } = true;
    public bool? Present { get; init; }
    public double? Percent { get; init; }
    public bool? Ac { get; init; }
    public bool Charging { get; init; }
    public double? SecondsLeft { get; init; }
    public double? Remaining { get; init; }
    public double? Rate { get; init; }
    public string? Reason { get; init; }
}

/// <summary>One reading of everything. The counters in it only ever grow, so what is shown comes from two of them.</summary>
public sealed record PowerSample(TaskSnapshot Snap)
{
    public PowerEnergy? Energy { get; init; }
    public PowerMeter? Meter { get; init; }
    public PowerGpu? Gpu { get; init; }
    public PowerBattery? Battery { get; init; }
    public double T => Snap.T;
    public override string ToString() => "a power reading";
}

/// <summary>Average draw between two readings. Reset = the counters started again in between.</summary>
public sealed record PowerDraw(bool Ok, double? PkgMw = null, double? CoresMw = null, double? GfxMw = null, string? Why = null, bool Reset = false);

/// <summary>One line of a power view. Kind: app | windows | chip-rest | pc-rest. Share is 0..1. Path is for the icon and is held in
/// memory only; the row's text names nothing, so a log line cannot leak it.</summary>
public sealed record PowerRow(string Key, string Kind, string Name, string? Path, double? Share, long? Mw, string? Why)
{
    public double CpuShare { get; init; }
    public override string ToString() => "a power row";
}

/// <summary>Everything between two readings, split. Apps = all of them, biggest first. ShareOf: pc | chip | cpu.</summary>
public sealed record PowerSplit(string ShareOf, PowerDraw Draw, double? Pkg, double? Cores, double? Gfx, IReadOnlyList<PowerRow> Apps,
    PowerRow Windows, PowerRow ChipRest, PowerRow PcRest, IReadOnlyList<string> Notes);

public sealed record PowerTotal(long? Mw, string? Why);
public sealed record PowerBatteryNow(double? Percent, bool Charging, double? ChargeMw, double? SecondsLeft, string? Why);
public sealed record PowerChip(long? PkgMw, long? CoresMw, long? GfxMw, string? Why);

/// <summary>usage.power.now's reply. Source: battery | ac | nobattery | unknown.</summary>
public sealed record PowerNow(double At, double WindowMs, string Source, PowerBatteryNow Battery, PowerTotal Total, PowerChip Chip, string ShareOf,
    IReadOnlyList<PowerRow> Rows, string Caption, IReadOnlyList<string> Notes);

/// <summary>
/// What uses the power (lib/features/_usage-core.js energyMw .. nowReply): the processor's energy between two readings, split over
/// the apps by their processor and graphics time. An estimate, and every view says so. PURE.
/// </summary>
public static class PowerShare
{
    public const int TopNow = 8;

    internal static double Round(double x) => Math.Floor(x + 0.5);                 // JavaScript's Math.round
    internal static double R4(double x) => Round(x * 10000) / 10000;
    internal static long? Mw(double? x) => x is { } v ? (long)Round(v) : null;
    static string? Said(string? a) => string.IsNullOrEmpty(a) ? null : a;

    public static PowerDraw EnergyMw(PowerSample? prev, PowerSample? cur)
    {
        var a = prev?.Energy;
        var b = cur?.Energy;
        if (a is not { Ok: true } || b is not { Ok: true })
            return new(false, Why: (b is { Ok: false } ? Said(b.Reason) : null) ?? (a is { Ok: false } ? Said(a.Reason) : null) ?? UsageWords.NoEnergy);
        if (b.Pkg < a.Pkg || b.Cores < a.Cores || b.Gfx < a.Gfx || b.Time < a.Time) return new(false, Why: UsageWords.MeterRestarted, Reset: true);
        double dt = (b.Time > a.Time ? b.Time.Value - a.Time.Value : cur!.T - prev!.T) / 1000;
        double? Of(double? x, double? y) => y - x is { } d ? d * 3.6e-9 / dt * 1000 : null;
        return dt > 0 && Of(a.Pkg, b.Pkg) is { } pkg ? new(true, pkg, Of(a.Cores, b.Cores), Of(a.Gfx, b.Gfx)) : new(false, Why: UsageWords.MeterStill);
    }

    public static string SourceOf(PowerBattery? b) => b switch {
        null or { Ok: false } => "unknown",
        { Present: false } => "nobattery",
        { Ac: true } => "ac",
        { Ac: false } => "battery",
        _ => "unknown",
    };

    public static PowerBatteryNow BatteryNow(PowerBattery? b)
    {
        if (b is not { Ok: true }) return new(null, false, null, null, Said(b?.Reason) ?? UsageWords.NoBatteryReading);
        if (b.Present == false) return new(null, false, null, null, UsageWords.NoBattery);
        return new(b.Percent, b.Charging, b.Rate > 0 ? b.Rate : null, b.SecondsLeft, Said(b.Reason));
    }

    /// <summary>What the whole PC draws right now: the Power Meter, else the battery's rate. Only on battery does Windows know.</summary>
    public static PowerTotal NowTotal(PowerSample cur)
    {
        switch (SourceOf(cur.Battery)) {
            case "ac": return new(null, UsageWords.OnMains);
            case "nobattery": return new(null, UsageWords.NoBattery);
            case "unknown": return new(null, Said(cur.Battery?.Reason) ?? UsageWords.NoSource);
        }
        if (cur.Meter is { Ok: true, Mw: > 0 and double m }) return new(Mw(m), null);
        return cur.Battery!.Rate is < 0 and double rate ? new(Mw(-rate), null) : new(null, UsageWords.NotYet);
    }

    /// <summary>Processor time per pid in between. A process the earlier reading did not have started since: all its time is new.
    /// None counts for more
    /// than the whole machine could give (the first reading may lack a process's time, which reads as 0).</summary>
    static Dictionary<int, double> CpuUsed(TaskSnapshot prev, TaskSnapshot cur)
    {
        var before = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var p in prev.Procs) if (p.Pid > 0) before[p.Key] = p.Cpu;
        double most = Math.Max(0, (cur.T - prev.T) * 10000 * Math.Max(1, cur.Cpus));
        var used = new Dictionary<int, double>();
        foreach (var p in cur.Procs)
            if (p.Pid > 0 && Math.Min(p.Cpu - before.GetValueOrDefault(p.Key), most) is > 0 and var x) used[p.Pid] = x;
        return used;
    }

    static (Dictionary<int, double> Used, string? Why) GpuUsed(PowerSample prev, PowerSample cur)
    {
        var used = new Dictionary<int, double>();
        if (prev.Gpu is not { Ok: true } a || cur.Gpu is not { Ok: true } b)
            return (used, (cur.Gpu is { Ok: false } ? Said(cur.Gpu.Reason) : null) ?? (prev.Gpu is { Ok: false } ? Said(prev.Gpu.Reason) : null) ?? UsageWords.NoGraphics);
        double most = Math.Max(0, (cur.T - prev.T) * 10000 * 16);                  // 16 engines at once
        foreach (var (pid, x) in b.ByPid)
            if ((a.ByPid.TryGetValue(pid, out double was) ? x - was : Math.Min(x, most)) is > 0 and var d) used[pid] = d;
        return (used, null);
    }

    sealed class Use(string key, string kind, string name, string? path)
    {
        public readonly string Key = key, Kind = kind, Name = name;
        public readonly string? Path = path;
        public double Cpu, Gpu, CpuShare, Mw;
    }

    /// <param name="totalMw">What the whole PC drew, null = not known, and then <paramref name="totalWhy"/> says why.</param>
    public static PowerSplit Attribute(PowerSample prev, PowerSample cur, int mantlePid, double? totalMw, string? totalWhy)
    {
        var notes = new List<string>();
        var e = EnergyMw(prev, cur);
        bool listed = cur.Snap.Procs.Count > 0 && prev.Snap.Procs.Count > 0;
        var (gpu, gpuWhy) = GpuUsed(prev, cur);
        if (!listed) notes.Add("Windows did not list the running apps this time, so nothing is split per app");

        var win = new Use("windows", "windows", UsageWords.Windows, null);
        var uses = new Dictionary<string, Use>(StringComparer.Ordinal) { ["windows"] = win };
        if (listed) {
            var cpu = CpuUsed(prev.Snap, cur.Snap);
            foreach (var g in TaskMgrCore.BuildGroups(cur.Snap, null, mantlePid).Groups) {
                string key = g.Kind is "mantle" or "windows" ? g.Kind : UsageApps.ExeKey(g.File, g.Path);
                if (!uses.TryGetValue(key, out var u)) uses[key] = u = new(key, "app", g.Name, Said(g.Path));
                foreach (var (pid, _) in g.Procs) { u.Cpu += cpu.GetValueOrDefault(pid); u.Gpu += gpu.GetValueOrDefault(pid); }
            }
        }
        double cpuSum = uses.Values.Sum(u => u.Cpu), gpuSum = uses.Values.Sum(u => u.Gpu);      // a pid that is not listed is left out

        double pkg = 0, cores = 0, gfx = 0;
        if (e.Ok) {
            pkg = Math.Max(0, e.PkgMw!.Value);
            gfx = Math.Max(0, e.GfxMw ?? 0);
            cores = Math.Max(0, e.CoresMw ?? pkg - gfx);
            if (e.CoresMw == null) notes.Add("The processor does not report its cores separately, so app power is split from the whole package");
            if (gpuWhy != null && listed) notes.Add($"Graphics use per app could not be read ({gpuWhy}), so graphics power is in \"{UsageWords.ChipRest}\"");
        }
        foreach (var u in uses.Values) {
            u.CpuShare = cpuSum > 0 ? u.Cpu / cpuSum : 0;
            u.Mw = u.CpuShare * cores + (gpuSum > 0 ? u.Gpu / gpuSum * gfx : 0);
        }
        double split = uses.Values.Sum(u => u.Mw);
        string shareOf = !e.Ok ? "cpu" : totalMw != null ? "pc" : "chip";
        double whole = !e.Ok ? 0 : Math.Max(totalMw ?? 0, Math.Max(pkg, split));

        double Part(double mw) => whole > 0 ? R4(mw / whole) : 0;
        PowerRow Row(Use u) => new(u.Key, u.Kind, u.Name, u.Path, e.Ok ? Part(u.Mw) : R4(u.CpuShare), e.Ok ? Mw(u.Mw) : null, null) { CpuShare = R4(u.CpuShare) };
        PowerRow Rest(string kind, string name, double? mw, string? why) => new(kind, kind, name, null, mw is { } x && whole > 0 ? Part(x) : null, Mw(mw), why);

        return new(shareOf, e, e.Ok ? pkg : null, e.Ok ? cores : null, e.Ok ? gfx : null,
            uses.Values.Where(u => u != win).Select(Row).OrderByDescending(r => r.Share).ThenByDescending(r => r.Mw ?? 0).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray(),
            Row(win),
            Rest("chip-rest", UsageWords.ChipRest, e.Ok ? Math.Max(0, pkg - split) : null, e.Ok ? null : e.Why),
            Rest("pc-rest", UsageWords.PcRest, e.Ok && totalMw is { } t ? Math.Max(0, t - pkg) : null,
                e.Ok ? (totalMw == null ? Said(totalWhy) ?? UsageWords.NotYet : null) : totalMw != null ? UsageWords.NoSplit : Said(totalWhy) ?? UsageWords.NoEnergy),
            notes);
    }

    /// <summary>"Power use now": the top 8 apps, then Windows, the rest of the processor, and the screen with the rest of the PC.</summary>
    public static PowerNow Now(PowerSample prev, PowerSample cur, int mantlePid = 0)
    {
        var total = NowTotal(cur);
        var a = Attribute(prev, cur, mantlePid, total.Mw, total.Why);
        return new(cur.T, cur.T - prev.T, SourceOf(cur.Battery), BatteryNow(cur.Battery), total,
            new(Mw(a.Pkg), Mw(a.Cores), a.Draw.GfxMw != null ? Mw(a.Gfx) : null, a.Draw.Why), a.ShareOf,
            [.. a.Apps.Take(TopNow), a.Windows, a.ChipRest, a.PcRest], UsageWords.CaptionFor(a.ShareOf), a.Notes);
    }
}
