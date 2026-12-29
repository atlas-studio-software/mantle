using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Player;

// What the player's window and the player's feature say to each other. The window owns one PlayerModel, gives it an
// IPlayerEngine (Windows' media player) and an IPlayerWindow (itself), and takes the IPlayerBackend from
// PlayerFeature.Current. Everything here is plain data: no WinRT, no control.

/// <summary>What changed, so a window repaints only that part.</summary>
[Flags]
public enum PlayerPart
{
    None = 0, Now = 1, Transport = 2, Position = 4, Queue = 8, Library = 16, Playlists = 32, View = 64, Toast = 128, Notice = 256,
    Menu = 512, Window = 1024, Subtitle = 2048, Dialog = 4096, Session = 8192, Search = 16384, Drop = 32768, Thumbs = 65536,
}

public enum PlayerView { Now, Songs, Videos, Playlists, Queue }
public enum MusicTab { Songs, Albums, Artists }

/// <summary>A sound track as Windows names it.</summary>
public sealed record SoundTrack(string? Label, string? Language);

/// <summary>One file, read and judged: everything the window shows before it plays. Resume is set only for a video
/// and only when the option is on.</summary>
public sealed record PreparedFile(string Path, string Name, string Folder, string Kind, long Size, MediaProbe Probe, Verdict Verdict,
    IReadOnlyList<SubtitleFile> Subtitles, string? SubtitlesReason, ResumePlace? Resume, MediaTags? Tags, string? Cover)
{
    public bool IsVideo => Kind == PlayerFormats.Video;
}

/// <summary>File is null when it could not be read; Reason then says why.</summary>
public sealed record PrepareAnswer(PreparedFile? File, string? Reason);

/// <summary>Files to put in the player. Via: the way in ("Files", "the launcher"), for the log.</summary>
public sealed record PlayerLoad(IReadOnlyList<string> Items, int Index = 0, bool Add = false, string? Via = null);

public sealed record PlayerBoot(PlayerState State, SavedQueue? Queue, IReadOnlyList<Playlist> Playlists, IReadOnlyList<PlayerLoad> Pending, bool Test);
public sealed record LibraryAnswer(LibraryView View, bool Scanning, IReadOnlyList<string> Roots);
/// <summary>Files: path to its picture on disk, or null when there is none. Reason: why some are missing.</summary>
public sealed record ThumbsAnswer(IReadOnlyDictionary<string, string?> Files, string? Reason);
public sealed record OpenAnswer(PlayerLoad? Load, string? Reason);
/// <summary>Ok with a Reason: it worked another way, or was only a dry run; the words are shown.</summary>
public sealed record ShellAnswer(bool Ok, string? Reason);

/// <summary>What the player asks of the rest of Mantle. PlayerFeature is the real one; a null reason means it worked.
/// Every task may finish on another thread than the caller's: the model comes back to its own.</summary>
public interface IPlayerBackend
{
    Task<PlayerBoot> BootAsync();
    Task<PrepareAnswer> PrepareAsync(string path);
    Task<SubtitleText> SubtitleAsync(string path);
    /// <summary>Now: write it at once (a pause, a switch, a close), else within 15 seconds.</summary>
    Task<string?> SavePlaceAsync(string path, double at, double duration, bool now);
    Task<string?> SaveStateAsync(PlayerState state);
    Task<string?> SaveQueueAsync(IReadOnlyList<string> items, int index);
    Task<IReadOnlyList<Playlist>> PlaylistsAsync();
    Task<(Playlist? Saved, string? Reason)> SavePlaylistAsync(string name, IReadOnlyList<string> items);
    Task<(Playlist? Gone, string? Reason)> DeletePlaylistAsync(string id);
    Task<string?> RestorePlaylistAsync(Playlist playlist);
    Task<LibraryAnswer> LibraryAsync(string? query);
    /// <summary>Read the folders again; the answer comes at once, PlayerModel.LibraryChanged when it is done.</summary>
    Task<(LibraryAnswer? Library, string? Reason)> RescanAsync();
    Task<ThumbsAnswer> ThumbsAsync(IReadOnlyList<string> paths);
    Task<OpenAnswer> OpenAsync(IReadOnlyList<string> paths, bool add);
    Task<ShellAnswer> RevealAsync(string path);
    Task<ShellAnswer> OpenWithAsync(string path);
}

/// <summary>What plays the file. It answers through PlayerModel.Engine* with the token it was given, on the window's
/// thread; an answer for an older token is ignored, so nothing has to be unhooked in time.</summary>
public interface IPlayerEngine
{
    /// <summary>Open the file, paused. Answer with EngineOpened or EngineFailed.</summary>
    void Load(int token, string path);
    /// <summary>The same file again on a PC with no sound device: only its picture (<paramref name="picture"/>), or a song that runs unheard. Same answers.</summary>
    void LoadSilent(int token, string path, bool picture);
    void Unload();
    void Play();
    void Pause();
    void Seek(double seconds);
    void SetVolume(double volume, bool muted);
    void SetSpeed(double speed);
    void PickSound(int index);
}

/// <summary>What the player asks of its own window. Null: done; else why not, in words.</summary>
public interface IPlayerWindow
{
    string? SetFull(bool on);
    /// <summary>Mini: small, on top, in the corner (PlayerWindowRules has the sizes). Off: back where it was.</summary>
    string? SetMini(bool on, bool video);
    string? Minimize();
    string? ToggleMaximize();
    void Close();
    void PickFiles();
    void FocusSearch();
}

/// <summary>What is on: the title and the line under it, the audio page's three lines, the cover.</summary>
public sealed record NowPlaying(string Title, string Sub, bool Video, string? Artist, string? AlbumLine, string? Cover);
/// <summary>The card shown when a file can't play, with the ways out it can offer.</summary>
public sealed record CantPlay(string Title, string Reason, bool CanOpenWith, bool CanShow, bool CanSkip);
public sealed record PlayerToast(string Text, string? Action, bool Warn);
public sealed record EmptyState(string Title, string Text, bool CanOpenFiles);
public enum PlayerMenuKind { Speed, Subtitles, Sound }
public sealed record PlayerMenuItem(string Label, bool On, Action Pick);
public sealed record PlayerMenu(PlayerMenuKind Kind, string Head, IReadOnlyList<PlayerMenuItem> Items, string? Note);
public enum SessionPlay { None, Playing, Paused }
/// <summary>What Windows' own media controls are told.</summary>
public sealed record SessionFacts(SessionPlay Play, string Title, string Artist, string Album, string? Cover, bool Video, double Position, double Duration, double Speed, bool CanPrevious, bool CanNext);
/// <summary>Where the keyboard is when a key is pressed.</summary>
[Flags]
public enum KeyPlace { None = 0, Typing = 1, OnButton = 2, InMenu = 4, InList = 8, InBar = 16 }
