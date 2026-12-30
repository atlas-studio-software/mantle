using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;
using static Mantle.Core.Features.GameMode.GameModeJson;

namespace Mantle.Core.Features.GameMode;

/// <summary>
/// Game mode, made new for the native app (the user, 2026-12-26: the old one slowed things down and got in the way). It knows
/// which listed game is open and in front, applies that game's small profile while it is in front, and puts everything back.
/// A profile says "Change nothing" until the user picks something, so a game changes nothing by itself. It never slows, trims,
/// pauses, closes or re-prioritises a program, never hides or stops a part of Mantle, and shows nothing over a game: what it
/// did is one line in the log, in Quick Settings and on its Settings page.
///
/// What can be changed is the table in <see cref="GameKinds"/>; applying and putting back is GameModeFeature.Settle.cs.
/// A --test run is a DRY RUN: every write is logged and never sent. MANTLE_GAMEMODE_TEST_GAME (test runs only) names stand-in
/// exes that count as listed games, and as in front while they are open: a test never takes the focus.
/// </summary>
[Feature("gamemode", "Game mode (quick settings)", true)]
public sealed partial class GameModeFeature : IFeature
{
    public const string StateEvent = "gamemode.state", TestGameEnv = "MANTLE_GAMEMODE_TEST_GAME", RecordName = "gamemode-restore.json";
    /// Its keys in features\gamemode.json. <see cref="OldOnKey"/> is Electron's: read, never written.
    public const string OnKey = "on", OldOnKey = "auto", GamesKey = "games", HiddenKey = "hidden", ProfilesKey = "profiles";
    /// Between two looks: with no game in front, and while the bar tells about every change of the window in front.
    public const int IdleMs = 3000, BackstopMs = 12000;
    const int FocusMs = 150;
    const string WatchKey = "gamemode-watch";

    public sealed record Host(string DataRoot, HostClock? Clock = null, IReadOnlyList<string>? TestGames = null, Mantle.Core.Data.SafeFile? Files = null);
    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    readonly Host? _given;
    public GameModeFeature() { }
    public GameModeFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    GameWatch? _hub;
    IDisposable? _timer;
    bool _dry, _stopped, _ticking, _tickAgain;
    IReadOnlyList<string> _testGames = Array.Empty<string>();

    // the settings, as read
    bool _on = true, _holdOn;
    List<GameEntry> _added = new();
    List<string> _hidden = new();
    Dictionary<string, Dictionary<string, string>> _profiles = new(StringComparer.OrdinalIgnoreCase);
    List<GameEntry> _list = new(GameList.Builtin);

    // what the last look saw
    readonly GameWatchMemory _mem = new();
    readonly Dictionary<int, string> _seen = new();
    readonly GamePresence _presence = new();
    List<GameEntry> _open = new();
    bool _watching, _fed, _focusHeard;
    int _lastFront;
    string? _watchWhy = "starting", _scErr;
    string _shown = "";

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host(Path.Combine(Path.GetTempPath(), "mantle-gamemode-unconfigured"));
        _clock = _h.Clock ?? new HostClock();
        _dry = ctx.Flags.Test || Environment.GetEnvironmentVariable("MANTLE_GAMEMODE_DRY") == "1";
        if (ctx.Flags.Test)
            _testGames = _h.TestGames ?? (Environment.GetEnvironmentVariable(TestGameEnv) ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        if (_testGames.Count > 0) ctx.Log($"test run: {TestGameEnv} counts {_testGames.Count} stand-in programs as games in front while they are open");
        _hub = (ctx as IFeatureHostServices)?.GameWatch;
        _file = new GameRestoreFile(Path.Combine(_h.DataRoot, RecordName), _h.Files, () => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds(), ctx.Log);
        _road = new Road(this);
        Load();

        ctx.Replay(StateEvent, () => El(View()));
        ctx.Command("state", _ => Ok(View()));
        ctx.Command("set", c => Wrap(SetAsync(c.Args)));
        ctx.Command("hold", c => Wrap(HoldAsync(c.Args)));
        ctx.Command("add", c => Wrap(AddAsync(c.Args)));
        ctx.Command("remove", c => Wrap(RemoveAsync(c.Args)));
        ctx.Command("restore", _ => Wrap(RestoreGamesAsync()));
        ctx.Command("profile", c => Wrap(ProfileAsync(c.Args)));
        ctx.Command("programs", _ => Wrap(ProgramsAsync()));

        ctx.Platform.On("topbar", e =>
        {
            if (e.Body.ValueKind != JsonValueKind.Object || !e.Body.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String || k.GetString() != "focus") return;
            _focusHeard = true;
            Schedule(FocusMs);
        });
        ctx.Platform.On("powermode", pm => { if (_sig is not null || _items.Count > 0) { _due = true; _ = SettleAsync(); } });
        ctx.Platform.OnReady(() => { _mem.Gen = null; _due = true; _ = SettleAsync(); Schedule(0); });
        ctx.OnEnabled(_ => { if (Looks) Schedule(0); else Rest(); Push(); });
        if (Looks) Schedule(0);
        Tell();
        return ValueTask.CompletedTask;
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        _stopping = true;
        if (_items.Count > 0) _due = true;
        _timer?.Dispose(); _timer = null;
        await SettleAsync().ConfigureAwait(true);
        if (_items.Count > 0) _ctx.Log("stopping with something not put back yet; the restore file brings it back at the next start");
        _stopped = true;
        _retry?.Dispose(); _retry = null;
        _hub?.Say(GameNow.None);
    }

