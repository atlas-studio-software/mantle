using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Toasts;

namespace Mantle.Core.Features.Osd;

// The feature half of lib/features/osd.js: the volume keys (VolumeKeys, part 1) and the commands the pop-up
// surface (Mantle.App/Surfaces/Osd) and the bar ask. The window itself is the surface's: this side decides WHEN
// the pop-up shows and with WHAT, and sends it as events ("osd.show", "osd.level", "osd.hide"); the surface
// draws, fades and says "osd.faded {seq}" when it went, so a fade that crosses a newer show never takes it down.
//
// THE KEY TAKEOVER: the chords below are taken from Windows only by the feature host's hotkey call, which is
// sent ONLY in a --live run (FeatureHost.ApplyAsync, never in --test). In --test a volume key is driven by
// features.fire / --test-chord and steps the volume as a DRY run (VolumeKeys), so the user's volume is never
// touched. The sidecar dying gives the keys back to Windows by itself.
//
// Brightness is BrightWatch's (Windows' pop-up moved off screen, Mantle's shown); whether there is a pop-up to draw
// on at all is OsdPage's. The glide with the bar, the click-outside watch and the look at the screen are the
// surface's (Mantle.App/Surfaces/Osd): it answers osd.ready, osd.drawn, osd.broke and osd.seen.

/// <summary>What the surface is told to show. <c>Seq</c> is echoed back in <c>osd.faded</c>.</summary>
public sealed record OsdShow(string Kind, VolumeState State, bool Expand, bool Below, string Via, int Seq, bool Hold);
/// <summary>A new reading for the pop-up that is already up.</summary>
public sealed record OsdLevel(string Kind, VolumeState State);
/// <summary>Take the pop-up down now (switched off, stopped).</summary>
public sealed record OsdHide(string Why);
/// <summary>The pop-up's window failed: drop it and make another.</summary>
public sealed record OsdRemake(int Nth);

[Feature("osd", "Volume and brightness pop-up", true, Chords = new[] { "VolumeUp", "VolumeDown", "VolumeMute" }, Rest = true)]
public sealed class OsdFeature : IFeature, IOsdView
{
    public const int SeenMs = 2500;        // the surface looks 120 ms after the show, once more if covered (osd.js seen())
    public const int BackstopMs = 60000;   // hidden even if the surface never says it faded (osd.js BACKSTOP_MS)

    IToastClock? _clock;
    IFeatureContext? _ctx;
    VolumeKeys? _keys;
    BrightWatch? _bright;
    OsdPage? _page;
    bool _keysOk = true, _saidAny;
    string? _keysWhy;
    TaskCompletionSource<(bool? Seen, string? Why)>? _look;
    int _lookSeq;
    int _seq;
    bool _shown, _stopped;
    string _shownKind = "volume";
    int _w, _h;
    IDisposable? _backstop, _testT;

    public OsdFeature() { }
    /// For the tests: a clock on manual time.
    public OsdFeature(IToastClock clock) { _clock = clock; }

    public bool Shown => _shown;
    public int Seq => _seq;
    public VolumeKeys? Keys => _keys;
    public BrightWatch? Bright => _bright;
    public OsdPage? Page => _page;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _clock ??= new HostToastClock(new HostClock(null, SynchronizationContext.Current));
        _keys = new VolumeKeys(ctx.Platform, this, (ok, why) => { _keysOk = ok; _keysWhy = why; _saidAny = true; SayHealth(); }, () => ctx.Enabled, ctx.Flags.Test, _clock, ctx.Log) { Held = () => _testT != null };
        _page = new OsdPage(_clock, PageChanged, nth => ctx.Broadcast("osd.remake", new OsdRemake(nth)), () => { SayHealth(); _ = _keys.ProbeAsync(); }, ctx.Log);
        _bright = new BrightWatch(ctx.Platform, ctx.Flags.Test, () => ctx.Enabled, () => _shown ? _shownKind : null,
            s => Show("brightness", s, false, false, "brightness"), Hide, () => { if (_saidAny) SayHealth(); }, ctx.Log);
        foreach (var k in new[] { "VolumeUp", "VolumeDown", "VolumeMute" })
            ctx.OnChord(k, key => _ = _keys.OnKeyAsync(key));
        ctx.Platform.On("volume", e => _keys.OnWatch(e.Body));
        ctx.Platform.On("osd", e => _ = _bright.OnEventAsync(e.Body));
        ctx.OnEnabled(on => { if (!on) Hide("switched off in the tray"); _ = _bright.SetAsync(on); });

