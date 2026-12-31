using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

/// <summary>
/// [Feature("files")]: Mantle Files' main side (lib/features/files.js), without its window. The App makes the windows and
/// calls these commands; the contract is Electron's own bridge, name for name:
/// <list type="bullet">
/// <item>Every command from a window carries <c>win</c>; every event for one window carries <c>win</c>; an event without it is
/// for all windows.</item>
/// <item>Win+E, the launcher and the bar open through <see cref="Open"/>, which raises files.window; the App answers
/// files.shown {win, ok, error, hwnd} and files.closed {win}.</item>
/// <item>Without a window (<see cref="Host.Window"/> false) the feature is unhealthy, so Win+E stays File Explorer's.</item>
/// <item>Everything runs on the host thread. The log gets counts, times and states, never a file's name or path.</item>
/// </list>
/// FilesFeature.Read.cs: listing, watching, icons, search. FilesFeature.Keep.cs: options, pins, views, tabs, the last folder.
/// </summary>
[Feature("files", "Mantle Files (Win+E)", true, Chords = new[] { Chord }, Rest = false)]
public sealed partial class FilesFeature : IFeature
{
    public const string Chord = "Win+E";
    public const int W0 = 1100, H0 = 700, MinW = 560, MinH = 380, MaxWins = 40, MaxTabs = 100, MaxPins = 100, MaxItems = 100000,
        MaxShellItems = 1000, QueryMax = 260, CacheMax = 4000, LastKeep = 400, LastLists = 3, SearchMax = 5000, WatchMax = 16,
        CascadePx = 28, SaveMs = 800, LastWriteMs = 1000, WatchMs = 250, RootsWaitMs = 150, RootsKeepMs = 3000, VerifyMs = 3000, ShownWaitMs = 1000, TestShownWaitMs = 5000, PaintWaitMs = 20000;
    public const string LastFile = "files-last.json";
    public const string Healthy = "Win+E opens Mantle Files";
    public const string NoWindow = "the Mantle Files window is not set up, so Win+E stays File Explorer's";
    public const string GoneWords = "This Mantle Files window has closed; open a new one with Win+E";
    public const string NoOpenWords = "A new Mantle Files window did not open. Try again.";
    public const string StoppedWords = "Mantle Files is stopped";
    public const string OffWords = "Mantle Files is switched off in the tray menu; File Explorer still works (Win+E)";
    public const string FullWords = "40 Mantle Files windows are already open; close some, or use a new tab (Ctrl+T)";
    public const string NotFolderWords = "that is not a folder path Mantle Files can open";
    public const string OldHelperWords = "Mantle's Windows helper is an older version without Mantle Files; update Mantle, then restart it";
    public const string RestartWords = "Mantle's Windows helper restarted; press F5 to try again";
    public const string RestartOpWords = "Mantle's Windows helper restarted in the middle of it; check the folder to see what finished";

    public static readonly IReadOnlyList<FeatureOption> Options = new[]
    {
        new FeatureOption("showHidden", "Show hidden files and folders", FeatureOptionKind.Bool, false),
        new FeatureOption("showExtensions", "Show file name extensions", FeatureOptionKind.Bool, true),
        new FeatureOption("defaultView", "View for folders you have not set", FeatureOptionKind.Choice, "details")
            { Choices = new[] { new FeatureChoice("details", "Details"), new FeatureChoice("list", "List"), new FeatureChoice("grid", "Grid") } },
        new FeatureOption("startIn", "Win+E opens", FeatureOptionKind.Choice, "last")
            { Choices = new[] { new FeatureChoice("last", "The last folder"), new FeatureChoice("home", "Home") } },
    };

