using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.TaskManager;

namespace Mantle.Core.Features.RamReclaim;

/// <summary>
/// [Feature("ramreclaim")] Windows pieces (lib/features/ramreclaim.js): the parts of Windows that Mantle replaces, turned off to
/// save memory and put back on every road out. The rules are <see cref="RamReclaimEngine"/>'s; this is the start, the roads out,
/// the two commands (<c>ramreclaim.list</c>, <c>ramreclaim.set</c>) and the memory per piece.
/// WINDOWS IS WRITTEN ONLY in a --live run that is the only shell: any other run gets a registry in memory (and does not even
/// read Windows' values), and a --live run asks the ONE write gate again before each change.
/// Not <c>Rest</c>: while a game runs is when the memory matters most.
/// </summary>
[Feature("ramreclaim", "Turn off Windows pieces Mantle replaces (saves memory)", true)]
public sealed class RamReclaimFeature : IFeature
{
    const string PiecesKey = "pieces", NotMeasured = "not measured yet",
        NoAnswer = "Mantle’s helper did not answer, so memory is not shown right now",
        NotOnlyShell = "another Mantle is running, so this one changes nothing in Windows",
        Closing = "Mantle is closing, so nothing was changed";
    static readonly TimeSpan SecondTry = TimeSpan.FromSeconds(60), Fresh = TimeSpan.FromSeconds(15), Ask = TimeSpan.FromSeconds(6);

    /// <summary>What the host gives (App.xaml.cs, block "windows pieces wiring"); tests make their own.</summary>
    /// <param name="DataRoot">Where features\ramreclaim-journal.json lives: the same file as Electron Mantle's.</param>
    /// <param name="Files">The ONE write gate.</param>
    /// <param name="Registry">Tests: stands in for Windows' registry in a --live run.</param>
    public sealed record Host(string DataRoot, SafeFile Files, HostClock? Clock = null, IRamRegistry? Registry = null);
    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    readonly Host? _given;
    public RamReclaimFeature() { }
    public RamReclaimFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    HostClock _clock = null!;
    RamReclaimEngine _engine = null!;
    readonly SemaphoreSlim _oneSet = new(1, 1);
    IDisposable? _retry;
    bool _dry, _stopped;
    Task? _measuring;
    IReadOnlyList<TaskProc>? _procs;
    long _procsMs;
    long? _measuredAt;
    string? _measureReason = NotMeasured;

    /// <summary>The registry this run may use. Only --live, and never --test, gets Windows' own.</summary>
    internal static IRamRegistry RegistryFor(FeatureFlags flags, Func<string?> mayChange, IRamRegistry? standIn = null) =>
        flags.Live && !flags.Test ? standIn is { } fake ? new RamGuard(fake, mayChange) : RamGuard.Windows(mayChange) : new RamGuard(new DryRamRegistry());

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        // nobody said where the undo record lives: a folder of its own, and a gate that refuses, so nothing is ever changed
        var h = _given ?? _configured ?? new Host(Path.GetTempPath(), new SafeFile(WriteGate.Never("this Mantle did not say where its undo record lives")));
        _clock = h.Clock ?? new HostClock();
        _dry = !ctx.Flags.Live || ctx.Flags.Test;
        var journal = new RamJournal(h.DataRoot, h.Files);
        string? NoWrite() => h.Files.Gate.Refusal(journal.Path) == null ? null : NotOnlyShell;
        _engine = new(RegistryFor(ctx.Flags, NoWrite, h.Registry), _dry && NoWrite() != null ? new DryRamJournal() : journal, _dry, ctx.Log, () => _clock.Time.GetUtcNow());

        ctx.Command("list", async _ => Reply(await ListAsync().ConfigureAwait(true)));
        ctx.Command("set", async c => Reply(await SetAsync(c.Args).ConfigureAwait(true)));
        ctx.OnEnabled(on => { if (!_stopped) { _retry?.Dispose(); _retry = null; Sync(on ? "switched on" : "switched off"); } });

