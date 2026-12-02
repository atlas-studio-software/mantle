using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;

namespace Mantle.Core.Features.TaskManager;

/// <summary>
/// Round 3c, App half: [Feature("taskmgr")], Mantle's task manager (TM-001), ported for FUNCTION from Electron master 6f5735bb
/// lib/features/taskmgr.js (module :1551-1560: on by default, chords [Ctrl+Shift+Esc], rest: true) and lib/features.js
/// (:33 the chord's line, :41 the chord table).
/// <list type="bullet">
/// <item>Ctrl+Shift+Esc, exactly (Esc, Ctrl+Esc and Alt+Esc stay Windows': ChordTable and the sidecar's hook decide that), opens
/// the window or brings it forward. The host takes the chord only while the feature is on, healthy, live and not resting.</item>
/// <item>The game hand-back (taskmgr.js:15-16): Rest = true, so a game start stops the feature (the window is closed) and the
/// host gives Ctrl+Shift+Esc back to Windows' Task Manager for the game; the wake takes it again.</item>
/// <item>Without a window (<see cref="Host.Window"/> false) it stays unhealthy, so the chord stays Windows' own.</item>
/// <item>Samples (taskmgr.snapshot) ONLY while the window is visible: every 1.5 s focused, every 3 s behind other windows,
/// never minimised or hidden (taskmgr.js schedule :160-174).</item>
/// <item>Close, Force close (with the window's confirm) through <see cref="TaskMgrActs"/>; Trim is kept in Core but the v1
/// window does not offer it.</item>
/// <item>Icons: a few per sample through the host's shared icon resolver (taskmgr.js pumpIcons :176-194, 6 per tick).</item>
/// <item>The window's place and size live in this feature's settings store (key "place").</item>
/// <item>The log gets pids, counts, MB and states only.</item>
/// </list>
/// </summary>
[Feature("taskmgr", "Task manager (free RAM for games)", true, Chords = new[] { Chord }, Rest = true)]
public sealed class TaskMgrFeature : IFeature
{
    public const string Chord = "Ctrl+Shift+Esc";
    public const string ModelEvent = "taskmgr.model", IconsEvent = "taskmgr.icons", OpenEvent = "taskmgr.open", CloseEvent = "taskmgr.close";
    public const string Healthy = "Ctrl+Shift+Esc opens Mantle's task manager";
    public const string NoWindow = "the task manager's window is not set up, so Ctrl+Shift+Esc stays Windows' own";
    /// The spec's "Refused open" words (TASK-MANAGER.md "States").
    public const string OffWords = "Mantle's task manager is switched off in Mantle Settings; Windows' Task Manager still works (Ctrl+Shift+Esc)";
    public const string StoppedWords = "Mantle's task manager is stopped (a game is running); Windows' Task Manager still works (Ctrl+Shift+Esc)";
    /// <summary>taskmgr.open {wait:true} answers with the window's own outcome (taskmgr.shown from its UI thread), or this
    /// after <see cref="ShownWaitMs"/>: a caller that says "opened" must not say it before the window did.</summary>
    public const string NoAnswerWords = "the window did not say whether it opened";
    public const int ShownWaitMs = 5000;

    /// <summary>
    /// Lane taskmgr-fallback (the Engineering Manager's t_768282 item c): Ctrl+Shift+Esc must never leave the user with
    /// nothing. Mantle takes the chord from Windows, so when its own window has not said "shown" (taskmgr.shown ok) within
    /// <see cref="FallbackMs"/> of the chord, or says it did not open, Windows' Task Manager is opened instead. The wait and
    /// the open run on the host thread and the open itself is the sidecar's (its "launch" verb, ShellExecuteEx in its own
    /// process), so a stuck UI thread cannot stop it. Only the chord does this: the launcher row and the top bar have their
    /// own words for a window that did not open.
    /// </summary>
    public const int FallbackMs = 1500;
    /// Windows' Task Manager in the shell's Apps folder: FOLDERID_System + its exe (the sidecar opens shell:AppsFolder\ + this).
    public const string WindowsTaskMgrApp = "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\Taskmgr.exe";
    public static readonly TimeSpan FallbackLaunchTimeout = TimeSpan.FromSeconds(8);
    public const int FocusedMs = 1500, BehindMs = 3000, IconsPerTick = 6;
    public static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(5);

