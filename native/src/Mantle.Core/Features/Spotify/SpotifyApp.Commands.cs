using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the card's rows and buttons do inside Spotify. Every change is read back, and an unconfirmed one says so.</summary>
public sealed partial class SpotifyApp
{
    sealed record Song(string Uri, string Uid, string Name, string Artists, string Kind, string Where, string Provider, string Image)
    {
        public JsonObject ToJson() => new()
        {
            ["uri"] = Uri, ["uid"] = Uid, ["name"] = Name, ["artists"] = Artists, ["kind"] = Kind, ["where"] = Where, ["provider"] = Provider, ["image"] = Image,
        };
        public JsonObject Ref() => new() { ["uri"] = Uri, ["uid"] = Uid };
        /// A row's own id wins: the same song can be in the queue twice.
        public bool Is(string uri, string uid) => uid != "" ? Uid == uid : Uri == uri;
    }

    sealed class QueueRead
    {
        public JsonObject? Failed;
        public JsonNode? Caps;
        public Song? Current;
        public List<Song> Queued = new(), NextUp = new();
        public double TotalQueued, TotalNextUp;
        public IEnumerable<Song> All => Queued.Concat(NextUp);
        public bool Can(string what) => !(SpotifyRules.At(Caps, what) is JsonValue v && v.GetValueKind() == JsonValueKind.False);
    }

    static string Or(string s, string other) => s == "" ? other : s;

    static Song? Row(JsonNode? x, string where)
    {
        var uri = SpotifyRules.Text(x, "uri");
        if (!SpotifyRules.IsRowUri(uri)) return null;
        var uid = SpotifyRules.Text(x, "uid");
        var kind = KindOf(uri!);
        return new Song(uri!, SpotifyRules.IsUid(uid) ? uid! : "", Or(SpotifyRules.Str(x, "name", 200), "(no title)"), SpotifyRules.Str(x, "artists", 200),
            kind is "episode" or "local" ? kind : "track", where, SpotifyRules.Str(x, "provider", 24), SpotifyRules.Str(x, "image", 300));
    }

    static List<Song> Rows(JsonNode? v, string key, int max, string where) =>
        SpotifyRules.Items(v, key, max).Select(x => Row(x, where)).OfType<Song>().ToList();

    async Task<QueueRead> ReadQueue()
    {
        var v = await Page("queue", new JsonObject { ["queuedMax"] = SpotifyRules.QueuedMax, ["nextUpMax"] = SpotifyRules.NextUpMax });
        if (!Ok(v)) return new QueueRead { Failed = v };
        return new QueueRead
        {
            Caps = SpotifyRules.At(v, "caps"), Current = Row(SpotifyRules.At(v, "current"), "current"),
            Queued = Rows(v, "queued", SpotifyRules.QueuedMax, "queued"), NextUp = Rows(v, "nextUp", SpotifyRules.NextUpMax, "next"),
            TotalQueued = SpotifyRules.Num(v, "totalQueued"), TotalNextUp = SpotifyRules.Num(v, "totalNextUp"),
        };
    }

    /// A queue that could not be read, as an answer.
    static JsonObject Unread(QueueRead q) => No(SpotifyRules.Text(q.Failed, "state") ?? "error", Reason(q.Failed));

    static JsonArray Arr(IEnumerable<JsonObject> rows) => new(rows.ToArray<JsonNode?>());

    /// Up next, with every cover, the playing song's included.
    public async Task<JsonObject> Queue()
    {
        var q = await ReadQueue();
        if (q.Failed != null) return Plain(q.Failed, "read Up next");
        var queued = q.Queued.Select(s => s.ToJson()).ToList();
        var next = q.NextUp.Select(s => s.ToJson()).ToList();
        var now = q.Current?.ToJson();
        await WithArt(queued.Concat(next).Concat(now == null ? Array.Empty<JsonObject>() : new[] { now }));
        return new JsonObject
        {
            ["ok"] = true, ["state"] = "connected", ["caps"] = Copy(q.Caps) ?? new JsonObject(), ["current"] = now, ["queued"] = Arr(queued), ["nextUp"] = Arr(next),
            ["totalQueued"] = q.TotalQueued, ["totalNextUp"] = q.TotalNextUp, ["at"] = Wall,
        };
    }

