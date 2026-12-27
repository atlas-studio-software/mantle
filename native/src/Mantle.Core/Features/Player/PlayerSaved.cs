using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Player;

public enum RepeatMode { Off, All, One }

/// <summary>What the player keeps between runs, besides the queue. A null view means it never chose one.</summary>
public sealed record PlayerState(double Volume = 1, bool Muted = false, double Speed = 1, bool Shuffle = false, RepeatMode Repeat = RepeatMode.Off, bool Subtitles = true, string? View = null);

public sealed record SavedQueue(IReadOnlyList<string> Items, int Index);
public sealed record Playlist(string Id, string Name, IReadOnlyList<string> Items, long At) { public int Count => Items.Count; }
public readonly record struct ResumePlace(double At, double Duration);

/// <summary>
/// The player's saved facts in <c>features\player.json</c>, in Electron's names and shapes so both can read the file:
/// <c>state</c>, <c>queue</c>, <c>playlists</c>, <c>resume</c>. A value that is not what it should be counts as not there.
/// Every write says in plain words when it did not happen.
/// </summary>
public sealed class PlayerSaved
{
    public const int MaxItems = 5000, MaxPlaylists = 200, MaxName = 80, MaxPlaces = 400;
    static readonly StoreWrite NotAPlace = new(false, "no position given");

    readonly IStore _store;
    readonly TimeProvider _time;
    JsonObject? _places;
    bool _dirty;

    public PlayerSaved(IStore store, TimeProvider? time = null) { _store = store; _time = time ?? TimeProvider.System; }

