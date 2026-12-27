using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.QuickSettings;

namespace Mantle.Core.Features.PowerMode;

/// <summary>
/// The power mode row's state while quick settings is up (ui/bar/powermode.js attach(), the half without a window): the
/// optimistic click, the read-back that has the last word, the refusal that springs back with its reason, and the 3 s
/// re-read. Every answer that left before a newer click is dropped by a sequence number. Used from one thread (the
/// surface's); <c>call</c> answers on it. Nothing runs between <see cref="Close"/> and the next <see cref="Open"/>.
/// </summary>
public sealed class PowerModeRow
{
    public const double PollMs = 3000;

    readonly Func<string, JsonObject?, ValueTask<CommandResult>> _call;
    readonly Func<TimeSpan, Action, IDisposable> _later;
    readonly Action _changed;
    IDisposable? _timer;
    int _seq, _opens;
    bool _open;

    public PowerModeRow(Func<string, JsonObject?, ValueTask<CommandResult>> call, Func<TimeSpan, Action, IDisposable> later, Action changed)
    {
        _call = call; _later = later; _changed = changed;
    }

    /// powermode.get's state (null: not read yet), the mode and the plan a click asked for, and their last refusals.
    public JsonObject? State { get; private set; }
    public string? Pending { get; private set; }
    public string? Err { get; private set; }
    public string? Plan { get; private set; }
    public string? PlanErr { get; private set; }
    public bool PlansOpen { get; private set; }

    public PowerModeRowView View() => PowerModeView.View(State, Pending, Err, new PowerPlanUi(Plan, PlanErr, PlansOpen));

    /// The panel opened: read now, then again 3 s after each answer until it closes. Notes of the last visit are gone.
    public void Open()
    {
        _open = true;
        Err = null; PlanErr = null; PlansOpen = false;
        _timer?.Dispose(); _timer = null;
        _ = Loop(++_opens);
    }

    public void Close()
    {
        _open = false;
        _opens++;
        _timer?.Dispose(); _timer = null;
    }

    async Task Loop(int round)
    {
        await ReadAsync().ConfigureAwait(true);
        if (!_open || round != _opens) return;
        _timer = _later(TimeSpan.FromMilliseconds(PollMs), () => { if (_open && round == _opens) _ = Loop(round); });
    }

    /// A state Windows pushed (powermode.state) or a read brought: a click in flight is newer than any of them.
    public void Take(JsonObject? state)
    {
        if (state == null || Pending != null || Plan != null) return;
        if (JsonNode.DeepEquals(State, state)) return;   // the 3 s re-read mostly brings the same: nothing to draw
        State = state;
        _changed();
    }

    public async Task ReadAsync()
    {
        int seq = _seq;
        var r = await _call("powermode.get", null).ConfigureAwait(true);
        if (seq != _seq) return;
        Take(r.Ok ? Obj(r.Result) ?? new JsonObject { ["ok"] = false, ["reason"] = "powermode.get answered with nothing" }
            : new JsonObject { ["ok"] = false, ["reason"] = "the power mode could not be asked for: " + r.Error });
    }

    public async Task SetAsync(string mode)
    {
        // no click while unread, unavailable or locked (settable false; absent is settable)
        if (State is not { } was || !QsParts.IsOk(was) || QsParts.IsFalse(was["available"]) || QsParts.IsFalse(was["settable"])) return;
        if (Pending != null || Plan != null) return;
        Err = null;
        if (QsParts.Str(was["mode"]) == mode) { _changed(); return; }
        Pending = mode; _seq++;
        _changed();
        var r = await _call("powermode.set", new JsonObject { ["mode"] = mode }).ConfigureAwait(true);
        var res = r.Ok ? Obj(r.Result) : null;
        Pending = null;
        State = res?["state"] is JsonObject st ? (JsonObject)st.DeepClone() : was;   // the read-back, or spring back
        Err = Refusal(r, res, "powermode.set");
        _changed();
        if (!r.Ok) await ReadAsync().ConfigureAwait(true);
    }

    public async Task SetPlanAsync(string guid)
    {
        if (State is not { } was || !QsParts.IsOk(was) || Pending != null || Plan != null) return;
        PlanErr = null;
        foreach (var n in was["plans"] as JsonArray ?? new JsonArray())
            if (n is JsonObject p && QsParts.IsTrue(p["active"]) && QsParts.Str(p["guid"]) == guid) { _changed(); return; }
        Plan = guid; _seq++;
        _changed();
        var r = await _call("powermode.plan", new JsonObject { ["plan"] = guid }).ConfigureAwait(true);
        var res = r.Ok ? Obj(r.Result) : null;
        Plan = null;
        if (res?["state"] is JsonObject st) State = (JsonObject)st.DeepClone();
        PlanErr = Refusal(r, res, "powermode.plan");
        if (PlanErr == null) PlansOpen = false;
        _changed();
        if (!r.Ok) await ReadAsync().ConfigureAwait(true);
    }

    public void TogglePlans() { PlansOpen = !PlansOpen; PlanErr = null; _changed(); }

    static string? Refusal(CommandResult r, JsonObject? res, string verb)
        => !r.Ok ? r.Error ?? "no reason was given"
            : res == null ? verb + " answered with nothing"
            : QsParts.IsOk(res) ? null : QsParts.Str(res["reason"]) ?? "no reason was given";

    static JsonObject? Obj(JsonElement e) => e.ValueKind == JsonValueKind.Object ? JsonNode.Parse(e.GetRawText()) as JsonObject : null;
}
