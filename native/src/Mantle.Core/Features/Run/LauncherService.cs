using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Icons;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Search;
using Mantle.Core.Logging;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Run;

/// <summary>
/// lib/apps.js on the host thread: the index built once and kept 10 minutes (two callers share one in-flight
/// build; <c>refresh</c> forces one), <c>search</c> over it (the last hits kept, so a typed URL can be launched),
/// and <c>launch</c> by id. In <c>--test</c> every launch is a dry run.
/// </summary>
public sealed class LauncherService
{
    readonly IndexInputs _inputs;
    readonly LauncherIndexer _indexer;
    readonly ILogSink _log;
    readonly TimeProvider _clock;
    volatile IndexSnapshot _current = IndexSnapshot.Empty;   // swapped whole; the launcher's UI thread reads it (Search)
    Task<IndexSnapshot>? _building;
    volatile List<SearchHit> _lastHits = [];
    // lib/launcher-index.js iconCache: path -> its picture (null = a miss) and when it was asked. It outlives every
    // rebuild. Written as answers land, read by Search on any thread (a ConcurrentDictionary: no torn reads).
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, IconFresh.Entry> _icons = new(StringComparer.OrdinalIgnoreCase);
    // the paths being asked right now; true = a row that has no picture yet
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _asking = new(StringComparer.OrdinalIgnoreCase);
    string? _iconFail;             // the first ask that could not be made (G.iconFail)
    int _slowFills;                // fills past the 4 s cap and still running
    double? _storeMissAt;          // when the one Store probe came back empty
    Task? _filling;
    string? _iconsSaid;
    ITimer? _refresh;

    /// <summary>
    /// main.js makeIconResolver: a path (a .lnk, or shell:AppsFolder\&lt;aumid&gt;) to a <c>data:image/png</c> URL, or null.
    /// Unset: no icons, and the apps source says "icons unavailable: no icon resolver was passed to build()" (as Electron's).
    /// </summary>
    public Func<string, ValueTask<(string? Icon, string? Reason)>>? IconSource { get; set; }
    /// Icons asked at once (launcher-index.js ICON_BATCH).
    public const int IconBatch = 8;
    /// Pictures asked again at once, behind the ones already showing (ICON_REFRESH_BATCH).
    public const int IconRefreshBatch = 2;
    /// A miss is asked again after this long (ICON_RETRY_MS); a picture is re-checked by a rebuild after as long (ICON_RECHECK_MS).
    public static readonly TimeSpan IconRetry = TimeSpan.FromMinutes(10);
    const string AppsFolder = @"shell:AppsFolder\";
    /// Raised (on the host thread) when a fill finished: how many rows have a picture now.
    public event Action<int>? IconsFilled;

    public LauncherService(IndexInputs inputs, bool test, ILogSink? log = null)
    {
        _inputs = inputs;
        _indexer = new LauncherIndexer(inputs);
        _indexer.LateMerged += s => { _current = s = WithIconSource(s); StartFill(s, rebuild: false); Changed?.Invoke(s); };
        _clock = inputs.Clock;
        Test = test;
        _log = log ?? NullLog.Instance;
    }

    public bool Test { get; }
    public IndexSnapshot Current => _current;
    public event Action<IndexSnapshot>? Changed;

    public Task<IndexSnapshot> IndexAsync(bool refresh = false)
    {
        if (!refresh && _current.Items.Count > 0 && _clock.GetUtcNow() - _current.BuiltAt < LauncherIndexer.Ttl)
        {
            // an open re-asks only the rows whose picture could not be asked for (the sidecar was starting)
            if (_filling is not { IsCompleted: false }) StartFill(_current, rebuild: false);
            return Task.FromResult(_current);
        }
        if (_building is { IsCompleted: false }) return _building;
        _building = BuildNow();
        return _building;
    }

