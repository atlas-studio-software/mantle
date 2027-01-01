using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Mantle.Core.Features.Usage;

/// <summary>A stored app: name, exe file name, icon. Never a path. IconKnown = asked for already (null = it has none).</summary>
public sealed class ScreenApp
{
    public required string Name { get; init; }
    public string? File { get; init; }
    public string? Icon { get; set; }
    public bool IconKnown { get; set; }
}

public sealed class ScreenDay
{
    public Dictionary<string, double> Apps { get; init; } = new(StringComparer.Ordinal);
    public double[] Hours { get; init; } = new double[24];
}

/// <summary>screentime.json: {v:1, apps:{key:{name, file, icon}}, days:{'YYYY-MM-DD':{apps:{key:seconds}, hours:[24]}}},
/// the same file the Electron Mantle wrote (lib/features/_usage-core.js parseScreentime, toJSON).</summary>
public sealed class ScreenTimeData
{
    public Dictionary<string, ScreenApp> Apps { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ScreenDay> Days { get; } = new(StringComparer.Ordinal);

    public bool IsEmpty => Apps.Count == 0 && Days.Count == 0;

    internal static double R3(double x) => Math.Floor(x * 1000 + 0.5) / 1000;      // JavaScript's Math.round
    static double? Num(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
    static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary>Data, or Problem in words (a wrong shape; the store keeps the file as .bad). Small value faults are mended.
    /// Mended = something private was dropped or re-keyed, so the store writes the file back at once.</summary>
    public static (ScreenTimeData? Data, bool Mended, string? Problem) Parse(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return (null, false, "it is not a screen time record");
        bool hasV = obj.TryGetProperty("v", out var v);
        if (!hasV || Num(v) != 1) return (null, false, "it is version " + (hasV ? v.GetRawText() : "undefined") + ", not 1");
        if (!obj.TryGetProperty("apps", out var apps) || apps.ValueKind != JsonValueKind.Object) return (null, false, "its app list is missing");
        if (!obj.TryGetProperty("days", out var days) || days.ValueKind != JsonValueKind.Object) return (null, false, "its day list is missing");
        var data = new ScreenTimeData();
        bool mended = false;
        foreach (var p in apps.EnumerateObject()) {
            var a = p.Value;
            if (a.ValueKind != JsonValueKind.Object) continue;
            string nk = UsageApps.Rekey(p.Name), file = Str(a, "file") ?? "", bare = UsageApps.BaseName(file);
            if (nk != p.Name || bare != file || a.EnumerateObject().Any(f => f.Name is not ("name" or "file" or "icon"))) mended = true;
            if (data.Apps.ContainsKey(nk)) continue;               // two old paths, one exe name: the first one's name
            var rec = new ScreenApp { Name = Str(a, "name") is { Length: > 0 } n ? n : nk, File = bare.Length > 0 ? bare : null };
            if (a.TryGetProperty("icon", out var icon)) {
                string? was = icon.ValueKind == JsonValueKind.String ? icon.GetString() : null;
                rec.IconKnown = true;
                rec.Icon = UsageApps.IconOf(was);
                if (icon.ValueKind != JsonValueKind.Null && rec.Icon == null) mended = true;
            }
            data.Apps[nk] = rec;
        }
        foreach (var p in days.EnumerateObject()) {
            if (!UsageDays.IsDate(p.Name) || p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                return (null, false, "its day \"" + (p.Name.Length > 20 ? p.Name[..20] : p.Name) + "\" is not readable");
            var day = new ScreenDay();
            if (p.Value.ValueKind == JsonValueKind.Object) {
                if (p.Value.TryGetProperty("apps", out var da) && da.ValueKind == JsonValueKind.Object)
                    foreach (var s in da.EnumerateObject()) {
                        string nk = UsageApps.Rekey(s.Name);
                        if (nk != s.Name) mended = true;
                        if (Num(s.Value) is > 0 and double sec) day.Apps[nk] = R3(day.Apps.GetValueOrDefault(nk) + sec);
                    }
                if (p.Value.TryGetProperty("hours", out var hs) && hs.ValueKind == JsonValueKind.Array) {
                    int h = 0;
                    foreach (var x in hs.EnumerateArray()) { if (h >= 24) break; day.Hours[h++] = Num(x) is > 0 and double sec ? sec : 0; }
                }
            }
            data.Days[p.Name] = day;
        }
        return (data, mended, null);
    }

    /// <summary>What goes to disk: {v, apps, days} only.</summary>
    public byte[] ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteStartObject("apps");
            foreach (var (k, a) in Apps) {
                w.WriteStartObject(k);
                w.WriteString("name", a.Name);
                w.WriteString("file", a.File);
                if (a.IconKnown) w.WriteString("icon", a.Icon);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteStartObject("days");
            foreach (var (date, d) in Days) {
                w.WriteStartObject(date);
                w.WriteStartObject("apps");
                foreach (var (k, s) in d.Apps) w.WriteNumber(k, s);
                w.WriteEndObject();
                w.WriteStartArray("hours");
                foreach (double h in d.Hours) w.WriteNumberValue(h);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }
}
