using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Media;

/// A "media" payload ready to be drawn. <paramref name="Key"/> is the same for two payloads that draw the same picture: all
/// of it but what is new at every read though nothing changed: its number, its reason for being sent, how long a picked
/// app has been away, and where in the song it is (<c>timeline</c>, which the card's own clock draws).
public sealed record MediaPayload(JsonObject? Body, string Key);

/// <summary>
/// Turns the payload into what the bar draws from, on any thread but the bar's: a cover is about 100 KB of text. The same
/// picture is always handed on as the same string, so the bar compares a reference where it once compared, copied and
/// parsed the text for every payload. One caller at a time.
/// </summary>
public sealed class MediaPayloadReader
{
    sealed class Pic { public string Text = ""; public int Id; public long Used; }
    readonly List<Pic> _pics = new();   // those of this payload and the one before it
    int _ids;
    long _read;

    public MediaPayload Read(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || JsonObject.Create(e) is not { } p) return new MediaPayload(null, "");
        _read++;
        string key = Key(p);
        _pics.RemoveAll(x => x.Used < _read - 1);
        return new MediaPayload(p, key);
    }

    string Key(JsonObject p)
    {
        // the pictures step out of the payload as short names while the rest becomes the key, and come back shared
        var back = new List<(JsonObject In, string Name, string Text)>();
        void Step(JsonObject? o, string name)
        {
            if (o == null || Shared(o[name]) is not { } pic) return;
            back.Add((o, name, pic.Text));
            o[name] = "#" + pic.Id;
        }
        var shown = p["shown"] as JsonObject;
        Step(shown, "artwork"); Step(shown?["app"] as JsonObject, "icon");
        if (p["sessions"] is JsonArray all) foreach (var s in all) Step((s as JsonObject)?["app"] as JsonObject, "icon");

        // whether there is a position, or why not: the position itself is not part of the key
        string place = shown == null ? "" : MediaView.Pos(shown, 0) != null ? "placed" : MediaView.NoPosition(shown);
        var rest = new JsonObject();
        foreach (var kv in p) if (kv.Key is not ("rev" or "why" or "shown")) rest[kv.Key] = kv.Value?.DeepClone();
        if ((rest["pick"] as JsonObject)?["waiting"] is JsonObject wait) { wait.Remove("goneMs"); wait.Remove("leftMs"); }
        if (shown != null) {
            var s = new JsonObject();
            foreach (var kv in shown) if (kv.Key != "timeline") s[kv.Key] = kv.Value?.DeepClone();
            rest["shown"] = s;
        }
        string key = place + "\u0001" + rest.ToJsonString();
        foreach (var (o, name, text) in back) o[name] = text;
        return key;
    }

    /// The picture, as the string it had last time. Compared in place: a known one costs no new text.
    Pic? Shared(JsonNode? n)
    {
        if (n is not JsonValue v || !v.TryGetValue<JsonElement>(out var e) || e.ValueKind != JsonValueKind.String || e.ValueEquals("")) return null;
        var hit = _pics.Find(x => e.ValueEquals(x.Text));
        if (hit == null) _pics.Add(hit = new Pic { Text = e.GetString()!, Id = ++_ids });
        hit.Used = _read;
        return hit;
    }
}

/// <summary>One place a picture is drawn in. Pictures are decoded off the UI thread, so an older song's can be ready after a
/// newer one's: only the newest source asked for is ever drawn. UI thread only.</summary>
public sealed class PictureSlot
{
    const string None = "\u0001";
    string? _src = None;

    /// The next <see cref="Put"/> draws again, whatever its source.
    public void Forget() => _src = None;

    /// Nothing when <paramref name="src"/> is the source already asked for.
    public async Task Put<T>(string? src, Func<string?, Task<T>> load, Action<T> draw)
    {
        if (src == _src) return;
        _src = src;
        var got = await load(src).ConfigureAwait(true);
        if (src == _src) draw(got);
    }
}
