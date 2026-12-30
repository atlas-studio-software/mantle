using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager;

// "Get ready to game" without its window: when a listed game opens, the ticked apps are closed if the user turned the switch on, and
// when the last game is closed the chosen ones are started again. Game mode's hub says when (FeatureHost.GameWatch); nothing else
// here changes for a game. GameCarry outlives an install (the feature restarted in the middle of a game) and is in memory only:
// Mantle restarted means nothing is started by surprise, and a command line is never on disk.
public sealed partial class TaskMgrFeature
{
    public static IReadOnlyList<FeatureOption> Options { get; } = new[]
    {
        new FeatureOption(GameCore.AutoKey, "Free up RAM when a game starts", FeatureOptionKind.Bool, false)
        { Help = "Closes the apps ticked in Task manager > Get ready to game, gracefully, when a known game starts." },
    };

    /// How long the closes may take before what happened is written down.
    internal const int StartWaitMs = 8000;
    internal const int ListAgainMs = 2000;
    internal const string NoList = "the process list could not be read", NotAnswered = "Windows did not answer in time";

    internal sealed record Later(string Identity, string Name, string? Exe, IReadOnlyList<string> Args, string? Why, double At);

    internal sealed class GameCarry
    {
        public List<Later> Items { get; private set; } = new();
        /// From the first game's start until the last one is closed.
        public bool InGame;
        /// This game's lastAuto.
        public JsonObject? Story;
        public TaskMgrActs? Acts;
        public double AskedAt;
        /// The closes that were asked and whose end was not seen yet, by row.
        public List<(string Key, JsonObject Row)> Open { get; } = new();
        /// The platform of the install that lives now: an older one's calls are refused.
        public Func<string, JsonObject, ValueTask<PlatformReply>> Road = (_, _) => new(PlatformReply.Fail(PlatformOutcome.Refused, StoppedWords));

        public void Add(IEnumerable<Later> more)
        {
            foreach (var l in more) { Items.RemoveAll(i => i.Identity == l.Identity); Items.Add(l); }
        }
        public void Keep(Func<Later, bool> keep) => Items = Items.Where(keep).ToList();
    }

    // one for each settings store, which is the same object for as long as Mantle runs
    static readonly ConditionalWeakTable<IStore, GameCarry> Carries = new();
    GameCarry Carry => Carries.GetValue(_ctx.Settings, _ => new GameCarry());
    internal GameCarry CarryForTest => Carry;

    internal Func<string, bool> Exists { get; init; } = File.Exists;
    /// Starts an app again: null, or why not.
    internal Func<string, IReadOnlyList<string>, string?> Run { get; init; } = (exe, args) => new Mantle.Core.Features.TopBar.ProcessTopBarShell().Spawn(exe, args);

    double Utc => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    IReadOnlyDictionary<string, GameTick> Ticks => GameCore.ReadTicks(LoadChoice(GameCore.TicksKey));

    async Task<TaskSnapshot?> SnapshotAsync()
    {
        try
        {
            var r = await _ctx.Platform.CallAsync("taskmgr.snapshot", new JsonObject(), TimeSpan.FromSeconds(4)).ConfigureAwait(true);
            return r.Ok ? TaskSnapshot.Parse(r.Result) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _ctx.Log($"get ready to game: the process list failed ({e.GetType().Name})"); return null; }
    }

    async Task SaveStoryAsync(JsonObject story)
    {
        if (await SaveNodeAsync(GameCore.LastKey, story.DeepClone()).ConfigureAwait(true) is { } why) _ctx.Log("get ready to game: what happened was not saved: " + why);
    }

    async Task<string?> SaveNodeAsync(string key, JsonNode value)
    {
        try { var w = await _ctx.Settings.SetAsync(key, value).ConfigureAwait(true); return w.Ok ? null : w.Reason ?? "the settings file did not take it"; }
        catch (Exception e) when (e is not OutOfMemoryException) { return PlatformWords.Why(e); }
    }

    // ------------------------------------------------------------------ taskmgr.carry: the window closed apps that are to start again

