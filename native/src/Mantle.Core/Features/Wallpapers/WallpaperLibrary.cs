using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>One wallpaper's record in library.json, as it was when asked for: a copy, so it can be read on any thread.</summary>
public sealed class WallpaperItem
{
    internal WallpaperItem(JsonObject json) => Json = json;

    internal JsonObject Json { get; }

    public string Id => Json.Str("id");
    public string Title => Json.Str("title") is { Length: > 0 } t ? t : Id;
    public string Type => Json.Str("type");
    public string Entry => Json.Str("entry");
    public string Thumb => Json.Str("thumb");
    public string Preview => Json.Str("preview");
    public string Desc => Json.Str("desc");
    public string Author => Json.Str("author");
    public string Args => Json.Str("args");
    public string Error => Json.Str("error");
    public string AddedAt => Json.Str("addedAt");
    public string OriginFrom => Json.Obj("origin").Str("from");
    public string OriginPath => Json.Obj("origin").Str("path");
    public string OriginLivelyId => Json.Obj("origin").Str("livelyId");
    /// The property values he changed (a copy).
    public JsonObject Values => JsJson.Clone(Json.Obj("values")) as JsonObject ?? new JsonObject();

    /// <summary>A new record, with its keys in Electron's order.</summary>
    internal static WallpaperItem Make(string id, string title, string type, string entry, string? thumb, string? preview, string desc,
        string author, string args, JsonObject? values, JsonObject origin, DateTimeOffset addedAt) => new(new JsonObject {
            ["id"] = id, ["title"] = title, ["type"] = type, ["entry"] = entry, ["thumb"] = Loose.OrNull(thumb), ["preview"] = Loose.OrNull(preview),
            ["desc"] = desc, ["author"] = author, ["args"] = args, ["values"] = values ?? new JsonObject(), ["origin"] = origin,
            ["addedAt"] = Iso(addedAt),
        });

    /// JavaScript's <c>toISOString()</c>.
    internal static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

/// <summary>
/// The wallpaper library: <c>&lt;data root&gt;\wallpapers\library.json</c> and one folder per wallpaper beside it, exactly as
/// Electron Mantle keeps them, so either can open the other's. Folder, clock and gate come from outside. A run that may not
/// write (the gate) still works in memory, and <see cref="SaveError"/> says why nothing was kept.
///
/// Calls are safe from any thread. Nothing here watches or polls.
/// </summary>
public sealed class WallpaperLibrary
{
    public const string FileName = "library.json";
    const string RemovedDir = ".removed", TempDir = ".adding";
    static readonly int[] RetryMs = { 50, 100, 200, 400 };

    readonly Func<DateTimeOffset> _now;
    readonly Func<string> _hex6;
    readonly Func<string, bool> _isPreset;
    JsonObject _data = Empty();
    string? _keepOut;     // why library.json on the disk must not be written over

    public WallpaperLibrary(string dir, WallpaperFiles files, Func<DateTimeOffset>? now = null, Func<string, bool>? isPreset = null, Func<string>? hex6 = null)
    {
        Dir = Path.GetFullPath(dir);
        Files = files ?? throw new ArgumentNullException(nameof(files));
        _now = now ?? (() => DateTimeOffset.Now);
        _isPreset = isPreset ?? (_ => false);
        _hex6 = hex6 ?? WallpaperIds.RandomHex6;
    }

    public string Dir { get; }
    public string File => Path.Combine(Dir, FileName);
    public string RemovedRoot => Path.Combine(Dir, RemovedDir);
    public WallpaperFiles Files { get; }
    public bool Loaded { get; private set; }
    /// "" or what was wrong with library.json, for the picker.
    public string LoadError { get; private set; } = "";
    /// "" or why the last change is only in memory.
    public string SaveError { get; private set; } = "";

    /// Held for every read and change of the record; never during a copy.
    internal object Sync { get; } = new();
    internal JsonObject Data => _data;
    internal DateTimeOffset Now() => _now();
    /// Why nothing may be added, removed or copied now (library.json could not be kept afterwards), or null.
    internal string? Blocked { get { lock (Sync) return _keepOut ?? Files.Safe.Gate.Refusal(File); } }

