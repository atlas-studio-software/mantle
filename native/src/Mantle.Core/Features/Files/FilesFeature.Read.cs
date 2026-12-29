using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

/// <summary>FilesFeature's reading half: drives, folders, properties, icons, folder sizes, folder watching, and the helper's
/// events. files.js:674-745 (routes), :641-672 (watch), :1290-1394 (the commands).</summary>
public sealed partial class FilesFeature
{
    JsonElement? _roots;
    long _rootsAt;
    Task<(bool Ok, string? Error)>? _rootsAsk;
    Dictionary<string, string> _names = new(StringComparer.Ordinal);

    sealed class Watcher { public required string Key; public required string Path; public IDisposable? On, Timer; public long Seq; public bool Dead; }
    readonly Dictionary<string, Watcher> _watchers = new(StringComparer.Ordinal);
    long _watchSeq;
    readonly Dictionary<string, JsonNode?> _icons = new(StringComparer.Ordinal), _types = new(StringComparer.Ordinal);
    internal int WatchCount => _watchers.Count;

    /// A finished listing's first rows: drawn at once when the folder opens again, then replaced by the fresh listing.
    sealed class CachedList
    {
        public required string Path;
        public required List<JsonElement> Items;
        public int Count;
        public long At;
        public JsonObject Json(JsonObject? view) => new()
        {
            ["path"] = Path, ["items"] = new JsonArray(Items.Select(i => Node(i)).ToArray()), ["count"] = Count, ["at"] = At, ["view"] = view,
        };
    }
    readonly List<CachedList> _lists = new();                      // oldest first

    // ---- the helper -------------------------------------------------------------------------------------------------

    void HelperEvents()
    {
        Route("files.items", OnItems);
        Route("files.found", (j, m) =>
        {
            j.Count += Arr(m, "items").Count;
            Push(j.Win, "files.found", new JsonObject
            {
                ["tab"] = j.Tab?.DeepClone(), ["job"] = j.Id, ["items"] = Arr(m, "items"), ["done"] = Is(m, "done"), ["count"] = Node(m, "count"), ["ms"] = Node(m, "ms"),
                ["capped"] = Is(m, "capped"), ["denied"] = Num(m, "denied") ?? 0, ["error"] = Str(m, "error"),
            });
            if (!Is(m, "done")) return;
            _jobs.Remove(j.Id);
            _ctx.Log($"search: {j.Count} found in {Now() - j.At} ms{(Is(m, "capped") ? " (capped)" : "")}");
        });
        Route("files.size", (j, m) =>
        {
            Push(j.Win, "files.size", new JsonObject
            {
                ["job"] = j.Id, ["bytes"] = Node(m, "bytes"), ["files"] = Node(m, "files"), ["dirs"] = Node(m, "dirs"), ["denied"] = Num(m, "denied") ?? 0,
                ["done"] = Is(m, "done"), ["ms"] = Node(m, "ms"), ["error"] = Str(m, "error"),
            });
            if (Is(m, "done")) _jobs.Remove(j.Id);
        });
        Route("files.progress", (j, m) =>
        {
            if (j.Op != null) Push(j.Win, "files.progress", new JsonObject
            {
                ["job"] = j.Id, ["op"] = j.Op.Op, ["done"] = Node(m, "done"), ["total"] = Node(m, "total"), ["items"] = Node(m, "items"),
                ["itemsTotal"] = Node(m, "itemsTotal"), ["item"] = Node(m, "item"),
            });
        });
        Route("files.opdone", OpDone);
        _ctx.Platform.OnReady(() =>
        {
            if (_stopped) return;
            if (!_firstReady) JobsLost();
            _firstReady = false;
            _ = ProbeAsync();
        });
    }

    void Route(string ev, Action<Job, JsonElement> fn) => _ctx.Platform.On(ev, e =>
    {
        if (!_stopped && Str(e.Body, "job") is { } id && _jobs.TryGetValue(id, out var j)) fn(j, e.Body);
    });

