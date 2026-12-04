// GlassHealth.cs - the "window glass" ShellState piece (r19 item 5, lane state-pieces-app).
using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.State;

namespace Mantle.App.Shell.Glass;

/// <summary>
/// One answer for the bar and the launcher together, as Electron's main.js applyGlass gave one: healthy
/// (<see cref="StatePieces.GlassApplied"/>) only when every one of them that has been shown lies on the frosted still;
/// else "none" with the first one's own reason (the flat fallback's words). Both now wear the levitated look
/// (<see cref="Mantle.App.Shell.Levitate.LevitatePanel"/>: the bar's three islands and the launcher's one), so their panels
/// tell this class each state they reach. A panel counts from its first state on: the launcher has none until it is first
/// opened, so before that the answer is the bar's alone (a strict "both" would put a false row back on every start, the
/// bug this fixes), and one line says when it joins. Only a changed answer is reported. Any thread (a lock); the report
/// itself is posted to the host thread by the App.
/// </summary>
internal static class GlassHealth
{
    static readonly string[] Bar = { "bar left island", "bar dock island", "bar right island" };
    const string Launcher = "launcher";
    const string Ok = "the bar and the launcher lie on the frosted still";
    const string OkBarOnly = "the bar lies on the frosted still (the launcher counts once it has been opened)";

    static readonly object Gate = new();
    static readonly Dictionary<string, string> States = new();
    static (bool Ok, string Why)? _said;
    static Action<string, bool, string>? _report;

    /// The App's road to the hub (posted to the host thread); the answer so far, if any, is said at once.
    public static void Wire(Action<string, bool, string> report)
    {
        (bool Ok, string Why)? now;
        lock (Gate) { _report = report; now = _said; }
        if (now is { } n) report(StatePieces.WindowGlass, n.Ok, n.Why);
    }

    /// A levitated panel reached <paramref name="state"/> ("frost soft" | "frost light" | "fallback: why"). Panels other than
    /// the bar's islands and the launcher are not part of this piece.
    public static void Saw(string name, string state)
    {
        bool launcher = name == Launcher;
        if (!launcher && Array.IndexOf(Bar, name) < 0) return;
        bool joined;
        (bool Ok, string Why) answer;
        Action<string, bool, string>? report = null;
        lock (Gate) {
            joined = launcher && !States.ContainsKey(Launcher);
            States[name] = state;
            answer = Answer();
            if (_said != answer) { _said = answer; report = _report; }
        }
        if (joined) Host.Log.Line("glass health: the launcher has been shown, so window glass now answers for the bar and the launcher");
        report?.Invoke(StatePieces.WindowGlass, answer.Ok, answer.Why);
    }

    /// Under the lock.
    static (bool Ok, string Why) Answer()
    {
        foreach (var n in Bar.Append(Launcher)) {
            if (!States.TryGetValue(n, out var st) || st.StartsWith("frost", StringComparison.Ordinal)) continue;
            string what = n == Launcher ? "the launcher" : "the " + n;
            return (false, st.StartsWith("fallback: ", StringComparison.Ordinal) ? $"{what} shows a flat colour: {st["fallback: ".Length..]}" : $"{what}: {st}");
        }
        return (true, States.ContainsKey(Launcher) ? Ok : OkBarOnly);
    }
}
