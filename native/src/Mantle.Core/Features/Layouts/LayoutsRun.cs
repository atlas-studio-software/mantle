using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Features.Snap;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Layouts;

/// <summary>One window a restore moved, and where it stood before: what Undo puts back.</summary>
public sealed record LayoutUndoItem(string Hwnd, int Pid, string App, string State, LayoutRect Frame);

/// <summary>The outcome of a restore. Not Ok = nothing was done, and Reason says why.</summary>
public sealed record LayoutRestored(bool Ok, string Reason = "", string Name = "", bool DryRun = false,
    IReadOnlyList<LayoutUndoItem>? Undo = null, string Text = "", IReadOnlyList<string>? Lines = null, LayoutCounts? Counts = null);

/// <summary>The outcome of an undo. Not Ok = no window was touched, and Reason says why.</summary>
public sealed record LayoutUndone(bool Ok, string Reason = "", int Back = 0, string Text = "", IReadOnlyList<string>? Lines = null);

/// <summary>What the steps need from outside: the helper, the clock, starting a program.</summary>
public sealed record LayoutsRunDeps(
    Func<string, JsonObject, TimeSpan, ValueTask<PlatformReply>> Send,
    HostClock Clock,
    Func<string, bool> Exists,
    Func<string, IReadOnlyList<string>, ValueTask<(bool Ok, string? Reason)>> Start)
{
    public Action<string> Log { get; init; } = static _ => { };
    public Func<string, bool> IsFixture { get; init; } = static _ => false;
    /// True once the feature stopped (a game started, Mantle closing): no more waiting for windows.
    public Func<bool> Stopped { get; init; } = static () => false;
    public bool Test { get; init; }
    public bool DryRun { get; init; }
    public QuartzExe? Quartz { get; init; }
    public int WaitMs { get; init; } = 10000;
    public int SettleMs { get; init; } = 700;
    public int PollMs { get; init; } = 400;
}

/// <summary>
/// Putting a saved layout back, and taking that back (lib/features/_layouts-run.js):
/// read the windows, pair them with the saved entries, place each pair, start the programs of the entries left
/// over once each, place their windows when they show and have stood still, and say why for the rest.
/// A window that is not in the layout is never touched: only matched windows are ever sent to layouts.place.
/// Beyond Electron: every frame is checked with <see cref="SnapSafety"/> before and after, so no window ends with
/// its title bar off every live screen (an app may refuse the size it was given).
/// </summary>
public static class LayoutsRun
{
    static readonly TimeSpan ReadFor = TimeSpan.FromSeconds(6), PlaceFor = TimeSpan.FromSeconds(6), StartFor = TimeSpan.FromSeconds(8);

