using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Mantle.Core.Features.Project;

/// <summary>One of the four choices, in Windows' own order.</summary>
public sealed record ProjectMode(string Id, string Label, string Short, string Help);

/// <summary>A change that is waiting for an answer in the sidecar (its own keep-or-put-back timer).</summary>
public sealed record ProjectPending(string Token, string Kind, double RevertsInMs);

/// <summary>What <c>sysdisplay.project</c> answered: the layout now, what Windows would take, how many displays.</summary>
public sealed record ProjectRead(string? Current, string? Reason, IReadOnlyList<string>? Available,
    IReadOnlyDictionary<string, string> Unavailable, int? Connected, string? ConnectedWhy, ProjectPending? Pending)
{
    static string? Str(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Num(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    /// <summary>The reply as a value, or null when it is not one (never a guess).</summary>
    public static ProjectRead? Of(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        List<string>? av = null;
        if (e.TryGetProperty("available", out var a) && a.ValueKind == JsonValueKind.Array) {
            av = new List<string>();
            foreach (var x in a.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) av.Add(x.GetString()!);
        }
        var un = new Dictionary<string, string>(StringComparer.Ordinal);
        if (e.TryGetProperty("unavailable", out var u) && u.ValueKind == JsonValueKind.Object)
            foreach (var p in u.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) un[p.Name] = p.Value.GetString()!;
        ProjectPending? pend = null;
        if (e.TryGetProperty("pending", out var q) && q.ValueKind == JsonValueKind.Object && Str(q, "token") is { Length: > 0 } tok)
            pend = new ProjectPending(tok, Str(q, "kind") ?? "", Num(q, "revertsInMs") ?? 0);
        return new ProjectRead(Str(e, "current"), Str(e, "reason"), av, un, Num(e, "connected") is double n ? (int)n : null, Str(e, "connectedWhy"), pend);
    }
}

/// <summary>A change on trial. <c>EndsAt</c> is on the feature's clock, only for the count: the sidecar owns the way back.</summary>
public sealed record ProjectConfirm(string Token, string To, string? From, double EndsAt, bool Dry);

/// <summary>All the pop-up draws from. Phase: closed, choose, applying, confirm, done.</summary>
public sealed record ProjectState(bool On, ProjectRead? Read, string? ReadError, string Phase, string? Sel,
    ProjectConfirm? Confirm, string? Note, bool NoteWarn)
{
    public static readonly ProjectState Start = new(true, null, null, "closed", null, null, null, false);
}

public sealed record ProjectRow(string Id, string Label, string Help, bool Disabled, string? Why, bool Current, bool Sel);
public sealed record ProjectView(string Phase, string Title, IReadOnlyList<ProjectRow> Rows, string? Note, bool NoteWarn, int? Left, string? Text);
public sealed record ProjectTile(string Sub, string Tip, bool Windows);
public readonly record struct ProjectRect(double X, double Y, double W, double H);

/// <summary>
/// The words and rules of the Win+P pop-up (lib/features/_project-core.js), pure: which choices can be picked, what the
/// keys do, every line of text, the quick settings tile and where the window goes.
/// </summary>
public static class ProjectCore
{
    public const int KeepMs = 15000;
    public const double CardW = 340, Pad = 16, Edge = 12, Gap = 8, WindowW = CardW + 2 * Pad, WindowH = 420;
    public const string OneDisplay = "Only one display is connected. Connect another display to duplicate or extend.";
    public const string OneDisplayShort = "Only one display is connected";
    public const string Cast = "Connect to a wireless display";
    public const string CastTip = "Opens Windows' own Cast panel (Win+K)";
    public const string Revert = "Revert", Keep = "Keep changes";

    public static readonly IReadOnlyList<ProjectMode> Modes = new ProjectMode[] {
        new("internal", "PC screen only", "PC screen only", "Show everything on this screen only"),
        new("clone", "Duplicate", "Duplicate", "Show the same thing on both screens"),
        new("extend", "Extend", "Extend", "Use both screens as one wide desktop"),
        new("external", "Second screen only", "Second screen", "Show everything on the second screen only"),
    };

    public static ProjectMode? Mode(string? id)
    {
        foreach (var m in Modes) if (m.Id == id) return m;
        return null;
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    static bool In(IReadOnlyList<string> xs, string id) { foreach (var x in xs) if (x == id) return true; return false; }

    /// <summary>True when only one display is known to be connected; false while nothing is known.</summary>
    public static bool Single(ProjectRead? rd)
    {
        if (rd == null) return false;
        if (rd.Connected is int n) return n <= 1;
        return rd.Available != null && !In(rd.Available, "clone") && !In(rd.Available, "extend");
    }

    /// <summary>Why a choice cannot be picked, or null when it can.</summary>
    public static string? WhyNot(ProjectRead? rd, string id)
    {
        if (rd == null || id == rd.Current) return null;
        if (Single(rd) && id != "internal") return OneDisplayShort;
        if (rd.Available != null && !In(rd.Available, id))
            return rd.Unavailable.TryGetValue(id, out var w) && w.Length > 0 ? Cap(w) : "Windows would not take this layout now";
        return null;
    }

    public static string StartSel(ProjectRead? rd)
    {
        if (Mode(rd?.Current) is { } c) return c.Id;
        foreach (var m in Modes) if (WhyNot(rd, m.Id) == null) return m.Id;
        return "internal";
    }

    /// <summary>The next choice that can be picked, going round. Nothing to move to: where it is.</summary>
    public static string Next(ProjectRead? rd, string? sel, int step)
    {
        int at = -1;
        for (int i = 0; i < Modes.Count; i++) if (Modes[i].Id == sel) at = i;
        if (at < 0) return StartSel(rd);
        int by = step < 0 ? -1 : 1;
        for (int n = 1; n <= Modes.Count; n++) {
            var m = Modes[((at + by * n) % Modes.Count + Modes.Count) % Modes.Count];
            if (WhyNot(rd, m.Id) == null) return m.Id;
        }
        return sel!;
    }

    /// <summary>The first (or last) choice that can be picked: Home and End.</summary>
    public static string End(ProjectRead? rd, bool last)
    {
        for (int i = 0; i < Modes.Count; i++) {
            var m = Modes[last ? Modes.Count - 1 - i : i];
            if (WhyNot(rd, m.Id) == null) return m.Id;
        }
        return StartSel(rd);
    }

    /// <summary>A layout's name inside a sentence.</summary>
    public static string LabelOf(string? id) => Mode(id)?.Label ?? "the old layout";

    public static int Left(double endsAt, double nowMs) => (int)Math.Max(0, Math.Ceiling((endsAt - nowMs) / 1000));

    public static ProjectView View(ProjectState st, double nowMs)
    {
        var rows = new List<ProjectRow>(4);
        foreach (var m in Modes) {
            string? why = WhyNot(st.Read, m.Id);
            rows.Add(new ProjectRow(m.Id, m.Label, m.Help, why != null, why, st.Read?.Current == m.Id, st.Sel == m.Id));
        }
        if (st.Phase == "confirm" && st.Confirm is { } c) {
            int left = Left(c.EndsAt, nowMs);
            return new ProjectView("confirm", "Keep these display settings?", rows, st.Note, st.NoteWarn, left, c.Dry
                ? $"Test run: nothing on this PC changed. In a real run, {LabelOf(c.From)} comes back in {left} s unless you keep it."
                : $"Switching back to {LabelOf(c.From)} in {left} s");
        }
        string? note = st.Note;
        bool warn = st.NoteWarn;
        if (note == null) {
            warn = false;
            if (st.Read == null) {
                warn = st.ReadError != null;
                note = warn ? "Mantle could not read your displays just now: " + st.ReadError : "Reading your displays…";
            }
            else if (Single(st.Read)) note = OneDisplay;
            else if (st.Read.Current == "custom") note = "Your displays use a custom layout. Pick one of these to switch to it.";
        }
        return new ProjectView(st.Phase, st.Phase == "applying" ? "Switching…" : "Project", rows, note, warn, null, null);
    }

    /// <summary>The quick settings tile: never lit (it opens a choice, it is no switch) and never dead.</summary>
    public static ProjectTile Tile(bool on, ProjectRead? rd, string? readError)
    {
        if (!on) return new("Windows’ panel", "Project: Mantle’s pop-up is switched off in the tray, so this opens Windows’ own (Win+P)", true);
        if (rd == null) return readError != null
            ? new("Unknown", $"Project: your displays could not be read ({readError}). Click to choose anyway", false)
            : new("Choose…", "Choose how your screens are used (Win+P)", false);
        var m = Mode(rd.Current);
        string sub = m?.Short ?? (rd.Current == "custom" ? "Custom layout" : "Choose…");
        return Single(rd) ? new(sub, OneDisplay + "\nClick to see the choices (Win+P)", false)
            : new(sub, $"Now: {m?.Label ?? "a custom layout"}. Click to choose how your screens are used (Win+P)", false);
    }

    /// <summary>
    /// Where the window goes, in the display's own units: 12 in from the work area's right edge, 8 under a bar that is at
    /// the top (its bottom within 80 of the work area's top), else 8 under the work area's top. Never outside the work area.
    /// </summary>
    public static ProjectRect Place(ProjectRect work, double? barBottom, double cardH = WindowH - 2 * Pad)
    {
        double top = barBottom is double b && b <= work.Y + 80 ? Math.Max(work.Y, b) : work.Y;
        double y = Math.Min(top + Gap, work.Y + work.H - cardH - Gap);
        return new ProjectRect(Math.Max(work.X, work.X + work.W - Edge - CardW), Math.Max(work.Y, y), CardW, cardH);
    }

    static readonly System.Text.RegularExpressions.Regex Plumbing =
        new(@"sidecar|ipc|timed? ?out|undefined|\bnull\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex Code = new(@"\bE[A-Z]{3,}\b");

    /// <summary>A failure in plain words: its first line, and never the plumbing's own words or a code.</summary>
    public static string PlainError(string? error, string otherwise = "Windows gave no reason")
    {
        string s = (error ?? "").Trim();
        int nl = s.IndexOfAny(new[] { '\r', '\n' });
        if (nl >= 0) s = s[..nl].Trim();
        if (s.Length == 0) return otherwise;
        return Plumbing.IsMatch(s) || Code.IsMatch(s) ? "Mantle's helper did not answer. Try again in a moment" : s;
    }
}
