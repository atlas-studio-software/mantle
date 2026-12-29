using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One app in the list. <paramref name="Note"/> is the line under its name; <paramref name="Bad"/> makes it a warning.
/// <paramref name="Lock"/> = why it cannot be ticked.</summary>
public sealed record GameRow(string Identity, string Key, string Name, string File, string? Path, long Mem, bool Ticked, bool Reopen,
    bool Running, string? Lock, string? Note, bool Bad)
{
    public string Frees => Running ? TaskMgrCore.MbText(Mem) : "";
    /// "Reopen it" is there only for an app that will be closed.
    public bool CanReopen => Ticked && Lock is null;
}

/// <summary>One line of what happened. A <paramref name="Head"/> begins a block.</summary>
public sealed record GameLine(string Text, bool Head = false, bool Bad = false);

/// <summary>
/// "Get ready to game": tick the apps a game does not need, and "Free up RAM" asks each to close like its own close button. With the
/// switch on, a game start does it (TaskMgrFeature.Game.cs, which also starts the chosen ones again after the game).
/// </summary>
[TaskPage("game")]
public sealed class GamePage : TaskPage
{
    public const string Free = "free", Auto = "auto", TickPrefix = "tick:", ReopenPrefix = "reopen:";
    public const string Intro = "Tick the apps you don't need while gaming. Free up RAM asks each one to close, like its own close button.";
    public const string AutoLabel = "Free up RAM automatically when a game starts";
    public const string AutoHelp = "Only ticked apps close. An app with unsaved work stays open and says so here.";
    public const string ReopenLabel = "Reopen it", ReopenTip = "Start it again when the game ends";

    private sealed record Run(double Ms, bool Dry, string? None, IReadOnlyList<FreeResult> Items, string? CarryWhy);
    private sealed record Back(string Key, string? Text, bool Bad);

    private Dictionary<string, GameTick> _ticks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Back> _back = new(StringComparer.Ordinal);
    private Task _saving = Task.CompletedTask;
    private JsonObject? _last;
    private Run? _run;
    private bool _busy;

    /// Is the program still there? A test says so itself.
    internal Func<string, bool> Exists { get; set; } = File.Exists;

    public override string Title => "Get ready to game";
    public override string Icon => "M5 4.5h6a3.5 3.5 0 0 1 3.5 3.5v2a1.9 1.9 0 0 1-3.5 1l-.7-1H5.7l-.7 1a1.9 1.9 0 0 1-3.5-1V8A3.5 3.5 0 0 1 5 4.5zM5 6.5v2M4 7.5h2M11 7.5h.01";
    public override int Order => 80;
    public override PagePlace Place => PagePlace.Apart;
    public override bool Search => true;
    public override string Empty => "No apps that can be closed are running right now.";

    private IReadOnlyList<GameRow> _all = Array.Empty<GameRow>(), _rows = Array.Empty<GameRow>();
    private string? _rowsFor;

