using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>The last 60 numbers of one graph, oldest first; what was not measured is null. It never grows.</summary>
public sealed class PerfRing
{
    public const int Size = 60;
    private readonly double[] _v = Enumerable.Repeat(double.NaN, Size).ToArray();
    private int _oldest;

    /// Moves only when the picture did: a flat line that stays flat keeps it.
    public int Version { get; private set; }
    public double? this[int i] { get { double v = _v[(_oldest + i) % Size]; return double.IsNaN(v) ? null : v; } }
    public bool Any => _v.Any(v => !double.IsNaN(v));
    public double Top => _v.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max();

    public void Push(double? value)
    {
        double v = value is { } n && double.IsFinite(n) ? n : double.NaN;
        bool flat = _v.All(x => x.Equals(v));
        _v[_oldest] = v;
        _oldest = (_oldest + 1) % Size;
        if (!flat) Version++;
    }

    public double?[] ToArray() => Enumerable.Range(0, Size).Select(i => this[i]).ToArray();
}

/// <summary>What Windows said about one thing, by the name the helper gives it, and for what is missing, why.</summary>
public class PerfFacts
{
    private readonly Dictionary<string, object> _said = new();
    private readonly Dictionary<string, string> _why = new();

    public double? Num(string key) => _said.TryGetValue(key, out var v) && v is double d ? d : null;
    public string? Str(string key) => _said.TryGetValue(key, out var v) ? v switch
    {
        string s => s,
        double d => d.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "Yes" : "No",
        _ => null,
    } : null;
    public bool? Flag(string key) => _said.TryGetValue(key, out var v) && v is bool b ? b : null;
    public string? Why(string key) => _why.GetValueOrDefault(key);

    internal void Forget() { _said.Clear(); _why.Clear(); }
    internal void Set(string key, object? value) { if (value is not null) { _said[key] = value; _why.Remove(key); } }
    internal void Miss(string key, string why) { if (!_said.ContainsKey(key)) _why[key] = why; }

    /// Takes the keys out of an answer. A missing one gets the answer's own reason, else <paramref name="otherwise"/>.
    internal void Learn(JsonElement? from, IEnumerable<string> keys, Func<string, string?> why, string otherwise)
    {
        foreach (var key in keys)
        {
            object? v = null;
            if (from is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var e)) v = e.ValueKind switch
            {
                JsonValueKind.Number => e.GetDouble() is var n && double.IsFinite(n) ? (object)n : null,
                JsonValueKind.String => e.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
            if (v is null) Miss(key, why(key) is { Length: > 0 } w ? w : otherwise); else Set(key, v);
        }
    }
}

public sealed class PerfCpu : PerfFacts
{
    public PerfRing Hist { get; } = new();
    public PerfRing Kernel { get; } = new();
    public IReadOnlyList<PerfRing> Cores { get; internal set; } = Array.Empty<PerfRing>();
    /// Empty until Windows gives the kernel time of each logical processor.
    public IReadOnlyList<PerfRing> CoresKernel { get; internal set; } = Array.Empty<PerfRing>();
}

/// <summary>Bytes of memory by what they hold. Null = that part was not said.</summary>
public sealed record MemSplit(double? InUse, double? Modified, double? Standby, double? Free);

public sealed class PerfMem : PerfFacts
{
    /// Percent of the memory in use.
    public PerfRing Hist { get; } = new();
    public MemSplit? Split { get; internal set; }
}

/// <summary>A disk, an adapter, a graphics card or an NPU.</summary>
public abstract class PerfDevice : PerfFacts
{
    public required string Id { get; init; }
    internal abstract void Pad();
}

public sealed class PerfDisk : PerfDevice
{
    public PerfRing Active { get; } = new();
    public PerfRing Reads { get; } = new();
    public PerfRing Writes { get; } = new();
    internal override void Pad() { Active.Push(null); Reads.Push(null); Writes.Push(null); }
}

public sealed class PerfNet : PerfDevice
{
    /// Bits a second, as Windows draws them; the facts are bytes a second.
    public PerfRing Send { get; } = new();
    public PerfRing Receive { get; } = new();
    internal override void Pad() { Send.Push(null); Receive.Push(null); }
}

public sealed record PerfEngine(string Key, PerfRing Hist)
{
    public string? Name { get; internal set; }
    public double? Pct { get; internal set; }
}

public sealed class PerfGpu : PerfDevice
{
    public bool Npu { get; internal set; }
    /// The n of "GPU n" as Windows counts it.
    public int? Index { get; internal set; }
    public PerfRing Hist { get; } = new();
    public PerfRing Dedicated { get; } = new();
    public PerfRing Shared { get; } = new();
    public IReadOnlyList<PerfEngine> Engines { get; internal set; } = Array.Empty<PerfEngine>();
    internal override void Pad() { }
}

