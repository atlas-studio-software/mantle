using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Player;
using Mantle.Core.Tests.Features;

namespace Mantle.Core.Tests;

/// A player with made-up files: nothing is read, played or shown. Every call is written down.
sealed class PlayerKit : IPlayerBackend, IPlayerEngine, IPlayerWindow
{
    public readonly ManualTime Time = new();
    public readonly PlayerModel M;
    public readonly List<string> Calls = [];
    public PlayerPart Seen;

    public PlayerState State = new();
    public SavedQueue? Queue;
    public List<Playlist> Lists = [];
    public List<PlayerLoad> Pending = [];
    public bool Test;
    public Exception? BootFails;
    public string? SaveFails, WindowFails;
    public Dictionary<string, PrepareAnswer> Files = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TaskCompletionSource<PrepareAnswer>> Slow = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SubtitleText> Subs = [];
    public LibraryAnswer Lib = new(LibraryView.Empty, false, ["Music", "Videos"]);
    public Func<string?, LibraryAnswer>? LibFor;
    public OpenAnswer Opened = new(null, null);
    public ShellAnswer Shell = new(true, null);

    public PlayerKit()
    {
        M = new(this, this, this, HostClock.Inline(Time), new Random(7));
        M.Changed += p => Seen |= p;
    }

    public static string V(string name) => @"C:\Made up\Films\" + name + ".mp4";
    public static string A(string name) => @"C:\Made up\Songs\" + name + ".mp3";

    public async Task<PlayerKit> Start(params string[] items)
    {
        if (items.Length > 0) Pending.Add(new(items));
        await M.StartAsync();
        return this;
    }

    public static PreparedFile File(string path, ResumePlace? resume = null, MediaTags? tags = null, Verdict? verdict = null, IReadOnlyList<SubtitleFile>? subs = null, IReadOnlyList<MediaTrack>? tracks = null)
    {
        string kind = PlayerFormats.KindOf(path)!;
        tracks ??= kind == "video" ? [new(TrackType.Video, "h264", "avc1"), new(TrackType.Audio, "aac", "mp4a")] : [new(TrackType.Audio, "mp3", "mp3")];
        return new(path, PlayerModel.BaseName(path), "Songs", kind, 100, new("mp4", tracks, null, null), verdict ?? new(PlayState.Play, null, null), subs ?? [], null, resume, tags, null);
    }
    public void Put(PreparedFile f) => Files[f.Path] = new(f, null);

    public int Token;
    public string? Path;
    /// The engine opened it: its length and sound tracks are known.
    public PlayerKit Open(double duration = 100, params SoundTrack[] sounds) { M.EngineOpened(Token, duration, sounds); return this; }
    public PlayerKit At(double t) { M.EnginePosition(Token, t); return this; }
    public int Count(string start) => Calls.Count(c => c.StartsWith(start, StringComparison.Ordinal));
    public string? Last(string start) => Calls.LastOrDefault(c => c.StartsWith(start, StringComparison.Ordinal));
    public PlayerKit Wait(double seconds) { Time.Advance(TimeSpan.FromSeconds(seconds)); return this; }
    void Did(string s) => Calls.Add(s);
    static string N(double d) => d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    // engine: it obeys at once and says so
    public void Load(int token, string path) { Token = token; Path = path; Did("load " + PlayerModel.Stem(path)); }
    public void LoadSilent(int token, string path, bool picture) { Token = token; Path = path; Did("silent " + PlayerModel.Stem(path) + (picture ? " picture" : "")); }
    public void Unload() { Path = null; Did("unload"); }
    public void Play() { Did("play"); M.EnginePlaying(Token, true); }
    public void Pause() { Did("pause"); M.EnginePlaying(Token, false); }
    public void Seek(double s) => Did("seek " + N(s));
    public void SetVolume(double v, bool m) => Did("volume " + N(v) + (m ? " muted" : ""));
    public void SetSpeed(double s) => Did("speed " + N(s));
    public void PickSound(int i) => Did("sound " + i);

