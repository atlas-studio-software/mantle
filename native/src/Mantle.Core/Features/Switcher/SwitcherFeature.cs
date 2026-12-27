using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;
using Mantle.Core.State;

namespace Mantle.Core.Features.Switcher;

/// <summary>
/// [Feature("switcher")] (lib/switcher.js start/stop/rest/onEvent/COMMANDS): the Alt+Tab switcher's service. The keys,
/// the selection, the order and the switch itself stay the linked sidecar's (sidecar/AltTab.cs); this asks the sidecar
/// for exactly what <see cref="SwitcherHook.Want"/> allows, turns its <c>switcher</c> events into drawing through
/// <see cref="SwitcherSessions"/> and an <see cref="ISwitcherOverlay"/>, keeps the two switches (altTab, winKeys) in its
/// settings file, and publishes the state words as <c>switcher.state</c>.
/// SAFETY: with no overlay (no surface yet), a page that is not ready, the feature off or unhealthy, or Mantle resting,
/// Alt+Tab is asked back for Windows (altTab false); nothing here sits in front of any key, the kill switch included.
/// </summary>
[Feature("switcher", "Alt+Tab window switcher", true, Rest = true)]
public sealed class SwitcherFeature : IFeature
{
    public const string StateEvent = "switcher.state";
    public const string NoOverlay = "the switcher window is not drawn in native Mantle yet";
    public const string NoReady = "the switcher page has not loaded yet";
    public const string NotProved = "the switcher window has not drawn anything yet";
    public const int TickMs = 40, GridTimeoutMs = 1000, PickTimeoutMs = 1500;
    /// The drawing check: how long it may take, when a failed one is tried again (then every <see cref="ProofSlowMs"/>), how soon
    /// after an Alt+Tab that never drew, and how long an Alt+Tab must have been up for "it never drew" to mean anything.
    public const int ProofLateMs = 3000, ProofAgainMs = 10000, ProofSlowMs = 60000, ProofSoonMs = 2000, UndrawnMs = 500;
    /// Its session numbers: far above any the sidecar counts to, as Electron's warm-up (800000).
    public const long ProofSeq = 800000;
    public const string EmptyPatch = "say altTab or winKeys, true or false";
    public const string DidNotMove = "the switch did not move";

    /// <summary>What the feature is given (tests: a fake overlay, a manual clock, a key reader).</summary>
    /// <param name="Overlay">The surface; null = none (Alt+Tab stays Windows' own).</param>
    /// <param name="WindowCount">The bar's window list length, for the pre-size; null = unknown (no pre-size).</param>
    /// <param name="AltDown">GetAsyncKeyState(VK_MENU) high bit, for the stuck-overlay guard; null = cannot read.</param>
    /// <param name="Now">Milliseconds on the sidecar's keyAt clock (QueryPerformanceCounter); default Stopwatch.</param>
    /// <param name="AllowForeground">AllowSetForegroundWindow(pid) before a click's switch; null = not available.</param>
    /// <param name="HandBack">The UNSCOPED platform's <c>hotkey</c> call for the stop/rest hand-back: the feature's own platform
    /// refuses every call once its stop has begun (FeatureHost StopOne), so without this a rest leaves Alt+Tab with the
    /// sidecar's machine (it still switches on Alt-up, with nothing drawn). The composition root passes it.</param>
    /// <param name="Proof">Take Alt+Tab only once the window has really DRAWN (an unseen drawing check at start, and again after an
    /// Alt+Tab it never drew). The app turns it on; off here only so a test can say "ready" and mean it.</param>
    /// <param name="ShowInTest">A <c>--test</c> run whose windows are really visible (a cloud runner): the overlay may come on
    /// screen for the test's own events. Never lets a test run install the keyboard hook: that asks <c>Flags.Test</c> itself.</param>
    public sealed record Host(ISwitcherOverlay? Overlay = null, Func<int?>? WindowCount = null, Func<bool?>? AltDown = null,
        Func<double>? Now = null, HostClock? Clock = null, Func<int, bool>? AllowForeground = null,
        Func<JsonObject, ValueTask<PlatformReply>>? HandBack = null, Action<string>? OnWinKey = null,
        bool Proof = false, bool ShowInTest = false, Func<string, string?>? PinnedName = null,
        Action<SwitcherTray?>? OnState = null);
    // OnState: the two switches and their state lines, after every change, for the tray menu (SWI-128); null = the feature stopped.
    // PinnedName: a window handle to the name of its app on the bar, for a pinned app (SWI-118); null = say the window's title.
    // OnWinKey: the bar opening its notification centre ("n") or quick settings ("a") for the sidecar's winkey event
    // (Electron's ctx.onWinKey). Null = nothing would open them, so Win+N / Win+A are never asked for (they stay Windows').

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    /// <summary>The composition root's <see cref="Host.HandBack"/> (lane r11-app-wiring): the stop/rest <c>hotkey</c> ask on
    /// the UNSCOPED platform, with the hook's own 4 s timeout. Never throws: a throw comes back as a failed reply, which
    /// StopAsync logs in one line.</summary>
    public static Func<JsonObject, ValueTask<PlatformReply>> HandBackVia(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        return async req =>
        {
            try { return await platform.CallAsync("hotkey", req, TimeSpan.FromMilliseconds(SwitcherHook.AskTimeoutMs)).ConfigureAwait(true); }
            catch (Exception e) { return PlatformReply.Fail(PlatformOutcome.Failed, $"hotkey threw: {PlatformWords.Kind(e)}"); }
        };
    }