    /// The helper came back with none of its work: every waiting page and operation is told, none waits for ever.
    void JobsLost()
    {
        foreach (var j in _jobs.Values.ToArray())
        {
            if (j.Own != null) continue;
            if (j.Kind == "op") { OpDone(j, El(new JsonObject { ["ok"] = false, ["aborted"] = true, ["reason"] = RestartOpWords, ["results"] = new JsonArray() })); continue; }
            _jobs.Remove(j.Id);
            Push(j.Win, j.Kind == "search" ? "files.found" : j.Kind == "size" ? "files.size" : "files.items", new JsonObject
            {
                ["tab"] = j.Tab?.DeepClone(), ["job"] = j.Id, ["items"] = new JsonArray(), ["done"] = true, ["error"] = RestartWords,
            });
        }
    }

    /// Is the helper new enough to have files.* at all? An older one would leave every window empty.
    async Task ProbeAsync()
    {
        var (ok, error) = await RootsAsync(true).ConfigureAwait(true);
        if (_stopped || !_h.Window) return;
        if (!ok && error != null && error.Contains("unknown command", StringComparison.OrdinalIgnoreCase)) { _helperWhy = OldHelperWords; _ctx.Health(false, OldHelperWords); }
        else if (_helperWhy != null) { _helperWhy = null; _ctx.Health(true, Healthy); }
    }

