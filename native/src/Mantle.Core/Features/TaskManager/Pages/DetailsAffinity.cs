using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>Windows' "Processor affinity": a tick for each processor this PC has.</summary>
public sealed class AffinityBody : AskBody
{
    public const string AllWords = "<All processors>", Reading = "Reading its current affinity...",
        NoneWords = "The process must have affinity with at least one processor.";

    private readonly SortedDictionary<int, bool> _cpus = new();

    public bool Loaded { get; private set; }
    /// The processors, by number: a gap in the numbers is a processor this PC does not have.
    public IReadOnlyCollection<int> Cpus => _cpus.Keys;
    public bool IsOn(int cpu) => _cpus.GetValueOrDefault(cpu);
    /// Null = some of them.
    public bool? All => _cpus.Values.All(on => on) ? true : _cpus.Values.Any(on => on) ? null : false;
    public ulong Mask => _cpus.Where(c => c.Value).Aggregate(0UL, (m, c) => m | 1UL << c.Key);
    /// What could not be read.
    public string? Why { get; private set; }
    public string? Wrong => _cpus.Count > 0 && Mask == 0 ? NoneWords : null;

    public override bool Ready => Mask != 0;
    public override string Focus => "body";

    public void Set(int cpu, bool on)
    {
        if (!_cpus.TryGetValue(cpu, out var was) || was == on) return;
        _cpus[cpu] = on;
        Redraw();
    }

    public void SetAll(bool on)
    {
        foreach (var cpu in _cpus.Keys.ToArray()) _cpus[cpu] = on;
        Redraw();
    }

    internal void Read(OpAnswer a)
    {
        Loaded = true;
        var o = a.Ok && a.Result.ValueKind == JsonValueKind.Object ? a.Result : default;
        ulong? now = Bits(o, "mask"), system = Bits(o, "systemMask");
        // the highest processor's number, not how many there are: the numbers can have gaps
        var n = system is > 0 and { } s ? 64 - BitOperations.LeadingZeroCount(s) : o.ValueKind == JsonValueKind.Object ? (int)Math.Min(64, Json.Num(o, "logical") ?? 0) : 0;
        for (var i = 0; i < n; i++)
            if (system is not > 0 || (system.Value >> i & 1) == 1) _cpus[i] = now is null || (now.Value >> i & 1) == 1;
        var why = (o.ValueKind == JsonValueKind.Object ? Json.Str(o, "maskWhy") : null) ?? a.Reason;
        var tail = why is { Length: > 0 } ? $" ({why.TrimEnd('.')})" : "";
        Why = _cpus.Count == 0 ? $"Mantle could not tell how many processors this PC has{tail}."
            : now is null ? $"Mantle could not read its current affinity{tail}; every processor is ticked." : null;
        Redraw();
    }

    /// A mask as the helper program writes it (a decimal number in quotes), as hex, or as a plain number.
    private static ulong? Bits(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetUInt64(out var n) ? n : null;
        if (v.ValueKind != JsonValueKind.String || v.GetString()?.Trim() is not { Length: > 0 } s) return null;
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(s.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var h) ? h : null
            : ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
