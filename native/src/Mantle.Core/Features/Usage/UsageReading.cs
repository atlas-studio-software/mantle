using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mantle.Core.Features.TaskManager;

namespace Mantle.Core.Features.Usage;

/// <summary>
/// The helper's usage.sample reply (sidecar/Usage.cs) as a <see cref="PowerSample"/>. Whatever is missing or odd in it reads as "not
/// known" with a reason, never a throw. Only a reading without a usable time is no reading. PURE.
/// </summary>
public static partial class UsageReading
{
    /// <summary>The last time a reading may have: two days before the calendar ends, so its local day and the next one exist.</summary>
    public const long LastTime = 253_402_300_799_999 - 2 * 24 * UsageDays.Hour;
    public const string NoTime = "The reading of what uses the power came without a usable time";

    const double Any = double.MaxValue, MostMw = 1e6, MostMwh = 1e9;              // no PC draws 1 kW from a battery: Windows' "unknown" numbers

    public static (PowerSample? Sample, string? Reason) Read(JsonElement r)
    {
        if (Num(r, "t", 0, LastTime) is not { } t) return (null, NoTime);
        return (new(new TaskSnapshot(t, Int(r, "cpus"), (long)(Num(r, "idle", 0, long.MaxValue / 2) ?? -1), Int(r, "parentPid"), Procs(r))) {
            Energy = Energy(Get(r, "energy")),
            Meter = Meter(Get(r, "meter")),
            Gpu = Gpu(Get(r, "gpu")),
            Battery = Battery(Get(r, "battery")),
        }, null);
    }

    static List<TaskProc> Procs(JsonElement r)
    {
        var list = new List<TaskProc>();
        if (Get(r, "procs") is not { ValueKind: JsonValueKind.Array } rows) return list;
        foreach (var p in rows.EnumerateArray())
            if (Int(p, "pid") is > 0 and var pid)
                list.Add(new(pid, Int(p, "ppid"), Str(p, "created") ?? "", Str(p, "file") ?? "", Str(p, "path"), Str(p, "desc"), Int(p, "session"), 0,
                    (long)(Num(p, "cpu", 0, long.MaxValue / 2) ?? 0), Int(p, "windows"), 0, null));
        return list;
    }

    static PowerEnergy Energy(JsonElement? e)
    {
        double? pkg = Num(e, "pkg", 0, Any);
        bool ok = True(e, "ok") == true && pkg != null;                           // without the whole there is nothing to split
        return new(ok, Num(e, "time", 0, Any), pkg, Num(e, "cores", 0, Any), Num(e, "gfx", 0, Any), Why(e, ok, UsageWords.NoEnergy));
    }

    static PowerMeter Meter(JsonElement? m)
    {
        double? mw = Num(m, "mw", 0, MostMw);
        return new(True(m, "ok") == true && mw != null, mw);
    }

    static PowerGpu Gpu(JsonElement? g)
    {
        var used = new Dictionary<int, double>();
        var all = Get(g, "byPid");
        bool ok = True(g, "ok") == true && all is { ValueKind: JsonValueKind.Object };
        if (ok)
            foreach (var x in all!.Value.EnumerateObject())
                if (int.TryParse(Safe(() => x.Name), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 0 && Num(x.Value, 0, Any) is { } time)
                    used[pid] = time;
        return new(ok, used, Why(g, ok, UsageWords.NoGraphics));
    }

    static PowerBattery Battery(JsonElement? b)
    {
        bool ok = True(b, "ok") == true;
        bool? present = True(b, "present");
        double? percent = Num(b, "percent", 0, 100);
        var capacity = Get(b, "capacity");
        return new() {
            Ok = ok, Present = present, Percent = percent, Ac = True(b, "ac"), Charging = True(b, "charging") == true,
            SecondsLeft = Num(b, "secondsLeft", 0, int.MaxValue), Remaining = Num(capacity, "remaining", 0, MostMwh), Rate = Num(capacity, "rate", -MostMw, MostMw),
            Reason = Why(b, ok && (present == false || percent != null), UsageWords.NoBatteryReading),
        };
    }

    /// <summary>The helper's own reason, without names and paths. A part that is not known always has one.</summary>
    static string? Why(JsonElement? o, bool known, string otherwise)
    {
        string said = UsageWords.Scrub(Str(o, "reason")).Trim();
        return said.Length > 0 ? said : known ? null : otherwise;
    }

    static JsonElement? Get(JsonElement? o, string name)
    {
        if (o is not { ValueKind: JsonValueKind.Object } x) return null;
        try { return x.TryGetProperty(name, out var v) ? v : null; }
        catch (InvalidOperationException) { return null; }                        // a broken character in a field's name
    }

    static bool? True(JsonElement? o, string name) => Get(o, name)?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    static double? Num(JsonElement? o, string name, double least, double most) => Get(o, name) is { } v ? Num(v, least, most) : null;
    static double? Num(JsonElement v, double least, double most) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double x) && x >= least && x <= most ? x : null;
    static int Int(JsonElement? o, string name) => (int)(Num(o, name, 0, int.MaxValue) ?? 0);

    static string? Str(JsonElement? o, string name) => Get(o, name) is { ValueKind: JsonValueKind.String } v ? Safe(v.GetString) ?? Safe(() => Mended(v)) : null;

    static string? Safe(Func<string?> read)
    {
        try { return read(); }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { return null; }
    }

    /// <summary>A Windows file name may hold half a character, which GetString refuses. It becomes U+FFFD, so the app keeps its row.</summary>
    static string? Mended(JsonElement v)
    {
        using var d = JsonDocument.Parse(Escape().Replace(v.GetRawText(), m => m.Groups[1].Success ? "\\ufffd" : m.Value));
        return d.RootElement.GetString();
    }

    [GeneratedRegex("""\\(?:(u[dD][89A-Fa-f][0-9A-Fa-f]{2})|.)""", RegexOptions.CultureInvariant)]
    private static partial Regex Escape();
}
