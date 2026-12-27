using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Features.QuickSettings;

namespace Mantle.Core.Features.PowerMode;

/// One segment of the power mode switch: what the panel draws for it.
public sealed record PowerModeSeg(string Mode, string Label, bool On, bool Pending, bool Disabled, string Title);

/// One power plan of the plan list.
public sealed record PowerPlanRow(string Guid, string Name, bool Balanced, bool On, bool Pending, string Title);

/// The plan half's own state (powermode.js view()'s ui): the plan click in flight, its last refusal, the list opened by hand.
public sealed record PowerPlanUi(string? Plan = null, string? Err = null, bool Open = false);

/// What the quick-settings panel draws for the power mode row (ui/bar/powermode.js view()). Dead: the switch is muted
/// (unavailable, off Balanced with no plan to pick, or locked). PickPlan: off Balanced the plans ARE the control.
public sealed record PowerModeRowView(bool Dead, string Sub, string? Reason, string? Detail, string? Note, IReadOnlyList<PowerModeSeg> Segs, string Aria)
{
    public string Head { get; init; } = "Power mode";
    public bool PickPlan { get; init; }
    public IReadOnlyList<PowerPlanRow> Plans { get; init; } = System.Array.Empty<PowerPlanRow>();
    public bool PlansOpen { get; init; }
    /// The small button under the switch that opens the plan list ("Plan: Balanced"); null: there is none.
    public string? PlanToggle { get; init; }
    public string? Hint { get; init; }
    public string? PlanNote { get; init; }

    /// The line under the switch (powermode.js paint: the hint off Balanced, else the reason of a dead switch).
    public string Why => Hint ?? (Dead && !string.IsNullOrEmpty(Reason) ? PowerModeView.Sentence(Reason) : "");
}

/// <summary>Pure port of ui/bar/powermode.js view(state, pending, err): no UI, no I/O, unit-tested.</summary>
public static class PowerModeView
{
    public static readonly (string Mode, string Label, string Full)[] Modes =
        { ("efficiency", "Efficiency", "Best power efficiency"), ("balanced", "Balanced", "Balanced"), ("performance", "Performance", "Best performance") };

