using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>Removes a wallpaper and can put it back for a while. Its files wait in the library's own <c>.removed</c> folder until then.</summary>
public sealed class WallpaperRemoval
{
    public static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(20);

    sealed record Undo(JsonNode Item, int Index, bool WasSelected, bool WasRemoved, string? Aside);

    readonly WallpaperLibrary _lib;
    readonly Action<TimeSpan, Action> _later;
    readonly Action<string> _log;
    readonly ConcurrentDictionary<string, Undo> _undo = new(StringComparer.Ordinal);
    readonly object _one = new();   // one removal or undo at a time

    /// <param name="later">runs something once after a while (tests run it by hand)</param>
    public WallpaperRemoval(WallpaperLibrary library, Action<string>? log = null, Action<TimeSpan, Action>? later = null)
    {
        _lib = library;
        _log = log ?? (_ => { });
        _later = later ?? new OnceTimers().After;
    }

    /// Can this one still be put back? Takes no lock, so the desktop may ask while a removal waits for it.
    public bool CanUndo(string id) => _undo.ContainsKey(id);

    /// <summary>Remove an item. When it is the one on the desktop, <paramref name="letGo"/> is called first, with the next pick
    /// already set, and must return once the desktop has closed the old file. Null or why it was not removed.</summary>
    public string? Remove(string id, Action? letGo = null)
    {
        lock (_one) {
            if (_lib.Blocked is string gate) return "it was not removed: " + gate;
            Undo u;
            JsonNode node;
            lock (_lib.Sync) {
                int index = _lib.IndexOf(id);
                if (index < 0) return $"there is no wallpaper \"{WallpaperProps.Cut(id, 64)}\" in the library (it may have just been removed)";
                var items = _lib.Data.Arr("items")!;
                node = items[index]!;
                items.RemoveAt(index);
                bool selected = _lib.Selected == id, gone = RemovedIds().Contains(id);
                if (new WallpaperItem((JsonObject)node).OriginFrom == "lively" && !gone) _lib.Data.Arr("removed")!.Add((JsonNode)JsonValue.Create(id)!);
                if (selected) _lib.Data["selected"] = _lib.FirstHealthy()?.Id;
                u = new Undo(node, index, selected, gone, null);
            }
            if (u.WasSelected) letGo?.Invoke();
            string dir = _lib.ItemDir(id);
            if (Directory.Exists(dir)) {
                string aside = Path.Combine(_lib.RemovedRoot, id + "-" + _lib.Now().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
                for (int n = 2; Directory.Exists(aside); n++) aside = $"{aside}-{n}";
                if (_lib.Files.MoveFolder(dir, aside) is string code) {
                    PutBack(u);
                    if (u.WasSelected) letGo?.Invoke();
                    _log($"remove: {id} not removed ({code})");
                    return KeptOpen(code);
                }
                u = u with { Aside = aside };
            }
            // An older undo of the same id (added again since) can never be used any more.
            if (_undo.TryRemove(id, out var old) && old.Aside != null) _lib.Files.RemoveFolder(old.Aside);
            _undo[id] = u;
            _lib.Save();
            _log($"removed {id}");
            var mine = u;
            _later(UndoTime, () => Expire(id, mine));
            return null;
        }
    }

    /// The words for files that would not move; the code is only in the log.
    static string KeptOpen(string code) => code is "EBUSY" or "EPERM" or "EACCES"
        ? "Windows kept its files open, so they could not be moved. Close anything using it and try again" : "its files could not be moved: " + WallpaperPaths.Why(code);

    string[] RemovedIds() => _lib.Data.Arr("removed")!.Select(Loose.Text).ToArray();

    void PutBack(Undo u)
    {
        lock (_lib.Sync) {
            string id = (u.Item as JsonObject).Str("id");
            var items = _lib.Data.Arr("items")!;
            if (_lib.IndexOf(id) < 0) items.Insert(Math.Min(u.Index, items.Count), u.Item);
            if (!u.WasRemoved) {
                var r = _lib.Data.Arr("removed")!;
                for (int i = r.Count - 1; i >= 0; i--) if (Loose.Text(r[i]) == id) r.RemoveAt(i);
            }
            if (u.WasSelected) _lib.Data["selected"] = id;
        }
    }

    /// <summary>Put it back where it was, with its files. Null or why not.</summary>
    public string? UndoRemove(string id)
    {
        lock (_one) {
            if (!_undo.TryGetValue(id, out var u)) return "it is too late to undo that: the wallpaper has already been deleted";
            if (_lib.Get(id) != null) return "it is already back in the library";
            if (u.Aside != null && _lib.Files.MoveFolder(u.Aside, _lib.ItemDir(id)) is string code) {
                _log($"undo: {id} not put back ({code})");
                return KeptOpen(code);
            }
            _undo.TryRemove(id, out _);
            PutBack(u);
            _log($"put back {id}");
            return _lib.Save();
        }
    }

    void Expire(string id, Undo u)
    {
        lock (_one) {
            if (!_undo.TryGetValue(id, out var now) || !ReferenceEquals(now, u)) return;
            _undo.TryRemove(id, out _);
            // Still held open: it stays in .removed and goes at the next start.
            if (u.Aside != null && _lib.Files.RemoveFolder(u.Aside) is string code) _log($"{id} is not deleted yet ({code}); it goes at the next start");
        }
    }
}

/// <summary>Runs things once after a while. A timer is held only until it has fired.</summary>
internal sealed class OnceTimers
{
    readonly HashSet<Timer> _waiting = new();

    internal int Waiting { get { lock (_waiting) return _waiting.Count; } }

    internal void After(TimeSpan wait, Action run)
    {
        Timer? timer = null;
        timer = new Timer(_ => {
            lock (_waiting) _waiting.Remove(timer!);
            timer!.Dispose();
            run();
        });
        lock (_waiting) _waiting.Add(timer);
        timer.Change(wait, Timeout.InfiniteTimeSpan);
    }
}
