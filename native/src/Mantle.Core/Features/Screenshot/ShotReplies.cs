using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Screenshot;

/// <summary>One monitor of a grab. File null = no picture that can be drawn; Why is then the reason
/// if there was one that did not fit (null: Windows gave none). <see cref="Frame"/> is the picture's place in the grab's own pixels.</summary>
public sealed record ShotGrabMonitor(int Index, PxRect Rect, bool Primary, double Scale, string? File, int Offset, PxRect Frame, string? Why = null);

public sealed record ShotGrab(int Id, IReadOnlyList<ShotGrabMonitor> Monitors, IReadOnlyList<PickWindow> Windows,
    int StaleDeleted, double BltMs, double WriteMs, double TotalMs);

public sealed record ShotSaved(string Path, string Name, int W, int H, long Bytes, double EncodeMs, double TotalMs);

public sealed record ShotCopied(int W, int H, double TotalMs);

/// <summary>Reads the sidecar's shot.* replies. A missing or odd field is a default, never a throw: what matters is
/// checked by the feature (a grab with no pictures, a save with no path).</summary>
public static class ShotReplies
{
    static bool Get(JsonElement o, string key, out JsonElement v)
    {
        v = default;
        return o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out v);
    }

    /// <summary>A number, or a number in a string (window handles come as strings).</summary>
    public static double Num(JsonElement o, string key)
    {
        if (!Get(o, key, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    /// <summary>A whole number in <c>int</c> range; anything else is 0.</summary>
    public static int Int(JsonElement o, string key)
    {
        var d = Num(o, key);
        return d is >= int.MinValue and <= int.MaxValue ? (int)Math.Round(d) : 0;
    }

    /// <summary>A handle: read whole, never through a double.</summary>
    public static long Handle(JsonElement o, string key)
    {
        if (!Get(o, key, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out var n) ? n : 0;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
    }

    public static string? Str(JsonElement o, string key) =>
        Get(o, key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    public static bool Bool(JsonElement o, string key) => Get(o, key, out var v) && v.ValueKind == JsonValueKind.True;

    static PxRect RectOf(JsonElement o) => new(Int(o, "x"), Int(o, "y"), Int(o, "w"), Int(o, "h"));

    static IEnumerable<JsonElement> List(JsonElement o, string key)
    {
        if (!Get(o, key, out var v) || v.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in v.EnumerateArray()) yield return e;
    }

    public static ShotGrab Grab(JsonElement r)
    {
        var monitors = new List<ShotGrabMonitor>();
        foreach (var m in List(r, "monitors"))
        {
            var rect = RectOf(m);
            Get(m, "pixels", out var pixels);
            var file = Str(m, "file");
            // The one format the overlay can draw; another one is "no picture" rather than a scrambled screen.
            string? why = file == null ? null
                : Str(pixels, "format") != "rgba" ? "the picture is in a format Mantle cannot show"
                : ShotScreens.SizeProblem(Int(pixels, "w"), Int(pixels, "h"), rect);
            if (why != null) file = null;
            monitors.Add(new ShotGrabMonitor(Int(m, "index"), rect, Bool(m, "primary"), Num(m, "scale") is > 0 and var s ? s : 1,
                file, Int(pixels, "offset"), Get(m, "frame", out var f) && f.ValueKind == JsonValueKind.Object ? RectOf(f) : rect, why));
        }
        var windows = new List<PickWindow>();
        foreach (var w in List(r, "windows"))
            if (Handle(w, "hwnd") is not 0 and var h) windows.Add(new PickWindow(h, Str(w, "kind") ?? "window", RectOf(w)));
        Get(r, "ms", out var ms);
        return new ShotGrab(Int(r, "grab"), monitors, windows, Int(r, "staleDeleted"), Num(ms, "blt"), Num(ms, "write"), Num(ms, "total"));
    }

    public static ShotSaved Saved(JsonElement r)
    {
        Get(r, "ms", out var ms);
        return new ShotSaved(Str(r, "path") ?? "", Str(r, "name") ?? "", Int(r, "w"), Int(r, "h"), (long)Num(r, "bytes"), Num(ms, "encode"), Num(ms, "total"));
    }

    public static ShotCopied Copied(JsonElement r)
    {
        Get(r, "ms", out var ms);
        return new ShotCopied(Int(r, "w"), Int(r, "h"), Num(ms, "total"));
    }

    public static JsonObject Area(int grab, PxRect box) => new()
    {
        ["grab"] = grab, ["x"] = box.X, ["y"] = box.Y, ["w"] = box.W, ["h"] = box.H,
    };
}