    static JsonObject Empty() => new() { ["version"] = 1, ["selected"] = null, ["items"] = new JsonArray(), ["removed"] = new JsonArray(), ["lively"] = null };

    /// <summary>Read library.json. A damaged one is moved aside under its own new name and said; one that is only busy is left
    /// alone, and nothing is saved over it until it could be read.</summary>
    public void Load()
    {
        lock (Sync) {
            LoadError = ""; _keepOut = null;
            string? broken = null;
            JsonObject? data = null;
            try {
                if (System.IO.File.Exists(File)) {
                    byte[] bytes;
                    using (var fs = new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                        if (fs.Length > DataFileSpec.SafetyMaxBytes) throw new InvalidDataException();
                        bytes = new byte[fs.Length];
                        fs.ReadExactly(bytes);
                    }
                    data = JsJson.Parse(JsJson.DecodeUtf8(bytes)) as JsonObject;
                    if (data.Arr("items") == null) { data = null; broken = "it has no items list"; }
                }
            } catch (JsonException e) { broken = JsonWithComments.JsonWhy(e); }
            catch (InvalidDataException) { broken = "it is far too big"; }
            catch (Exception e) {
                _keepOut = $"library.json could not be read ({Files.Why(e, "reading library.json")}), so it was left as it is and nothing is saved over it";
                LoadError = _keepOut;
            }
            if (broken != null) {
                string aside = $"{File}.broken-{_now().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}";
                string? no = Files.Safe.MoveAside(File, aside);
                if (no == null) LoadError = $"library.json could not be read ({broken}); it was moved aside to {Path.GetFileName(aside)} and the library rebuilt";
                else LoadError = _keepOut = $"library.json could not be read ({broken}). It could not be moved aside ({Files.Why(no, "moving library.json aside")}), so it was left as it is and nothing is saved over it";
            }
            _data = data ?? Empty();
            if (_data.Arr("removed") == null) _data["removed"] = new JsonArray();
            var items = _data.Arr("items")!;
            int dropped = 0;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count;) {
                // Two records with one id share one folder: only the first can be shown, removed or undone safely.
                if (items[i] is JsonObject o && WallpaperIds.Safe(o.Str("id")) && ids.Add(o.Str("id"))) i++;
                else { items.RemoveAt(i); dropped++; }
            }
            if (dropped > 0 && LoadError == "") LoadError = $"{dropped} wallpaper record{(dropped == 1 ? " was" : "s were")} damaged in library.json and left out";
            if (Selected is string s && Get(s) == null && !_isPreset(s)) _data["selected"] = null;
            Loaded = true;
        }
    }

    /// <summary>Write library.json (tmp, then rename). Null, or why it was not kept; that also stays in <see cref="SaveError"/>.</summary>
    public string? Save()
    {
        lock (Sync) {
            string? no = _keepOut ?? Files.Safe.WriteAtomic(File, JsJson.ToFileBytes(_data, 2, false), File + ".tmp", RetryMs);
            SaveError = no == null ? "" : no == _keepOut ? no : "this change was not saved: " + Files.Why(no, "saving library.json");
            return no == null ? null : SaveError;
        }
    }

    public string? Selected { get { lock (Sync) return _data.Str("selected") is { Length: > 0 } s ? s : null; } }

    public bool UserPaused { get { lock (Sync) return _data.Bool("userPaused"); } }

    public IReadOnlyList<WallpaperItem> Items
    {
        get { lock (Sync) return _data.Arr("items")!.OfType<JsonObject>().Select(Copy).ToArray(); }
    }

    public int Count { get { lock (Sync) return _data.Arr("items")!.Count; } }

    public WallpaperItem? Get(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (Sync) return Live(id) is { } o ? Copy(o) : null;
    }

    static WallpaperItem Copy(JsonObject o) => new((JsonObject)o.DeepClone());

