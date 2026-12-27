using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Player;

/// A folder the library reads: <c>music</c> or <c>videos</c>, and the word people know it by.
public sealed record LibraryRoot(string Kind, string Dir, string Label);

public sealed record Song(string Path, string Title, string? Artist, string? Album, string? AlbumArtist, int? Track, int? Disc, string? Year, string? Genre, string? Cover, long Written, long Size);
public sealed record VideoItem(string Path, string Title, string Folder, long Written, long Size);
public sealed record AlbumItem(string Key, string? Album, string? Artist, string? Year, string? Cover, IReadOnlyList<string> Songs);
public sealed record ArtistItem(string Key, string? Artist, string? Cover, IReadOnlyList<string> Songs, int Albums);

/// <summary>How a scan ended. The reason is there on a good scan too, when a part of it was not read.</summary>
public sealed record LibraryScan(bool Ok, int Added, int Changed, int Removed, int Kept, long Ms, string? Reason);

/// <summary>The library as the window shows it. It never changes after it was made.</summary>
public sealed record LibraryView(IReadOnlyList<Song> Songs, IReadOnlyList<AlbumItem> Albums, IReadOnlyList<ArtistItem> Artists, IReadOnlyList<VideoItem> Videos, long? At, string? Reason)
{
    public static readonly LibraryView Empty = new([], [], [], [], null, null);

    /// Every word has to be somewhere in the item: a song's title, artist, album or genre; a video's name or folder.
    public LibraryView Search(string? q)
    {
        var words = (q ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return this;
        bool Hit(params ReadOnlySpan<string?> xs) { string s = string.Join(' ', xs!).ToLowerInvariant(); foreach (var w in words) if (!s.Contains(w, StringComparison.Ordinal)) return false; return true; }
        return this with {
            Songs = Songs.Where(s => Hit(s.Title, s.Artist, s.Album, s.AlbumArtist, s.Genre)).ToList(),
            Albums = Albums.Where(a => Hit(a.Album, a.Artist)).ToList(),
            Artists = Artists.Where(a => Hit(a.Artist)).ToList(),
            Videos = Videos.Where(v => Hit(v.Title, v.Folder)).ToList(),
        };
    }
}

/// <summary>
/// The music and video library (Electron's <c>_player-library.js</c>, and the same <c>player-library.json</c>).
/// A scan reads tags only of files that are new or changed; the rest comes from the saved list. One scan runs
/// at a time, on a pool thread, and only when it is asked for. No name or path is ever logged from here.
/// </summary>
public sealed class PlayerLibrary
{
    public const int Version = 2, MaxFiles = 50000, MaxDepth = 12;
    static readonly string[] FolderArt = ["cover.jpg", "folder.jpg", "front.jpg", "cover.png", "folder.png", "albumart.jpg"];
    const FileAttributes OnlineOnly = (FileAttributes)0x0040_0000 | (FileAttributes)0x0004_0000 | FileAttributes.Offline;   // recall on read, recall on open
    const string Last = "\uffff";

    sealed record Entry(string Kind, long Size, long Written, string? Title, string? Artist, string? Album, string? AlbumArtist, int? Track, int? Disc, string? Year, string? Genre, string? Cover, string? Why);

    readonly IReadOnlyList<LibraryRoot> _roots;
    readonly string _file, _covers;
    readonly SafeFile _files;
    readonly TimeProvider _time;
    readonly int _maxFiles;
    readonly Lock _lock = new();
    Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    LibraryView? _view;
    Task<LibraryScan>? _scan;
    long? _at;
    string? _reason;

    public PlayerLibrary(IReadOnlyList<LibraryRoot> roots, string cacheFile, string coverDir, SafeFile files, TimeProvider? time = null, int maxFiles = MaxFiles)
    { _roots = roots; _file = cacheFile; _covers = coverDir; _files = files; _time = time ?? TimeProvider.System; _maxFiles = maxFiles; }

