using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the card says about Spotify's own window. Act/Verb: the link beside it.</summary>
public sealed record SpotLook(string Key, string Hint, string Line, string Bad, string Act, string Verb, bool Mem);

/// <summary>One thing to press. <see cref="Id"/> goes back to <see cref="SpotifyCard.Do"/>.</summary>
public sealed record SpotAct(string Id, string Text, string Tip = "", bool Enabled = true, bool On = false, bool Armed = false, bool Busy = false);

/// <summary>A designed state in the list's place: one line in ink, one quiet line, one action.</summary>
public sealed record SpotBlock(string Head, string Line, string Raw = "", string Icon = "", bool Bad = false, bool Dim = false, SpotAct? Act = null, bool Primary = false);

/// <summary>One song, album, artist or playlist. Mode: queued, next, lib, search.</summary>
public sealed record SpotRow(string Key, string Mode, string Uri, string Uid, string Name, string Sub, string Kind, string Tip)
{
    public string Image { get; init; } = "";
    public string PicTip { get; init; } = "";
    public bool Liked { get; init; }
    public bool Current { get; init; }
    public bool Busy { get; init; }
    public IReadOnlyList<SpotAct> Tools { get; init; } = Array.Empty<SpotAct>();
    public bool Round => Kind == "artist";
    /// What a screen reader is told: "Play name · who".
    public string Say => "Play " + Full;
    public string Full => Name + (Sub != "" ? " · " + Sub : "");
}

/// <summary>One part of the list, top to bottom. Exactly one of the four is set, or none for a waiting row.</summary>
public sealed record SpotItem(string Section = "", string Fine = "", SpotRow? Row = null, SpotBlock? Block = null)
{
    public bool Waiting => Section == "" && Fine == "" && Row == null && Block == null;
}

/// <summary>
/// The words and rows of the Spotify part of the media card. Electron: ui/bar/spotify.js. Pure: the state
/// lives in <see cref="SpotifyCard"/>, and the surface only draws.
/// </summary>
public static class SpotifyCardView
{
    public const string PlayLiked = "Play Liked Songs", SearchHint = "Search songs, artists, albums…", SearchName = "Search Spotify: click a result to play it";
    public const string ClearTip = "Clear the search (Esc)";
    public const string Folded = "The source list is hidden while this is open.";
    public const string FoldedTip = "The card has room for this list or the source switcher, not both: close Spotify’s section to switch source";
    public const string GameBack = "Restart Spotify after games", ForVideos = "Pause Spotify for videos";
    public const string GameBackTip = "If Spotify closes while a game runs, Mantle starts it again in the background after the game, not playing.";
    const string NoReason = "Spotify gave no reason", Again = "Try again";

    // ---- small reads
    internal static bool? Flag(JsonNode? o, string key) =>
        SpotifyRules.At(o, key) is JsonValue v ? v.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
    internal static double? Number(JsonNode? o, string key) =>
        SpotifyRules.At(o, key) is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? SpotifyRules.Num(o, key) : null;
    internal static string Say(JsonNode? o, string key) => SpotifyRules.Text(o, key) ?? "";
    internal static List<JsonNode?> Rows(JsonNode? o, string key) => SpotifyRules.Items(o, key, 200).Where(x => x is JsonObject).ToList();

