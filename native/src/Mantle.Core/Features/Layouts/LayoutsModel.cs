using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Layouts;

/// <summary>A rectangle: physical pixels for a window or a monitor, DIPs from the work area's corner for a saved one.</summary>
public readonly record struct LayoutRect(double X, double Y, double W, double H)
{
    public JsonObject ToJson() => new() { ["x"] = X, ["y"] = Y, ["w"] = W, ["h"] = H };

    public static LayoutRect? Read(JsonElement o, string key)
    {
        if (LayoutJson.Get(o, key) is not { ValueKind: JsonValueKind.Object } r) return null;
        return LayoutJson.Num(r, "x") is { } x && LayoutJson.Num(r, "y") is { } y && LayoutJson.Num(r, "w") is { } w && LayoutJson.Num(r, "h") is { } h
            ? new LayoutRect(x, y, w, h) : null;
    }
}

public readonly record struct LayoutSize(double W, double H);

/// <summary>A monitor as <c>layouts.windows</c> reports it.</summary>
public sealed record LayoutMonitor(string Id, string Device, bool Primary, double Dpi, LayoutRect Bounds, LayoutRect Work);

/// <summary>An open window as <c>layouts.windows</c> reports it. Its title is only ever hashed, never kept or logged.</summary>
public sealed record LayoutWindow(string Hwnd, int Pid, string Exe)
{
    public string Name { get; init; } = "";
    public string Desc { get; init; } = "";
    public string Product { get; init; } = "";
    public string Aumid { get; init; } = "";
    public string Title { get; init; } = "";
    public string State { get; init; } = "normal";
    public bool Arranged { get; init; }
    public string Monitor { get; init; } = "";
    public LayoutRect? Frame { get; init; }
    public LayoutRect? Normal { get; init; }
    public bool Elevated { get; init; }
    public bool Ours { get; init; }

    // a record prints every property: a title must not reach a log that way
    public override string ToString() => "window " + Hwnd;
}

/// <summary>The answer of <c>layouts.windows</c>: the monitors, and the windows front to back.</summary>
public sealed record LayoutScreen(IReadOnlyList<LayoutMonitor> Monitors, IReadOnlyList<LayoutWindow> Windows)
{
    public static LayoutScreen Read(JsonElement a)
    {
        var mons = new List<LayoutMonitor>();
        foreach (var m in LayoutJson.Items(a, "monitors")) {
            var bounds = LayoutRect.Read(m, "bounds");
            var work = LayoutRect.Read(m, "work") ?? bounds;
            if (work is not { } wk) continue;
            mons.Add(new LayoutMonitor(LayoutJson.Str(m, "id"), LayoutJson.Str(m, "device"), LayoutJson.Is(m, "primary"),
                LayoutJson.Num(m, "dpi") is { } d && d > 0 ? d : 96, bounds ?? wk, wk));
        }
        var wins = new List<LayoutWindow>();
        foreach (var w in LayoutJson.Items(a, "windows")) {
            string hwnd = LayoutJson.Str(w, "hwnd");
            if (hwnd.Length == 0) continue;
            wins.Add(new LayoutWindow(hwnd, (int)(LayoutJson.Num(w, "pid") ?? 0), LayoutJson.Str(w, "exe")) {
                Name = LayoutJson.Str(w, "name"), Desc = LayoutJson.Str(w, "desc"), Product = LayoutJson.Str(w, "product"),
                Aumid = LayoutJson.Str(w, "aumid"), Title = LayoutJson.Str(w, "title"),
                State = LayoutJson.Str(w, "state") is "max" or "min" ? LayoutJson.Str(w, "state") : "normal",
                Arranged = LayoutJson.Is(w, "arranged"), Monitor = LayoutJson.Str(w, "monitor"),
                Frame = LayoutRect.Read(w, "frame"), Normal = LayoutRect.Read(w, "normal"),
                Elevated = LayoutJson.Is(w, "elevated"), Ours = LayoutJson.Is(w, "ours"),
            });
        }
        return new LayoutScreen(mons, wins);
    }
}

/// <summary>The monitor a saved window was on.</summary>
public sealed record SavedMonitor(string Device, bool Primary, double? W = null, double? H = null, double? X = null, double? Y = null, double Dpi = 96);

/// <summary>One saved window.</summary>
public sealed record LayoutEntry(string App, string Exe, string? Aumid, IReadOnlyList<string> Tokens, string State, bool Snapped,
    SavedMonitor? Mon, LayoutSize? Work, LayoutRect Rect)
{
    public JsonObject ToJson()
    {
        var t = new JsonArray();
        foreach (var k in Tokens) t.Add((JsonNode?)JsonValue.Create(k));
        JsonObject? mon = null;
        if (Mon is { } m) {
            mon = new JsonObject { ["device"] = m.Device, ["primary"] = m.Primary };
            if (m.W is { } w) mon["w"] = w;
            if (m.H is { } h) mon["h"] = h;
            if (m.X is { } x) mon["x"] = x;
            if (m.Y is { } y) mon["y"] = y;
            mon["dpi"] = m.Dpi;
        }
        return new JsonObject {
            ["app"] = App, ["exe"] = Exe, ["aumid"] = Aumid, ["t"] = t, ["state"] = State, ["snapped"] = Snapped, ["mon"] = mon,
            ["work"] = Work is { } s ? new JsonObject { ["w"] = s.W, ["h"] = s.H } : null, ["rect"] = Rect.ToJson(),
        };
    }
}

/// <summary>A saved layout.</summary>
public sealed record SavedLayout(string Name, string? SavedAt, IReadOnlyList<LayoutEntry> Entries)
{
    public JsonObject ToJson()
    {
        var e = new JsonArray();
        foreach (var x in Entries) e.Add((JsonNode)x.ToJson());
        return new JsonObject { ["name"] = Name, ["savedAt"] = SavedAt, ["entries"] = e };
    }
}

/// <summary>A layout as the menus and the launcher list it.</summary>
public sealed record LayoutBrief(string Name, int Count, IReadOnlyList<string> Apps, string? SavedAt)
{
    public JsonObject ToJson()
    {
        var a = new JsonArray();
        foreach (var x in Apps) a.Add((JsonNode?)JsonValue.Create(x));
        return new JsonObject { ["name"] = Name, ["count"] = Count, ["apps"] = a, ["savedAt"] = SavedAt };
    }
}

static class LayoutJson
{
    public static JsonElement? Get(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : null;

    /// A string, or a number as its text (a window handle can come as either); anything else is "".
    public static string Str(JsonElement o, string k) => Get(o, k) is { } v
        ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "" : "";

    public static string? Text(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    public static bool Is(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.True };
    public static double? Num(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;

    public static IEnumerable<JsonElement> Items(JsonElement o, string k)
    {
        if (Get(o, k) is { ValueKind: JsonValueKind.Array } a) foreach (var x in a.EnumerateArray()) yield return x;
    }
}
