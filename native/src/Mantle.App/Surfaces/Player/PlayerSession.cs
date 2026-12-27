using System;
using System.Runtime.InteropServices;
using Mantle.App.Shell;
using Mantle.Core.Features.Player;
using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Mantle.App.Surfaces.Player;

/// <summary>What Windows' media overlay, the lock screen and the media keys see: the model's session facts, one per window. It is
/// made when something first plays and goes with the window. A test copy has none (the model gives it no facts).</summary>
internal sealed class PlayerSession
{
    readonly IntPtr _hwnd;
    readonly DispatcherQueue _ui;
    readonly PlayerModel _m;
    readonly Action<string> _log;
    SystemMediaTransportControls? _c;
    bool _refused, _gone;
    (string, string?, string?, string?, bool)? _shown;
    double _toldAt = -10;

    public PlayerSession(IntPtr hwnd, DispatcherQueue ui, PlayerModel m, Action<string> log) { _hwnd = hwnd; _ui = ui; _m = m; _log = log; }

    public void Render()
    {
        if (_gone || _refused) return;
        SessionFacts? s = _m.Session;
        if (s is null && _c is null) return;
        try
        {
            if (_c is null)
            {
                _c = SystemMediaTransportControlsInterop.GetForWindow(_hwnd);
                _c.IsPlayEnabled = _c.IsPauseEnabled = _c.IsStopEnabled = true;
                _c.ButtonPressed += Pressed;
                _c.PlaybackPositionChangeRequested += Moved;
            }
            if (s is null || s.Play == SessionPlay.None) { if (_shown is null && !_c.IsEnabled) return; Clear(); return; }
            _c.IsEnabled = true;
            _c.IsPreviousEnabled = s.CanPrevious;
            _c.IsNextEnabled = s.CanNext;
            _c.PlaybackRate = s.Speed;
            _c.PlaybackStatus = s.Play == SessionPlay.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            var now = (s.Title, s.Artist, s.Album, s.Cover, s.Video);
            if (_shown != now) { _shown = now; _toldAt = -10; Words(s); }
            // Windows runs the clock itself between two tellings; a jump, a new file or five seconds is worth another
            if (Math.Abs(s.Position - _toldAt) < 5 && s.Play == SessionPlay.Playing) return;
            _toldAt = s.Position;
            _c.UpdateTimelineProperties(new() {
                StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, Position = TimeSpan.FromSeconds(Math.Max(0, s.Position)),
                EndTime = TimeSpan.FromSeconds(Math.Max(0, s.Duration)), MaxSeekTime = TimeSpan.FromSeconds(Math.Max(0, s.Duration)),
            });
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or InvalidCastException)
        {
            _refused = true;
            _log($"session: Windows' media controls are not there for this window ({e.GetType().Name} 0x{e.HResult:X8}); the player works without them");
        }
    }

    void Words(SessionFacts s)
    {
        var u = _c!.DisplayUpdater;
        u.ClearAll();
        u.Type = s.Video ? MediaPlaybackType.Video : MediaPlaybackType.Music;
        if (s.Video) { u.VideoProperties.Title = s.Title; u.VideoProperties.Subtitle = s.Artist ?? ""; }
        else { u.MusicProperties.Title = s.Title; u.MusicProperties.Artist = s.Artist ?? ""; u.MusicProperties.AlbumTitle = s.Album ?? ""; }
        u.Update();
        if (s.Cover is { Length: > 0 } c) Cover(c);
    }

    async void Cover(string path)
    {
        try
        {
            StorageFile f = await StorageFile.GetFileFromPathAsync(path);
            _ui.PostUi("player.cover", () => {
                if (_gone || _c is null || _shown?.Item4 != path) return;
                _c.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromFile(f);
                _c.DisplayUpdater.Update();
            });
        }
        catch (Exception e) when (e is System.IO.IOException or COMException or UnauthorizedAccessException or ArgumentException) { _log($"session: a cover was not shown ({e.GetType().Name})"); }
    }

    void Pressed(SystemMediaTransportControls c, SystemMediaTransportControlsButtonPressedEventArgs a)
    {
        var b = a.Button;
        _ui.PostUi("player.mediakey", () => {
            if (_gone) return;
            switch (b)
            {
                case SystemMediaTransportControlsButton.Play: _m.PlayPause(true); break;
                case SystemMediaTransportControlsButton.Pause: _m.PlayPause(false); break;
                case SystemMediaTransportControlsButton.Stop: _m.Stop(); break;
                case SystemMediaTransportControlsButton.Next: _m.Next(); break;
                case SystemMediaTransportControlsButton.Previous: _m.Previous(); break;
            }
        });
    }
    void Moved(SystemMediaTransportControls c, PlaybackPositionChangeRequestedEventArgs a)
    {
        double to = a.RequestedPlaybackPosition.TotalSeconds;
        _ui.PostUi("player.mediaseek", () => { if (!_gone) { _toldAt = -10; _m.SeekTo(to); } });
    }

    void Clear()
    {
        _shown = null;
        _c!.PlaybackStatus = MediaPlaybackStatus.Closed;
        _c.DisplayUpdater.ClearAll();
        _c.DisplayUpdater.Update();
        _c.IsEnabled = false;
    }

    public void Close()
    {
        if (_gone) return;
        _gone = true;
        if (_c is null) return;
        try { _c.ButtonPressed -= Pressed; _c.PlaybackPositionChangeRequested -= Moved; Clear(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { _log($"session: it did not go cleanly ({e.GetType().Name})"); }
        _c = null;
    }
}
