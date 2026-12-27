using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Spotify;

/// <summary>One Spotify.exe as Windows lists it. Null = Windows would not say.</summary>
public sealed record SpotifyProc(int Pid, int Ppid, string? Exe, string? Cmd, double? CreatedMs);

/// <summary>What <see cref="SpotifyRules.Pick"/> found: Mantle's hidden Spotify, several of them, and the others with why they are not it.</summary>
public sealed record SpotifyPick(SpotifyProc? Match, IReadOnlyList<SpotifyProc> Several, IReadOnlyList<(int Pid, string Why)> Seen);

/// <summary>
/// The PURE half of lib/features/_spotify-app.js: what may be sent to Spotify, the bounds on what comes
/// back, every sentence the card shows, and how Mantle's own hidden Spotify is told from anybody else's.
/// </summary>
public static class SpotifyRules
{
    /// Mantle's 4729x block; NOT 9222 (Chrome, Edge, Playwright, Spicetify) or 9229 (Node).
    public const int Port = 47292;
    public const string Host = "127.0.0.1";
    public const string Flag = "--remote-debugging-port=47292";
    /// How Mantle starts Spotify HIDDEN: Spotify's own autostart flag (the window starts minimized, never
    /// flashes) and Chromium's --disable-gpu (its GPU process stays small; audio never touches the GPU).
    public static readonly IReadOnlyList<string> HiddenArgs = new[] { "--minimized", "--disable-gpu" };
    /// Every argument of Mantle's hidden launch. No other start carries all three.
    public static readonly IReadOnlyList<string> Signature = new[] { Flag, "--minimized", "--disable-gpu" };
    public const string Adopted = "adopted after a Mantle restart";

    public const int QueuedMax = 50, NextUpMax = 20, SearchLimit = 8, MaxSkip = 20;
    public const int ArtMaxBytes = 256 * 1024, ArtCacheMax = 300, LibraryMax = 60, SearchAllLimit = 5;
    /// Spotify 1.3.0.277's own persisted queries; a newer hash in the live bundle wins.
    public const string SearchHash = "59ee4a659c32e9ad894a71308207594a65ba67bb6b632b183abe97303a51fa55";
    public const string SearchAllHash = "db61238974d27839a136c9dc02bfdbe3fab7635f21cf85976ebff9a1ee281345";
    public const string LikedUri = "spotify:collection:tracks";

    const RegexOptions Inv = RegexOptions.CultureInvariant;
    // \z, not $: .NET's $ also matches before a final line feed, JavaScript's does not.
    static readonly Regex UriRe = new(@"^spotify:(track|episode):[A-Za-z0-9]{22}\z", Inv);
    static readonly Regex RowUriRe = new(@"^spotify:(track|episode|local):[A-Za-z0-9%+._:~!*'()-]{1,300}\z", Inv);
    static readonly Regex UidRe = new(@"^[A-Za-z0-9:_-]{1,80}\z", Inv);
    static readonly Regex CtxUriRe = new(@"^spotify:(track|episode|album|artist|playlist|show):[A-Za-z0-9]{22}\z", Inv);
    static readonly Regex KindRe = new(@"^spotify:([a-z]+):", Inv);
    static readonly Regex LogUri = new(@"spotify:([a-z]+):[^\s""'`),;\]]+", Inv | RegexOptions.IgnoreCase);
    static readonly Regex LogPath = new(@"(?:[A-Za-z]:|\\\\[^\\\s]+)\\[^\s""'`)\]]*", Inv);
    static readonly Regex ImageRe = new(@"^spotify:image:([0-9a-f]{16,64})\z", Inv | RegexOptions.IgnoreCase);
    static readonly Regex MosaicRe = new(@"^spotify:mosaic:([0-9a-f]{16,64})(?::|\z)", Inv | RegexOptions.IgnoreCase);
    static readonly Regex ArtHost = new(@"(^|\.)scdn\.co\z|(^|\.)spotifycdn\.com\z", Inv | RegexOptions.IgnoreCase);

    /// What may be ADDED to the queue.
    public static bool CanAdd(string? uri) => uri != null && UriRe.IsMatch(uri);
    /// What may be played, removed or moved as a queue row.
    public static bool IsRowUri(string? uri) => uri != null && RowUriRe.IsMatch(uri);
    public static bool IsUid(string? uid) => uid != null && UidRe.IsMatch(uid);
    /// What may be played as a context (a tap on a library or search row).
    public static bool IsContext(string? uri) => uri != null && CtxUriRe.IsMatch(uri);

    public static string Clip(string? s, int n)
    {
        s ??= "";
        return s.Length > n ? string.Concat(s.AsSpan(0, n - 1), "…") : s;
    }