    // ------------------------------------------------------------------ the settings

    void Load()
    {
        bool? Flag(string key) => _ctx.Settings.TryGet(key, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        JsonNode? Read(string key) => _ctx.Settings.TryGet(key, out var v) ? Node(v) : null;
        _on = Flag(OnKey) ?? Flag(OldOnKey) ?? true;
        _added = (Read(GamesKey) as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(o => (Exe: GameList.CleanExe(Str(o["exe"])), Name: Str(o["name"])))
            .Where(g => g.Exe is not null).Select(g => new GameEntry(g.Exe!, string.IsNullOrWhiteSpace(g.Name) ? GameList.PlainName(g.Exe!) : g.Name.Trim())).ToList();
        _hidden = (Read(HiddenKey) as JsonArray ?? new JsonArray()).Select(Str).OfType<string>().ToList();
        _profiles = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, node) in Read(ProfilesKey) as JsonObject ?? new JsonObject())
            if (node is JsonObject p)
                _profiles[exe] = p.Where(kv => GameKinds.Find(kv.Key)?.Takes(Str(kv.Value)) == true).ToDictionary(kv => kv.Key, kv => Str(kv.Value)!, StringComparer.Ordinal);
        _holdOn = Value(GameKinds.EveryGame, GameKinds.Hold.Key) == "on";
        _list = GameList.Of(_added, _hidden);
        foreach (var t in _testGames)
            if (GameList.Find(_list, t) is null) _list.Add(new GameEntry(t, GameList.PlainName(t)));
    }

    string Value(string exe, string kind) => _profiles.GetValueOrDefault(exe)?.GetValueOrDefault(kind) ?? GameKinds.None;

    /// Null when the settings file took it, else why not.
    async Task<string?> Save(string key, JsonNode value)
    {
        string? why;
        try { var w = await _ctx.Settings.SetAsync(key, value).ConfigureAwait(true); why = w.Ok ? null : w.Reason ?? "the settings file did not take it"; }
        catch (Exception e) when (e is not OutOfMemoryException) { _ctx.Log($"a setting was not saved ({PlatformWords.Kind(e)})"); why = PlatformWords.Why(e); }
        if (why is null) Load();
        return why;
    }

    async Task<JsonObject> Saved(string? why)
    {
        if (why is not null) return No("It was not saved: " + why);
        if (Looks) await TickAsync().ConfigureAwait(true); else Rest();
        await SettleAsync().ConfigureAwait(true);
        Push();
        return View();
    }

    JsonObject No(string reason) { var v = View(); v["ok"] = false; v["error"] = reason; return v; }

    async Task<JsonObject> SetAsync(JsonElement a)
    {
        var on = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("on", out var o) && o.ValueKind is JsonValueKind.True or JsonValueKind.False ? a.GetProperty("on").GetBoolean() : !_on;
        if (!_ctx.Enabled) return No("Game mode is turned off in Mantle's list of features");
        if (on != _on) _ctx.Log(on ? "turned on" : "turned off");
        return await Saved(on == _on ? null : await Save(OnKey, JsonValue.Create(on)).ConfigureAwait(true)).ConfigureAwait(true);
    }

    async Task<JsonObject> HoldAsync(JsonElement a) => await Saved(await SaveProfile(GameKinds.EveryGame, GameKinds.Hold.Key, On(a) ? "on" : GameKinds.None).ConfigureAwait(true)).ConfigureAwait(true);