    public IReadOnlyList<LibraryRoot> Roots => _roots;
    public bool Scanning { get { lock (_lock) return _scan is not null; } }
    public LibraryScan? LastScan { get; private set; }

    /// The saved list. A missing one is an empty library; one that can't be used is an empty library that says why.
    public LibraryView Load()
    {
        var got = new Dictionary<string, Entry>(StringComparer.Ordinal);
        string? why = null; long? at = null;
        try {
            if (JsJson.Parse(JsJson.DecodeUtf8(File.ReadAllBytes(_file))) is JsonObject o && Num(o["version"]) == Version && o["files"] is JsonObject files) {
                at = Num(o["at"]) is { } a ? (long)a : null;
                foreach (var (p, n) in files) if (n is JsonObject e && EntryOf(e) is { } x) got[p] = x;
            }
            else why = "the library list was from an older Mantle Player, so it is read again";
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = "the saved library list could not be read (" + PlayerReader.Words(e) + "), so it is read again"; }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { why = "the saved library list could not be read (it is damaged), so it is read again"; }
        lock (_lock) { _entries = got; _at = at; _reason = why; _view = null; }
        return View();
    }

    static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
    static int? Int(JsonNode? n) => Num(n) is { } d and >= 0 and < 100000 ? (int)d : null;

    static Entry? EntryOf(JsonObject e) => Str(e["kind"]) is not (PlayerFormats.Audio or PlayerFormats.Video) || Num(e["size"]) is not { } size || Num(e["mtime"]) is not { } written ? null
        : new(Str(e["kind"])!, (long)size, (long)written, Str(e["title"]), Str(e["artist"]), Str(e["album"]), Str(e["albumArtist"]), Int(e["track"]), Int(e["disc"]),
            Str(e["year"]) ?? (Int(e["year"]) is { } y ? y.ToString(System.Globalization.CultureInfo.InvariantCulture) : null), Str(e["genre"]), Str(e["cover"]), Str(e["why"]));

    static JsonObject NodeOf(Entry e) => new() {
        ["kind"] = e.Kind, ["size"] = e.Size, ["mtime"] = e.Written, ["title"] = e.Title, ["artist"] = e.Artist, ["album"] = e.Album, ["albumArtist"] = e.AlbumArtist,
        ["track"] = e.Track, ["disc"] = e.Disc, ["year"] = e.Year, ["genre"] = e.Genre, ["cover"] = e.Cover, ["why"] = e.Why };

    string? Save(Dictionary<string, Entry> entries, long at)
    {
        var files = new JsonObject();
        foreach (var (p, e) in entries) files[p] = NodeOf(e);
        var doc = new JsonObject { ["version"] = Version, ["at"] = at, ["roots"] = new JsonArray(_roots.Select(r => (JsonNode?)r.Dir).ToArray()), ["files"] = files };
        return _files.EnsureFolder(Path.GetDirectoryName(_file)!) ?? _files.WriteAtomic(_file, JsJson.ToFileBytes(doc, 0, false), _file + ".tmp");
    }

    /// Read what is new or changed. A second call while one runs gets the running one's answer.
    public Task<LibraryScan> ScanAsync(bool force = false, CancellationToken stop = default)
    {
        lock (_lock) return _scan ??= Task.Run(() => {
            LibraryScan r;
            try { r = Scan(force, stop); }
            catch (OperationCanceledException) { r = new(false, 0, 0, 0, 0, 0, "it was stopped"); }
            catch (Exception e) { r = new(false, 0, 0, 0, 0, 0, "the library could not be read (" + PlayerReader.Words(e) + ")"); lock (_lock) { _reason = r.Reason; _view = null; } }
            lock (_lock) { LastScan = r; _scan = null; }
            return r;
        }, CancellationToken.None);
    }

    sealed class Walked { public readonly List<(FileInfo File, string Kind)> Found = []; public int Unread; public bool Full; }