    static JsonObject? Bad(string? uri, string? uid, string what)
    {
        if (!SpotifyRules.IsRowUri(uri)) return No("error", $"That isn’t a song in Up next, so it wasn’t {what}");
        if (!string.IsNullOrEmpty(uid) && !SpotifyRules.IsUid(uid)) return No("error", $"That entry in Up next isn’t valid, so it wasn’t {what}");
        return null;
    }

    static JsonObject Did(string uri, bool verified, string? reason) => new() { ["ok"] = true, ["uri"] = uri, ["verified"] = verified, ["reason"] = verified ? null : reason };

    /// Jump to a song in Up next.
    public async Task<JsonObject> Play(string? uri, string? uid)
    {
        if (Bad(uri, uid, "played") is { } bad) return bad;
        if (_playing) return No("busy", "still jumping to the last song you picked");
        _playing = true;
        try { return await PlayNow(uri!, uid ?? ""); }
        finally { _playing = false; }
    }

    async Task<JsonObject> PlayNow(string uri, string uid)
    {
        var q = await ReadQueue();
        if (q.Failed != null) return Unread(q);
        if (q.All.FirstOrDefault(s => s.Is(uri, uid)) is not { } want) return No("moved", "that song is not in the queue any more (it changed since the list was drawn)");
        string how = "skipTo";
        string? note = null;
        var r = await Page("skipTo", new JsonObject { ["uri"] = uri, ["uid"] = uid });
        if (!Ok(r))
        {
            if (SpotifyRules.Bool(r, "transport") || SpotifyRules.Bool(r, "env")) return Plain(r, "jump to it");
            // Refused or missing: if nothing changed, skip ahead one by one (Spotify's own queue uses up the songs before it).
            var again = await ReadQueue();
            if (again.Failed != null) return Unread(again);
            if (again.Current?.Uri != q.Current?.Uri) return No("error", "Spotify couldn’t jump straight to that song, and the song changed anyway");
            var n = again.All.ToList().FindIndex(s => s.Is(uri, uid)) + 1;
            if (n == 0) return No("moved", "that song left the queue while Mantle was jumping to it");
            if (n > SpotifyRules.MaxSkip)
                return No("error", $"Spotify couldn’t jump straight to that song, and it is {n} songs away (Mantle skips ahead at most {SpotifyRules.MaxSkip})");
            for (var i = 0; i < n; i++)
            {
                var s = await Page("next");
                if (!Ok(s)) return No(SpotifyRules.Text(s, "state") ?? "error", $"Mantle stopped after skipping {i} of {n} songs: {Reason(Plain(s, "skip ahead"))}");
                if (i < n - 1) await Delay(_t.StepDelay);
            }
            how = "next";
            note = $"Spotify couldn’t jump straight to it, so Mantle skipped ahead {n} time{(n > 1 ? "s" : "")}";
        }
        await Delay(_t.VerifyDelay);
        var now = (await ReadQueue()).Current;
        var verified = now?.Uri == uri;
        Log($"play {SpotifyRules.KindWords(uri)} via {how}: {(verified ? "now playing it" : $"now playing {(now == null ? "unknown" : SpotifyRules.KindWords(now.Uri) + " (not it)")}")}");
        return With(Did(uri, verified, $"Spotify took the jump but {(now == null ? "did not say what is playing" : $"is playing “{now.Name}”")}, not “{want.Name}”"),
            ("via", how), ("note", note));
    }

