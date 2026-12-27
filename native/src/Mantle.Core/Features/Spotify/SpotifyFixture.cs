using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// The made-up Spotify of a --test run (MANTLE_TEST_SPOTIFY, JSON): every spotify.* command is answered from it, so
/// that no test reads, starts, plays or quits the machine's own. A press changes it the way Spotify would, and the
/// next read says so. The words are for the log alone; the card's come from the same code as ever.
/// <code>{ state, reason, window, player, liked, current, queued:[..], nextUp:[..], library:[..], search:[..], refuse:{verb: reason} }</code>
/// A song or list is an object as the real answers carry it, or "Name|Who"; a missing uri or uid is filled in.
/// </summary>
public sealed class SpotifyFixture
{
    public const string Env = "MANTLE_TEST_SPOTIFY";
    public const string Told = "a --test run with MANTLE_TEST_SPOTIFY: its Spotify is made up, never the machine's";

    static readonly string[] Always = { "status", "start", "restart" };

    readonly Action<string> _log;
    string _state, _reason;
    JsonObject? _current;
    readonly List<JsonObject> _queued, _next, _library, _search;
    readonly JsonObject _player, _refuse;
    JsonNode? _window;
    readonly JsonNode? _revive;
    bool _liked;
    int _made;

    SpotifyFixture(JsonObject o, Action<string> log)
    {
        _log = log;
        _state = SpotifyRules.Text(o, "state") ?? "connected";
        _reason = SpotifyRules.Text(o, "reason") ?? "";
        _window = SpotifyRules.At(o, "window")?.DeepClone() ?? new JsonObject { ["state"] = "hidden" };
        _revive = SpotifyRules.At(o, "revive")?.DeepClone();
        _liked = SpotifyRules.Bool(o, "liked");
        _refuse = SpotifyRules.At(o, "refuse")?.DeepClone() as JsonObject ?? new JsonObject();
        _current = SpotifyRules.At(o, "current") is { } c ? Item(c, "track") : null;
        _queued = Items(o, "queued", "track");
        _next = Items(o, "nextUp", "track");
        _library = Items(o, "library", "playlist");
        _search = Items(o, "search", "track");
        _player = SpotifyRules.At(o, "player")?.DeepClone() as JsonObject ?? new JsonObject();
        foreach (var (key, value) in new (string, JsonNode?)[] { ("shuffle", false), ("repeat", 0), ("canShuffle", true), ("canRepeat", true) })
            if (!_player.ContainsKey(key)) _player[key] = value;
    }