    /// Drives and known folders; one question at a time, kept 3 s.
    async Task<(bool Ok, string? Error)> RootsAsync(bool fresh)
    {
        if (!fresh && _roots != null && Now() - _rootsAt < RootsKeepMs) return (true, null);
        var ask = _rootsAsk ??= AskRoots();
        try { return await ask.ConfigureAwait(true); }
        finally { if (_rootsAsk == ask) _rootsAsk = null; }
    }
    async Task<(bool, string?)> AskRoots()
    {
        var r = await Send("files.roots", new JsonObject(), 8000).ConfigureAwait(true);
        if (!r.Ok) return (false, r.Error);
        if (r.Result.ValueKind != JsonValueKind.Object) return (false, "Windows gave no list of drives and folders");   // yes with nothing in it
        _roots = r.Result.Clone();
        _rootsAt = Now();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        void Name(string? path, string? label) { if (FilesPaths.Norm(path) is { } p && !string.IsNullOrEmpty(label)) names[p.ToLowerInvariant()] = label; }
        foreach (var k in Rows(r.Result, "known")) Name(Str(k, "path"), Str(k, "key") is { } key ? FilesPaths.KnownLabels.GetValueOrDefault(key, key) : null);
        foreach (var d in Rows(r.Result, "drives"))
            if (Str(d, "path") is { Length: >= 2 } dp) Name(dp, Str(d, "label") is { Length: > 0 } l ? $"{l} ({dp[..2]})" : dp[..2]);
        Name(_home, FilesPaths.Name(_home));
        _names = names;
        return (true, null);
    }
    static IEnumerable<JsonElement> Rows(JsonElement a, string k) => Get(a, k, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
    JsonObject NamesJson() { var o = new JsonObject(); foreach (var (k, v) in _names) o[k] = v; return o; }

    // ---- the commands -----------------------------------------------------------------------------------------------

    static readonly Regex IconKey = new("""\A(folder|\.?[^\\/:*?"<>|\x00-\x1f]{0,64})\z""", RegexOptions.CultureInvariant);

    void ReadCommands()
    {
        Cmd("roots", async (a, _) =>
        {
            var (ok, error) = await RootsAsync(Is(a, "fresh")).ConfigureAwait(true);
            if (!ok) return No($"drives and folders could not be read: {error}", new JsonObject { ["pins"] = PinRows() });
            var o = (JsonObject)Node(_roots!.Value)!;
            o["pins"] = PinRows();
            return Yes(o);
        });
        Cmd("home", async (_, _) =>
        {
            var r = await Send("files.recent", new JsonObject { ["max"] = 40 }, 6000).ConfigureAwait(true);
            var theirs = r.Ok && Get(r.Result, "items", out var i) ? i : default;
            return Yes(new JsonObject
            {
                ["pins"] = PinRows(), ["recent"] = FilesViews.MergeRecent(new[] { Setting("recent"), theirs }, 40),
                ["recentWhy"] = r.Ok ? null : $"Windows' recent files could not be read: {r.Error}",
            });
        });
        Cmd("list", ListAsync);
        Cmd("cancel", async (a, w) =>
        {
            if (Str(a, "job") is not { } id || !_jobs.TryGetValue(id, out var j)) return Yes(new JsonObject { ["cancelled"] = false, ["reason"] = "it had already finished" });
            if (j.Win != w.Key) return No("that is running in another Mantle Files window; cancel it there");
            if (j.Own != null) { j.Own.Cancel(); return Yes(new JsonObject { ["cancelled"] = true }); }
            if (j.Op is { MayReplace: true }) return No(NoStopWords, new JsonObject { ["cancelled"] = false, ["replacing"] = true });
            var r = await Send("files.cancel", new JsonObject { ["job"] = id }, 3000).ConfigureAwait(true);
            if (!r.Ok) return No($"it could not be cancelled: {r.Error}");
            var o = Node(r.Result) as JsonObject ?? new JsonObject();
            return Yes(o);
        });
        Cmd("size", async (a, w) =>
        {
            if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("no folder given");
            var j = AddJob("size", w, null, p);
            var r = await Send("files.size", new JsonObject { ["path"] = p, ["job"] = j.Id }, 6000).ConfigureAwait(true);
            if (!r.Ok) { _jobs.Remove(j.Id); return No($"the size could not be counted: {r.Error}"); }
            return Yes(new JsonObject { ["job"] = j.Id });
        });
        Cmd("stat", async (a, _) =>
        {
            if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("no file given");
            var r = await Send("files.stat", new JsonObject { ["path"] = p }, 6000).ConfigureAwait(true);
            if (!r.Ok) return No($"its properties could not be read: {r.Error}");
            var o = Node(r.Result) as JsonObject ?? new JsonObject();
            o["location"] = FilesPaths.Parent(p);
            return Yes(o);
        });
        Cmd("icons", async (a, _) =>
        {
            int px = Num(a, "px") is { } n && n is 16 or 32 or 48 or 256 ? (int)n : 32;
            var (got, why) = await KnownAsync(_icons, Exts(a), e => $"{px}|{e}", async need =>
            {
                var r = await Send("files.icons", new JsonObject { ["exts"] = Words(need), ["px"] = px }, 8000).ConfigureAwait(true);
                return (r, "icons");
            }, v => v is JsonValue s && s.TryGetValue(out string? b64) && !string.IsNullOrEmpty(b64) ? "data:image/png;base64," + b64 : null).ConfigureAwait(true);
            var o = new JsonObject { ["icons"] = got };
            if (why != null) o["why"] = $"some icons could not be read: {why}";
            return Yes(o);
        });
        Cmd("types", async (a, _) =>
        {
            var (got, _) = await KnownAsync(_types, Exts(a), e => e, async need =>
            {
                var r = await Send("files.types", new JsonObject { ["exts"] = Words(need) }, 6000).ConfigureAwait(true);
                return (r, "types");
            }, v => v?.DeepClone()).ConfigureAwait(true);
            return Yes(new JsonObject { ["types"] = got });
        });
    }

    static List<string> Exts(JsonElement a) => Rows(a, "exts").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.ToLowerInvariant())
        .Where(x => IconKey.IsMatch(x)).Distinct().Take(200).ToList();
    static JsonArray Words(IEnumerable<string> l) => new(l.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    /// Icons and type names by extension: asked once, kept, and a miss is kept too (as null).
    static async Task<(JsonObject Got, string? Why)> KnownAsync(Dictionary<string, JsonNode?> kept, List<string> exts, Func<string, string> key,
        Func<List<string>, Task<(PlatformReply, string)>> ask, Func<JsonNode?, JsonNode?> read)
    {
        if (kept.Count > CacheMax) kept.Clear();
        var need = exts.Where(e => !kept.ContainsKey(key(e))).ToList();
        string? why = null;
        if (need.Count > 0)
        {
            var (r, field) = await ask(need).ConfigureAwait(true);
            if (r.Ok) { Get(r.Result, field, out var map); foreach (string e in need) kept[key(e)] = read(Node(map, e)); }
            else why = r.Error ?? "Windows did not say why";
        }
        var o = new JsonObject();
        foreach (string e in exts) if (kept.TryGetValue(key(e), out var v) && v != null) o[e] = v.DeepClone();
        return (o, why);
    }

    Job AddJob(string kind, Win w, JsonNode? tab, string? path)
    {
        var j = new Job { Id = NewJob(kind), Kind = kind, Win = w.Key, Tab = tab?.DeepClone(), At = Now(), Path = path };
        _jobs[j.Id] = j;
        return j;
    }

    /// <summary>A listing nobody waits for any more stops reading the disk.</summary>
    void DropLists(Func<Job, bool> which)
    {
        foreach (var j in _jobs.Values.Where(j => j.Kind == "list" && which(j)).ToArray())
        {
            j.Dropped = true;
            _jobs.Remove(j.Id);
            _ = Send("files.cancel", new JsonObject { ["job"] = j.Id }, 3000);
        }
    }

    const string MovedOnWords = "the tab went to another folder";

    async ValueTask<CommandResult> ListAsync(JsonElement a, Win w)
    {
        if (FilesPaths.Norm(Str(a, "path")) is not { } p) return No(@"that is not a folder path (try C:\ or \\server\share)");
        var tab = TabId(a);
        string mine = TabKey(w.Key, tab);
        DropLists(j => TabKey(j.Win, j.Tab) == mine);                        // the tab reads one folder at a time
        // What is dropped above is only what has a job already. One that still waits below (the drives' names, the bin) has
        // none yet, so after every wait it checks that it is still the tab's newest: else both would live, and the older one
        // could take the folder watcher.
        long turn = w.ListSeq[mine] = w.ListSeq.GetValueOrDefault(mine) + 1;
        bool Old() => w.ListSeq[mine] != turn;
        if (_roots == null)
        {
            // The drives' names (for the path bar) are worth at most 150 ms; a listing never waits longer for them.
            var late = new TaskCompletionSource();
            using (_clock.Later(TimeSpan.FromMilliseconds(RootsWaitMs), () => late.TrySetResult())) await Task.WhenAny(RootsAsync(false), late.Task).ConfigureAwait(true);
            if (!_wins.ContainsKey(w.Key)) return No(GoneWords);
            if (Old()) return No(MovedOnWords);
        }
        var o = new JsonObject
        {
            ["path"] = p, ["parent"] = FilesPaths.Parent(p), ["view"] = FilesViews.Get(Setting("views"), p),
            ["crumbs"] = new JsonArray(FilesPaths.Crumbs(p, _names).Select(c => (JsonNode)new JsonObject { ["label"] = c.Label, ["path"] = c.Path }).ToArray()),
        };
        void Take(JsonElement from, params string[] keys) { foreach (string k in keys) o[k] = Node(from, k); }
        if (p is FilesPaths.ThisPc or FilesPaths.Network)
        {
            var (ok, error) = await RootsAsync(true).ConfigureAwait(true);
            if (!ok) return No($"drives could not be read: {error}");
            if (Old()) return No(MovedOnWords);
            Unwatch(TabKey(w.Key, tab));
            Take(_roots!.Value, "drives", "known", "network");
            return Yes(o);
        }
        if (p == FilesPaths.Recycle)
        {
            var r = await Send("files.recycle.list", new JsonObject(), 15000).ConfigureAwait(true);
            if (!r.Ok) return No($"the Recycle Bin could not be read: {r.Error}");
            if (Old()) return No(MovedOnWords);
            Unwatch(TabKey(w.Key, tab));
            o["recycle"] = Arr(r.Result, "items");
            Take(r.Result, "count", "bytes");
            return Yes(o);
        }
        if (p == FilesPaths.Home) { Unwatch(TabKey(w.Key, tab)); return Yes(o); }
        var j = AddJob("list", w, tab, p);
        j.Keep = new List<JsonElement>();
        // Watched before it is read, so a change meanwhile is not missed. A drive that may not answer is watched after:
        // starting the watcher there can take as long as the drive does.
        bool first = _disk.Local(p);
        string? why = first ? Watch(w.Key, tab, p) : null;
        var s = await Send("files.list", new JsonObject { ["path"] = p, ["job"] = j.Id }, 6000).ConfigureAwait(true);
        if (!s.Ok)
        {
            _jobs.Remove(j.Id);
            if (!j.Dropped && _watchers.TryGetValue(TabKey(w.Key, tab), out var on) && FilesPaths.Same(on.Path, p)) Unwatch(on.Key);
            return No($"the folder could not be read: {s.Error}");
        }
        if (!_wins.ContainsKey(w.Key)) return No(GoneWords);
        if (j.Dropped) return No(MovedOnWords);         // and that folder is the one watched
        if (!first) why = Watch(w.Key, tab, p);
        o["job"] = j.Id; o["watch"] = why == null; o["watchWhy"] = why;
        return Yes(o);
    }

    void OnItems(Job j, JsonElement m)
    {
        j.First ??= Now() - j.At;
        foreach (var it in Rows(m, "items")) { j.Count++; if (j.Keep is { Count: < LastKeep }) j.Keep.Add(it.Clone()); }
        bool done = Is(m, "done");
        string? error = Str(m, "error");
        if (done && error == null && j.Keep != null)
        {
            _lists.RemoveAll(l => FilesPaths.Same(l.Path, j.Path));
            _lists.Add(new CachedList { Path = j.Path!, Items = j.Keep, Count = j.Count, At = Now() });
            while (_lists.Count > LastLists) _lists.RemoveAt(0);
            j.Keep = null;
            if (FilesPaths.Same(LastSaved(), j.Path)) CacheLast(j.Path!);
        }
        Push(j.Win, "files.items", new JsonObject
        {
            ["tab"] = j.Tab?.DeepClone(), ["job"] = j.Id, ["items"] = Arr(m, "items"), ["done"] = done, ["count"] = Node(m, "count"), ["ms"] = Node(m, "ms"), ["error"] = error,
        });
        if (!done) return;
        _jobs.Remove(j.Id);
        long total = Now() - j.At;
        if (j.Count >= 1000 || total >= 1000 || error != null)
            _ctx.Log(string.Create(CultureInfo.InvariantCulture, $"list: {j.Count} items, first batch {j.First} ms, all in {total} ms{(error != null ? "; failed" : "")}"));
    }

    // ---- folder watching --------------------------------------------------------------------------------------------

    /// <summary>One watcher per tab, 250 ms after the last change; at most 16 a window (the oldest goes). Returns why the
    /// folder does not refresh by itself, or null.</summary>
    string? Watch(string win, JsonNode? tab, string path)
    {
        string key = TabKey(win, tab);
        if (_watchers.TryGetValue(key, out var old) && !old.Dead && FilesPaths.Same(old.Path, path)) { old.Seq = ++_watchSeq; return null; }
        Unwatch(key);
        var mine = _watchers.Values.Where(x => x.Key.StartsWith(win + "|", StringComparison.Ordinal)).OrderBy(x => x.Seq).ToList();
        for (int i = 0; mine.Count - i >= WatchMax; i++) Unwatch(mine[i].Key);
        var wt = new Watcher { Key = key, Path = path, Seq = ++_watchSeq };
        var tabId = tab?.DeepClone();
        void Changed() => _clock.Post(() =>
        {
            if (wt.Dead) return;
            wt.Timer?.Dispose();
            wt.Timer = _clock.Later(TimeSpan.FromMilliseconds(WatchMs), () =>
            {
                if (!wt.Dead) Push(win, "files.changed", new JsonObject { ["dirs"] = new JsonArray((JsonNode?)JsonValue.Create(path)), ["tab"] = tabId?.DeepClone(), ["live"] = true });
            });
        });
        void Failed() => _clock.Post(() =>
        {
            if (wt.Dead) return;
            Unwatch(key);
            Push(win, "files.notice", new JsonObject { ["tab"] = tabId?.DeepClone(), ["text"] = "This folder stopped refreshing by itself; press F5 to refresh it." });
        });
        try { wt.On = _disk.Watch(path, Changed, Failed); }
        catch (Exception e) { _ctx.Log($"watch: a folder does not refresh by itself ({e.GetType().Name})"); return "this folder does not refresh by itself; press F5 to see changes"; }
        _watchers[key] = wt;
        return null;
    }

    void Unwatch(string key)
    {
        if (!_watchers.Remove(key, out var w)) return;
        w.Dead = true;
        w.Timer?.Dispose();
        try { w.On?.Dispose(); } catch (Exception e) { _ctx.Log($"watch: a folder could not be let go ({e.GetType().Name})"); }
    }
}
