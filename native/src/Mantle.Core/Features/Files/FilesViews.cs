using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Files;

/// <summary>_files-core.js cleanView / putView / getView (:235-260) and mergeRecent (:408-420), PURE: how each folder is shown
/// (the settings' "views" map, by lower-case path, oldest first) and the Recent list.</summary>
public static class FilesViews
{
    public const int Max = 400;
    static readonly string[] Views = { "details", "list", "grid" }, Sorts = { "name", "date", "type", "size", "created", "deleted", "location" },
        Dirs = { "asc", "desc" }, Groups = { "none", "type", "date", "size", "letter" }, Sizes = { "small", "medium", "large" };

    /// Only the known fields with known values; never null.
    public static JsonObject Clean(JsonElement v)
    {
        var o = new JsonObject();
        if (v.ValueKind != JsonValueKind.Object) return o;
        void One(string k, string[] allowed)
        {
            if (v.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String && x.GetString() is { } s && allowed.Contains(s)) o[k] = s;
        }
        One("view", Views); One("sort", Sorts); One("dir", Dirs); One("group", Groups);
        if (v.TryGetProperty("cols", out var c) && c.ValueKind == JsonValueKind.Array)
        {
            var a = new JsonArray();
            foreach (var x in c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(10)) a.Add((JsonNode?)x.GetString());
            o["cols"] = a;
        }
        One("size", Sizes);
        return o;
    }

    static string Key(string p) => (FilesPaths.Norm(p) ?? p).ToLowerInvariant();

    /// A new map with this folder's view as the newest; the oldest go beyond <see cref="Max"/>.
    public static JsonObject Put(JsonElement views, string path, JsonElement view, long now)
    {
        var o = views.ValueKind == JsonValueKind.Object ? JsonObject.Create(views.Clone())! : new JsonObject();
        string key = Key(path);
        o.Remove(key);
        var v = Clean(view);
        v["at"] = now;
        o[key] = v;
        foreach (string old in o.Select(p => p.Key).Take(Math.Max(0, o.Count - Max)).ToArray()) o.Remove(old);
        return o;
    }

    /// This folder's own view, or null when it has none.
    public static JsonObject? Get(JsonElement views, string path)
    {
        if (views.ValueKind != JsonValueKind.Object || !views.TryGetProperty(Key(path), out var v)) return null;
        var o = Clean(v);
        return o.Count > 0 ? o : null;
    }

    /// Several recent lists as one: newest first, each path once.
    public static JsonArray MergeRecent(IEnumerable<JsonElement> lists, int max)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outp = new JsonArray();
        var all = lists.Where(l => l.ValueKind == JsonValueKind.Array).SelectMany(l => l.EnumerateArray())
            .Where(x => !string.IsNullOrEmpty(FilesArgs.Str(x, "path"))).OrderByDescending(x => FilesArgs.Num(x, "m") ?? 0);
        foreach (var x in all)
        {
            if (outp.Count >= max) break;
            if (seen.Add(FilesArgs.Str(x, "path")!)) outp.Add((JsonNode?)JsonObject.Create(x.Clone()));
        }
        return outp;
    }
}

/// <summary>Reading a page's arguments: the wrong type is "not given", never an exception.</summary>
public static class FilesArgs
{
    public static bool Get(JsonElement a, string k, out JsonElement v)
    {
        v = default;
        return a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out v) && v.ValueKind != JsonValueKind.Null;
    }
    public static string? Str(JsonElement a, string k) => Get(a, k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static double? Num(JsonElement a, string k) => Get(a, k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
    public static bool Is(JsonElement a, string k) => Get(a, k, out var v) && v.ValueKind == JsonValueKind.True;
    public static bool IsFalse(JsonElement a, string k) => Get(a, k, out var v) && v.ValueKind == JsonValueKind.False;
    /// A field as a node of its own (null when not there), for passing a helper's answer on.
    public static JsonNode? Node(JsonElement a, string k) => Get(a, k, out var v) ? Node(v) : null;
    public static JsonNode? Node(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Object => JsonObject.Create(v.Clone()),
        JsonValueKind.Array => JsonArray.Create(v.Clone()),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => JsonValue.Create(v.Clone()),
    };
    public static JsonArray Arr(JsonElement a, string k) => Get(a, k, out var v) && v.ValueKind == JsonValueKind.Array ? JsonArray.Create(v.Clone())! : new JsonArray();
    public static JsonElement El(JsonNode? n) { using var d = JsonDocument.Parse(n?.ToJsonString() ?? "null"); return d.RootElement.Clone(); }
}
