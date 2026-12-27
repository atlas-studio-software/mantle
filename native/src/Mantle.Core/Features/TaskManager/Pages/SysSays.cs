using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One change to a service or a startup entry, with the words that go on its row.</summary>
internal sealed record SysOp(string Verb, Func<JsonObject> Args, TimeSpan Timeout)
{
    /// "Not started": begins the line that says it failed.
    public required string Head { get; init; }
    /// "Starting..."
    public required string Busy { get; init; }
    /// "Started"
    public required string Done { get; init; }
    /// What a test Mantle says, out of what the dry run found.
    public required Func<string?, string> Dry { get; init; }
    /// False = the administrator helper does not do this one, so it is not asked and not offered.
    public bool Helper { get; init; } = true;
    /// A last look at an answer before anything is made of it.
    public Func<OpAnswer, OpAnswer>? Look { get; init; }
    /// After it was really done.
    public Action? After { get; init; }
}

/// <summary>
/// What the Services and the Startup apps page say on their rows. A change is found out with a dry run first, the
/// helper program's own question comes next, and only then is it done: a refusal is said without trying. A failure
/// stays on the row until something else is done there, a success goes after 15 seconds.
/// </summary>
internal sealed class SysSays(Func<TaskShell> shell, Func<string, bool> has, Action again)
{
    public const int StayMs = 15_000;
    private const string NoReason = "Windows gave no reason.";

    private sealed record Said(RowNote? Note, double At, bool Stays);

    private readonly Dictionary<string, Said> _said = new(StringComparer.Ordinal);
    private readonly HashSet<string> _busy = new(StringComparer.Ordinal);

    public double Now => shell().Host.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    public bool Busy(string key) => _busy.Contains(key);
    /// When this page last said (or took back) something on that row; 0 = never.
    public double At(string key) => _said.TryGetValue(key, out var s) ? s.At : 0;
    public RowNote? Of(string key) => _said.TryGetValue(key, out var s) && (s.Stays || Now - s.At < StayMs) ? s.Note : null;

    public RowNote Bad(string head, string? reason, bool needsAdmin)
    {
        var s = shell();
        var setUp = needsAdmin && !s.Calls.HasAdmin && s.Host.SetUpAdmin is not null;
        return new RowNote($"{head}: {reason ?? NoReason}", NoteLook.Bad, setUp ? TaskShell.SetUpDo : null, setUp ? "Set up administrator access" : null);
    }

    public void Put(string key, RowNote? note, bool stays)
    {
        _said[key] = new Said(note, Now, stays);
        if (note is not null && !stays) Later(StayMs);
        again();
    }

    /// The rows are looked at again then, so a line that is over goes.
    public void Later(double ms) => shell().Host.Clock.Later(TimeSpan.FromMilliseconds(ms + 50), again);

    public async ValueTask<OpAnswer> DoAsync(string key, SysOp op)
    {
        if (!_busy.Add(key)) return OpAnswer.Cancel;
        OpAnswer a;
        try
        {
            Put(key, null, true);
            a = await RunAsync(key, op).ConfigureAwait(true);
        }
        finally { _busy.Remove(key); }
        return Tell(key, op, a);
    }

    private async ValueTask<OpAnswer> RunAsync(string key, SysOp op)
    {
        var s = shell();
        async ValueTask<OpAnswer> Ask(bool dry, bool yes)
        {
            var args = op.Args();
            if (dry) args["dryRun"] = true;
            if (yes) args["confirmed"] = true;
            if (!dry) Put(key, new RowNote(op.Busy), true);
            var got = await s.Calls.AskAsync(op.Verb, args, op.Timeout, op.Helper).ConfigureAwait(true);
            return op.Look is { } look ? look(got) : got;
        }
        var first = await Ask(true, false).ConfigureAwait(true);
        if (first.NeedsConfirm)
        {
            var q = new Question(first.Title ?? first.Reason ?? "Are you sure?", first.Text) { Ok = first.Button ?? "OK", Danger = true, Check = first.Check };
            if (!(await s.Asks.AskAsync(q).ConfigureAwait(true)).Yes) return OpAnswer.Cancel;
            return await Ask(s.Test, true).ConfigureAwait(true);
        }
        return !first.Ok || s.Test ? first : await Ask(false, false).ConfigureAwait(true);
    }

    private OpAnswer Tell(string key, SysOp op, OpAnswer a)
    {
        if (a.Cancelled) { Put(key, null, true); return a; }
        if (!a.Ok)
        {
            Put(key, Bad(op.Head, a.Reason, a.NeedsAdmin), true);
            // the row is gone: the page says it instead
            return has(key) ? a with { Told = true } : a with { Reason = $"{op.Head}: {a.Reason ?? NoReason}" };
        }
        if (a.DryRun || shell().Test) Put(key, new RowNote(op.Dry(a.Reason)), false);
        else
        {
            Put(key, new RowNote(op.Done, NoteLook.Good), false);
            op.After?.Invoke();
        }
        return a with { Told = true };
    }
}