    async Task<IndexSnapshot> BuildNow()
    {
        long t0 = Environment.TickCount64;
        IndexSnapshot s;
        try { s = await _indexer.BuildAsync().ConfigureAwait(true); }
        catch (Exception e)
        {
            // the index never takes the launcher down: a failed build becomes an error source (LAU-168)
            s = new IndexSnapshot([], [new IndexSource("apps", 0, "error", "the app list could not be made: " + PlatformWords.Why(e))], _clock.GetUtcNow());
        }
        _current = s = WithIconSource(s);
        StartFill(s, rebuild: true);
        StartRefresh();
        _log.Line("launcher: index " + s.Items.Count + " rows in " + (Environment.TickCount64 - t0) + " ms (" +
            string.Join(", ", s.Sources.Select(x => x.Name + " " + x.Count + (x.Status == "ok" ? "" : " " + x.Status))) + ")");
        Changed?.Invoke(s);
        return s;
    }

    /// lib/apps.js startRefresh: once there is an index, it is rebuilt every 10 minutes, on the thread that built it.
    void StartRefresh()
    {
        if (_refresh != null) return;
        var host = SynchronizationContext.Current;
        void Rebuild(object? _) => IndexAsync(refresh: true);
        _refresh = _clock.CreateTimer(o => { if (host != null) host.Post(Rebuild, o); else Rebuild(o); }, null, LauncherIndexer.Ttl, LauncherIndexer.Ttl);
    }

    /// The window layouts the launcher lists (LauncherLayouts): the layouts feature fills it, no rebuild empties it.
    public LauncherLayouts Layouts { get; init; } = new();
    /// Tests: the search to use instead of the real one.
    internal Func<string?, IReadOnlyList<LauncherItem>, IEnumerable<LauncherItem>, List<SearchHit>> Searcher { get; set; } = LauncherSearch.Search;
    /// Tests: where the layout rows come from.
    internal Func<IReadOnlyList<LauncherItem>>? LayoutRows { get; set; }

    IReadOnlyList<LauncherItem> LayoutRowsNow()
    {
        try { return LayoutRows != null ? LayoutRows() : Layouts.Rows(); }
        catch (Exception e)
        {
            // a broken bridge costs only its own rows
            _log.Line("launcher: the window layouts could not be listed: " + e.GetType().Name);
            return [];
        }
    }

    /// apps.search: at most 12 rows (Electron cuts at 12 again in lib/apps.js), each with its icon when one is known.
    /// Safe on any thread: it reads one snapshot and the icon map, and swaps _lastHits whole.
    public List<SearchHit> Search(string? q)
    {
        List<SearchHit> hits;
        try { hits = Searcher(q, _current.Items, LayoutRowsNow()); }
        catch (Exception e)
        {
            // no rows, and the reason where the footer reads it; the empty index is rebuilt at the next open (LAU-168)
            _lastHits = [];
            _current = new IndexSnapshot([], [new IndexSource("apps", 0, "error", "the search failed: " + PlatformWords.Why(e))], _clock.GetUtcNow());
            _log.Line("launcher: search failed: " + e.GetType().Name);
            return [];
        }
        if (hits.Count > LauncherSearch.Limit) hits = hits.Take(LauncherSearch.Limit).ToList();
        if (!_icons.IsEmpty)
            for (int i = 0; i < hits.Count; i++)
                if (hits[i].Item.Icon == null && hits[i].Item.Kind == "app" && _icons.TryGetValue(hits[i].Item.Path, out var e) && e.Icon is { } url)
                    hits[i] = hits[i] with { Item = hits[i].Item with { Icon = url } };
        _lastHits = hits;
        return hits;
    }

    /// A finished icon fill (tests): the task of the last one started, or a done task.
    public Task IconsSettled => _filling ?? Task.CompletedTask;

    void StartFill(IndexSnapshot s, bool rebuild) { if (IconSource != null) _filling = FillIcons(s, rebuild); }

