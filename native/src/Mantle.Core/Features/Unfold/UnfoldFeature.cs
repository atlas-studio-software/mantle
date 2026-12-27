using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Unfold;

/// <summary>
/// The screen opens from its centre after an unlock or a wake (lib/features/unfold.js, _unfold-core.js). While the
/// screen is locked or off a black window waits over every display; the unlock takes a picture of the desktop under
/// it and the windows open onto that. It also provides <see cref="ScreenCover"/> (UnfoldFeature.Cover.cs), switch on
/// or off. This is the logic: <see cref="IUnfoldWindows"/> shows, <see cref="UnfoldFuse"/> guarantees it ends.
/// </summary>
/// <remarks>
/// Every step takes a new token; an answer that comes back to an older token is dropped. Everything runs on the host
/// thread.
/// </remarks>
[Feature("unfold", "Unfold on unlock and wake", true, Rest = true)]
public sealed partial class UnfoldFeature : IFeature, ICoverProvider
{
    /// <summary>What the App (or a test) brings. Anything missing: no windows = the feature is down with that reason.</summary>
    /// <param name="Locked">Is the session locked, asked of Windows; null = it did not say, then the lock and unlock signals count.</param>
    /// <param name="SinceInputMs">Milliseconds since the last key or mouse input, for the fuse.</param>
    /// <param name="Reduced">Windows' animation effects are off.</param>
    public sealed record Host(
        IUnfoldWindows? Windows = null,
        IPictureReader? Reader = null,
        HostClock? Clock = null,
        SessionSignals? Session = null,
        Func<bool?>? Locked = null,
        Func<long?>? SinceInputMs = null,
        Func<bool>? Reduced = null,
        PlayPriority? Priority = null,
        ScreenCover? Cover = null);

    static Host s_host = new();

    /// Called once by the App before the features load.
    public static void Configure(Host host) => s_host = host;

    public const string WhenKey = "when", WhenUnlock = "unlock", WhenWake = "wake";

    public static readonly IReadOnlyList<FeatureOption> Options = new[]
    {
        new FeatureOption(WhenKey, "Play it", FeatureOptionKind.Choice, WhenUnlock)
        {
            Help = "The screen opens from the centre and comes into focus; any key or mouse movement ends it at once",
            Choices = new[] { new FeatureChoice(WhenUnlock, "Every unlock and wake"), new FeatureChoice(WhenWake, "Only when I open the lid or wake it") },
        },
    };

    enum Phase { Idle, Armed, Capturing, Playing, Covering, Covered, Revealing }

    readonly Host _host;
    readonly Dictionary<string, IDisposable> _timers = new(StringComparer.Ordinal);
    readonly Queue<string> _history = new();
    IFeatureContext _ctx = null!;
    HostClock _clock = null!;
    UnfoldStage _stage = null!;
    ScreenCamera _camera = null!;
    PlayPriority _priority = null!;
    LoopLag _lag = null!;
    ScreenCover _cover = null!;
    SessionSignals _session = null!;
    IDisposable? _provided;
    bool _stopped, _locked, _raised;
    Phase _phase = Phase.Idle;
    int _token, _nextInput = 1, _inputToken, _remakes;
    string _inputFor = "";
    string _display = "unknown", _lid = "unknown";
    string? _armedWhy, _finishedBy, _watchReason, _bad, _technique, _fallback;
    long? _lastGo;
    int _plays, _skips, _fails, _finishes, _covers;
    UnfoldPlay? _last;
    ScreenShots? _shots;

    public UnfoldFeature() : this(null) { }

    /// Tests bring their own host.
    public UnfoldFeature(Host? host) => _host = host ?? s_host;

    /* ---- start and stop ---- */

    public async ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        if (_host.Windows is not { } windows || _host.Reader is not { } reader) throw new SaidException("the unfold has no windows to draw in");
        _clock = _host.Clock ?? new HostClock();
        _session = _host.Session ?? SessionSignals.Shared;
        _cover = _host.Cover ?? ScreenCover.Shared;
        _priority = _host.Priority ?? new PlayPriority(ctx.Flags.Live ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.Normal);
        _lag = new LoopLag(_clock);
        _camera = new ScreenCamera(ctx.Platform, reader, _clock, ctx.Log);
        _stage = new UnfoldStage(windows, _clock, () => _host.Locked?.Invoke() ?? _locked, _host.SinceInputMs ?? (() => null), OnBurned);