    /// Put a song at the end of what the user queued.
    public async Task<JsonObject> Add(string? uri)
    {
        if (!SpotifyRules.CanAdd(uri)) return No("error", "That isn’t a Spotify song or episode, so nothing was added");
        var before = await ReadQueue();
        if (before.Failed != null) return Unread(before);
        var r = await Page("add", new JsonObject { ["uris"] = new JsonArray(uri) });
        if (!Ok(r)) return Plain(r, "add it to Up next");
        var after = await ReadQueue();
        int Count(QueueRead q) => q.Queued.Count(s => s.Uri == uri);
        var verified = after.Failed == null && (Count(after) > Count(before) || after.TotalQueued > before.TotalQueued);
        Log($"added {SpotifyRules.KindWords(uri)}{(verified ? "" : " (not seen in the queue afterwards)")}");
        return Did(uri!, verified, "Spotify accepted it, but it does not show in the queue yet");
    }

    public async Task<JsonObject> Remove(string? uri, string? uid)
    {
        if (Bad(uri, uid, "removed") is { } bad) return bad;
        var id = uid ?? "";
        var before = await ReadQueue();
        if (before.Failed != null) return Unread(before);
        if (!before.All.Any(s => s.Is(uri!, id))) return No("moved", "that song is not in the queue any more");
        if (!before.Can("remove")) return No("error", "This version of Spotify can’t remove songs from Up next from Mantle");
        var r = await Page("remove", new JsonObject { ["uri"] = uri, ["uid"] = id });
        if (!Ok(r)) return Plain(r, "remove it from Up next");
        var after = await ReadQueue();
        var verified = after.Failed == null && after.All.Count(s => s.Is(uri!, id)) < before.All.Count(s => s.Is(uri!, id));
        Log($"removed {SpotifyRules.KindWords(uri)}{(verified ? "" : " (still listed afterwards)")}");
        return Did(uri!, verified, "Spotify accepted it, but the song is still listed");
    }

    /// Move a queued song one place. <paramref name="dir"/>: up | down.
    public async Task<JsonObject> Move(string? uri, string? uid, string? dir)
    {
        if (Bad(uri, uid, "moved") is { } bad) return bad;
        if (dir is not ("up" or "down")) return No("error", "a move is \"up\" or \"down\"");
        var id = uid ?? "";
        var up = dir == "up";
        var q = await ReadQueue();
        if (q.Failed != null) return Unread(q);
        if (!q.Can("move")) return No("error", "This version of Spotify can’t reorder Up next from Mantle");
        var i = q.Queued.FindIndex(s => s.Is(uri!, id));
        if (i < 0) return No("moved", "only songs you queued can be moved, and that one is not in your queue any more");
        var j = up ? i - 1 : i + 1;
        if (j < 0 || j >= q.Queued.Count) return No("error", $"it is already {(up ? "first" : "last")} in your queue");
        var r = await Page("move", new JsonObject { ["item"] = new JsonObject { ["uri"] = uri, ["uid"] = id }, [up ? "before" : "after"] = q.Queued[j].Ref() });
        if (!Ok(r)) return Plain(r, "move it");
        var after = await ReadQueue();
        var k = after.Failed == null ? after.Queued.FindIndex(s => s.Is(uri!, id)) : -1;
        Log($"moved {SpotifyRules.KindWords(uri)} {dir}: {(k == j ? "done" : $"now at {k}")}");
        return Did(uri!, k == j, "Spotify accepted the move, but the order did not change");
    }

    // ---- search and the library
    static JsonObject? BadSearch(string q) => q.Length > 100 ? No("error", "that search is longer than 100 characters") : null;

    static JsonObject SearchFailed(JsonObject v, string q)
    {
        var r = Plain(v, "search");
        if (Code(v) == "nosearch") r["reason"] = "Search isn’t available in this version of Spotify";
        if (Code(v) == "searchshape") r["reason"] = "Spotify’s search didn’t answer. Try again in a moment";
        return With(r, ("q", q));
    }