    void Walk(DirectoryInfo dir, Walked w, int depth, CancellationToken stop)
    {
        if (depth > MaxDepth || w.Full) return;
        List<FileSystemInfo> all;
        try { all = dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { w.Unread++; return; }
        foreach (var x in all) {
            stop.ThrowIfCancellationRequested();
            if (x.Name.StartsWith('.') || x.Name == "node_modules" || (x.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(x)) continue;
            if (x is DirectoryInfo d) { Walk(d, w, depth + 1, stop); continue; }
            if (PlayerFormats.KindOf(x.Name) is not (PlayerFormats.Audio or PlayerFormats.Video) || PlayerFormats.LibrarySkips(x.Name)) continue;
            if (w.Found.Count >= _maxFiles) { w.Full = true; return; }
            w.Found.Add(((FileInfo)x, PlayerFormats.KindOf(x.Name)!));
        }
    }

    /// A cloud file is a reparse point too, but no link: only a link could lead round in circles.
    static bool IsLink(FileSystemInfo x) { try { return x.LinkTarget is not null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } }

    LibraryScan Scan(bool force, CancellationToken stop)
    {
        long t0 = _time.GetTimestamp();
        Dictionary<string, Entry> old; lock (_lock) old = _entries;
        var w = new Walked(); var missing = new List<string>(); var art = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _roots) { if (Directory.Exists(r.Dir)) Walk(new(r.Dir), w, 0, stop); else missing.Add(r.Label); }
        int added = 0, changed = 0, kept = 0; string? coverWhy = null;
        var next = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var (f, kind) in w.Found) {
            stop.ThrowIfCancellationRequested();
            long size, written;
            try { if (!f.Exists) continue; size = f.Length; written = Ms(f.LastWriteTimeUtc); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            old.TryGetValue(f.FullName, out var was);
            if (!force && was is not null && was.Size == size && was.Written == written && was.Kind == kind) { next[f.FullName] = was; kept++; continue; }
            next[f.FullName] = Read(f, kind, size, written, art, ref coverWhy);
            if (was is null) added++; else changed++;
        }
        int removed = old.Keys.Count(p => !next.ContainsKey(p));
        long at = _time.GetUtcNow().ToUnixTimeMilliseconds();
        var notes = new List<string>();
        if (missing.Count > 0) notes.Add("not found: " + string.Join(", ", missing));
        if (w.Full) notes.Add("stopped at " + _maxFiles + " files");
        if (w.Unread > 0) notes.Add(w.Unread + (w.Unread == 1 ? " folder" : " folders") + " could not be read");
        if (coverWhy is not null) notes.Add("a cover could not be saved (" + coverWhy + ")");
        if (Save(next, at) is { } bad) notes.Add("the library list could not be saved (" + bad + ")");
        string? why = notes.Count > 0 ? string.Join("; ", notes) : null;
        lock (_lock) { _entries = next; _at = at; _reason = why; _view = null; }
        return new(true, added, changed, removed, kept, (long)_time.GetElapsedTime(t0).TotalMilliseconds, why);
    }

    /// A file's time as Electron stores it: whole milliseconds since 1970, rounded.
    public static long Ms(DateTime utc) => (long)Math.Floor((utc - DateTime.UnixEpoch).Ticks / 10000.0 + 0.5);

    Entry Read(FileInfo f, string kind, long size, long written, Dictionary<string, string?> art, ref string? coverWhy)
    {
        var e = new Entry(kind, size, written, null, null, null, null, null, null, null, null, null, null);
        if (kind != PlayerFormats.Audio) return e;
        if ((f.Attributes & OnlineOnly) != 0) e = e with { Why = "it is stored online only, so its tags are not read" };   // reading it would download it
        else {
            var parts = PlayerReader.Read(f.FullName);
            if (parts.Reason is { } bad) e = e with { Why = "its tags could not be read (" + bad + ")" };
            else {
                var t = parts.Tags();
                string? cover = null;
                if (t.Cover is { } c) { (cover, string? why) = SaveCover(c); coverWhy ??= why; }
                e = e with { Title = t.Title, Artist = t.Artist, Album = t.Album, AlbumArtist = t.AlbumArtist, Track = t.Track, Disc = t.Disc, Year = t.Year, Genre = t.Genre, Cover = cover, Why = t.Why };
            }
        }
        return e.Cover is null ? e with { Cover = CoverIn(f.DirectoryName!, art) } : e;
    }

    /// One picture is saved once, whatever number of songs carry it: its name is what is in it.
    public (string? File, string? Reason) SaveCover(CoverArt c)
    {
        string file = Path.Combine(_covers, Convert.ToHexStringLower(SHA1.HashData(c.Data))[..20] + "." + c.Extension);
        if (File.Exists(file)) return (file, null);
        string? why = _files.EnsureFolder(_covers) ?? _files.WriteAtomic(file, c.Data, file + ".tmp");
        return why is null ? (file, null) : (null, why);
    }

    static string? CoverIn(string dir, Dictionary<string, string?> art)
    {
        if (art.TryGetValue(dir, out var hit)) return hit;
        try { hit = FolderArt.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists); } catch (ArgumentException) { hit = null; }
        return art[dir] = hit;
    }

