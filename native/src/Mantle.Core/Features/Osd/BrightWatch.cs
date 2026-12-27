using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Osd;

// The brightness half of lib/features/osd.js. The laptop's brightness keys are firmware hotkeys: no key reaches
// the hook, so they cannot be taken. The sidecar (osd.bright, sidecar/Osd.cs) watches for Windows' own pop-up,
// moves it off screen as it shows and VERIFIES that; its event says which of these it was:
//   hidden  moved and checked          -> Mantle's pop-up shows instead
//   failed  could not be moved         -> Mantle shows NOTHING (never two pop-ups), and the note says why
//   none    no Windows pop-up came     -> Mantle shows none either (a slider, adaptive brightness)
//   dry     a --test run: never moved  -> the pop-up still draws, so the page can be tested
//
// A brightness failure NEVER makes the feature unhealthy: that would give the volume keys back to Windows for a
// fault that is not theirs. It is said in the feature's note instead.
public sealed class BrightWatch
{
    public const string NoControl = "this screen has no brightness control Windows reports (a desktop monitor, for example), so there is no brightness pop-up to replace";

    static readonly Regex Unknown = new("unknown command", RegexOptions.IgnoreCase);
    static readonly Regex NotSupported = new("not supported|invalid class|invalid namespace|not found", RegexOptions.IgnoreCase);

    readonly IPlatform _p;
    readonly bool _test;
    readonly Func<bool> _enabled;
    readonly Func<string?> _shownKind;
    readonly Action<VolumeState> _show;
    readonly Action<string> _hide, _log;
    readonly Action _note;
    readonly SortedDictionary<string, int> _otherSizes = new(StringComparer.Ordinal);
    string _lastSkip = "";
    int _turn;
    bool _stopped;

    /// <param name="shownKind">What the pop-up shows now ("volume", "brightness"), null while it is hidden.</param>
    /// <param name="note">The note changed: the feature says its health line again.</param>
    public BrightWatch(IPlatform platform, bool test, Func<bool> enabled, Func<string?> shownKind, Action<VolumeState> show, Action<string> hide, Action note, Action<string>? log = null)
    {
        _p = platform; _test = test; _enabled = enabled; _shownKind = shownKind; _show = show; _hide = hide; _note = note; _log = log ?? (_ => { });
    }

    public bool Watching { get; private set; }
    public string Reason { get; private set; } = "the watch has not started yet";
    public string? Failed { get; private set; }
    public double? Level { get; private set; }
    public int Sessions { get; private set; }
    public string? Last { get; private set; }
    public int Others { get; private set; }

    /// <summary>The brightness half of the feature's health line.</summary>
    public string Note =>
        Failed != null ? $"Brightness keys: Windows’ own pop-up, because {Failed}"
        : !Watching ? $"Brightness keys: Windows’ own pop-up, because {Reason}"
        : _test ? "Brightness keys: watched; in --test Windows’ pop-up is never moved (dry run)"
        : "Brightness keys: Windows’ pop-up is moved off screen as it appears and Mantle’s shows instead";

    /// <summary>A PC whose screen has no brightness Windows can report: say THAT, not Windows' own error text.</summary>
    public static string? Plain(string? reason) =>
        string.IsNullOrEmpty(reason) ? null : NotSupported.IsMatch(reason) ? NoControl : reason;

    /// <summary>Starts or stops the sidecar's watch. Off puts every window it parked back where Windows had it.</summary>
    public async Task SetAsync(bool on)
    {
        if (_stopped) return;
        int turn = ++_turn;
        var r = await Send(on, on ? 8000 : 2000);
        if (_stopped || turn != _turn) return;   // a newer switch owns the state
        if (!r.Ok)
        {
            Watching = false;
            var e = string.IsNullOrEmpty(r.Error) ? "no reason given" : r.Error!;
            Reason = Unknown.IsMatch(e) ? "this sidecar exe predates osd.bright (run npm run build:sidecar)" : $"the watch could not start ({e})";
        }
        else
        {
            Watching = Bool(r.Result, "watching");
            Reason = Plain(Str(r.Result, "reason")) ?? (on ? "the watch did not say why it is off" : "switched off");
            Failed = Str(r.Result, "disabled");
            if (Num(r.Result, "restored") is double n && n > 0) _log($"brightness: put {(int)n} Windows pop-up window(s) back on screen");
        }
        _log("brightness keys: " + (!on ? "watch off, Windows' own pop-up is back"
            : Watching ? _test ? "watching Windows' pop-up (--test: a dry run, never moved)" : "Windows' pop-up is moved off screen as it shows, and Mantle's shows instead"
            : $"Windows' own pop-up ({Reason})"));
        _note();
    }

