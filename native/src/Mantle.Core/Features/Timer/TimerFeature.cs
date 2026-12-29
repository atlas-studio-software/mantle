using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Timers;

/// <summary>
/// [Feature("timer")] (lib/features/timer.js), lane r10-timer: the top bar's timer and stopwatch as a service around
/// <see cref="TimerEngine"/>. Commands timer.state/start/stopwatch/pause/resume/cancel/add/dismiss/again/snooze/chime,
/// the state event <c>timer.state</c> (replayed to each new subscriber), the one timeout on the host clock, and the
/// three keys (clock, last, held) in <c>features\timer.json</c> through the feature store: its atomic write, the
/// .unreadable rule and the write gate are the data layer's, and a refused write is a failed save in its words.
/// The done pop-up (lane n-timer-notes) is one of Mantle's own banners, posted to <see cref="Host.Banners"/> as an alarm
/// and drawn by the toasts surface (ToastsSurface); it is ALSO broadcast as <c>timer.done</c>. Its buttons, Esc and
/// its two minutes come back here. A pop-up that is not on the screen <see cref="DrawnMs"/> after it was posted counts as
/// failed (logged, beeped, done.popup 'failed' in timer.state, so the top bar says "Timer done"), and the same goes for no
/// <see cref="Host.Banners"/> at all. <see cref="Host.ShowDone"/> replaces the banner (tests). DEVIATIONS: the
/// PC waking is the command <c>timer.wake</c> (the app's resume hook calls it, as it calls gcal.resume). The game state
/// comes from <see cref="Host.Resting"/>; without it the state says resting 'unknown' and a notice shows at once.
/// </summary>
[Feature("timer", "Timer and stopwatch (top bar)", true)]
public sealed class TimerFeature : IFeature
{
    public const string StateEvent = "timer.state";
    public const string DoneEvent = "timer.done";
    public const string NoSurface = "no done pop-up is wired in this build yet";
    public const string NoBeep = "this build has no shell beep yet";

    /// <summary>What the app (or a test) gives. Anything null takes the default above.</summary>
    public sealed record Host(HostClock? Clock = null, Func<long>? Now = null, Func<TimerDoneNotice, TimerNoticeResult>? ShowDone = null,
        Action? CloseDone = null, Action<string>? Beep = null, Func<(bool Known, string? Game)>? Resting = null,
        OwnBanners? Banners = null, Func<Task<(bool Ok, string? Reason)>>? Chime = null);

    /// The done pop-up's banner key, and how long the page has to put it on the screen (longer while Mantle is starting).
    public const string BannerKey = "timer-done";
    public const int DrawnMs = 5000, DrawnAtStartMs = 30000, ChimeMs = 5000;
    public const string NotDrawn = "the pop-up did not come up on the screen in time", NoChime = "this build has no chime";

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    /// The command the app's resume-from-sleep hook calls (lane r11-app-wiring: Lifecycle/WakeCalls).
    public const string WakeCommand = "timer.wake";

    /// <summary>The game state as the app gives it (lane r11-app-wiring): Mantle's one rest (RestCoordinator, which game
    /// mode drives). <paramref name="rest"/> is read at each ask; null (not made yet) = unknown, the TIMER-059 rule: a
    /// notice shows at once. A rest is held only while the host says why it rests.</summary>
    public static Func<(bool Known, string? Game)> RestingFrom(Func<IRestHost?> rest) => () =>
    {
        IRestHost? h;
        try { h = rest(); } catch (Exception) { h = null; }
        return h is null ? (false, null) : (true, GameWords(h.RestingWhy));
    };

