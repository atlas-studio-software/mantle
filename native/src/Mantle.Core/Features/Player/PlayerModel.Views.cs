using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Player;

// What is on screen: the views, the queue and playlists, the library and search, toasts, the one dialog.
public sealed partial class PlayerModel
{
    // ---- views ----

    public PlayerView View { get; private set; } = PlayerView.Songs;
    public MusicTab Tab { get; private set; }
    static PlayerView? ViewOf(string? s) => s switch {
        "now" => PlayerView.Now, "songs" or "albums" or "artists" => PlayerView.Songs, "videos" => PlayerView.Videos,
        "playlists" => PlayerView.Playlists, "queue" => PlayerView.Queue, _ => null,
    };
    public static string ViewWord(PlayerView v) => v switch {
        PlayerView.Songs => "songs", PlayerView.Videos => "videos", PlayerView.Playlists => "playlists", PlayerView.Queue => "queue", _ => "now",
    };
    public static string ViewName(PlayerView v) => v switch {
        PlayerView.Songs => "Music", PlayerView.Videos => "Videos", PlayerView.Playlists => "Playlists", PlayerView.Queue => "Play queue", _ => "Now playing",
    };

    /// <summary>The rail was used: the view is remembered for the next start (Now playing is not).</summary>
    public void Go(PlayerView v)
    {
        SetView(v);
        if (v != PlayerView.Now) SetState(State with { View = ViewWord(v) });
        if (v is PlayerView.Songs or PlayerView.Videos && Library is null) _ = RefreshLibraryAsync();
        if (v == PlayerView.Playlists) _ = RefreshPlaylistsAsync();
    }
    void SetView(PlayerView v)
    {
        if (v == View) return;
        View = v;
        CloseMenu();
        Raise(PlayerPart.View);
    }
    public void SetTab(MusicTab t) { if (t == Tab) return; Tab = t; Raise(PlayerPart.Library | PlayerPart.View); }

    // ---- now playing ----

    public string WindowTitle => NowShown?.Title ?? Name;
    /// <summary>Null: nothing is playing.</summary>
    public NowPlaying? NowShown
    {
        get {
            if (Current is { } c) {
                var t = c.Tags;
                string title = t?.Title ?? Stem(c.Name), artist = t?.Artist ?? "Unknown artist";
                string sub = t is null ? c.Folder : Join(t.Artist, t.Album) is { Length: > 0 } s ? s : "Unknown artist";
                return new(title, sub, c.IsVideo, c.IsVideo ? null : artist, c.IsVideo ? null : Join(t?.Album, t?.Year), c.Cover);
            }
            return CurrentPath is { } p ? new(Stem(p), "", PlayerFormats.KindOf(p) != PlayerFormats.Audio, null, null, null) : null;
        }
    }
    static string Join(string? a, string? b) => string.Join(" · ", new[] { a, b }.Where(x => !string.IsNullOrEmpty(x)));
    public const string NothingPlaying = "Nothing playing";
    public static readonly EmptyState Nothing = new("Nothing is playing", "Drop video or music here, or open files", true);
    public bool ShowsNothing => NowShown is null && Cant is null;

    /// <summary>For Windows' own media controls; null: show nothing there. A test copy never shows any.</summary>
    public SessionFacts? Session
    {
        get {
            if (Test || Current is not { } c || Cant is not null) return null;
            return new(Playing ? SessionPlay.Playing : SessionPlay.Paused, c.Tags?.Title ?? Stem(c.Name), c.Tags?.Artist ?? (c.IsVideo ? Name : "Unknown artist"),
                c.Tags?.Album ?? (c.IsVideo ? c.Folder : ""), c.Cover, c.IsVideo, Math.Min(Position, Duration), Duration, State.Speed, CanPrevious, CanNext);
        }
    }

    // ---- the queue ----

    public static string KindWord(string path) => PlayerFormats.KindOf(path) == PlayerFormats.Video ? "Video" : "Music";
    public static string ItemsWord(int n) => n + (n == 1 ? " item" : " items");
    public static string SongsWord(int n) => n + (n == 1 ? " song" : " songs");
    public static readonly EmptyState QueueEmpty = new("The play queue is empty", "Play something from Music or Videos, or drop files here", false);

