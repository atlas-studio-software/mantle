using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.Core.Features.Player;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.Devices;
using Windows.Media.Playback;
using Windows.Storage;

namespace Mantle.App.Surfaces.Player;

/// <summary>
/// The player's engine: Windows' own MediaPlayer, one per file. A file's answers carry the token it was loaded with and arrive
/// on the window's thread; the player of a file that was let go of says nothing more. Letting go closes the file, so it can be
/// moved or deleted the moment the window closes. A test copy is always silent.
/// On a PC with no sound device Windows' player refuses a file for its sound, so the model asks for it once more without: a film
/// with no sound track picked, and a song, which has nothing else in it, on a <see cref="SilentRun"/> instead of a player.
/// </summary>
internal sealed class PlayerEngine : IPlayerEngine
{
    sealed class Deck
    {
        public required int Token;
        public MediaPlayer? Player;                                          // one of these two
        public SilentRun? Run;
        public DispatcherQueueTimer? Tick;                                   // the run's; going only while it plays
        public MediaPlaybackItem? Item;
        public bool Silent;
        public volatile bool Gone;
        public bool Told;
        public double Last = -10;
    }

    readonly DispatcherQueue _ui;
    readonly Action<string> _log;
    readonly bool _test;
    Deck? _deck;
    int _token;
    double _volume = 1, _speed = 1;
    bool _muted, _closed;

    public PlayerEngine(DispatcherQueue ui, Action<string> log, bool test) { _ui = ui; _log = log; _test = test; }

    /// Who hears the answers. Set once, before the first load.
    public PlayerModel Model { get; set; } = null!;
    /// The player to draw, or null: nothing is loaded.
    public Action<MediaPlayer?>? Shown;
    /// Nobody sees the window: the place is told once a second instead of as often as Windows says it.
    public bool Hidden { get; set; }

    enum With { Sound, PictureOnly, Nothing }

    public void Load(int token, string path) => Open(token, path, With.Sound);
    public void LoadSilent(int token, string path, bool picture) => Open(token, path, picture ? With.PictureOnly : With.Nothing);

