using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Platform;
using FilesFeature = Mantle.Core.Features.Files.FilesFeature;

namespace Mantle.Core.Features.Player;

/// <summary>What the player's own window gives the feature (the window lane implements it). Every call is on the host thread;
/// it goes to its own thread itself. When the window has gone, by any road, it calls <see cref="PlayerFeature.WindowClosed"/>.</summary>
public interface IPlayerShell
{
    /// Opens the window, or brings the open one to the front. Null = done, else why not.
    string? Show(string via);
    /// Closes the window. Done once it has given its last place to the backend.
    Task CloseAsync(string why);
    /// Files for the open window's queue (PlayerModel.Load).
    void Load(PlayerLoad load);
    /// The folders were read (PlayerModel.LibraryChanged).
    void LibraryChanged();
    /// A window action (PlayerModel.IsOp). Null = done, else why not.
    string? Do(string op);
}

/// <summary>
/// The rest of Mantle behind the player's window: lib/features/player.js without its window. It lives on the host thread, and
/// every method may be called from any thread: the work goes to the host thread and the answer comes back to the caller's.
/// Files are read on a worker. Nothing here writes a file name, a title or a folder to the log.
/// </summary>
public sealed class PlayerBackend : IPlayerBackend
{
    public const int MaxPath = 1024, MaxFolder = 500, MaxThumbs = 24, ThumbPx = 320, MaxPending = 20;
    public static readonly TimeSpan PlaceWait = TimeSpan.FromSeconds(15), ScanEvery = TimeSpan.FromMinutes(10),
        ThumbWait = TimeSpan.FromSeconds(20), OpenWithWait = TimeSpan.FromSeconds(8);
    public const string FileGone = "the file is not there any more", OneGone = "that file is not there any more (or it is a folder)",
        AllGone = "none of those files are there any more", QueueNotSaved = "the queue could not be saved", StateNotSaved = "the player settings could not be saved",
        PlaceNotSaved = "your place in the video could not be saved", TestReveal = "Test run: would show it in Mantle Files", TestOpenWith = "Test run: would show Windows' Open with",
        FilesOff = "opened in File Explorer: Mantle Files is off", NoFiles = "Mantle Files is not running", NoLibrary = "the library is not set up in this copy of Mantle", Stopped = "Mantle Player is stopped";