    /// The kind of thing for the log, never which one: what the user listens to stays out of it.
    public static string KindWords(string? uri)
    {
        var m = KindRe.Match(uri ?? "");
        return !m.Success ? "an item" : m.Groups[1].Value switch
        {
            "track" => "a song", "episode" => "an episode", "local" => "a local file", "album" => "an album", "artist" => "an artist",
            "playlist" => "a playlist", "show" => "a show", "collection" => "Liked Songs", _ => "an item",
        };
    }

    /// What goes to the LOG from an error or from Spotify's page: no Spotify address, no Windows path.
    public static string Scrub(string? s, int n = 240) =>
        Clip(LogPath.Replace(LogUri.Replace(s ?? "", "spotify:$1:…"), "<path>"), n);

    // ---- the words the card shows (the detail goes to the log)
    public const string Connect = "Mantle couldn’t connect to Spotify. Try again, or restart Spotify from here";
    public const string ClosedWords = "Spotify closed the connection. Try again in a moment";
    public const string Loading = "Spotify is still loading. Up next works once it has loaded";
    public const string Busy = "Another program is using the connection Mantle uses for Spotify, so Up next can’t reach it. Close that program, then restart Spotify from here";
    public const string Unsure = "Mantle couldn’t check whether Spotify is running. Try again in a moment";
    public const string NoInstall = "Spotify isn’t installed where Mantle starts it from (Spotify.exe in your AppData folder). Mantle needs the Spotify from spotify.com: the Microsoft Store Spotify can’t be started by Mantle";
    public const string NotRunning = "Spotify is not running";
    public const string NoPort = "Spotify is running, but it was not started by Mantle, so Up next cannot reach it";
    public const string TurnedOff = "The Spotify queue was turned off";
    public static string Slow(int seconds) =>
        $"Spotify didn’t answer within {Math.Max(1, seconds).ToString(CultureInfo.InvariantCulture)} s. Try again; if it keeps happening, restart Spotify from here";
    public static string Internals(string? version) =>
        $"This version of Spotify{(string.IsNullOrEmpty(version) ? "" : $" ({version})")} works differently from what Mantle knows, so Up next can’t reach it. A Spotify update probably changed it";

    /// How the window was hidden (the card's tooltip says "Hidden by ...").
    public const string HowAsked = "Spotify itself, when Mantle asked", HowLate = "Spotify itself (its answer came late)", HowCard = "Spotify itself, from the card";

    /// A refused or failed page op in the card's words. <paramref name="what"/>: the action ("save it to Liked Songs").
    public static string PlainOf(string? code, string what)
    {
        var c = code ?? "";
        if (c.StartsWith("no", StringComparison.Ordinal) && !c.StartsWith("noanswer", StringComparison.Ordinal)) return $"This version of Spotify can’t {what} from Mantle";
        if (c == "hung") return $"Spotify didn’t answer in time, so Mantle couldn’t {what}. Try again";
        return $"Spotify couldn’t {what} just now. Try again";
    }

    // ---- artwork
    /// Where a picture may be loaded from: Spotify's own image hosts over https, or null.
    public static string? ArtUrl(string? u)
    {
        var s = u ?? "";
        var m = ImageRe.Match(s);
        if (!m.Success) m = MosaicRe.Match(s);            // a playlist's 2x2 cover: its first tile
        if (m.Success) return $"https://i.scdn.co/image/{m.Groups[1].Value}";
        return Uri.TryCreate(s, UriKind.Absolute, out var x) && x.Scheme == Uri.UriSchemeHttps && ArtHost.IsMatch(x.Host) ? x.AbsoluteUri : null;
    }

    // ---- whose Spotify is it
    /// A command line's arguments, quotes removed.
    public static List<string> CmdTokens(string? cmd)
    {
        var outp = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool q = false, any = false;
        foreach (var ch in cmd ?? "")
        {
            if (ch == '"') { q = !q; any = true; continue; }
            if (!q && char.IsWhiteSpace(ch)) { if (any) { outp.Add(cur.ToString()); cur.Clear(); any = false; } continue; }
            cur.Append(ch); any = true;
        }
        if (any) outp.Add(cur.ToString());
        return outp;
    }

