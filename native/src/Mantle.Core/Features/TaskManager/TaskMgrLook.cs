using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Mantle.Core.Features.TaskManager;

/// <summary>One row as the window draws it: a COPY made on the host thread from the row, its outcome and its memory.</summary>
public sealed record TaskRowView(string Key, string Identity, string Name, string Sub, long Mem, string MemText, string Label,
    string Outcome, TaskMgrLook.Tone Tone, bool Buttons, bool Protected, string? Path, IReadOnlyList<int> Pids);

/// <summary>The memory reading in the header: "11.2 of 16 GB in use", the meter's fill (0..1), warn from 85 %.</summary>
public sealed record TaskMemView(string Words, double Fill, bool Warn);

/// <summary>What the window shows after a sample: the rows (biggest first), the memory reading, or the sampler's error.</summary>
public sealed record TaskModelView(bool Ok, string? Error, TaskMemView? Mem, IReadOnlyList<TaskRowView> Rows);

/// <summary>
/// Round 3c, App half: what Mantle's task manager says, PURE, from the Product Designer's native spec
/// apps-r3/native/TASK-MANAGER.md (proto/designs b1854f3): the labels, the memory reading, the rows' sub line, their
/// outcome line (always ON THE ROW), the force confirm, find, and the model the window draws. FUNCTION from Electron master
/// 6f5735bb lib/features/taskmgr.js (the 4 s "Closed" row, find on name and PID); the words are the spec's ("spec over
/// Electron", listed in docs/lanes/r3c-taskmgr.md).
/// </summary>
public static class TaskMgrLook
{
    public enum Tone { Quiet, Ok, Warn }

    public const string WindowTitle = "Mantle Task Manager", Title = "Task Manager", FindPlaceholder = "Find an app or PID";
    public const string AppHead = "App", MemoryHead = "Memory", Close = "Close", Force = "Force", ForceClose = "Force close", Cancel = "Cancel";
    public const string Closing = "Closing…", StillRunning = "Still running · it may be asking to save";
    public const string OpenWindows = "Open Windows Task Manager";
    public const string ListFailed = "Mantle couldn't read the running apps", TryAgain = "Try again", Clear = "Clear";
    public const string Minimise = "Minimise", CloseWindow = "Close";

    /// The "Closed · freed …" row stays this long, then leaves the list (no slide; the list re-sorts).
    public const double ClosedShowMs = 4000;
    /// The memory reading and its meter turn LvBarWarn from this share in use.
    public const double WarnShare = 0.85;
    /// Placeholder rows while the first sample is late (over 300 ms).
    public const int Placeholders = 8, LoadingMs = 300;

    const double GiB = 1024.0 * 1024 * 1024;

    /// <summary>"Refused · <reason>", or "Refused" alone when there is no reason (the empty-reason rule).</summary>
    public static string Refused(string? reason) => string.IsNullOrWhiteSpace(reason) ? "Refused" : "Refused · " + reason.Trim();

    public static string Closed(long freed) => "Closed · freed " + TaskMgrCore.MbText(freed);

    /// The force confirm's line 3 (the spec's words; Electron asked "Do you want to force close <name>?").
    public static string ForceLine(string name) => $"Force close {name}? Anything unsaved in it is lost.";

    public static string NoMatch(string q) => $"No app matches “{q.Trim()}”";

    /// <summary>"11.2 of 16 GB in use" (one decimal, a whole number without ".0"); null when the sidecar gave no total.</summary>
    public static TaskMemView? Memory(long used, long total)
    {
        if (total <= 0 || used < 0) return null;
        double share = Math.Clamp((double)used / total, 0, 1);
        return new TaskMemView($"{Gb(used)} of {Gb(total)} GB in use", share, share >= WarnShare);
    }

    static string Gb(long bytes)
    {
        double g = Math.Round(bytes / GiB, 1, MidpointRounding.AwayFromZero);
        return g.ToString(g == Math.Floor(g) ? "0" : "0.0", CultureInfo.InvariantCulture);
    }

    /// <summary>taskmgr.snapshot's "mem" {total, used} (sidecar/TaskMgr.cs:272), or null.</summary>
    public static TaskMemView? MemoryOf(JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object || !snapshot.TryGetProperty("mem", out var m) || m.ValueKind != JsonValueKind.Object) return null;
        static long L(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : -1;
        return Memory(L(m, "used"), L(m, "total"));
    }