    async void Open(int token, string path, With how)
    {
        Drop();
        _token = token;
        if (_closed) return;
        MediaSource? early = null;                                           // read before there is a deck to let go of it
        try
        {
            StorageFile f = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
            if (_closed || token != _token) return;                          // another file was asked for meanwhile
            if (how != With.Sound)
            {
                _log("engine: once more without sound (" + (how == With.PictureOnly ? "picture" : "song") + ")");
                early = MediaSource.CreateFromStorageFile(f);
                await early.OpenAsync();                                     // the tracks and the length are read before anything plays
                if (_closed || token != _token) return;
            }
            if (how == With.Nothing)
            {
                RunSilent(token, early!.Duration is { } t ? Seconds(t) : 0);
                return;
            }
            var p = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media };
            p.CommandManager.IsEnabled = false;                              // the media overlay is PlayerSession's: one per window
            Deck d = _deck = new Deck { Token = token, Player = p, Silent = how == With.PictureOnly };
            Levels(d);
            Listen(d, p);
            d.Item = new MediaPlaybackItem(early ?? MediaSource.CreateFromStorageFile(f));
            early = null;                                                    // the deck's now
            if (d.Silent)
            {
                d.Item.AudioTracksChanged += (item, _) => NoTrack(item);
                NoTrack(d.Item);
            }
            p.Source = d.Item;
            Shown?.Invoke(p);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            _log($"engine: a file did not open ({e.GetType().Name} 0x{e.HResult:X8})");
            if (_closed || token != _token) return;
            Drop();
            // not there, or no right to read it: "could not be read"; anything else: not one Windows can play
            Model.EngineFailed(token, e is IOException or UnauthorizedAccessException ? 2 : 4, null);
        }
        finally { Close(early); }
    }

    void Close(MediaSource? s)
    {
        if (s == null) return;
        try { s.Dispose(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { _log($"engine: a file was not let go of cleanly ({e.GetType().Name} 0x{e.HResult:X8})"); }
    }

    /// No sound track picked. Windows lets the picked track be changed at any time; that -1 is "none" and keeps it from asking for a sound
    /// device is not written down. If it is not so, the file fails as before and the model shows its card. On any thread.
    void NoTrack(MediaPlaybackItem item)
    {
        try { if (item.AudioTracks.Count > 0 && item.AudioTracks.SelectedIndex != -1) item.AudioTracks.SelectedIndex = -1; }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException) { _log($"engine: the sound track stayed picked ({e.GetType().Name} 0x{e.HResult:X8})"); }
    }

    /// A song nobody can hear. The file is only read for its length and let go of; from here on it is a clock.
    void RunSilent(int token, double length)
    {
        if (length <= 0) { _log("engine: a song's length was not read"); Model.EngineFailed(token, 4, null); return; }
        Deck d = _deck = new Deck { Token = token, Silent = true, Run = new SilentRun(static () => Environment.TickCount64, length) };
        d.Tick = _ui.CreateTimer();
        d.Tick.Interval = Beat;
        d.Tick.Tick += (t, _) => {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (d.Gone || _closed || d.Run is not { } r) { t.Stop(); return; }
            if (t.Interval != Beat) t.Interval = Beat;
            if (!r.AtEnd) { d.Last = r.At; Model.EnginePosition(d.Token, d.Last); return; }
            t.Stop(); r.Pause();
            Model.EngineEnded(d.Token);
        };
        d.Told = true;
        Speed(d);
        Model.EngineOpened(token, length, []);
    }
    /// As often as Windows tells the place of a file it plays, or once a second when nobody sees the window.
    TimeSpan Beat => TimeSpan.FromMilliseconds(Hidden ? 1000 : 250);

    void Go(Deck d, bool play)
    {
        if (d.Run is not { } r) { if (play) d.Player!.Play(); else d.Player!.Pause(); return; }
        if (play) { r.Play(); d.Tick!.Interval = Beat; d.Tick.Start(); } else { r.Pause(); d.Tick!.Stop(); }
        Tell(d, "state", () => Model.EnginePlaying(d.Token, r.Playing));
    }

    void Listen(Deck d, MediaPlayer p)
    {
        p.MediaOpened += (s, _) => Tell(d, "opened", () => {
            d.Told = true;
            var sounds = new List<SoundTrack>();
            if (!d.Silent && d.Item is { } item) foreach (var t in item.AudioTracks) sounds.Add(new(t.Label is { Length: > 0 } l ? l : t.Name is { Length: > 0 } n ? n : null, t.Language is { Length: > 0 } g ? g : null));
            Speed(d);                                                        // Windows forgets the speed with each file
            Model.EngineOpened(d.Token, Seconds(p.PlaybackSession.NaturalDuration), sounds);
        });
        p.MediaEnded += (_, _) => Tell(d, "ended", () => Model.EngineEnded(d.Token));
        p.MediaFailed += (_, a) => {
            int code = a.Error switch { MediaPlayerError.Aborted => 1, MediaPlayerError.NetworkError => 2, MediaPlayerError.SourceNotSupported => 4, _ => 3 };
            int hr = a.ExtendedErrorCode?.HResult ?? 0;
            if (NoSoundDevice(hr)) code = PlayerVerdict.NoSoundDevice;
            Tell(d, "failed", () => {
                _log($"engine: failed ({code}, 0x{hr:X8})");
                Model.EngineFailed(d.Token, code, null);
            });
        };
        p.PlaybackSession.PlaybackStateChanged += (s, _) => {
            MediaPlaybackState st;
            try { st = s.PlaybackState; } catch (Exception e) when (e is COMException or ObjectDisposedException) { return; }
            if (st is MediaPlaybackState.Playing or MediaPlaybackState.Paused) Tell(d, "state", () => Model.EnginePlaying(d.Token, st == MediaPlaybackState.Playing));
        };
        p.PlaybackSession.NaturalDurationChanged += (s, _) => Tell(d, "length", () => { if (d.Told) Model.EngineDuration(d.Token, Seconds(p.PlaybackSession.NaturalDuration)); });
        // Windows says the place about four times a second while it plays and not at all while it is paused: no timer of ours.
        p.PlaybackSession.PositionChanged += (s, _) => Tell(d, "place", () => {
            if (!d.Told) return;
            double at = Seconds(p.PlaybackSession.Position);
            if (Hidden && Math.Abs(at - d.Last) < 1) return;
            d.Last = at;
            Model.EnginePosition(d.Token, at);
        });
    }

    void Tell(Deck d, string what, Action say)
    {
        if (d.Gone) return;
        _ui.PostUi("player." + what, () => {
            if (d.Gone || _closed) return;
            try { say(); }
            catch (Exception e) when (e is COMException or ObjectDisposedException) { _log($"engine: {what} was not read ({e.GetType().Name} 0x{e.HResult:X8})"); }
        });
    }

    /// Windows calls a PC with nothing to play sound on "not supported", as if the file were at fault. These are its errors for an output
    /// that could not be made (0xC00D36FA, said for a picture too), found (0xC00D4E84) or kept (0xC00D4E86), so the devices are asked as well.
    bool NoSoundDevice(int hr)
    {
        if ((uint)hr is not (0xC00D36FA or 0xC00D4E84 or 0xC00D4E86)) return false;
        try { return string.IsNullOrEmpty(MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default)); }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidOperationException) { _log($"engine: the sound devices were not read ({e.GetType().Name} 0x{e.HResult:X8})"); return false; }
    }

    static double Seconds(TimeSpan t) => t <= TimeSpan.Zero || t == TimeSpan.MaxValue ? 0 : t.TotalSeconds;

    public void Unload() { _token = 0; Drop(); }

    public void Play() => Do("play", d => Go(d, true));
    public void Pause() => Do("pause", d => Go(d, false));
    public void Seek(double seconds) => Do("seek", d => {
        d.Last = seconds;
        if (d.Run is { } r) r.Seek(seconds); else d.Player!.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, seconds));
    });
    public void SetVolume(double volume, bool muted) { _volume = Math.Clamp(volume, 0, 1); _muted = muted; Do("volume", Levels); }
    public void SetSpeed(double speed) { _speed = speed; Do("speed", Speed); }
    public void PickSound(int i) => Do("sound", d => { if (!d.Silent && d.Item is { } m && i >= 0 && i < m.AudioTracks.Count) m.AudioTracks.SelectedIndex = i; });

    /// The place right now, for the moment between two of Windows' own tellings when a subtitle changes, or the window is seen again.
    public void TellPlace() => Do("place", d => { if (d.Told) { d.Last = d.Run is { } r ? r.At : Seconds(d.Player!.PlaybackSession.Position); Model.EnginePosition(d.Token, d.Last); } });

    void Levels(Deck d) { if (d.Player is not { } p) return; p.Volume = _volume; p.IsMuted = _muted || _test; }
    void Speed(Deck d)
    {
        if (d.Run is { } r) r.Speed(_speed);
        else if (d.Player is { } p && p.PlaybackSession.PlaybackRate != _speed) p.PlaybackSession.PlaybackRate = _speed;
    }

    void Do(string what, Action<Deck> act)
    {
        if (_deck is not { } d) return;
        try { act(d); }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { _log($"engine: {what} was refused ({e.GetType().Name} 0x{e.HResult:X8})"); }
    }

    /// Lets go of the file. The picture is taken off the window first; the closing itself can take a moment, so not on the window's thread.
    void Drop()
    {
        if (_deck is not { } d) return;
        _deck = null;
        d.Gone = true;
        d.Tick?.Stop();
        Shown?.Invoke(null);
        if (d.Player is not { } p) return;                                   // a silent song holds no file
        _ending = Task.WhenAll(_ending, Task.Run(() => {
            try
            {
                p.Pause();
                p.Source = null;
                d.Item?.Source.Dispose();
                p.Dispose();
            }
            catch (Exception e) when (e is COMException or InvalidOperationException) { _log($"engine: a file was not let go of cleanly ({e.GetType().Name} 0x{e.HResult:X8})"); }
        }));
    }
    Task _ending = Task.CompletedTask;

    /// Done once no file is held any more.
    public Task CloseAsync() { _closed = true; Unload(); return _ending; }
}