    /// <summary>What the app hands the feature: whether a window exists, the host clock, the shared icon resolver (an exe path
    /// to a data: URL or null), Mantle's own pid.</summary>
    public sealed record Host(bool Window = false, HostClock? Clock = null, Func<string, ValueTask<string?>>? Icon = null, int MantlePid = 0);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;
    internal static void ResetModule() { _configured = null; Current = null; }

    /// The live instance (the launcher's row opens through it, on the host thread).
    public static TaskMgrFeature? Current { get; private set; }

    readonly Host? _given;
    public TaskMgrFeature() { }
    public TaskMgrFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    TaskMgrActs _acts = null!;
    IDisposable? _timer;
    bool _stopped, _open, _visible, _focused, _minimized, _sampling;
    int _seq;
    string? _error;
    TaskMemView? _mem;
    bool _sampled;
    readonly Dictionary<string, TaskGroup> _kept = new(StringComparer.Ordinal);
    readonly Dictionary<string, string?> _icons = new(StringComparer.Ordinal);
    readonly Queue<(string Identity, string Path)> _iconQueue = new();
    TaskCompletionSource<CommandResult>? _outcome;   // a waiting taskmgr.open's answer (taskmgr.shown or the wait running out)
    IDisposable? _outcomeTimer;
    IDisposable? _fallbackTimer;   // a chord's open waiting for the window's word (FallbackMs)
    int _fallbackSeq;
    bool _fallbackPending;

    public bool IsOpen => _open;
    /// Tests: is a sample timer armed?
    internal bool Ticking => _timer != null;

    double NowMs() => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        _acts = new TaskMgrActs((verb, args) => ctx.Platform.CallAsync(verb, args, TimeSpan.FromSeconds(12)), ctx.Flags.Test, NowMs, ctx.Log, _h.MantlePid);
        Current = this;