    /// <summary>The rest's reason as the game's own words, for "while &lt;game&gt; ran" (TimerEngine adds " ran") and "the
    /// pop-up waits for the game to end (&lt;game&gt;)". The rest says "VALORANT runs" (GameModePlan) or "game mode is on
    /// (by hand)", so: "X runs" / "X is running" / "resting while X runs" -&gt; "X"; "game mode is on ..." -&gt; "game mode";
    /// anything else as it is (lib/features/timer.js gameWords + pastTense). Null (not resting) stays null.</summary>
    public static string? GameWords(string? why)
    {
        if (why == null) return null;
        string w = why.Trim();
        if (w.StartsWith("resting while ", StringComparison.OrdinalIgnoreCase)) w = w["resting while ".Length..].Trim();
        if (w.StartsWith("game mode is on", StringComparison.Ordinal)) return "game mode";
        if (w.EndsWith(" is running", StringComparison.Ordinal)) w = w[..^" is running".Length];
        else if (w.EndsWith(" runs", StringComparison.Ordinal)) w = w[..^" runs".Length];
        w = w.Trim();
        return w.Length > 0 ? w : "a game";
    }

    readonly Host? _given;
    public TimerFeature() { }
    public TimerFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    TimerEngine _engine = null!;
    IDisposable? _timeout, _lifeT, _drawnT, _chimeT;
    long _installedAt;
    int _popup;          // counts the pop-ups: a late answer (drawn, the chime) for an older one is ignored
    bool _stopped;

    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();

    /// The engine, for tests and the app's wiring (game state changes go to <see cref="TimerEngine.OnRestingChanged"/>).
    public TimerEngine Engine => _engine;

    sealed class Adapter : ITimerHost
    {
        readonly TimerFeature _f;
        public Adapter(TimerFeature f) { _f = f; }
        public long Now => _f._h.Now?.Invoke() ?? _f._clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
        public long Mono => _f._clock.NowMs;
        public bool Enabled => _f._ctx.Enabled;
        public bool Test => _f._ctx.Flags.Test;
        public (bool Known, string? Game) Resting => _f._h.Resting?.Invoke() ?? (false, null);
        public void Log(string text) => _f._ctx.Log(text);
        public void Health(bool ok, string? reason) => _f._ctx.Health(ok, reason);
        public ValueTask<StoreWrite> Save(Action<JsonObject> edit) => _f._ctx.Settings.UpdateAsync(edit);
        public void Changed() => _f.Push();
        public void Arm(long? delayMs) => _f.Arm(delayMs);
        public TimerNoticeResult ShowDone(TimerDoneNotice n) => _f.Show(n);
        public void CloseDone() { _f.DropBanner(); _f._h.CloseDone?.Invoke(); }
        public void Beep(string why)
        {
            if (_f._h.Beep is { } b) b(why);
            else _f._ctx.Log($"no beep ({NoBeep}): {why}");
        }
    }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        _installedAt = _clock.NowMs;
        _engine = new TimerEngine(new Adapter(this));
        ctx.Health(true, TimerEngine.OkWords);

        IStore store = ctx.Settings;
        string? readError = store.State is ReadState.Ok or ReadState.Missing or ReadState.Newer ? null : store.Reason ?? store.State.ToString();
        if (store.State == ReadState.Newer && store.Reason != null) ctx.Log(store.Reason);
        JsonElement? Key(string k) => store.TryGet(k, out var v) ? v : null;
        _engine.Restore(Key("clock"), Key("held"), Key("last"), readError);