    readonly Host? _given;
    public SwitcherFeature() { }
    public SwitcherFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    SwitcherHookClient _client = null!;
    SwitcherSessions _sess = null!;
    SwitcherSettings _settings = SwitcherSettings.Default;
    SwitcherPage _page = new(false, NoReady);
    string? _settingsNote, _resting, _quitting;
    bool _stopped, _made, _hidden;
    IDisposable? _tick, _presize, _proof;
    long _proofSeq = ProofSeq;
    int _proofFails;
    int? _windows;
    SwitcherPiece? _last;

    double Now() => _h.Now?.Invoke() ?? Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// The two switches as Electron's loadSettings reads them: a boolean is taken, anything else leaves the default (on).
    public static (SwitcherSettings Settings, string? Note) ReadSettings(Data.IStore store)
    {
        bool altTab = true, winKeys = true;
        var bad = new List<string>();
        if (store.TryGet("altTab", out var a)) { if (a.ValueKind is JsonValueKind.True or JsonValueKind.False) altTab = a.GetBoolean(); else bad.Add("altTab"); }
        if (store.TryGet("winKeys", out var w)) { if (w.ValueKind is JsonValueKind.True or JsonValueKind.False) winKeys = w.GetBoolean(); else bad.Add("winKeys"); }
        string? note = bad.Count == 0 ? null : $"the saved {string.Join(" and ", bad)} {(bad.Count == 1 ? "was" : "were")} not true or false, so {(bad.Count == 1 ? "it is" : "both are")} at the default (on)";
        return (new SwitcherSettings(altTab, winKeys), note);
    }

