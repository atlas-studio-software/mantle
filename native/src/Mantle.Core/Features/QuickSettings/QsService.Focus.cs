using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>
/// Focus (lib/features/qstiles.js startFocus/endFocus): 30 minutes on Mantle's own timer, labelled "Focus", with Do not
/// disturb on. The record {on, endAt, minutes, dndByFocus, startedAt} is written BEFORE Do not disturb is switched, so
/// whatever happens next Mantle still knows what to put back: when the timer ends, is cancelled or replaced, when a
/// restarted Mantle finds no Focus timer, and when Mantle quits. Do not disturb that was already on, or that was turned
/// off by hand meanwhile, is left alone. The record and the tiles' switch are the qstiles feature's (QsTilesFeature).
/// </summary>
public sealed partial class QsService
{
    public const string SwitchedOff = "These tiles are switched off in Mantle's tray menu";
    public const string FocusLabel = "Focus";
    public const string NoRecord = "Mantle cannot keep note of what to put back (these tiles are not up yet)";
    public const int FirstReadMs = 3000, FocusSettleMs = 8000, DndBackMs = 2000;

    Func<bool>? _tEnabled;
    Func<JsonObject?, ValueTask<string?>>? _tSave;
    IDisposable? _tProjectSub, _tTimerSub, _tReadySub, _tFirstRead, _tSettle;
    bool _focusTimerOn;

    /// <summary>The qstiles feature is up: its switch, the saved Focus record and where to save it (null = saved, else why not).</summary>
    public void AttachTiles(Func<bool> enabled, JsonObject? saved, Func<JsonObject?, ValueTask<string?>> save)
    {
        DetachTiles();
        TilesInit();
        _tEnabled = enabled;
        _tSave = save;
        if (_o.Test) { TilesPublish(); return; }   // a --test run starts no Focus, so there is none to end
        _tFocus = CleanRecord(saved);
        // before the subscription, whose replay may be the "idle" of a timer that is still coming back
        _tSettle = _o.Host.Delay(TimeSpan.FromMilliseconds(FocusSettleMs), () => FocusLost("its timer did not come back after Mantle restarted"));
        _tTimerSub = _o.Events.Subscribe<JsonElement>("timer.state", OnTimer);
        _tProjectSub = _o.Events.Subscribe<JsonElement>(Mantle.Core.Features.Project.ProjectFeature.StateEvent, TilesProject);
        _tReadySub = _o.Platform.OnReady(() => {
            _tFirstRead?.Dispose();
            _tFirstRead = _o.Host.Delay(TimeSpan.FromMilliseconds(FirstReadMs), () => _ = TilesRefreshAsync("start"));
        });
        TilesPublish();
    }

    /// The qstiles switch moved: the tiles are drawn again.
    public void TilesChanged() => TilesPublish();

    void DetachTiles()
    {
        _tProjectSub?.Dispose(); _tTimerSub?.Dispose(); _tReadySub?.Dispose(); _tFirstRead?.Dispose(); _tSettle?.Dispose();
        _tProjectSub = _tTimerSub = _tReadySub = _tFirstRead = _tSettle = null;
        _tSave = null;
    }

    /// <summary>Mantle quits: Do not disturb that Focus turned on goes back off. If that fails the record stays for the next start.</summary>
    public async ValueTask StopTilesAsync(string why)
    {
        var save = _tSave;
        DetachTiles();
        if (_o.Test || _tFocus == null || !QsParts.IsTrue(_tFocus["dndByFocus"])) return;
        _o.Log($"qs: the tiles stopped ({why}): putting Do not disturb back off (Focus had it on)");
        var r = await _o.Platform.CallAsync("sysnotify.dnd", new JsonObject { ["on"] = false }, TimeSpan.FromMilliseconds(DndBackMs)).ConfigureAwait(true);
        if (!r.Ok) { _o.Log($"qs: Do not disturb did not go back off ({r.Error ?? r.Outcome.ToString()}); the next start tries again"); return; }
        _tFocus = null;
        if (save != null) await SaveRecordAsync(save).ConfigureAwait(true);
    }