    static readonly Regex Refusal = new("administrator|runs above Mantle|not responding|did not answer|Mantle's own|Windows' shell|refused: sidecar is passive|UIPI",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Nameless = new("^(that |Windows |test run)", RegexOptions.CultureInvariant);

    public const string NoAnswer = "the sidecar did not answer", NoMonitors = "Windows reported no monitors, so there is nowhere to put the windows",
        NothingToUndo = "there is nothing to undo", OffScreen = "its title bar could not be kept on a screen";

    internal static async ValueTask<(LayoutScreen? Screen, string? Error)> ReadAsync(LayoutsRunDeps d)
    {
        PlatformReply r = await d.Send("layouts.windows", new JsonObject(), ReadFor).ConfigureAwait(true);
        if (!r.Ok) return (null, string.IsNullOrEmpty(r.Error) ? NoAnswer : r.Error);
        return (LayoutScreen.Read(r.Result), null);
    }

    public static async Task<LayoutRestored> RestoreAsync(SavedLayout layout, LayoutsRunDeps d)
    {
        (LayoutScreen? screen, string? error) = await ReadAsync(d).ConfigureAwait(true);
        if (screen == null) return new LayoutRestored(false, $"could not read the open windows ({OnTopCore.Plain(error)})");
        if (screen.Monitors.Count == 0) return new LayoutRestored(false, NoMonitors);
        return await new Run(layout, d, screen).GoAsync().ConfigureAwait(true);
    }

    sealed class Run
    {
        readonly SavedLayout _layout;
        readonly LayoutsRunDeps _d;
        readonly LayoutScreen _screen;
        readonly IReadOnlyList<LayoutEntry> _entries;
        readonly List<LayoutTarget?> _targets;
        readonly List<LayoutResult> _results;
        readonly HashSet<string> _known, _used = new(StringComparer.Ordinal);
        readonly List<LayoutUndoItem> _undo = new();
        IReadOnlyList<SnapScreen> _live;

        public Run(SavedLayout layout, LayoutsRunDeps d, LayoutScreen screen)
        {
            _layout = layout; _d = d; _screen = screen; _entries = layout.Entries;
            _targets = _entries.Select(e => LayoutsCore.TargetOf(e, screen.Monitors)).ToList();
            _results = _entries.Select(e => new LayoutResult(e.App)).ToList();
            _known = screen.Windows.Select(w => w.Hwnd).ToHashSet(StringComparer.Ordinal);
            _live = Screens(screen.Monitors);
        }

        public async Task<LayoutRestored> GoAsync()
        {
            IReadOnlyList<LayoutPair> pairs = LayoutsCore.Match(_entries, _screen.Windows, _targets, _d.Quartz);
            for (int i = 0; i < _entries.Count; i++) {
                if (_targets[i] == null) { Set(i, "failed", $"{_entries[i].App}: no monitor to put it on"); continue; }
                if (pairs[i].Window is { } w) await PlaceAsync(i, w, false).ConfigureAwait(true);
            }
            List<int> waiting = await StartMissingAsync().ConfigureAwait(true);
            if (waiting.Count > 0) await PlaceNewAsync(waiting).ConfigureAwait(true);
            bool dry = _d.DryRun || _d.Test;
            LayoutSummary sum = LayoutsCore.Summarize(_layout.Name, _results,
                dry && _results.Any(r => r.Kind?.StartsWith("would", StringComparison.Ordinal) == true));
            return new LayoutRestored(true, "", _layout.Name, dry, _d.DryRun ? [] : _undo, sum.Text, sum.Lines, sum.Counts);
        }

        void Set(int i, string kind, string? why = null) { _results[i].Kind = kind; _results[i].Why = why; }

        async Task PlaceAsync(int i, LayoutWindow w, bool opened)
        {
            LayoutTarget tg = _targets[i]!;
            LayoutResult res = _results[i];
            string app = _entries[i].App;
            _used.Add(w.Hwnd);
            bool dry = _d.DryRun || (_d.Test && !w.Ours);
            string was = w.State is "max" or "min" ? w.State : "normal";
            LayoutRect? wasFrame = was != "normal" && w.Normal != null ? w.Normal : w.Frame;
            PlatformReply r = await SendPlace(_d, w.Hwnd, w.Pid, OnScreen(tg.Frame, _live), tg.State, dry).ConfigureAwait(true);
            if (!r.Ok) {
                string why = string.IsNullOrEmpty(r.Error) ? "the sidecar gave no reason" : r.Error;
                string plain = OnTopCore.Plain(why);
                Set(i, Refusal.IsMatch(why) ? "refused" : "failed", Nameless.IsMatch(plain) ? $"{app}: {plain}" : plain);
                return;
            }
            JsonElement x = r.Result;
            if (LayoutJson.Is(x, "dryRun")) {
                Set(i, opened ? "wouldOpen" : "wouldPlace");
                if (LayoutJson.Text(x, "would") is { Length: > 0 } would) res.Note = "would " + would;
                return;
            }
            Set(i, opened ? "opened" : LayoutJson.Is(x, "already") ? "already" : "placed");
            if (res.Kind == "placed" && wasFrame is { } f) _undo.Add(new LayoutUndoItem(w.Hwnd, w.Pid, app, was, f));
            if (LayoutJson.Text(x, "note") is { Length: > 0 } note) res.Note = note;
            if (LayoutJson.Text(x, "state") == "max" && LayoutJson.Get(x, "monitorOk") is { ValueKind: JsonValueKind.False })
                res.Note = "it maximised on another monitor than the saved one";
            if (!await KeepOnScreenAsync(_d, w.Hwnd, w.Pid, tg.State, x, _live).ConfigureAwait(true)) res.Note = OffScreen;
        }

        /// One start per program: an app that opens its own windows back is started once, two entries of one app wait
        /// for two new windows.
        async Task<List<int>> StartMissingAsync()
        {
            var waiting = new List<int>();
            var groups = Enumerable.Range(0, _entries.Count).Where(i => _results[i].Kind == null)
                .GroupBy(i => (_entries[i].Aumid is { Length: > 0 } a ? "a:" + a : "e:" + _entries[i].Exe).ToLowerInvariant()).ToList();
            foreach (var g in groups) {
                List<int> idx = g.ToList();
                LayoutEntry e = _entries[idx[0]];
                // a game that started meanwhile must not get programs opened over it
                if (_d.Stopped()) { foreach (int i in idx) Set(i, "notfound", $"{e.App} was not started, because window layouts stopped first"); continue; }
                LayoutStart plan = LayoutsCore.StartPlan(e, _d.Exists, _d.Quartz);
                if (plan.How == "none") { foreach (int i in idx) Set(i, "notfound", plan.Why); continue; }
                if (_d.DryRun || (_d.Test && !_d.IsFixture(plan.Exe.Length > 0 ? plan.Exe : e.Exe))) {
                    foreach (int i in idx) {
                        Set(i, "wouldOpen");
                        _results[i].Note = plan.How == "aumid" ? "would start its app, then place its window" : "would start its program, then place its window";
                    }
                    continue;
                }
                string? why = await StartAsync(e, plan, idx.Count).ConfigureAwait(true);
                if (why != null) { foreach (int i in idx) Set(i, "notfound", why); continue; }
                waiting.AddRange(idx);
            }
            return waiting;
        }

        /// Null = started, else the line that says why not.
        async Task<string?> StartAsync(LayoutEntry e, LayoutStart plan, int n)
        {
            string what = "a program";
            if (plan.How == "aumid") {
                PlatformReply r = await _d.Send("launch", new JsonObject { ["aumid"] = plan.Aumid }, StartFor).ConfigureAwait(true);
                if (r.Ok && LayoutJson.Get(r.Result, "ok") is not { ValueKind: JsonValueKind.False }) what = "an installed app";
                else if (plan.FallbackExe is { Length: > 0 } exe) {
                    (bool ok, string? reason) = await _d.Start(exe, []).ConfigureAwait(true);
                    if (!ok) return $"{e.App} isn't open, and it would not start ({OnTopCore.Plain(reason)})";
                } else {
                    string? why = !string.IsNullOrEmpty(r.Error) ? r.Error : r.Ok ? LayoutJson.Text(r.Result, "reason") : null;
                    return $"{e.App} isn't open, and Windows would not start it ({OnTopCore.Plain(why)})";
                }
            } else {
                (bool ok, string? reason) = await _d.Start(plan.Exe, plan.Args ?? []).ConfigureAwait(true);
                if (!ok) return $"{e.App} isn't open, and it would not start ({OnTopCore.Plain(reason)})";
            }
            // never the app's name in the log
            _d.Log($"started {what} for layout ({n} window{(n == 1 ? "" : "s")} to place)");
            return null;
        }

        /// Watch for the started programs' windows: one is placed once it has stood still for SettleMs (apps put
        /// their own saved spot first).
        async Task PlaceNewAsync(List<int> waiting)
        {
            var firstSeen = new Dictionary<string, long>(StringComparer.Ordinal);
            long t0 = _d.Clock.NowMs;
            List<int> pending = waiting.ToList();
            string? readError = null;
            while (pending.Count > 0 && !_d.Stopped() && _d.Clock.NowMs - t0 < _d.WaitMs) {
                await Task.Delay(TimeSpan.FromMilliseconds(_d.PollMs), _d.Clock.Time).ConfigureAwait(true);
                (LayoutScreen? s, string? err) = await ReadAsync(_d).ConfigureAwait(true);
                readError = err;
                if (s == null) continue;
                if (s.Monitors.Count > 0) _live = Screens(s.Monitors);
                long t = _d.Clock.NowMs;
                List<LayoutWindow> fresh = s.Windows.Where(w => !_known.Contains(w.Hwnd) && !_used.Contains(w.Hwnd)).ToList();
                foreach (var w in fresh) firstSeen.TryAdd(w.Hwnd, t);
                List<LayoutWindow> ready = fresh.Where(w => t - firstSeen[w.Hwnd] >= _d.SettleMs).ToList();
                if (ready.Count == 0) continue;
                IReadOnlyList<LayoutPair> m = LayoutsCore.Match(pending.Select(i => _entries[i]).ToList(), ready, pending.Select(i => _targets[i]).ToList(), _d.Quartz);
                var next = new List<int>();
                for (int k = 0; k < pending.Count; k++) {
                    if (m[k].Window is { } w) await PlaceAsync(pending[k], w, true).ConfigureAwait(true);
                    else next.Add(pending[k]);
                }
                pending = next;
            }
            foreach (int i in pending) {
                LayoutEntry e = _entries[i];
                int same = waiting.Count(j => j != i && _results[j].Kind == "opened" && LayoutsCore.TierOf(_entries[j].Aumid, _entries[j].Exe, e.Aumid, e.Exe, _d.Quartz) > 0);
                Set(i, "notfound", _d.Stopped() ? $"{e.App} was started, but window layouts stopped before its window showed"
                    : readError != null ? $"{e.App} was started, but its window could not be looked for ({OnTopCore.Plain(readError)})"
                    : same > 0 ? $"{e.App} opened {same} window{(same == 1 ? "" : "s")}, and this layout had {same + 1}"
                    : $"{e.App} was started, but no window of it showed within {(int)Math.Round(_d.WaitMs / 1000.0)} s");
            }
        }
    }

    /// <summary>
    /// Takes a restore back: each window it moved goes back to where it stood, in the state it was in. A window that
    /// closed since, or is refused now, is one line; the others still go back. The screens are read first: one that
    /// was unplugged since must not get its windows back.
    /// </summary>
    public static async Task<LayoutUndone> UndoAsync(string name, IReadOnlyList<LayoutUndoItem>? items, LayoutsRunDeps d)
    {
        if (items == null || items.Count == 0) return new LayoutUndone(false, NothingToUndo);
        (LayoutScreen? screen, string? error) = await ReadAsync(d).ConfigureAwait(true);
        if (screen == null) return new LayoutUndone(false, $"could not read the open windows ({OnTopCore.Plain(error)})");
        if (screen.Monitors.Count == 0) return new LayoutUndone(false, NoMonitors);
        IReadOnlyList<SnapScreen> live = Screens(screen.Monitors);
        int back = 0;
        var lines = new List<string>();
        foreach (LayoutUndoItem u in items) {
            PlatformReply r = await SendPlace(d, u.Hwnd, u.Pid, OnScreen(u.Frame, live), u.State, false).ConfigureAwait(true);
            if (!r.Ok) { lines.Add($"{u.App}: {OnTopCore.Plain(r.Error)}"); continue; }
            back++;
            if (!await KeepOnScreenAsync(d, u.Hwnd, u.Pid, u.State, r.Result, live).ConfigureAwait(true)) lines.Add($"{u.App}: {OffScreen}");
        }
        string text = back > 0 ? $"{name}: {back} window{(back == 1 ? " back where it was" : "s back where they were")}" : $"{name}: no window could be put back";
        return new LayoutUndone(true, "", back, text, lines);
    }

    static ValueTask<PlatformReply> SendPlace(LayoutsRunDeps d, string hwnd, int pid, LayoutRect frame, string state, bool dry)
    {
        var args = new JsonObject { ["hwnd"] = hwnd, ["pid"] = pid, ["frame"] = frame.ToJson(), ["state"] = state };
        if (dry) args["dryRun"] = true;
        return d.Send("layouts.place", args, PlaceFor);
    }

    // ---- the title bar stays on a live screen (SnapSafety) ----

    internal static IReadOnlyList<SnapScreen> Screens(IReadOnlyList<LayoutMonitor> list) =>
        list.Select(m => new SnapScreen(m.Id, Box(m.Bounds), Box(m.Work), (int)Math.Round(m.Dpi), m.Primary)).ToList();

    static int N(double v) => (int)Math.Round(Math.Clamp(v, -1_000_000, 1_000_000));
    static SnapBox Box(LayoutRect r) => SnapBox.Xywh(N(r.X), N(r.Y), N(r.W), N(r.H));

    /// The frame itself when its title bar is on a live screen, else fitted onto the nearest one.
    internal static LayoutRect OnScreen(LayoutRect f, IReadOnlyList<SnapScreen> live)
    {
        SnapLanding to = SnapSafety.Clamp(Box(f), live);
        return to.Changed ? new LayoutRect(to.Frame.Left, to.Frame.Top, to.Frame.Width, to.Frame.Height) : f;
    }

    /// The window as it landed (an app may refuse the size it was given): one more place when its title bar is off
    /// every screen. False = it is still off.
    static async Task<bool> KeepOnScreenAsync(LayoutsRunDeps d, string hwnd, int pid, string state, JsonElement answer, IReadOnlyList<SnapScreen> live)
    {
        if (state != "normal" || LayoutRect.Read(answer, "frame") is not { } f || SnapSafety.TitleBarOnLive(Box(f), live)) return true;
        PlatformReply r = await SendPlace(d, hwnd, pid, OnScreen(f, live), "normal", false).ConfigureAwait(true);
        return r.Ok && (LayoutRect.Read(r.Result, "frame") is not { } g || SnapSafety.TitleBarOnLive(Box(g), live));
    }
}
