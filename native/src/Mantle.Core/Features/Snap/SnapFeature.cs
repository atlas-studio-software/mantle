using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Snap;

/// <summary>
/// WINDOW SNAPPING (lib/features/snap.js). A Win+arrow moves the foreground window through the sidecar's snap.move
/// (sidecar/Snap.cs, linked unchanged, PLAN A4); Win+Z opens the layout picker; a snap that leaves a zone empty opens Snap
/// Assist (<see cref="SnapPanel"/>). Every frame that lands is checked by <see cref="SnapSafety"/>. The panel and the
/// notices are drawn by an <see cref="ISnapSeat"/>; a notice also goes out as <see cref="NoticeEvent"/> {title, text, work}.
/// Health: the start-up probe (snap.monitors, 3 s, asked again at 2, 5, 15 and 30 s on a timeout); any answered chord also
/// counts as healthy; while it is not healthy the host hands the chords back to Windows.
/// Win+Z NEEDS THE PANEL: while there is no window to draw it on, only that chord goes back to Windows, whose own layout
/// flyout then answers it; the arrows keep working (their notices are in the log). snap.js always holds all five.
/// </summary>
[Feature("snap", "Window snapping (Win+arrows, Win+Z)", true, Chords = new[] { "Win+Left", "Win+Right", "Win+Up", "Win+Down", PickerChord }, Rest = true)]
public sealed class SnapFeature : IFeature
{
    public const string NoticeEvent = "snap.notice";
    public const string PickerChord = "Win+Z";
    public const string NoPanel = "the snap panel is not up";

    /// <param name="Seat">Where the panel is drawn; null = no surface in this build.</param>
    /// <param name="Lab">A VISIBLE test run only: <c>snap.lab</c> names the windows its test made and presses its chords.</param>
    public sealed record Host(ISnapSeat? Seat = null, bool Lab = false);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    readonly Host _h;
    readonly ISnapSeat? _seat;
    IFeatureContext _ctx = null!;
    SnapPanel _panel = null!;
    SynchronizationContext? _host;
    Timer? _probeTimer;
    int _probeGen;
    bool _stopped, _healthy, _lost;
    SnapLab? _lab;

    public SnapFeature() : this(_configured ?? new Host()) { }
    public SnapFeature(Host h) { _h = h; _seat = h.Seat; }

    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
    static CommandResult Answer(JsonObject o) => CommandResult.Success(El(o));