    PlatformReply TakeCarry(JsonObject args)
    {
        using var doc = JsonDocument.Parse(args.ToJsonString());
        var at = Utc;
        var items = new List<Later>();
        foreach (var a in Json.Rows(doc.RootElement, "apps"))
            if (Json.Str(a, "identity") is { } id && Json.Str(a, "exe") is { } exe)
                items.Add(new Later(id, Json.Str(a, "name") ?? "An app", exe,
                    a.TryGetProperty("args", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>(), null, at));
        foreach (var a in Json.Rows(doc.RootElement, "cannot"))
            if (Json.Str(a, "identity") is { } id)
                items.Add(new Later(id, Json.Str(a, "name") ?? "An app", null, Array.Empty<string>(), Json.Str(a, "why") ?? "Windows gave no reason", at));
        Carry.Add(items);
        return PlatformReply.Success(default);
    }

    // ------------------------------------------------------------------ a game starts

    GameWatch? _games;
    IDisposable? _gamesT;
    bool _gameBusy;

    bool GameOpen => _games is { } g && g.Now.Open.Count > 0;

    void WatchGames(IFeatureContext ctx)
    {
        _games = (ctx as IFeatureHostServices)?.GameWatch;
        _gamesT = _games?.OnChange(_ => GamesMoved());
        // after the install, which is not over yet
        _clock.Post(GamesMoved);
    }

    void GamesMoved() { if (!_gameBusy && !_stopped) _ = FollowGamesAsync(); }

    /// One step at a time: a game that ends while its closes are still being asked is seen right after them.
    async Task FollowGamesAsync()
    {
        _gameBusy = true;
        try
        {
            while (!_stopped && _games is not null && GameOpen != Carry.InGame)
                if (GameOpen) await GameStartAsync(string.Join(", ", _games.Now.Open)).ConfigureAwait(true);
                else await GameOverAsync(Carry).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { if (!_stopped) _ctx.Log($"get ready to game failed: {e.GetType().Name}"); }
        finally { _gameBusy = false; }
    }

    async Task GameStartAsync(string game)
    {
        var carry = Carry;
        carry.InGame = true;
        carry.Open.Clear();
        var now = Utc;
        carry.Keep(i => now - i.At < GameCore.ArmMs);
        var story = carry.Story = new JsonObject { ["at"] = now, ["game"] = game };
        if (!_ctx.Enabled || !GameCore.IsTrue(LoadChoice(GameCore.AutoKey))) return;
        story["dryRun"] = _ctx.Flags.Test;
        story["freed"] = 0;
        var rows = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var over = false;
        var work = FreeForGameAsync(carry, story, rows, () => over);
        await Task.WhenAny(work, Task.Delay(TimeSpan.FromMilliseconds(StartWaitMs), _clock.Time)).ConfigureAwait(true);
        over = true;                    // an answer after this is not told: the story is written now
        if (!work.IsCompleted && rows.Count == 0) story["none"] = "nothing was closed: " + NoList;
        story["results"] = new JsonArray(rows.Values.Select(r => (JsonNode?)r).ToArray());
        _ctx.Log($"free up RAM (game): {rows.Count} ticked apps running, {rows.Values.Count(r => GameCore.IsTrue(r["ok"]))} close requests {(_ctx.Flags.Test ? "dry" : "sent")}");
        await SaveStoryAsync(story).ConfigureAwait(true);
    }

    async Task FreeForGameAsync(GameCarry carry, JsonObject story, Dictionary<string, JsonObject> rows, Func<bool> over)
    {
        try
        {
            var ticks = Ticks;
            if (!ticks.Values.Any(t => t.On)) { story["none"] = GameCore.NothingTicked; return; }
            var ctx = _ctx;
            carry.Road = (verb, args) => ctx.Platform.CallAsync(verb, args, TimeSpan.FromSeconds(4));
            var clock = _clock;
            var acts = carry.Acts = new TaskMgrActs((verb, args) => carry.Road(verb, args), ctx.Flags.Test, () => clock.NowMs, line => ctx.Log(line), _h.MantlePid);
            var snap = await SnapshotAsync().ConfigureAwait(true);
            if (over()) return;
            if (snap is null) { story["none"] = "nothing was closed: " + NoList; return; }
            var plan = GameCore.PlanFree(acts.Update(snap).Groups, ticks);
            if (plan.Count == 0) { story["none"] = GameCore.NothingTicked; return; }
            foreach (var a in plan)
                rows[a.Key] = new JsonObject { ["name"] = a.Name, ["mem"] = a.Mem, ["ok"] = false, ["why"] = NotAnswered, ["state"] = "unknown" };
            carry.AskedAt = clock.NowMs;
            await GameCore.FreeAsync(plan, acts, a => ctx.Platform.CallAsync(GameCore.CmdlineVerb, GameCore.CmdlineArgs(a.Root, a.Created), TimeSpan.FromMilliseconds(900)), Exists, r =>
            {
                if (over()) return;
                var row = rows[r.App.Key];
                row["ok"] = r.Ok;
                row["why"] = r.Why;
                row["state"] = !r.Ok ? "failed" : r.Dry ? "dry" : "closing";
                if (!r.Ok || r.Dry) return;
                carry.Open.Add((r.App.Key, row));
                if (r.Back is { } b) carry.Add(new[] { new Later(r.App.Identity, r.App.Name, b.Exe, b.Args, b.Why, Utc) });
            }).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!over() && rows.Count == 0) story["none"] = "nothing was closed: Mantle failed";
            _ctx.Log($"free up RAM (game) failed: {e.GetType().Name}");
        }
    }

    // ------------------------------------------------------------------ the game is over

    async Task GameOverAsync(GameCarry carry)
    {
        carry.InGame = false;
        var now = Utc;
        var ctx = _ctx;
        carry.Road = (verb, args) => ctx.Platform.CallAsync(verb, args, TimeSpan.FromSeconds(4));
        // a new game before this is done finds them as if they were closed just now
        var items = carry.Items.Select(i => i with { At = now }).ToList();
        carry.Add(items);
        var story = carry.Story ?? new JsonObject { ["at"] = now, ["game"] = "a game" };
        try
        {
            if (items.Count == 0 && carry.Open.Count == 0) return;
            var wait = carry.Open.Count == 0 ? 0 : carry.AskedAt + TaskMgrActs.CloseWaitMs - _clock.NowMs;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), _clock.Time).ConfigureAwait(true);
            if (_stopped || GameOpen) return;
            var snap = await SnapshotAsync().ConfigureAwait(true);
            if (snap is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(ListAgainMs), _clock.Time).ConfigureAwait(true);
                if (_stopped || GameOpen) return;
                snap = await SnapshotAsync().ConfigureAwait(true);
            }
            if (_stopped || GameOpen) return;
            if (snap is not null) Settle(carry, story, snap);
            if (items.Count > 0) StartAgain(carry, items, story, snap);
            await SaveStoryAsync(story).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { if (!_stopped) _ctx.Log($"get ready to game: the way back failed ({e.GetType().Name})"); }
    }

    /// What became of the closes the game start asked for.
    static void Settle(GameCarry carry, JsonObject story, TaskSnapshot snap)
    {
        if (carry.Acts is not { } acts || carry.Open.Count == 0) return;
        acts.Update(snap);
        long freed = 0;
        foreach (var (key, row) in carry.Open)
        {
            if (acts.StateOf(key) is not { } s) continue;
            row["state"] = s.State;
            row["why"] = s.Why;
            if (s.State == "closed") freed += s.Freed;
        }
        story["freed"] = freed;
        carry.Open.Clear();
        carry.Acts = null;
    }

    void StartAgain(GameCarry carry, List<Later> items, JsonObject story, TaskSnapshot? snap)
    {
        var ticks = Ticks;
        var running = snap is null ? null : TaskMgrCore.BuildGroups(snap, null, _h.MantlePid).Groups.Select(g => g.Identity).ToHashSet(StringComparer.Ordinal);
        var results = new JsonArray();
        foreach (var i in items)
        {
            // changed his mind meanwhile, or it runs already (it never closed, or he started it himself): nothing to do or say
            if (ticks.GetValueOrDefault(i.Identity)?.Reopen != true || running?.Contains(i.Identity) == true) continue;
            string? why = i.Exe is null ? i.Why
                : running is null ? NoList
                : _ctx.Flags.Test ? "test mode: not started"
                : !Exists(i.Exe) ? "its exe is gone (updated or moved)"
                : RunAgain(i.Exe, i.Args);
            results.Add((JsonNode)new JsonObject { ["name"] = i.Name, ["ok"] = why is null, ["why"] = why });
        }
        carry.Keep(_ => false);
        if (results.Count == 0) return;
        _ctx.Log($"the game is over: {results.Count(r => GameCore.IsTrue(r!["ok"]))} of {results.Count} apps started again");
        story["reopened"] = new JsonObject { ["at"] = Utc, ["results"] = results };
    }

    string? RunAgain(string exe, IReadOnlyList<string> args)
    {
        try { return Run(exe, args); }
        catch (Exception e) when (e is not OutOfMemoryException) { return PlatformWords.Why(e); }
    }
}