    /// <summary>Taking out the one that plays goes to the next in its place, playing only if it was playing.</summary>
    public void RemoveAt(int i)
    {
        if (i < 0 || i >= _items.Count) return;
        string p = _items[i];
        bool current = i == Index, played = ShowsPause;
        if (current) SavePlace(true);
        _items.RemoveAt(i); _order = null;
        if (i < Index) Index--;
        if (current) { if (_items.Count > 0) _ = PlayAtAsync(Math.Min(i, _items.Count - 1), played); else StopAll(); }
        QueueChanged();
        Say("Removed " + Stem(p), "Undo", () => {
            int at = Math.Min(i, _items.Count);
            _items.Insert(at, p); _order = null;
            if (Index >= at) Index++;
            QueueChanged();
        });
    }

    public void ClearQueue()
    {
        if (_items.Count == 0) return;
        var was = _items.ToArray(); int at = Index;
        StopAll();
        _items.Clear(); _order = null;
        QueueChanged();
        Raise(PlayerPart.Now);
        Say("Cleared the play queue", "Undo", () => {
            // what was put in since the clear stays, after what came back
            var since = _items.ToArray(); int now = Index;
            _items.Clear(); _items.AddRange(was.Concat(since).Take(PlayerSaved.MaxItems)); _order = null;
            if (now >= 0) Index = Math.Min(now + was.Length, _items.Count - 1);
            QueueChanged();
            if (now < 0 && at >= 0) _ = PlayAtAsync(at, false);
        });
    }

    // ---- playlists ----

    public IReadOnlyList<Playlist> Playlists { get; private set; } = [];
    /// <summary>The one that is open; null: the list of them.</summary>
    public Playlist? OpenedPlaylist { get; private set; }
    public string PlaylistsHead => OpenedPlaylist?.Name ?? "Playlists";
    public const string PlaylistEmpty = "This playlist is empty", PlaylistsBack = "All playlists";
    public static readonly EmptyState NoPlaylists = new("No playlists yet", "Play some songs or videos, then save the play queue as a playlist", false);

    public async Task RefreshPlaylistsAsync()
    {
        try { var all = await _back.PlaylistsAsync(); if (_closed) return; Playlists = all; }
        catch (Exception e) when (e is not OutOfMemoryException) { Say("The playlists could not be read: " + Plain(e), warn: true); return; }
        if (OpenedPlaylist is { } o) OpenedPlaylist = Playlists.FirstOrDefault(p => p.Id == o.Id);
        Raise(PlayerPart.Playlists);
    }
    public void OpenPlaylist(string id)
    {
        if (Playlists.FirstOrDefault(p => p.Id == id) is not { } p) { Say("That playlist is gone", warn: true); return; }
        OpenedPlaylist = p; Raise(PlayerPart.Playlists);
    }
    public void ClosePlaylist() { if (OpenedPlaylist is null) return; OpenedPlaylist = null; Raise(PlayerPart.Playlists); }
    public void PlayPlaylist(int at = 0) { if (OpenedPlaylist is { } p) PlayList(p.Items, at); }
    public async Task DeletePlaylistAsync()
    {
        if (OpenedPlaylist is not { } p) return;
        var (gone, why) = await Try(_back.DeletePlaylistAsync(p.Id));
        if (_closed) return;
        if (gone is null) { Say(why ?? "It was not deleted", warn: true); return; }
        OpenedPlaylist = null;
        await RefreshPlaylistsAsync();
        Say("Deleted “" + p.Name + "”", "Undo", async () => {
            string? no;
            try { no = await _back.RestorePlaylistAsync(gone); } catch (Exception e) when (e is not OutOfMemoryException) { no = Plain(e); }
            if (_closed) return;
            if (no is not null) Say(no, warn: true);
            await RefreshPlaylistsAsync();
        });
    }
    static async Task<(Playlist?, string?)> Try(Task<(Playlist?, string?)> t)
    {
        try { return await t; } catch (Exception e) when (e is not OutOfMemoryException) { return (null, Plain(e)); }
    }

    // ---- the one dialog: a name for the playlist ----