    /// <summary>settings.switcher's patch (SWI-127): only booleans for altTab / winKeys; none is refused in words.</summary>
    public static (bool? AltTab, bool? WinKeys, string? Error) Patch(JsonElement a)
    {
        bool? Get(string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        var at = Get("altTab");
        var wk = Get("winKeys");
        return at is null && wk is null ? (null, null, EmptyPatch) : (at, wk, null);
    }

    public async ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        (_settings, _settingsNote) = ReadSettings(ctx.Settings);
        if (_settingsNote is not null) ctx.Log(_settingsNote);
        _client = new SwitcherHookClient(ctx.Platform, ctx.Log);
        _hidden = ctx.Flags.Test && !_h.ShowInTest;      // whether it may DRAW on a screen; the hook asks Flags.Test itself
        _sess = new SwitcherSessions(_h.Overlay ?? new Absent(), _hidden, Grid, ctx.Log);
        if (_h.Overlay is null) _page = new SwitcherPage(false, NoOverlay);

        ctx.Replay(StateEvent, () => _last ?? Piece());
        ctx.Platform.On("switcher", e => OnEvent(e.Body));
        // The bar's window list: only its length is kept, to size the parked window ahead of the next Alt+Tab.
        ctx.Platform.On("windows", e =>
        {
            if (e.Body.ValueKind != JsonValueKind.Object || !e.Body.TryGetProperty("list", out var l) || l.ValueKind != JsonValueKind.Array) return;
            int n = l.GetArrayLength();
            if (_windows == n) return;
            _windows = n;
            PresizeSoon();
        });
        ctx.Platform.OnStatus(st =>
        {
            if (st.State == PlatformState.Ok) { _ = Apply("the sidecar is running again"); return; }
            // The hook died with the sidecar's process, so Alt+Tab is already Windows' own again.
            _sess.EndAll("the sidecar stopped", Now());
            Publish();
        });
        ctx.OnEnabled(on =>
        {
            if (!on) _sess.EndAll("the switcher was turned off", Now());
            else if (_made && !_page.Ready) ProveIn(0);
            _ = Apply(on ? "the switcher was turned on" : "the switcher was turned off");
        });

        ctx.Command("ready", cmd => Guard(() =>
        {
            if (_h.Overlay is not null && _h.Proof)
            {
                // Made is not drawn: Alt+Tab stays Windows' own until a check has really drawn (Prove).
                _made = true;
                if (_page.Ready) return Ok(new JsonObject { ["ok"] = true });
                _page = new SwitcherPage(false, NotProved);
                _sess.PageDrew = false;
                _proofFails = 0;
                Publish();
                ProveIn(0);
            }
            else if (!_page.Ready && _h.Overlay is not null)
            {
                _page = new SwitcherPage(true, null);
                _sess.PageDrew = false;               // a new page has drawn nothing yet: the next open is cold
                ctx.Log($"the switcher page is ready{(ctx.Flags.Test ? "; test mode: it is never shown and Alt+Tab stays Windows' own" : "")}");
                _ = Apply("the switcher page is ready");
            }
            return Ok(new JsonObject { ["ok"] = true });
        }));
        ctx.Command("down", c => Guard(() =>
        {
            // The page crashed, failed to load or stopped responding: never switch blind (SWI-138, the hand-back half).
            string why = c.Args.ValueKind == JsonValueKind.Object && c.Args.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString() ?? "the switcher page went away" : "the switcher page went away";
            if (_page.Ready || _page.Reason != why) ctx.Log($"Alt+Tab goes back to Windows' own: {why}");
            _made = false;                                // whatever comes next has to say ready again, and draw
            _proof?.Dispose();
            _proof = null;
            _page = new SwitcherPage(false, why, true);
            _sess.EndAll(why, Now());
            _sess.Forget();
            _ = Apply(why);
            return Ok(new JsonObject { ["ok"] = true });
        }));
        ctx.Command("painted", c => Guard(() =>
        {
            var a = c.Args;
            if ((long)Num(a, "notice") is > 0 and var nid)
            {
                string? late = _sess.NoticePainted(nid, NumOrNaN(a, "vw"), NumOrNaN(a, "vh"));
                Arm();
                var r = new JsonObject { ["ok"] = true };
                if (late == "stale") r["stale"] = true; else if (late is not null) r["waiting"] = late["waiting: ".Length..];
                return Ok(r);
            }
            long seq = (long)Num(a, "seq");
            var boxes = new List<PreviewBox?>();
            if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("boxes", out var bs) && bs.ValueKind == JsonValueKind.Array)
                foreach (var b in bs.EnumerateArray())
                    boxes.Add(b.ValueKind == JsonValueKind.Object && b.TryGetProperty("hwnd", out var h)
                        ? new PreviewBox(h.ValueKind == JsonValueKind.String ? h.GetString() : h.GetRawText(), Num(b, "x"), Num(b, "y"), Num(b, "w"), Num(b, "h"))
                        : null);
            var drawn = _sess.Current;
            string? held = _sess.Painted(seq, NumOrNaN(a, "vw"), NumOrNaN(a, "vh"), boxes, NumOrNaN(a, "dpr"), Now());
            if (held is null && drawn is { Rehearsal: ProofName }) Proved(drawn);
            Arm();
            var o = new JsonObject { ["ok"] = true };
            if (held == "stale") o["stale"] = true;
            else if (held is not null) o["waiting"] = held.StartsWith("waiting: ", StringComparison.Ordinal) ? held["waiting: ".Length..] : held;
            else o["thumbs"] = _sess.Current?.Thumbs?.Count ?? 0;
            return Ok(o);
        }));
        ctx.Command("dismiss", c => Guard(() =>
        {
            bool was = _sess.HideNotice("it was clicked");
            Arm();
            return Ok(new JsonObject { ["ok"] = true, ["hidden"] = was });
        }));
        ctx.Command("pick", c => Guard(async () =>
        {
            var a = c.Args;
            if (!(NumOrNaN(a, "seq") is double sq && sq == Math.Floor(sq)) || !(NumOrNaN(a, "index") is double ix && ix == Math.Floor(ix) && ix >= 0))
                return Ok(new JsonObject { ["ok"] = false, ["reason"] = "switcher.pick needs the seq and index of a tile" });
            string? hwnd = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("hwnd", out var hv) && hv.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? (hv.ValueKind == JsonValueKind.String ? hv.GetString() : hv.GetRawText()) : null;
            var (index, err) = _sess.PickIndex((long)sq, (int)ix, hwnd);
            if (err is not null) return Ok(new JsonObject { ["ok"] = false, ["reason"] = err });
            // THIS process received the click, so it may hand its right to set the foreground window to the sidecar.
            bool granted = false;
            int? pid = ctx.Platform.Status.Info?.Pid;
            if (_h.AllowForeground is { } allow && pid is int p && p > 0) { try { granted = allow(p); } catch { granted = false; } }
            var r = await ctx.Platform.CallAsync("hotkey", new JsonObject { ["op"] = "pick", ["seq"] = (long)sq, ["index"] = index },
                TimeSpan.FromMilliseconds(PickTimeoutMs)).ConfigureAwait(true);
            return Ok(r.Ok ? new JsonObject { ["ok"] = true, ["granted"] = granted }
                : new JsonObject { ["ok"] = false, ["reason"] = $"the click could not reach the sidecar: {r.Error}" });
        }));
        ctx.Command("status", _ => Guard(() => Ok(Status())));
        ctx.Command("settings", _ => Guard(() => Ok(View())));
        ctx.Command("set", c => Guard(async () =>
        {
            var (at, wk, err) = Patch(c.Args);
            if (err is not null) { var v = View(); v["ok"] = false; v["reason"] = err; return Ok(v); }
            var changed = new List<string>();
            var s = _settings;
            if (at is bool x && x != s.AltTab) { s = s with { AltTab = x }; changed.Add($"Mantle's Alt+Tab {(x ? "on" : "off")}"); }
            if (wk is bool y && y != s.WinKeys) { s = s with { WinKeys = y }; changed.Add($"Win+N / Win+A {(y ? "on" : "off")}"); }
            if (changed.Count > 0)
            {
                _settings = s;
                var w1 = await ctx.Settings.SetAsync("altTab", JsonValue.Create(s.AltTab)).ConfigureAwait(true);
                var w2 = await ctx.Settings.SetAsync("winKeys", JsonValue.Create(s.WinKeys)).ConfigureAwait(true);
                _settingsNote = w1.Ok && w2.Ok ? null
                    : $"the switch was changed but its settings file could not be written ({(w1.Ok ? w2.Reason : w1.Reason)}), so it will be back to the old setting after a restart";
                if (_settingsNote is not null) ctx.Log(_settingsNote);
                string who = c.Caller;
                ctx.Log($"{string.Join(", ", changed)} ({who})");
                await Apply($"{who} turned {string.Join(", ", changed)}").ConfigureAwait(true);
            }
            bool moved = (at is null || _settings.AltTab == at) && (wk is null || _settings.WinKeys == wk);
            var view = View();
            view["ok"] = moved;
            view["reason"] = moved ? null : DidNotMove;
            return Ok(view);
        }));

        PresizeSoon();
        if (_h.Proof && _h.Overlay is { } made && IsAlive(made))
        {
            _made = true;                                 // the window was there before this service (a wake after a game)
            _page = new SwitcherPage(false, NotProved);
            ProveIn(0);
        }
        if (ctx.Flags.Test && _h.ShowInTest) ctx.Command("lab", c => Guard(() => Lab(c.Args)));
        await Apply("the switcher started").ConfigureAwait(true);
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        if (_stopped || _sess is null) { _stopped = true; return; }
        _stopped = true;
        _tick?.Dispose();
        _presize?.Dispose();
        _proof?.Dispose();
        _again?.Dispose();
        _tick = _presize = _proof = _again = null;
        string why = stop.Rest ? $"resting while {SwitcherHook.RestWords(stop.Reason)}" : (string.IsNullOrEmpty(stop.Reason) ? "the switcher stopped" : stop.Reason);
        if (stop.Rest) _resting = SwitcherHook.RestWords(stop.Reason); else _quitting = stop.Reason;
        // SWI-140: nothing stays drawn, nothing keeps ticking.
        _sess.EndAll(why, Now());
        _h.Overlay?.ClearThumbs(why);
        _sess.Forget();
        _h.OnState?.Invoke(null);
        // The hand-back: Alt+Tab goes to Windows while stopped or resting. Only Host.HandBack can still reach the
        // sidecar here (the feature's own platform refuses calls once the stop began); without it this is logged.
        try
        {
            // Both go back: a stopped or resting feature hears no winkey event, so a swallowed Win+N would open nothing.
            var req = SwitcherHookClient.Request(false, false);
            ValueTask<PlatformReply> Ask() => _h.HandBack is { } hb ? hb(req)
                : _ctx.Platform.CallAsync("hotkey", req, TimeSpan.FromMilliseconds(SwitcherHook.AskTimeoutMs));
            var r = await Ask().ConfigureAwait(true);
            // A rest leaves the sidecar running, and with it the hook: one answer lost there is asked for once more.
            if (!r.Ok && stop.Rest) { req = SwitcherHookClient.Request(false, false); r = await Ask().ConfigureAwait(true); }
            if (!r.Ok) _ctx.Log($"Alt+Tab could not be handed back to Windows on the way out ({r.Error}); the sidecar gives it back when it stops");
        }
        catch (Exception e) { _ctx.Log($"Alt+Tab could not be handed back to Windows on the way out ({PlatformWords.Kind(e)})"); }
    }

