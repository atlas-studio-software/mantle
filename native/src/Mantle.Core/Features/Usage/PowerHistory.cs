using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Mantle.Core.Features.Usage;

/// <summary>An app in a stored bucket: its exe file name (never a path), name, mW (null = no energy meter) and share of processor time.</summary>
public sealed record PowerBucketApp(string Key, string Name, double? Mw, double? CpuShare)
{
    public override string ToString() => "an app";
}

/// <summary>
/// About five minutes of power use, one line of the stored history: {t (start, UTC ms), dur (s), pkg, cores, gfx, rest (mW), total,
/// totalHow (capacity | rate), ac, pct, perApp, apps:[[key, name, mW, cpuShare]]}, as the Electron Mantle wrote it.
/// PerApp is true ONLY when Screen time was on; then, and only then, there are app rows.
/// </summary>
public sealed record PowerBucket(double T, double Dur)
{
    public double? Pkg { get; init; }
    public double? Cores { get; init; }
    public double? Gfx { get; init; }
    public double? Rest { get; init; }
    public double? Total { get; init; }
    public string? TotalHow { get; init; }
    public bool? Ac { get; init; }
    public double? Pct { get; init; }
    public bool PerApp { get; init; }
    public IReadOnlyList<PowerBucketApp> Apps { get; init; } = [];
    public double End => T + Dur * 1000;
    public override string ToString() => "a power bucket";

    /// <summary>The totals only: every app name and exe name dropped, the Windows row too.</summary>
    public PowerBucket WithoutApps() => this with { PerApp = false, Apps = [] };