/// <summary>Everything the Performance page draws: one answer of the helper is one point in every graph. A device that is
/// gone takes its history with it.</summary>
public sealed class PerfSeries
{
    private const string Unsaid = "Windows did not say", NoGpuWord = "Mantle's helper did not report this";
    private static readonly string[] CpuLive = { "kernelPct", "speedGHz", "procs", "threads", "handles", "uptimeSec" },
        CpuFixed = { "name", "baseGHz", "sockets", "cores", "logical", "virtualization", "l1KB", "l2KB", "l3KB" },
        MemLive = { "total", "used", "avail", "committed", "commitLimit", "cached", "pagedPool", "nonPagedPool", "compressed" },
        MemFixed = { "speedMTs", "slotsUsed", "slotsTotal", "formFactor", "hardwareReserved" },
        DiskKeys = { "model", "type", "activePct", "respMs", "readBps", "writeBps", "capacity", "formatted", "systemDisk", "pageFile" },
        NetKeys = { "sendBps", "recvBps", "ssid", "connType", "ipv4", "ipv6", "signal", "linkBps", "connected" },
        GpuKeys = { "name", "pct", "dedicatedUsed", "dedicatedTotal", "sharedUsed", "sharedTotal", "driverVersion", "driverDate", "directX", "location", "reserved" };

    private readonly Dictionary<string, PerfDisk> _disks = new();
    private readonly Dictionary<string, PerfNet> _nets = new();
    private readonly Dictionary<string, PerfGpu> _gpus = new();

    /// False until the first answer.
    public bool Any { get; private set; }
    public PerfCpu Cpu { get; } = new();
    public PerfMem Mem { get; } = new();
    public IReadOnlyList<PerfDisk> Disks { get; private set; } = Array.Empty<PerfDisk>();
    public IReadOnlyList<PerfNet> Nets { get; private set; } = Array.Empty<PerfNet>();
    /// Graphics cards and NPUs, as Windows lists them.
    public IReadOnlyList<PerfGpu> Gpus { get; private set; } = Array.Empty<PerfGpu>();
    /// Why a whole list is missing. Null = Windows gave one.
    public string? DisksWhy { get; private set; }
    public string? NetsWhy { get; private set; }
    public string? GpusWhy { get; private set; }

    /// <param name="s">The answer to <c>taskmgr.perf</c> with everything in it.</param>
    /// <param name="cpuPct">The CPU use the rest of the window shows, so the header and the graph agree.</param>
    public void TakePerf(JsonElement s, double? cpuPct = null)
    {
        Any = true;
        var why = Json.Obj(s, "why");
        var st = Json.Obj(s, "static");
        var stWhy = st is { } x ? Json.Obj(x, "why") : null;
        string late = st is not null ? Unsaid
            : Text(why, "static") ?? (Json.Bool(s, "staticPending") == true ? "still reading the hardware facts" : "the hardware facts have not been read yet");

        var c = Json.Obj(s, "cpu");
        Cpu.Forget();
        double? pct = cpuPct is { } p && double.IsFinite(p) ? p : c is { } c0 ? Json.Num(c0, "pct") : null;
        if (pct is null) Cpu.Miss("pct", Text(why, "cpu.pct") ?? Unsaid); else Cpu.Set("pct", pct);
        Cpu.Learn(c, CpuLive, k => Text(why, "cpu." + k), Unsaid);
        Cpu.Learn(st is { } a ? Json.Obj(a, "cpu") : null, CpuFixed, k => Text(stWhy, "cpu." + k), late);
        Cpu.Hist.Push(pct);
        Cpu.Kernel.Push(Cpu.Num("kernelPct"));
        Cpu.Cores = Cores(Cpu.Cores, c, "perCore", out bool cores);
        Cpu.CoresKernel = Cores(Cpu.CoresKernel, c, "perCoreKernel", out _);
        if (!cores) Cpu.Miss("perCore", Text(why, "cpu.perCore") ?? "no per-processor reading this time");

        var m = Json.Obj(s, "mem");
        Mem.Forget();
        Mem.Learn(m, MemLive, k => Text(why, "mem." + k), Unsaid);
        Mem.Learn(st is { } b ? Json.Obj(b, "mem") : null, MemFixed, k => Text(stWhy, "mem." + k), late);
        Mem.Split = m is { } mm && Json.Obj(mm, "composition") is { } parts
            ? new MemSplit(Json.Num(parts, "inUse"), Json.Num(parts, "modified"), Json.Num(parts, "standby"), Json.Num(parts, "free")) : null;
        if (Mem.Split is null) Mem.Miss("composition", Text(why, "mem.composition") ?? Unsaid);
        Mem.Hist.Push(Mem.Num("used") is { } used && Mem.Num("total") is { } total and > 0
            ? Math.Floor(1000 * used / total + 0.5) / 10 : null);

        bool list = Devices(s, "disks", _disks, id => new PerfDisk { Id = id }, (d, e) =>
        {
            d.Set("name", Json.Str(e, "name"));
            d.Set("bus", Json.Str(e, "bus"));
            d.Learn(e, DiskKeys, Own(e), Unsaid);
            d.Active.Push(d.Num("activePct")); d.Reads.Push(d.Num("readBps")); d.Writes.Push(d.Num("writeBps"));
        }, out var disks);
        Disks = disks;
        DisksWhy = list ? null : Text(why, "disks") ?? "Windows gave no disk list this time";

        list = Devices(s, "nets", _nets, id => new PerfNet { Id = id }, (n, e) =>
        {
            foreach (var key in new[] { "name", "adapter", "kind" }) n.Set(key, Json.Str(e, key));
            n.Learn(e, NetKeys, Own(e), Unsaid);
            n.Send.Push(n.Num("sendBps") * 8); n.Receive.Push(n.Num("recvBps") * 8);
        }, out var nets);
        Nets = nets;
        NetsWhy = list ? null : Text(why, "nets") ?? "Windows gave no adapter list this time";
    }

