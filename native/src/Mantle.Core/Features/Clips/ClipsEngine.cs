using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Clips;

/// Everything the engine reaches the world through.
public sealed record ClipsWorld(
    IPlatform Platform,
    HostClock Clock,
    IClipsFiles Files,
    IClipsSurface? Surface,
    // Raises one event for the pages: (name without "clips.", payload).
    Action<string, JsonObject> Push,
    Action<string> Log,
    // Opens a folder or an address with Windows: null, or why not.
    Func<string, string?> Open,
    // Hands Win+G to Windows (a reason) or takes it back (null).
    Action<string?> KeysAway,
    // Is Mantle's own region recorder there?
    Func<bool> HasScreenRec,
    // Where thumbnails and meta.json are kept.
    string ThumbDir,
    // The folder to use instead of Windows' own (always set in a test Mantle).
    string? FixedFolder,
    bool Test,
    // In a test Mantle: treat the sidecar's dry-run reply as a real press. No key is ever sent from a test Mantle.
    bool FakeRecorder,
    CancellationToken Stopping,
    // In a test Mantle: delete moves a clip into this folder and undo brings it back, so a test never uses the real Recycle Bin.
    string? TestBin = null);

/// <summary>lane rec-1221: Clips' behaviour (lib/features/clips.js): where a Win+G goes, starting and stopping Windows' own
/// recorder, and watching its file. The gallery's half is in ClipsLibrary.cs. Host thread only; file work runs on the pool.
///
/// WHAT IT COSTS: nothing until used. One 1 s look at the folder while a recording runs or is starting, one folder watch
/// while the gallery is open, one 5 s look while an exclusive full-screen game has Win+G; none of them while resting.</summary>
public sealed partial class ClipsEngine
{
    public const int PanelIdleMs = 90_000, StartWaitMs = 15_000, RecPollMs = 1000, AwayPollMs = 5000, EndQuietMs = 4000, OpDoneMs = 15_000,
        EncodeWaitMs = 30 * 60_000, FolderDebounceMs = 400, FolderLongestMs = 3000, StartSlackMs = 1500, GrowLookMs = 700;
    public const string GameBarUri = "ms-gamebar://launch/activate";
    public const string OffSetting = "the Win+G setting is off", Exclusive = "an exclusive full-screen app is in front";
    public const string NoSurface = "the Record panel is not in this version of Mantle yet, so Win+G is Windows' Game Bar";
    public const string NoStart = "Windows did not start a recording within 15 s (Game Bar may be off in Settings > Gaming, or this app cannot be recorded)";
    public const string Unreadable = "could not read the Captures folder";

    readonly ClipsWorld _w;
    bool _stopped, _off, _winG = true;
    bool Gone => _stopped || _off;

    /// Is a recording running or about to, or is a clip being cut? Null: one ran when Clips was switched off, and nothing looks at it since.
    internal bool? Busy => _trimming ? true : !(_on || _pending != null) ? false : Gone ? null : true;
    string? _rest;                    // why Mantle rests, or null

    string? _folder;                  // from Windows; null = not read yet
    bool? _mic;

    ClipsTarget? _target;
    int _quns = -1;

    // the recording
    bool _on;
    long? _since;
    string? _file, _app, _by, _recWhy, _pendingApp;
    long? _pending;                   // when Win+Alt+R was pressed, until Windows' file appears
    IDisposable? _recTimer;
    bool _recBusy;

    // the panel
    bool _shown;
    int _panelH = 260, _seq;
    /// What clips.debug says in a test Mantle: presses that asked for the panel, windows made for it, the last time to its first
    /// painted frame, and looks at whether Win+G can come back.
    internal int Opens => _seq;
    internal int PanelMakes { get; private set; }
    internal long? LastOpenMs { get; private set; }
    internal int AwayChecks { get; private set; }
    long _openedAt;
    string _openVia = "";
    bool _openCold;
    IDisposable? _idle, _hold;

    // Win+G handed to Windows for an exclusive full-screen game
    long? _away;
    IDisposable? _awayTimer, _awaySub;
    bool _awayBusy, _awayAgain;

    public ClipsEngine(ClipsWorld world) => _w = world;