    /// <summary>The row's second line: "12 processes", else the exe's file name. The snapshot carries no publisher, so the
    /// spec's "or the publisher" reads the file name (a gap named in the lane doc).</summary>
    public static string Sub(TaskGroup g) => g.Count > 1 ? $"{g.Count} processes" : g.File;

    /// The row's UIA name: "<name>, <memory>".
    public static string Label(TaskGroup g) => $"{g.Name}, {TaskMgrCore.MbText(g.Mem)}";

    /// <summary>The row's outcome line, its ink, and whether Close and Force show (the spec's "Row outcomes"). A protected
    /// row has no buttons and says why; Trim's states read as nothing (Trim is not in the v1 window).</summary>
    public static (string Words, Tone Tone, bool Buttons) Outcome(TaskGroup g, TaskRowState? s)
    {
        if (g.Protected != null) return (g.Protected, Tone.Quiet, false);
        return s?.State switch
        {
            "closing" => (Closing, Tone.Quiet, false),
            "closed" => (Closed(s.Freed), Tone.Ok, false),
            "still-running" => (StillRunning, Tone.Warn, true),
            "failed" => (Refused(s.Why), Tone.Warn, true),
            "dry" => (s.Why ?? "Dry run", Tone.Quiet, true),
            _ => ("", Tone.Quiet, true),
        };
    }

    /// <summary>Find: case-insensitive on the app's name and its exe's file name, or exactly one of its PIDs. Empty matches all.</summary>
    public static bool Matches(TaskGroup g, string? q)
    {
        string t = (q ?? "").Trim();
        if (t.Length == 0) return true;
        if (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && g.Procs.Any(p => p.Pid == pid)) return true;
        return g.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || g.File.Contains(t, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The rows the window draws: every row of <paramref name="built"/>, plus a row closed less than 4 s ago whose processes
    /// are gone (<paramref name="kept"/>: its last row), all biggest first; a row past its 4 s is left out. The order is
    /// memory only, so nothing animates its place.
    /// </summary>
    public static IReadOnlyList<TaskRowView> Rows(TaskGroups built, Func<string, TaskRowState?> stateOf, IReadOnlyDictionary<string, TaskGroup> kept, double nowMs)
    {
        var all = new List<TaskGroup>(built.Groups);
        foreach (var (key, g) in kept) if (!built.ByKey.ContainsKey(key)) all.Add(g);
        var rows = new List<TaskRowView>();
        foreach (var g in all.OrderByDescending(x => x.Mem).ThenBy(x => x.Name, StringComparer.Ordinal))
        {
            var s = stateOf(g.Key);
            if (s?.State == "closed" && nowMs - s.At >= ClosedShowMs) continue;
            if (!built.ByKey.ContainsKey(g.Key) && s?.State != "closed") continue;   // a kept row is only ever a closed one
            var (words, tone, buttons) = Outcome(g, s);
            rows.Add(new TaskRowView(g.Key, g.Identity, g.Name, Sub(g), g.Mem, TaskMgrCore.MbText(g.Mem), Label(g), words, tone, buttons,
                g.Protected != null, g.Path, g.Procs.Select(p => p.Pid).ToArray()));
        }
        return rows;
    }

    /// The foot follows the real sampling rate (the Product Designer's fix t_420e84): "Updates every 1.5 s" while the window is
    /// focused, "Updates every 3 s" behind; the numbers are TaskMgrFeature.FocusedMs / BehindMs, never a second copy.
    public static string UpdatesLine(bool focused) => "Updates every " + Secs(focused ? TaskMgrFeature.FocusedMs : TaskMgrFeature.BehindMs) + " s";

    static string Secs(int ms) => (ms / 1000.0).ToString("0.#", CultureInfo.InvariantCulture);

    /// A row's line 2 (the Product Designer's fix t_420e84: the 136 cell is too narrow for 5 of the 9 outcome lines): the
    /// outcome, when there is one, stands in place of the sub line, in its own ink; otherwise the sub line.
    public static (string Text, bool IsOutcome) SecondLine(string? sub, string? outcome) =>
        string.IsNullOrEmpty(outcome) ? (sub ?? "", false) : (outcome, true);
}