        windows.Gone += OnGone;
        windows.Back += OnBack;
        windows.DisplaysChanged += OnDisplaysChanged;
        _session.Locked += OnSession;
        ctx.Platform.On("unfold", e => OnPlatform(e.Body));
        ctx.Platform.OnReady(() => Safely(WatchAsync()));
        ctx.OnEnabled(on => { if (!on) SwitchedOff(); });
        ctx.Command("status", _ => new(Task.FromResult(CommandResult.Success(Status()))));
        if (ctx.Flags.Test) ctx.Command("test", async a => await TestAsync(a).ConfigureAwait(true));
        _provided = _cover.Provide(this);
        await windows.SyncAsync().ConfigureAwait(true);
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        foreach (var t in _timers.Values) t.Dispose();
        _timers.Clear();
        StopInput();
        _token++;
        _lag.Stop(); _priority.Restore(); _raised = false;
        _phase = Phase.Idle;
        _provided?.Dispose(); _provided = null;
        _session.Locked -= OnSession;
        if (_stage is { } stage)
        {
            stage.Windows.Gone -= OnGone;
            stage.Windows.Back -= OnBack;
            stage.Windows.DisplaysChanged -= OnDisplaysChanged;
            // The fuse outlives this on purpose: it looks once more whether the windows really went.
            stage.Close();
        }
        _shots?.Dispose(); _shots = null;
        await _ctx.Platform.CallAsync("unfold.watch", new JsonObject { ["on"] = false }, TimeSpan.FromSeconds(1)).ConfigureAwait(true);
    }

    /* ---- small things ---- */

    void After(string name, int ms, Action then)
    {
        Cancel(name);
        _timers[name] = _clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timers.Remove(name); if (!_stopped) then(); });
    }

    void Cancel(string name) { if (_timers.Remove(name, out var t)) t.Dispose(); }

    void Note(string what) { _history.Enqueue(what); if (_history.Count > 30) _history.Dequeue(); }

    /// A bug in here ends whatever is up; it is never left on the screen for the fuse to find.
    async void Safely(Task work)
    {
        try { await work.ConfigureAwait(true); }
        catch (Exception e)
        {
            if (_stopped) return;
            _ctx.Log($"the unfold failed: {PlatformWords.Kind(e)}");
            End($"the unfold failed ({PlatformWords.Why(e)})");
        }
    }

    bool IsPlaying => _phase is Phase.Capturing or Phase.Playing;
    bool IsCover => _phase is Phase.Covering or Phase.Covered or Phase.Revealing;

    /// Whatever is up goes, in the way that phase ends.
    void End(string why)
    {
        if (_phase == Phase.Armed) Disarm(why);
        else if (IsPlaying) EndPlay(why, null);
        else if (IsCover) DropCover(why);
    }

    bool WakeOnly => _ctx.Settings.TryGet(WhenKey, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() == WhenWake;

    /// Asked of Windows at the moment in a real run; a test run believes its own signals.
    bool IsLocked()
    {
        if (!_ctx.Flags.Test)
            try { if (_host.Locked?.Invoke() is { } l) return l; } catch (Exception) { /* the signals, then */ }
        return _locked;
    }

    bool Reduced() { try { return _host.Reduced?.Invoke() ?? false; } catch (Exception) { return false; } }

    void Healthy() { if (_bad == null) return; _bad = null; _ctx.Health(true); }
    void Unhealthy(string why) { if (_bad == why) return; _bad = why; _ctx.Health(false, why); }

    bool _syncOwed;   // a display changed while a window was up

    /// Hidden first, then the pictures dropped by the windows, then wiped here.
    void HideAndPark()
    {
        _stage.Hide();
        var shots = _shots; _shots = null;
        Safely(ParkAsync(shots));
    }

    async Task ParkAsync(ScreenShots? shots)
    {
        try { await _stage.AskAsync(_stage.Windows.Ready, _ => new UnfoldOrder(UnfoldOp.Park), UnfoldTimes.ParkWait).ConfigureAwait(true); }
        finally
        {
            if (shots != null)
            {
                shots.Dispose();
                // The pictures and the text they came in are tens of megabytes of big arrays. The runtime clears those away only
                // once it has made many more, and nothing here ever does: they would stay with Mantle until the next opening.
                // Without waiting: it is done beside the app, at a moment when nothing moves any more.
                GC.Collect(2, GCCollectionMode.Forced, blocking: false);
            }
        }
        SyncOwed();
    }

    /* ---- the sidecar's input watch ---- */

    async Task WatchInputAsync(string what, int pollMs, int maxMs)
    {
        StopInput();
        int token = _nextInput++;
        _inputToken = token; _inputFor = what;
        if (_ctx.Flags.Test && !_realInput) return;   // a test run sends its input on purpose
        var r = await _ctx.Platform.CallAsync("unfold.input", new JsonObject { ["on"] = true, ["token"] = token, ["pollMs"] = pollMs, ["maxMs"] = maxMs }).ConfigureAwait(true);
        if (r.Ok || _inputToken != token) return;
        _inputToken = 0;
        _ctx.Log($"input cannot end the {what} early: the input watch did not start ({r.Error})");
    }

    void StopInput()
    {
        if (_inputToken == 0) return;
        _inputToken = 0;
        if (!_ctx.Flags.Test || _realInput) _ = _ctx.Platform.CallAsync("unfold.input", new JsonObject { ["on"] = false });
    }

    void WatchArmed() => Safely(WatchInputAsync("armed", UnfoldTimes.ArmedPoll, UnfoldTimes.ArmedWatch));

    void OnInput(JsonElement e, bool ended)
    {
        if (_inputToken == 0 || Num(e, "token") != _inputToken) return;
        _inputToken = 0;
        if (ended)
        {
            // At its longest watch: a fresh one. Not at once, so a watch that ends as it starts cannot spin.
            if (_phase == Phase.Armed) After("relook", Str(e, "why") == "error" ? UnfoldTimes.LockedRelook : 0, () => { if (_phase == Phase.Armed) WatchArmed(); });
            else if (Str(e, "why") == "error") _ctx.Log($"the input watch stopped: {Str(e, "reason") ?? "no reason given"}");
            return;
        }
        Note($"input during {_inputFor}");
        switch (_phase)
        {
            case Phase.Armed when !IsLocked(): Go("input while the screen was dark"); break;
            case Phase.Armed: After("relook", UnfoldTimes.LockedRelook, () => { if (_phase == Phase.Armed && _inputToken == 0) WatchArmed(); }); break;
            case Phase.Capturing or Phase.Playing: Safely(FinishAsync("input")); break;
            case Phase.Covering or Phase.Covered: Safely(RevealAsync("input")); break;
        }
    }

    /* ---- arm: black, waiting for the unlock ---- */

    bool Arm(string why)
    {
        if (_stopped || !_ctx.Enabled) return false;
        if (_phase == Phase.Armed) return true;
        if (IsCover) DropCover("the screen turned off or was locked");
        if (IsPlaying) EndPlay("the screen turned off or was locked again", null);
        var ready = _stage.Windows.Ready;
        if (ready.Count == 0)
        {
            _ctx.Log($"not armed ({why}): no overlay window is ready");
            Safely(_stage.Windows.SyncAsync());
            return false;
        }
        _phase = Phase.Armed; _armedWhy = why;
        Note($"armed: {why}");
        Safely(ArmWindowsAsync(ready, ++_token));
        WatchArmed();
        LookArmed();
        return true;
    }

    async Task ArmWindowsAsync(IReadOnlyList<UnfoldDisplay> ready, int token)
    {
        // Shown only when told to be black, or a frame of an old picture could be the first thing seen.
        var told = _stage.AskAsync(ready, _ => new UnfoldOrder(UnfoldOp.Arm), UnfoldTimes.ArmWait);
        string? problem = await _stage.ShowDarkAsync().ConfigureAwait(true);
        if (problem != null) _ctx.Log($"the overlay may not be on top: {problem}");
        int missing = (await told.ConfigureAwait(true)).Count(a => a.Late);
        if (missing > 0 && _token == token && _phase == Phase.Armed) _ctx.Log($"{missing} overlay window(s) did not answer the arm");
    }

    /// Armed, unlocked and the display on: it plays after 1.2 s, whatever else was missed.
    void LookArmed()
    {
        Cancel("armedOn");
        if (_phase != Phase.Armed || _display == "off" || IsLocked()) return;
        After("armedOn", UnfoldTimes.ArmedOn, () => { if (_phase == Phase.Armed && _display != "off" && !IsLocked()) Go("the screen was on and unlocked"); });
    }

    void Disarm(string why)
    {
        if (_phase != Phase.Armed) return;
        Cancel("armedOn"); Cancel("relook"); StopInput();
        _token++;
        _phase = Phase.Idle; _armedWhy = null;
        HideAndPark();
        Note($"disarmed: {why}");
    }

    /* ---- go: the picture, then the opening ---- */

    void Go(string why) { if (_phase == Phase.Armed) Safely(GoAsync(why)); }

    async Task GoAsync(string why)
    {
        long t0 = _clock.NowMs;
        if (_lastGo is { } last && t0 - last < UnfoldTimes.Debounce) { Disarm("a second wake within 3 s"); return; }
        _lastGo = t0;
        Cancel("armedOn"); Cancel("relook"); StopInput();
        int token = ++_token;
        _phase = Phase.Capturing; _armedWhy = why; _finishedBy = null;
        Note($"go: {why}");
        const int playMs = UnfoldTokens.FullMs + UnfoldTimes.PlayPad;
        _stage.Keep(UnfoldTimes.CaptureMax + playMs + UnfoldTimes.FusePad);
        _lag.Start();
        _raised = _priority.Raise();

        bool reduced = Reduced();
        var displays = _stage.Windows.Ready;
        var shots = new ScreenShots();
        long? captureMs = null;
        if (!reduced)
        {
            Safely(WatchInputAsync("capture", UnfoldTimes.LivePoll, UnfoldTimes.CaptureMax + playMs));
            shots = await _camera.TakeAsync(displays).ConfigureAwait(true);
            captureMs = shots.Ms;
            if (_token != token) { shots.Dispose(); return; }
            StopInput();
        }
        _shots = shots;
        _phase = Phase.Playing;
        After("playHard", playMs, () => EndPlay("the unfold ran past its time and was hidden by hand", null));
        After("grace", UnfoldTimes.Grace, () => { if (_phase == Phase.Playing && _token == token) Safely(WatchInputAsync("play", UnfoldTimes.LivePoll, playMs)); });
        _stage.Keep(playMs + UnfoldTimes.FusePad);

        var replies = await _stage.AskAsync(displays, d => new UnfoldOrder(UnfoldOp.Play, shots.Of.GetValueOrDefault(d.Id), reduced), playMs).ConfigureAwait(true);
        if (_token != token) return;

        var answers = replies.Where(r => r.Ok).Select(r => r.Answer!).ToList();
        var played = answers.Where(a => a.Played).ToList();
        var first = played.FirstOrDefault() ?? answers.FirstOrDefault();
        string? skipped = reduced ? null
            : shots.Of.Count == 0 ? shots.Why.FirstOrDefault() ?? "no picture of the screen came"
            : played.Count > 0 ? null
            : replies.FirstOrDefault(r => r.Answer?.Error != null)?.Answer!.Error ?? "the overlay did not play";
        EndPlay(null, new UnfoldPlay(why)
        {
            Reduced = reduced, CaptureMs = captureMs, TotalMs = _clock.NowMs - t0, Displays = displays.Count, Played = played.Count, Skipped = skipped,
            Stats = first?.Stats, Prep = first?.Prep, TimedOut = replies.Any(r => r.Late), Missing = replies.Count(r => r.Late),
            PictureMB = shots.Megabytes, FinishedBy = _finishedBy, Technique = first?.Technique,
            Fallback = answers.FirstOrDefault(a => a.Fallback != null)?.Fallback,
        });
    }

    async Task FinishAsync(string by)
    {
        if (!IsPlaying) return;
        int token = _token;
        _finishes++; _finishedBy = by;
        Note($"finished by {by}");
        var record = new UnfoldPlay(_armedWhy ?? "unlock") { FinishedBy = by, Displays = _stage.Windows.Ready.Count };
        if (_phase == Phase.Playing)
        {
            await _stage.AskAsync(_stage.Windows.Ready, _ => new UnfoldOrder(UnfoldOp.Finish), UnfoldTimes.FinishWait).ConfigureAwait(true);
            if (_token != token) return;   // the play's own answer came first, with its numbers
        }
        EndPlay(null, record);
    }

    /// <summary>Hidden, whatever happened, and written down once.</summary>
    /// <param name="forced">Why it was cut short from outside: a play like that counts as skipped.</param>
    void EndPlay(string? forced, UnfoldPlay? record)
    {
        if (!IsPlaying) return;
        Cancel("playHard"); Cancel("grace"); StopInput();
        long? lag = _lag.Stop();
        _priority.Restore();
        var r = (record ?? new UnfoldPlay(_armedWhy ?? "unlock")) with { LoopLagMs = lag, Raised = _raised };
        if (forced != null) r = r with { Skipped = forced };
        _raised = false;
        _token++;
        _phase = Phase.Idle; _armedWhy = null;
        HideAndPark();
        _last = r;
        if (r.Skipped != null)
        {
            _skips++; _fails++;
            _ctx.Log($"the unfold was skipped: {r.Skipped}");
            if (_fails >= UnfoldTimes.FailsForHealth) Unhealthy($"the unfold was skipped {_fails} times in a row: {r.Skipped}");
            return;
        }
        _plays++; _fails = 0;
        Healthy();
        _ctx.Log(UnfoldWords.PlayLine(r));
        if (!r.Reduced) Drawn(r.Technique, r.Fallback);
    }

    /// Said once when the drawing falls back to a simpler way, and once when it is back.
    void Drawn(string? technique, string? fallback)
    {
        if (technique == null) return;
        _technique = technique;
        if (fallback == _fallback) return;
        _ctx.Log(fallback != null ? $"the unfold is drawn the simpler way: {fallback}" : "the full unfold is drawn again");
        _fallback = fallback;
    }

    /* ---- signals ---- */

    void OnSession(bool locked)
    {
        if (_stopped) return;
        _locked = locked;
        Note(locked ? "lock" : "unlock");
        if (!locked) { Go("the screen was unlocked"); return; }
        if (!WakeOnly) Arm("the screen was locked");
        else if (_phase == Phase.Armed) WatchArmed();
    }

    void OnPlatform(JsonElement e)
    {
        bool initial = MaxFold.MaxFoldWords.Is(e, "initial", true);
        switch (Str(e, "what"))
        {
            case "display": OnDisplay(Str(e, "state") ?? "unknown", initial); break;
            case "lid":
                bool open = MaxFold.MaxFoldWords.Is(e, "open", true);
                _lid = open ? "open" : "closed";
                if (initial) break;
                Note($"lid {_lid}");
                if (open && !IsLocked()) Go("the lid was opened");
                break;
            case "suspend":
                Note("suspend");
                if (IsLocked() || _display == "off") Arm("the PC went to sleep");
                break;
            case "resume":
                Note("resume");
                if (!IsLocked()) Go("the PC woke up");
                break;
            case "input": OnInput(e, false); break;
            case "inputEnd": OnInput(e, true); break;
        }
    }

    void OnDisplay(string state, bool initial)
    {
        _display = state;
        if (initial) return;
        Note($"display {state}");
        if (state == "off") Arm("the screen turned off");
        else if (state == "on" && !IsLocked()) Go("the screen turned on");
        LookArmed();
    }

    async Task WatchAsync()
    {
        var r = await _ctx.Platform.CallAsync("unfold.watch", new JsonObject { ["on"] = true }).ConfigureAwait(true);
        if (_stopped) return;
        string? reason;
        if (!r.Ok) reason = $"the screen-off, lid and sleep signals are not available ({r.Error}), so only unlocks play it";
        else
        {
            _display = Str(r.Result, "display") ?? _display;
            _lid = Str(r.Result, "lid") ?? _lid;
            reason = Str(r.Result, "reason");
            // A new sidecar knows nothing of the watch the old one held.
            if (_phase == Phase.Armed) WatchArmed();
        }
        if (reason == _watchReason) return;
        _watchReason = reason;
        if (!string.IsNullOrEmpty(reason)) _ctx.Log(reason);
    }

    void SwitchedOff()
    {
        if (_phase == Phase.Armed) Disarm("switched off");
        else if (IsPlaying) EndPlay("switched off", null);
    }

    /* ---- the windows ---- */

    void OnDisplaysChanged() => _clock.Post(() =>
    {
        if (!_stopped) After("sync", UnfoldTimes.DisplaySync, () => { _syncOwed = true; SyncOwed(); });
    });

    /// A display changed. While a window is up it waits: plugging in at the lock screen must not pull the black away.
    void SyncOwed()
    {
        if (!_syncOwed || _stopped || _phase != Phase.Idle) return;
        _syncOwed = false;
        Safely(_stage.Windows.SyncAsync());
    }

    void OnGone(string why) => _clock.Post(() =>
    {
        if (_stopped) return;
        _ctx.Log(why);
        Unhealthy(why);
        End(why);
        int wait = (int)Math.Min(UnfoldTimes.RemakeMax, UnfoldTimes.Remake * Math.Pow(2, Math.Min(10, _remakes++)));
        After("remake", wait, () => Safely(_stage.Windows.SyncAsync()));
    });

    void OnBack() => _clock.Post(() =>
    {
        if (_stopped) return;
        _remakes = 0;
        _ctx.Log("the unfold overlay is back");
        if (_bad?.Contains("overlay", StringComparison.Ordinal) == true) Healthy();
    });

    /// The fuse took the windows away: this side had lost track of them.
    void OnBurned(string why)
    {
        if (_stopped) return;
        _ctx.Log($"the unfold overlay was still on the screen and was taken away ({why})");
        End($"the unfold overlay was left on the screen and was taken away ({why})");
    }

    /* ---- what others may ask ---- */

    JsonElement Status()
    {
        var c = _cover.State;
        var s = new JsonObject
        {
            ["phase"] = _phase.ToString().ToLowerInvariant(), ["on"] = _ctx.Enabled, ["when"] = WakeOnly ? WhenWake : WhenUnlock, ["locked"] = IsLocked(),
            ["display"] = _display, ["lid"] = _lid,
            ["plays"] = _plays, ["skips"] = _skips, ["finishes"] = _finishes, ["covers"] = _covers,
            ["last"] = _last == null ? null : JsonSerializer.SerializeToNode(_last, UnfoldJson.Default.UnfoldPlay),
            ["drawnBy"] = _technique, ["drawnReason"] = _fallback, ["watchReason"] = _watchReason,
            ["windows"] = _stage.Windows.Ready.Count,
            ["cover"] = new JsonObject { ["available"] = c.Available, ["covered"] = c.Covered, ["by"] = c.By, ["reason"] = c.Reason },
            ["history"] = new JsonArray(_history.Select(h => (JsonNode?)h).ToArray()),
        };
        return JsonDocument.Parse(s.ToJsonString()).RootElement.Clone();
    }

    static string? Str(JsonElement e, string key) => MaxFold.MaxFoldWords.Str(e, key);
    static int Num(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.TryGetInt32(out int n) ? n : 0;
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(UnfoldPlay))]
sealed partial class UnfoldJson : System.Text.Json.Serialization.JsonSerializerContext { }