    public bool SaveDialog { get; private set; }
    public const string SaveDialogHead = "Save as playlist", SaveDialogHint = "Playlist name";
    public void AskSave() { if (_items.Count == 0 || SaveDialog) return; SaveDialog = true; Raise(PlayerPart.Dialog); }
    public void CancelSave() { if (!SaveDialog) return; SaveDialog = false; Raise(PlayerPart.Dialog); }
    /// <summary>False: there is no name yet, so the dialog stays.</summary>
    public async Task<bool> SaveQueueAsAsync(string? name)
    {
        string n = PlayerSaved.NameOf(name);
        if (n.Length == 0) return false;
        CancelSave();
        var (saved, why) = await Try(_back.SavePlaylistAsync(n, _items.ToArray()));
        if (_closed) return true;
        if (saved is null) { Say(why ?? "It was not saved", warn: true); return true; }
        Say("Saved “" + saved.Name + "” (" + saved.Count + ")");
        await RefreshPlaylistsAsync();
        return true;
    }

    // ---- the library and search ----

    static readonly TimeSpan SearchWait = TimeSpan.FromMilliseconds(150);
    IDisposable? _searchTimer;
    int _libraryAsk;
    /// <summary>Null until it was read once.</summary>
    public LibraryAnswer? Library { get; private set; }
    public string Query { get; private set; } = "";
    public bool Scanning => Library?.Scanning == true;
    public const string RescanTitle = "Read the Music and Videos folders again";
    /// <summary>The line at the top of Music and Videos: what is being read, or why something is missing.</summary>
    public string LibraryNote => Library is not { } l ? "" : l.Scanning ? "Reading your " + string.Join(" and ", l.Roots) + (l.Roots.Count == 1 ? " folder…" : " folders…") : l.View.Reason ?? _thumbReason ?? "";

    public async Task RefreshLibraryAsync()
    {
        int ask = ++_libraryAsk;
        LibraryAnswer l;
        try { l = await _back.LibraryAsync(Query.Length > 0 ? Query : null); }
        catch (Exception e) when (e is not OutOfMemoryException) { l = new(LibraryView.Empty with { Reason = "the library could not be read: " + Plain(e) }, false, []); }
        if (_closed || ask != _libraryAsk) return;
        Library = l;
        Raise(PlayerPart.Library);
    }
    /// <summary>Mantle finished reading the folders.</summary>
    public void LibraryChanged() { if (_started && !_closed) _ = RefreshLibraryAsync(); }
    public async Task RescanAsync()
    {
        if (Scanning) return;
        (LibraryAnswer? Library, string? Reason) r;
        try { r = await _back.RescanAsync(); } catch (Exception e) when (e is not OutOfMemoryException) { r = (null, Plain(e)); }
        if (_closed) return;
        if (r.Library is null) { Say(r.Reason ?? "The rescan did not start", warn: true); return; }
        if (Query.Length > 0) { await RefreshLibraryAsync(); return; }
        Library = r.Library;
        Raise(PlayerPart.Library);
    }

    /// <summary>The search box changed. From another view it goes to the music, or to the videos when only those match.</summary>
    public void Search(string? text)
    {
        _searchTimer?.Dispose();
        _searchTimer = _clock.Later(SearchWait, async () => {
            if (_closed) return;
            string q = (text ?? "").Trim();
            if (q == Query) return;
            Query = q;
            Raise(PlayerPart.Search);
            await RefreshLibraryAsync();
            if (_closed || q != Query || q.Length == 0 || View is PlayerView.Songs or PlayerView.Videos) return;
            SetView(Library is { } l && l.View.Songs.Count == 0 && l.View.Videos.Count > 0 ? PlayerView.Videos : PlayerView.Songs);
        });
    }

    public EmptyState? MusicEmpty => Library is not { View.Songs.Count: 0 } l ? null
        : Query.Length > 0 ? new("No music matches “" + Query + "”", "Try fewer words", false)
        : l.Scanning ? new("Reading your music…", "Songs appear here as they are found", false)
        : new("No music yet", "Mantle Player shows the songs in your " + (l.Roots.Contains("Music") ? "Music folder" : "library folders") + ". Add some there, or open files to play them now.", true);
    public EmptyState? VideosEmpty => Library is not { View.Videos.Count: 0 } l ? null
        : Query.Length > 0 ? new("No videos match “" + Query + "”", "Try fewer words", false)
        : l.Scanning ? new("Reading your videos…", "They appear here as they are found", false)
        : new("No videos yet", "Mantle Player shows the videos in your Videos folder, Game Bar and Mantle clips included. Open files to play others.", true);