    bool Off => _stopped || !_ctx.Enabled;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _host = SynchronizationContext.Current;
        _panel = new SnapPanel(AskAsync, ctx.Log, Publish, Show,
            seq => _seat?.Hide(seq), ctx.Flags.Test, _seat is null ? null : _seat.ToDip, _seat is null ? null : _seat.WorkOf, () => _lab);
        foreach (string chord in SnapCore.Dirs.Keys) ctx.OnChord(chord, c => _ = ArrowAsync(c));
        ctx.OnChord(PickerChord, c => _ = Guard(c, async () => await _panel.PickerAsync().ConfigureAwait(true)));
        ctx.OnEnabled(on => { if (!on) { _panel.Off(); _seat?.Clear("snapping was turned off"); } });
        ctx.Command("ready", _ => Do(() => { HoldPicker(null); return new JsonObject { ["ok"] = true }; }));
        ctx.Command("down", c => Do(() => { Lost(SnapWords.Str(c.Args, "reason") ?? NoPanel); return new JsonObject { ["ok"] = true }; }));
        ctx.Command("pick", PickAsync);
        ctx.Command("dismiss", async c => Answer(new JsonObject {
            ["ok"] = await _panel.DismissAsync(SnapCore.Int(c.Args, "seq"), SnapWords.Str(c.Args, "why")).ConfigureAwait(true),
        }));
        ctx.Command("shown", ShownAsync);
        if (ctx.Flags.Test && _h.Lab) ctx.Command("lab", LabAsync);
        HoldPicker(_seat is { Alive: true } ? null : NoPanel);
        ctx.Platform.OnReady(() => _ = ProbeAsync(0));
        return ValueTask.CompletedTask;
    }

    // ------------------------------------------------------------ the panel

    /// Win+Z is Mantle's while there is a window to answer it on (null), else Windows' own, with the reason.
    void HoldPicker(string? away)
    {
        if (_ctx is IFeatureChordHold h) h.HoldChord(PickerChord, away == null, away);
    }

    void Lost(string why)
    {
        _panel.End(why);
        HoldPicker(why);
    }

    void Show(SnapShow s)
    {
        if (!Off && _seat?.Show(s) == true) return;
        _lost = true;                                   // the panel is on no screen: Settle ends it once the step is over
    }

    /// After every step: nothing may stay "open" that nobody can see (switched off meanwhile, or no window to draw on).
    void Settle()
    {
        bool lost = _lost;
        _lost = false;
        if (Off) { if (_panel.Session != null) _panel.Off(); return; }
        if (lost) Lost(NoPanel);
    }

    async Task Guard(string what, Func<Task> step)
    {
        if (Off) return;
        try { await step().ConfigureAwait(true); }
        catch (Exception ex) { _ctx.Log($"{what}: the snap failed inside Mantle ({PlatformWords.Kind(ex)})"); }
        finally { Settle(); }
    }

    static ValueTask<CommandResult> Do(Func<JsonObject> f) => ValueTask.FromResult(Answer(f()));

    async ValueTask<CommandResult> PickAsync(CommandCall c)
    {
        SnapPickResult r;
        try
        {
            r = await _panel.PickAsync(SnapCore.Int(c.Args, "seq"), SnapWords.Str(c.Args, "layout"), SnapCore.Int(c.Args, "zone"),
                SnapWords.Str(c.Args, "hwnd")).ConfigureAwait(true);
        }
        finally { Settle(); }
        return r.Error is { } e ? CommandResult.Fail(e) : Answer(new JsonObject { ["ok"] = true, ["stale"] = r.Stale });
    }

    /// The panel is on screen: 60 ms later the keyboard should be on it, else its foot says to click (SNAP-096).
    async ValueTask<CommandResult> ShownAsync(CommandCall c)
    {
        int seq = SnapCore.Int(c.Args, "seq");
        string? hwnd = SnapWords.Str(c.Args, "hwnd");
        if (_seat is null || string.IsNullOrEmpty(hwnd)) return Answer(new JsonObject { ["text"] = null });
        await Task.Delay(SnapPanel.NoKeysAfterMs).ConfigureAwait(true);
        string? text = _stopped ? null : await _panel.NoKeysAsync(seq, hwnd, () => _seat.Focused).ConfigureAwait(true);
        return Answer(new JsonObject { ["text"] = text });
    }

    // ------------------------------------------------------------ notices

    void Publish(SnapNotice n)
    {
        if (_stopped) return;
        var o = new JsonObject { ["title"] = n.Title, ["text"] = n.Text };
        if (n.Work is { } w) o["work"] = new JsonObject { ["x"] = w.Left, ["y"] = w.Top, ["w"] = w.Width, ["h"] = w.Height };
        _ctx.Broadcast(NoticeEvent, El(o));
        if (!_ctx.Enabled || _seat is null) return;
        if (!_seat.Notice(n)) _ctx.Log("that notice is on no screen: " + NoPanel);
    }

    // ------------------------------------------------------------ health

    void StopProbe()
    {
        _probeGen++;
        _probeTimer?.Dispose();
        _probeTimer = null;
    }

    async Task ProbeAsync(int attempt)
    {
        _probeTimer?.Dispose();
        _probeTimer = null;
        if (_stopped) return;
        int gen = ++_probeGen;
        PlatformReply r = await _ctx.Platform.CallAsync("snap.monitors", new JsonObject(), SnapCore.ProbeTimeout).ConfigureAwait(true);
        if (_stopped || gen != _probeGen) return;
        SnapProbe p = SnapCore.Probe(r, attempt);
        _healthy = p.Ok;
        _ctx.Health(p.Ok, p.Reason);
        if (p.RetryAfter is { } after) {
            var host = _host;
            _probeTimer = new Timer(state => {
                void Go() => _ = ProbeAsync(attempt + 1);
                if (host != null) host.Post(_ => Go(), null); else Go();
            }, null, after, Timeout.InfiniteTimeSpan);
        }
    }

    Task ArrowAsync(string chord) => Guard(chord, async () => {
        await _panel.ArrowAsync(chord).ConfigureAwait(true);
    });

    /// What the snapping asks the helper. An answer about a window (an arrow, Win+Z, a pick) is as good as the start-up check's.
    async ValueTask<PlatformReply> AskAsync(string verb, JsonObject args, TimeSpan timeout)
    {
        PlatformReply r = await _ctx.Platform.CallAsync(verb, args, timeout).ConfigureAwait(true);
        if (r.Ok && !_healthy && !_stopped && verb.StartsWith("snap.", StringComparison.Ordinal)) {
            StopProbe();
            _healthy = true;
            _ctx.Health(true);
        }
        return r;
    }

    // ------------------------------------------------------------ a UI test's windows (SNAP-109)

    /// {windows: [hwnd], target: hwnd|null, chord: "Win+Z"|null}: only a visible --test run has this command. The answer is what
    /// is open and why the last panel ended; it carries no window title.
    async ValueTask<CommandResult> LabAsync(CommandCall c)
    {
        var mine = new HashSet<string>(StringComparer.Ordinal);
        if (c.Args.TryGetProperty("windows", out var ws) && ws.ValueKind == JsonValueKind.Array)
            foreach (var w in ws.EnumerateArray()) if (w.ValueKind == JsonValueKind.String) mine.Add(w.GetString()!);
        _lab = new SnapLab(SnapWords.Str(c.Args, "target"), mine);
        if (SnapWords.Str(c.Args, "chord") is { Length: > 0 } chord) {
            if (chord == PickerChord) await Guard(chord, async () => await _panel.PickerAsync().ConfigureAwait(true)).ConfigureAwait(true);
            else if (SnapCore.Dirs.ContainsKey(chord)) await ArrowAsync(chord).ConfigureAwait(true);
            else return CommandResult.Fail($"{chord} is not a snap key");
        }
        return Answer(new JsonObject {
            ["ok"] = true, ["seat"] = _seat is { Alive: true }, ["mode"] = _panel.Session?.Mode, ["seq"] = _panel.Session?.Seq,
            ["offers"] = _panel.Session?.Cands.Count, ["ended"] = _panel.LastEnded,
        });
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        if (_stopped) return ValueTask.CompletedTask;
        _stopped = true;
        StopProbe();
        _panel?.Stop(string.IsNullOrEmpty(stop.Reason) ? null : stop.Reason);
        _seat?.Clear("snapping stopped");
        return ValueTask.CompletedTask;
    }
}