        // Windows can be slow right after sign-in: a piece in error is tried once more
        if (Sync("start")) _retry = _clock.Later(SecondTry, () => { _retry = null; if (!_stopped) Sync("start, second try"); });
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        _retry?.Dispose(); _retry = null;
        bool signOut = stop.Reason.Contains("Windows is ending the session", StringComparison.OrdinalIgnoreCase);
        var done = _engine.UndoAll(signOut);
        _ctx.Log($"stop ({(signOut ? "Windows is ending the session: the sign-in pieces stay off" : "put back")}): {(done.Ok ? "done" : "not all put back: " + done.Reason)}");
        return ValueTask.CompletedTask;
    }

    static Commands.CommandResult Reply(JsonObject o) => Commands.CommandResult.Success(FeatureOptions.Parse(o.ToJsonString()));

    // ------------------------------------------------------------------ the choices

    JsonObject Saved() => _ctx.Settings.TryGet(PiecesKey, out var v) && v.ValueKind == JsonValueKind.Object ? JsonObject.Create(v)! : new();

    IReadOnlySet<string> Wanted()
    {
        var saved = Saved();
        return RamPieces.Switches.Where(p => saved[p.Id] is JsonValue v && v.TryGetValue(out bool on) ? on : p.DefaultOn).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
    }

    /// Make Windows match the choices (none while the feature is off). True when a piece is in error.
    bool Sync(string why)
    {
        try
        {
            var notes = _engine.Sync(_ctx.Enabled ? Wanted() : new HashSet<string>());
            _ctx.Log($"{why}: {notes.Values.Count(n => n.State == "applied")} Windows piece(s) kept off{(_dry ? " (test run: nothing was written)" : "")}");
            return !Health();
        }
        catch (Exception e)
        {
            _ctx.Log($"{why}: failed: {e.GetType().Name}");
            _ctx.Health(false, "could not check the Windows pieces: " + RamWords.Of(e));
            return true;
        }
    }

    bool Health()
    {
        var bad = RamPieces.Switches.Select(p => (p.Label, Note: _engine.NoteOf(p.Id))).FirstOrDefault(x => x.Note is { State: "error" });
        if (bad.Note == null) { _ctx.Health(true); return true; }
        _ctx.Health(false, $"{bad.Label}: {bad.Note.Reason}");
        return false;
    }

    static JsonObject No(string why) => new() { ["ok"] = false, ["reason"] = why };

    async Task<JsonObject> SetAsync(JsonElement a)
    {
        bool obj = a.ValueKind == JsonValueKind.Object;
        var piece = RamPieces.ById(obj && a.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null);
        if (piece == null) return No("Mantle does not know that piece");
        if (!piece.IsSwitch) return No(piece.Why ?? "Mantle does not change this one");
        bool on = obj && a.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;

        await _oneSet.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_stopped) return No(Closing);
            if (await SaveAsync(piece.Id, on).ConfigureAwait(true) is { } unsaved) return No("Mantle could not save the choice: " + unsaved);
            // the save waited: Mantle may have put everything back since, and must not be the one to change it again
            if (_stopped) return No(Closing);
            if (!_ctx.Enabled)
                return new() { ["ok"] = true, ["value"] = on, ["reason"] = on ? "Saved. It takes effect when this feature is switched on in Mantle’s features" : null };
            var n = _engine.Set(piece.Id, on);
            if (n.State == "error")
            {
                if (await SaveAsync(piece.Id, !on).ConfigureAwait(true) != null) _ctx.Log($"{piece.Id}: the choice could not be set back");
                return No(n.Reason ?? "Windows refused the change");
            }
            Health();
            var r = new JsonObject { ["ok"] = true, ["value"] = on, ["reason"] = n.Reason };
            if (_dry) r["dryRun"] = true;
            return r;
        }
        finally { _oneSet.Release(); }
    }

    async Task<string?> SaveAsync(string id, bool on)
    {
        var next = Saved();
        next[id] = on;
        var w = await _ctx.Settings.SetAsync(PiecesKey, next).ConfigureAwait(true);
        return w.Ok ? null : w.Reason ?? "its settings file could not be written";
    }

    // ------------------------------------------------------------------ what the page shows

    async Task<JsonObject> ListAsync()
    {
        await MeasureAsync().ConfigureAwait(true);
        bool on = _ctx.Enabled;
        var (rows, journalError) = _engine.Status(Wanted(), on);
        return new()
        {
            ["ok"] = true, ["on"] = on, ["test"] = _dry,
            ["pieces"] = new JsonArray(RamPieces.All.Zip(rows, Row).ToArray<JsonNode?>()),
            ["measuredAt"] = _measuredAt, ["measureReason"] = _measureReason, ["journalError"] = journalError,
        };
    }

    JsonObject Row(RamPiece p, RamRow r) => new()
    {
        ["id"] = p.Id, ["kind"] = p.Kind, ["label"] = p.Label, ["action"] = p.Action, ["help"] = p.Help, ["breaks"] = p.Breaks,
        ["admin"] = p.Admin, ["removal"] = p.Removal, ["how"] = p.How, ["why"] = p.Why, ["effect"] = p.Effect, ["ramNote"] = p.RamNote,
        ["defaultOn"] = p.DefaultOn, ["wanted"] = r.Wanted, ["state"] = r.State ?? p.Kind, ["reason"] = r.Reason, ["since"] = r.Since,
        ["keptForSignOut"] = r.KeptForSignOut, ["mantleChanged"] = r.MantleChanged,
        ["ram"] = _procs == null ? null : Use(RamMemory.Of(_procs, p)),
    };

    static JsonObject Use(RamUse u) => new() { ["running"] = u.Running, ["count"] = u.Count, ["mb"] = u.Mb };

    /// The process list is asked for only when somebody looks, at most every 15 s, one question at a time.
    Task MeasureAsync()
    {
        if (_measuring is { IsCompleted: false } busy) return busy;
        if (_procs != null && _clock.NowMs - _procsMs < Fresh.TotalMilliseconds) return Task.CompletedTask;
        return _measuring = SnapshotAsync();
    }

    async Task SnapshotAsync()
    {
        IReadOnlyList<TaskProc>? procs = null;
        try
        {
            var r = await _ctx.Platform.CallAsync("taskmgr.snapshot", new JsonObject(), Ask).ConfigureAwait(true);
            if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("procs", out var ps) && ps.ValueKind == JsonValueKind.Array)
                procs = TaskSnapshot.Parse(r.Result).Procs;
        }
        catch (Exception e) { _ctx.Log("the process list could not be read: " + e.GetType().Name); }
        (_procs, _procsMs) = (procs, _clock.NowMs);
        _measuredAt = procs == null ? null : _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
        _measureReason = procs == null ? NoAnswer : null;
    }
}