    public static bool SamePath(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static List<SpotifyProc> Rows(IEnumerable<SpotifyProc>? list) => (list ?? Array.Empty<SpotifyProc>()).Where(p => p is { Pid: > 0 }).ToList();

    static SpotifyProc? ParentOf(SpotifyProc p, Dictionary<int, SpotifyProc> byPid) =>
        byPid.TryGetValue(p.Ppid, out var par) && par.Pid != p.Pid && (par.CreatedMs == null || p.CreatedMs == null || par.CreatedMs <= p.CreatedMs) ? par : null;

    static Dictionary<int, SpotifyProc> ByPid(List<SpotifyProc> rows)
    {
        var d = new Dictionary<int, SpotifyProc>();
        foreach (var p in rows) d[p.Pid] = p;
        return d;
    }

    /// The MAIN Spotify.exe processes: no Spotify.exe parent older than it, and no Chromium --type=.
    public static List<SpotifyProc> Roots(IEnumerable<SpotifyProc>? list)
    {
        var rows = Rows(list); var by = ByPid(rows);
        return rows.Where(p => ParentOf(p, by) == null && !CmdTokens(p.Cmd).Any(t => t.StartsWith("--type=", StringComparison.Ordinal))).ToList();
    }

    /// A root and every process whose parent chain reaches it.
    public static List<int> Tree(IEnumerable<SpotifyProc>? list, int root)
    {
        var rows = Rows(list); var by = ByPid(rows);
        return rows.Where(p =>
        {
            SpotifyProc? cur = p;
            for (int i = 0; i < 8 && cur != null; i++) { if (cur.Pid == root) return true; cur = ParentOf(cur, by); }
            return false;
        }).Select(p => p.Pid).ToList();
    }

    /// <summary>Mantle's own hidden Spotify, proved by the process itself: a root, exactly the expected exe, and
    /// EVERY argument of Mantle's hidden launch. Everything else is listed with why it is not it.</summary>
    public static SpotifyPick Pick(IEnumerable<SpotifyProc>? list, string exe)
    {
        var seen = new List<(int, string)>(); var ok = new List<SpotifyProc>();
        foreach (var p in Roots(list))
        {
            if (string.IsNullOrEmpty(p.Exe)) { seen.Add((p.Pid, "Windows would not say which file it runs")); continue; }
            if (!SamePath(p.Exe, exe)) { seen.Add((p.Pid, "it runs a different Spotify.exe")); continue; }
            if (p.Cmd == null) { seen.Add((p.Pid, "its command line could not be read")); continue; }
            var t = CmdTokens(p.Cmd);
            var missing = Signature.Where(a => !t.Contains(a)).ToList();
            if (missing.Count > 0) { seen.Add((p.Pid, $"it was not started hidden by Mantle (no {string.Join(", ", missing)})")); continue; }
            ok.Add(p);
        }
        return new(ok.Count == 1 ? ok[0] : null, ok.Count > 1 ? (IReadOnlyList<SpotifyProc>)ok : Array.Empty<SpotifyProc>(), seen);
    }

    // ---- times and pids in words
    /// A FILETIME as text (100 ns ticks since 1601) as ms since 1970, or null.
    public static double? FileTimeMs(string? ft)
    {
        if (string.IsNullOrEmpty(ft) || ft.Length > 20 || !ft.All(char.IsAsciiDigit) || !ulong.TryParse(ft, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
        var ms = (double)(n / 10000UL) - 11644473600000d;
        return ms > 0 ? ms : null;
    }

    public static string Span(double ms)
    {
        var m = (long)Math.Floor(Math.Max(0, ms) / 60000);
        return m < 1 ? "under a minute" : m < 60 ? Inv0($"{m} min") : Inv0($"{m / 60} h {m % 60} min");
    }

    public static string Secs(double ms)
    {
        var n = Math.Max(0, ms);
        return n < 1000 ? (n / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s"
            : Math.Floor(n / 1000 + 0.5).ToString("0", CultureInfo.InvariantCulture) + " s";
    }

    public static string PidWords(IReadOnlyCollection<int> pids) =>
        (pids.Count == 1 ? "pid " : "pids ") + string.Join(", ", pids.Select(p => p.ToString(CultureInfo.InvariantCulture)));

    static string Inv0(FormattableString s) => FormattableString.Invariant(s);

    // ---- reading what the page answered: bounded HERE too, a page gone wrong answers whatever it likes
    internal static JsonNode? At(JsonNode? o, string key) => o is JsonObject j && j.TryGetPropertyValue(key, out var v) ? v : null;
    internal static string? Text(JsonNode? o, string key) => At(o, key) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    internal static string Str(JsonNode? o, string key, int n) => Clip(Text(o, key), n);
    internal static bool Bool(JsonNode? o, string key) => At(o, key) is JsonValue v && v.GetValueKind() == JsonValueKind.True;
    /// A finite number at or above zero, else 0.
    internal static double Num(JsonNode? o, string key) =>
        At(o, key) is JsonValue v && v.GetValueKind() == JsonValueKind.Number && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) && d >= 0 ? d : 0;
    internal static IEnumerable<JsonNode?> Items(JsonNode? o, string key, int n) => At(o, key) is JsonArray a ? a.Take(n) : Array.Empty<JsonNode?>();
}