    long Now => _w.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    TimeZoneInfo Zone => _w.Clock.Time.LocalTimeZone;
    public bool PanelShown => _shown;
    public bool Recording => _on;
    public bool Polling => _recTimer != null || _recBusy;
    public bool Watching => _watch != null;
    public string? AwayWhy => _w.Surface == null ? NoSurface : !_winG ? OffSetting : _away != null ? Exclusive : null;

    // ---- life --------------------------------------------------------------------------------------------------------------

    public void Start(bool winG)
    {
        _winG = winG;
        _w.Surface?.Attach(() => GalleryClosed());
        _w.KeysAway(AwayWhy);
    }

    /// The sidecar is (again) there: where does Windows keep captures, and is its microphone on?
    public async Task OnReadyAsync()
    {
        PlatformReply r = await _w.Platform.CallAsync("gaming.get", new JsonObject(), Ms(6000), _w.Stopping).ConfigureAwait(true);
        if (Gone || !r.Ok) return;    // the fallback folder stays, and the mic row says it does not know
        if (Prop(r.Result, "folder") is { } f) {
            string? path = f.ValueKind == JsonValueKind.String ? f.GetString() : Str(f, "path") ?? Str(f, "value");
            if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)) _folder = path;
        }
        if (Prop(r.Result, "mic") is { } mic && Flag(mic, "on") is { } on) _mic = on;
        PushState();
    }

    public void Stop()
    {
        if (_stopped) return;
        LetGo("Clips stopped");
        _stopped = true;
        _undo.Clear();
    }

    /// Switched off or on in the tray menu. Off lets everything go at once: no panel, no gallery, no look at Windows' folder.
    /// (Win+G itself is the host's: it takes a switched-off feature's keys away.) A recording Windows is making goes on.
    public void Switch(bool on)
    {
        if (_stopped || on != _off) return;
        if (!on) { LetGo("Clips was switched off"); _off = true; return; }
        _off = false;
        SchedulePoll();
    }

    void LetGo(string why)
    {
        _recTimer?.Dispose(); _idle?.Dispose(); _hold?.Dispose();
        _recTimer = _idle = _hold = null;
        EndAway();
        StopWatch();
        if (_w.Surface != null) {
            _w.Surface.DropPanel(why);
            if (_galleryOpen) _w.Surface.GalleryWindow("close");
        }
        _shown = _galleryOpen = false;
    }

    public void OnRest(bool on, string? why)
    {
        if (on) {
            _rest = string.IsNullOrEmpty(why) ? "a game" : why;
            EndAwayTimer();                                   // the sidecar's own window event still brings Win+G back
            StopWatch();
            if (!_shown) { _recTimer?.Dispose(); _recTimer = null; }
        } else {
            _rest = null;
            EndAway();
            _w.KeysAway(AwayWhy);
            if (_galleryOpen) { StartWatch(); _w.Push("changed", new JsonObject()); }
            SchedulePoll();
        }
        if (_shown) PushState();
    }

    public void SetWinG(bool on)
    {
        _winG = on;
        _w.KeysAway(AwayWhy);
    }

    public string Folder => _w.FixedFolder ?? _folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");

    // ---- the window in front ---------------------------------------------------------------------------------------------

    async Task<ClipsTarget?> ReadTargetAsync()
    {
        PlatformReply r = await _w.Platform.CallAsync("record.target", new JsonObject(), Ms(1500), _w.Stopping).ConfigureAwait(true);
        if (!r.Ok) return null;
        JsonElement o = r.Result;
        _quns = (int)(Num(o, "quns") ?? -1);
        string hwnd = Prop(o, "hwnd") is { } h ? h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : h.ValueKind == JsonValueKind.Number ? h.GetRawText() : "" : "";
        return new ClipsTarget(hwnd, Str(o, "exe"), Str(o, "title"), Flag(o, "desktop") == true, Flag(o, "mantle") == true, Str(o, "game"), _quns);
    }

    public JsonObject State()
    {
        ClipsPlan p = ClipsCore.RecordPlan(_target, _rest != null, _quns, _on);
        return new JsonObject {
            ["rec"] = new JsonObject { ["on"] = _on, ["since"] = _since, ["pending"] = _pending != null, ["by"] = _by, ["why"] = _recWhy },
            ["app"] = _on || _pending != null ? _app ?? _pendingApp ?? "" : ClipsCore.AppLabel(_target),
            ["plan"] = new JsonObject { ["can"] = p.Can, ["how"] = p.How, ["why"] = p.Why, ["game"] = p.Game },
            ["mic"] = _mic,
            ["screenrec"] = _w.HasScreenRec(),
            ["now"] = Now,
        };
    }

    void PushState(Action<JsonObject>? more = null)
    {
        if (Gone || !_shown && more == null && !_galleryOpen) return;
        JsonObject s = State();
        more?.Invoke(s);
        _w.Push("state", s);
    }

    /// A click gave the panel itself the keyboard: what it is about to record stays the app that was in front before it. Whether
    /// Record may press its keys is asked of the window really in front (RecordAsync).
    ClipsTarget? Kept(ClipsTarget? t) => t is { Mantle: true, Title: ClipsCore.PanelTitle } && _target != null ? _target : t;

    public async Task<CommandResult> StateAsync()
    {
        ClipsTarget? t = await ReadTargetAsync().ConfigureAwait(true);
        if (t != null) _target = Kept(t);
        await LookForRecordingAsync(false).ConfigureAwait(true);
        JsonObject s = State();
        s["ok"] = true;
        s["last"] = await LastAsync().ConfigureAwait(true);
        return Good(s);
    }

    async Task<JsonObject?> LastAsync()
    {
        IReadOnlyList<ClipsFile> files;
        try { files = await ListAsync().ConfigureAwait(true); } catch (Exception e) when (IsFile(e)) { return null; }   // the gallery says why
        ClipsItem? it = ClipsCore.Gallery(files, null, Now, null, null, Zone).Items.FirstOrDefault();
        if (it == null) return null;
        var (thumb, _) = await ThumbAsync(it.Name).ConfigureAwait(true);
        return new JsonObject { ["name"] = it.Name, ["kind"] = it.Kind, ["title"] = it.Title, ["at"] = it.At, ["thumb"] = thumb };
    }

    // ---- Win+G ---------------------------------------------------------------------------------------------------------------

    /// One Win+G (or the clips.panel command).
    public async Task<CommandResult> PressAsync(string via)
    {
        ClipsTarget? t = await ReadTargetAsync().ConfigureAwait(true);
        if (Gone) return CommandResult.Fail("Mantle Clips has stopped");
        _target = _shown ? Kept(t) : t;
        if (t == null) _quns = -1;
        ClipsRoute route = _w.Surface == null ? new("gamebar", NoSurface) : ClipsCore.Route(true, _winG, _quns, ClipsCore.KnownGame(t) ?? _rest);
        if (route.To == "gamebar") return OpenGameBar(route.Why);
        _seq++;
        _openedAt = _w.Clock.NowMs;
        _openVia = via;
        _recWhy = _pending == null && !_on ? null : _recWhy;       // the last warning clears on the next open
        _idle?.Dispose(); _idle = null;
        ClipsShown shown = _w.Surface!.ShowPanel(_panelH);
        _openCold = shown.Cold;
        if (shown.Ok && shown.Cold) PanelMakes++;
        if (!shown.Ok) {
            string why = shown.Why ?? "its window could not be made";
            _w.Log($"record panel: not shown ({why}), so Win+G opened Windows' Game Bar");
            return OpenGameBar($"the Record panel could not open ({why})");
        }
        _shown = true;
        int seq = _seq;
        PushState(s => { s["open"] = true; s["seq"] = seq; });
        long ms = _w.Clock.NowMs - _openedAt;
        _w.Log($"record panel: opened by {via} in {ms} ms{(shown.Cold ? " (made)" : "")}{(_rest != null ? $" ({_rest})" : "")}");
        SchedulePoll();
        _ = FinishOpenAsync(seq);
        return Good(new JsonObject { ["ok"] = true, ["to"] = "panel", ["ms"] = ms, ["cold"] = shown.Cold, ["seq"] = seq });
    }

    async Task FinishOpenAsync(int seq)
    {
        try {
            await LookForRecordingAsync(true).ConfigureAwait(true);
            if (Gone || !_shown || _seq != seq) return;         // closed or switched off meanwhile: the folder is left alone
            JsonObject? last = await LastAsync().ConfigureAwait(true);
            if (!Gone && _shown && _seq == seq) PushState(s => s["last"] = last);
        } catch (OperationCanceledException) { }
        catch (Exception e) { _w.Log($"record panel: its details did not load ({e.GetType().Name})"); }
    }

    CommandResult OpenGameBar(string why)
    {
        _w.Log("Win+G: " + why);
        if (_quns == 3 && _w.Surface != null) GoAway();
        string? failed;
        if (_w.Test) { _w.Log($"Win+G: would open {GameBarUri} (test: not opened)"); failed = null; }
        else failed = _w.Open(GameBarUri);
        if (failed != null) {
            string said = $"Windows did not open the Game Bar ({failed})";
            _w.Log("Win+G: " + said);
            return Bad(said, new JsonObject { ["to"] = "gamebar" });
        }
        return Good(new JsonObject { ["ok"] = true, ["to"] = "gamebar", ["why"] = why });
    }

    void GoAway()
    {
        if (_away != null) return;
        _away = _w.Clock.NowMs;
        _w.KeysAway(AwayWhy);
        _awaySub = _w.Platform.On("windows", e => { _ = CheckAwayAsync("a window change"); });
        if (_rest == null) AwayLater();
    }

    void AwayLater()
    {
        _awayTimer?.Dispose();
        _awayTimer = _w.Clock.Later(Ms(AwayPollMs), () => { _awayTimer = null; _ = CheckAwayAsync("the backstop"); });
    }

    void EndAwayTimer() { _awayTimer?.Dispose(); _awayTimer = null; }

    void EndAway()
    {
        EndAwayTimer();
        _awaySub?.Dispose(); _awaySub = null;
        _away = null;
    }

    async Task CheckAwayAsync(string by)
    {
        if (_away == null || Gone) return;
        AwayChecks++;
        if (_awayBusy) { _awayAgain = true; return; }     // the window may have changed after that read
        _awayBusy = true;
        try {
            do {
                _awayAgain = false;
                ClipsTarget? t = await ReadTargetAsync().ConfigureAwait(true);
                if (Gone || _away is not { } since) return;
                if (t != null && _quns != 3) {
                    EndAway();
                    _w.KeysAway(AwayWhy);
                    _w.Log($"Win+G: Mantle's again (the exclusive full-screen app is gone; seen by {by} after {Math.Round((_w.Clock.NowMs - since) / 1000.0)} s)");
                    return;
                }
            } while (_awayAgain);
        } catch (OperationCanceledException) { }
        finally {
            _awayBusy = false;
            if (_away != null && !Gone && _rest == null) AwayLater();
        }
    }

    public CommandResult HidePanel(string why)
    {
        _hold?.Dispose(); _hold = null;
        if (!_shown) return Good(new JsonObject { ["ok"] = true });
        _shown = false;
        _w.Push("hide", new JsonObject { ["why"] = why });
        _w.Surface?.HidePanel(why);
        _idle?.Dispose();
        _idle = _w.Clock.Later(Ms(PanelIdleMs), () => { _idle = null; if (!_shown && !Gone) _w.Surface?.DropPanel("unused for 90 s"); });
        if (_rest != null) { _recTimer?.Dispose(); _recTimer = null; }
        return Good(new JsonObject { ["ok"] = true });
    }

    /// A test Mantle's panel closes by itself after this long (60 s at most).
    public void HoldPanel(double ms)
    {
        _hold?.Dispose();
        _hold = _w.Clock.Later(Ms(Math.Clamp(ms, 0, 60_000)), () => { _hold = null; HidePanel("the test's time is up"); });
    }

    public CommandResult Size(double? h)
    {
        if (h is not { } v || !(v > 40 && v < 900)) return CommandResult.Fail("the panel's height must be between 40 and 900");
        _panelH = (int)Math.Round(v) + 2 * ClipsCore.Margin;
        if (_shown) _w.Surface?.ResizePanel(_panelH);
        return Good(new JsonObject { ["ok"] = true });
    }

    public CommandResult Painted(double? seq, string? how)
    {
        if (seq is not { } n || (int)n != _seq || !_shown) return Good(new JsonObject { ["ok"] = true, ["stale"] = true });
        long ms = _w.Clock.NowMs - _openedAt;
        LastOpenMs = ms;
        _w.Log($"record panel: on screen {ms} ms after {_openVia}{(_openCold ? " (window made)" : "")}{(string.IsNullOrEmpty(how) ? "" : $" ({how})")}");
        return Good(new JsonObject { ["ok"] = true, ["ms"] = ms });
    }

    // ---- record -----------------------------------------------------------------------------------------------------------------

    bool _pressing;

    /// Record, or Stop while one runs: Windows' own Win+Alt+R, pressed by the sidecar for the window in front. Never for a game.
    public async Task<CommandResult> RecordAsync()
    {
        if (_pending != null || _pressing) return Good(With(State(), "ok", true, "why", "waiting for Windows to start"));
        _pressing = true;
        try {
            ClipsTarget? t = await ReadTargetAsync().ConfigureAwait(true);
            _target = Kept(t);
            if (t == null) return Refuse("Mantle could not read which window is in front, so nothing was sent", "none");
            ClipsPlan plan = ClipsCore.RecordPlan(t, _rest != null, _quns, _on);
            if (!plan.Can) return Refuse(plan.Why, plan.How);
            // a test Mantle never sends a key, whatever its settings: the sidecar only says what it would press
            PlatformReply r = await _w.Platform.CallAsync("record.keys", new JsonObject { ["hwnd"] = t.Hwnd, ["dryRun"] = _w.Test }, Ms(3000), _w.Stopping).ConfigureAwait(true);
            if (!r.Ok) return Refuse(r.Error ?? "Windows did not take the keys", "keys");
            if (_w.Test && !_w.FakeRecorder)
                return Good(With(State(), "ok", true, "dryRun", true, "would", Str(r.Result, "would") ?? "Win+Alt+R"));
            _recWhy = null;
            if (_on) {
                _w.Log("record: Stop pressed");
                SchedulePoll();
                JsonObject s = With(State(), "stopping", true);
                PushState(x => x["stopping"] = true);
                s["ok"] = true;
                return Good(s);
            }
            _pending = Now;
            _pendingApp = ClipsCore.AppLabel(t);
            _w.Log("record: Win+Alt+R sent, waiting for Windows");
            SchedulePoll();
            PushState();
            return Good(With(State(), "ok", true));
        } finally { _pressing = false; }
    }

    CommandResult Refuse(string why, string how)
    {
        JsonObject s = State();
        s["how"] = how;
        PushState();
        return Bad(why, s);
    }

    bool NeedsPoll => !Gone && (_on || _pending != null) && (_rest == null || _shown);

    void SchedulePoll()
    {
        if (!NeedsPoll || _recTimer != null || _recBusy) return;
        _recTimer = _w.Clock.Later(Ms(RecPollMs), () => { _recTimer = null; _ = PollAsync(); });
    }

    async Task PollAsync()
    {
        if (_recBusy || Gone) return;
        _recBusy = true;
        bool changed = false;
        try {
            changed = await LookAsync().ConfigureAwait(true);
        } catch (OperationCanceledException) { }
        catch (Exception e) {
            string why = IsFile(e) ? $"{Unreadable} ({ClipsWords.Of(e)})" : $"the recording could not be checked ({PlatformWords.Why(e)})";
            if (_recWhy != why) { _recWhy = why; _w.Log("record: " + why); changed = true; }
            if (_pending is { } at && Now - at > StartWaitMs) { _pending = null; changed = true; }
        } finally {
            _recBusy = false;
            SchedulePoll();
        }
        if (changed) PushState();
    }

    /// One look at the recording's file. True = the state changed.
    async Task<bool> LookAsync()
    {
        if (_pending is { } at) {
            ClipsFile? born = (await ListAsync().ConfigureAwait(true))
                .Where(f => ClipsCore.KindOf(f.Name) == "video" && f.BirthMs >= at - StartSlackMs).OrderByDescending(f => f.BirthMs).FirstOrDefault();
            if (_pending == null || Gone) return false;
            if (born != null) {
                Began(born, "mantle", _pendingApp);
                _w.Log("record: Windows is recording (started)");
                return true;
            }
            if (Now - at <= StartWaitMs) return false;
            _pending = null;
            _recWhy = NoStart;
            _w.Log("record: " + NoStart);
            return true;
        }
        if (!_on || _file == null) return false;
        string path = Path.Combine(Folder, _file);
        ClipsFile? st = await Task.Run(() => _w.Files.Stat(path)).ConfigureAwait(true);
        if (!_on || Gone) return false;
        bool cleared = _recWhy != null;
        _recWhy = null;
        if (st != null && Now - st.MtimeMs <= EndQuietMs) return cleared;
        long end = st != null ? st.MtimeMs : Now;
        _w.Log($"record: the recording ended ({ClipsCore.Clock(end - (_since ?? end))})");
        _on = false; _since = null; _file = null; _app = null; _by = null;
        if (_galleryOpen) _w.Push("changed", new JsonObject());
        if (_shown) _ = NewLastAsync(_seq);
        return true;
    }

    /// The panel stands while its recording ends: what was just recorded is its last clip now, not at the next Win+G.
    async Task NewLastAsync(int seq)
    {
        try {
            JsonObject? last = await LastAsync().ConfigureAwait(true);
            if (!Gone && _shown && _seq == seq) PushState(s => s["last"] = last);
        } catch (OperationCanceledException) { }
        catch (Exception e) { _w.Log($"record panel: the new clip did not load ({e.GetType().Name})"); }
    }

    void Began(ClipsFile f, string by, string? app)
    {
        _on = true; _pending = null; _pendingApp = null; _recWhy = null;
        _since = f.BirthMs; _file = f.Name; _by = by; _app = app;
    }

    /// <summary>A recording started outside Mantle (the user's own Win+Alt+R): the newest video written within the last 3 s that
    /// still grows. While resting nothing is polled, so an ended recording is noticed here too.</summary>
    async Task LookForRecordingAsync(bool grow)
    {
        if (_recBusy) return;
        if (_on || _pending != null) {
            if (_recTimer == null) await PollAsync().ConfigureAwait(true);
            return;
        }
        if (!grow) return;
        ClipsFile? a;
        try { a = (await ListAsync().ConfigureAwait(true)).Where(f => ClipsCore.KindOf(f.Name) == "video").OrderByDescending(f => f.MtimeMs).FirstOrDefault(); }
        catch (Exception e) when (IsFile(e)) { return; }            // the gallery says why
        if (a == null || Now - a.MtimeMs > 3000) return;
        await Delay(GrowLookMs).ConfigureAwait(true);
        if (Gone || _on || _pending != null) return;
        ClipsFile? b;
        try { b = await Task.Run(() => _w.Files.Stat(Path.Combine(Folder, a.Name))).ConfigureAwait(true); } catch (Exception e) when (IsFile(e)) { return; }
        if (b == null || Gone || _on || _pending != null || b.Size == a.Size && b.MtimeMs == a.MtimeMs) return;
        Began(b, "windows", null);
        _w.Log("record: a recording started in Windows is running");
        SchedulePoll();
        PushState();
    }

    Task Delay(int ms)
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _w.Clock.Later(Ms(ms), () => t.TrySetResult());
        return t.Task;
    }

    // ---- the microphone --------------------------------------------------------------------------------------------------------

    /// Windows' own "turn on microphone by default when recording".
    public async Task<CommandResult> MicAsync(bool on)
    {
        PlatformReply r = await _w.Platform.CallAsync("gaming.set", new JsonObject { ["key"] = "mic", ["value"] = on, ["dryRun"] = _w.Test }, Ms(4000), _w.Stopping).ConfigureAwait(true);
        if (!r.Ok) return Bad(r.Error ?? "Windows did not take the setting", new JsonObject { ["mic"] = _mic });
        if (!_w.Test) _mic = on;
        PushState();
        return Good(new JsonObject { ["ok"] = true, ["mic"] = _w.Test ? on : _mic, ["dryRun"] = _w.Test, ["note"] = _on ? "from the next recording" : null });
    }

    // ---- small things ------------------------------------------------------------------------------------------------------------

    static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
    static bool IsFile(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    internal static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
    internal static CommandResult Good(JsonObject o) => CommandResult.Success(El(o));

    /// A refusal that carries what the page shows with it.
    internal static CommandResult Bad(string why, JsonObject? more = null)
    {
        JsonObject o = more ?? new JsonObject();
        o["ok"] = false;
        o["why"] = why;
        return new CommandResult(false, El(o), why);
    }

    static JsonObject With(JsonObject o, params object[] pairs)
    {
        for (int i = 0; i + 1 < pairs.Length; i += 2) {
            string k = (string)pairs[i];
            if (pairs[i + 1] is bool b) o[k] = b; else o[k] = (string)pairs[i + 1];
        }
        return o;
    }

    static JsonElement? Prop(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out JsonElement v) ? v : null;
    internal static string? Str(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    internal static double? Num(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double d) ? d : null;
    internal static bool? Flag(JsonElement o, string k) => Prop(o, k) switch { { ValueKind: JsonValueKind.True } => true, { ValueKind: JsonValueKind.False } => false, _ => null };
}