    /// <summary>The sidecar's event {ev:'osd', kind:'brightness'}.</summary>
    public async Task OnEventAsync(JsonElement ev)
    {
        if (_stopped || Str(ev, "kind") != "brightness") return;
        string flyout = Str(ev, "flyout") ?? "";
        switch (Str(ev, "phase"))
        {
            // parked at its show, then no brightness change followed: airplane mode, the microphone... It is already back.
            case "other":
                Others++;
                string size = Num(ev, "w") is double w && Num(ev, "h") is double h && w > 0 && h > 0 ? $"{Plain(w)}x{Plain(h)}" : "size unknown";
                _otherSizes[size] = _otherSizes.GetValueOrDefault(size) + 1;
                _log($"brightness pop-up host: another Windows pop-up ({size}) showed with no brightness change; put back where Windows had it");
                return;
            // one line per burst with what was measured; it never shows or hides anything
            case "end":
                Sessions++;
                Last = Str(ev, "summary") ?? flyout;
                if (flyout != "none") _log("brightness pop-up: " + Last);
                return;
        }
        if (Num(ev, "level") is double l) Level = Math.Clamp(l, 0, 100);
        if (flyout == "failed")
        {
            Failed = Str(ev, "reason") ?? "Windows’ pop-up could not be moved off screen";
            if (_shownKind() == "brightness") _hide("Windows' brightness pop-up could not be hidden");
            Skip($"brightness: {Failed}; Mantle shows nothing (never two pop-ups)");
            _note();
            return;
        }
        if (flyout is not ("hidden" or "dry")) return;
        if (Failed != null) { Failed = null; _note(); }
        if (flyout == "dry") _log($"dry run (--test): Windows' brightness pop-up would have been moved off screen{(Bool(ev, "simulated") ? " (simulated)" : "")}; Mantle's shows {(Level is double d ? Plain(d) : "no level")}");
        if (!_enabled()) return;
        var state = Num(ev, "level") != null ? new VolumeState(true, Level, false, null)
            : new VolumeState(false, null, false, "Windows reported a brightness change without a level");
        var q = await _p.CallAsync("osd.qs", new JsonObject(), TimeSpan.FromMilliseconds(150));
        if (_stopped || !_enabled()) return;
        if (q.Ok && Bool(q.Result, "qsOpen")) { Skip("brightness: the quick-settings panel is open and shows the level"); return; }
        _lastSkip = "";
        _show(state);
    }

    /// <summary>
    /// The feature stops: the watch goes off and the parked windows come back. The task is what the stop waits for;
    /// if the sidecar does not answer, it puts them back itself at its exit or its next start.
    /// </summary>
    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        Watching = false;
        if (_p.Status.State != PlatformState.Ok) return;   // no sidecar: it put them back when it went
        var r = await Send(false, 2000);
        _log("stop: brightness watch off" + (r.Ok ? $", {(int)(Num(r.Result, "restored") ?? 0)} window(s) put back"
            : $" FAILED ({r.Error}); the sidecar puts them back at its exit or next start"));
    }

    public JsonObject StateJson()
    {
        var sizes = new JsonObject();
        foreach (var (k, n) in _otherSizes) sizes[k] = n;
        return new JsonObject {
            ["watching"] = Watching, ["reason"] = Reason, ["failed"] = Failed, ["level"] = Level,
            ["sessions"] = Sessions, ["last"] = Last, ["others"] = Others, ["otherSizes"] = sizes,
        };
    }

    async Task<PlatformReply> Send(bool on, int ms)
    {
        try { return await _p.CallAsync("osd.bright", new JsonObject { ["op"] = "watch", ["on"] = on }, TimeSpan.FromMilliseconds(ms)); }
        catch (Exception e) { return PlatformReply.Fail(PlatformOutcome.Failed, PlatformWords.Why(e)); }
    }

    void Skip(string why)
    {
        if (why != _lastSkip) _log("no pop-up: " + why);   // once per reason, not once per step of a burst
        _lastSkip = why;
    }

    static double? Num(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
    static bool Bool(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static string? Str(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    static string Plain(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}