    /// The record itself, to change it while holding <see cref="Sync"/>; keys this code does not know stay in it.
    internal JsonObject? Live(string id) => IndexOf(id) is >= 0 and var i ? (JsonObject)_data.Arr("items")![i]! : null;

    internal int IndexOf(string id)
    {
        var a = _data.Arr("items")!;
        for (int i = 0; i < a.Count; i++) if ((a[i] as JsonObject).Str("id") == id) return i;
        return -1;
    }

    /// Change the record and save it. The words when it was not kept.
    internal string? Change(Action<JsonObject> change)
    {
        lock (Sync) { change(_data); return Save(); }
    }

    public string ItemDir(string id) => Path.Combine(Dir, id);

    /// <summary>The item's own file, or null when the record names none or one outside its folder.</summary>
    public string? EntryPath(WallpaperItem item) => WallpaperIds.Safe(item.Id) ? WallpaperPaths.Resolve(ItemDir(item.Id), item.Entry) : null;

    /// <summary>The item's thumbnail when it is inside its folder and there, else null.</summary>
    public string? ThumbPath(WallpaperItem item)
        => WallpaperIds.Safe(item.Id) && WallpaperPaths.Resolve(ItemDir(item.Id), item.Thumb) is string p && System.IO.File.Exists(p) ? p : null;

    /// <summary>Can this wallpaper be shown, and if not, why. Looks at the disk each time: his files may go at any moment.</summary>
    public WallpaperHealth Health(WallpaperItem? item)
    {
        if (item == null) return WallpaperHealth.No("no such wallpaper in the library");
        if (item.Type == "") return WallpaperHealth.No(item.Json.Str("unsupported") is { Length: > 0 } u ? u : "Mantle cannot play this kind of wallpaper");
        if (!WallpaperIds.Safe(item.Id)) return WallpaperHealth.No("its record in the library is damaged");
        if (!Directory.Exists(ItemDir(item.Id))) return WallpaperHealth.No("its files were deleted from Mantle's wallpaper folder. Remove it, then add it again");
        string? entry = EntryPath(item);
        if (item.Entry != "" && entry == null) return WallpaperHealth.No("its file is outside its own folder, so Mantle will not play it");
        if (entry == null || !System.IO.File.Exists(entry))
            return WallpaperHealth.No($"its file{(entry == null ? "" : $" \"{Path.GetFileName(entry)}\"")} is missing from Mantle's wallpaper folder. Remove it, then add it again");
        return item.Error != "" ? WallpaperHealth.No(item.Error) : WallpaperHealth.Fine;
    }

    /// The first wallpaper that can be shown.
    internal WallpaperItem? FirstHealthy() => Items.FirstOrDefault(i => Health(i).Ok);

    /// <summary>An id nothing in the library and no folder on the disk has.</summary>
    public string NewId()
    {
        for (;;) {
            string id = WallpaperIds.New(_now().ToUnixTimeMilliseconds(), _hex6());
            if (Get(id) == null && !Directory.Exists(ItemDir(id))) return id;
        }
    }

    /// A free folder inside the library, for an unzip.
    internal string NewTempDir() => Path.Combine(Dir, TempDir, WallpaperIds.New(_now().ToUnixTimeMilliseconds(), _hex6()));

    /// <summary>At start: what a quit left in the undo place and in the unzip place is deleted for good. Null or why not.</summary>
    public string? PurgeLeftovers() => PurgeOne(RemovedRoot) ?? PurgeOne(Path.Combine(Dir, TempDir));

    string? PurgeOne(string dir) => Directory.Exists(dir) ? Files.RemoveFolder(dir) : null;

    /// <summary>What the player learned about an item: it cannot be shown (his words), or it can after all (null).</summary>
    public string? SetError(string id, string? error)
        => Change(_ => {
            if (Live(id) is not { } i) return;
            if (string.IsNullOrEmpty(error)) i.Remove("error");
            else i["error"] = error;
        });
}