    // window
    public string? SetFull(bool on) { Did("full " + on); return WindowFails; }
    public string? SetMini(bool on, bool video) { Did("mini " + on + (video ? " video" : " audio")); return WindowFails; }
    public string? Minimize() { Did("min"); return WindowFails; }
    public string? ToggleMaximize() { Did("max"); return WindowFails; }
    public void Close() => Did("close");
    public void PickFiles() => Did("pick files");
    public void FocusSearch() => Did("focus search");

    // the rest of Mantle
    public Task<PlayerBoot> BootAsync() => BootFails is null ? Task.FromResult(new PlayerBoot(State, Queue, Lists, Pending, Test)) : Task.FromException<PlayerBoot>(BootFails);
    public Task<PrepareAnswer> PrepareAsync(string path) => Slow.TryGetValue(path, out var s) ? s.Task : Task.FromResult(Files.TryGetValue(path, out var a) ? a : new(File(path), null));
    public Task<SubtitleText> SubtitleAsync(string path) => Task.FromResult(Subs[path]);
    public Task<string?> SavePlaceAsync(string path, double at, double duration, bool now) { Did("place " + PlayerModel.Stem(path) + " " + N(at) + "/" + N(duration) + (now ? " now" : "")); return Task.FromResult<string?>(null); }
    public Task<string?> SaveStateAsync(PlayerState s) { State = s; Did("state"); return Task.FromResult(SaveFails); }
    public Task<string?> SaveQueueAsync(IReadOnlyList<string> items, int index) { Queue = new(items, index); Did("queue " + items.Count + "@" + index); return Task.FromResult(SaveFails); }
    public Task<IReadOnlyList<Playlist>> PlaylistsAsync() => Task.FromResult<IReadOnlyList<Playlist>>(Lists.ToArray());
    public Task<(Playlist? Saved, string? Reason)> SavePlaylistAsync(string name, IReadOnlyList<string> items)
    {
        if (SaveFails is not null) return Task.FromResult<(Playlist?, string?)>((null, SaveFails));
        var p = new Playlist("p" + Lists.Count, name, items, 1); Lists.Add(p); return Task.FromResult<(Playlist?, string?)>((p, null));
    }
    public Task<(Playlist? Gone, string? Reason)> DeletePlaylistAsync(string id)
    {
        var p = Lists.FirstOrDefault(x => x.Id == id); if (p is not null) Lists.Remove(p);
        return Task.FromResult<(Playlist?, string?)>((p, p is null ? "that playlist is already gone" : null));
    }
    public Task<string?> RestorePlaylistAsync(Playlist p) { Lists.Add(p); return Task.FromResult<string?>(null); }
    public Task<LibraryAnswer> LibraryAsync(string? q) { Did("library " + (q ?? "-")); return Task.FromResult(LibFor?.Invoke(q) ?? Lib); }
    public Task<(LibraryAnswer? Library, string? Reason)> RescanAsync() { Did("rescan"); return Task.FromResult<(LibraryAnswer?, string?)>((Lib with { Scanning = true }, null)); }
    public Task<ThumbsAnswer> ThumbsAsync(IReadOnlyList<string> paths)
    {
        Did("thumbs " + paths.Count);
        return Task.FromResult(new ThumbsAnswer(paths.Skip(1).ToDictionary(p => p, p => (string?)(p + ".png")), "Windows did not make the thumbnails (1 of them)"));
    }
    public Task<OpenAnswer> OpenAsync(IReadOnlyList<string> paths, bool add) { Did("open " + paths.Count + (add ? " add" : "")); return Task.FromResult(Opened); }
    public Task<ShellAnswer> RevealAsync(string path) { Did("reveal " + PlayerModel.Stem(path)); return Task.FromResult(Shell); }
    public Task<ShellAnswer> OpenWithAsync(string path) { Did("openwith " + PlayerModel.Stem(path)); return Task.FromResult(Shell); }
}