    /// <summary>What the app hands the feature.</summary>
    /// <param name="Window">Whether the App can make Files windows.</param>
    /// <param name="DataRoot">Where files-last.json lives (the test profile in --test); null = no cached first view.</param>
    /// <param name="Home">The user's folder; null = Windows' own.</param>
    /// <param name="OpenFile">Opens a file in its default app; null when it opened, else why not. Null = ShellExecute.</param>
    /// <param name="Explorer">Opens File Explorer when a Win+E window did not open; null = explorer.exe.</param>
    /// <param name="SysDrive">Windows' drive ("C:"): the only one stat'ed before the drive list is known.</param>
    /// <param name="CopyText">Puts text on the clipboard; null when it is there, else why not. Null = Windows' own.</param>
    /// <param name="ClipHolds">Whether Windows' clipboard holds files, asked without opening it. Null = not asked, and then a
    /// --test run does not read Windows' clipboard at all.</param>
    /// <param name="StartApp">Starts an app (its file, its arguments, the folder it starts in); null when it started, else why not.</param>
    /// <param name="Menus">Starts the helper that reads other programs' menu commands; null = there is none.</param>
    /// <param name="Admin">Whether Mantle runs as administrator (other programs' commands are then refused); null = asked of Windows.</param>
    public sealed record Host(bool Window = false, HostClock? Clock = null, string? DataRoot = null, string? Home = null, IFilesDisk? Disk = null,
        Func<string, Task<string?>>? OpenFile = null, Func<string?>? Explorer = null, string? SysDrive = null, FilesPaths.Sandbox? Sandbox = null,
        Func<string, string?>? CopyText = null, Func<string, IReadOnlyList<string>, string, string?>? StartApp = null,
        Menu.MenuStart? Menus = null, Func<bool>? Admin = null, Func<bool>? ClipHolds = null);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;
    internal static void ResetModule() { _configured = null; Current = null; }
    /// The live instance (the launcher's row and the bar open through it, on the host thread).
    public static FilesFeature? Current { get; private set; }

    readonly Host? _given;
    public FilesFeature() { }
    public FilesFeature(Host h) { _given = h; }

    /// One open window. Its key is unguessable (72 random bits): every call names its window, and nothing else learns the key.
    sealed class Win
    {
        public required string Key;
        public required string Start;
        public string? Select, Notice;
        public string Hwnd = "0";
        public List<string> Tabs = new();
        public int Active, TabsSeq;
        public readonly Dictionary<string, long> ListSeq = new(StringComparer.Ordinal);   // by tab: the newest listing asked for
        public bool Started, Shown, CacheSent, ByChord, Warm;
        public IDisposable? ShownTimer, PaintTimer;
        public string Via = "";
        public long OpenedAt, ShownAfter = -1;
    }