        ctx.Command("size", Size);
        ctx.Command("faded", Faded);
        ctx.Command("show", c => new(Answer(Show("volume", PageState(c.Args), false, false, Str(c.Args, "via", 40) ?? "bar"))));
        ctx.Command("ready", _ => { _page.Ready(); return Done(); });
        ctx.Command("drawn", _ => { _page.Drawn(); return Done(); });
        ctx.Command("broke", c => { _page.Broke(Str(c.Args, "why", 200) ?? "failed"); return Done(); });
        ctx.Command("seen", c => {
            if (_look != null && Num(c.Args, "seq") is double n && (int)n == _lookSeq)
                _look.TrySetResult((Bool(c.Args, "seen") ? true : Bool(c.Args, "hidden") ? false : null, Str(c.Args, "why", 200)));
            return Done();
        });
        ctx.Command("mixer", async c => {
            // woken just now for this press (a game rests it): nothing was read yet, so the bar's own reading, if it sent one
            var r = Show("volume", _keys?.Volume == null ? PageState(c.Args) : Current(), true, false, "bar");
            if (!r.Ok) ctx.Log($"app volumes: not opened from the bar's speaker: {r.Reason}");
            else if (ctx.Flags.Test) ctx.Log("app volumes: opened from the bar's speaker (--test)");
            return Answer(r.Ok ? await SeenAsync(r) : r);
        });
        ctx.Command("state", _ => new(CommandResult.Success(StateJson())));
        if (ctx.Flags.Test)
        {
            // --test only: the pop-up with a MADE-UP reading (Electron's testShow). Nothing is read from or
            // written to Windows; held up until testHide or `ms` (default 20 s). Native adds muted / dead / reason so
            // the screenshot pairs can draw every state the mock page draws.
            ctx.Command("testShow", c => {
                var a = c.Args;
                string k = Str(a, "kind", 20) == "brightness" ? "brightness" : "volume";
                double want = Num(a, "level") ?? 62;
                int level = (int)Math.Max(0, Math.Min(100, Math.Round(want)));
                bool dead = Bool(a, "dead");
                var st = dead ? new VolumeState(false, null, false, Str(a, "reason", 200) ?? OsdModel.NoDevice)
                              : new VolumeState(true, level, Bool(a, "muted"), null);
                int ms = (int)Math.Max(1000, Math.Min(60000, Num(a, "ms") ?? 20000));
                var r = Show(k, st, Bool(a, "expand") && k == "volume", true, "testShow", Bool(a, "below"));
                _testT?.Dispose(); _testT = null;
                if (r.Ok) _testT = _clock!.Later(ms, () => { _testT = null; Hide("testShow: its time is up"); });
                return new(Answer(r));
            });
            ctx.Command("testHide", _ => { _testT?.Dispose(); _testT = null; Hide("testHide"); return new(CommandResult.Success(StateJson())); });
        }
        // the probe needs the sidecar: at once if it is up, and again on every ready (a new sidecar process)
        ctx.Platform.OnReady(() => _ = StartAsync());
        if (ctx.Platform.Status.State == Mantle.Core.Platform.PlatformState.Ok) _ = StartAsync();
        return ValueTask.CompletedTask;
    }

    async Task StartAsync()
    {
        await _keys!.ProbeAsync();
        if (!_stopped) await _bright!.SetAsync(_ctx!.Enabled);
    }

    /// The host waits 2.5 s for this: Windows' own brightness pop-ups are back where they were before the feature is gone.
    public async ValueTask StopAsync(FeatureStop stop)
    {
        Hide(stop.Rest ? "a rest: " + stop.Reason : "stopped: " + stop.Reason);
        _stopped = true;
        _keys?.Stop();
        _page?.Stop();
        _testT?.Dispose(); _backstop?.Dispose();
        _look?.TrySetResult((null, "the pop-up stopped"));
        if (_bright != null) await _bright.StopAsync();
    }

    // ------------------------------------------------------------------ health

    /// The keys are Mantle's only while Mantle can step the volume AND has a pop-up to show it on. Brightness is
    /// only ever a note here: its failure must not give the volume keys away.
    void SayHealth()
    {
        if (_ctx == null || _stopped) return;
        if (_page?.Unhealthy is { } page) _ctx.Health(false, page);
        else if (!_keysOk) _ctx.Health(false, _keysWhy);
        else _ctx.Health(true, $"{_keysWhy ?? VolumeKeys.Note}. {_bright?.Note}");
    }

    void PageChanged()
    {
        if (_page?.Refuse != null) Hide("the pop-up itself failed");
        SayHealth();
    }

    /// The panel opened from the bar is checked on the screen by the surface; not seen = taken down, and the bar opens
    /// Quick settings with the reason. Not checked (a --test run, no helper) is never held against it.
    async Task<ShowResult> SeenAsync(ShowResult r)
    {
        if (_page is not { Known: true }) return r;
        _look?.TrySetResult((null, "a newer pop-up"));
        var look = new TaskCompletionSource<(bool? Seen, string? Why)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _look = look; _lookSeq = r.Seq;
        using var late = _clock!.Later(SeenMs, () => look.TrySetResult((null, "the pop-up did not say")));
        var (seen, why) = await look.Task;
        if (ReferenceEquals(_look, look)) _look = null;
        if (seen == true || _stopped) return r;
        if (seen == null) { _ctx!.Log($"app volumes: not checked on the screen ({why ?? "no reason given"})"); return r; }
        if (_seq == r.Seq) Hide("it could not be seen on screen");
        _ctx!.Log($"app volumes: not seen on the screen: {why}");
        return new(false, why ?? "the pop-up could not be seen on screen", r.Seq);
    }

    static ValueTask<CommandResult> Done() => new(CommandResult.Success(FeatureOptions.Parse("{\"ok\":true}")));

    // ------------------------------------------------------------------ IOsdView (what VolumeKeys asks)

    void IOsdView.Show(string kind, VolumeState state, string via) => Show(kind, state, false, false, via);

    public void PushLevel(VolumeState state)
    {
        if (_ctx == null || _stopped) return;
        _ctx.Broadcast("osd.level", new OsdLevel("volume", state));
    }

    // ------------------------------------------------------------------ show and hide

    public readonly record struct ShowResult(bool Ok, string? Reason, int Seq);

    public ShowResult Show(string kind, VolumeState state, bool expand, bool hold, string via, bool below = false)
    {
        if (_ctx == null || _stopped) return new(false, "the pop-up is stopped", _seq);
        if (!_ctx.Enabled) return new(false, "the pop-up is switched off in the tray", _seq);
        if (_page?.Refuse is { } broken) return new(false, broken, _seq);
        _shownKind = kind;
        _shown = true;
        _ctx.Broadcast("osd.show", new OsdShow(kind, state, expand, below, via, ++_seq, hold));
        _page?.Asked();
        _backstop?.Dispose();
        _backstop = _clock!.Later(BackstopMs, () => { _backstop = null; Hide("backstop: the pop-up never said it faded"); });
        return new(true, null, _seq);
    }

    public void Hide(string? why)
    {
        _backstop?.Dispose(); _backstop = null;
        if (!_shown) return;
        _shown = false;
        if (why != null && _ctx != null) { _ctx.Broadcast("osd.hide", new OsdHide(why)); if (_ctx.Flags.Test) _ctx.Log("hidden: " + why); }
    }

    VolumeState Current() => _keys?.Volume ?? new VolumeState(false, null, false, "the volume has not been read yet");

    // ------------------------------------------------------------------ commands

    ValueTask<CommandResult> Size(CommandCall c)
    {
        _w = (int)Math.Max(80, Math.Min(600, Math.Round(Num(c.Args, "w") ?? 0)));
        _h = (int)Math.Max(40, Math.Min(900, Math.Round(Num(c.Args, "h") ?? 0)));
        bool open = Bool(c.Args, "open");
        if (_ctx!.Flags.Test) _ctx.Log($"page drew {_w}x{_h}{(open ? " (panel open)" : "")}{(Str(c.Args, "at", 40) is string at ? " at " + at : "")}");
        return new(CommandResult.Success(FeatureOptions.Parse(new JsonObject { ["ok"] = true, ["w"] = _w, ["h"] = _h }.ToJsonString())));
    }

    /// THE FADE RACE (osd.js): the surface's "faded" can cross a newer show; it echoes the seq it faded, an older one is ignored.
    ValueTask<CommandResult> Faded(CommandCall c)
    {
        double? n = Num(c.Args, "seq");
        if (n is double s && s < _seq)
            return new(CommandResult.Success(FeatureOptions.Parse(new JsonObject { ["ok"] = true, ["ignored"] = $"a newer pop-up ({_seq}) is showing" }.ToJsonString())));
        Hide(null);
        return new(CommandResult.Success(FeatureOptions.Parse("{\"ok\":true}")));
    }

    /// A caller's state is checked before it reaches the surface: a number 0-100 or the real reading (pageState).
    VolumeState PageState(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("state", out var s) || s.ValueKind != JsonValueKind.Object) return Current();
        if (Num(s, "level") is not double l) return Current();
        bool ok = !(s.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False);
        return new VolumeState(ok, Math.Max(0, Math.Min(100, Math.Round(l))), Bool(s, "muted"), Str(s, "reason", 200));
    }

    JsonElement StateJson()
    {
        var v = _keys?.Volume;
        var o = new JsonObject {
            ["ok"] = true, ["shown"] = _shown, ["kind"] = _shownKind, ["seq"] = _seq,
            ["size"] = new JsonObject { ["w"] = _w, ["h"] = _h },
            ["vol"] = v == null ? null : new JsonObject { ["ok"] = v.Ok, ["level"] = v.Level, ["muted"] = v.Muted, ["reason"] = v.Reason },
            ["healthy"] = _keys?.Healthy ?? false, ["presses"] = _keys?.Presses ?? 0, ["waiting"] = _keys?.Waiting ?? 0,
            ["page"] = new JsonObject { ["known"] = _page?.Known ?? false, ["remakes"] = _page?.Remakes ?? 0, ["gaveUp"] = _page?.GaveUp ?? false, ["reason"] = _page?.Unhealthy },
            ["brightness"] = _bright?.StateJson(),
            ["keys"] = "VolumeUp, VolumeDown, VolumeMute: Mantle’s while this is on and healthy (a --live run only)",
        };
        return FeatureOptions.Parse(o.ToJsonString());
    }

    static CommandResult Answer(ShowResult r)
    {
        var o = new JsonObject { ["ok"] = r.Ok, ["seq"] = r.Seq, ["reason"] = r.Reason };
        return r.Ok ? CommandResult.Success(FeatureOptions.Parse(o.ToJsonString())) : CommandResult.Fail(r.Reason ?? "the pop-up did not show");
    }

    static double? Num(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
    static bool Bool(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static string? Str(JsonElement a, string k, int max) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() is { } s && s.Length > max ? s[..max] : v.GetString()) : null;
}