    /* ---- the drawing check (better: Electron takes Alt+Tab as soon as its page has LOADED) ------------------- */

    const string ProofName = "drawing check";

    static bool IsAlive(ISwitcherOverlay o) { try { return o.Alive; } catch { return false; } }

    void ProveIn(double ms)
    {
        _proof?.Dispose();
        _proof = _stopped || !_h.Proof || !_made ? null : _clock.Later(TimeSpan.FromMilliseconds(ms), Prove);
    }

    /// Draw a made-up Alt+Tab on the parked window, never on screen: no window of the user's is listed, named or pictured.
    void Prove()
    {
        _proof = null;
        if (_stopped || !_made || !_ctx.Enabled) return;
        if (_sess.Current is not null) { ProveIn(ProofSoonMs); return; }      // a real one is up: never push it aside
        try
        {
            var s = _sess.Open(ProofOpen(++_proofSeq, Math.Clamp(Windows() ?? 6, 1, 12)), Now(), true, null, ProofName);
            if (s.Undrawn is { } undrawn) { ProofFailed(s, undrawn); return; }
            _proof = _clock.Later(TimeSpan.FromMilliseconds(ProofLateMs), () =>
            {
                _proof = null;
                if (_stopped) return;
                if (_sess.Current == s) ProofFailed(s, $"the switcher window did not draw within {ProofLateMs / 1000} s");
                else ProveIn(ProofSoonMs);                                    // a real Alt+Tab pushed the check aside
            });
        }
        catch (Exception e) { ProofFailed(_sess.Current, $"the switcher window could not be drawn on ({PlatformWords.Why(e)})"); }
    }