    public static string AlbumName(string? a) => a ?? "Unknown album";
    public static string ArtistName(string? a) => a ?? "Unknown artist";
    public static string Initial(string? artist) => (artist ?? "").Trim() is { Length: > 0 } a ? char.ConvertFromUtf32(char.IsSurrogatePair(a, 0) ? char.ConvertToUtf32(a, 0) : char.IsSurrogate(a[0]) ? '?' : a[0]).ToUpperInvariant() : "?";

    public bool CanPlayAll => Library is { View.Songs.Count: > 0 };
    public void PlaySong(int i) { if (Library is { } l) PlayList(l.View.Songs.Select(s => s.Path).ToArray(), i); }
    public void PlayVideo(int i) { if (Library is { } l) PlayList(l.View.Videos.Select(s => s.Path).ToArray(), i); }
    public void PlayAll(bool shuffle) { if (Library is { } l) PlayList(l.View.Songs.Select(s => s.Path).ToArray(), 0, shuffle); }
    /// <summary>The row or card for what is playing now.</summary>
    public bool IsCurrent(string path) => string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase);

    // ---- pictures for the video cards: only for cards that were on screen, 24 at a time ----

    public const int ThumbBatch = 24;
    static readonly TimeSpan ThumbWait = TimeSpan.FromMilliseconds(60);
    readonly Dictionary<string, string?> _thumbs = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _thumbAsked = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<string> _thumbQueue = new();
    IDisposable? _thumbTimer;
    string? _thumbReason;
    /// <summary>A card came into view: its picture on disk when it is known, else it is asked for.</summary>
    public string? Thumb(string path)
    {
        if (_thumbs.TryGetValue(path, out string? f)) return f;
        if (!_closed && _thumbAsked.Add(path)) { _thumbQueue.Enqueue(path); _thumbTimer ??= _clock.Later(ThumbWait, PumpThumbs); }
        return null;
    }
    async void PumpThumbs()
    {
        var batch = new List<string>();
        while (batch.Count < ThumbBatch && _thumbQueue.TryDequeue(out string? p)) batch.Add(p);
        if (_closed || batch.Count == 0) { _thumbTimer = null; return; }
        ThumbsAnswer a;
        try { a = await _back.ThumbsAsync(batch); } catch (Exception e) when (e is not OutOfMemoryException) { a = new(new Dictionary<string, string?>(), "Windows did not make the thumbnails (" + Plain(e) + ")"); }
        if (_closed) return;
        foreach (string p in batch) _thumbs[p] = a.Files.TryGetValue(p, out string? f) ? f : null;
        _thumbTimer = _thumbQueue.Count > 0 ? _clock.Later(ThumbWait, PumpThumbs) : null;
        bool said = _thumbReason is null && a.Reason is not null;
        _thumbReason ??= a.Reason;
        Raise(PlayerPart.Thumbs | (said ? PlayerPart.Library : PlayerPart.None));
    }

    // ---- toasts: one at a time ----

    IDisposable? _toastTimer;
    Action? _toastDo;
    public PlayerToast? Toast { get; private set; }
    public static readonly TimeSpan ToastTime = TimeSpan.FromSeconds(4.5), ToastTimeWithAction = TimeSpan.FromSeconds(7);
    void Say(string text, string? action = null, Action? run = null, bool warn = false)
    {
        if (_closed) return;
        _toastTimer?.Dispose();
        Toast = new(char.ToUpperInvariant(text[0]) + text[1..], action, warn); _toastDo = run;
        _toastTimer = _clock.Later(action is null ? ToastTime : ToastTimeWithAction, DismissToast);
        Raise(PlayerPart.Toast);
    }
    public void DismissToast() { _toastTimer?.Dispose(); _toastTimer = null; if (Toast is null) return; Toast = null; _toastDo = null; Raise(PlayerPart.Toast); }
    public void ToastAction() { var run = _toastDo; DismissToast(); if (!_closed) run?.Invoke(); }

    // ---- dropping files ----

    /// <summary>The words over the window while files are held over it; null: nothing is.</summary>
    public string? DropText { get; private set; }
    public void DragOver(bool shift) { string t = shift ? "Drop to add to the play queue" : "Drop to play"; if (t == DropText) return; DropText = t; Raise(PlayerPart.Drop); }
    public void DragLeave() { if (DropText is null) return; DropText = null; Raise(PlayerPart.Drop); }
    public Task DropAsync(IReadOnlyList<string> paths, bool shift) { DragLeave(); return OpenAsync(paths, shift); }
}