        ctx.Replay(ModelEvent, () => El(Model()));
        ctx.Replay(IconsEvent, () => El(IconsJson(_icons.Where(kv => kv.Value != null))));
        ctx.Command("open", c => Bool(c.Args, "wait")
            ? OpenAndWaitAsync(Str(c.Args, "via") ?? "command")
            : new ValueTask<CommandResult>(Open(Str(c.Args, "via") ?? "command")));
        ctx.Command("shown", c => { Shown(Bool(c.Args, "ok"), Str(c.Args, "error")); return new ValueTask<CommandResult>(CommandResult.Success()); });
        ctx.Command("view", c => { View(Bool(c.Args, "visible"), Bool(c.Args, "focused"), Bool(c.Args, "minimized")); return new(CommandResult.Success()); });
        ctx.Command("closed", _ => { Closed("the window closed"); return new(CommandResult.Success()); });
        ctx.Command("sample", async _ => { await SampleAsync("F5").ConfigureAwait(true); return CommandResult.Success(El(Model())); });
        ctx.Command("act", async c =>
        {
            if (_stopped) return CommandResult.Fail(StoppedWords);
            var r = await _acts.ActAsync(c.Args).ConfigureAwait(true);
            Keep();
            Publish();
            return CommandResult.Success(El(r));
        });
        ctx.Command("place", async c =>
        {
            // {x,y,w,h} DIP from the window after a move or resize; nothing = the saved place
            if (c.Args.ValueKind == JsonValueKind.Object && c.Args.TryGetProperty("w", out _))
            {
                var w = await ctx.Settings.SetAsync("place", JsonNode.Parse(c.Args.GetRawText())).ConfigureAwait(true);
                return w.Ok ? CommandResult.Success() : CommandResult.Fail(w.Reason ?? "the place was not saved");
            }
            return CommandResult.Success(ctx.Settings.TryGet("place", out var p) ? p : default);
        });
        ctx.OnChord(Chord, _ => OpenByChord());
        ctx.OnEnabled(on => { if (!on && _open) CloseWindow("switched off"); });
        if (_h.Window) ctx.Health(true, Healthy); else ctx.Health(false, NoWindow);
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        // a game start (a rest) or a stop closes the window: the chord is then Windows' Task Manager's (taskmgr.js:15-16)
        if (_open) CloseWindow(stop.Rest ? "a game started" : "the feature stopped");
        _stopped = true;
        _timer?.Dispose(); _timer = null;
        _outcomeTimer?.Dispose(); _outcomeTimer = null;
        _fallbackTimer?.Dispose(); _fallbackTimer = null; _fallbackPending = false;
        _outcome?.TrySetResult(CommandResult.Fail(StoppedWords));
        if (Current == this) Current = null;
        return ValueTask.CompletedTask;
    }

    // ---- open / close ----

    /// <summary>Ctrl+Shift+Esc, the launcher row, taskmgr.open: the window opens, or comes to the front (restored if minimised).</summary>
    public CommandResult Open(string via)
    {
        if (_stopped) return CommandResult.Fail(StoppedWords);
        if (!_ctx.Enabled) return CommandResult.Fail(OffWords);
        if (!_h.Window) return CommandResult.Fail(NoWindow);
        bool again = _open;
        _open = true;
        JsonNode? place = _ctx.Settings.TryGet("place", out var p) ? JsonNode.Parse(p.GetRawText()) : null;
        _ctx.Broadcast(OpenEvent, El(new JsonObject { ["via"] = via, ["place"] = place, ["again"] = again }));
        _ctx.Log(again ? $"brought to the front ({via})" : $"opened ({via})");
        return CommandResult.Success(El(new JsonObject { ["ok"] = true, ["again"] = again }));
    }

    /// <summary>taskmgr.open {wait:true} (the top bar's Open Task Manager): the open, then the window's own word from its UI
    /// thread (taskmgr.shown), so the caller logs and shows the truth; <see cref="NoAnswerWords"/> after
    /// <see cref="ShownWaitMs"/>.</summary>
    async ValueTask<CommandResult> OpenAndWaitAsync(string via)
    {
        var r = Open(via);
        if (!r.Ok) return r;
        _outcome?.TrySetResult(CommandResult.Fail("a newer open asked the window first"));
        var tcs = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _outcome = tcs;
        _outcomeTimer?.Dispose();
        _outcomeTimer = _clock.Later(TimeSpan.FromMilliseconds(ShownWaitMs), () => tcs.TrySetResult(CommandResult.Fail(NoAnswerWords)));
        var answer = await tcs.Task.ConfigureAwait(true);
        if (ReferenceEquals(_outcome, tcs)) { _outcome = null; _outcomeTimer?.Dispose(); _outcomeTimer = null; }
        return answer;
    }

    /// <summary>Ctrl+Shift+Esc (lane taskmgr-fallback): the open, then a watch for the window's word. Refused, a "did not
    /// open", or no word within <see cref="FallbackMs"/> = Windows' Task Manager instead.</summary>
    CommandResult OpenByChord()
    {
        var r = Open("chord");
        if (!r.Ok) { Fallback($"Mantle's task manager would not open ({r.Error})"); return r; }
        _fallbackTimer?.Dispose();
        int seq = ++_fallbackSeq;
        _fallbackPending = true;
        _fallbackTimer = _clock.Later(TimeSpan.FromMilliseconds(FallbackMs), () =>
        {
            _fallbackTimer = null;
            if (seq == _fallbackSeq && _fallbackPending) Fallback($"Mantle's task manager did not say it was shown within {FallbackMs} ms (its window or its UI thread is stuck)");
        });
        return r;
    }

    void Fallback(string why)
    {
        _fallbackPending = false;
        _fallbackTimer?.Dispose(); _fallbackTimer = null;
        _ctx.Log($"Ctrl+Shift+Esc: {why}; opening Windows' Task Manager instead");
        _ = OpenWindowsTaskMgrAsync();
    }

    async Task OpenWindowsTaskMgrAsync()
    {
        try
        {
            var r = await _ctx.Platform.CallAsync("launch", new JsonObject { ["aumid"] = WindowsTaskMgrApp }, FallbackLaunchTimeout).ConfigureAwait(true);
            string? no = !r.Ok ? r.Error ?? "the sidecar did not say why"
                : r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False
                    ? (r.Result.TryGetProperty("reason", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString() : null) ?? "the sidecar did not say why"
                    : null;
            _ctx.Log(no == null ? "Windows' Task Manager was opened (Ctrl+Shift+Esc fallback)" : $"Windows' Task Manager did not open either: {no}");
        }
        catch (Exception e) { _ctx.Log($"Windows' Task Manager did not open either: {e.GetType().Name}"); }
    }

    /// <summary>taskmgr.shown {ok, error}: the window's own outcome, from its UI thread. A failed window is not open.</summary>
    void Shown(bool ok, string? error)
    {
        string why = string.IsNullOrWhiteSpace(error) ? "it did not say why" : error!;
        if (_fallbackPending)
        {
            _fallbackPending = false;
            _fallbackTimer?.Dispose(); _fallbackTimer = null;
            if (!ok) Fallback("Mantle's task manager did not open: " + why);
        }
        if (!ok) { _open = false; _ctx.Log($"the window did not open: {why}"); }
        _outcome?.TrySetResult(ok
            ? CommandResult.Success(El(new JsonObject { ["ok"] = true, ["shown"] = true }))
            : CommandResult.Fail("the window did not open: " + why));
    }

    void CloseWindow(string why)
    {
        _ctx.Broadcast(CloseEvent, El(new JsonObject { ["why"] = why }));
        Closed(why);
    }

    void Closed(string why)
    {
        if (!_open && !_visible) return;
        _open = false; _visible = false;
        _timer?.Dispose(); _timer = null;
        _seq++;
        _ctx.Log($"closed ({why}); sampling stopped");
    }

    // ---- sampling: only while on screen ----

    /// <summary>The window says what it is now: visible (shown, not minimised), focused or behind. Sampling follows: 1.5 s
    /// focused, 3 s behind, none minimised or hidden. A window that just came on screen samples at once.</summary>
    public void View(bool visible, bool focused, bool minimized)
    {
        if (_stopped) return;
        bool was = _visible && !_minimized;
        _visible = visible; _focused = focused; _minimized = minimized;
        if (!_visible || _minimized) { _timer?.Dispose(); _timer = null; _seq++; return; }
        if (!was) _ = SampleAsync("shown");
        else Arm();
    }

    /// The wait to the next sample for the window's state now; 0 = none (TaskMgrFeature's rule, taskmgr.js tickMs).
    public static int EveryMs(bool visible, bool focused, bool minimized) => !visible || minimized ? 0 : focused ? FocusedMs : BehindMs;

    void Arm()
    {
        _timer?.Dispose(); _timer = null;
        int every = EveryMs(_visible, _focused, _minimized);
        if (every == 0 || _stopped) return;
        int seq = ++_seq;
        _timer = _clock.Later(TimeSpan.FromMilliseconds(every), () => { _timer = null; if (seq == _seq) _ = SampleAsync("tick"); });
    }

    async Task SampleAsync(string why)
    {
        if (_stopped || _sampling) return;
        _sampling = true;
        try
        {
            var r = await _ctx.Platform.CallAsync("taskmgr.snapshot", new JsonObject(), SnapshotTimeout).ConfigureAwait(true);
            if (_stopped) return;
            if (!r.Ok) { if (_error != r.Error) _ctx.Log($"the sample failed ({why}): {r.Error}"); _error = r.Error ?? "the sidecar did not say why"; }
            else
            {
                _error = null;
                _acts.Update(TaskSnapshot.Parse(r.Result));
                _mem = TaskMgrLook.MemoryOf(r.Result);
                _sampled = true;
                Keep();
                QueueIcons();
            }
            Publish();
            await PumpIconsAsync().ConfigureAwait(true);
        }
        catch (Exception e) { _ctx.Log($"a sample threw ({e.GetType().Name})"); _error = "Mantle failed (" + e.GetType().Name + ")"; Publish(); }
        finally { _sampling = false; if (!_stopped && _visible && !_minimized) Arm(); }
    }

    /// A row that is closing keeps its last look, so its "Closed · freed …" can stand 4 s after its processes are gone.
    void Keep()
    {
        double now = NowMs();
        foreach (var g in _acts.Built.Groups) if (_acts.StateOf(g.Key)?.State is "closing" or "closed") _kept[g.Key] = g;
        foreach (var key in _kept.Keys.ToArray())
        {
            var s = _acts.StateOf(key);
            if (s == null || s.State is not ("closing" or "closed") || (s.State == "closed" && now - s.At >= TaskMgrLook.ClosedShowMs)) _kept.Remove(key);
        }
    }

    // ---- the model the window draws ----

    public TaskModelView Model() =>
        !_sampled && _error == null ? new TaskModelView(true, null, null, Array.Empty<TaskRowView>())
        : _error != null ? new TaskModelView(false, _error, _mem, Array.Empty<TaskRowView>())
        : new TaskModelView(true, null, _mem, TaskMgrLook.Rows(_acts.Built, _acts.StateOf, _kept, NowMs()));

    void Publish()
    {
        if (_stopped) return;
        try { _ctx.Broadcast(ModelEvent, El(Model())); } catch (Exception e) { _ctx.Log($"the model push failed: {e.GetType().Name}"); }
    }

    // ---- icons: once per app, a few per sample ----

    void QueueIcons()
    {
        if (_h.Icon == null) return;
        foreach (var g in _acts.Built.Groups)
        {
            if (g.Path == null || g.Kind == "mantle" || _icons.ContainsKey(g.Identity) || _iconQueue.Any(q => q.Identity == g.Identity)) continue;
            _iconQueue.Enqueue((g.Identity, g.Path));
        }
    }

    async Task PumpIconsAsync()
    {
        if (_h.Icon is not { } icon) return;
        var fresh = new List<KeyValuePair<string, string?>>();
        for (int i = 0; i < IconsPerTick && _iconQueue.Count > 0; i++)
        {
            var (id, path) = _iconQueue.Dequeue();
            if (_icons.ContainsKey(id)) continue;
            string? url;
            try { url = await icon(path).ConfigureAwait(true); } catch (Exception) { url = null; }
            _icons[id] = url;                                               // a miss is kept too: asked once per app
            if (url != null) fresh.Add(new(id, url));
        }
        if (fresh.Count > 0 && !_stopped) _ctx.Broadcast(IconsEvent, El(IconsJson(fresh)));
    }

    static JsonObject IconsJson(IEnumerable<KeyValuePair<string, string?>> icons)
    {
        var o = new JsonObject();
        foreach (var (k, v) in icons) o[k] = v;
        return o;
    }

    // ---- helpers ----

    static string? Str(JsonElement a, string k)
        => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Bool(JsonElement a, string k)
        => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
    static JsonElement El(TaskModelView m) => El(ModelJson(m));

    /// <summary>The model as the window reads it (hand-built: no reflection in a trimmed app). Names are in the model for the
    /// window to draw; they never go into a log line.</summary>
    public static JsonObject ModelJson(TaskModelView m) => new()
    {
        ["ok"] = m.Ok, ["error"] = m.Error,
        ["mem"] = m.Mem == null ? null : new JsonObject { ["words"] = m.Mem.Words, ["fill"] = m.Mem.Fill, ["warn"] = m.Mem.Warn },
        ["rows"] = new JsonArray(m.Rows.Select(r => (JsonNode?)new JsonObject
        {
            ["key"] = r.Key, ["identity"] = r.Identity, ["name"] = r.Name, ["sub"] = r.Sub, ["mem"] = r.Mem, ["memText"] = r.MemText,
            ["label"] = r.Label, ["outcome"] = r.Outcome, ["tone"] = r.Tone.ToString(), ["buttons"] = r.Buttons, ["protected"] = r.Protected,
            ["pids"] = new JsonArray(r.Pids.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
        }).ToArray()),
    };
}