    static JsonObject? CleanRecord(JsonObject? f)
    {
        if (f == null || QsParts.Num(f["endAt"]) is not { } end) return null;
        double min = QsParts.Num(f["minutes"]) ?? 0;
        return new JsonObject {
            ["on"] = true, ["endAt"] = end, ["minutes"] = min > 0 ? min : QsTiles.FocusMin,
            ["dndByFocus"] = QsParts.IsTrue(f["dndByFocus"]), ["startedAt"] = QsParts.Num(f["startedAt"]) is { } s ? JsonValue.Create(s) : null,
        };
    }

    ValueTask SaveFocusAsync() => _tSave is { } save ? SaveRecordAsync(save) : ValueTask.CompletedTask;

    async ValueTask SaveRecordAsync(Func<JsonObject?, ValueTask<string?>> save)
    {
        string? why;
        try { why = await save((JsonObject?)_tFocus?.DeepClone()).ConfigureAwait(true); }
        catch (Exception e) { why = PlatformWords.Why(e); }
        if (why != null) _o.Log($"qs: the focus record could not be saved ({why})");
    }

    /// The fixture's answer in a --test run, else whether Mantle's timer takes a start.
    JsonObject TimerNow() => _tTimer ?? (_o.Commands?.Has("timer.start") == true
        ? new JsonObject { ["ok"] = true, ["reason"] = null }
        : new JsonObject { ["ok"] = false, ["reason"] = NoTimer });

    void OnTimer(JsonElement v)
    {
        bool obj = v.ValueKind == JsonValueKind.Object;
        _focusTimerOn = obj && v.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == "timer"
                        && v.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String && l.GetString() == FocusLabel;
        // while a restarted Mantle's timer may still be coming back (the settle wait), its first "idle" is not an end
        if (_tSettle == null) FocusLost("its timer is no longer running");
    }

    void FocusLost(string why)
    {
        if (_tSettle != null) { _tSettle.Dispose(); _tSettle = null; }
        if (_tFocus != null && !_focusTimerOn) _ = EndLostAsync(why);
    }

    async Task EndLostAsync(string why)
    {
        try {
            var r = await EndFocusAsync(why, cancelTimer: false).ConfigureAwait(true);
            if (QsParts.Str(r["reason"]) is { } note) _o.Log("qs: " + note);
        } catch (Exception e) { _o.Log($"qs: Focus did not end cleanly ({PlatformWords.Kind(e)})"); }
        TilesPublish();
    }

    /// The Do not disturb tile: off by hand while Focus holds it, so Focus keeps its timer but no longer owns it.
    async ValueTask<JsonObject> DndByHandAsync(bool on)
    {
        var r = await SetDndAsync(on, "its tile").ConfigureAwait(true);
        if (!on && QsParts.IsTrue(r["ok"]) && !QsParts.IsTrue(r["dryRun"]) && _tFocus != null && QsParts.IsTrue(_tFocus["dndByFocus"])) {
            _tFocus["dndByFocus"] = false;
            await SaveFocusAsync().ConfigureAwait(true);
        }
        return r;
    }