    double NowMs => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// iconKnown(): false = ask. A miss is known for 10 minutes. A picture is known until a rebuild finds it 10 minutes old
    /// or its .lnk changed; an open in between never re-checks one.
    bool IconKnown(string path, bool rebuild)
    {
        if (!_icons.TryGetValue(path, out var e)) return false;
        double now = NowMs;
        if (e.Icon == null) return now - e.AskedAt < IconRetry.TotalMilliseconds && IconFresh.IsFresh(e, path, now);
        return !rebuild || IconFresh.IsFresh(e, path, now, IconRetry.TotalMilliseconds);
    }

    enum Asked { Picture, Miss, Failed }

    async Task<Asked> AskIcon(string path)
    {
        string? icon = null, reason; bool failed;
        try
        {
            (icon, reason) = await IconSource!(path).ConfigureAwait(true);
            failed = icon == null && reason != null && reason.Contains("cannot be asked", StringComparison.Ordinal);
        }
        catch (Exception e) { reason = PlatformWords.Why(e); failed = true; }
        string? had = _icons.TryGetValue(path, out var old) ? old.Icon : null;
        if (failed)
        {
            Interlocked.CompareExchange(ref _iconFail, reason, null);
            // it keeps the picture it had; with none, nothing is noted, so the next open asks again
            if (had != null) _icons[path] = IconFresh.Stamp(had, reason, path, NowMs);
        }
        else _icons[path] = IconFresh.Stamp(icon, reason, path, NowMs);
        _asking.TryRemove(path, out _);
        return failed ? Asked.Failed : icon != null ? Asked.Picture : Asked.Miss;
    }

    /// <summary>
    /// fillIcons() and fillStoreIcons(): every app row that is not Mantle's own is asked for its picture, 8 at a time,
    /// unless it is known or being asked already, so a rebuild asks only what is new. Store rows send ONE probe first;
    /// when that is empty the rest are left alone for 10 minutes. Pictures due a re-check are asked again 2 at a time with
    /// the old one still showing. Unlike Electron's build(), the rows do not wait (Electron waits up to 4 s): a row shows
    /// its letter tile until its picture is in. The apps source's reason says what is still loading after 4 s, or what failed.
    /// </summary>
    async Task FillIcons(IndexSnapshot s, bool rebuild)
    {
        long t0 = _clock.GetTimestamp();
        var due = s.Items.Where(i => i.Kind == "app" && i.MantleApp == null && i.Icon == null && i.Path.Length > 0 && !i.Path.StartsWith("mantle:", StringComparison.Ordinal))
            .Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p => !_asking.ContainsKey(p) && !IconKnown(p, rebuild)).ToList();
        bool HasPicture(string p) => _icons.TryGetValue(p, out var e) && e.Icon != null;
        var refresh = due.Where(HasPicture).ToList();
        var todo = due.Where(p => !HasPicture(p) && !IsStore(p)).ToList();
        var store = due.Where(p => !HasPicture(p) && IsStore(p)).ToList();
        bool probe = !_icons.Any(k => IsStore(k.Key) && k.Value.Icon != null);
        if (probe && _storeMissAt is double miss && NowMs - miss < IconRetry.TotalMilliseconds) store.Clear();
        if (rebuild || due.Count > 0) _iconFail = null;
        foreach (var p in refresh) _asking[p] = false;
        foreach (var p in todo.Concat(store)) _asking[p] = true;

        using var gate = new SemaphoreSlim(IconBatch);
        int asked = 0;
        async Task<Asked> Gated(string p)
        {
            await gate.WaitAsync().ConfigureAwait(true);
            try { Interlocked.Increment(ref asked); return await AskIcon(p).ConfigureAwait(true); }
            finally { gate.Release(); }
        }
        async Task Store()
        {
            int from = 0;
            if (probe && store.Count > 0)
            {
                from = 1;
                var first = await Gated(store[0]).ConfigureAwait(true);
                if (first != Asked.Picture)
                {
                    if (first == Asked.Miss) _storeMissAt = NowMs;
                    foreach (var p in store.Skip(1)) _asking.TryRemove(p, out _);
                    return;
                }
                _storeMissAt = null;
            }
            await Task.WhenAll(store.Skip(from).Select(Gated)).ConfigureAwait(true);
        }
        int cursor = 0;
        async Task Refresher()
        {
            while (Interlocked.Increment(ref cursor) - 1 is var at && at < refresh.Count) await AskIcon(refresh[at]).ConfigureAwait(true);
        }

