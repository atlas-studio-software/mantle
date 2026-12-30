using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>A number in words, or a dash that says why it is missing.</summary>
public sealed record PerfWord(string? Text, string Why = "")
{
    public const string Dash = "\u2014";
    /// Wi-Fi bars, 0 to 4, in place of the words, which are then the tooltip.
    public int? Bars { get; init; }
    public string Show => Text ?? Dash;
    public string? Tip => Bars is not null ? $"Signal strength: {Text}" : Text is null ? Why : null;
}

/// <summary>Which of the graph's three lines this is.</summary>
public enum PerfInk { Main, Kernel, Second }

/// <summary>One line of a graph; <paramref name="Max"/> is the top of the graph.</summary>
public sealed record PerfTrace(string Id, PerfRing Ring, double Max, PerfInk Ink = PerfInk.Main, bool Fill = false);

/// <summary>A few words in brackets after a caption, and what they mean.</summary>
public sealed record PerfAside(string Words, string Tip);

public sealed record PerfGraph(string Id, IReadOnlyList<PerfTrace> Traces)
{
    /// What is over the graph at the left and at the right. Null = nothing is.
    public string? Left { get; init; }
    public PerfWord? Right { get; init; }
    public IReadOnlyList<PerfAside> Asides { get; init; } = Array.Empty<PerfAside>();
    /// "60 seconds" and "0" under it.
    public bool Foot { get; init; }
    public string? Tip { get; init; }
    /// The caption is a button that chooses the engine of this place.
    public int? Slot { get; init; }
}

public enum PerfShape { One, Mid, Thin, Quad, Cores }

public sealed record PerfGroup(PerfShape Shape, IReadOnlyList<PerfGraph> Graphs)
{
    public int Columns { get; init; } = 1;
    /// A caption over all of them.
    public string? Left { get; init; }
    public string? Right { get; init; }
    public IReadOnlyList<PerfAside> Asides { get; init; } = Array.Empty<PerfAside>();
}

/// <summary>A big number, with the line it stands for when it has one.</summary>
public sealed record PerfStat(string Label, PerfWord Value, PerfInk? Line = null);

public sealed record PerfFact(string Label, PerfWord Value);

/// <summary>A part of the memory bar; the shares add up to 1.</summary>
public sealed record PerfPart(string Name, double Share, string Tip);

public sealed record PerfSplit(IReadOnlyList<PerfPart> Parts, string Why);