    public LibraryView View()
    {
        lock (_lock) return _view ??= Build(_entries, _at, _reason);
    }

    static string Stem(string p) => Path.GetFileNameWithoutExtension(p) is { Length: > 0 } s ? s : Path.GetFileName(p);

    static LibraryView Build(Dictionary<string, Entry> files, long? at, string? reason)
    {
        var songs = new List<Song>(); var videos = new List<VideoItem>();
        foreach (var (p, e) in files) {
            if (e.Kind == PlayerFormats.Audio) songs.Add(new(p, e.Title ?? Stem(p), e.Artist, e.Album, e.AlbumArtist ?? e.Artist, e.Track, e.Disc, e.Year, e.Genre, e.Cover, e.Written, e.Size));
            else videos.Add(new(p, Stem(p), Path.GetFileName(Path.GetDirectoryName(p)) ?? "", e.Written, e.Size));
        }
        // album artist, album, disc, track, title; an unknown artist or album comes last
        songs.Sort((a, b) => {
            int c = PlayerFormats.Natural(a.AlbumArtist ?? Last, b.AlbumArtist ?? Last);
            if (c == 0) c = PlayerFormats.Natural(a.Album ?? Last, b.Album ?? Last);
            if (c == 0) c = (a.Disc ?? 0).CompareTo(b.Disc ?? 0);
            if (c == 0) c = (a.Track ?? 0).CompareTo(b.Track ?? 0);
            if (c == 0) c = PlayerFormats.Natural(a.Title, b.Title);
            return c != 0 ? c : string.CompareOrdinal(a.Path, b.Path);
        });
        videos.Sort((a, b) => b.Written != a.Written ? b.Written.CompareTo(a.Written) : string.CompareOrdinal(a.Path, b.Path));
        var albums = songs.GroupBy(s => (s.AlbumArtist ?? "") + "\u0001" + (s.Album ?? ""), StringComparer.Ordinal)
            .Select(g => new AlbumItem(g.Key, g.First().Album, g.First().AlbumArtist, g.First().Year, g.Select(s => s.Cover).FirstOrDefault(c => c is not null), g.Select(s => s.Path).ToList()))
            .OrderBy(a => a.Album ?? Last, Comparer<string>.Create(PlayerFormats.Natural)).ToList();
        var artists = songs.GroupBy(s => s.Artist ?? "", StringComparer.Ordinal)
            .Select(g => new ArtistItem(g.Key, g.First().Artist, g.Select(s => s.Cover).FirstOrDefault(c => c is not null), g.Select(s => s.Path).ToList(),
                g.Select(s => (s.AlbumArtist ?? "") + "\u0001" + (s.Album ?? "")).Distinct(StringComparer.Ordinal).Count()))
            .OrderBy(a => a.Artist ?? Last, Comparer<string>.Create(PlayerFormats.Natural)).ToList();
        return new(songs, albums, artists, videos, at, reason);
    }
}