    /// <param name="s">The answer to <c>taskmgr.gpu</c> with everything in it.</param>
    public void TakeGpu(JsonElement s)
    {
        if (!Devices(s, "gpus", _gpus, id => new PerfGpu { Id = id }, (g, e) =>
        {
            g.Learn(e, GpuKeys, Own(e), NoGpuWord);
            if (g.Str("driverDate") is { } date) g.Set("driverDate", ShortDate(date));
            g.Npu = Json.Str(e, "kind") == "npu";
            g.Index = Json.Num(e, "index") is { } i && i == Math.Floor(i) ? (int)i : null;
            g.Hist.Push(g.Num("pct")); g.Dedicated.Push(g.Num("dedicatedUsed")); g.Shared.Push(g.Num("sharedUsed"));
            if (Text(Json.Obj(e, "why"), "engines") is { } none) g.Miss("engines", none);
            var old = g.Engines.ToDictionary(x => x.Key);
            var now = new List<PerfEngine>();
            foreach (var en in Json.Rows(e, "engines"))
            {
                string? name = Json.Str(en, "name");
                string key = Json.Num(en, "eng") is { } eng ? FormattableString.Invariant($"{Json.Num(en, "phys") ?? 0}:{eng}") : $"name:{name}#{now.Count}";
                if (now.Any(x => x.Key == key)) continue;
                var engine = old.GetValueOrDefault(key) ?? new PerfEngine(key, new PerfRing());
                engine.Name = name;
                engine.Pct = Json.Num(en, "pct");
                engine.Hist.Push(engine.Pct);
                now.Add(engine);
            }
            g.Engines = now;
        }, out var gpus))
        {
            NoGpus(Text(Json.Obj(s, "why"), "gpus") ?? Text(Json.Obj(s, "why"), "totals.gpu") ?? Text(Json.Obj(s, "why"), "gpu") ?? "Windows gave no list of graphics cards this time");
            return;
        }
        Gpus = gpus;
        GpusWhy = gpus.Count > 0 ? null : Text(Json.Obj(s, "why"), "gpus") ?? Text(Json.Obj(s, "why"), "totals.gpu") ?? Text(Json.Obj(s, "why"), "gpu");
    }

    /// The graphics cards could not be read this time: their graphs wait where they are.
    public void NoGpus(string why) { Gpus = Array.Empty<PerfGpu>(); GpusWhy = why; }

    /// Windows' short date for the helper's yyyy-MM-dd; anything else stays as it is.
    public static string ShortDate(string date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? FormattableString.Invariant($"{d.Month}/{d.Day}/{d.Year:0000}") : date;

    private static string? Text(JsonElement? o, string key) => o is { } e && Json.Str(e, key) is { Length: > 0 } s ? s : null;
    private static Func<string, string?> Own(JsonElement device) => k => Text(Json.Obj(device, "why"), k);

    /// One ring for each logical processor. Another number of them starts all of them again.
    private static IReadOnlyList<PerfRing> Cores(IReadOnlyList<PerfRing> rings, JsonElement? cpu, string key, out bool said)
    {
        said = cpu is { ValueKind: JsonValueKind.Object } c && c.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array;
        if (!said) { foreach (var r in rings) r.Push(null); return rings; }
        var now = cpu!.Value.GetProperty(key).EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : (double?)null).ToArray();
        if (now.Length != rings.Count) rings = now.Select(_ => new PerfRing()).ToArray();
        for (int i = 0; i < now.Length; i++) rings[i].Push(now[i]);
        return rings;
    }

    /// False = the answer has no such list: each device keeps its history with a gap in it.
    private static bool Devices<T>(JsonElement s, string key, Dictionary<string, T> known, Func<string, T> make, Action<T, JsonElement> take, out IReadOnlyList<T> now) where T : PerfDevice
    {
        now = Array.Empty<T>();
        if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            foreach (var d in known.Values) d.Pad();
            return false;
        }
        var found = new List<T>();
        var seen = new HashSet<string>();
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var given)) continue;
            string? id = given.ValueKind switch { JsonValueKind.String => given.GetString(), JsonValueKind.Number => given.GetRawText(), _ => null };
            if (id is null || !seen.Add(id)) continue;
            if (!known.TryGetValue(id, out var d)) known[id] = d = make(id);
            d.Forget();
            take(d, e);
            found.Add(d);
        }
        foreach (var gone in known.Keys.Where(k => !seen.Contains(k)).ToArray()) known.Remove(gone);
        now = found;
        return true;
    }
}