    static bool On(JsonElement a) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
    static string? Arg(JsonElement a, string key) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    async Task<JsonObject> AddAsync(JsonElement a)
    {
        if (GameList.CleanExe(Arg(a, "exe")) is not { } exe) return No("Type the game's program name, like game.exe");
        if (GameList.NotAGame(exe) is { } why) return No($"{exe} {why}");
        if (GameList.Find(GameList.Builtin, exe) is { } built)
            return GameList.Find(_list, exe) is not null ? No($"{built.Name} is on the list already")
                : await Saved(await Save(HiddenKey, Names(_hidden.Where(h => !GameList.Same(h, exe)))).ConfigureAwait(true)).ConfigureAwait(true);
        if (GameList.Find(_added, exe) is not null) return No($"{exe} is on the list already");
        var name = Arg(a, "name")?.Trim();
        if (string.IsNullOrEmpty(name)) name = GameList.PlainName(exe);
        if (name.Length > 60) name = name[..60];
        return await Saved(await Save(GamesKey, Games(_added.Append(new GameEntry(exe, name)))).ConfigureAwait(true)).ConfigureAwait(true);
    }

    async Task<JsonObject> RemoveAsync(JsonElement a)
    {
        var exe = Arg(a, "exe");
        if (GameList.Find(_list, exe) is not { } g) return No("That game is not on the list any more");
        // the game's profile stays, so putting it back brings its choices back too
        return await Saved(g.Builtin ? await Save(HiddenKey, Names(_hidden.Append(g.Exe))).ConfigureAwait(true)
            : await Save(GamesKey, Games(_added.Where(x => !GameList.Same(x.Exe, exe)))).ConfigureAwait(true)).ConfigureAwait(true);
    }

    async Task<JsonObject> RestoreGamesAsync() => await Saved(await Save(HiddenKey, new JsonArray()).ConfigureAwait(true)).ConfigureAwait(true);

    async Task<JsonObject> ProfileAsync(JsonElement a)
    {
        var kind = GameKinds.Find(Arg(a, "kind"));
        var value = Arg(a, "value") ?? "";
        if (GameList.Find(_list, Arg(a, "exe")) is not { } g) return No("That game is not on the list any more");
        if (kind is not { PerGame: true } || (value != GameKinds.None && !kind.Takes(value))) return No("Mantle does not know that choice");
        return await Saved(await SaveProfile(g.Exe, kind.Key, value).ConfigureAwait(true)).ConfigureAwait(true);
    }

    Task<string?> SaveProfile(string exe, string kind, string value)
    {
        var o = new JsonObject();
        foreach (var (e, p) in _profiles) if (p.Count > 0 && !GameList.Same(e, exe)) o[e] = Profile(p);
        var mine = new Dictionary<string, string>(_profiles.GetValueOrDefault(exe) ?? new());
        if (value == GameKinds.None) mine.Remove(kind); else mine[kind] = value;
        if (mine.Count > 0) o[exe] = Profile(mine);
        return Save(ProfilesKey, o);
        static JsonObject Profile(Dictionary<string, string> p) { var x = new JsonObject(); foreach (var (k, v) in p) x[k] = v; return x; }
    }