    long Now => _time.GetUtcNow().ToUnixTimeMilliseconds();
    JsonNode? Get(string key) => _store.TryGet(key, out var v) ? JsJson.FromElement(v) : null;
    /// A number read from the file answers as any kind; one put in here a moment ago answers only as the kind it was put in as.
    static double? Num(JsonNode? n) => n is not JsonValue v ? null
        : v.TryGetValue(out double d) ? double.IsFinite(d) ? d : null : v.TryGetValue(out long l) ? l : v.TryGetValue(out int i) ? i : null;
    static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) ? b : null;
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /* ---- the window's place ---- */
    public PlayerRect? Place => Get("bounds") is JsonObject o && Num(o["x"]) is { } x && Num(o["y"]) is { } y && Num(o["width"]) is { } w && Num(o["height"]) is { } h && w > 0 && h > 0 ? new(x, y, w, h) : null;
    public async ValueTask<bool> SetPlaceAsync(PlayerRect r) =>
        r.W > 0 && r.H > 0 && (await _store.SetAsync("bounds", new JsonObject { ["x"] = r.X, ["y"] = r.Y, ["width"] = r.W, ["height"] = r.H })).Ok;

    /* ---- state ---- */
    public static string RepeatWord(RepeatMode r) => r switch { RepeatMode.All => "all", RepeatMode.One => "one", _ => "off" };
    public static RepeatMode? RepeatOf(string? s) => s switch { "off" => RepeatMode.Off, "all" => RepeatMode.All, "one" => RepeatMode.One, _ => null };
    public static bool IsView(string? s) => s is { Length: > 0 and <= 12 } && s.All(c => c is >= 'a' and <= 'z');

    static PlayerState Merge(PlayerState s, JsonObject? o) => o is null ? s : new(
        Num(o["volume"]) is { } v ? Math.Clamp(v, 0, 1) : s.Volume, Bool(o["muted"]) ?? s.Muted, Num(o["speed"]) is { } p ? Math.Clamp(p, 0.25, 4) : s.Speed,
        Bool(o["shuffle"]) ?? s.Shuffle, RepeatOf(Str(o["repeat"])) ?? s.Repeat, Bool(o["subs"]) ?? s.Subtitles, IsView(Str(o["view"])) ? Str(o["view"]) : s.View);

    public PlayerState State => Merge(new(), Get("state") as JsonObject);

    public static JsonObject NodeOf(PlayerState s)
    {
        var o = new JsonObject { ["volume"] = s.Volume, ["muted"] = s.Muted, ["speed"] = s.Speed, ["shuffle"] = s.Shuffle, ["repeat"] = RepeatWord(s.Repeat), ["subs"] = s.Subtitles };
        if (s.View is not null) o["view"] = s.View;
        return o;
    }

    public ValueTask<StoreWrite> SetStateAsync(PlayerState s) => _store.SetAsync("state", NodeOf(s));
    /// Only the keys named; anything out of range is brought into range, anything odd is left as it was.
    public ValueTask<StoreWrite> SetStateAsync(JsonObject some) => SetStateAsync(Merge(State, some));

    /* ---- the play queue ---- */
    static List<string> Paths(IEnumerable<string?> items) => items.Where(x => x is { Length: > 0 and <= 1024 } && Path.IsPathFullyQualified(x)).Take(MaxItems).ToList()!;
    static List<string> Paths(JsonNode? n) => n is JsonArray a ? Paths(a.Select(Str)) : [];

    public SavedQueue? Queue => Get("queue") is JsonObject o && Paths(o["items"]) is { Count: > 0 } items ? new(items, (int)Math.Clamp(Num(o["index"]) ?? 0, 0, items.Count - 1)) : null;

    public ValueTask<StoreWrite> SetQueueAsync(IEnumerable<string> items, int index)
    {
        var list = Paths(items);
        return _store.SetAsync("queue", new JsonObject { ["items"] = Arr(list), ["index"] = Math.Max(0, Math.Min(list.Count - 1, index)) });
    }

    static JsonArray Arr(IEnumerable<string> x) => new(x.Select(s => (JsonNode?)s).ToArray());

    /* ---- playlists ---- */
    public IReadOnlyList<Playlist> Playlists => Get("playlists") is JsonArray a
        ? a.OfType<JsonObject>().Where(o => Str(o["id"]) is { Length: > 0 } && Str(o["name"]) is not null).Select(o => new Playlist(Str(o["id"])!, Str(o["name"])!, Paths(o["items"]), (long)(Num(o["at"]) ?? 0))).ToList() : [];

    ValueTask<StoreWrite> Set(IEnumerable<Playlist> all) => _store.SetAsync("playlists",
        new JsonArray(all.Select(p => (JsonNode?)new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["items"] = Arr(p.Items), ["at"] = p.At }).ToArray()));

    public static string NameOf(string? s) { s = (s ?? "").Trim(); return s.Length > MaxName ? s[..MaxName] : s; }

    /// A new one, or the one with this id written over.
    public async ValueTask<(Playlist? Saved, string? Reason)> SavePlaylistAsync(string? name, IEnumerable<string> items, string? id = null)
    {
        name = NameOf(name);
        if (name.Length == 0) return (null, "give the playlist a name");
        var all = Playlists.ToList();
        int i = id is null ? -1 : all.FindIndex(p => p.Id == id);
        if (i < 0 && all.Count >= MaxPlaylists) return (null, "there are already " + MaxPlaylists + " playlists: delete one first");
        var pl = new Playlist(i >= 0 ? all[i].Id : Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)), name, Paths(items), Now);
        if (i >= 0) all[i] = pl; else all.Add(pl);
        return (await Set(all)) is { Ok: true } ? (pl, null) : (null, "the playlist could not be saved");
    }

    public async ValueTask<(Playlist? Gone, string? Reason)> DeletePlaylistAsync(string? id)
    {
        var all = Playlists;
        if (all.FirstOrDefault(p => p.Id == id) is not { } gone) return (null, "that playlist is already gone");
        return (await Set(all.Where(p => p != gone))) is { Ok: true } ? (gone, null) : (null, "the playlist could not be removed");
    }

    public async ValueTask<string?> RestorePlaylistAsync(Playlist? pl)
    {
        if (pl is null || pl.Id.Length == 0) return "nothing to put back";
        return (await Set(Playlists.Where(p => p.Id != pl.Id).Append(pl with { Name = NameOf(pl.Name), Items = Paths(pl.Items), At = Now }))).Ok ? null : "the playlist could not be put back";
    }

    /* ---- where each video was left ---- */
    /// A path is kept only as this short print of it, as Electron does: the file names what you watched to nobody.
    public static string KeyOf(string path) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16];

    /// The places live under "places". Electron keeps them under "resume", the very name of the option that switches them off, so
    /// there each one writes over the other: the switch forgets every place, and the next place switches it on again. What
    /// Electron saved is read from there, and moves here with the first place (or the first use of the switch) in this Mantle.
    JsonObject Places => _places ??= Get("places") as JsonObject ?? Get("resume") as JsonObject ?? [];

    /// Reads the places Electron saved under the option's name, before the option can write over them; says whether there are any.
    /// Nothing is written: a Mantle that is only started leaves Electron's file as it was. See <see cref="KeepOld"/>.
    public bool HoldOld()
    {
        if (Get("places") is JsonObject || Get("resume") is not JsonObject { Count: > 0 }) return false;
        return Places.Count > 0;
    }
    /// The option was written over them: they go into the file again, under their own name, with the next flush.
    public void KeepOld() => _dirty = true;

    public int PlaceCount => Places.Count;
    public bool Unsaved => _dirty;

    /// Where to go on, or null: never for another version of the file, never for the first ten seconds.
    public ResumePlace? PlaceOf(string path, long size) =>
        Places[KeyOf(path)] is JsonObject o && Num(o["size"]) == size && Num(o["t"]) is { } t && t > 10 ? new(t, Num(o["d"]) ?? 0) : null;

    /// Remember a place. One that is barely started, or done, or music, is forgotten: it starts at the top next time.
    /// It is written by <see cref="FlushAsync"/>, so a playing film does not write every few seconds.
    public StoreWrite SetPlace(string path, long size, double at, double duration)
    {
        if (!(at >= 0) || !(duration > 0) || !double.IsFinite(at) || !double.IsFinite(duration)) return NotAPlace;
        string k = KeyOf(path);
        if (at < 10 || at > duration - 15 || PlayerFormats.KindOf(path) == PlayerFormats.Audio) { if (!Places.Remove(k)) return StoreWrite.Done; }
        else Places[k] = new JsonObject { ["t"] = Math.Round(at * 10) / 10, ["d"] = Math.Round(duration), ["size"] = size, ["at"] = Now };
        _dirty = true;
        return StoreWrite.Done;
    }

    public async ValueTask<StoreWrite> FlushAsync()
    {
        if (!_dirty) return StoreWrite.Done;
        foreach (var k in Places.OrderByDescending(p => Num((p.Value as JsonObject)?["at"]) ?? 0).Skip(MaxPlaces).Select(p => p.Key).ToList()) Places.Remove(k);
        _dirty = false;
        var all = Places.DeepClone();
        var r = await _store.UpdateAsync(o => { o["places"] = all; if (o["resume"] is JsonObject) o.Remove("resume"); });
        if (!r.Ok) _dirty = true;
        return r;
    }

    /// Someone else wrote the file: what is not saved yet stays ours, the rest is read again.
    public void Reread() { if (!_dirty) _places = null; }
}