        ctx.Replay(StateEvent, () => El(_engine.View()));
        ctx.Command("state", _ => Reply(TimerReply.Done));
        ctx.Command("start", c => Reply(_engine.StartTimer(Str(c.Args, "text"), Num(c.Args, "ms"), Str(c.Args, "label"))));
        ctx.Command("stopwatch", _ => Reply(_engine.Stopwatch()));
        ctx.Command("pause", _ => Reply(_engine.Pause()));
        ctx.Command("resume", _ => Reply(_engine.Resume()));
        ctx.Command("cancel", _ => Reply(_engine.Cancel()));
        ctx.Command("add", c => Reply(_engine.Add(Num(c.Args, "ms"))));
        ctx.Command("dismiss", _ => {
            bool had = _engine.Dismiss();
            JsonObject v = _engine.View();
            v["ok"] = true;
            v["dismissed"] = had;
            return ValueTask.FromResult(CommandResult.Success(El(v)));
        });
        ctx.Command("again", c => Reply(_engine.Again(EndAt(c.Args))));
        ctx.Command("snooze", c => Reply(_engine.Snooze(Num(c.Args, "ms"), EndAt(c.Args))));
        ctx.Command("chime", c => Reply(_engine.Chime(Bool(c.Args, "ok"), Bool(c.Args, "muted"), Str(c.Args, "reason"))));
        ctx.Command("wake", _ => { _engine.OnWake(); return Reply(TimerReply.Done); });
        ctx.OnEnabled(on => { if (!_stopped) _engine.OnEnabled(on); });
        // lane r11-app-wiring: the timer never rests, so it hears a game rest start and end (timer.js hub.onResting); the
        // state itself is read from Host.Resting at that moment, so a held notice shows once the game is over (TIMER-057)
        if (ctx is IFeatureHostAccess more) more.OnRest(_ => { if (!_stopped) _engine.OnRestingChanged(); });
        else ctx.Log("this host does not say when a game rest ends, so a done pop-up held for a game shows only at Mantle's next start");
        return ValueTask.CompletedTask;
    }

    ValueTask<CommandResult> Reply(TimerReply r)
    {
        if (!r.Ok) return ValueTask.FromResult(CommandResult.Fail(r.Reason ?? "the timer refused without saying why"));
        JsonObject v = _engine.View();
        v["ok"] = true;
        return ValueTask.FromResult(CommandResult.Success(El(v)));
    }

    static string? Str(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    static double? Num(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double d) ? d : null;

    static bool Bool(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.True;

    /// Absent = an older caller (no stale check); present but not a number = NaN (always stale).
    static double? EndAt(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("endAt", out var p)) return null;
        return p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double d) ? d : double.NaN;
    }

    void Push()
    {
        if (_stopped) return;
        try { _ctx.Broadcast(StateEvent, El(_engine.View())); }
        catch (Exception ex) { _ctx.Log($"the state push failed: {ex.GetType().Name}"); }
    }

    void Arm(long? delayMs)
    {
        _timeout?.Dispose();
        _timeout = null;
        if (_stopped || delayMs is not { } ms) return;
        _timeout = _clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timeout = null; if (!_stopped) _engine.Check(); });
    }

    TimerNoticeResult Show(TimerDoneNotice n)
    {
        try {
            var o = new JsonObject { ["title"] = n.Title, ["sub"] = n.Sub, ["endAt"] = n.EndAt };
            var buttons = new JsonArray();
            foreach (TimerButton b in n.Buttons) buttons.Add((JsonNode)new JsonObject { ["id"] = b.Id, ["label"] = b.Label, ["tooltip"] = b.Tooltip, ["primary"] = b.Primary });
            o["buttons"] = buttons;
            _ctx.Broadcast(DoneEvent, El(o));
        } catch (Exception ex) { _ctx.Log($"the done event could not be sent: {ex.GetType().Name}"); }
        if (_h.ShowDone is { } show) return show(n);
        if (_h.Banners is { } banners) return Banner(banners, n);
        return new TimerNoticeResult(false, NoSurface);
    }

    /* ---- the done pop-up as one of Mantle's own banners (lane n-timer-notes) ---- */

    TimerNoticeResult Banner(OwnBanners banners, TimerDoneNotice n)
    {
        DropBanner();
        int mine = _popup;
        banners.Post(BannerKey, n.ToBannerPost(), a => Pressed(n, a), () => { if (mine == _popup) Drawn(banners, n, mine); });
        _lifeT = _clock.Later(TimeSpan.FromMilliseconds(TimerEngine.DoneMs), () => { if (mine == _popup && !_stopped) _engine.Expire(n.EndAt); });
        int wait = _clock.NowMs - _installedAt < DrawnAtStartMs ? DrawnAtStartMs : DrawnMs;   // a timer that ended while Mantle was off fires before the page exists
        if (_drawnT == null && mine == _popup && !_drawn)
            _drawnT = _clock.Later(TimeSpan.FromMilliseconds(wait), () => {
                if (mine != _popup || _stopped) return;
                DropBanner();
                _engine.NoticeFailed(n.EndAt, NotDrawn);
            });
        return TimerNoticeResult.Ok;
    }

    bool _drawn;

    /// The card is on the screen: the chime plays now (as the Electron page plays it once it is up), one time.
    void Drawn(OwnBanners banners, TimerDoneNotice n, int mine)
    {
        _drawn = true;
        _drawnT?.Dispose(); _drawnT = null;
        if (_stopped) return;
        _ = PlayChime(banners, n, mine);
    }

    async Task PlayChime(OwnBanners banners, TimerDoneNotice n, int mine)
    {
        (bool Ok, string? Reason) r;
        if (_ctx.Flags.Test) {   // a test run never makes a sound; the line says that it would have (as the beep's does)
            _ctx.Log("would play the chime (muted in --test)");
            _engine.Chime(true, true, "muted in --test");
            return;
        }
        if (_h.Chime is not { } play) r = (false, NoChime);
        else {
            var late = new TaskCompletionSource<(bool, string?)>();   // completed on the host thread by its own clock
            _chimeT?.Dispose();
            _chimeT = _clock.Later(TimeSpan.FromMilliseconds(ChimeMs), () => late.TrySetResult((false, $"the sound did not finish within {ChimeMs / 1000} seconds")));
            try { r = await await Task.WhenAny(play(), late.Task); } catch (Exception ex) { r = (false, PlatformWords.Why(ex)); }
        }
        if (mine != _popup || _stopped) return;
        _chimeT?.Dispose(); _chimeT = null;
        _engine.Chime(r.Ok, false, r.Reason);
        if (!r.Ok) banners.Post(BannerKey, n.ToBannerPost("No sound: " + (r.Reason ?? "the chime did not say why")), a => Pressed(n, a));
    }

    /// A button of the pop-up, or Esc in any app. A refusal stays on the card in words (ui/timer/timer.js).
    Task<OwnAnswer?> Pressed(TimerDoneNotice n, string action)
    {
        (string verb, TimerReply r) = action switch {
            TimerDoneNotice.SnoozeOne => ("snooze", _engine.Snooze(60000, n.EndAt)),
            TimerDoneNotice.SnoozeFive => ("snooze", _engine.Snooze(300000, n.EndAt)),
            TimerDoneNotice.Again => ("restart", _engine.Again(n.EndAt)),
            _ => ("close", Dismissed(n, action == OwnBanners.Esc ? "Esc" : null)),
        };
        return Task.FromResult<OwnAnswer?>(r.Ok ? new OwnAnswer(Keep: false) : new OwnAnswer(Ok: false, Reason: $"Couldn’t {verb}: {r.Reason}"));
    }

    TimerReply Dismissed(TimerDoneNotice n, string? how)
    {
        if (_engine.Done?.Finish.EndAt == n.EndAt) _engine.Dismiss(how);
        return TimerReply.Done;   // a pop-up whose finish is gone already just closes
    }

    void DropBanner()
    {
        _popup++;
        _drawn = false;
        _lifeT?.Dispose(); _lifeT = null;
        _drawnT?.Dispose(); _drawnT = null;
        _chimeT?.Dispose(); _chimeT = null;
        _h.Banners?.Drop(BannerKey);
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        _timeout?.Dispose();
        _timeout = null;
        if (_h != null) DropBanner();   // its buttons would reach nothing
        _engine?.Stop();
        return ValueTask.CompletedTask;
    }
}