    /// Songs and episodes to add to the queue.
    public async Task<JsonObject> Search(string? text)
    {
        var q = Clean(text);
        if (q == "") return new JsonObject { ["ok"] = true, ["items"] = new JsonArray(), ["q"] = q };
        if (BadSearch(q) is { } bad) return bad;
        var v = await Page("search", new JsonObject { ["q"] = q, ["limit"] = SpotifyRules.SearchLimit, ["fallbackHash"] = SpotifyRules.SearchHash }, _t.Search);
        if (!Ok(v)) return SearchFailed(v, q);
        var items = SpotifyRules.Items(v, "items", SpotifyRules.SearchLimit).Where(x => SpotifyRules.CanAdd(SpotifyRules.Text(x, "uri"))).Select(x =>
        {
            var uri = SpotifyRules.Text(x, "uri")!;
            return new JsonObject
            {
                ["uri"] = uri, ["name"] = Or(SpotifyRules.Str(x, "name", 200), "(no title)"), ["artists"] = SpotifyRules.Str(x, "artists", 200),
                ["kind"] = KindOf(uri), ["image"] = SpotifyRules.Str(x, "image", 300),
            };
        }).ToList();
        await WithArt(items);
        return new JsonObject { ["ok"] = true, ["items"] = Arr(items), ["q"] = q, ["via"] = SpotifyRules.Text(v, "via") };
    }

    /// Songs, artists, albums and playlists, to play.
    public async Task<JsonObject> SearchAll(string? text)
    {
        var q = Clean(text);
        if (BadSearch(q) is { } bad) return bad;
        JsonObject v = new();
        if (q != "")
        {
            v = await Page("searchall", new JsonObject { ["q"] = q, ["limit"] = SpotifyRules.SearchAllLimit, ["fallbackHash"] = SpotifyRules.SearchAllHash }, _t.Search);
            if (!Ok(v)) return SearchFailed(v, q);
        }
        List<JsonObject> Keep(string key, string kind) => SpotifyRules.Items(v, key, SpotifyRules.SearchAllLimit)
            .Where(x => SpotifyRules.Text(x, "uri") is { } u && SpotifyRules.IsContext(u) && KindOf(u) == kind)
            .Select(x => new JsonObject
            {
                ["uri"] = SpotifyRules.Text(x, "uri"), ["kind"] = kind, ["name"] = Or(SpotifyRules.Str(x, "name", 200), "(no title)"),
                ["sub"] = SpotifyRules.Str(x, "sub", 200), ["image"] = SpotifyRules.Str(x, "image", 300),
            }).ToList();
        var tracks = Keep("tracks", "track");
        var artists = Keep("artists", "artist");
        var albums = Keep("albums", "album");
        var playlists = Keep("playlists", "playlist");
        await WithArt(tracks.Concat(artists).Concat(albums).Concat(playlists));
        return new JsonObject
        {
            ["ok"] = true, ["q"] = q, ["via"] = SpotifyRules.Text(v, "via"),
            ["tracks"] = Arr(tracks), ["artists"] = Arr(artists), ["albums"] = Arr(albums), ["playlists"] = Arr(playlists),
        };
    }

    public async Task<JsonObject> Library()
    {
        var v = await Page("library", new JsonObject { ["limit"] = SpotifyRules.LibraryMax });
        if (!Ok(v)) return Plain(v, "read your library");
        var raw = SpotifyRules.Items(v, "items", SpotifyRules.LibraryMax).ToList();
        var items = raw.Where(x => SpotifyRules.IsContext(SpotifyRules.Text(x, "uri"))).Select(x =>
        {
            var uri = SpotifyRules.Text(x, "uri")!;
            return new JsonObject
            {
                ["uri"] = uri, ["kind"] = KindOf(uri), ["name"] = Or(SpotifyRules.Str(x, "name", 200), "(no name)"),
                ["owner"] = SpotifyRules.Str(x, "owner", 200), ["image"] = SpotifyRules.Str(x, "image", 300),
            };
        }).ToList();
        await WithArt(items);
        var total = SpotifyRules.Num(v, "total");
        return new JsonObject
        {
            ["ok"] = true, ["liked"] = new JsonObject { ["uri"] = SpotifyRules.LikedUri, ["name"] = "Liked Songs" }, ["items"] = Arr(items),
            ["total"] = total > 0 ? total : raw.Count, ["skipped"] = raw.Count - items.Count, ["at"] = Wall,
        };
    }