        var again = Task.WhenAll(Enumerable.Range(0, Math.Min(IconRefreshBatch, refresh.Count)).Select(_ => Refresher()));
        var pool = Task.WhenAll(todo.Select(p => (Task)Gated(p)).Append(Store()));
        if (!pool.IsCompleted)
        {
            using var stop = new CancellationTokenSource();
            await Task.WhenAny(pool, Task.Delay(LauncherIndexer.IconCap, _clock, stop.Token)).ConfigureAwait(true);
            stop.Cancel();
            if (!pool.IsCompleted)
            {
                Interlocked.Increment(ref _slowFills);
                SayIcons();
                await pool.ConfigureAwait(true);
                Interlocked.Decrement(ref _slowFills);
            }
        }
        SayIcons();
        var items = _current.Items;
        int apps = items.Count(i => i.Kind == "app"), with = items.Count(i => i.Kind == "app" && (i.Icon != null || HasPicture(i.Path)));
        string said = with + "/" + apps + "/" + _iconFail;
        if (said != _iconsSaid)
        {
            _iconsSaid = said;
            _log.Line($"launcher: icons for {with} of {apps} app row(s) ({asked} asked in {(long)_clock.GetElapsedTime(t0).TotalMilliseconds} ms" + (_iconFail != null ? "; " + _iconFail : "") + ")");
        }
        IconsFilled?.Invoke(with);
        if (refresh.Count == 0) return;
        await again.ConfigureAwait(true);
        SayIcons();
        IconsFilled?.Invoke(_current.Items.Count(i => i.Kind == "app" && (i.Icon != null || HasPicture(i.Path))));
    }

    static bool IsStore(string path) => path.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase);

    /// The icons part of the apps source's reason, for the index there is now: what failed, else what is still loading.
    void SayIcons()
    {
        var cur = _current;
        int pending = _asking.Count(a => a.Value);
        string part = _iconFail != null ? "icons unavailable: " + _iconFail
            : _slowFills > 0 && pending > 0 ? pending + StillLoading : "";
        _current = cur with { Sources = cur.Sources.Select(x => x.Name != "apps" || x.Status != "ok" ? x : x with { Reason = ReplaceIconsPart(x.Reason, part) }).ToList() };
    }

    const string StillLoading = " icons still loading, they appear next time you open this";

    /// The sidecar's calls for an IconResolver (TaskJson.From's shape: a failed call throws, so the resolver records why).
    public static Mantle.Core.Features.WindowList.SidecarCall SidecarOf(Mantle.Core.Platform.IPlatform p) => async (verb, args, timeout) =>
    {
        var r = await p.CallAsync(verb, args, timeout).ConfigureAwait(true);
        if (!r.Ok) throw new Mantle.Core.Features.WindowList.PlatformCallException(r.Error ?? "the platform did not say why");
        return r.Result;
    };

    /// With a resolver, the indexer's "no icon resolver was passed" is not true: it goes until the fill says otherwise.
    IndexSnapshot WithIconSource(IndexSnapshot s) => IconSource == null ? s
        : s with { Sources = s.Sources.Select(x => x.Name != "apps" ? x : x with { Reason = ReplaceIconsPart(x.Reason, "") }).ToList() };

    static string ReplaceIconsPart(string reason, string part)
    {
        var parts = reason.Split("; ").Where(x => x.Length > 0 && !x.StartsWith("icons unavailable: ", StringComparison.Ordinal) && !x.EndsWith(StillLoading, StringComparison.Ordinal)).ToList();
        if (part.Length > 0) parts.Add(part);
        return string.Join("; ", parts);
    }

    /// <summary>How a launch reaches the disk, the browser, Windows and Mantle's own windows. Tests hand in their own.</summary>
    public LaunchSeams Seams { get; set; } = LaunchSeams.Real;
    /// <summary>Puts the PC to sleep (launcher.power). The app sets it; unset, Sleep says the helper is not connected.</summary>
    public Mantle.Core.Platform.IPlatform? Platform { get; set; }
    /// <summary>Tests: the power runner to use instead of the real one.</summary>
    internal LauncherPower? Power { get; set; }

    /// <summary>During a rest (a game): opens a feature's own window (feature, what open takes, the surface that asks) for a row
    /// of a launcher that a press on the bar opened. Null = no such press, so the row opens the usual way. The app sets it
    /// (FeatureHost.OpenPressed).</summary>
    public Func<string, JsonObject, string, ValueTask<CommandResult>?>? OpenForPress { get; set; }

    /// <summary>Where a row asks whether it is Spotify (<see cref="Mantle.Core.Features.Spotify.SpotifyOpen"/>), the road a
    /// pin takes. <see cref="LauncherCommands.Register"/> sets it; null = every row opens the usual way.</summary>
    public ICommandBus? Bus { get; set; }

    public LauncherItem? Find(string id) =>
        _current.Items.FirstOrDefault(i => i.Id == id) ?? _lastHits.Select(h => h.Item).FirstOrDefault(i => i.Id == id)
        ?? LayoutRowsNow().FirstOrDefault(i => i.Id == id);

    /// <summary>Opens Mantle Settings' front page (via) on the host thread; null = it opened, else why not. Unset: through
    /// <see cref="Seams"/> (SettingsFeature.Current).</summary>
    public Func<string, string?>? OpenSettings { get; set; }

    /// <summary>apps.launch {id}: a window layout runs through its own feature, anything else through Launch. The caller is
    /// the surface the row is in.</summary>
    public async ValueTask<LaunchResult> LaunchAsync(string id, bool? dryRun = null, string caller = "")
    {
        if (Find(id) is not { } row) return Launch(id, dryRun);
        if (!LauncherLayouts.IsLayoutPath(row.Path))
        {
            bool dry = Test || dryRun == true;
            var spotify = await AskSpotify(row, dry, caller).ConfigureAwait(true);
            if (spotify.Handled) return new LaunchResult(true, dry ? spotify.Say ?? "" : "", dry);
            var opened = Launch(id, dryRun, await PressedSeams(row, dry, caller).ConfigureAwait(true));
            return opened.Ok && spotify.Note is { } note ? opened with { Reason = opened.Reason.Length == 0 ? note : opened.Reason + " — " + note } : opened;
        }
        var r = await Layouts.RunAsync(row.Path, Test || dryRun == true).ConfigureAwait(true);
        _log.Line("launcher: launch layout: " + (r.Ok ? "ok" : "FAILED") + (r.DryRun ? " (dry run)" : ""));
        return r;
    }

    /// apps.launch {id}: the row from the index, else from the last search's hits (a typed URL is only there).
    public LaunchResult Launch(string id, bool? dryRun = null) => Launch(id, dryRun, null);

    LaunchResult Launch(string id, bool? dryRun, LaunchSeams? seams)
    {
        var item = Find(id);
        if (item == null)
        {
            var why = _current.Sources.FirstOrDefault(s => s.Status != "ok");
            return new LaunchResult(false, why != null ? why.Reason : "nothing in the index has the id \"" + id + "\"");
        }
        bool dry = Test || dryRun == true;
        var r = LauncherLaunch.Launch(item, dry, seams ?? SeamsNow());
        // a live log never says what was opened: the kind and how it went
        _log.Line("launcher: launch " + item.Kind + ": " + (r.Ok ? "ok" : "FAILED") + (r.DryRun ? " (dry run)" : ""));
        return r;
    }

    /// <summary>An app row that is the Win32 Spotify, not running: started hidden with Up next, as a pin starts it (SPOT-058).
    /// The Spotify feature decides; a shortcut that is gone, a Mantle window's row and everything else open the usual way.</summary>
    ValueTask<Mantle.Core.Features.Spotify.SpotifyAnswer> AskSpotify(LauncherItem row, bool dry, string caller)
    {
        if (Bus == null || row.Kind != "app" || !string.IsNullOrEmpty(row.MantleApp)) return default;
        if (string.IsNullOrEmpty(row.Aumid) && !Seams.Exists(row.Path)) return default;
        return Mantle.Core.Features.Spotify.SpotifyOpen.AskAsync(Bus, new(Path: row.Path, Aumid: row.Aumid), "a launcher row", "the launcher", _log.Line, dry,
            caller.Length > 0 ? caller : "launcher");
    }

    /// <summary>A row that opens one of Mantle's resting windows during a game: the press has to wake the feature first, which
    /// takes a moment, so it is asked here and the launch gets its answer. Everything else about the row (its words, Windows'
    /// own when it did not open) stays with <see cref="LauncherLaunch"/>. Null = nothing to ask. The Wallpapers window is asked here
    /// at any time: its answer comes from the surfaces' thread.</summary>
    async ValueTask<LaunchSeams?> PressedSeams(LauncherItem row, bool dry, string caller)
    {
        if (!dry && row.Path == "mantle:wallpapers" && Bus is { } bus)
        {
            CommandResult w;
            try { w = await bus.CallAsync("wallpaper.open", new JsonObject { ["via"] = "the launcher" }, caller.Length > 0 ? caller : "launcher").ConfigureAwait(true); }
            catch (Exception e) { w = CommandResult.Fail(PlatformWords.Why(e)); }
            return SeamsNow() with { OpenWindow = (_, _) => w.Ok ? new(WindowState.Opened) : new(WindowState.Failed, w.Error ?? "") };
        }
        if (dry || OpenForPress is not { } open || LauncherLaunch.PressedOf(row) is not { } want) return null;
        if (open(want.Feature, want.Args, caller) is not { } asked) return null;
        CommandResult r;
        try { r = await asked.ConfigureAwait(true); } catch (Exception e) { r = CommandResult.Fail(PlatformWords.Why(e)); }
        string why = string.IsNullOrEmpty(r.Error) ? "it did not say why" : r.Error;
        return SeamsNow() with
        {
            OpenSettings = (_, _) => r.Ok ? null : why,
            OpenWindow = (_, _) => r.Ok ? new(WindowState.Opened) : new(WindowState.Failed, why),
        };
    }

    LaunchSeams SeamsNow() => OpenSettings is not { } st ? Seams : Seams with
    {
        // only the front page has this older seam; a page of it still goes through the feature
        OpenSettings = (to, via) => to == null ? st(via) : Seams.OpenSettings(to, via),
    };

    /// <summary>launcher.power: a power row by its action, or by its id. Restart, Shut down and Sign out need confirmed.</summary>
    public async ValueTask<LaunchResult> PowerAsync(string? action, string? id, bool confirmed)
    {
        if (string.IsNullOrEmpty(action) && id != null) action = Find(id) is { Kind: "power" } row ? row.Path : null;
        if (string.IsNullOrEmpty(action)) return new LaunchResult(false, "launcher.power needs an action");
        var r = await (Power ?? new LauncherPower { DryRun = Test, Log = _log.Line, Platform = Platform, ReadSleep = SleepStatesAsync }).RunAsync(action, confirmed).ConfigureAwait(true);
        _log.Line("launcher: power: " + (r.Ok ? "ok" : "FAILED") + (r.DryRun ? " (dry run)" : ""));
        return r;
    }

    async ValueTask<SleepStates?> SleepStatesAsync() => _indexer.LastSleepStates ?? await _inputs.ReadSleep(default).ConfigureAwait(true);

    // ---------------------------------------------------------------- JSON for the command bus

    public static JsonObject ItemJson(LauncherItem it, int? score)
    {
        var o = new JsonObject { ["id"] = it.Id, ["kind"] = it.Kind, ["name"] = it.Name, ["subtitle"] = it.Subtitle, ["path"] = it.Path };
        if (score is int s) o["score"] = s;
        if (it.Secondary) o["secondary"] = true;
        if (it.MantleApp != null) o["mantleApp"] = it.MantleApp;
        if (it.Glyph != null) o["glyph"] = it.Glyph;
        if (it.Confirm != null) o["confirm"] = it.Confirm;
        if (it.IconKey != null) o["iconKey"] = it.IconKey;
        if (it.Icon != null) o["icon"] = it.Icon;
        return o;
    }

    public static JsonArray SourcesJson(IEnumerable<IndexSource> sources)
    {
        var a = new JsonArray();
        foreach (var s in sources) a.Add((JsonNode)new JsonObject { ["name"] = s.Name, ["count"] = s.Count, ["status"] = s.Status, ["reason"] = s.Reason });
        return a;
    }

    internal static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
}

