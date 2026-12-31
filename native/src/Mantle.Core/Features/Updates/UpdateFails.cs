using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// The versions that did not get installed (the <c>failed</c> key). Mantle stops trying one by itself after it did not start once,
/// after three downloads in a row failed, or after its installer stopped or was cut off three times. A newer version starts fresh.
/// </summary>
public sealed class UpdateFails
{
    public const int Most = 3;
    const int Keep = 8;

    sealed record One(string Tag, int Fetches, int Stops, bool Never, string Why);
    readonly List<One> _all = new();   // the newest last

    public static UpdateFails Read(JsonElement? saved)
    {
        var f = new UpdateFails();
        if (saved is not { ValueKind: JsonValueKind.Array } a) return f;
        foreach (var o in a.EnumerateArray())
        {
            if (o.ValueKind != JsonValueKind.Object) continue;
            int Count(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? Math.Clamp(n, 0, Most) : 0;
            string? Text(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Text("tag") is { } tag && UpdateVersion.SafeTag(tag))
                f.Put(new(tag, Count("fetches"), Count("stops"), o.TryGetProperty("never", out var n) && n.ValueKind == JsonValueKind.True, Text("why") ?? "no reason was kept"));
        }
        return f;
    }

    public JsonArray ToJson() => new(_all.Select(o => (JsonNode)new JsonObject
        { ["tag"] = o.Tag, ["fetches"] = o.Fetches, ["stops"] = o.Stops, ["never"] = o.Never, ["why"] = o.Why }).ToArray());

    One Of(string tag) => _all.Find(o => o.Tag == tag) ?? new(tag, 0, 0, false, "");

    void Put(One o)
    {
        _all.RemoveAll(x => x.Tag == o.Tag);
        _all.Add(o);
        if (_all.Count > Keep) _all.RemoveAt(0);
    }

    public void Fetch(string tag, string why) { var o = Of(tag); Put(o with { Fetches = o.Fetches + 1, Why = o.Never || o.Stops >= Most ? o.Why : why }); }
    /// The download worked: only failures in a row count.
    public void Fetched(string tag) { if (Of(tag) is { Fetches: > 0 } o) Put(o with { Fetches = 0 }); }
    /// <param name="again">This try was counted before; only the reason is new.</param>
    public void Stop(string tag, string why, bool again = false) { var o = Of(tag); Put(o with { Stops = o.Stops + (again ? 0 : 1), Why = why }); }
    public void Never(string tag, string why) => Put(Of(tag) with { Never = true, Why = why });
    public void Forget(string tag) => _all.RemoveAll(o => o.Tag == tag);

    /// <summary>Why Mantle does not install this version by itself any more, as a part of a sentence; null = it still does.</summary>
    public string? GivenUp(string tag) => Of(tag) is var o && o.Never ? o.Why
        : o.Stops >= Most ? $"three tries did not get it installed; the last time: {o.Why}"
        : o.Fetches >= Most ? $"the download failed three times in a row; the last time: {o.Why}" : null;
}