    sealed class Job
    {
        public required string Id, Kind, Win;
        public JsonNode? Tab;
        public long At;
        public long? First;
        public int Count;
        public bool Dropped;                    // its tab has gone elsewhere or closed
        public string? Path;
        public List<JsonElement>? Keep;          // the first rows, for the cached first view
        public CancellationTokenSource? Own;     // work Core does itself (not the helper's)
        public OpInfo? Op;
    }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    IFilesDisk _disk = null!;
    string _home = "", _sysDrive = "C:";
    bool _test, _stopped, _firstReady = true;
    int _nextWin = 1, _nextJob = 1;
    string? _helperWhy;
    readonly Dictionary<string, Win> _wins = new(StringComparer.Ordinal);
    readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);

    internal int WindowCount => _wins.Count;
    internal int JobCount => _jobs.Count;
    /// Does a copy, a move or another change to files still run (host thread)? One goes on when its window closes; reading does not count.
    public static bool Working => Current?._jobs.Values.Any(j => j.Kind == "op") == true;
    long Now() => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        _disk = _h.Disk ?? new FilesDisk();
        _home = FilesPaths.Real(_h.Home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\";
        _sysDrive = _h.SysDrive ?? Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
        _test = ctx.Flags.Test;
        Current = this;

        WindowCommands();
        ReadCommands();
        KeepCommands();
        OpCommands();
        ShellCommands();

        ctx.OnOption("*", (_, _) => ToAll("files.opts", new JsonObject { ["options"] = OptionsJson() }));
        ctx.OnChord(Chord, _ => { var r = Open(null, null, "Win+E", chord: true); if (!r.Ok) ctx.Log($"Win+E: {r.Error}"); });
        ctx.OnEnabled(on => { if (!on) foreach (string k in _wins.Keys.ToArray()) CloseWindow(k, "switched off in the tray"); });
        if (_h.Window) ctx.Health(true, Healthy); else ctx.Health(false, NoWindow);      // first: a helper that is up already answers the probe at once, and its word is the last one
        HelperEvents();
        LoadLast();
        return ValueTask.CompletedTask;
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        await FlushSavesAsync().ConfigureAwait(true);
        _lastTimer?.Dispose();
        foreach (string k in _wins.Keys.ToArray()) CloseWindow(k, "stopped");
        foreach (var j in _jobs.Values.ToArray())
        {
            if (j.Own != null) j.Own.Cancel();
            else if (j.Kind != "op") _ = Send("files.cancel", new JsonObject { ["job"] = j.Id }, 3000);
        }
        StopThumbs();
        _menus?.Stop();
        ToAll("files.off", new JsonObject());                               // a window kept ready is for a feature that runs
        if (Current == this) Current = null;
    }

    // ---- answers, events, calls -------------------------------------------------------------------------------------

    static ValueTask<CommandResult> V(CommandResult r) => new(r);
    static CommandResult Yes(JsonObject? o = null) => CommandResult.Success(El(o ?? new JsonObject()));
    static CommandResult No(string why) => CommandResult.Fail(why);
    /// A failure that carries more than its words (what to ask, that the test guard refused it).
    static CommandResult No(string why, JsonObject more) { more["reason"] = why; return new CommandResult(false, El(more), why); }
    static CommandResult DryRun(string why, JsonObject? o = null) { o ??= new JsonObject(); o["dryRun"] = true; o["reason"] = why; return Yes(o); }

    void Push(string win, string ev, JsonObject o) { if (!_wins.ContainsKey(win)) return; o["win"] = win; _ctx.Broadcast(ev, El(o)); }
    void ToAll(string ev, JsonObject o) => _ctx.Broadcast(ev, El(o));

    ValueTask<PlatformReply> Send(string verb, JsonObject args, int ms) => _ctx.Platform.CallAsync(verb, args, TimeSpan.FromMilliseconds(ms));

    /// A command of an open window: a closed or unknown window is told so, and nothing it throws is silent.
    void Cmd(string verb, Func<JsonElement, Win, ValueTask<CommandResult>> fn) => _ctx.Command(verb, async c =>
    {
        if (Str(c.Args, "win") is not { } key || !_wins.TryGetValue(key, out var w)) return No(GoneWords);
        try { return await fn(c.Args, w).ConfigureAwait(true); }
        catch (Exception e)
        {
            _ctx.Log($"{verb}: failed ({e.GetType().Name} 0x{e.HResult:x8})");
            return No($"Mantle Files could not do that: {FilesWords.Of(e)}");
        }
    });

    /// A tab id the window chose: a short string or a number, else null.
    static JsonNode? TabId(JsonElement a) => Get(a, "tab", out var t) && ((t.ValueKind == JsonValueKind.String && t.GetString()!.Length <= 64) || Num(a, "tab") != null) ? Node(t) : null;
    static string TabKey(string win, JsonNode? tab) => win + "|" + (tab?.ToJsonString() ?? "null");

    string NewJob(string kind) => $"f{kind[0]}{(_nextJob++).ToString(CultureInfo.InvariantCulture)}";

    // ---- windows ----------------------------------------------------------------------------------------------------

    void WindowCommands()
    {
        _ctx.Command("open", async c =>
        {
            if (!Get(c.Args, "win", out _)) return Open(Str(c.Args, "path"), Str(c.Args, "select"), Str(c.Args, "via") ?? "files.open");
            if (Str(c.Args, "win") is not { } key || !_wins.ContainsKey(key)) return No(GoneWords);
            return await OpenFileAsync(FilesPaths.Real(Str(c.Args, "path"))).ConfigureAwait(true);
        });
        Cmd("newwindow", (a, _) => V(Open(Str(a, "path"), null, "New window")));
        Cmd("boot", (_, w) => { w.Started = true; return V(Yes(Boot(w))); });
        Cmd("painted", (_, w) => { Painted(w, null); return V(Yes()); });
        Cmd("win", (a, w) =>
        {
            string? op = Str(a, "op");
            if (op is not ("close" or "min" or "max")) return V(No("unknown window button"));
            if (op == "close") { CloseWindow(w.Key, "closed by its button"); return V(Yes()); }
            Push(w.Key, "files.winop", new JsonObject { ["op"] = op });
            return V(Yes());
        });
        Cmd("shown", (a, w) =>
        {
            w.ShownTimer?.Dispose(); w.ShownTimer = null;
            w.Warm |= Is(a, "warm");                                        // it was the one kept ready (KeepReadyWindow)
            if (Str(a, "hwnd") is { } h && ulong.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out _)) w.Hwnd = h;
            if (Is(a, "ok"))
            {
                if (!w.Shown) w.ShownAfter = _clock.NowMs - w.OpenedAt;
                w.Shown = true;
                return V(Yes());
            }
            Forget(w.Key);
            _ctx.Log($"window did not open: {Str(a, "error") ?? "it did not say why"}");
            // whoever asked was told "opening": another window says it did not come, else File Explorer comes instead
            if (!w.ByChord && _wins.Count > 0) Push(_wins.Keys.Last(), "files.notice", new JsonObject { ["text"] = NoOpenWords });
            else ExplorerInstead("the window did not open", w.ByChord ? "Win+E" : w.Via);
            return V(Yes());
        });
        Cmd("closed", (_, w) => { Forget(w.Key); _ctx.Log($"window closed ({_wins.Count} open)"); return V(Yes()); });
        Cmd("place", (a, w) =>
        {
            double? x = Num(a, "x"), y = Num(a, "y"), wd = Num(a, "w"), h = Num(a, "h");
            if (x == null || y == null || !(wd >= MinW) || !(h >= MinH)) return V(No("that is not a window size Mantle Files can keep"));
            SaveLater("bounds", new JsonObject { ["x"] = Math.Round(x.Value), ["y"] = Math.Round(y.Value), ["width"] = Math.Round(wd.Value), ["height"] = Math.Round(h.Value) });
            return V(Yes());
        });
    }

    /// Files is on and has its window, so a folder may be sent here (Electron's listenerCount('mantle-open:files')).
    public bool Takes => !_stopped && _ctx.Enabled && _h.Window;

    /// <summary>files.js openWindow (:562-612): decides whether a window may open and where it starts, then asks the App for it.</summary>
    public CommandResult Open(string? path, string? select, string via, bool chord = false)
    {
        if (_stopped) return No(StoppedWords);
        if (!_ctx.Enabled) return No(OffWords);
        if (!_h.Window) return No(NoWindow);
        if (_wins.Count >= MaxWins) return No(FullWords);
        string? start = string.IsNullOrEmpty(path) ? null : FilesPaths.Norm(path);
        if (!string.IsNullOrEmpty(path) && start == null) return No(NotFolderWords);
        if (start != null && !FilesPaths.IsVirtual(start) && KindNow(start) == FilesPaths.Kind.File)
        {
            select = FilesPaths.Name(start);                       // "show in folder" of a file
            start = FilesPaths.Parent(start)!;
        }
        string? note = null, later = null;
        if (start == null)
        {
            var s = StartPath(out later);
            start = s.Path; select = s.Select; note = s.Note;
        }
        var w = new Win { Key = NewKey(), Start = start, Select = select, Notice = note, ByChord = chord, Via = via, OpenedAt = _clock.NowMs };
        w.Tabs.Add(start);
        int cascade = _wins.Count;
        _wins[w.Key] = w;
        if (chord) w.ShownTimer = _clock.Later(TimeSpan.FromMilliseconds(_test ? TestShownWaitMs : ShownWaitMs), () =>   // PKG-048; a slow test machine keeps its window
        {
            w.ShownTimer = null;
            if (_stopped || w.Shown || !_wins.ContainsKey(w.Key)) return;
            CloseWindow(w.Key, "it did not say it opened");
            ExplorerInstead("the window did not say it opened");
        });
        w.PaintTimer = _clock.Later(TimeSpan.FromMilliseconds(PaintWaitMs), () => Painted(w, $"did not paint its first view within {PaintWaitMs / 1000} s"));
        var o = new JsonObject
        {
            ["path"] = start, ["select"] = select, ["note"] = note, ["via"] = via, ["test"] = _test,
            ["cascade"] = cascade, ["bounds"] = Node(Setting("bounds")),
        };
        if (CachedFor(start) is { } L) o["cache"] = L.Json(FilesViews.Get(Setting("views"), start));
        Push(w.Key, "files.window", o);
        _ctx.Log($"window opened ({_wins.Count} open){(_test ? ": test mode" : "")}");
        if (later != null) _ = VerifyStartAsync(w, later);
        return Yes(new JsonObject { ["win"] = w.Key, ["shown"] = !_test });
    }

    /// files.js openTimeline: one line for each open, with how long it took, or why it never got there. Warm = the window kept ready.
    void Painted(Win w, string? why)
    {
        if (w.PaintTimer == null) return;                          // said already, or closed before it got there
        w.PaintTimer.Dispose(); w.PaintTimer = null;
        string shown = w.ShownAfter < 0 ? "-" : $"{w.ShownAfter} ms", painted = why == null ? $"{_clock.NowMs - w.OpenedAt} ms" : "-";
        _ctx.Log($"opened ({(w.Warm ? "warm" : "cold")}) via {w.Via}: shown {shown}, painted {painted}{(why == null ? "" : "; " + why)}");
    }

    /// Win+E is taken from Windows, so a window that does not come must not leave the user with nothing.
    void ExplorerInstead(string why, string via = "Win+E")
    {
        if (_test) { _ctx.Log($"{via}: {why}; test mode: would open File Explorer"); return; }
        string? err;
        try { err = _h.Explorer != null ? _h.Explorer() : StartExplorer(); } catch (Exception e) { err = e.GetType().Name; }
        _ctx.Log(err == null ? $"{via}: {why}; opened File Explorer instead" : $"{via}: {why}, and File Explorer did not open either ({err})");
    }
    static string? StartExplorer()
    {
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        return null;
    }

    string NewKey() => $"w{_nextWin++}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(9)).ToLowerInvariant()}";

    JsonObject Boot(Win w)
    {
        var o = new JsonObject
        {
            ["win"] = w.Key, ["path"] = w.Start, ["select"] = w.Select, ["options"] = OptionsJson(), ["test"] = _test, ["sandbox"] = _sandbox.Root,
            ["home"] = _home, ["pins"] = PinRows(), ["undo"] = LabelJson(UndoLabel), ["redo"] = LabelJson(RedoLabel), ["sep"] = "\\",
            ["notice"] = w.Notice ?? _helperWhy, ["names"] = NamesJson(),
        };
        if (!w.CacheSent && CachedFor(w.Start) is { } L) { w.CacheSent = true; o["cache"] = L.Json(FilesViews.Get(Setting("views"), w.Start)); }
        return o;
    }
    static JsonObject? LabelJson(string? label) => label == null ? null : new JsonObject { ["label"] = label };

    void Forget(string key)
    {
        if (!_wins.Remove(key, out var w)) return;
        w.ShownTimer?.Dispose();
        w.PaintTimer?.Dispose(); w.PaintTimer = null;
        foreach (string k in _watchers.Keys.Where(k => k.StartsWith(key + "|", StringComparison.Ordinal)).ToArray()) Unwatch(k);
        foreach (var j in _jobs.Values.Where(j => j.Win == key).ToArray())
        {
            if (j.Kind == "op") continue;                          // a copy goes on when its window closes
            _jobs.Remove(j.Id);
            if (j.Own != null) j.Own.Cancel(); else _ = Send("files.cancel", new JsonObject { ["job"] = j.Id }, 3000);
        }
    }

    void CloseWindow(string key, string why)
    {
        if (!_wins.ContainsKey(key)) return;
        Push(key, "files.close", new JsonObject { ["why"] = why });
        Forget(key);
        _ctx.Log($"window closed ({why}; {_wins.Count} open)");
    }

    // ---- where a window starts --------------------------------------------------------------------------------------

    IEnumerable<(string Path, string Type)>? Drives() => _roots is { } r && Get(r, "drives", out var d) && d.ValueKind == JsonValueKind.Array
        ? d.EnumerateArray().Select(x => (Str(x, "path") ?? "", Str(x, "type") ?? "")).ToArray() : null;
    bool MayBlock(string p) => FilesPaths.StatMayBlock(p, Drives(), _sysDrive);
    /// A path that could block (a share, a network drive, a letter not named yet) is taken as a folder and checked later.
    FilesPaths.Kind KindNow(string p) => MayBlock(p) ? FilesPaths.Kind.Dir : _disk.Kind(p);

    FilesPaths.Start StartPath(out string? later)
    {
        later = null;
        if (Choice("startIn", "last", "home") == "home") return new(FilesPaths.Home);
        string? saved = LastSaved();
        var s = FilesPaths.StartFolder(saved, KindNow);
        if (s.Note == null && s.Select == null && !FilesPaths.IsVirtual(s.Path) && MayBlock(s.Path)) { later = saved; return s; }
        if (s.Note != null) _ctx.Log($"start folder: {(s.Path == FilesPaths.Home ? "Home" : "a folder above it")} (the saved last folder is gone)");
        else if (s.Select != null) _ctx.Log("start folder: the saved last folder was a file; opened the folder it is in");
        return s;
    }

    /// <summary>files.js verifyStart (:256-307): the saved folder is on a drive that may block, so it is checked off the host
    /// thread, a level at a time, 3 s in all. A drive that does not answer leaves the window where it is and says so.</summary>
    async Task VerifyStartAsync(Win w, string saved)
    {
        string opened = w.Start;
        var chain = FilesPaths.StartChain(saved);
        if (chain.Count == 0) return;
        var known = new Dictionary<string, FilesPaths.Kind>(StringComparer.OrdinalIgnoreCase);
        bool late = false, unreachable = false, over = false;
        var end = new TaskCompletionSource();
        using (_clock.Later(TimeSpan.FromMilliseconds(VerifyMs), () => { over = true; end.TrySetResult(); }))
            foreach (string p in chain)
            {
                var ask = Task.Run(() => _disk.Kind(p));
                await Task.WhenAny(ask, end.Task).ConfigureAwait(true);
                if (over || !ask.IsCompletedSuccessfully) { late = true; break; }
                var k = ask.Result;
                if (p == chain[0] && k == FilesPaths.Kind.Unreachable) { unreachable = true; break; }
                known[p] = k == FilesPaths.Kind.Unreachable ? FilesPaths.Kind.Gone : k;
                if (k == FilesPaths.Kind.Dir) break;
            }
        if (_stopped || !_wins.TryGetValue(w.Key, out var same) || same != w) return;
        string? text = null;
        FilesPaths.Start? s = null;
        if (late) text = $"Your last folder's drive did not answer within {VerifyMs / 1000} s, so Mantle Files could not check that folder; if the list stays empty, the drive is offline.";
        else if (unreachable) text = "Your last folder's drive could not be reached, so Mantle Files could not open that folder; the drive may be offline.";
        else
        {
            s = FilesPaths.StartFolder(saved, p => known.TryGetValue(p, out var k) ? k : FilesPaths.Kind.Gone);
            if (FilesPaths.Same(s.Path, opened) && s.Select == null) return;
        }
        if (s != null && !w.Started)
        {
            w.Start = s.Path; w.Select = s.Select; w.Tabs = new() { s.Path }; w.Active = 0;
            if (s.Note != null) w.Notice = s.Note;
        }
        else if (s != null)
        {
            if (!FilesPaths.Same(w.Tabs.ElementAtOrDefault(w.Active), opened)) { _ctx.Log("start folder: checked late, but the window had already moved on; left as it is"); return; }
            Push(w.Key, "files.nav", new JsonObject { ["path"] = s.Path, ["select"] = s.Select });
            if (s.Note != null) Push(w.Key, "files.notice", new JsonObject { ["text"] = s.Note });
        }
        else if (!w.Started) w.Notice = text;
        else Push(w.Key, "files.notice", new JsonObject { ["text"] = text });
        _ctx.Log($"start folder: the saved last folder was checked late: {(late ? "no answer in time" : unreachable ? "not reachable" : s!.Select != null ? "a file" : "gone")}");
    }

    async ValueTask<CommandResult> OpenFileAsync(string? p)
    {
        if (p == null) return No("nothing to open");
        if (_test) return DryRun("test mode: would open it in its app");
        string? err = await (_h.OpenFile ?? ShellOpen)(p).ConfigureAwait(true);
        if (err != null) return No($"Windows could not open it ({err})");
        var recent = new JsonArray((JsonNode?)new JsonObject { ["path"] = p, ["n"] = FilesPaths.Name(p), ["d"] = 0, ["m"] = Now() });
        var old = Setting("recent");
        if (old.ValueKind == JsonValueKind.Array)
            foreach (var x in old.EnumerateArray().Where(x => Str(x, "path") is { } q && !FilesPaths.Same(q, p)).Take(49)) recent.Add(Node(x));
        SaveLater("recent", recent);
        return Yes();
    }
    static Task<string?> ShellOpen(string p) => Task.Run<string?>(() =>
    {
        try { using var _ = Process.Start(new ProcessStartInfo(p) { UseShellExecute = true, WorkingDirectory = FilesPaths.Parent(p) ?? "" }); return null; }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return null; }     // the user said no to the prompt
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1155) { return "no app is set to open this kind of file"; }
        catch (Exception e) { return FilesWords.Of(e); }
    });
}
