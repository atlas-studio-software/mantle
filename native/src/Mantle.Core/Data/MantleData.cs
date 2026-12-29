using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Mantle.Core.Logging;
using Mantle.Core.Platform;

namespace Mantle.Core.Data;

/// Which of the watched files changed.
public enum DataFile { Theme, LocalLook, SharedLook, Features, Pins }

public sealed record DataChange(DataFile File, string Description);

/// <summary>
/// Electron Mantle's data, READ ONLY: the files the bar needs (DATA.md has the full inventory),
/// read at start and again whenever Electron changes one.
///
/// There is no method here that writes, moves or deletes anything, by design: Electron owns these
/// files (it writes them whole as tmp + rename, and moves a damaged one aside itself). Every read
/// that does not give a clean value is logged with its reason, and the defaults are used.
///
/// Watching: a FileSystemWatcher on each folder that exists (the data root, its features folder,
/// the shared look folder) carries the changes. A slow check of the five files' stamps covers an event a
/// watcher drops (a full buffer, sleep), once a minute; while one of the folders is not watched (missing, or
/// its watcher died) it runs every 5 s, and attaches the watcher when the folder is back. So a hidden bar at
/// rest is woken once a minute by this class, not every 2 s (docs/lanes/idle-compare.md).
/// Changed is raised on a thread-pool thread, once per file whose stamp moved.
/// </summary>
public sealed class MantleData : IDisposable
{
    readonly ILogSink _log;
    readonly object _gate = new();
    readonly Dictionary<DataFile, string> _files;
    readonly Dictionary<DataFile, string> _stamps = new();
    readonly Dictionary<string, IDisposable> _watchers = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);   // said once, not at every check
    ITimer? _poll;
    ITimer? _debounce;
    TimeSpan _safety, _armed;
    bool _disposed;

    /// The check behind watchers that work: nothing is late when it is, unless a watcher dropped an event.
    public static readonly TimeSpan SafetyEvery = TimeSpan.FromSeconds(60);
    /// The check while a folder has no watcher: this is what sees its files then.
    public static readonly TimeSpan UnwatchedEvery = TimeSpan.FromSeconds(5);
    static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(120);

    /// Tests: a stand-in for the folder watch (folder, a file's name or null for "look again", the watch died).
    internal Func<string, Action<string?>, Action<Exception?>, IDisposable>? WatchFolder { get; init; }
    /// How often the check ran (the unit tests' at-rest number).
    internal int Checks { get; private set; }
    /// What the check is armed with now.
    internal TimeSpan CheckEvery { get { lock (_gate) return _armed; } }

    public DataPaths Paths { get; }
    public ReadResult<ThemeSettings> Theme { get; private set; }
    public ReadResult<LocalLook> LocalLook { get; private set; }
    public ReadResult<SharedLook> SharedLook { get; private set; }
    public ReadResult<FeatureSwitches> Features { get; private set; }
    public ReadResult<PinOverlay> Pins { get; private set; }

    /// One event per file whose stamp moved (written, replaced, created or removed).
    public event Action<DataChange>? Changed;

    public MantleData(DataPaths paths, ILogSink log)
    {
        Paths = paths;
        _log = log;
        _files = new Dictionary<DataFile, string> {
            [DataFile.Theme] = Path.Combine(paths.DataRoot, Readers.ThemeFile),
            [DataFile.LocalLook] = Path.Combine(paths.DataRoot, Readers.LocalLookFile),
            [DataFile.Features] = Path.Combine(paths.DataRoot, Readers.FeaturesFile),
            [DataFile.Pins] = Path.Combine(paths.DataRoot, Readers.PinsFile),
            [DataFile.SharedLook] = Path.Combine(paths.LookSyncDir, Readers.SharedLookFile),
        };
        string none = "not read yet";
        Theme = Readers.Result(ThemeSettings.Default, ReadState.Missing, none, null, Readers.ThemeFile, "");
        LocalLook = Readers.Result(Data.LocalLook.Default, ReadState.Missing, none, null, Readers.LocalLookFile, "");
        SharedLook = Readers.Result(Data.SharedLook.None, ReadState.Missing, none, null, Readers.SharedLookFile, "");
        Features = Readers.Result(FeatureSwitches.Default, ReadState.Missing, none, null, Readers.FeaturesFile, "");
        Pins = Readers.Result(PinOverlay.Empty, ReadState.Missing, none, null, Readers.PinsFile, "");
    }

    public string PathOf(DataFile f) => _files[f];

    /// Read every file now (and log what each gave).
    public void Load()
    {
        lock (_gate) foreach (var f in _files.Keys) Reload(f);
    }

    /// The glass the bar should show: the shared look's when sync is on and look.json carries a
    /// usable one, else Mantle's own copy (look-sync.json), else the seed.
    public GlassSettings EffectiveGlass
    {
        get {
            lock (_gate) {
                if (LocalLook.Value.LookSync && SharedLook.State == ReadState.Ok && SharedLook.Value.Glass != null) return SharedLook.Value.Glass;
                return LocalLook.Value.Glass;
            }
        }
    }

    void Reload(DataFile f)
    {
        string path = _files[f];
        string stamp = ReadOnlyFile.StampOf(path);
        _stamps[f] = stamp;
        string name = f == DataFile.SharedLook ? Path.GetFileName(Paths.LookSyncDir) + "\\" + Readers.SharedLookFile : (f == DataFile.Pins ? Readers.PinsFile : Path.GetFileName(path));
        long max = f == DataFile.Theme ? Readers.ThemeMaxBytes : Readers.OtherMaxBytes;
        string? text = ReadOnlyFile.TryRead(path, max, out var st, out var why);
        string words;
        switch (f) {
            case DataFile.Theme:
                Theme = text != null ? Readers.ParseTheme(text, name, stamp) : Readers.Result(ThemeSettings.Default, st, why, null, name, stamp);
                words = "mode " + ThemeSettings.Word(Theme.Value.Mode);
                _log.Line("data: " + Theme.Describe(words));
                break;
            case DataFile.LocalLook:
                LocalLook = text != null ? Readers.ParseLocalLook(text, name, stamp) : Readers.Result(Data.LocalLook.Default, st, why, null, name, stamp);
                _log.Line("data: " + LocalLook.Describe(LocalLook.Value.ToString()));
                break;
            case DataFile.SharedLook:
                SharedLook = text != null ? Readers.ParseSharedLook(text, name, stamp) : Readers.Result(Data.SharedLook.None, st, why, null, name, stamp);
                _log.Line("data: " + SharedLook.Describe(SharedLook.State == ReadState.Ok ? SharedLook.Value.ToString() : null));
                break;
            case DataFile.Features:
                Features = text != null ? Readers.ParseFeatures(text, name, stamp) : Readers.Result(FeatureSwitches.Default, st, why, null, name, stamp);
                _log.Line("data: " + Features.Describe(Features.Value.ToString()));
                break;
            case DataFile.Pins:
                Pins = text != null ? Readers.ParsePins(text, name, stamp) : Readers.Result(PinOverlay.Empty, st, why, null, name, stamp);
                _log.Line("data: " + Pins.Describe(Pins.Value.ToString()));
                break;
        }
    }

    /// Start watching. <paramref name="poll"/>: the safety check's period (default <see cref="SafetyEvery"/>).
    public void StartWatching(TimeSpan? poll = null, TimeProvider? time = null)
    {
        lock (_gate) {
            if (_disposed || _poll != null) return;
            var clock = time ?? TimeProvider.System;
            _safety = poll ?? SafetyEvery;
            _debounce = clock.CreateTimer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _poll = clock.CreateTimer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            EnsureWatchers();
            Arm();
            _log.Line($"data: watching {_watchers.Count} of {Folders.Length} folders for Electron's changes, and checking every {_armed.TotalSeconds:0.#} s");
        }
    }

    string[] Folders => [Paths.DataRoot, Path.Combine(Paths.DataRoot, "features"), Paths.LookSyncDir];

    /// The folders that need a watcher and have none. A missing features folder is not one: the root's watcher sees it made.
    bool Unwatched()
    {
        string features = Path.Combine(Paths.DataRoot, "features");
        foreach (var dir in Folders)
            if (!_watchers.ContainsKey(dir) && !(dir == features && _watchers.ContainsKey(Paths.DataRoot) && !Directory.Exists(dir))) return true;
        return false;
    }

    /// The next check, once. Under _gate.
    void Arm()
    {
        _armed = Unwatched() && UnwatchedEvery < _safety ? UnwatchedEvery : _safety;
        _poll?.Change(_armed, Timeout.InfiniteTimeSpan);
    }

    /// One look: folders that came back get their watcher, files that moved are read, the next check is armed.
    void Look()
    {
        lock (_gate) { if (_disposed) return; Checks++; EnsureWatchers(); }
        try { CheckNow(); }
        finally { lock (_gate) { if (!_disposed) Arm(); } }
    }

    void EnsureWatchers()
    {
        foreach (var dir in Folders) {
            if (_watchers.ContainsKey(dir) || !Directory.Exists(dir)) continue;
            string d = dir;
            try { _watchers[dir] = (WatchFolder ?? Watch)(dir, Poke, e => Lost(d, e)); _refused.Remove(dir); }
            catch (Exception e) {
                if (_refused.Add(dir)) _log.Line($"data: {Path.GetFileName(dir)} cannot be watched ({PlatformWords.Kind(e)}); the check every {UnwatchedEvery.TotalSeconds:0} s still sees its changes");
            }
        }
    }

    static FileSystemWatcher Watch(string dir, Action<string?> on, Action<Exception?> lost)
    {
        var w = new FileSystemWatcher(dir) {
            IncludeSubdirectories = false,
            // DirectoryName: the features folder made after the start
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            InternalBufferSize = 16 * 1024,
        };
        FileSystemEventHandler h = (_, e) => on(e.Name);
        w.Changed += h; w.Created += h; w.Deleted += h;
        w.Renamed += (_, e) => { on(e.OldName); on(e.Name); };
        w.Error += (_, e) => lost(e.GetException());
        try { w.EnableRaisingEvents = true; } catch { w.Dispose(); throw; }
        return w;
    }

    void Lost(string dir, Exception? e)
    {
        lock (_gate) {
            if (_disposed || !_watchers.Remove(dir, out var dead)) return;
            dead.Dispose();
        }
        _log.Line($"data: the watcher on {Path.GetFileName(dir)} stopped ({(e == null ? "no reason given" : PlatformWords.Kind(e))}); it is attached again at the next check");
        Poke(null);
    }

    static readonly HashSet<string> Interesting = new(StringComparer.OrdinalIgnoreCase) {
        Readers.ThemeFile, Readers.LocalLookFile, Readers.FeaturesFile, "jumplist.json", Readers.SharedLookFile, "features",
    };

    void Poke(string? name)
    {
        if (name != null && !Interesting.Contains(Path.GetFileName(name))) return;   // tmp files, logs, other files
        lock (_gate) { if (!_disposed) _debounce?.Change(Debounce, Timeout.InfiniteTimeSpan); }
    }

    /// Compare every file's stamp with the last read, re-read the ones that moved, raise Changed.
    public void CheckNow()
    {
        var changes = new List<DataChange>();
        lock (_gate) {
            if (_disposed) return;
            foreach (var f in _files.Keys) {
                string now = ReadOnlyFile.StampOf(_files[f]);
                if (_stamps.TryGetValue(f, out var was) && was == now) continue;
                Reload(f);
                changes.Add(new DataChange(f, f switch {
                    DataFile.Theme => Theme.Describe(),
                    DataFile.LocalLook => LocalLook.Describe(),
                    DataFile.SharedLook => SharedLook.Describe(),
                    DataFile.Features => Features.Describe(),
                    _ => Pins.Describe(),
                }));
            }
        }
        foreach (var c in changes) {
            try { Changed?.Invoke(c); } catch (Exception e) { _log.Line($"data: a change handler failed on {c.File} ({PlatformWords.Kind(e)})"); }
        }
    }

    public void Dispose()
    {
        lock (_gate) {
            if (_disposed) return;
            _disposed = true;
            _poll?.Dispose();
            _debounce?.Dispose();
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }
    }
}