    static JsonArray Names(IEnumerable<string> s) => new(s.Distinct(StringComparer.OrdinalIgnoreCase).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    static JsonArray Games(IEnumerable<GameEntry> g) => new(g.Select(x => (JsonNode?)new JsonObject { ["exe"] = x.Exe, ["name"] = x.Name }).ToArray());

    /// <summary>The programs open now that could be added: the ones with their own exe name, each once.</summary>
    async Task<JsonObject> ProgramsAsync()
    {
        var r = await _ctx.Platform.CallAsync("windows", new JsonObject(), TimeSpan.FromMilliseconds(4000)).ConfigureAwait(true);
        if (!r.Ok || Node(r.Result) is not JsonArray all)
        {
            _ctx.Log($"the open programs could not be read: {r.Error ?? "no list came"}");
            return new JsonObject { ["ok"] = false, ["reason"] = r.Ok ? "Windows did not give the list of open programs" : PlainHelper(r.Error), ["programs"] = new JsonArray() };
        }
        var rows = all.OfType<JsonObject>().Where(w => Int(w["pid"]) != Environment.ProcessId)
            .Select(w => (Exe: GameList.CleanExe(Str(w["exe"])), Title: Str(w["title"])))
            .Where(w => w.Exe is not null && GameList.NotAGame(w.Exe) is null && GameList.Find(_list, w.Exe) is null)
            .GroupBy(w => w.Exe!, StringComparer.OrdinalIgnoreCase).Select(g => g.First());
        return new JsonObject
        {
            ["ok"] = true,
            ["programs"] = new JsonArray(rows.Select(w => (JsonNode?)new JsonObject { ["exe"] = w.Exe, ["name"] = GameList.PlainName(w.Exe!), ["title"] = w.Title }).ToArray()),
        };
    }

    // ------------------------------------------------------------------ looking

    bool Looks => !_stopping && !_stopped && _ctx.Enabled && _on;

    /// Nothing is looked for now: no game counts, and everything goes back.
    void Rest()
    {
        _timer?.Dispose(); _timer = null;
        _presence.Clear(); _open = new(); _watching = false; _watchWhy = null;
        _ctx.Health(true);
        Tell();
        _ = SettleAsync();
    }

    void Schedule(int? ms = null)
    {
        if (!Looks) return;
        _timer?.Dispose();
        _timer = _clock.Later(TimeSpan.FromMilliseconds(ms ?? (_fed ? BackstopMs : IdleMs)), () => _ = TickAsync());
    }

    /// One look (public for the tests; the timer calls it).
    public async Task TickAsync()
    {
        _timer?.Dispose(); _timer = null;
        if (!Looks) return;
        if (_ticking) { _tickAgain = true; return; }
        _ticking = true;
        long? again = null;
        try
        {
            if (!_ctx.Platform.Status.Ready) { Blind("Mantle's background helper is restarting"); return; }
            var scan = await ScanAsync().ConfigureAwait(true);
            if (!Looks) return;
            if (scan?["procs"] is not JsonArray || Str(scan["procsReason"]) is not null) throw new HelperException("Windows did not give the list of open programs", Str(scan?["procsReason"]) ?? "no process list");
            if (!_watching) { _watching = true; _watchWhy = null; _ctx.Health(true); }
            again = See(scan);
        }
        catch (HelperException e) { if (Looks) { Blind(e.Message); _ctx.Health(false, "games are not being watched: " + e.Message); } }
        finally
        {
            _ticking = false;
            var soon = _tickAgain; _tickAgain = false;
            Tell();
            _ = SettleAsync();
            Schedule(soon ? FocusMs : again is { } ms ? (int)Math.Max(1, ms) : null);
        }
    }

    /// Which game is in front is not known for now. What is applied stays as it is, until the next look that works.
    void Blind(string why) { _watching = false; _watchWhy = why; }

    long? See(JsonObject scan)
    {
        var fg = Fg(scan["fg"]);
        var procs = Procs(scan["procs"]);
        int? own = Num(scan["ownSession"]) is double s ? (int)s : null;
        int pid = fg?.Pid ?? 0;
        // the bar's news about the window in front counts as steady until a change comes without it
        if (_focusHeard) _fed = true; else if (pid != _lastFront) _fed = false;
        _focusHeard = false; _lastFront = pid;

        var running = GameModePlan.RunningGames(fg, procs, own, _seen, _list.Select(g => g.Exe));
        _open = _list.Where(g => running.Any(p => GameList.Same(p.File, g.Exe) || (GameModePlan.IsJava(p.File) && GameModePlan.IsJava(g.Exe)))).ToList();

        GameEntry? front = null;
        if (fg is { Self: false } && pid != 0)
        {
            var file = GameModePlan.BaseName(fg.Exe);
            if (file.Length == 0) file = procs.FirstOrDefault(p => p.Pid == pid)?.File ?? "";   // a protected game hides its path
            front = GameList.Match(_list, file, fg.Title);
        }
        front ??= _open.FirstOrDefault(g => _testGames.Any(t => GameList.Same(t, g.Exe)));
        if (front is not null && GameList.Find(_open, front.Exe) is null) _open.Add(front);
        return _presence.Next(front, _presence.Active is { } a && GameList.Find(_open, a.Exe) is not null, _clock.NowMs);
    }

    async Task<JsonObject?> ScanAsync()
    {
        Task<JsonObject> Ask(long? since)
        {
            var a = new JsonObject { ["procs"] = true, ["detail"] = false, ["key"] = WatchKey };
            if (since != null) a["since"] = since;
            return Sc("gamemode.scan", a, 10000);
        }
        return GameWatch.Whole(_mem, await Ask(_mem.Gen).ConfigureAwait(true)) ?? GameWatch.Whole(_mem, await Ask(null).ConfigureAwait(true));
    }

    void Tell()
    {
        _hub?.Say(new GameNow(Looks && _watching, _open.Select(g => g.Name).ToArray(), _presence.Active?.Name, _holding, _list.ToArray()));
        Push();
    }

    // ------------------------------------------------------------------ the helper

    sealed class HelperException(string plain, string raw) : Exception(plain), ISaid { public string Raw { get; } = raw; }

    async Task<JsonObject> Sc(string cmd, JsonObject? args, int ms = 6000)
    {
        var r = await _ctx.Platform.CallAsync(cmd, args ?? new JsonObject(), TimeSpan.FromMilliseconds(ms)).ConfigureAwait(true);
        if (r.Ok) return Node(r.Result) as JsonObject ?? new JsonObject();
        var raw = $"{cmd}: {r.Error}";
        if (raw != _scErr) { _scErr = raw; _ctx.Log(raw); }
        throw new HelperException(PlainHelper(r.Error), r.Error ?? "");
    }

    sealed class Road(GameModeFeature f) : IGameRoad
    {
        public Task<JsonObject> AskAsync(string verb) => f.Sc(verb, null);
        public async Task<JsonObject?> WriteAsync(string verb, JsonObject args)
        {
            if (!f._dry) return await f.Sc(verb, args).ConfigureAwait(true);
            f._ctx.Log($"dry run (--test): would ask the sidecar {verb} {args.ToJsonString()}; nothing was sent");
            return null;
        }
        public bool HoldPopups { get => f._holding; set { f._holding = value; f.Tell(); } }
    }

    // ------------------------------------------------------------------ what the page and the row show

    static ValueTask<CommandResult> Ok(JsonObject o) => ValueTask.FromResult(CommandResult.Success(El(o)));
    static async ValueTask<CommandResult> Wrap(Task<JsonObject> t) => CommandResult.Success(El(await t.ConfigureAwait(true)));

    /// Sent only when something in it changed: the row and the page redraw on it.
    void Push()
    {
        if (_stopped) return;
        var v = El(View());
        var raw = v.GetRawText();
        if (raw == _shown) return;
        _shown = raw;
        _ctx.Broadcast(StateEvent, v);
    }

    JsonObject View()
    {
        var front = _presence.Active;
        var warn = Trouble();
        return new JsonObject
        {
            ["ok"] = true, ["enabled"] = _ctx.Enabled, ["on"] = _on, ["dry"] = _dry,
            ["watching"] = _watching, ["watchWhy"] = _watchWhy,
            ["open"] = new JsonArray(_open.Select(g => (JsonNode?)JsonValue.Create(g.Name)).ToArray()),
            ["front"] = front?.Name,
            ["line"] = Line(), ["warn"] = warn,
            ["changes"] = new JsonArray(_changes.Values.Select(c => (JsonNode?)Act(c.Kind.Key, c.Kind.Label, c.Status, c.Text)).ToArray()),
            ["last"] = _last is null ? null : new JsonObject { ["at"] = _last.At, ["text"] = _last.Text, ["ok"] = _last.Ok },
            ["hold"] = _holdOn,
            ["games"] = new JsonArray(_list.Select(g => (JsonNode?)GameRow(g)).ToArray()),
            ["hiddenGames"] = GameList.Builtin.Count(b => GameList.Find(_list, b.Exe) is null),
        };
    }

    JsonObject GameRow(GameEntry g)
    {
        var o = new JsonObject { ["exe"] = g.Exe, ["name"] = g.Name, ["builtin"] = g.Builtin, ["open"] = GameList.Find(_open, g.Exe) is not null };
        foreach (var k in GameKinds.All.Where(k => k.PerGame)) o[k.Key] = Value(g.Exe, k.Key);
        return o;
    }

    /// The one line under the switch.
    string Line()
    {
        if (!_ctx.Enabled) return "Turned off in Mantle's list of features.";
        if (!_on) return "Off. Games change nothing.";
        if (!_watching) return _watchWhy is null or "starting" ? "Looking for games." : $"Games are not being watched: {_watchWhy}.";
        if (_presence.Active is { } g)
            return _changes.Count == 0 ? $"{g.Name} is open. Nothing changed." : $"{g.Name} is open. {string.Join(" ", _changes.Values.Select(c => c.Text))}";
        return _open.Count switch
        {
            0 => "No game open.",
            1 => $"{_open[0].Name} is open, not in front. Nothing is changed.",
            _ => $"{_open.Count} games are open, none in front. Nothing is changed.",
        };
    }
}