    // ---- a reason in plain words; the raw one stays in the tooltip
    const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly (Regex When, string? Words)[] PlainWords =
    {
        (new Regex(@"unknown (command|verb)|no such command|not a (known )?command|no handler", Rx), "This Mantle can’t do that yet: it needs an update"),
        (new Regex(@"page threw|TypeError|ReferenceError|is not a function|Cannot read propert", Rx), "Spotify ran into a problem. Try again in a moment"),
        (new Regex(@"gave no answer|did not answer|didn’t answer|timed? ?out|hung\b|no answer", Rx), "Spotify didn’t answer in time. Try again in a moment"),
        (new Regex(@"ECONN[A-Z]*|EPIPE|socket|websocket|connection (was )?(closed|reset|refused|lost)", Rx), "Mantle lost its connection to Spotify. Try again in a moment"),
        (new Regex(@"skipTo failed", Rx), "Spotify couldn’t jump to that song"),
        (new Regex(@"has no \w+\(\)|LibraryAPI|PlayerAPI|functions were not found|queue functions", Rx), "This version of Spotify doesn’t allow that from Mantle"),
        (new Regex(@"\bdebugging port\b|127\.0\.0\.1:\d+|--remote-debugging", Rx), null),
    };
    static readonly Regex PortAddr = new(@"\s*\(?127\.0\.0\.1:\d+\)?", RegexOptions.CultureInvariant), LocalPort = new(@"(its |the |a )?(local )?debugging port", Rx),
        PortFlag = new(@"\s*--remote-debugging[\w=-]*", RegexOptions.CultureInvariant), CodeInParens = new(@"\s*\((E[A-Z]{3,}|0x[0-9a-f]{6,})[^)]*\)", Rx),
        Code = new(@"\b(E[A-Z]{4,}|0x[0-9a-fA-F]{6,})\b:?\s*", RegexOptions.CultureInvariant), PidWord = new(@"\bpid \d+\b", Rx), Spaces = new(@"\s+", RegexOptions.CultureInvariant);
    static readonly Regex Silence = new(@"gave no answer|did not answer|didn’t answer|timed? ?out|hung\b|no answer", Rx),
        Crash = new(@"page threw|TypeError|ReferenceError|is not a function|Cannot read propert", Rx), Picture = new(@"^data:image/[a-z0-9.+-]+;base64,", Rx);

    public static string Cap(string? t) => string.IsNullOrEmpty(t) ? "" : char.ToUpperInvariant(t[0]) + t[1..];

    public static string Plain(string? reason, string fallback = NoReason)
    {
        var t = (reason ?? "").Trim();
        if (t is "" or "undefined" or "null") return fallback;
        foreach (var (when, words) in PlainWords)
        {
            if (!when.IsMatch(t)) continue;
            if (words != null) return words;
            t = PortFlag.Replace(LocalPort.Replace(PortAddr.Replace(t, ""), "Mantle’s connection"), "");
        }
        t = Spaces.Replace(PidWord.Replace(Code.Replace(CodeInParens.Replace(t, ""), ""), "its process"), " ").Trim();
        return t == "" ? fallback : Cap(t);
    }
    /// The auto-pause switch talks to Mantle, never to Spotify: a silence there is Mantle's.
    public static string PlainOwn(string? reason) =>
        Silence.IsMatch(reason ?? "") ? "Mantle didn’t answer in time. Try again in a moment"
        : Crash.IsMatch(reason ?? "") ? "Mantle ran into a problem. Try again in a moment" : Plain(reason, "Mantle gave no reason");