    static readonly Regex Jargon = new(@"sidecar|\bIPC\b|renderer|hwnd|dryRun|undefined|\bnull\b|\bNaN\b|\[object|HRESULT|0x[0-9a-f]{4,}|Win32|\berror \d|exception|powermode\.\w+|window\.mantle|preload|\.js\b|answered with nothing|timed? ?out|within \d+ ?ms", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Errno = new(@"\bE[A-Z]{3,}\b|^Error\b", RegexOptions.CultureInvariant);
    static readonly Regex TechBracket = new(@"\s*\([^()]*\b(?:error|HRESULT|0x[0-9a-f]+)\b[^()]*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public const string PlainFail = "Mantle could not reach Windows. Try again in a moment";

    public static string FullName(string? mode)
    {
        foreach (var (m, _, f) in Modes) if (m == mode) return f;
        if (mode == "better") return "Better performance (a Windows 10 setting)";
        return string.IsNullOrEmpty(mode) ? "unknown" : "an unrecognised mode";
    }

    public static string Sentence(string? s)
    {
        s ??= "";
        return s.Length > 0 && ".!?…".IndexOf(s[^1]) >= 0 ? s : s + ".";
    }

    /// powermode.js plain(): plain words on screen; the passive test sidecar's refusal is "this is a test run".
    public static string Plain(string? reason)
    {
        var s = (reason ?? "").Trim();
        if (s.Length == 0) return "";
        if (s.StartsWith("refused: sidecar is passive", System.StringComparison.Ordinal)) return "this is a test run, so Windows was not changed";
        s = TechBracket.Replace(s, "");
        return Jargon.IsMatch(s) || Errno.IsMatch(s) ? PlainFail : s;
    }

    /// <param name="s">powermode.get's state (null: not read yet).</param>
    /// <param name="pending">the mode a click asked for, while the set is in flight.</param>
    /// <param name="err">the last refusal's reason (a set that did not take).</param>
    /// <param name="ui">the plan half's state (null: nothing clicked, the list not opened).</param>
    public static PowerModeRowView View(JsonObject? s, string? pending, string? err, PowerPlanUi? ui = null)
    {
        ui ??= new PowerPlanUi();
        bool ok = s != null && !QsParts.IsFalse(s["ok"]);
        bool live = ok && !QsParts.IsFalse(s!["available"]);
        // on Balanced but Windows will not take a mode now (Energy saver pins Best power efficiency)
        bool locked = live && QsParts.IsFalse(s!["settable"]);
        string? shown = pending ?? (ok ? QsParts.Str(s!["mode"]) : null);
        string? source = ok ? QsParts.Str(s!["source"]) : null;
        bool saver = ok && QsParts.IsTrue(s!["saver"]);
        string sub; string? reason = null, detail = null;
        if (s == null) sub = "Reading…";
        else if (!ok) {
            sub = "Unavailable";
            reason = NullIfEmpty(Plain(QsParts.Str(s["reason"]))) ?? "Windows did not say which power mode is in use";
        } else if (!live) {
            sub = "Needs the Balanced plan";
            reason = "Power modes work only on the Balanced power plan";
            detail = NullIfEmpty(Plain(QsParts.Str(s["reason"])));
        } else {
            // the choice is made PER POWER SOURCE (Settings: "Power mode when plugged in" / "... on battery")
            sub = source == "battery" ? "When on battery" : source == "ac" ? "When plugged in" : "Power source unknown";
            if (locked && saver) {
                reason = source == "battery" && QsParts.Num(s["saverAt"]) is double at && at >= 100
                    ? "Locked: Energy saver is on whenever this PC is unplugged"
                    : "Locked while Energy saver is on";
                detail = NullIfEmpty(Plain(QsParts.Str(s["reason"])));
            } else if (locked) {
                reason = NullIfEmpty(Plain(QsParts.Str(s["reason"]))) ?? "Windows will not take a power mode change right now";
            } else if (saver) sub += " · Energy saver on";
        }
        string? inForceMode = ok ? QsParts.Str(s!["inForce"]) : null;
        string inForce = ok && !locked && !string.IsNullOrEmpty(inForceMode) && inForceMode != QsParts.Str(s!["mode"])
            ? "; Windows reports " + FullName(inForceMode) + " in effect right now" : "";
        string srcWords = ok && source == "battery" ? " on battery" : ok && source == "ac" ? " when plugged in" : "";
        var segs = new List<PowerModeSeg>();
        foreach (var (m, label, full) in Modes) {
            bool on = shown == m;
            segs.Add(new PowerModeSeg(m, label, on, pending == m, !live || locked,
                live && !locked ? full + (on ? " (current" + srcWords + inForce + ")" : " — use" + srcWords) : full + " — " + Sentence(reason)));
        }
        string? mode = ok ? QsParts.Str(s!["mode"]) : null;
        bool other = ok && live && pending == null && System.Array.TrueForAll(Modes, x => x.Mode != mode);
        string? note = err != null ? Sentence("Power mode did not change: " + (NullIfEmpty(Plain(err)) ?? "Windows gave no reason"))
            : other ? Sentence("Windows reports " + FullName(mode) + "; pick one to replace it") : null;
        string aria = locked ? "Power mode: " + FullName(shown) + ", locked: " + reason
            : live ? "Power mode" + srcWords + ": " + FullName(shown) : "Power mode unavailable: " + reason;

        // the plans: off Balanced Windows applies no mode, so the installed plans are the control; on Balanced they sit
        // behind the small toggle. A sidecar without `plans` keeps the muted switch with its reason.
        var plans = new List<PowerPlanRow>();
        string? activeGuid = null, activeName = null;
        if (ok && s!["plans"] is JsonArray raw) {
            foreach (var n in raw) if (n is JsonObject p && QsParts.IsTrue(p["active"])) { activeGuid = QsParts.Str(p["guid"]); activeName = NullIfEmpty(QsParts.Str(p["name"])); }
            foreach (var n in raw) {
                if (n is not JsonObject p || QsParts.Str(p["guid"]) is not { Length: > 0 } guid) continue;
                string name = NullIfEmpty(QsParts.Str(p["name"])) ?? "Unnamed plan";
                bool bal = QsParts.IsTrue(p["balanced"]);
                plans.Add(new PowerPlanRow(guid, name, bal, (ui.Plan ?? activeGuid) == guid, ui.Plan == guid,
                    name + (QsParts.IsTrue(p["active"]) ? " (current)" : " — switch to this plan") + (bal ? ". Power modes work on this plan" : "")));
            }
        }
        string? planNote = ui.Err != null ? Sentence("Power plan did not change: " + (NullIfEmpty(Plain(ui.Err)) ?? "Windows gave no reason")) : null;
        if (ok && !live && plans.Count > 0) {
            string now = activeGuid != null ? activeName ?? "Unnamed plan" : "Unknown plan";
            return new PowerModeRowView(false, now, reason, null, null, segs, "Power plan: " + now) {
                Head = "Power plan", PickPlan = true, Plans = plans, PlansOpen = true, PlanNote = planNote,
                Hint = "Choose Balanced to use the power modes (Efficiency, Balanced, Performance).",
            };
        }
        bool many = live && plans.Count > 1;
        return new PowerModeRowView(!live || locked, sub, reason, detail, note, segs, aria) {
            Plans = plans, PlansOpen = many && ui.Open, PlanNote = planNote,
            PlanToggle = many ? (ui.Open ? "Hide power plans" : "Plan: " + (activeName ?? "Balanced")) : null,
        };
    }

    /// Where a key moves inside the row's radio groups (powermode.js keydown): the arrows one along and no further than
    /// the ends, Home and End to them; -1: the key is not the group's. <paramref name="key"/> is the WinUI key's name.
    public static int KeyTarget(string key, int at, int count) => count <= 0 ? -1 : key switch {
        "Right" or "Down" => System.Math.Min(count - 1, at + 1),
        "Left" or "Up" => System.Math.Max(0, at - 1),
        "Home" => 0,
        "End" => count - 1,
        _ => -1,
    };

    static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
