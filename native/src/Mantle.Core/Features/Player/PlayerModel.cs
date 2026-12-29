using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Player;

/// <summary>Mantle Player without its window: the queue, what plays, the controls, the library and every word on
/// screen. One per window, used only on that window's thread. The window paints from the properties, repaints the
/// parts <see cref="Changed"/> names, and calls the methods; it decides nothing itself.</summary>
public sealed partial class PlayerModel
{
    public const string Name = "Mantle Player";
    static readonly TimeSpan SaveWait = TimeSpan.FromMilliseconds(400);
    const long PlaceEveryMs = 5000;

    readonly IPlayerBackend _back;
    readonly IPlayerEngine _engine;
    readonly IPlayerWindow _window;
    readonly HostClock _clock;
    readonly Random _random;

    readonly List<string> _items = [];
    List<int>? _order;
    int _gen;
    bool _closed, _started, _opened, _wantPlay, _failed;
    long _placeAt;
    IDisposable? _queueSave, _stateSave;
    readonly List<PlayerLoad> _early = [];

    public PlayerModel(IPlayerBackend back, IPlayerEngine engine, IPlayerWindow window, HostClock clock, Random? random = null)
    {
        _back = back; _engine = engine; _window = window; _clock = clock; _random = random ?? Random.Shared;
    }

    public event Action<PlayerPart>? Changed;
    void Raise(PlayerPart p) { if (!_closed && p != PlayerPart.None) Changed?.Invoke(p); }

    // ---- what it holds ----------------------------------------------------------------------------------------

    /// <summary>A test copy: never publishes to Windows' media controls.</summary>
    public bool Test { get; private set; }
    public bool Started => _started;
    public PlayerState State { get; private set; } = new();
    public IReadOnlyList<string> Items => _items;
    public int Index { get; private set; } = -1;
    public string? CurrentPath => Index >= 0 && Index < _items.Count ? _items[Index] : null;
    /// <summary>The file that is loaded; null while one is being read.</summary>
    public PreparedFile? Current { get; private set; }
    /// <summary>A file was picked and is still being read or opened.</summary>
    public bool Loading { get; private set; }
    public CantPlay? Cant { get; private set; }
    /// <summary>A line about the file that does play (its sound can't, say). The user can close it.</summary>
    public string? Notice { get; private set; }
    public double Position { get; private set; }
    public double Duration { get; private set; }
    public bool Playing { get; private set; }
    public bool Ended { get; private set; }

    public static string Stem(string path) { string n = BaseName(path); int dot = n.LastIndexOf('.'); return dot > 0 ? n[..dot] : n; }
    public static string BaseName(string path) { int i = path.LastIndexOfAny(['\\', '/']); return path[(i + 1)..]; }

    // ---- starting and closing -----------------------------------------------------------------------------------