    // ---- the player
    static string TextOf(JsonNode? o, string key) => SpotifyRules.Text(o, key) ?? "";

    /// Play a song, album, artist, playlist or Liked Songs, and check that it plays.
    public async Task<JsonObject> PlayUri(string? uri)
    {
        if (uri != SpotifyRules.LikedUri && !SpotifyRules.IsContext(uri)) return No("error", "That isn’t something Spotify can play from Mantle, so nothing was played");
        if (_playing) return No("busy", "still starting the last thing you picked");
        _playing = true;
        try
        {
            var v = await Page("playctx", new JsonObject { ["uri"] = uri, ["verifyMs"] = _t.PlayVerify });
            if (!Ok(v)) return Plain(v, "play it");
            JsonNode? p = SpotifyRules.At(v, "player"), b = SpotifyRules.At(v, "before");
            string context = TextOf(p, "context"), item = TextOf(p, "item");
            var moved = p != null && (b == null || context != TextOf(b, "context") || item != TextOf(b, "item"));
            var paused = SpotifyRules.Bool(p, "paused");
            var verified = p != null && !paused && (context == uri || item == uri || (uri == SpotifyRules.LikedUri && moved));
            Log($"play {SpotifyRules.KindWords(uri)}: {(verified ? "playing it" : $"not confirmed ({(p == null ? "no state" : paused ? "paused" : $"context {(context == "" ? "none" : SpotifyRules.KindWords(context))}")})")}");
            return With(Did(uri!, verified, p == null ? "Spotify took it but did not say what is playing"
                : paused ? "Spotify took it, but it is paused" : "Spotify took it, but it is playing something else"), ("player", Copy(p)));
        }
        finally { _playing = false; }
    }

    static JsonObject Set(JsonNode? player, bool verified, string reason) =>
        new() { ["ok"] = true, ["verified"] = verified, ["player"] = Copy(player), ["reason"] = verified ? null : reason };

    public async Task<JsonObject> Shuffle(bool on)
    {
        var v = await Page("shuffle", new JsonObject { ["on"] = on, ["settleMs"] = 300 });
        if (!Ok(v)) return Plain(v, "change Shuffle");
        var p = SpotifyRules.At(v, "player");
        var verified = SpotifyRules.At(p, "shuffle") is JsonValue s && s.TryGetValue<bool>(out var is_) && is_ == on;
        Log($"shuffle {(on ? "on" : "off")}: {(verified ? "done" : "not confirmed")}");
        return Set(p, verified, $"Spotify took it, but shuffle is still {(on ? "off" : "on")}");
    }

    /// 0 off, 1 all, 2 this song.
    public async Task<JsonObject> Repeat(int? mode)
    {
        if (mode is not (0 or 1 or 2)) return No("error", "Repeat is off, all or this song, so nothing changed");
        var v = await Page("repeat", new JsonObject { ["mode"] = mode, ["settleMs"] = 300 });
        if (!Ok(v)) return Plain(v, "change Repeat");
        var p = SpotifyRules.At(v, "player");
        var verified = SpotifyRules.At(p, "repeat") is JsonValue r && r.GetValueKind() == JsonValueKind.Number && SpotifyRules.Num(p, "repeat") == mode;
        Log($"repeat {mode}: {(verified ? "done" : "not confirmed")}");
        return Set(p, verified, "Spotify took it, but its repeat did not change");
    }

    // ---- Liked Songs: clicks apply in order; one more may wait, a third is refused
    const string OnlySongs = "Only Spotify songs and episodes can be saved to Liked Songs";
    Task _likes = Task.CompletedTask;
    int _likeWaiting;

    static bool? FirstLiked(JsonNode? v) =>
        SpotifyRules.Items(v, "liked", 1).FirstOrDefault() is JsonValue b && b.TryGetValue<bool>(out var x) ? x : null;