    /// <summary>The made-up Spotify of <paramref name="json"/>. JSON that cannot be read is a Spotify that cannot be reached: never the real one.</summary>
    public static SpotifyFixture Of(string json, Action<string> log)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonObject o) return new SpotifyFixture(o, log);
            return Broken("it is not an object", log);
        }
        catch (JsonException e) { return Broken(PlatformWords.Why(e), log); }
    }
    static SpotifyFixture Broken(string why, Action<string> log)
    {
        log($"{Env} is not JSON ({why}), so its Spotify cannot be reached");
        return new SpotifyFixture(new JsonObject { ["state"] = "error", ["reason"] = $"{Env} is not JSON" }, log);
    }

    List<JsonObject> Items(JsonObject o, string key, string kind) =>
        SpotifyRules.At(o, key) is JsonArray a ? a.Where(n => n != null).Select(n => Item(n!, kind)).ToList() : new List<JsonObject>();

    JsonObject Item(JsonNode n, string kind)
    {
        var it = n.DeepClone() as JsonObject;
        if (it == null)
        {
            var parts = n.ToString().Split('|');
            it = new JsonObject { ["name"] = parts[0], ["artists"] = parts.Length > 1 ? parts[1] : "" };
        }
        it["kind"] = SpotifyRules.Text(it, "kind") ?? kind;
        _made++;
        var id = _made.ToString("D22", CultureInfo.InvariantCulture);
        if (!it.ContainsKey("uri")) it["uri"] = $"spotify:{SpotifyRules.Text(it, "kind")}:{id}";
        if (!it.ContainsKey("uid")) it["uid"] = "u" + _made.ToString(CultureInfo.InvariantCulture);
        if (!it.ContainsKey("sub")) it["sub"] = SpotifyRules.Text(it, "artists") ?? "";
        return it;
    }

    /// <summary>What spotify.status answers and pushes.</summary>
    public JsonObject View(bool reviveOn, bool closeOn)
    {
        var rv = _revive?.DeepClone() as JsonObject ?? new JsonObject { ["state"] = "idle", ["text"] = "", ["plan"] = "" };
        (rv["on"], rv["closeOn"]) = (reviveOn, closeOn);
        return new() { ["ok"] = _state == "connected", ["state"] = _state, ["reason"] = _reason, ["window"] = _window?.DeepClone(), ["revive"] = rv };
    }

    /// <summary>Answers one command. <paramref name="changed"/>: the status is not what it was, so it is pushed.</summary>
    public JsonObject Answer(string verb, JsonObject a, out bool changed)
    {
        changed = false;
        if (SpotifyRules.Text(_refuse, verb) is { } no) { _log($"made-up Spotify: {verb} refused: {no}"); return No("error", no); }
        if (_state != "connected" && !Always.Contains(verb)) return No(_state, _reason);
        string uri = SpotifyRules.Text(a, "uri") ?? "", uid = SpotifyRules.Text(a, "uid") ?? "";
        switch (verb)
        {
            case "queue":
                return new()
                {
                    ["ok"] = true, ["state"] = "connected", ["caps"] = new JsonObject { ["move"] = true, ["remove"] = true }, ["current"] = _current?.DeepClone(),
                    ["queued"] = Arr(_queued), ["nextUp"] = Arr(_next), ["totalQueued"] = _queued.Count, ["totalNextUp"] = _next.Count,
                };
            case "info":
                return new()
                {
                    ["ok"] = true, ["state"] = "connected", ["window"] = _window?.DeepClone(), ["running"] = true, ["visible"] = SpotifyRules.Text(_window, "state") == "shown",
                    ["memory"] = new JsonObject { ["n"] = 6, ["wsMB"] = 240 }, ["player"] = Player(), ["liked"] = _liked,
                    ["likedUri"] = SpotifyRules.Text(_current, "uri") ?? "",
                };
            case "library":
                return new()
                {
                    ["ok"] = true, ["state"] = "connected", ["liked"] = new JsonObject { ["uri"] = "spotify:collection:tracks", ["name"] = "Liked Songs" },
                    ["items"] = Arr(_library), ["total"] = _library.Count, ["skipped"] = 0,
                };
            case "searchAll" or "search":
                var q = SpotifyRules.Text(a, "q") ?? "";
                _log($"made-up Spotify: searched ({q.Length} letters)");
                return new() { ["ok"] = true, ["state"] = "connected", ["q"] = q, ["tracks"] = Kind("track"), ["artists"] = Kind("artist"), ["albums"] = Kind("album"), ["playlists"] = Kind("playlist") };
            case "play": return Play(uri, uid);
            case "playUri":
                if (_search.Concat(_library).FirstOrDefault(i => SpotifyRules.Text(i, "uri") == uri) is { } hit && SpotifyRules.Text(hit, "kind") == "track") _current = Copy(hit);
                else { _player["context"] = uri; _current ??= Item(JsonValue.Create("First of the list|Made up")!, "track"); }
                return Did(verb, uri, ("player", Player()));
            case "add":
                if (_search.FirstOrDefault(i => SpotifyRules.Text(i, "uri") == uri) is not { } add) return No("error", "that song is not one Mantle can add");
                var one = Copy(add);
                one["uid"] = "added" + (++_made).ToString(CultureInfo.InvariantCulture);
                _queued.Add(one);
                return Did(verb, uri);
            case "remove":
                return _queued.RemoveAll(i => Is(i, uri, uid)) + _next.RemoveAll(i => Is(i, uri, uid)) == 0 ? Left() : Did(verb, uri);
            case "move":
                var at = _queued.FindIndex(i => Is(i, uri, uid));
                var to = at + (SpotifyRules.Text(a, "dir") == "up" ? -1 : 1);
                if (at < 0 || to < 0 || to >= _queued.Count) return Left();
                (_queued[at], _queued[to]) = (_queued[to], _queued[at]);
                return Did(verb, uri);
            case "shuffle":
                _player["shuffle"] = SpotifyRules.Bool(a, "on");
                return Did(verb + (SpotifyRules.Bool(a, "on") ? " on" : " off"), "", ("player", Player()));
            case "repeat":
                _player["repeat"] = (int)SpotifyRules.Num(a, "mode");
                return Did($"{verb} {(int)SpotifyRules.Num(a, "mode")}", "", ("player", Player()));
            case "like":
                _liked = SpotifyRules.Bool(a, "on");
                return Did(verb + (_liked ? " on" : " off"), uri, ("liked", _liked));
            case "openWindow" or "hideWindow":
                _window = new JsonObject { ["state"] = verb == "openWindow" ? "shown" : "hidden" };
                changed = true;
                return Did(verb, "", ("window", _window.DeepClone()));
            case "start" or "restart":
                (_state, _reason) = ("connected", "");
                changed = true;
                return Did(verb, "", ("state", "connected"));
            case "quit":
                (_state, _reason, _current) = ("notrunning", "", null);
                changed = true;
                return Did(verb, "", ("state", "notrunning"));
            default: return No("error", $"the made-up Spotify has no answer for {verb}");
        }
    }

    JsonObject Play(string uri, string uid)
    {
        var all = _queued.Concat(_next).ToList();
        var at = all.FindIndex(i => Is(i, uri, uid));
        if (at < 0) return Left();
        _current = Copy(all[at]);
        // The songs before it are skipped, as in Spotify.
        foreach (var gone in all.Take(at + 1)) if (!_queued.Remove(gone)) _next.Remove(gone);
        return Did("play", uri);
    }

    JsonObject Player()
    {
        var p = Copy(_player);
        if (!p.ContainsKey("hasItem")) p["hasItem"] = _current != null;
        if (!p.ContainsKey("item")) p["item"] = SpotifyRules.Text(_current, "uri") ?? "";
        return p;
    }

    JsonObject Did(string what, string uri, params (string Key, JsonNode? Value)[] more)
    {
        _log($"made-up Spotify: {what}{(uri == "" ? "" : " " + uri)}");
        var o = new JsonObject { ["ok"] = true, ["verified"] = true, ["uri"] = uri, ["reason"] = "" };
        foreach (var (key, value) in more) o[key] = value;
        return o;
    }

    static JsonObject No(string state, string reason) => new() { ["ok"] = false, ["state"] = state, ["reason"] = reason };
    static JsonObject Left() => No("moved", "that song is not in the queue any more (it changed since the list was drawn)");
    static bool Is(JsonObject i, string uri, string uid) => SpotifyRules.Text(i, "uri") == uri && (uid == "" || SpotifyRules.Text(i, "uid") == uid);
    static JsonObject Copy(JsonObject o) => (JsonObject)o.DeepClone();
    static JsonArray Arr(IEnumerable<JsonObject> items)
    {
        var a = new JsonArray();
        foreach (var i in items) a.Add((JsonNode?)i.DeepClone());
        return a;
    }
    JsonArray Kind(string kind) => Arr(_search.Where(i => SpotifyRules.Text(i, "kind") == kind));
}