/// <summary>The launcher's host commands, with Electron's names (main.js COMMANDS: apps.index, apps.search, apps.launch, launcher.power).</summary>
public sealed class LauncherCommands
{
    readonly LauncherService _svc;
    public LauncherCommands(LauncherService svc) { _svc = svc; }

    /// Registered by the host: <c>LauncherCommands.Register(bus, new LauncherCommands(service))</c>.
    public static IDisposable Register(ICommandBus bus, LauncherCommands owner)
    {
        owner._svc.Bus ??= bus;
        return Mantle.Generated.CommandCatalog.RegisterCommands(bus, owner);
    }

    static string? Str(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Flag(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// apps.index {refresh?}: the per-source counts and reasons (the rows stay on the host).
    [Command("apps.index")]
    public async ValueTask<CommandResult> Index(CommandCall call)
    {
        var s = await _svc.IndexAsync(Flag(call.Args, "refresh")).ConfigureAwait(true);
        return CommandResult.Success(LauncherService.El(new JsonObject { ["count"] = s.Items.Count, ["sources"] = LauncherService.SourcesJson(s.Sources) }));
    }

    /// apps.search {q}: up to 12 rows with their scores, and the sources (so the footer can say what is missing).
    [Command("apps.search")]
    public async ValueTask<CommandResult> SearchCmd(CommandCall call)
    {
        if (_svc.Current.Items.Count == 0) await _svc.IndexAsync().ConfigureAwait(true);
        var hits = _svc.Search(Str(call.Args, "q"));
        var rows = new JsonArray();
        foreach (var h in hits) rows.Add((JsonNode)LauncherService.ItemJson(h.Item, h.Score));   // the JsonNode overload: Add<T> is not AOT-safe
        return CommandResult.Success(LauncherService.El(new JsonObject { ["items"] = rows, ["sources"] = LauncherService.SourcesJson(_svc.Current.Sources) }));
    }

    /// apps.launch {id}: runs it (a dry run in --test) and answers ok + reason.
    [Command("apps.launch")]
    public async ValueTask<CommandResult> LaunchCmd(CommandCall call)
    {
        string? id = Str(call.Args, "id");
        if (string.IsNullOrEmpty(id)) return CommandResult.Fail("apps.launch needs an id");
        var r = await _svc.LaunchAsync(id, Flag(call.Args, "dryRun") ? true : null, call.Caller).ConfigureAwait(true);
        var o = new JsonObject { ["ok"] = r.Ok, ["reason"] = r.Reason, ["dryRun"] = r.DryRun };
        return r.Ok ? CommandResult.Success(LauncherService.El(o)) : CommandResult.Fail(r.Reason);
    }

    /// launcher.power {action | id, confirmed}: lock, sleep, hibernate, restart, shutdown or signout (a dry run in --test).
    [Command("launcher.power")]
    public async ValueTask<CommandResult> PowerCmd(CommandCall call)
    {
        var r = await _svc.PowerAsync(Str(call.Args, "action"), Str(call.Args, "id"), Flag(call.Args, "confirmed")).ConfigureAwait(true);
        var o = new JsonObject { ["ok"] = r.Ok, ["reason"] = r.Reason, ["dryRun"] = r.DryRun };
        return CommandResult.Success(LauncherService.El(o));
    }
}