    async Task<(bool? Liked, string? Uri, string? Reason)> LikedOf(JsonNode? player)
    {
        var uri = TextOf(player, "item");
        if (!SpotifyRules.CanAdd(uri)) return (null, SpotifyRules.IsRowUri(uri) ? uri : null, uri == "" ? null : OnlySongs);
        var v = await Page("liked", new JsonObject { ["uris"] = new JsonArray(uri), ["waitMs"] = _t.LikeWait });
        if (!Ok(v)) return (null, uri, Reason(Plain(v, "check Liked Songs")));
        return FirstLiked(v) is { } yes ? (yes, uri, null) : (null, uri, "Spotify didn’t say whether it is in Liked Songs");
    }

    static JsonObject Unliked(string state, string reason, string? uri = null) => With(No(state, reason), ("liked", null), ("uri", uri));

    /// Save a song to Liked Songs or take it out; without <paramref name="uri"/>, the one that plays.
    public Task<JsonObject> Like(bool? on, string? uri)
    {
        if (on is not { } want) return Task.FromResult(Unliked("error", "Mantle didn’t get whether to save or remove it, so nothing changed"));
        var given = string.IsNullOrEmpty(uri) ? null : uri;
        if (given != null && !SpotifyRules.CanAdd(given)) return Task.FromResult(Unliked("error", "That isn’t a Spotify song or episode, so nothing changed in Liked Songs"));
        if (_p.DryRun)
            return Task.FromResult(new JsonObject { ["ok"] = true, ["dryRun"] = true, ["liked"] = want, ["uri"] = given, ["reason"] = "dry run: Liked Songs was not changed in a test run" });
        if (_likeWaiting >= 2) return Task.FromResult(Unliked("busy", "Still saving your last change to Liked Songs", given));
        _likeWaiting++;
        var run = LikeInTurn(_likes, want, given, _epoch);
        _likes = run;
        return run;
    }

    async Task<JsonObject> LikeInTurn(Task before, bool on, string? given, int ep)
    {
        try { await before; } catch (Exception) { /* its own caller was told */ }
        try { return ep == _epoch ? await LikeNow(on, given) : Unliked("off", "The Spotify queue was turned off, so nothing changed", given); }
        finally { _likeWaiting--; }
    }

    async Task<JsonObject> LikeNow(bool on, string? given)
    {
        var uri = given;
        if (uri == null)
        {
            var st = await Page("state");
            if (!Ok(st)) return With(Plain(st, "see what is playing"), ("liked", null), ("uri", null));
            uri = TextOf(SpotifyRules.At(st, "player"), "item");
            if (uri == "") return Unliked("error", "Nothing is playing, so there is no song to save");
            if (!SpotifyRules.CanAdd(uri)) return Unliked("error", OnlySongs);
        }
        var v = await Page("like", new JsonObject { ["uri"] = uri, ["on"] = on, ["waitMs"] = _t.LikeWait, ["settleMs"] = _t.LikeSettle });
        var act = $"{(on ? "like" : "unlike")} {SpotifyRules.KindWords(uri)}";
        if (!Ok(v))
        {
            Log($"{act}: not done ({Or(Code(v), SpotifyRules.Text(v, "state") ?? "no code")})");
            return With(Code(v) == "nolike" ? No("error", "This version of Spotify doesn’t let Mantle change Liked Songs")
                : Plain(v, on ? "save it to Liked Songs" : "remove it from Liked Songs"), ("liked", null), ("uri", uri));
        }
        bool? liked = SpotifyRules.At(v, "liked") is JsonValue l && l.TryGetValue<bool>(out var x) ? x : null;
        Log($"{act}: {(liked == on ? "done" : liked == null ? "not confirmed (no re-read)" : "Spotify did not change it")}");
        if (liked == on) return new JsonObject { ["ok"] = true, ["liked"] = liked, ["uri"] = uri, ["reason"] = null };
        return With(No("error", liked == null ? "Spotify took it, but didn’t say whether it is in Liked Songs now"
            : $"Spotify took it, but the song is {(on ? "still not" : "still")} in Liked Songs"), ("liked", liked), ("uri", uri));
    }
}