    public static string MbText(double? mb) =>
        mb is not { } v ? "" : v >= 1000 ? (v / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " GB" : v.ToString("0", CultureInfo.InvariantCulture) + " MB";
    public static string Ago(double at, double now)
    {
        var s = Math.Max(0, (now - at) / 1000);
        return s < 60 ? "just now" : s < 3600 ? N(Math.Round(s / 60)) + " min ago" : N(Math.Round(s / 3600)) + " h ago";
    }
    static string N(double n) => n.ToString("0", CultureInfo.InvariantCulture);

    // ---- which session the card shows
    /// The session drawn while Spotify runs with nothing loaded: Windows lists no session for it then.
    public static JsonObject Idle() => new()
    {
        ["aumid"] = "Spotify.exe", ["app"] = new JsonObject { ["name"] = "Spotify" }, ["title"] = "", ["artist"] = "", ["status"] = "ready", ["playing"] = false, ["idle"] = true,
    };
    public static bool IsIdle(JsonObject? s) => SpotifyRules.Bool(s, "idle");
    public const string IdleTitle = "Nothing is playing", IdleArtist = "Spotify is ready", IdleTip = "Spotify is ready, nothing is playing\nClick to play something";
    /// Windows' own session wins; else the idle one while Spotify answers, or while its open card would vanish under the pointer.
    public static JsonObject? Session(JsonObject? shown, bool live, bool held) => shown ?? (live || held ? Idle() : null);

    public static bool IsSpotify(JsonObject? s) =>
        s != null && (Say(s, "aumid") + "\n" + Say(SpotifyRules.At(s, "app"), "name")).Contains("spotify", StringComparison.OrdinalIgnoreCase);

    /// Spotify's own cover, when Windows gave none and it is the same song (its queue can be one song behind).
    public static string? Cover(JsonObject? s, JsonNode? queue)
    {
        var cur = SpotifyRules.At(queue, "current");
        if (!IsSpotify(s) || PictureOf(cur) is not { Length: > 0 } pic) return null;
        return string.Equals(Say(s, "title").Trim(), Say(cur, "name").Trim(), StringComparison.OrdinalIgnoreCase) && Say(cur, "name").Trim() != "" ? pic : null;
    }
    /// Only a picture carried in the answer is ever loaded, never an address.
    internal static string PictureOf(JsonNode? it) => Say(it, "image") is var s && Picture.IsMatch(s) ? s : "";

    // ---- Spotify's window
    public static SpotLook Look(JsonNode? w, bool? visible, double now)
    {
        var st = Say(w, "state");
        var byRead = visible switch { false => "Running hidden", true => "Window open", _ => "Running" };
        var (act, verb) = visible == true ? ("Hide window", "hideWindow") : ("Open Spotify", "openWindow");
        switch (st)
        {
            case "hiding":
                var at = Number(w, "retryAt");
                var n = SpotifyRules.Bool(w, "trying") || at is not > 0 ? 0 : Math.Max(1, Math.Ceiling((at.Value - now) / 1000));
                var why = Say(w, "retryWhy") is { Length: > 0 } y ? y : "Spotify is slow to answer";
                return new("hiding", "Hiding…", $"Hiding Spotify’s window… ({why}; {(n > 0 ? "trying again in " + N(n) + " s" : "trying again now")})", "", "Hide now", "hideWindow", false);
            case "hidden": return new("hidden", "Hidden", "Running hidden", "", "Open Spotify", "openWindow", true);
            case "shown": return new("shown", "", "Window open", "", "Hide window", "hideWindow", true);
            case "failed" when SpotifyRules.Bool(w, "takeOverFailed"): return new("unwatched", "Not watched", byRead, Say(w, "reason"), act, verb, true);
            case "failed":
                if (SpotifyRules.Bool(w, "own")) (act, verb) = ("Hide now", "hideWindow");
                return new("failed", "Not hidden", visible == true ? "Window open" : "Running", Say(w, "reason") is { Length: > 0 } r ? r : "Spotify’s window could not be hidden", act, verb, true);
            default: return new("none", "", byRead, "", act, verb, true);
        }
    }

    // ---- the head's word
    public static (string Text, bool Bad) Hint(string state, int queued, SpotLook? look)
    {
        if (state == "connected")
        {
            if (look is { Key: "failed" or "hiding" }) return (look.Hint, look.Key == "failed");
            return (queued > 0 ? queued + " in queue" : "", false);
        }
        var t = state switch
        {
            "checking" => "", "notrunning" => "Not running", "noport" => "Needs a restart", "starting" => "Starting…", "loading" => "Loading…",
            "noinstall" => "Not installed", "off" or "missing" => "Off", _ => "Can’t connect",
        };
        return (t, state is not ("checking" or "starting" or "loading"));
    }

    // ---- not connected: what is wrong, and the one thing that fixes it
    public static SpotBlock App(JsonObject? st, bool restartArmed)
    {
        var s = Say(st, "state");
        var reason = Say(st, "reason");
        var again = new SpotAct("again", Again);
        switch (s)
        {
            case "" or "checking": return new("Checking Spotify…", "", Dim: true);
            case "starting": return new(reason.Contains("clos", StringComparison.OrdinalIgnoreCase) ? "Restarting Spotify…" : "Starting Spotify…", "This can take up to 30 seconds.", Dim: true);
            case "loading": return new("Spotify is still loading", "It works from here once it has loaded.", reason, Act: again);
            case "notrunning":
                var rv = Revive(st);
                var now = rv != null && Say(rv, "state") == "waiting" && SpotifyRules.Bool(rv, "on");
                return new(rv != null ? Plain(Say(rv, "text")) : "Spotify isn’t running",
                    rv != null && Say(rv, "plan") is { Length: > 0 } plan ? Plain(plan) : "It starts in the background, with no window: play and search right here.",
                    Icon: "note", Bad: rv != null, Act: new("start", now ? "Start it now" : "Start Spotify"), Primary: true);
            case "noport":
                return new("Spotify was opened outside Mantle", restartArmed ? "Restarting stops the music; press play again after." : "To play and search from here, Mantle has to restart it.",
                    reason, "note", Act: new("restart", restartArmed ? "Click again to restart" : "Restart Spotify", Armed: restartArmed), Primary: true);
            case "portbusy": return new("Another app is using Spotify’s connection", "Close the other app that uses it, then try again.", reason, "warn", true, Act: again);
            case "internals": return new("Spotify updated, and Mantle can’t read it yet", "Play from the Spotify app until Mantle is updated.", reason, "warn", true, Act: again);
            case "noinstall":
                return new("Spotify isn’t installed", "Install the Spotify app from spotify.com (the Microsoft Store version can’t be played from here), then try again.", reason, "warn", true, Act: again);
            case "off": return new("Spotify controls are off", "Turn them on in Mantle’s tray menu.", reason, "off");
            case "missing": return new("Spotify controls aren’t available", Plain(reason), reason, "off");
            default: return new("Mantle can’t reach Spotify", Plain(reason, "Something went wrong, with no reason given."), reason, "warn", true, Act: again);
        }
    }
    static JsonNode? Revive(JsonNode? st) => SpotifyRules.At(st, "revive") is { } rv && Say(rv, "state") is not ("" or "idle") && Say(rv, "text") != "" ? rv : null;

    // ---- the player's row
    static readonly string[] Repeats = { "Repeat: off", "Repeat: all", "Repeat: this song" };
    public static string Repeat(int mode) => Repeats[Math.Clamp(mode, 0, 2)];
    internal static int RepeatOf(JsonNode? player) => (int)SpotifyRules.Num(player, "repeat") % 3;

    /// Why the player's buttons cannot work yet, or "".
    static string NotYet(JsonNode? info, string infoErr, bool loading, JsonNode? player) =>
        info == null ? (loading || infoErr == "" ? "Reading Spotify…" : Plain(infoErr)) : player == null ? Plain(Say(info, "playerReason"), "Spotify’s player has not answered yet") : "";

    /// Heart (null while Spotify has not said whether this song is liked: never a dead heart), shuffle, repeat.
    public static (SpotAct? Heart, SpotAct Shuffle, SpotAct Repeat) Player(JsonNode? info, string infoErr, bool loading, bool? liked, string busy)
    {
        var p = SpotifyRules.At(info, "player");
        var not = NotYet(info, infoErr, loading, p);
        SpotAct? heart = null;
        if (liked is { } l)
        {
            var item = Say(p, "item");
            var has = p != null && Flag(p, "hasItem") != false && (item != "" || Flag(p, "hasItem") == true);
            var local = item.StartsWith("spotify:local:", StringComparison.Ordinal);
            heart = new("like", "Liked Songs", not != "" ? "Liked Songs: " + not : !has ? "Nothing is playing to save" : local ? "Local files can’t be saved to Liked Songs"
                : l ? "Remove from Liked Songs" : "Save to Liked Songs", not == "" && has && !local, l, Busy: busy == "like");
        }
        bool noSh = Flag(p, "canShuffle") == false, noRp = Flag(p, "canRepeat") == false, sh = SpotifyRules.Bool(p, "shuffle");
        var rp = RepeatOf(p);
        return (heart,
            new("shuffle", "Shuffle", not != "" ? "Shuffle: " + not : noSh ? "Shuffle isn’t allowed for what’s playing" : sh ? "Turn shuffle off" : "Turn shuffle on", not == "" && !noSh, sh, Busy: busy == "shuffle"),
            new("repeat", "Repeat", not != "" ? "Repeat: " + not : noRp ? "Repeat isn’t allowed for what’s playing" : $"{Repeat(rp)} (click: {Repeat((rp + 1) % 3)[8..]})", not == "" && !noRp, rp > 0, Busy: busy == "repeat"));
    }

    // ---- the lists
    static readonly SpotAct Up = new("up", "Move up", "Move up (Alt+Up)"), Down = new("down", "Move down", "Move down (Alt+Down)"),
        Remove = new("remove", "Remove", "Remove from queue (Delete)"), Add = new("add", "Add to queue", "Add to queue (Shift+Enter)"), Added = new("add", "Added", "Added to the queue", false, true);

    static IEnumerable<SpotItem> Skeleton(int n) => Enumerable.Range(0, n).Select(_ => new SpotItem());
    static SpotItem Failed(string head, string? reason, string act) => new(Block: new(head, Plain(reason), reason ?? "", "warn", true, Act: new(act, Again)));
    static string PicTip(JsonNode? it) => PictureOf(it) == "" && Say(it, "imageReason") is { Length: > 0 } w ? "No picture: " + Plain(w) : "";

    static SpotRow QueueRow(JsonNode? it, int at, string mode, int n, JsonNode? caps, string busy)
    {
        string uri = Say(it, "uri"), uid = Say(it, "uid"), name = Say(it, "name"), kind = Say(it, "kind");
        var sub = Say(it, "artists") is { Length: > 0 } a ? a : kind == "episode" ? "Podcast episode" : kind == "local" ? "Local file" : "";
        var tools = new List<SpotAct>();
        if (mode == "queued" && Flag(caps, "move") != false) { tools.Add(Up with { Enabled = at > 0 }); tools.Add(Down with { Enabled = at < n - 1 }); }
        if (Flag(caps, "remove") != false) tools.Add(Remove);
        var row = new SpotRow(mode + ":" + uid + uri, mode, uri, uid, name, sub, kind, "") { Image = PictureOf(it), PicTip = PicTip(it), Busy = busy != "" && busy[(busy.IndexOf(':') + 1)..] == uid + uri, Tools = tools };
        return row with { Tip = "Play " + row.Full + (at > 0 ? $" now (the {(at == 1 ? "song" : at + " songs")} before it are skipped)" : " now") };
    }

    /// Up next. <paramref name="idle"/>: nothing is loaded in Spotify.
    public static List<SpotItem> Queue(JsonNode? q, string? err, bool idle, string busy)
    {
        var l = new List<SpotItem>();
        if (err != null) { l.Add(Failed("Up next didn’t load", err, "again:queue")); return l; }
        if (q == null) { l.AddRange(Skeleton(4)); return l; }
        List<JsonNode?> queued = Rows(q, "queued"), next = Rows(q, "nextUp");
        if (queued.Count + next.Count == 0)
        {
            l.Add(new(Block: new(idle ? "Nothing is playing" : "Nothing is queued after this song", idle ? "Pick something from Library, or search below." : "Search below and press + to add a song.", Icon: "queue", Dim: true)));
            return l;
        }
        var caps = SpotifyRules.At(q, "caps");
        var at = 0;
        if (queued.Count > 0)
        {
            l.Add(new("Next in queue"));
            foreach (var it in queued) l.Add(new(Row: QueueRow(it, at++, "queued", queued.Count, caps, busy)));
            var more = SpotifyRules.Num(q, "totalQueued") - queued.Count;
            if (more > 0) l.Add(new(Fine: $"+{N(more)} more in the queue in Spotify"));
        }
        if (next.Count > 0)
        {
            l.Add(new("Coming up"));
            foreach (var it in next) l.Add(new(Row: QueueRow(it, at++, "next", next.Count, caps, busy)));
        }
        return l;
    }

    static readonly Dictionary<string, string> Kinds = new(StringComparer.Ordinal)
        { ["track"] = "Song", ["episode"] = "Episode", ["album"] = "Album", ["artist"] = "Artist", ["playlist"] = "Playlist", ["show"] = "Podcast" };
    static string SubLine(JsonNode? it)
    {
        var who = Say(it, "sub") is { Length: > 0 } s ? s : Say(it, "owner");
        var kind = Say(it, "kind");
        return kind == "track" ? who : (Kinds.TryGetValue(kind, out var k) ? k : "Spotify") + (who != "" && kind != "artist" ? " · " + who : "");
    }
    static SpotRow PickRow(JsonNode? it, string mode, string sub, bool liked, string context, string busy, IReadOnlySet<string> added)
    {
        string uri = Say(it, "uri"), kind = liked ? "collection" : Say(it, "kind");
        var cur = mode == "lib" && context != "" && context == uri;
        var row = new SpotRow(mode + ":" + uri, mode, uri, "", Say(it, "name"), sub, kind, "")
        {
            Image = PictureOf(it), PicTip = PicTip(it), Liked = liked, Current = cur, Busy = busy == "ctx:" + uri,
            Tools = kind == "track" ? new[] { added.Contains(uri) ? Added : Add } : Array.Empty<SpotAct>(),
        };
        return row with { Tip = (cur ? "Playing now: " : "Play ") + row.Full };
    }

    public static List<SpotItem> Library(JsonNode? lib, string? err, string context, string busy, IReadOnlySet<string> added)
    {
        var l = new List<SpotItem>();
        if (err != null) { l.Add(Failed("Your library didn’t load", err, "again:lib")); return l; }
        if (lib == null) { l.AddRange(Skeleton(4)); return l; }
        l.Add(new(Row: PickRow(SpotifyRules.At(lib, "liked"), "lib", "Playlist · your saved songs", true, context, busy, added)));
        var items = Rows(lib, "items");
        foreach (var it in items) l.Add(new(Row: PickRow(it, "lib", SubLine(it), false, context, busy, added)));
        if (items.Count == 0) l.Add(new(Fine: "No playlists, artists or albums saved yet."));
        var skipped = SpotifyRules.Num(lib, "skipped");
        if (skipped > 0) l.Add(new(Fine: $"{N(skipped)} folder{(skipped > 1 ? "s or items" : " or item")} that can’t be played from here {(skipped > 1 ? "are" : "is")} not listed"));
        return l;
    }

    /// <summary>What a key does on a row of the list: its tool, a walk to another row, or back to the search box. Not
    /// handled: the row's own button gets the key.</summary>
    public readonly record struct SpotKey(bool Handled, string Tool = "", int To = -1, bool Box = false);

    /// <summary>The list's keys. <paramref name="key"/>: Up, Down, Home, End, Delete, Back or Enter.</summary>
    public static SpotKey ListKey(string key, bool alt, bool shift, SpotRow row, int at, int count, bool typed)
    {
        SpotKey Does(string tool, bool always)
        {
            var t = row.Tools.FirstOrDefault(t => t.Id == tool);
            return t == null ? new(always) : new(true, t.Enabled ? tool : "");
        }
        return key switch
        {
            "Up" when alt => Does("up", true),
            "Down" when alt => Does("down", true),
            "Delete" or "Back" => Does("remove", false),
            "Enter" when shift => Does("add", false),
            "Up" when at == 0 => new(true, Box: typed),
            "Up" => new(true, To: at - 1),
            "Down" => new(true, To: at + 1 < count ? at + 1 : -1),
            "Home" => new(true, To: 0),
            "End" => new(true, To: count - 1),
            _ => default,
        };
    }

    /// <summary>The row that has the focus after a repaint: the same one, or the one that took a removed one's place.</summary>
    public static int FocusAfter(IReadOnlyList<string> keys, string key, int at)
    {
        if (at < 0 || keys.Count == 0) return -1;
        for (var i = 0; i < keys.Count; i++) if (keys[i] == key) return i;
        return Math.Min(at, keys.Count - 1);
    }

    static readonly (string Key, string Head)[] Groups = { ("tracks", "Songs"), ("artists", "Artists"), ("albums", "Albums"), ("playlists", "Playlists") };
    public static List<SpotItem> Results(JsonNode? r, string? err, string query, string busy, IReadOnlySet<string> added)
    {
        var l = new List<SpotItem>();
        if (err != null) { l.Add(Failed("Search didn’t work", err, "again:search")); return l; }
        if (r == null) { l.AddRange(Skeleton(3)); return l; }
        foreach (var (key, head) in Groups)
        {
            var got = Rows(r, key);
            if (got.Count == 0) continue;
            l.Add(new(head));
            foreach (var it in got) l.Add(new(Row: PickRow(it, "search", SubLine(it), false, "", busy, added)));
        }
        if (l.Count == 0) l.Add(new(Block: new($"No results for “{query}”", "Check the spelling, or try fewer words.", Icon: "search", Dim: true)));
        return l;
    }

    /// What decides a redraw of the list: the same text means the same pixels, so an 8 s read never moves the focus.
    public static string Sig(IEnumerable<SpotItem> items) => string.Join('\u0002', items.Select(i => string.Join('\u0001', i.Section, i.Fine, i.Block?.ToString(),
        i.Row is { } r ? RowSig(r) + '\u0001' + r.Tip : "")));

    /// Everything a row is drawn from but its Tip: that one tells the row's place ("the 3 songs before it are
    /// skipped"), so it changes for every row at a track change, and a row that only moved is not drawn again.
    public static string RowSig(SpotRow r) => string.Join('\u0001', r.Key, r.Name, r.Sub, r.Kind, r.Liked, r.PicTip, r.Current, r.Busy, PicSig(r.Image),
        string.Join('\u0003', r.Tools.Select(t => string.Join('\u0004', t.Id, t.Text, t.Tip, t.Enabled, t.On, t.Busy))));
    /// A picture can be a whole data: address: its length and its end tell it apart.
    public static string PicSig(string image) => image.Length.ToString(CultureInfo.InvariantCulture) + ":" + (image.Length > 32 ? image[^32..] : image);

    /// For each wanted signature the drawn row that serves it, or -1. Each drawn row serves once, the first free one in order.
    public static int[] Keep(IReadOnlyList<string> drawn, IReadOnlyList<string> wanted)
    {
        var free = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (var i = 0; i < drawn.Count; i++)
        {
            if (!free.TryGetValue(drawn[i], out var at)) free[drawn[i]] = at = new Queue<int>();
            at.Enqueue(i);
        }
        return wanted.Select(w => free.TryGetValue(w, out var at) && at.Count > 0 ? at.Dequeue() : -1).ToArray();
    }

    // ---- More: the window line, its memory, and the game rules
    /// The memory watch, from the push or from info, whichever read is newer (a tie goes to the push: it carries a stop).
    public static JsonNode? Watch(JsonNode? status, JsonNode? info)
    {
        var s = SpotifyRules.At(SpotifyRules.At(status, "window"), "watch");
        var i = SpotifyRules.At(SpotifyRules.At(info, "window"), "watch");
        return s != null && i != null ? (SpotifyRules.Num(i, "at") > SpotifyRules.Num(s, "at") ? i : s) : s ?? i;
    }
    public static string MoreProblem(JsonNode? status, JsonNode? info, string infoErr)
    {
        if (Say(status, "state") != "connected") return "";
        var wv = Watch(status, info);
        var last = SpotifyRules.At(wv, "lastTrim");
        var bad = Say(wv, "state") switch
        {
            "unavailable" => Say(wv, "reason"),
            "watching" => Say(wv, "error") is { Length: > 0 } e ? e : last != null && !SpotifyRules.Bool(last, "ok") ? Say(last, "text") : "",
            _ => "",
        };
        return bad != "" ? bad : infoErr != "" ? infoErr : Say(info, "memoryReason");
    }
    /// "Running hidden · 240 MB · trimmed 3 min ago", and all of it in the tooltip.
    public static (string Text, string Tip) MoreLine(JsonNode? status, JsonNode? win, JsonNode? info, string infoErr, bool loading, SpotLook look, double now)
    {
        var wv = Watch(status, info);
        var watching = Say(wv, "state") == "watching";
        var last = SpotifyRules.At(wv, "lastTrim");
        var m = SpotifyRules.At(info, "memory");
        var own = Number(m, "privateWsMB");
        var mem = watching && Number(wv, "mb") is { } live && Number(wv, "at") is { } at && at > 0 && now - at < 90_000 ? MbText(live) : m != null ? MbText(own ?? Number(m, "wsMB")) : "";
        var tail = look.Mem ? (mem != "" ? " · " + mem : loading ? " · …" : "") + (watching && SpotifyRules.Bool(last, "ok") ? " · trimmed " + Ago(SpotifyRules.Num(last, "at"), now) : "") : "";

        var tip = new List<string>();
        if (look.Key == "hiding" && Say(win, "reason") is { Length: > 0 } why)
            tip.Add("The last try: " + why + (SpotifyRules.Num(win, "tries") is > 0 and var tr ? $" ({N(tr)} tr{(tr == 1 ? "y" : "ies")} so far)" : ""));
        tip.Add(m != null
            ? "Spotify’s memory: " + (own is { } o ? N(o) + " MB of its own (Task Manager’s Memory column), " : "") + N(SpotifyRules.Num(m, "wsMB")) + " MB in use in all, over " + N(SpotifyRules.Num(m, "n")) + " processes"
            : Plain(Say(info, "memoryReason") is { Length: > 0 } mr ? mr : infoErr, "Reading Spotify’s memory…"));
        if (look.Key == "hidden" && Say(win, "how") is { Length: > 0 } how)
            tip.Add(SpotifyRules.Bool(win, "adopted") && how == SpotifyRules.Adopted ? "Taken over after a Mantle restart: an earlier Mantle started and hid it" : "Hidden by " + how);
        if (watching) tip.Add($"Memory: trimmed when over {N(SpotifyRules.Num(wv, "aboveMB"))} MB, checked every 30 s, at most once every {N(Math.Round(SpotifyRules.Num(wv, "gapMs") / 60000))} min; never the part playing the music");
        else if (Say(wv, "state") == "stopped" && Say(wv, "reason") is { Length: > 0 } stopped) tip.Add("Memory watch stopped: " + stopped);
        if (Say(last, "text") is { Length: > 0 } lt) tip.Add($"{lt} ({Ago(SpotifyRules.Num(last, "at"), now)})");
        if (Say(wv, "note") is { Length: > 0 } note) tip.Add(Cap(note));
        return (look.Line + tail, string.Join('\n', tip));
    }
    public static string WatchNote(JsonNode? status, JsonNode? info) => Watch(status, info) is { } wv && Say(wv, "state") == "watching" ? Cap(Say(wv, "note")) : "";
    /// A Spotify that was started again after a game, said for 20 minutes.
    public static string GameLine(JsonNode? status, double now)
    {
        var rv = SpotifyRules.At(status, "revive");
        string text = Say(rv, "text"), plan = Say(rv, "plan");
        return Say(rv, "state") == "done" && SpotifyRules.Num(rv, "at") is > 0 and var at && now - at < 20 * 60_000 && plan != "" ? text + " " + plan : "";
    }

    // ---- auto-pause: one line under the head while it acts, its switch and its whole state under More
    public static (string Line, string Tip, bool Bad, string More, SpotAct? Switch) AutoPause(JsonNode? a, bool busy)
    {
        if (a == null) return ("", "", false, "", null);
        string st = Say(a, "state"), words = Say(a, "words");
        var on = st != "off";
        var line = on ? Say(a, "card") : "";
        var more = on && words != "" && st is not ("idle" or "holding") && line == "" ? "Auto-pause: " + words : "";
        return (line, words, st == "error", more, new("autopause", ForVideos,
            (on ? "On: " : "Off: ") + "Spotify pauses while another app plays video or sound, then comes back. The same switch as in Settings (Win+I)", !busy, on, Busy: busy));
    }

    // ---- how tall the list may be
    public const double RoomMax = 600, ListPref = 244, ListMin = 72, ListWant = 150, Peek = 0.35;
    /// <paramref name="rest"/>: the card without the list; <paramref name="sources"/>: the source list's share of it (0: not drawn);
    /// <paramref name="foldedLine"/>: the line that says it is hidden; <paramref name="tops"/>/<paramref name="heights"/>: every row in the list.
    public static (double List, bool Fold) Fit(double rest, double sources, double foldedLine, double content, IReadOnlyList<double> tops, IReadOnlyList<double> heights)
    {
        var want = Math.Min(content, ListPref);
        var room = RoomMax - rest;
        var fold = sources > 0 && room < Math.Min(want, ListWant);
        if (fold) room += sources - foldedLine;
        if (want <= room) return (content <= ListPref ? content : Edge(ListPref, tops, heights), fold);
        return (Math.Max(ListMin, Edge(Math.Max(ListMin, room), tops, heights)), fold);
    }
    /// End at a whole row, unless enough of the next one shows to say that there is more.
    public static double Edge(double h, IReadOnlyList<double> tops, IReadOnlyList<double> heights)
    {
        double whole = 0;
        for (var i = 0; i < tops.Count && i < heights.Count; i++)
        {
            if (tops[i] + heights[i] <= h) { whole = tops[i] + heights[i]; continue; }
            if (h - tops[i] >= Peek * heights[i]) return h;
            break;
        }
        return whole >= 0.6 * h ? whole : h;
    }
}