    readonly PlayerFeature.Host _h;
    readonly HostClock _clock;
    readonly IFeatureContext _ctx;
    readonly PlayerSaved _saved;
    readonly PlayerLibrary? _library;
    readonly IPlayerWindows _codecs;
    readonly Action<LibraryAnswer> _libraryRead;
    readonly CancellationTokenSource _stop = new();
    readonly List<PlayerLoad> _pending = [];
    readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);
    IDisposable? _placeTimer;
    long? _scanned;
    bool _loaded, _stopped, _oldPlaces;
    /// The folders are being read and the new list is still to be announced. Kept on the loop, not asked of the library:
    /// a reading that ends between its start and the answer to it would answer "read" with the list from before.
    bool _reading;
    long _thumbs;

    internal PlayerBackend(PlayerFeature.Host host, HostClock clock, IFeatureContext ctx, Action<LibraryAnswer> libraryRead)
    {
        _h = host; _clock = clock; _ctx = ctx; _libraryRead = libraryRead;
        _saved = new(ctx.Settings, clock.Time);
        _codecs = host.Codecs ?? new WindowsCodecs();
        if (host.DataRoot is { } root && host.Files is { } files)
            _library = new(host.Roots ?? [], Path.Combine(root, "player-library.json"), Path.Combine(root, "player-covers"), files, clock.Time);
    }

    public PlayerSaved Saved => _saved;
    internal int RootCount => _library?.Roots.Count ?? 0;

    /// Electron's places sit under the name of the "resume" option; they are held here so that using the switch does not lose them.
    internal void HoldOldPlaces() => _oldPlaces = _saved.HoldOld();
    internal void ResumeSwitched() { if (_oldPlaces) { _oldPlaces = false; _saved.KeepOld(); _ = FlushAsync(); } }
    /// The window has asked for its start, so files go straight to it.
    public bool Booted { get; private set; }
    /// The window is there (it may still be starting): the folders are read only then.
    public bool WindowOpen { get; internal set; }
    public IReadOnlyList<PlayerLoad> Pending => _pending;
    bool Resume => Bool("resume", true);
    bool FolderQueue => Bool("folderQueue", true);
    bool Bool(string key, bool otherwise) => _ctx.Settings.TryGet(key, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : otherwise;

    Task<T> On<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _clock.Post(() => _ = Run());
        return done.Task;
        async Task Run()
        {
            if (_stopped) { done.TrySetException(new SaidException(Stopped)); return; }
            try { done.TrySetResult(await work().ConfigureAwait(true)); }
            catch (Exception e) when (e is not OutOfMemoryException) { _ctx.Log($"a request failed ({e.GetType().Name})"); done.TrySetException(e); }
        }
    }
    Task<T> On<T>(Func<T> work) => On(() => Task.FromResult(work()));

    // ---- files --------------------------------------------------------------------------------------------------------

    /// player.js realFile: a whole path to a file that is there, tidied; else null. It touches the disk: call it on a worker.
    internal static string? RealFile(string? path)
    {
        if (path is not { Length: > 0 and <= MaxPath } || path.Contains('\0') || !Path.IsPathFullyQualified(path)) return null;
        try { string p = Path.GetFullPath(path); return File.Exists(p) ? p : null; }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    /// The files of the same kind beside this one, in the order File Explorer shows them, and where this one is.
    internal static (IReadOnlyList<string> Items, int Index) Siblings(string path)
    {
        try {
            string? kind = PlayerFormats.KindOf(path), dir = Path.GetDirectoryName(path);
            if (kind is not (PlayerFormats.Video or PlayerFormats.Audio) || dir is null) return ([path], 0);
            var all = Directory.EnumerateFiles(dir).Where(f => PlayerFormats.KindOf(f) == kind && (!PlayerFormats.LibrarySkips(f) || Same(f, path))).ToList();
            all.Sort((a, b) => PlayerFormats.Natural(Path.GetFileName(a), Path.GetFileName(b)));
            int at = all.FindIndex(f => Same(f, path));
            if (at < 0) return ([path], 0);
            if (all.Count <= MaxFolder) return (all, at);
            // the 500 around it, so the one that was opened is always among them
            int from = Math.Clamp(at - MaxFolder / 2, 0, all.Count - MaxFolder);
            return (all.GetRange(from, MaxFolder), at - from);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ([path], 0); }
    }
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public Task<OpenAnswer> OpenAsync(IReadOnlyList<string> paths, bool add) => On(async () => {
        bool folder = FolderQueue;
        return await Task.Run(() => {
            var files = paths.Take(PlayerSaved.MaxItems).Select(RealFile).OfType<string>().ToList();
            if (files.Count == 0) return new OpenAnswer(null, paths.Count > 1 ? AllGone : OneGone);
            if (files.Count > 1 || add || !folder) return new(new(files, 0, add), null);
            var (items, at) = Siblings(files[0]);
            return new(new(items, at), null);
        }).ConfigureAwait(true);
    });

    /// Files for the window: into its queue when it is up, else kept until it asks for its start.
    internal void Give(PlayerLoad load)
    {
        if (Booted && _h.Shell is { } w) { w.Load(load); return; }
        _pending.Add(load);
        if (_pending.Count > MaxPending) _pending.RemoveAt(0);
    }

    internal int DropPending() { int n = _pending.Count; _pending.Clear(); return n; }

    public Task<PlayerBoot> BootAsync() => On(() => {
        Booted = true;
        var waiting = _pending.ToArray();
        _pending.Clear();
        return new PlayerBoot(_saved.State, _saved.Queue, _saved.Playlists, waiting, _ctx.Flags.Test);
    });

    /// <param name="left">Files the window was given and had not taken: they wait again, in the order they came.</param>
    internal async Task WindowClosedAsync(IReadOnlyList<PlayerLoad>? left = null)
    {
        Booted = WindowOpen = false;
        if (left is { Count: > 0 }) _pending.InsertRange(0, left.Take(MaxPending));
        await FlushAsync().ConfigureAwait(true);
    }

    public Task<PrepareAnswer> PrepareAsync(string path) => On(async () => {
        PlayerLibrary? lib = _library;
        var (file, coverWhy) = await Task.Run(() => {
            if (RealFile(path) is not { } p) return ((PreparedFile?)null, (string?)null);
            MediaParts parts = PlayerReader.Read(p);
            MediaProbe probe = parts.Probe();
            string kind = PlayerFormats.KindOf(p) is PlayerFormats.Audio ? PlayerFormats.Audio
                : PlayerFormats.KindOf(p) is null && !probe.HasVideo && probe.Tracks.Any(t => t.Type == TrackType.Audio) ? PlayerFormats.Audio : PlayerFormats.Video;
            MediaTags? tags = parts.Reason is null && (kind == PlayerFormats.Audio || !probe.HasVideo) ? parts.Tags() : null;
            (string? File, string? Reason) cover = tags?.Cover is { } c && lib is not null ? lib.SaveCover(c) : (null, null);
            var (subs, subsWhy) = kind == PlayerFormats.Audio ? ([], null) : PlayerSubtitles.Beside(p);
            string folder = Path.GetFileName(Path.GetDirectoryName(p) ?? "");
            return (new PreparedFile(p, Path.GetFileName(p), folder, kind, parts.Size, probe, PlayerVerdict.Of(probe, _codecs), subs, subsWhy, null, tags, cover.File), cover.Reason);
        }).ConfigureAwait(true);
        if (file is null) return new PrepareAnswer(null, FileGone);
        if (coverWhy is not null) _ctx.Log("a song's cover could not be saved: " + coverWhy);
        if (_sizes.Count > MaxFolder) _sizes.Clear();
        _sizes[file.Path] = file.Size;
        // Off = a video starts at the top; its place is still kept for when the option is on again
        if (Resume && _saved.PlaceOf(file.Path, file.Size) is { At: > 10 } place) file = file with { Resume = place };
        return new(file, null);
    });

    public Task<SubtitleText> SubtitleAsync(string path) => On(() => Task.Run(() => RealFile(path) is { } p && PlayerFormats.KindOf(p) == PlayerFormats.Subtitle
        ? PlayerSubtitles.Load(p) : new SubtitleText([], "the subtitle file is not there any more")));

    // ---- what is saved ------------------------------------------------------------------------------------------------

    public Task<string?> SavePlaceAsync(string path, double at, double duration, bool now) => On(async () => {
        if (!_sizes.TryGetValue(path, out long size)) {
            long? found = await Task.Run(() => { try { return RealFile(path) is { } p ? new FileInfo(p).Length : (long?)null; } catch (IOException) { return null; } }).ConfigureAwait(true);
            if (found is null) return FileGone;
            size = found.Value;
        }
        StoreWrite r = _saved.SetPlace(path, size, at, duration);
        if (!r.Ok) return r.Reason;
        if (now) return await FlushAsync().ConfigureAwait(true);
        if (_saved.Unsaved) _placeTimer ??= _clock.Later(PlaceWait, () => _ = FlushAsync());
        return null;
    });

    async Task<string?> FlushAsync()
    {
        _placeTimer?.Dispose(); _placeTimer = null;
        return Written(await _saved.FlushAsync().ConfigureAwait(true), PlaceNotSaved);
    }
    string? Written(StoreWrite w, string words)
    {
        if (w.Ok) return null;
        _ctx.Log($"{words}: {w.Reason}");
        return words;
    }

    public Task<string?> SaveStateAsync(PlayerState state) => On(async () => Written(await _saved.SetStateAsync(state).ConfigureAwait(true), StateNotSaved));
    internal async Task<string?> SaveStateAsync(JsonObject some) => Written(await _saved.SetStateAsync(some).ConfigureAwait(true), StateNotSaved);
    public Task<string?> SaveQueueAsync(IReadOnlyList<string> items, int index) => On(async () => Written(await _saved.SetQueueAsync(items, index).ConfigureAwait(true), QueueNotSaved));
    public Task<IReadOnlyList<Playlist>> PlaylistsAsync() => On(() => _saved.Playlists);
    public Task<(Playlist? Saved, string? Reason)> SavePlaylistAsync(string name, IReadOnlyList<string> items) => SavePlaylistAsync(name, items, null);
    internal Task<(Playlist? Saved, string? Reason)> SavePlaylistAsync(string? name, IReadOnlyList<string> items, string? id) => On(async () => await _saved.SavePlaylistAsync(name, items, id).ConfigureAwait(true));
    public Task<(Playlist? Gone, string? Reason)> DeletePlaylistAsync(string id) => On(async () => await _saved.DeletePlaylistAsync(id).ConfigureAwait(true));
    public Task<string?> RestorePlaylistAsync(Playlist playlist) => On(async () => await _saved.RestorePlaylistAsync(playlist).ConfigureAwait(true));

    // ---- the library --------------------------------------------------------------------------------------------------

    public Task<LibraryAnswer> LibraryAsync(string? query) => On(async () => {
        if (_library is not { } lib) return new LibraryAnswer(LibraryView.Empty with { Reason = NoLibrary }, false, []);
        if (!_loaded) { await Task.Run(lib.Load).ConfigureAwait(true); _loaded = true; }
        if (WindowOpen && !_reading && (_scanned is not { } at || _clock.NowMs - at > (long)ScanEvery.TotalMilliseconds)) Scan(lib, false);
        return Answer(lib, query);
    });

    public Task<(LibraryAnswer? Library, string? Reason)> RescanAsync() => On(async () => {
        if (_library is not { } lib) return ((LibraryAnswer?)null, (string?)NoLibrary);
        if (!_loaded) { await Task.Run(lib.Load).ConfigureAwait(true); _loaded = true; }
        if (!_reading) Scan(lib, true);
        return (Answer(lib, null), null);
    });

    LibraryAnswer Answer(PlayerLibrary lib, string? query)
    {
        LibraryView v = lib.View();
        return new(string.IsNullOrWhiteSpace(query) ? v : v.Search(query), _reading, lib.Roots.Select(r => r.Label).ToArray());
    }

    async void Scan(PlayerLibrary lib, bool force)
    {
        _scanned = _clock.NowMs;
        _reading = true;
        LibraryScan r = await lib.ScanAsync(force, _stop.Token).ConfigureAwait(true);
        _reading = false;
        if (_stopped) return;
        _ctx.Log($"library {(force ? "rescan" : "scan")}: " + (r.Ok ? $"{r.Added} new, {r.Changed} changed, {r.Removed} gone, {r.Kept} unchanged in {r.Ms} ms" : "failed: " + r.Reason));
        _libraryRead(Answer(lib, null));
        if (WindowOpen) _h.Shell?.LibraryChanged();
    }

    // ---- thumbnails: Windows makes them (files.thumbs), Mantle keeps them -----------------------------------------------

    public Task<ThumbsAnswer> ThumbsAsync(IReadOnlyList<string> paths) => On(async () => {
        var ask = paths.Take(MaxThumbs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var got = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (_h.DataRoot is not { } root || _h.Files is not { } files) return new ThumbsAnswer(got, NoLibrary);
        string dir = Path.Combine(root, "player-thumbs");
        var need = await Task.Run(() => {
            var left = new List<(string Asked, string Path, string File)>();
            foreach (string asked in ask) {
                got[asked] = null;
                if (RealFile(asked) is not { } p) continue;
                try {
                    string file = Path.Combine(dir, PlayerSaved.KeyOf(p + "|" + PlayerLibrary.Ms(File.GetLastWriteTimeUtc(p))) + ".png");
                    if (File.Exists(file)) got[asked] = file; else left.Add((asked, p, file));
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* no picture for this one */ }
            }
            return left;
        }).ConfigureAwait(true);
        if (need.Count == 0) return new(got, null);
        var items = new JsonArray(need.Select(n => (JsonNode?)new JsonObject { ["path"] = n.Path }).ToArray());
        PlatformReply r = await _ctx.Platform.CallAsync("files.thumbs", new JsonObject { ["items"] = items, ["px"] = ThumbPx, ["mode"] = "thumb" }, ThumbWait).ConfigureAwait(true);
        if (!r.Ok) return new(got, $"Windows did not make the thumbnails ({r.Error})");
        var pictures = new List<(string Asked, string File, string Data)>();
        if (r.Result is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("results", out JsonElement rows) && rows.ValueKind == JsonValueKind.Array) {
            int i = 0;
            foreach (JsonElement row in rows.EnumerateArray()) {
                if (i >= need.Count) break;
                var n = need[i++];
                if (row.ValueKind != JsonValueKind.Object || Str(row, "kind") == "icon" || Str(row, "png") is not { Length: > 0 } png) continue;   // a file type's icon is not a picture of the film
                pictures.Add((n.Asked, n.File, png));
            }
        }
        long turn = ++_thumbs;
        string? why = await Task.Run(() => {
            if (pictures.Count == 0) return null;
            string? bad = files.EnsureFolder(dir);
            foreach (var p in pictures) {
                if (bad is not null) break;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(p.Data); } catch (FormatException) { continue; }
                string? w = files.WriteAtomic(p.File, bytes, p.File + "." + turn + ".tmp");
                if (w is null) got[p.Asked] = p.File; else bad = w;
            }
            return bad;
        }).ConfigureAwait(true);
        if (why is not null) _ctx.Log("a thumbnail could not be saved: " + why);
        return new(got, why is null ? null : "The thumbnails could not be saved");
    });
    static string? Str(JsonElement o, string key) => o.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // ---- the rest of Windows ------------------------------------------------------------------------------------------

    /// Its folder in Mantle Files with the file selected; File Explorer when Files is off, and it says so.
    public Task<ShellAnswer> RevealAsync(string path) => On(async () => {
        string? p = await Task.Run(() => RealFile(path)).ConfigureAwait(true);
        if (p is null) return new ShellAnswer(false, FileGone);
        if (_ctx.Flags.Test) return new(true, TestReveal);
        string? why = _h.ShowInFiles is null ? NoFiles : await _h.ShowInFiles(p).ConfigureAwait(true);
        if (why is null) return new(true, null);
        string? bad = _h.Explorer is null ? "File Explorer is not set up" : await _h.Explorer(p).ConfigureAwait(true);
        return bad is null ? new(true, FilesWords(why)) : new(false, "the folder did not open: " + bad);
    });

    /// What the player says when File Explorer stood in: Files is off, or it would not and why.
    public static string FilesWords(string why) => why is FilesFeature.OffWords or FilesFeature.StoppedWords or NoFiles ? FilesOff
        : "opened in File Explorer: Mantle Files did not open" + (why.Length > 0 ? $" ({why})" : "");

    public Task<ShellAnswer> OpenWithAsync(string path) => On(async () => {
        string? p = await Task.Run(() => RealFile(path)).ConfigureAwait(true);
        if (p is null) return new ShellAnswer(false, FileGone);
        if (_ctx.Flags.Test) return new(true, TestOpenWith);
        PlatformReply r = await _ctx.Platform.CallAsync("files.openwithdialog", new JsonObject { ["path"] = p, ["owner"] = _h.Owner?.Invoke() ?? "0" }, OpenWithWait).ConfigureAwait(true);
        return r.Ok ? new(true, null) : new(false, $"Windows' Open with did not open ({r.Error})");
    });

    /// Mantle is stopping it (switched off, or closing): the last places are written, a running scan ends.
    internal async Task StopAsync()
    {
        if (_stopped) return;
        _stop.Cancel();
        await WindowClosedAsync().ConfigureAwait(true);
        _stopped = true;
        _pending.Clear();
    }
}