/// <summary>Everything the right side shows of one device.</summary>
public sealed record PerfPane(string Title, PerfWord Model, IReadOnlyList<PerfGroup> Groups,
    IReadOnlyList<IReadOnlyList<PerfStat>> Big, IReadOnlyList<PerfFact> Facts)
{
    public PerfSplit? Split { get; init; }

    /// The same words = the same parts in the same places, so the numbers are written into what is already there.
    public string Shape => string.Join("|",
        Split is not null,
        string.Join(";", Groups.Select(g => $"{g.Shape}:{g.Columns}:{g.Left is not null}:{Said(g.Asides)}:" + string.Join(",", g.Graphs.Select(x =>
            $"{x.Id}{(x.Left is null ? "" : "+")}{(x.Foot ? "_" : "")}{x.Slot}" + string.Concat(x.Traces.Select(t => $"{t.Id}{t.Ink}{t.Fill}")) + Said(x.Asides))))),
        string.Join(";", Big.Select(r => string.Join(",", r.Select(s => s.Label + s.Line)))),
        string.Join(",", Facts.Select(f => f.Label)));

    private static string Said(IReadOnlyList<PerfAside> asides) => string.Concat(asides.Select(a => $"({a.Words})"));

    /// What Ctrl+C puts on the clipboard: the same text Windows' Task Manager gives.
    public string Copy()
    {
        static string One(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var lines = new List<string> { One(Title), "", "\t" + One(Model.Show), "" };
        lines.AddRange(Facts.Select(f => $"\t{One(f.Label)}\t{One(f.Value.Show)}"));
        lines.Add("");
        lines.AddRange(Big.SelectMany(r => r).Select(s => $"\t{One(s.Label)}\t{One(s.Value.Show)}"));
        return string.Join("\r\n", lines) + "\r\n";
    }
}

public enum PerfKind { Cpu, Memory, Disk, Network, Gpu, Npu }

/// <summary>A device's card in the list at the left.</summary>
public sealed record PerfCard(string Key, PerfKind Kind, string Title, IReadOnlyList<PerfWord> Lines, IReadOnlyList<PerfTrace> Spark)
{
    public int Number { get; init; }
    internal PerfFacts Facts { get; init; } = new();
}

/// <summary>What the person chose for the graphs.</summary>
public sealed record PerfChoices(bool Logical = false, bool Kernel = false, bool SingleEngine = false)
{
    /// The engine each place of a card's graphs shows, by name.
    public IReadOnlyDictionary<string, IReadOnlyList<string?>> Engines { get; init; } = new Dictionary<string, IReadOnlyList<string?>>();
}

/// <summary>Windows' own units for this page.</summary>
public static class PerfUnits
{
    private const double KB = 1024, MB = KB * 1024, GB = MB * 1024;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly double[] DiskSteps = { 100 * KB, 500 * KB, MB, 5 * MB, 10 * MB, 50 * MB, 100 * MB, 500 * MB, GB, 5 * GB, 10 * GB, 50 * GB };
    private static readonly double[] NetSteps = { 1e5, 5e5, 1e6, 5e6, 1e7, 5e7, 1e8, 5e8, 1e9, 5e9, 1e10, 5e10, 1e11 };
    private static readonly (double Size, string Name)[] BitUnits = { (1e9, "Gbps"), (1e6, "Mbps"), (1e3, "Kbps") };

    private static string Whole(double v) => Math.Floor(v + 0.5).ToString("F0", Inv);
    private static string One(double v) => Math.Round(v, 1, MidpointRounding.AwayFromZero).ToString("F1", Inv);
    /// One decimal, and none when it is a zero.
    private static string Short(double v) => Math.Round(v, 1, MidpointRounding.AwayFromZero).ToString("0.#", Inv);

    public static string? Size(double? b) => b is not { } v ? null : v >= GB ? One(v / GB) + " GB" : Whole(v / MB) + " MB";
    public static string? Pair(double? used, double? total) => used is not { } u || total is not { } t ? null
        : t >= GB ? $"{One(u / GB)}/{One(t / GB)} GB" : $"{Whole(u / MB)}/{Whole(t / MB)} MB";
    public static string? Capacity(double? b) => b is not { } v ? null
        : v / GB >= 1024 ? One(v / GB / 1024) + " TB" : v / GB >= 100 ? Whole(v / GB) + " GB" : One(v / GB) + " GB";
    public static string? Ghz(double? v) => v is not { } g ? null : Math.Round(g, 2, MidpointRounding.AwayFromZero).ToString("F2", Inv) + " GHz";
    public static string? Cache(double? kb) => kb is not { } v ? null : v >= 1024 ? One(v / 1024) + " MB" : Whole(v) + " KB";
    public static string? Ms(double? v) => v is not { } m ? null : One(m) + " ms";
    public static string? Rate(double? bytes) => bytes is not { } b ? null
        : b >= GB ? One(b / GB) + " GB/s" : b >= MB ? One(b / MB) + " MB/s" : Whole(b / KB) + " KB/s";

    private static (double Size, string Name) Unit(double bits) => BitUnits.FirstOrDefault(u => bits >= u.Size) is { Name: not null } u ? u : BitUnits[^1];
    private static string In(double bits, double unit) => bits / unit is var v && v == 0 ? "0" : v < 10 ? One(v) : Whole(v);
    /// Bytes a second in bits.
    public static string? Bits(double? bytes) => bytes * 8 is not { } b ? null : $"{In(b, Unit(b).Size)} {Unit(b).Name}";
    /// Both in the unit of the larger one: "S: 208 R: 3.3 Mbps".
    public static string? SendReceive(double? send, double? receive)
    {
        if (send * 8 is not { } s || receive * 8 is not { } r) return null;
        var unit = Unit(Math.Max(s, r));
        return $"S: {In(s, unit.Size)} R: {In(r, unit.Size)} {unit.Name}";
    }

    private static double Step(double[] steps, double top) => steps.FirstOrDefault(s => s >= top) is var s && s > 0 ? s : top;
    /// The top of a transfer graph: the smallest of Windows' steps that holds the last minute.
    public static double DiskTop(params PerfRing[] rings) => Step(DiskSteps, rings.Max(r => r.Top));
    public static double NetTop(params PerfRing[] rings) => Step(NetSteps, rings.Max(r => r.Top));
    public static string DiskLabel(double s) => s >= GB ? Short(s / GB) + " GB/s" : s >= MB ? Short(s / MB) + " MB/s" : Whole(s / KB) + " KB/s";
    public static string NetLabel(double s) => s >= 1e9 ? Short(s / 1e9) + " Gbps" : s >= 1e6 ? Short(s / 1e6) + " Mbps" : Whole(s / 1e3) + " Kbps";
}

/// <summary>Puts the numbers into words and graphs, device by device. It keeps nothing.</summary>
public static class PerfSpec
{
    private static readonly Dictionary<string, string> Missing = new()
    {
        ["speedGHz"] = "Windows did not report the current processor speed",
        ["baseGHz"] = "Windows did not report the base speed",
        ["virtualization"] = "Windows did not say whether virtualization is on",
        ["threads"] = "The thread count was not read",
        ["handles"] = "The handle count was not read",
        ["compressed"] = "Windows did not report compressed memory",
        ["composition"] = "Windows did not report how memory is split (in use, modified, standby, free)",
        ["speedMTs"] = "Windows did not report the memory speed",
        ["slotsUsed"] = "Windows did not report the memory slots",
        ["formFactor"] = "Windows did not report the form factor",
        ["hardwareReserved"] = "Windows did not report hardware-reserved memory",
        ["cached"] = "Windows did not report cached memory",
        ["respMs"] = "The response time was not measured",
        ["capacity"] = "Windows did not report the disk size",
        ["formatted"] = "Windows did not report the formatted size",
        ["type"] = "Windows did not say whether this disk is an SSD or an HDD",
        ["model"] = "Windows did not report the model",
        ["ssid"] = "No network name (not connected to Wi-Fi, or Windows did not say)",
        ["connType"] = "Windows did not report the connection type",
        ["ipv4"] = "No IPv4 address (not connected, or Windows did not say)",
        ["ipv6"] = "No IPv6 address (not connected, or Windows did not say)",
        ["signal"] = "Windows did not report the signal strength",
        ["driverVersion"] = "Windows did not report the driver version",
        ["driverDate"] = "Windows did not report the driver date",
        ["directX"] = "Windows did not report the DirectX version",
        ["location"] = "Windows did not report where the device sits",
        ["reserved"] = "Windows did not report hardware-reserved memory",
        ["dedicatedUsed"] = "Windows did not report dedicated GPU memory",
        ["dedicatedTotal"] = "Windows did not report dedicated GPU memory",
        ["sharedUsed"] = "Windows did not report shared GPU memory",
        ["sharedTotal"] = "Windows did not report shared GPU memory",
        ["kernelPct"] = "Windows did not report kernel time",
    };

    /// Reasons that say nothing about what is missing, so the page's own words are better.
    private static readonly HashSet<string> Empty = new() { "Windows did not say", "Mantle's helper did not report this" };

    private static string Why(PerfFacts o, string key) =>
        o.Why(key) is { } said && !Empty.Contains(said) ? said : Missing.GetValueOrDefault(key, "Windows did not report this to Mantle");
    private static PerfWord W(string? text, PerfFacts o, string key) => new(text, text is null ? Why(o, key) : "");
    private static PerfWord V(PerfFacts o, string key) => W(o.Str(key), o, key);
    private static PerfWord V(PerfFacts o, string key, Func<double?, string?> words) => W(words(o.Num(key)), o, key);
    private static PerfWord Yes(PerfFacts o, string key) => W(o.Flag(key) is { } b ? b ? "Yes" : "No" : o.Str(key), o, key);
    private static PerfWord Said(string text) => new(text);
    private static PerfTrace Area(string id, PerfRing ring, double max) => new(id, ring, max, PerfInk.Main, true);
    private static IReadOnlyList<PerfGroup> One(params PerfGraph[] graphs) => graphs.Select(g => new PerfGroup(PerfShape.One, new[] { g })).ToArray();

    // ------------------------------------------------------------------ the list

    public static IReadOnlyList<PerfCard> Cards(PerfSeries p)
    {
        var cards = new List<PerfCard>();
        var c = p.Cpu;
        var speed = PerfUnits.Ghz(c.Num("speedGHz"));
        var use = V(c, "pct", Fmt.Pct0);
        cards.Add(new("cpu", PerfKind.Cpu, "CPU", new[] { speed is null || use.Text is null ? use : use with { Text = $"{use.Text}\u2002{speed}" } }, new[] { Area("m", c.Hist, 100) }) { Facts = c });

        var m = p.Mem;
        string? mem = m.Num("used") is { } used && m.Num("total") is { } total
            ? FormattableString.Invariant($"{Gb(used)}/{Gb(total)} GB") + (total > 0 ? $" ({Fmt.Pct0(100 * used / total)})" : "") : null;
        cards.Add(new("mem", PerfKind.Memory, "Memory", new[] { W(mem, m, "used") }, new[] { Area("m", m.Hist, 100) }) { Facts = m });

        for (int i = 0; i < p.Disks.Count; i++)
        {
            var d = p.Disks[i];
            var lines = new List<PerfWord>();
            if (DiskType(d) is { } type) lines.Add(Said(type));
            lines.Add(V(d, "activePct", Fmt.Pct0));
            cards.Add(new("disk:" + d.Id, PerfKind.Disk, d.Str("name") ?? $"Disk {i}", lines, new[] { Area("m", d.Active, 100) }) { Facts = d, Number = i });
        }
        for (int i = 0; i < p.Nets.Count; i++)
        {
            var n = p.Nets[i];
            double top = Math.Max(1, Math.Max(n.Send.Top, n.Receive.Top));
            var now = n.Flag("connected") == false ? Said("Not connected") : W(PerfUnits.SendReceive(n.Num("sendBps"), n.Num("recvBps")), n, "sendBps");
            cards.Add(new("net:" + n.Id, PerfKind.Network, n.Str("kind") ?? "Network", new[] { Said(n.Str("name") ?? n.Str("adapter") ?? ""), now },
                new[] { Area("r", n.Receive, top), new PerfTrace("s", n.Send, top, PerfInk.Second) }) { Facts = n, Number = i });
        }
        foreach (bool npu in new[] { false, true })
        {
            int at = 0;
            foreach (var g in p.Gpus.Where(g => g.Npu == npu))
            {
                int number = g.Index ?? at;
                cards.Add(new((npu ? "npu:" : "gpu:") + g.Id, npu ? PerfKind.Npu : PerfKind.Gpu, FormattableString.Invariant($"{(npu ? "NPU" : "GPU")} {number}"),
                    new[] { Said(g.Str("name") ?? ""), V(g, "pct", Fmt.Pct0) }, new[] { Area("m", g.Hist, 100) }) { Facts = g, Number = number });
                at++;
            }
        }
        return cards;
    }

    private static string Gb(double bytes) => Math.Round(bytes / 1073741824, 1, MidpointRounding.AwayFromZero).ToString("F1", CultureInfo.InvariantCulture);

    private static string? DiskType(PerfDisk d) => d.Str("type") is not { } type ? null : d.Str("bus") == "NVMe" ? $"{type} (NVMe)" : type;

    // ------------------------------------------------------------------ the right side

    public static PerfPane Pane(PerfCard card, PerfChoices choices) => card.Facts switch
    {
        PerfCpu c => Cpu(c, choices),
        PerfMem m => Memory(m),
        PerfDisk d => Disk(d, card.Title),
        PerfNet n => Network(n),
        PerfGpu { Npu: true } g => Npu(g, card.Title),
        PerfGpu g => Gpu(g, card.Title, choices),
        _ => throw new ArgumentException("A card without a device.", nameof(card)),
    };

    /// The columns of the small graphs, one for each logical processor.
    public static int CoreColumns(int n) => n <= 4 ? Math.Max(1, n) : n <= 16 ? 4 : (int)Math.Ceiling(Math.Sqrt(n));

    private static PerfPane Cpu(PerfCpu c, PerfChoices choices)
    {
        PerfGroup group;
        var asides = new List<PerfAside>();
        if (choices.Logical && c.Cores.Count > 0)
        {
            bool kernel = choices.Kernel && c.CoresKernel.Count == c.Cores.Count;
            if (choices.Kernel && !kernel) asides.Add(new("kernel times: whole CPU only", "Mantle reads kernel time for the whole CPU, not for each logical processor"));
            group = new(PerfShape.Cores, c.Cores.Select((ring, i) => new PerfGraph(FormattableString.Invariant($"c{i}"),
                Lines(ring, kernel ? c.CoresKernel[i] : null)) { Tip = FormattableString.Invariant($"CPU {i}") }).ToArray())
            { Columns = CoreColumns(c.Cores.Count), Left = "% Utilization over 60 seconds", Right = "100%", Asides = asides };
        }
        else
        {
            if (choices.Logical) asides.Add(new("logical processors not reported", Why(c, "perCore")));
            bool kernel = choices.Kernel && c.Kernel.Any;
            if (choices.Kernel && !kernel) asides.Add(new("kernel times not reported", Why(c, "kernelPct")));
            group = new(PerfShape.One, new[] { new PerfGraph("u", Lines(c.Hist, kernel ? c.Kernel : null)) { Left = "% Utilization", Right = Said("100%"), Asides = asides, Foot = true } });
        }
        return new("CPU", V(c, "name"), new[] { group }, new[]
        {
            new PerfStat[] { new("Utilization", V(c, "pct", Fmt.Pct0)), new("Speed", V(c, "speedGHz", PerfUnits.Ghz)) },
            new PerfStat[] { new("Processes", V(c, "procs")), new("Threads", V(c, "threads")), new("Handles", V(c, "handles")) },
            new PerfStat[] { new("Up time", V(c, "uptimeSec", Fmt.Uptime)) },
        }, new PerfFact[]
        {
            new("Base speed:", V(c, "baseGHz", PerfUnits.Ghz)), new("Sockets:", V(c, "sockets")), new("Cores:", V(c, "cores")),
            new("Logical processors:", V(c, "logical")), new("Virtualization:", V(c, "virtualization")),
            new("L1 cache:", V(c, "l1KB", PerfUnits.Cache)), new("L2 cache:", V(c, "l2KB", PerfUnits.Cache)), new("L3 cache:", V(c, "l3KB", PerfUnits.Cache)),
        });

        static PerfTrace[] Lines(PerfRing use, PerfRing? kernel) => kernel is null ? new[] { Area("m", use, 100) }
            : new[] { Area("m", use, 100), new PerfTrace("k", kernel, 100, PerfInk.Kernel, true) };
    }

    private static readonly (string Name, Func<MemSplit, double?> Of, string Words)[] Parts =
    {
        ("In use", s => s.InUse, "Memory used by processes, drivers, or the operating system"),
        ("Modified", s => s.Modified, "Memory whose contents must be written to disk before it can be used for another purpose"),
        ("Standby", s => s.Standby, "Memory that contains cached data and code that is not actively in use"),
        ("Free", s => s.Free, "Memory that is not currently in use, and that will be repurposed first when processes, drivers, or the operating system need more memory"),
    };

    private static PerfPane Memory(PerfMem m)
    {
        var size = V(m, "total", PerfUnits.Size);
        double sum = m.Split is { } s ? Parts.Sum(p => p.Of(s) ?? 0) : 0;
        var parts = sum <= 0 ? Array.Empty<PerfPart>()
            : Parts.Select(p => new PerfPart(p.Name, (p.Of(m.Split!) ?? 0) / sum, $"{p.Name} ({PerfUnits.Size(p.Of(m.Split!)) ?? PerfWord.Dash})\n{p.Words}")).ToArray();
        var used = V(m, "used", PerfUnits.Size);
        var packed = V(m, "compressed", PerfUnits.Size);
        return new("Memory", size, One(new PerfGraph("u", new[] { Area("m", m.Hist, 100) }) { Left = "Memory usage", Right = size, Foot = true }), new[]
        {
            new PerfStat[] { new("In use (Compressed)", used.Text is null ? used : new($"{used.Text} ({packed.Show})", packed.Why)), new("Available", V(m, "avail", PerfUnits.Size)) },
            new PerfStat[] { new("Committed", W(PerfUnits.Pair(m.Num("committed"), m.Num("commitLimit")), m, "committed")), new("Cached", V(m, "cached", PerfUnits.Size)) },
            new PerfStat[] { new("Paged pool", V(m, "pagedPool", PerfUnits.Size)), new("Non-paged pool", V(m, "nonPagedPool", PerfUnits.Size)) },
        }, new PerfFact[]
        {
            new("Speed:", W(m.Str("speedMTs") is { } mts ? mts + " MT/s" : null, m, "speedMTs")),
            new("Slots used:", W(m.Str("slotsUsed") is { } on && m.Str("slotsTotal") is { } of ? $"{on} of {of}" : null, m, "slotsUsed")),
            new("Form factor:", V(m, "formFactor")), new("Hardware reserved:", V(m, "hardwareReserved", PerfUnits.Size)),
        }) { Split = new(parts, Why(m, "composition")) };
    }

    private static PerfPane Disk(PerfDisk d, string title)
    {
        double top = PerfUnits.DiskTop(d.Reads, d.Writes);
        return new(title, V(d, "model"), new PerfGroup[]
        {
            new(PerfShape.One, new[] { new PerfGraph("a", new[] { Area("m", d.Active, 100) }) { Left = "Active time", Right = Said("100%"), Foot = true } }),
            new(PerfShape.Mid, new[] { new PerfGraph("t", new[] { Area("r", d.Reads, top), new PerfTrace("w", d.Writes, top, PerfInk.Second) })
                { Left = "Disk transfer rate", Right = Said(PerfUnits.DiskLabel(top)), Foot = true } }),
        }, new[]
        {
            new PerfStat[] { new("Active time", V(d, "activePct", Fmt.Pct0)), new("Average response time", V(d, "respMs", PerfUnits.Ms)) },
            new PerfStat[] { new("Read speed", V(d, "readBps", PerfUnits.Rate), PerfInk.Main), new("Write speed", V(d, "writeBps", PerfUnits.Rate), PerfInk.Second) },
        }, new PerfFact[]
        {
            new("Capacity:", V(d, "capacity", PerfUnits.Capacity)), new("Formatted:", V(d, "formatted", PerfUnits.Capacity)),
            new("System disk:", Yes(d, "systemDisk")), new("Page file:", Yes(d, "pageFile")), new("Type:", W(DiskType(d), d, "type")),
        });
    }

    private static bool Wireless(string? kind) => kind is not null
        && (kind.Contains("wifi", StringComparison.OrdinalIgnoreCase) || kind.Contains("wi-fi", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("wireless", StringComparison.OrdinalIgnoreCase) || kind.Contains("802.11", StringComparison.Ordinal));

    private static PerfWord Signal(PerfNet n)
    {
        if (n.Num("signal") is not { } s) return W(null, n, "signal");
        double q = Math.Clamp(s, 0, 100);
        int bars = Math.Min(4, (int)Math.Ceiling(q / 25));
        return Said($"{bars} of 4 bars ({Fmt.Pct0(q)})") with { Bars = bars };
    }

    private static PerfPane Network(PerfNet n)
    {
        double top = PerfUnits.NetTop(n.Send, n.Receive);
        bool wifi = Wireless(n.Str("kind"));
        var facts = new List<PerfFact> { new("Adapter name:", V(n, "name")) };
        if (wifi) facts.Add(new("SSID:", V(n, "ssid")));
        facts.Add(new("Connection type:", V(n, "connType")));
        facts.Add(new("IPv4 address:", V(n, "ipv4")));
        facts.Add(new("IPv6 address:", V(n, "ipv6")));
        if (wifi) facts.Add(new("Signal strength:", Signal(n)));
        return new(n.Str("kind") ?? "Network", V(n, "adapter"), One(new PerfGraph("t", new[] { Area("r", n.Receive, top), new PerfTrace("s", n.Send, top, PerfInk.Second) })
        {
            Left = "Throughput", Right = Said(PerfUnits.NetLabel(top)), Foot = true,
            Asides = n.Flag("connected") == false ? new[] { new PerfAside("not connected", "Windows says this adapter is not connected") } : Array.Empty<PerfAside>(),
        }), new[] { new PerfStat[] { new("Send", V(n, "sendBps", PerfUnits.Bits), PerfInk.Second), new("Receive", V(n, "recvBps", PerfUnits.Bits), PerfInk.Main) } }, facts);
    }

    /// How many engines a card's graphs show.
    public static int Slots(PerfGpu g, bool single) => Math.Min(single ? 1 : 4, g.Engines.Count);

    /// The engine a place shows: the one chosen for it while the card has it, else the card's own order.
    public static PerfEngine Engine(PerfGpu g, int slot, PerfChoices choices)
    {
        string? chosen = choices.Engines.GetValueOrDefault(g.Id) is { } names && slot < names.Count ? names[slot] : null;
        return (chosen is null ? null : g.Engines.FirstOrDefault(e => e.Name == chosen)) ?? g.Engines[slot];
    }

    /// A memory graph goes up to the memory there is; without that number, to the most it has seen.
    private static PerfGraph Filled(string id, string left, PerfGpu g, PerfRing ring, string total) =>
        new(id, new[] { Area("m", ring, g.Num(total) is { } t and > 0 ? t : Math.Max(1, ring.Top)) }) { Left = left, Right = V(g, total, PerfUnits.Size) };

    private static PerfPane Gpu(PerfGpu g, string title, PerfChoices choices)
    {
        int slots = Slots(g, choices.SingleEngine);
        var engines = Enumerable.Range(0, slots).Select(i =>
        {
            var e = Engine(g, i, choices);
            return new PerfGraph(FormattableString.Invariant($"e{i}"), new[] { Area("m", e.Hist, 100) })
            { Left = e.Name ?? "Engine", Right = new(Fmt.Pct0(e.Pct), "Windows did not report this engine"), Slot = i };
        }).ToArray();
        if (slots == 0) engines = new[] { new PerfGraph("e0", new[] { Area("m", g.Hist, 100) })
            { Left = "% Utilization", Right = Said("100%"), Asides = new[] { new PerfAside("engines not reported", Why(g, "engines")) } } };
        double? used = g.Num("dedicatedUsed") + g.Num("sharedUsed"), total = g.Num("dedicatedTotal") + g.Num("sharedTotal");
        return new(title, V(g, "name"), new PerfGroup[]
        {
            new(slots > 1 ? PerfShape.Quad : PerfShape.One, engines) { Columns = slots > 1 ? 2 : 1 },
            new(PerfShape.Thin, new[] { Filled("d", "Dedicated GPU memory usage", g, g.Dedicated, "dedicatedTotal") }),
            new(PerfShape.Thin, new[] { Filled("s", "Shared GPU memory usage", g, g.Shared, "sharedTotal") }),
        }, new[]
        {
            new PerfStat[] { new("Utilization", V(g, "pct", Fmt.Pct0)), new("Dedicated GPU memory", W(PerfUnits.Pair(g.Num("dedicatedUsed"), g.Num("dedicatedTotal")), g, "dedicatedUsed")) },
            new PerfStat[] { new("GPU Memory", W(PerfUnits.Pair(used, total), g, "sharedUsed")), new("Shared GPU memory", W(PerfUnits.Pair(g.Num("sharedUsed"), g.Num("sharedTotal")), g, "sharedUsed")) },
        }, new PerfFact[]
        {
            new("Driver version:", V(g, "driverVersion")), new("Driver date:", V(g, "driverDate")), new("DirectX version:", V(g, "directX")),
            new("Physical location:", V(g, "location")), new("Hardware reserved memory:", V(g, "reserved", PerfUnits.Size)),
        });
    }

    private static PerfPane Npu(PerfGpu g, string title) => new(title, V(g, "name"), new PerfGroup[]
    {
        new(PerfShape.One, new[] { new PerfGraph("u", new[] { Area("m", g.Hist, 100) }) { Left = "% Utilization", Right = Said("100%"), Foot = true } }),
        new(PerfShape.Thin, new[] { Filled("s", "Shared memory usage", g, g.Shared, "sharedTotal") }),
    }, new[]
    {
        new PerfStat[] { new("Utilization", V(g, "pct", Fmt.Pct0)), new("Shared memory", W(PerfUnits.Pair(g.Num("sharedUsed"), g.Num("sharedTotal")), g, "sharedUsed")) },
    }, new PerfFact[] { new("Driver version:", V(g, "driverVersion")), new("Driver date:", V(g, "driverDate")), new("Physical location:", V(g, "location")) });
}
