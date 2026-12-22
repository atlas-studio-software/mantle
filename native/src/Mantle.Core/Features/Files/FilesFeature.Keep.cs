using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

/// <summary>What Mantle Files remembers: options, pinned folders, each folder's view, the last folder and its first rows.
/// files.js:135-250 and :1556-1666.</summary>
public sealed partial class FilesFeature
{
    static readonly (string Key, bool? Bool, string? Word, string[]? Words)[] Opts =
    {
        ("showHidden", false, null, null), ("showExtensions", true, null, null), ("defaultView", null, "details", new[] { "details", "list", "grid" }),
        ("startIn", null, "last", new[] { "last", "home" }), ("searchContents", false, null, null), ("compact", false, null, null), ("checkboxes", false, null, null),
    };

    readonly Dictionary<string, JsonNode?> _pending = new(StringComparer.Ordinal);
    IDisposable? _saveTimer, _lastTimer;
    CachedList? _last;                                             // the saved last folder's first rows (files-last.json)
    string? LastPath => _h.DataRoot == null ? null : Path.Combine(_h.DataRoot, LastFile);

    /// A saved value, or one still waiting to be written.
    JsonElement Setting(string key) => _pending.TryGetValue(key, out var n) ? El(n) : _ctx.Settings.TryGet(key, out var v) ? v : default;
    bool Flag(string key, bool def) { var v = Setting(key); return v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && def); }
    string Choice(string key, params string[] words) { var v = Setting(key); return v.ValueKind == JsonValueKind.String && words.Contains(v.GetString()) ? v.GetString()! : words[0]; }
    string? LastSaved() { var v = Setting("lastFolder"); return v.ValueKind == JsonValueKind.String ? v.GetString() : null; }

    JsonObject OptionsJson()
    {
        var o = new JsonObject();
        foreach (var x in Opts) o[x.Key] = x.Bool is { } b ? Flag(x.Key, b) : Choice(x.Key, x.Words!);
        return o;
    }

    void SaveLater(string key, JsonNode? value)
    {
        _pending[key] = value;
        _saveTimer ??= _clock.Later(TimeSpan.FromMilliseconds(SaveMs), () => _ = FlushSavesAsync());
    }
    async Task FlushSavesAsync()
    {
        _saveTimer?.Dispose(); _saveTimer = null;
        foreach (var (key, value) in _pending.ToArray())
        {
            var w = await _ctx.Settings.SetAsync(key, value?.DeepClone()).ConfigureAwait(true);
            if (!w.Ok) _ctx.Log($"settings: \"{key}\" not saved ({w.Reason})");
            if (_pending.TryGetValue(key, out var now) && ReferenceEquals(now, value)) _pending.Remove(key);     // not one that came in meanwhile
        }
    }

    // ---- pinned folders ---------------------------------------------------------------------------------------------

    List<string> Pins()
    {
        var v = Setting("pins");
        if (v.ValueKind == JsonValueKind.Array)
            return v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? FilesPaths.Real(x.GetString()) : FilesPaths.Real(Str(x, "path"))).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxPins).ToList();
        return new[] { "Desktop", "Downloads", "Documents", "Pictures" }.Select(n => FilesPaths.Join(_home, n)).Where(p => KindNow(p) == FilesPaths.Kind.Dir).ToList();
    }
    JsonArray PinRows() => new(Pins().Select(p => (JsonNode)new JsonObject
    {
        ["path"] = p, ["label"] = _names.GetValueOrDefault(p.ToLowerInvariant()) ?? FilesPaths.Name(p), ["d"] = 1, ["missing"] = !MayBlock(p) && _disk.Kind(p) == FilesPaths.Kind.Gone,
    }).ToArray());

    void KeepCommands()
    {
        Cmd("pin", async (a, _) =>
        {
            if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("only a folder can be pinned");
            bool on = !IsFalse(a, "on");
            if (on && KindNow(p) != FilesPaths.Kind.Dir) return No("only a folder can be pinned");
            var l = Pins();
            bool have = l.Any(x => FilesPaths.Same(x, p));
            if (on && !have) { if (l.Count >= MaxPins) return No("100 folders are pinned already; unpin one first"); l.Add(p); }
            else if (!on) l.RemoveAll(x => FilesPaths.Same(x, p));
            var w = await _ctx.Settings.SetAsync("pins", Words(l)).ConfigureAwait(true);
            if (!w.Ok) return No($"the pin was not saved: {w.Reason}");
            ToAll("files.pins", new JsonObject { ["pins"] = PinRows() });
            return Yes(new JsonObject { ["pins"] = PinRows() });
        });
        Cmd("setview", (a, _) =>
        {
            if (FilesPaths.Norm(Str(a, "path")) is not { } p) return V(No("no folder given"));
            Get(a, "view", out var view);
            SaveLater("views", FilesViews.Put(Setting("views"), p, view, Now()));
            return V(Yes(new JsonObject { ["view"] = FilesViews.Get(Setting("views"), p) }));
        });
        Cmd("setopt", async (a, _) =>
        {
            string key = Str(a, "key") ?? "";
            var x = Opts.FirstOrDefault(o => o.Key == key);
            if (x.Key == null) return No("unknown Mantle Files option");
            JsonNode value;
            if (x.Bool != null) value = Is(a, "value");
            else if (Str(a, "value") is { } word && x.Words!.Contains(word)) value = word;
            else return No(key == "defaultView" ? "the view must be details, list or grid" : "start in must be last or home");
            var w = await _ctx.Settings.SetAsync(key, value).ConfigureAwait(true);
            if (!w.Ok) return No($"the setting was not saved: {w.Reason}");
            ToAll("files.opts", new JsonObject { ["options"] = OptionsJson() });
            return Yes(new JsonObject { ["options"] = OptionsJson() });
        });
        Cmd("tabs", TabsAsync);
    }

    /// <summary>The window's tabs, after every change. Its watchers of closed tabs go, and the folder on show becomes the last
    /// folder, checked off the host thread; only the window's newest report may save.</summary>
    async ValueTask<CommandResult> TabsAsync(JsonElement a, Win w)
    {
        var paths = new List<string>();
        var keep = new HashSet<string>(StringComparer.Ordinal);
        bool ids = false;
        foreach (var t in Rows(a, "tabs").Take(MaxTabs))
        {
            string? p = FilesPaths.Norm(t.ValueKind == JsonValueKind.String ? t.GetString() : Str(t, "path"));
            if (p == null) continue;
            paths.Add(p);
            if (t.ValueKind == JsonValueKind.Object) { ids = true; keep.Add(TabKey(w.Key, TabId(t))); }
        }
        if (paths.Count == 0) return No("no tabs given");
        w.Tabs = paths;
        w.Active = Math.Clamp((int)(Num(a, "active") ?? 0), 0, paths.Count - 1);
        int seq = ++w.TabsSeq;
        if (ids) foreach (string k in _watchers.Keys.Where(k => k.StartsWith(w.Key + "|", StringComparison.Ordinal) && !keep.Contains(k)).ToArray()) Unwatch(k);
        string at = paths[w.Active];
        var kind = FilesPaths.IsVirtual(at) ? FilesPaths.Kind.Dir : await Task.Run(() => _disk.Kind(at)).ConfigureAwait(true);
        if (_stopped || !_wins.ContainsKey(w.Key) || w.TabsSeq != seq) return Yes();
        string? save = FilesPaths.FolderToSave(at, kind);
        if (save != null && !FilesPaths.Same(save, LastSaved())) SaveLater("lastFolder", save);
        if (save != null && !FilesPaths.IsVirtual(save)) CacheLast(save);
        return Yes();
    }

    // ---- the last folder's first rows, so the first window of a run draws at once -----------------------------------

    CachedList? CachedFor(string p)
    {
        var best = _last != null && FilesPaths.Same(_last.Path, p) ? _last : null;
        foreach (var l in _lists) if (FilesPaths.Same(l.Path, p) && (best == null || l.At > best.At)) best = l;
        return best;
    }

    void CacheLast(string p)
    {
        if (_lists.FirstOrDefault(l => FilesPaths.Same(l.Path, p)) is not { } best || best == _last) return;
        _last = best;
        if (LastPath == null || _lastTimer != null) return;
        _lastTimer = _clock.Later(TimeSpan.FromMilliseconds(LastWriteMs), () => { _lastTimer = null; _ = WriteLastAsync(); });
    }

    async Task WriteLastAsync()
    {
        if (_last is not { } l || LastPath is not { } to) return;
        var o = l.Json(null);
        o.Remove("view");
        o["v"] = 1;
        string text = o.ToJsonString();
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllText(to + ".tmp", text, new UTF8Encoding(false));
                File.Move(to + ".tmp", to, true);
            }).ConfigureAwait(true);
        }
        catch (Exception e) { _ctx.Log($"last folder: its first rows were not kept ({e.GetType().Name}); the next start lists it fresh"); }
    }

    void LoadLast() { if (LastPath is { } from) _loading = LoadLastAsync(from); }
    Task _loading = Task.CompletedTask;
    internal Task Loaded => _loading;
    async Task LoadLastAsync(string from)
    {
        CachedList? l = null;
        string? why = null;
        await Task.Run(() =>
        {
            try
            {
                if (!File.Exists(from)) return;
                using var d = JsonDocument.Parse(File.ReadAllText(from));
                var r = d.RootElement;
                if (Num(r, "v") != 1 || FilesPaths.Norm(Str(r, "path")) is not { } p) return;
                var items = Rows(r, "items").Where(x => x.ValueKind == JsonValueKind.Object).Take(LastKeep).Select(x => x.Clone()).ToList();
                l = new CachedList { Path = p, Items = items, Count = (int)Math.Clamp(Num(r, "count") ?? items.Count, 0, int.MaxValue), At = (long)(Num(r, "at") ?? 0) };
            }
            catch (Exception e) { why = e.GetType().Name; }
        }).ConfigureAwait(true);
        if (why != null) _ctx.Log($"last folder: its first rows could not be read ({why}); the first open lists it fresh");
        if (!_stopped) _last ??= l;
    }
}