    static JsonElement ProofOpen(long seq, int n)
    {
        var list = new JsonArray();
        // "none1" is no handle: CleanBoxes drops it, so DWM is asked for nothing
        for (int i = 1; i <= n; i++) list.Add((JsonNode)new JsonObject { ["hwnd"] = $"none{i}", ["title"] = "Mantle", ["pid"] = 0 });
        using var doc = JsonDocument.Parse(new JsonObject { ["op"] = "open", ["seq"] = seq, ["sel"] = n > 1 ? 1 : 0, ["current"] = 0, ["list"] = list }.ToJsonString());
        return doc.RootElement.Clone();
    }

    void Proved(SwitcherSession s)
    {
        _proof?.Dispose();
        _proof = null;
        _sess.End(s, "the drawing check is done", Now());
        _proofFails = 0;
        if (_page.Ready) return;
        _page = new SwitcherPage(true, null);
        _ctx.Log($"the switcher window draws (its check took {Math.Round((s.Painted ?? s.Recv) - s.Recv)} ms){(_ctx.Flags.Test ? "; test mode: Alt+Tab stays Windows' own" : "")}");
        PresizeSoon();
        _ = Apply("the switcher window draws");
    }

    void ProofFailed(SwitcherSession? s, string why)
    {
        if (s is not null) _sess.End(s, why, Now());
        _proofFails++;
        PageDown(why);
        ProveIn(_proofFails == 1 ? ProofAgainMs : ProofSlowMs);
    }

    /// The window cannot be trusted to draw: Alt+Tab goes back to Windows, at once or (while Alt is held) when this Alt+Tab
    /// ends, since the sidecar is still the one that switches it.
    void PageDown(string why)
    {
        if (!_page.Ready && _page.Reason == why) return;
        _page = new SwitcherPage(false, why, true);
        _ctx.Log($"Alt+Tab goes back to Windows' own: {why}");
        _ = Apply(why);
    }

    /// Drawing threw: the same as a window that cannot draw. When it threw while an Alt+Tab was ending, the hand-back that
    /// waited for that end is asked for here (AfterEnd was never reached).
    void Threw(Exception e, bool ended)
    {
        if (_h.Proof && _page.Ready)
        {
            PageDown($"drawing the switcher failed ({PlatformWords.Why(e)})");
            ProveIn(ProofAgainMs);
        }
        if (ended && _client.PendingApply is { } why) _ = Apply(why);
    }

    /// A real Alt+Tab that is over (or still up) and never drew: checked again; one that could not be drawn at all takes the page down now.
    void Judge(SwitcherSession? s, double now)
    {
        if (!_h.Proof || s is null || s.Rehearsal is not null || s.Painted is not null || !_page.Ready) return;
        if (s.Undrawn is { } u) { if (!_hidden) { PageDown(u); ProveIn(ProofSoonMs); } return; }
        double up = (s.Ended ?? now) - s.Recv;
        if (s.Ended is null && up >= SwitcherSessions.PaintLateMs) { PageDown($"the switcher window did not draw an Alt+Tab within {SwitcherSessions.PaintLateMs / 1000.0:0.0} s"); ProveIn(ProofSoonMs); }
        else if (s.Ended is not null && up >= UndrawnMs) ProveIn(ProofSoonMs);
    }

    /* ---- the hook ----------------------------------------------------------------------------- */

    bool FeatureUp => _ctx.Enabled && !_stopped;

    async Task Apply(string why)
    {
        if (_stopped) return;
        var f = _ctx.Flags;
        // The feature off: neither key is Mantle's (no Windows changes while off). Win+N / Win+A only with something to open.
        var want = FeatureUp ? _settings with { WinKeys = _settings.WinKeys && _h.OnWinKey is not null } : new SwitcherSettings(false, false);
        bool open = _sess.Current is { Rehearsal: null, Ended: null };
        var step = await _client.ApplyAsync(why, want, _page, _resting, FeatureUp, true, f.Test, f.Live, open).ConfigureAwait(true);
        var piece = Publish();
        if (step == HookStep.Ask || step == HookStep.Blocked) _client.LogState(why, piece);
        if (step == HookStep.Ask) AskAgain(why);
    }

    /// A hand-back that did not get through is asked for again (2 s, then twice as long each time, 30 s at most) until the
    /// sidecar has said Alt+Tab is Windows' own; it must never stay with a switcher that cannot show.
    void AskAgain(string why)
    {
        _again?.Dispose();
        _again = null;
        if (_stopped || !_client.HandBackOwed) { _againMs = AgainFirstMs; return; }
        _ctx.Log($"Alt+Tab could not be handed back to Windows ({_client.HookErr ?? "no answer said so"}); asking again in {_againMs / 1000:0} s");
        _again = _clock.Later(TimeSpan.FromMilliseconds(_againMs), () => { _again = null; _ = Apply(why); });
        _againMs = Math.Min(_againMs * 2, AgainMostMs);
    }

    const double AgainFirstMs = 2000, AgainMostMs = 30000;
    double _againMs = AgainFirstMs;
    IDisposable? _again;

    SwitcherPiece Piece() => SwitcherHook.StateWords(_client.Facts(_settings, _page, _ctx.Flags.Test, _ctx.Flags.Live, _quitting, null, _settingsNote, _resting));

    SwitcherPiece Publish()
    {
        var p = Piece();
        _last = p;
        if (!_stopped)
        {
            _ctx.Broadcast(StateEvent, p);
            _h.OnState?.Invoke(new(_settings.AltTab, p.Reason, _settings.WinKeys, p.WinKeysReason));
        }
        return p;
    }

    JsonObject View()
    {
        var st = _last ?? Piece();
        return new JsonObject
        {
            ["ok"] = true, ["reason"] = null, ["altTab"] = _settings.AltTab, ["winKeys"] = _settings.WinKeys,
            ["altTabLive"] = st.AltTab, ["winKeysLive"] = st.WinKeys, ["altTabReason"] = st.Reason ?? "", ["winKeysReason"] = st.WinKeysReason ?? "",
        };
    }

    /// switcher.status (SWI-144): settings, page, hook, the session, the thumbnails' count; no title, no handle.
    /// Built as a JsonObject (the same keys an anonymous object serialized to): Native AOT has no reflection JSON.
    JsonObject Status() => new()
    {
        ["ok"] = true,
        ["settings"] = new JsonObject { ["altTab"] = _settings.AltTab, ["winKeys"] = _settings.WinKeys },
        ["page"] = new JsonObject { ["ready"] = _page.Ready, ["reason"] = _page.Reason, ["failed"] = _page.Failed },
        ["hook"] = _client.Hook is { } hk
            ? new JsonObject { ["Installed"] = hk.Installed, ["AltTab"] = hk.AltTab, ["WinKeys"] = hk.WinKeys, ["Tracking"] = hk.Tracking, ["Reason"] = hk.Reason }
            : null,
        ["hookErr"] = _client.HookErr, ["pendingApply"] = _client.PendingApply,
        ["session"] = _sess.Current is { } s
            ? new JsonObject { ["seq"] = s.Seq, ["windows"] = s.List.Count, ["shown"] = s.Shown is not null, ["painted"] = s.Painted is not null, ["undrawn"] = s.Undrawn }
            : null,
        ["thumbs"] = _sess.Current?.Thumbs?.Count ?? 0,
        ["overlay"] = _h.Overlay is null ? NoOverlay : null,
        ["resting"] = _resting,
    };

    /* ---- events ------------------------------------------------------------------------------- */

    void OnEvent(JsonElement m)
    {
        if (_stopped || m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("op", out var opv) || opv.ValueKind != JsonValueKind.String) return;
        string op = opv.GetString()!;
        try
        {
            double now = Now();
            var up = _sess.Current;
            switch (op)
            {
                case "open":
                    if (m.TryGetProperty("rehearsal", out var rh) && rh.ValueKind == JsonValueKind.True)
                    { if (_ctx.Flags.Test) _sess.Open(m, now, _page.Ready, _page.Reason, "live-list rehearsal"); break; }
                    Judge(_sess.Open(m, now, _page.Ready && FeatureUp, FeatureUp ? _page.Reason : "the switcher is off"), now);
                    break;
                case "windows": _sess.Reflow(m); break;
                case "move": _sess.Move((long)Num(m, "seq"), (int)Num(m, "sel"), m.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null); break;
                case "commit":
                    _sess.Commit((long)Num(m, "seq"), m.TryGetProperty("via", out var via) && via.ValueKind == JsonValueKind.String ? via.GetString() : null, now);
                    AfterEnd(up, now);
                    break;
                case "cancel":
                    _sess.Cancel((long)Num(m, "seq"), m.TryGetProperty("why", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString() : null, now);
                    AfterEnd(up, now);
                    break;
                case "activated":
                    bool failed = _sess.Activated(new ActivatedEvent((long)Num(m, "seq"), m.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
                        Str(m, "via"), Str(m, "how"), m.TryGetProperty("ms", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetDouble() : null,
                        Str(m, "cause"), Str(m, "reason")), out var on);
                    if (failed)
                        _sess.ShowNotice(SwitcherWords.NoticeWords(Str(m, "cause"), SwitcherWords.NameFor(PinnedName(m), Str(m, "title")), Str(m, "reason")),
                            on, now, _page.Ready && FeatureUp, FeatureUp ? _page.Reason : "the switcher is off");
                    break;
                case "winkey":
                    {
                        string key = Str(m, "key") ?? "";
                        _ctx.Log($"Win+{key.ToUpperInvariant()}: asking the bar to open its {(key == "n" ? "notification centre" : "quick settings")}");
                        _h.OnWinKey?.Invoke(key);
                        break;
                    }
                case "refused": _ctx.Log($"#{(long)Num(m, "seq")}: a click was not used: {Str(m, "reason") ?? "undefined"}"); break;
                case "hook":
                    // The sidecar's own word on its hook (a re-install, a drop): the state follows it.
                    Publish();
                    break;
            }
        }
        catch (Exception e)
        {
            _ctx.Log($"the \"{op}\" event threw: {PlatformWords.Kind(e)}");
            Threw(e, _sess.Current is null);
        }
        Arm();
    }

    void AfterEnd(SwitcherSession? s, double now)
    {
        if (s?.Ended is not null) Judge(s, now);
        PresizeSoon();
        if (_client.PendingApply is { } why) _ = Apply(why);
    }

    void Grid(long seq, int cols)
    {
        _ = GridAsync(seq, cols);
    }

    async Task GridAsync(long seq, int cols)
    {
        var r = await _ctx.Platform.CallAsync("hotkey", new JsonObject { ["op"] = "grid", ["seq"] = seq, ["cols"] = cols },
            TimeSpan.FromMilliseconds(GridTimeoutMs)).ConfigureAwait(true);
        if (!r.Ok) _ctx.Log($"#{seq}: the arrow keys stay left/right only (the grid could not be sent: {r.Error})");
    }

    /* ---- the clock ------------------------------------------------------------------------------ */

    /// The clock runs only while an Alt+Tab is up: every 40 ms (late paint, the stuck-overlay guard), first at the moment its
    /// 100 ms show delay ends. With none up nothing ticks (better: Electron's pre-size asks twice a second, all day).
    void Arm()
    {
        _tick?.Dispose();
        _tick = null;
        if (_stopped) return;
        if (_sess.Current is not { } cur)
        {
            // a notice needs one tick, at the moment it comes down
            if (_sess.NoticeHideAt is { } hide) _tick = _clock.Later(TimeSpan.FromMilliseconds(Math.Max(1, hide - Now())), Tick);
            return;
        }
        double due = cur.Due ? TickMs : Math.Clamp(cur.DueAt - Now(), 1, TickMs);
        _tick = _clock.Later(TimeSpan.FromMilliseconds(due), Tick);
    }

    void Tick()
    {
        _tick = null;
        if (_stopped) return;
        double now = Now();
        try
        {
            var before = _sess.Current;
            _sess.Tick(now, _h.AltDown ?? (() => null));
            if (before is not null && _sess.Current is null) AfterEnd(before, now);
            else Judge(before, now);
        }
        catch (Exception e)
        {
            _ctx.Log($"the switcher's clock tick threw: {PlatformWords.Kind(e)}");
            Threw(e, _sess.Current is null);
        }
        Arm();
    }

    /// A lookup that throws costs only the nicer name.
    string? PinnedName(JsonElement m)
    {
        if (_h.PinnedName is not { } find || !m.TryGetProperty("hwnd", out var h)) return null;
        try { return find(h.ValueKind == JsonValueKind.String ? h.GetString()! : h.GetRawText()); }
        catch (Exception e) { _ctx.Log($"the bar's name for a window could not be read: {PlatformWords.Kind(e)}"); return null; }
    }

    int? Windows() => _h.WindowCount?.Invoke() ?? _windows;

    /// The pre-size, once, 500 ms after the last thing that could change the next Alt+Tab's size (a window opened or closed,
    /// an Alt+Tab ended, the window drew).
    void PresizeSoon()
    {
        _presize?.Dispose();
        _presize = _stopped ? null : _clock.Later(TimeSpan.FromMilliseconds(SwitcherSessions.PresizeMs), () =>
        {
            _presize = null;
            try
            {
                // SWI-052: a hidden test run never shows the window, and with Alt+Tab off there is no next one.
                if (SwitcherSessions.PresizeWanted(_stopped, _hidden, _settings.AltTab && FeatureUp, _resting is not null) && Windows() is int n)
                    _sess.Presize(n, _page.Ready);
            }
            catch (Exception e) { _ctx.Log($"the switcher's pre-size threw: {PlatformWords.Kind(e)}"); }
        });
    }

    /* ---- a visible test run's own Alt+Tab ----------------------------------------------------------------- */

    /// <summary><c>switcher.lab {events:[{at, op, ...}], status}</c>, only in a <c>--test</c> run whose windows are visible: the
    /// sidecar's own events, played at their times from the list the test wrote (its stand-in windows), since a test run has no
    /// keyboard hook. An <c>open</c> is stamped with the moment it is played, so the timing words mean "from the key".</summary>
    CommandResult Lab(JsonElement a)
    {
        int n = 0;
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("events", out var evs) && evs.ValueKind == JsonValueKind.Array)
            foreach (var ev in evs.EnumerateArray())
            {
                if (JsonNode.Parse(ev.GetRawText()) is not JsonObject o) continue;
                n++;
                _clock.Later(TimeSpan.FromMilliseconds(Math.Clamp(Num(ev, "at"), 0, 60000)), () =>
                {
                    if (_stopped) return;
                    if ((string?)o["op"] == "open") o["keyAt"] = Now();
                    using var doc = JsonDocument.Parse(o.ToJsonString());
                    OnEvent(doc.RootElement.Clone());
                });
            }
        var st = Status();
        st["played"] = n;
        return Ok(st);
    }

    /* ---- helpers ------------------------------------------------------------------------------ */

    static double Num(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;

    static double NumOrNaN(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : double.NaN;

    static string? Str(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // JsonDocument, not JsonSerializer: Core is IsAotCompatible and the app ships Native AOT (no reflection JSON)
    static CommandResult Ok(JsonObject o) => CommandResult.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());

    ValueTask<CommandResult> Guard(Func<CommandResult> body)
    {
        try { return ValueTask.FromResult(body()); }
        catch (Exception e) { return ValueTask.FromResult(CommandResult.Fail($"the switcher could not do that ({PlatformWords.Why(e)})")); }
    }

    async ValueTask<CommandResult> Guard(Func<Task<CommandResult>> body)
    {
        try { return await body().ConfigureAwait(true); }
        catch (Exception e) { return CommandResult.Fail($"the switcher could not do that ({PlatformWords.Why(e)})"); }
    }

    /// No surface: nothing is drawn, so the page is never ready and Alt+Tab stays Windows' own.
    sealed class Absent : ISwitcherOverlay
    {
        public bool Alive => false;
        public string? Place(int x, int y, int w, int h, bool show) => "there is no switcher window";
        public void Send(string name, object payload) { }
        public ThumbResult SyncThumbs(IReadOnlyList<PreviewBox> boxes, double dpr, int originX, int originY) => new(false, "there is no switcher window", 0);
        public void ClearThumbs(string why) { }
        public double ScaleFor(PhysRect mon) => 1;
        public IReadOnlyList<PhysRect> Displays => Array.Empty<PhysRect>();
        public PhysRect PrimaryMon => new(0, 0, 1920, 1080);
        public PhysRect PrimaryWork => new(0, 0, 1920, 1040);
    }
}