    /// The rows the search leaves; the same list until the apps or the search change.
    public IReadOnlyList<GameRow> Rows
    {
        get
        {
            var find = Find;
            if (find == _rowsFor) return _rows;
            _rowsFor = find;
            return _rows = find.Length == 0 ? _all : _all.Where(r => r.Name.Contains(find, StringComparison.OrdinalIgnoreCase) || r.Identity.Contains(find, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }
    public IReadOnlyList<GameLine> Lines { get; private set; } = Array.Empty<GameLine>();
    public bool AutoOn { get; private set; }
    /// Why there are no rows, or null.
    public string? Blank => Rows.Count > 0 ? null : Find.Length > 0 ? $"No results for “{Find}”." : Empty;

    private string Find => Shell.Search.Trim();
    private long _tickedMem;
    private int _tickedRunning, _tickedAll;

    public override string? Extra => _tickedRunning > 0 ? $"{TaskMgrCore.MbText(_tickedMem)} ticked" : null;

    public override IReadOnlyList<PageCommand> Commands => new[]
    {
        new PageCommand(Free, _busy ? "Freeing..." : "Free up RAM", "M8 2v8M4.5 6.8L8 10.3l3.5-3.5M2.5 13.5h11")
        {
            Off = _busy ? "Asking the ticked apps to close" : _tickedAll == 0 ? "Tick at least one app below first" : null,
            Tip = _tickedRunning == 0 ? "None of the ticked apps is running now" : $"Close the {(_tickedRunning == 1 ? "ticked app" : $"{_tickedRunning} ticked apps")} now",
        },
    };

    protected override void Made() => Reload();

    private void Reload()
    {
        _ticks = GameCore.ReadTicks(Shell.Load(GameCore.TicksKey));
        Saved();
    }

    // the switch also stands in Mantle Settings, and a game start writes what it did: both can change while the page is open
    private void Saved()
    {
        AutoOn = GameCore.IsTrue(Shell.Load(GameCore.AutoKey));
        _last = Shell.Load(GameCore.LastKey) as JsonObject;
    }

    public override void Shown(PageArg? arg) { if (_saving.IsCompleted) Reload(); Make(); }
    public override void Sampled() { Saved(); Make(); }

    // ------------------------------------------------------------------ what is on the page

    private void Make()
    {
        var all = new List<GameRow>();
        var running = new HashSet<string>(StringComparer.Ordinal);
        var ask = new List<TaskGroup>();
        (_tickedMem, _tickedRunning, _tickedAll) = (0, 0, _ticks.Values.Count(t => t.On));
        // one row for each app, however often it runs: a tick is kept by its path and closes every run of it
        foreach (var app in GameCore.Listed(World.Built.Groups).GroupBy(g => g.Identity, StringComparer.Ordinal).Select(Runs).OrderByDescending(a => a.Sum(g => g.Mem)))
        {
            // the run that was asked how it starts again stays the one that speaks for the app
            var g = _back.TryGetValue(app[0].Identity, out var b) && app.FirstOrDefault(x => x.Key == b.Key) is { } same ? same : app[0];
            var mem = app.Sum(x => Math.Max(0, x.Mem));
            running.Add(g.Identity);
            var why = GameCore.TickWhy(g);
            var t = why is null ? _ticks.GetValueOrDefault(g.Identity) : null;
            var on = t?.On == true;
            if (on) { _tickedMem += mem; _tickedRunning++; }
            var back = on && t!.Reopen ? Look(g, ask) : null;
            var note = why ?? back?.Text ?? (app.Any(x => x.Elevated) ? "Runs as administrator: Mantle may not be allowed to close it" : null);
            all.Add(new GameRow(g.Identity, g.Key, g.Name, g.File, g.Path, mem, on, t?.Reopen == true, true, why, note, back?.Text is not null && back.Bad));
        }
        foreach (var (id, t) in _ticks)
            if (t.On && !running.Contains(id))
            {
                var file = id[(id.LastIndexOfAny(new[] { '\\', ':' }) + 1)..];
                all.Add(new GameRow(id, "absent:" + id, t.Name, file, id.StartsWith("file:", StringComparison.Ordinal) ? null : id, -1, true, t.Reopen, false, null, "Not running now", false));
            }
        (_all, _rowsFor) = (all, null);
        Lines = Said().ToList();
        foreach (var g in ask) _ = AskAsync(g.Identity, g.Key, g.Root, g.Created);   // last: an answer that is there at once makes the rows again
    }

    /// The runs of one app that a tick would close; all of them when none can be.
    private static TaskGroup[] Runs(IEnumerable<TaskGroup> app)
    {
        var all = app.ToArray();
        var free = all.Where(g => GameCore.TickWhy(g) is null).ToArray();
        return free.Length > 0 ? free : all;
    }

    /// Can it start again? Asked once for each run of the app.
    private Back Look(TaskGroup g, List<TaskGroup> ask)
    {
        if (_back.TryGetValue(g.Identity, out var b) && b.Key == g.Key) return b;
        ask.Add(g);
        return _back[g.Identity] = new Back(g.Key, null, false);
    }

    private async Task AskAsync(string identity, string key, int pid, string created)
    {
        var plan = GameCore.ReopenPlanOf(await CmdlineAsync(pid, created).ConfigureAwait(true), Exists);
        if (!_back.TryGetValue(identity, out var b) || b.Key != key) return;
        _back[identity] = plan.Exe is null ? new Back(key, "Cannot reopen: " + plan.Why, true) : new Back(key, plan.Note, false);
        Make();
        Redraw();
    }

    private async ValueTask<PlatformReply> CmdlineAsync(int pid, string created)
    {
        try { return await Shell.Host.Call(GameCore.CmdlineVerb, GameCore.CmdlineArgs(pid, created), TimeSpan.FromSeconds(4)).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { return PlatformReply.Fail(PlatformOutcome.Failed, "Mantle failed"); }
    }

    // ------------------------------------------------------------------ what happened

    private IEnumerable<GameLine> Said()
    {
        if (_run is { } run)
        {
            if (run.None is { } none) yield return new GameLine(none, true, none != GameCore.NothingTicked);
            else
            {
                var states = run.Items.Select(r => (r, State: World.Acts.StateOf(r.App.Key))).ToList();
                var freed = states.Where(x => x.r.Ok && x.State?.State == "closed").Sum(x => x.State!.Freed);
                var waits = states.Count(x => x.r.Ok && !x.r.Dry && x.State?.State == "closing");
                yield return new GameLine(run.Dry ? "Test Mantle: nothing was closed"
                    : $"Free up RAM · freed about {TaskMgrCore.MbText(freed)}" + (waits > 0 ? $", {waits} still closing" : ""), true);
                foreach (var line in GameCore.Grouped(states.Select(x => (x.r.App.Name, Why: !x.r.Ok ? x.r.Why : x.State is { State: "still-running" or "failed" } s ? s.Why : null))
                    .Where(x => x.Why is not null).Select(x => (x.Name, x.Why!))))
                    yield return new GameLine(line, Bad: true);
                // a line about later goes when it would no longer be true: too long ago, or that game has been
                if (Now - run.Ms <= GameCore.ArmMs && !(_last is { } l && l["at"] is JsonValue v && v.TryGetValue(out double at)
                    && at > Shell.Host.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds() - (Now - run.Ms)))
                    foreach (var r in run.Items)
                    {
                        if (!r.Ok || r.Back is not { } back || _ticks.GetValueOrDefault(r.App.Identity)?.Reopen != true) continue;
                        if (World.Acts.StateOf(r.App.Key)?.State is "still-running" or "failed") continue;
                        if (back.Exe is null) yield return new GameLine($"{r.App.Name} will not reopen: {back.Why}", Bad: true);
                        else if (run.CarryWhy is { } no) yield return new GameLine($"{r.App.Name} will not reopen: {no}", Bad: true);
                        else yield return new GameLine($"{r.App.Name} reopens after your next game, if one starts within 30 minutes" + (back.Note is { } n ? $" ({n})" : ""));
                    }
            }
        }
        if (_last is { } last) foreach (var line in GameStory.Lines(last, Shell.Host.Clock.Time.LocalTimeZone)) yield return line;
    }

    private double Now => Shell.Host.Clock.NowMs;

    // ------------------------------------------------------------------ what can be done

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        if (id == Free) return await FreeAsync().ConfigureAwait(true);
        if (id == Auto) return await SetAutoAsync(!AutoOn).ConfigureAwait(true);
        if (id.StartsWith(TickPrefix, StringComparison.Ordinal)) return await TickAsync(id[TickPrefix.Length..], reopen: false).ConfigureAwait(true);
        if (id.StartsWith(ReopenPrefix, StringComparison.Ordinal)) return await TickAsync(id[ReopenPrefix.Length..], reopen: true).ConfigureAwait(true);
        return await base.DoAsync(id, row).ConfigureAwait(true);
    }

    private async Task<string?> SaveAsync(string key, JsonNode value)
    {
        try { return await Shell.Host.Save(key, value).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { return PlatformWords.Why(e); }
    }

    private async ValueTask<OpAnswer> SetAutoAsync(bool on)
    {
        var why = await SaveAsync(GameCore.AutoKey, JsonValue.Create(on)).ConfigureAwait(true);
        if (why is null) AutoOn = on;
        Redraw();       // the switch goes back when it was not saved
        return why is null ? OpAnswer.Yes : OpAnswer.No($"Nothing was saved: {why}");
    }

    private async ValueTask<OpAnswer> TickAsync(string identity, bool reopen)
    {
        if (identity.Length is 0 or > GameCore.IdentityMax) return Refused("that app is not in the list");
        var g = Runs(World.Built.Groups.Where(x => x.Identity == identity)).FirstOrDefault();
        if (g is not null && GameCore.TickWhy(g) is { } no) return Refused(no);
        _ticks.TryGetValue(identity, out var was);
        if (g is null && was is null) return Refused("that app is not running and was never ticked");
        var now = was ?? new GameTick(false, false, g!.Name);
        if (g is not null) now = now with { Name = g.Name };
        now = reopen ? now with { Reopen = !now.Reopen } : now with { On = !now.On };
        // it shows at once; the saves go one after the other, each with every tick so far
        Put(identity, now.On || now.Reopen ? now : null);
        Make();
        Redraw();
        var before = _saving;
        var turn = new TaskCompletionSource();
        _saving = turn.Task;
        string? why;
        try
        {
            await before.ConfigureAwait(true);
            why = await SaveAsync(GameCore.TicksKey, GameCore.WriteTicks(_ticks)).ConfigureAwait(true);
        }
        finally { turn.TrySetResult(); }
        if (why is null)
        {
            Shell.Host.Log($"get ready to game: {_ticks.Values.Count(t => t.On)} apps ticked, {_ticks.Values.Count(t => t.On && t.Reopen)} to reopen");
            return OpAnswer.Yes;
        }
        var kept = now.On || now.Reopen ? now : null;
        if (_ticks.GetValueOrDefault(identity) == kept) Put(identity, was);
        Make();
        return Refused($"Nothing was saved: {why}");
    }

    private void Put(string identity, GameTick? t) { if (t is null) _ticks.Remove(identity); else _ticks[identity] = t; }

    // a tick box has moved by the press already: drawing puts it back
    private OpAnswer Refused(string why) { Redraw(); return OpAnswer.No(why); }

    private async ValueTask<OpAnswer> FreeAsync()
    {
        if (_busy) return OpAnswer.No("Already freeing up RAM");
        if (!_ticks.Values.Any(t => t.On)) return OpAnswer.No("Tick at least one app below first");
        _busy = true;
        Redraw();
        try
        {
            var old = World.Snap;
            await Shell.RefreshAsync().ConfigureAwait(true);
            if (World.Snap is null || ReferenceEquals(World.Snap, old))
                return OpAnswer.No("Nothing was closed: the process list could not be read");
            var plan = GameCore.PlanFree(World.Built.Groups, _ticks);
            if (plan.Count == 0) { _run = new Run(Now, false, GameCore.NothingTicked, Array.Empty<FreeResult>(), null); return OpAnswer.Yes; }
            var items = await GameCore.FreeAsync(plan, World.Acts, a => CmdlineAsync(a.Root, a.Created), Exists).ConfigureAwait(true);
            var dry = Shell.Host.Test || items.Any(r => r.Dry);
            _run = new Run(Now, dry, null, items, dry ? null : await CarryAsync(items).ConfigureAwait(true));
            Shell.Host.Log($"free up RAM (button): {plan.Count} ticked apps running, {items.Count(r => r.Ok)} close requests {(dry ? "dry" : "sent")}, {items.Count(r => !r.Ok)} refused");
            // what became of the closes comes with the next samples, also while updates are paused
            _ = Shell.RefreshAsync();
            Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(TaskMgrActs.CloseWaitMs + 200), () => _ = Shell.RefreshAsync());
            return OpAnswer.Yes;
        }
        finally { _busy = false; Make(); Redraw(); }
    }

    /// Hands the closed apps to the feature, which outlives the window. Null, or why they will not start again.
    private async Task<string?> CarryAsync(IReadOnlyList<FreeResult> items)
    {
        var apps = new JsonArray();
        var cannot = new JsonArray();
        foreach (var r in items.Where(r => r.Ok && r.Back is not null))
            if (r.Back!.Exe is { } exe)
                apps.Add((JsonNode)new JsonObject { ["identity"] = r.App.Identity, ["name"] = r.App.Name, ["exe"] = exe, ["args"] = new JsonArray(r.Back.Args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()) });
            else cannot.Add((JsonNode)new JsonObject { ["identity"] = r.App.Identity, ["name"] = r.App.Name, ["why"] = r.Back.Why });
        if (apps.Count + cannot.Count == 0) return null;
        var a = await Shell.Calls.AskAsync(GameCore.CarryVerb, new JsonObject { ["apps"] = apps, ["cannot"] = cannot }, TimeSpan.FromSeconds(4), retry: false).ConfigureAwait(true);
        return a.Ok ? null : a.Reason ?? "Mantle did not keep it";
    }
}

/// <summary>The words for what the last game start did, from what the feature saved.</summary>
public static class GameStory
{
    public const string Unknown = "asked to close; Mantle did not see whether it did";

    public static IEnumerable<GameLine> Lines(JsonObject last, TimeZoneInfo zone)
    {
        using var doc = JsonDocument.Parse(last.ToJsonString());
        var l = doc.RootElement;
        var lines = new List<GameLine>();
        var when = Json.Num(l, "at") is { } at ? $" ({GameCore.At(at, zone)})" : "";
        var head = $"When {Json.Str(l, "game") ?? "a game"} started{when}: ";
        var rows = Json.Rows(l, "results").Select(r => (Name: Json.Str(r, "name") ?? "An app", State: Json.Str(r, "state"), Why: Json.Str(r, "why"))).ToList();
        if (Json.Str(l, "none") is { } none) lines.Add(new(head + (none == GameCore.NothingTicked ? "nothing ticked was running" : none), true, none != GameCore.NothingTicked));
        else if (rows.Count > 0)
        {
            var dry = Json.Bool(l, "dryRun") == true;
            var open = rows.Count(r => r.State == "closing");
            lines.Add(new(head + (dry ? "test Mantle, nothing was closed" : open > 0 ? $"asked {(open == 1 ? "1 app" : $"{open} apps")} to close" : $"freed about {TaskMgrCore.MbText((long)(Json.Num(l, "freed") ?? 0))}"), true));
            if (!dry)
                foreach (var line in GameCore.Grouped(rows.Where(r => r.State != "closed").Select(r => (r.Name, r.Why ?? (r.State == "closing" ? Unknown : "not closed")))))
                    lines.Add(new(line, Bad: true));
        }
        var back = Json.Obj(l, "reopened") is { } o ? Json.Rows(o, "results").ToList() : new();
        // "Free up RAM" by hand, then a game: only the way back is the game's
        if (back.Count > 0 && lines.Count == 0) lines.Add(new($"After {Json.Str(l, "game") ?? "a game"}{when}", true));
        foreach (var r in back)
            lines.Add(Json.Bool(r, "ok") == true ? new($"{Json.Str(r, "name")} was started again after the game")
                : new($"{Json.Str(r, "name")} was not started again: {Json.Str(r, "why") ?? "Windows gave no reason"}", Bad: true));
        return lines;
    }
}