    async ValueTask<JsonObject> StartFocusAsync()
    {
        var t = TimerNow();
        if (QsParts.IsFalse(t["ok"])) return TileReply("focus", false, "Focus did not start: " + (QsParts.Str(t["reason"]) ?? NoTimer));
        bool dndWasOn = QsParts.IsTrue(_tDnd?["on"]);
        bool canQuiet = _tDnd != null && !QsParts.IsFalse(_tDnd["ok"]) && !QsParts.IsFalse(_tDnd["writable"]);
        bool quiet = !dndWasOn && canQuiet;
        if (_o.Test) {
            _o.Log($"qs: dry run (--test): Focus would start a {QsTiles.FocusMin} min timer labelled \"{FocusLabel}\"" +
                   (quiet ? " and ask the sidecar sysnotify.dnd {\"on\":true}" : "") + "; nothing was started, Windows was not changed");
            return TileReply("focus", true, $"test run: would start a {QsTiles.FocusMin} min Focus timer" + (quiet ? " and turn Do not disturb on" : ""), dry: true);
        }
        if (_tSave == null || _o.Commands == null) return TileReply("focus", false, "Focus did not start: " + NoRecord);
        long ms = QsTiles.FocusMin * 60000L;
        var s = await _o.Commands.CallAsync("timer.start", new JsonObject { ["ms"] = ms, ["label"] = FocusLabel }, "qstiles").ConfigureAwait(true);
        if (!s.Ok) return TileReply("focus", false, "Focus did not start: " + (s.Error ?? "the timer refused"));
        _tSettle?.Dispose(); _tSettle = null;
        long now = _o.WallMs();
        // the record first: a crash after the switch still finds what to put back
        var f = new JsonObject { ["on"] = true, ["endAt"] = now + ms, ["minutes"] = QsTiles.FocusMin, ["dndByFocus"] = quiet, ["startedAt"] = now };
        _tFocus = f;
        await SaveFocusAsync().ConfigureAwait(true);
        string? note = null;
        if (quiet && ReferenceEquals(_tFocus, f)) {
            var d = await SetDndAsync(true, "Focus started").ConfigureAwait(true);
            if (!QsParts.IsTrue(d["ok"])) {
                f["dndByFocus"] = false;
                await SaveFocusAsync().ConfigureAwait(true);
                note = $"{QsParts.Str(d["reason"])}; Focus runs without it";
            } else if (!ReferenceEquals(_tFocus, f)) {
                // the timer was cancelled while Windows was still switching: Focus is over, so it goes back off
                var back = await SetDndAsync(false, "Focus ended while it was starting").ConfigureAwait(true);
                if (!QsParts.IsTrue(back["ok"])) return TileReply("focus", false, $"{QsParts.Str(back["reason"])}. Turn Do not disturb off from its tile");
            }
        } else if (!canQuiet) note = $"Do not disturb could not be switched ({QsParts.Str(_tDnd?["reason"]) ?? "not read yet"}); Focus runs without it";
        if (!ReferenceEquals(_tFocus, f)) return TileReply("focus", false, "Focus stopped while it was starting: its timer was cancelled");
        _o.Log($"qs: Focus started: {QsTiles.FocusMin} min" + (QsParts.IsTrue(f["dndByFocus"]) ? ", Do not disturb on" : ""));
        return TileReply("focus", true, note);
    }

    async ValueTask<JsonObject> EndFocusAsync(string why, bool cancelTimer)
    {
        var f = _tFocus;
        if (f == null || !QsParts.IsTrue(f["on"])) return TileReply("focus", true, null);
        bool byFocus = QsParts.IsTrue(f["dndByFocus"]);
        if (_o.Test) {
            _o.Log($"qs: dry run (--test): Focus would end ({why})" + (byFocus ? " and ask the sidecar sysnotify.dnd {\"on\":false}" : "") +
                   "; nothing was stopped, Windows was not changed");
            return TileReply("focus", true, "test run: would end Focus" + (byFocus ? " and turn Do not disturb back off" : ""), dry: true);
        }
        _tFocus = null;   // first, so the timer's own "cancelled" does not end it a second time
        if (cancelTimer && _focusTimerOn && _o.Commands != null) {
            var c = await _o.Commands.CallAsync("timer.cancel", null, "qstiles").ConfigureAwait(true);
            if (!c.Ok) _o.Log($"qs: the Focus timer did not cancel ({c.Error ?? "no reason given"})");
        }
        string? note = null;
        if (byFocus) {
            var d = await SetDndAsync(false, "Focus ended: " + why).ConfigureAwait(true);
            if (!QsParts.IsTrue(d["ok"])) note = $"{QsParts.Str(d["reason"])}. Turn Do not disturb off from its tile";
        }
        await SaveFocusAsync().ConfigureAwait(true);
        _o.Log($"qs: Focus ended ({why})" + (byFocus ? note == null ? "; Do not disturb put back off" : "; Do not disturb is still on" : ""));
        return TileReply("focus", true, note);
    }
}
