using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Media;

/// A "media" payload ready to be drawn. <paramref name="Key"/> is the same for two payloads that draw the same picture: all
/// of it but its number, its reason for being sent, and where in the song it is (the card's own clock draws that).
public sealed record MediaPayload(JsonObject? Body, string Key);

/// <summary>
/// Turns the payload into what the bar draws from, on any thread but the bar's: a cover is about 100 KB of text. The same
/// picture is always handed on as the same string, so the bar compares a reference where it once compared, copied and
/// parsed the text for every payload.
/// </summary>
public sealed class MediaPayloadReader
{
    const int Keep = 24;
    readonly object _lock = new();
    readonly List<(string Text, int Id)> _pics = new();   // the newest last
    int _ids;

    public MediaPayload Read(JsonElement e)
    {
        var p = e.ValueKind == JsonValueKind.Object ? JsonNode.Parse(e.GetRawText()) as JsonObject : null;
        if (p == null) return new MediaPayload(null, "");
        lock (_lock) return new MediaPayload(p, Key(p));
    }

    string Key(JsonObject p)
    {
        // the pictures step out of the payload as short names while the rest becomes the key, and come back shared
        var back = new List<(JsonObject In, string Name, string Text)>();
        void Pic(JsonObject? o, string name)
        {
            if (o == null || MediaService.Str(o[name]) is not { Length: > 0 } text) return;
            var (shared, id) = Shared(text);
            back.Add((o, name, shared));
            o[name] = "#" + id;
        }
        var shown = p["shown"] as JsonObject;
        Pic(shown, "artwork"); Pic(shown?["app"] as JsonObject, "icon");
        if (p["sessions"] is JsonArray all) foreach (var s in all) Pic(s?["app"] as JsonObject, "icon");

        string place = shown == null ? "" : MediaView.Pos(shown, 0) != null ? "placed" : MediaView.NoPosition(shown);
        var rest = new JsonObject();
        foreach (var kv in p) if (kv.Key is not ("rev" or "why" or "shown")) rest[kv.Key] = kv.Value?.DeepClone();
        if (shown != null) {
            var s = new JsonObject();
            foreach (var kv in shown) if (kv.Key != "timeline") s[kv.Key] = kv.Value?.DeepClone();
            rest["shown"] = s;
        }
        string key = place + "\u0001" + rest.ToJsonString();
        foreach (var (o, name, text) in back) o[name] = text;
        return key;
    }

    (string Text, int Id) Shared(string text)
    {
        int i = _pics.FindIndex(x => x.Text == text);   // another length is another picture at once
        var hit = i >= 0 ? _pics[i] : (text, ++_ids);
        if (i >= 0) _pics.RemoveAt(i); else if (_pics.Count >= Keep) _pics.RemoveAt(0);
        _pics.Add(hit);
        return hit;
    }
}