    /// <summary>A stored line, or null when it is not one. Mended = the store must write the file back: a line from before the
    /// per-app rule (no perApp) loses its app rows, and a path used as a key becomes the exe name.</summary>
    public static (PowerBucket? Bucket, bool Mended) Parse(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return (null, false);
        double? N(string k) => o.TryGetProperty(k, out var e) ? Num(e) : null;
        if (N("t") is not { } t || N("dur") is not (> 0 and double dur) || !o.TryGetProperty("apps", out var rows) || rows.ValueKind != JsonValueKind.Array) return (null, false);
        var kind = o.TryGetProperty("perApp", out var pa) ? pa.ValueKind : JsonValueKind.Undefined;
        bool perApp = kind == JsonValueKind.True, mended = !perApp && (kind != JsonValueKind.False || rows.GetArrayLength() > 0);
        var apps = new List<PowerBucketApp>();
        if (perApp)
            foreach (var r in rows.EnumerateArray()) {
                if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() == 0 || r[0].ValueKind != JsonValueKind.String) continue;
                int n = r.GetArrayLength();
                string was = r[0].GetString()!, key = UsageApps.Rekey(was);
                if (key != was) mended = true;
                string? name = n > 1 && r[1].ValueKind == JsonValueKind.String ? r[1].GetString() : null;
                apps.Add(new(key, string.IsNullOrEmpty(name) ? key : name, n > 2 ? Num(r[2]) : null, n > 3 ? Num(r[3]) : null));
            }
        return (new PowerBucket(t, dur) {
            Pkg = N("pkg"), Cores = N("cores"), Gfx = N("gfx"), Rest = N("rest"), Total = N("total"), Pct = N("pct"), PerApp = perApp, Apps = apps,
            TotalHow = o.TryGetProperty("totalHow", out var how) && how.ValueKind == JsonValueKind.String ? how.GetString() : null,
            Ac = o.TryGetProperty("ac", out var ac) ? ac.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null,
        }, mended);
    }

    static double? Num(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;

    /// <summary>The line to store, without its line end. App rows only when <see cref="PerApp"/>.</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) {
            void N(string k, double? v) { if (v is { } x) w.WriteNumber(k, x); else w.WriteNull(k); }
            void V(double? v) { if (v is { } x) w.WriteNumberValue(x); else w.WriteNullValue(); }
            w.WriteStartObject();
            N("t", T); N("dur", Dur); N("pkg", Pkg); N("cores", Cores); N("gfx", Gfx); N("rest", Rest); N("total", Total);
            w.WriteString("totalHow", TotalHow);
            if (Ac is { } ac) w.WriteBoolean("ac", ac); else w.WriteNull("ac");
            N("pct", Pct);
            w.WriteBoolean("perApp", PerApp);
            w.WriteStartArray("apps");
            if (PerApp) foreach (var a in Apps) {
                w.WriteStartArray();
                w.WriteStringValue(a.Key); w.WriteStringValue(a.Name); V(a.Mw); V(a.CpuShare);
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

/// <summary>What happened between two readings. PerApp = Screen time is on. Rates = the battery rates read in between (mW).</summary>
public sealed record PowerBetween(int MantlePid = 0, bool Slept = false, bool AcFlip = false, bool PerApp = false, IReadOnlyList<double>? Rates = null);

/// <summary>One local hour. Power: battery | ac | mixed. Covered = how much of it was measured, 0..1. Null = not known.</summary>
public sealed record PowerHour(long T, double? ChipWh, double? TotalWh, string? Power, double Covered);

/// <summary>Kind: app | windows | apps (not split, Screen time was off) | chip-rest | pc-rest. Path: memory only, for the icon.</summary>
public sealed record PowerHistoryRow(string Key, string Kind, string Name, string? Path, double? Share, double? Wh, string? Why)
{
    public override string ToString() => "a power row";
}

public sealed record PowerTotals(double? ChipWh, double? TotalWh, string? TotalWhy, double CoveredMs, long SpanMs);

/// <summary>usage.power.history's reply. Range: today | 24h. PerApp: all | part | none, null when empty.</summary>
public sealed record PowerHistoryView(string Range, long From, long To, string? ShareOf, IReadOnlyList<PowerHour> Hours, string? PerApp, string? PerAppWhy,
    IReadOnlyList<PowerHistoryRow> Rows, PowerTotals Totals, bool Empty, string? EmptyWhy, string Caption);

/// <summary>Power use over time (lib/features/_usage-core.js makeBucket .. history). PURE.</summary>
public static class PowerHistory
{
    public const int TopStored = 10, BucketMinS = 60, BucketMaxS = 450;

    /// <summary>The bucket between two readings, or Gap: why there is none, in words.</summary>
    public static (PowerBucket? Bucket, string? Gap) MakeBucket(PowerSample? prev, PowerSample? cur, PowerBetween? between = null)
    {
        var o = between ?? new();
        if (prev == null || cur == null) return (null, "there is no earlier reading");
        double dur = (cur.T - prev.T) / 1000;
        if (!(dur >= BucketMinS && dur <= BucketMaxS)) return (null, $"the readings are {PowerShare.Round(dur):0} s apart, not about 5 minutes");
        if (o.Slept) return (null, "the PC slept in between");
        if (PowerShare.EnergyMw(prev, cur).Reset) return (null, UsageWords.MeterRestarted);
        PowerBattery? pb = prev.Battery, cb = cur.Battery;
        bool flip = o.AcFlip || (pb != null && cb != null && pb.Ac != cb.Ac);
        if (flip && cb?.Remaining > pb?.Remaining) return (null, "the charger was plugged in");

        double? total = null;
        string? how = null, why = null;
        switch (PowerShare.SourceOf(cb)) {
            case "battery":
                if (PowerShare.SourceOf(pb) == "battery" && !flip && pb!.Remaining - cb!.Remaining is > 0 and double drop) {
                    (total, how) = (PowerShare.Round(drop * 3600 / dur), "capacity");
                } else {
                    double[] rates = [.. (o.Rates ?? []).Append(pb?.Rate ?? 0).Append(cb!.Rate ?? 0).Where(x => x < 0)];
                    if (rates.Length > 0) (total, how) = (PowerShare.Round(-rates.Average()), "rate");
                    else why = UsageWords.NotYet;
                }
                break;
            case "ac": why = UsageWords.OnMains; break;
            case "nobattery": why = UsageWords.NoBattery; break;
            default: why = UsageWords.NoSource; break;
        }

        var a = PowerShare.Attribute(prev, cur, o.MantlePid, total, why);
        var apps = new List<PowerBucketApp>();
        if (o.PerApp) {
            apps.AddRange(a.Apps.Where(r => r.Mw > 0 || r.CpuShare > 0).Take(TopStored).Append(a.Windows).Select(r => new PowerBucketApp(r.Key, r.Name, r.Mw, r.CpuShare)));
        }
        return (new PowerBucket(prev.T, PowerShare.Round(dur * 10) / 10) {
            Pkg = PowerShare.Mw(a.Pkg), Cores = PowerShare.Mw(a.Cores), Gfx = a.Draw.GfxMw != null ? PowerShare.Mw(a.Gfx) : null, Rest = a.ChipRest.Mw,
            Total = total, TotalHow = how, Ac = cb?.Ac, Pct = cb?.Percent, PerApp = o.PerApp, Apps = apps,
        }, null);
    }

    sealed class Slot
    {
        public long T, End;
        public double Ms, Chip, Total;
        public bool ChipGap, TotalGap, OnMains, OnBattery;
    }

    sealed class Sum(string name) { public readonly string Name = name; public double Wh, Cpu; }

    /// <summary>"Today" (local midnight to now) or the last 24 h (24 local hours up to now, the running one included). App rows come
    /// only from buckets kept while Screen time was on; the apps of the others are one "Apps and Windows" row with the reason.</summary>
    /// <param name="livePaths">Exe file name -> path of the apps running now (memory only), for a row's icon.</param>
    public static PowerHistoryView View(IEnumerable<PowerBucket> buckets, bool today, long now, UsageDays days, IReadOnlyDictionary<string, string>? livePaths = null)
    {
        long from = today ? days.DayStart(now) : days.HourBefore(now, 23);
        var slots = new List<Slot>();
        for (long t = from; t < now;) { long end = Math.Min(days.NextHour(t), now); slots.Add(new() { T = t, End = end }); t = end; }
        var used = buckets.Where(b => b.End > from && b.T < now).ToArray();
        bool empty = used.Length == 0, allPkg = !empty && used.All(b => b.Pkg != null), allTotal = allPkg && used.All(b => b.Total != null);
        string? shareOf = empty ? null : allTotal ? "pc" : allPkg ? "chip" : "cpu";

        var sums = new Dictionary<string, Sum>(StringComparer.Ordinal);
        double chipWh = 0, totalWh = 0, coveredMs = 0, chipRestWh = 0, pcRestWh = 0, unsplitWh = 0;
        foreach (var b in used) {
            double ms = Math.Min(b.End, now) - Math.Max(b.T, from), kh = ms / UsageDays.Hour / 1000;      // mW x kh = Wh
            double apart = (b.Cores ?? 0) + (b.Gfx ?? 0);
            coveredMs += ms;
            chipWh += (b.Pkg ?? 0) * kh;
            totalWh += (b.Total ?? 0) * kh;
            chipRestWh += (b.Rest ?? (b.Pkg is { } p ? Math.Max(0, p - apart) : 0)) * kh;
            if (b.Pkg is { } pkg) {
                if (b.Total is { } total) pcRestWh += Math.Max(0, total - pkg) * kh;
                if (!b.PerApp) unsplitWh += apart * kh;
            }
            if (b.PerApp) foreach (var a in b.Apps) {
                if (!sums.TryGetValue(a.Key, out var s)) sums[a.Key] = s = new(a.Name);
                s.Wh += (a.Mw ?? 0) * kh;
                s.Cpu += (a.CpuShare ?? 0) * (ms / 1000);
            }
            foreach (var sl in slots) {
                double part = Math.Min(b.End, sl.End) - Math.Max(b.T, sl.T);
                if (part <= 0) continue;
                sl.Ms += part;
                if (b.Pkg is { } c) sl.Chip += c * part / UsageDays.Hour / 1000; else sl.ChipGap = true;
                if (b.Total is { } w) sl.Total += w * part / UsageDays.Hour / 1000; else sl.TotalGap = true;
                if (b.Ac == false) sl.OnBattery = true; else sl.OnMains = true;
            }
        }
        var hours = slots.Select(s => new PowerHour(s.T, s.Ms > 0 && !s.ChipGap ? R3(s.Chip) : null, s.Ms > 0 && !s.TotalGap ? R3(s.Total) : null,
            s.Ms <= 0 ? null : s.OnBattery && s.OnMains ? "mixed" : s.OnBattery ? "battery" : "ac", Math.Min(1, R3(s.Ms / (s.End - s.T))))).ToArray();

        bool watts = shareOf is "pc" or "chip";
        double whole = shareOf == "pc" ? Math.Max(totalWh, chipWh) : shareOf == "chip" ? chipWh : coveredMs / 1000;
        double Part(double x) => whole > 0 ? PowerShare.R4(x / whole) : 0;
        PowerHistoryRow App(string key, string kind, string name, Sum? s) =>
            new(key, kind, name, kind == "app" ? livePaths?.GetValueOrDefault(key) : null, Part(watts ? s?.Wh ?? 0 : s?.Cpu ?? 0), watts ? R3(s?.Wh ?? 0) : null, null);
        PowerHistoryRow Rest(string kind, string name, double wh, bool known, string? why) =>
            new(kind, kind, name, null, known && whole > 0 ? Part(wh) : null, known ? R3(wh) : null, known ? null : why);

        bool anyBattery = used.Any(b => b.Ac == false), anyMains = used.Any(b => b.Ac != false);
        string noTotal = !anyBattery ? (!empty && used.All(b => b.Pct == null) ? UsageWords.NoBattery : UsageWords.OnMains)
            : anyMains ? UsageWords.PartOnMains : UsageWords.PartNotYet;
        string? perApp = empty ? null : used.All(b => b.PerApp) ? "all" : used.Any(b => b.PerApp) ? "part" : "none";
        var rows = new List<PowerHistoryRow>();
        if (!empty) {
            rows.AddRange(sums.Where(s => s.Key != "windows").Select(s => App(s.Key, "app", s.Value.Name, s.Value))
                .OrderByDescending(r => r.Share).ThenBy(r => r.Name, StringComparer.Ordinal).Take(PowerShare.TopNow));
            if (perApp != "none") rows.Add(App("windows", "windows", UsageWords.Windows, sums.GetValueOrDefault("windows")));
            if (perApp != "all") rows.Add(Rest("apps", UsageWords.AppsAndWindows, unsplitWh, watts, UsageWords.PerAppWhy));
            rows.Add(Rest("chip-rest", UsageWords.ChipRest, chipRestWh, watts, UsageWords.NoEnergy));
            rows.Add(Rest("pc-rest", UsageWords.PcRest, pcRestWh, shareOf == "pc", watts ? noTotal : UsageWords.NoSplit));
        }
        return new(today ? "today" : "24h", from, now, shareOf, hours, perApp,
            perApp switch { "none" => UsageWords.PerAppWhy, "part" => UsageWords.PerAppPart, _ => null }, rows,
            new(allPkg ? R3(chipWh) : null, allTotal ? R3(totalWh) : null, allTotal || empty ? null : noTotal, coveredMs, now - from),
            empty, empty ? (today ? UsageWords.EmptyToday : UsageWords.EmptyDay) : null, UsageWords.CaptionFor(shareOf));
    }

    static double R3(double x) => ScreenTimeData.R3(x);
}