    /// <summary>Once, when the window is up: what was saved, then what was asked for before it opened.</summary>
    public async Task StartAsync()
    {
        PlayerBoot b;
        try { b = await _back.BootAsync(); }
        catch (Exception e) when (e is not OutOfMemoryException) {
            if (_closed) return;
            Cant = new("Mantle Player did not start", Plain(e), false, false, false);
            Raise(PlayerPart.Now);
            return;
        }
        if (_closed) return;
        _started = true;
        Test = b.Test; State = b.State; Playlists = b.Playlists;
        _engine.SetVolume(State.Volume, State.Muted);
        _engine.SetSpeed(State.Speed);
        var loads = b.Pending.Concat(_early).Where(l => l.Items.Count > 0).ToList();
        _early.Clear();
        if (loads.Count == 0 && b.Queue is { } q) {
            _items.AddRange(q.Items);
            View = PlayerView.Now;
            _ = PlayAtAsync(q.Index, false);
        } else {
            foreach (var l in loads) Load(l);
            if (loads.Count == 0) View = ViewOf(State.View) is { } v and not PlayerView.Now ? v : PlayerView.Songs;
        }
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Queue | PlayerPart.View | PlayerPart.Playlists);
        await RefreshLibraryAsync();
    }

    /// <summary>The window is going: the place in the file, the queue and the settings are written, everything stops.
    /// Wait for it (with a limit) before the window lets go of its thread.</summary>
    public async Task CloseAsync()
    {
        if (_closed) return;
        var last = new List<Task<string?>>();
        if (PlaceNow(false) is { } p) last.Add(_back.SavePlaceAsync(p.Path, p.At, p.Duration, true));
        if (_queueSave is not null) { _queueSave.Dispose(); last.Add(_back.SaveQueueAsync(_items.ToArray(), Math.Max(0, Index))); }
        if (_stateSave is not null) { _stateSave.Dispose(); last.Add(_back.SaveStateAsync(State)); }
        _closed = true; _gen++;
        _toastTimer?.Dispose(); _searchTimer?.Dispose(); _idleTimer?.Dispose(); _thumbTimer?.Dispose();
        Playing = false;
        _engine.Unload();
        try { await Task.WhenAll(last); } catch (Exception e) when (e is not OutOfMemoryException) { /* the feature logs what it could not write */ }
    }

    static string Plain(Exception e) => e is TimeoutException ? "Mantle did not answer" : "something went wrong inside Mantle";

    // ---- putting files in -----------------------------------------------------------------------------------------

    /// <summary>Files from anywhere: a click in the library, a drop, or Mantle (Files, the launcher, a command line).</summary>
    public void Load(PlayerLoad l)
    {
        if (_closed || l.Items.Count == 0) return;
        if (!_started) { _early.Add(l); return; }
        _order = null;
        if (l.Add && _items.Count > 0) {
            int at = _items.Count;
            _items.AddRange(l.Items.Take(PlayerSaved.MaxItems - _items.Count));
            int added = _items.Count - at;
            QueueChanged();
            if (added == 0) { Say("The play queue is full (" + PlayerSaved.MaxItems + " items)", warn: true); return; }
            Say("Added " + added + " to the play queue");
            if (Index < 0) _ = PlayAtAsync(at);
            return;
        }
        SavePlace(true);   // while Items still names the file it belongs to
        _items.Clear();
        _items.AddRange(l.Items.Take(PlayerSaved.MaxItems));
        SetView(PlayerView.Now);
        _ = PlayAtAsync(Math.Clamp(l.Index, 0, _items.Count - 1));
    }

    /// <summary>Paths the user dropped or picked. Mantle checks them (and queues the folder of a single one).</summary>
    public async Task OpenAsync(IReadOnlyList<string> paths, bool add)
    {
        if (paths.Count == 0) { Say("Those can't be opened: drop files from a folder on this PC", warn: true); return; }
        OpenAnswer a;
        try { a = await _back.OpenAsync(paths, add); }
        catch (Exception e) when (e is not OutOfMemoryException) { a = new(null, Plain(e)); }
        if (_closed) return;
        if (a.Load is { } l) Load(l); else Say(a.Reason ?? "They did not open", warn: true);
    }

    /// <summary>Play a list from one place in it; shuffle null leaves shuffle as it is.</summary>
    public void PlayList(IReadOnlyList<string> paths, int index, bool? shuffle = null)
    {
        if (paths.Count == 0) return;
        if (shuffle is { } s) SetShuffle(s, false);
        Load(new(paths, shuffle == true ? _random.Next(paths.Count) : index));
    }

    // ---- playing one ------------------------------------------------------------------------------------------------

    public async Task PlayAtAsync(int i, bool autoplay = true)
    {
        if (_closed || i < 0 || i >= _items.Count) return;
        int gen = ++_gen;
        SavePlace(true);          // the old item's spot, under its own name
        Unload();
        Index = i; Loading = true; _wantPlay = autoplay;
        string path = _items[i];
        QueueChanged();
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Position | PlayerPart.Notice | PlayerPart.Subtitle | PlayerPart.Session);

        PrepareAnswer a;
        try { a = await _back.PrepareAsync(path); }
        catch (Exception e) when (e is not OutOfMemoryException) { a = new(null, Plain(e)); }
        if (_closed || gen != _gen) return;      // a newer pick won

        if (a.File is not { } f) { Fail(BaseName(path), a.Reason ?? "it could not be read", false); return; }
        Current = f;
        if (f.Verdict.State == PlayState.No) { Fail(f.Name, f.Verdict.Reason ?? "it could not be read", true, f.Verdict.Way); return; }
        Notice = f.Verdict.Reason ?? f.SubtitlesReason;
        _engine.SetVolume(State.Volume, State.Muted);
        _engine.Load(gen, f.Path);
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Notice | PlayerPart.Session);
        await LoadSubtitlesAsync(f, gen);
    }

    void Unload()
    {
        bool had = Current is not null || Loading;
        Current = null; Cant = null; Notice = null; Loading = false;
        _opened = false; _failed = false; _wantPlay = false; Playing = false; Ended = false; Position = 0; Duration = 0;
        Sounds = []; Sound = 0;
        _silent = false; _rejoin = null;
        _subs.Clear(); SubtitleChoice = -1; SubtitleLine = null;
        CloseMenu();
        if (had) _engine.Unload();
        IdleArm();
    }

    void Fail(string name, string reason, bool exists, string? way = null)
    {
        _failed = true; Loading = false; Playing = false; _wantPlay = false; Notice = null;
        Cant = new("Can't play " + name, way is null ? reason : reason + ". " + way + ".", exists, exists, _items.Count > 1);
        IdleArm();
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Notice | PlayerPart.Session);
    }

    /// <summary>Nothing playing, nothing loaded. The queue stays as it is.</summary>
    void StopAll()
    {
        _gen++;
        SavePlace(true);
        Unload();
        Index = -1;
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Position | PlayerPart.Notice | PlayerPart.Subtitle | PlayerPart.Session);
    }

    public void DismissNotice() { if (Notice is null) return; Notice = null; Raise(PlayerPart.Notice); }

    // ---- the engine answers -------------------------------------------------------------------------------------------

    bool _silent;            // this file was opened again without sound: once per file, never a second time
    double? _rejoin;         // where it was when the sound device went

    bool Mine(int token) => !_closed && token == _gen && Current is not null && !_failed;

    public void EngineOpened(int token, double duration, IReadOnlyList<SoundTrack> sounds)
    {
        if (!Mine(token) || _opened) return;
        _opened = true; Loading = false;
        Duration = Real(duration); Sounds = _silent ? [] : sounds; Sound = 0;
        if (_silent) Notice = Notice is null ? PlayerVerdict.RunsSilent : Notice + ". " + PlayerVerdict.RunsSilent;
        _engine.SetSpeed(State.Speed);
        if (_rejoin is { } at) {
            Position = at > 0 && Duration > at ? at : 0;
            if (Position > 0) _engine.Seek(Position);
        }
        else if (Current!.Resume is { } r && r.At > 0 && Duration > r.At) {
            string path = Current.Path;
            Position = r.At;
            _engine.Seek(r.At);
            Say("Resumed at " + PlayerFormats.Clock(r.At), "Start over", () => {
                if (_closed) return;
                if (Current?.Path == path) SeekTo(0);
                Forget(_back.SavePlaceAsync(path, 0, r.Duration > 0 ? r.Duration : 1, true));
            });
        }
        _placeAt = _clock.NowMs;
        if (_wantPlay) _engine.Play();
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Position | PlayerPart.Session | (_silent ? PlayerPart.Notice : PlayerPart.None));
    }

    static double Real(double d) => double.IsFinite(d) && d > 0 ? d : 0;

    /// <summary>The length became known, or changed (a file still being written).</summary>
    public void EngineDuration(int token, double duration)
    {
        if (!Mine(token) || !_opened || Real(duration) == Duration) return;
        Duration = Real(duration);
        Raise(PlayerPart.Position | PlayerPart.Session);
    }

    public void EnginePosition(int token, double seconds)
    {
        if (!Mine(token) || !_opened || !double.IsFinite(seconds)) return;
        Position = Math.Max(0, seconds);
        if (Playing && _clock.NowMs - _placeAt > PlaceEveryMs) SavePlace(false);
        Raise(PlayerPart.Position | SubtitleStep());
    }

    public void EnginePlaying(int token, bool playing)
    {
        if (!Mine(token) || !_opened || playing == Playing) return;
        Playing = playing; _wantPlay = playing;
        if (playing) { Ended = false; _placeAt = _clock.NowMs; } else if (!Ended) SavePlace(true);
        IdleArm();
        Raise(PlayerPart.Transport | PlayerPart.Session);
    }

    public void EngineEnded(int token)
    {
        if (!Mine(token) || !_opened || Ended) return;
        if (Duration > 0) Position = Duration;
        Ended = true; Playing = false; _wantPlay = false;
        SavePlace(true);
        IdleArm();
        Raise(PlayerPart.Transport | PlayerPart.Position | PlayerPart.Session);
        Next(true);
    }

    /// <summary>Code: Windows' MediaPlayerError number (1 stopped, 2 network, 3 decode, 4 not supported), or PlayerVerdict.NoSoundDevice.</summary>
    public void EngineFailed(int token, int code, string? message)
    {
        if (!Mine(token)) return;
        SavePlace(true);
        if (code == PlayerVerdict.NoSoundDevice && !_silent) { WithoutSound(token); return; }
        // it did not open without sound either: what is missing is still the device, unless the file itself went away
        if (_silent && !_opened && code != 2) code = PlayerVerdict.NoSoundDevice;
        Fail(Current!.Name, PlayerVerdict.ErrorWords(code, message, Current.Probe), true, PlayerVerdict.WayOut(code));
    }

    /// Nothing is wrong with the file, so it opens once more without its sound, at the place it had, and starts if it was playing.
    void WithoutSound(int token)
    {
        _rejoin = _opened ? Position : null;
        _silent = true; _opened = false; Loading = true; Playing = false; Ended = false;
        CloseMenu();
        var probe = Current!.Probe;
        _engine.LoadSilent(token, Current.Path, Current.IsVideo && (probe.HasVideo || probe.Tracks.Count == 0));
        IdleArm();
        Raise(PlayerPart.Now | PlayerPart.Transport | PlayerPart.Session);
    }

    // ---- ways out of a file that can't play -----------------------------------------------------------------------------

    public Task OpenWithAsync() => ShellAsync(_back.OpenWithAsync, "Pick an app in the Windows window", "Open with did not open");
    public Task ShowInFilesAsync() => ShellAsync(_back.RevealAsync, null, "It could not be shown");
    async Task ShellAsync(Func<string, Task<ShellAnswer>> call, string? done, string failed)
    {
        if ((Current?.Path ?? CurrentPath) is not { } p) return;
        ShellAnswer a;
        try { a = await call(p); } catch (Exception e) when (e is not OutOfMemoryException) { a = new(false, Plain(e)); }
        if (_closed) return;
        if (!a.Ok) Say(a.Reason ?? failed, warn: true); else if ((a.Reason ?? done) is { } w) Say(w);
    }
    public void Skip() => Next(false);

    // ---- saving ------------------------------------------------------------------------------------------------------------

    /// The PREPARED file's place, never the queue's: while a new item is being read the queue already names the next.
    (string Path, double At, double Duration)? PlaceNow(bool ended) =>
        Current is { } c && _opened && Duration > 0 ? (c.Path, ended ? Duration : Math.Min(Position, Duration), Duration) : null;

    void SavePlace(bool now)
    {
        if (PlaceNow(Ended) is not { } p) return;
        _placeAt = _clock.NowMs;
        Forget(_back.SavePlaceAsync(p.Path, p.At, p.Duration, now));
    }

    void QueueChanged()
    {
        _queueSave ??= _clock.Later(SaveWait, () => { _queueSave = null; if (!_closed) Report(_back.SaveQueueAsync(_items.ToArray(), Math.Max(0, Index))); });
        Raise(PlayerPart.Queue | PlayerPart.Transport);
    }

    void SetState(PlayerState s)
    {
        if (s == State) return;
        State = s;
        _stateSave ??= _clock.Later(SaveWait, () => { _stateSave = null; if (!_closed) Report(_back.SaveStateAsync(State)); });
    }

    string? _saveSaid;
    /// A save that fails is said once per reason, not at every change.
    async void Report(Task<string?> save)
    {
        string? why;
        try { why = await save; } catch (Exception e) when (e is not OutOfMemoryException) { why = Plain(e); }
        if (_closed) return;
        if (why is not null && why != _saveSaid) Say(why, warn: true);
        _saveSaid = why;
    }
    void Forget(Task<string?> save) => Report(save);
}
