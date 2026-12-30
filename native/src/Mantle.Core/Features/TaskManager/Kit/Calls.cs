using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>What came of asking for something. A failure always has its reason in words.</summary>
public sealed record OpAnswer(bool Ok, string? Reason = null)
{
    /// Windows keeps this for administrators.
    public bool NeedsAdmin { get; init; }
    /// Setting up administrator access would let Mantle do it.
    public bool Setup { get; init; }
    /// The helper program wants a yes first: <see cref="Title"/>, <see cref="Text"/>, <see cref="Check"/> and <see cref="Button"/>.
    public bool NeedsConfirm { get; init; }
    public string? Title { get; init; }
    public string? Text { get; init; }
    public string? Check { get; init; }
    public string? Button { get; init; }
    /// The person said no: nothing to report.
    public bool Cancelled { get; init; }
    /// The page shows it itself, on the row: the shell says nothing.
    public bool Told { get; init; }
    /// Nothing was done: this only says what would be.
    public bool DryRun { get; init; }
    /// It worked, but not the usual way: <see cref="Reason"/> says how.
    public bool Aside { get; init; }
    /// It worked and there is nothing to say about it.
    public bool Quiet => Ok && !DryRun && !Aside;
    /// This Mantle's helper program does not know the question.
    public bool TooOld { get; init; }
    /// No answer came in time: it may have been done all the same.
    public bool TimedOut { get; init; }
    public JsonElement Result { get; init; }

    public static OpAnswer Yes { get; } = new(true);
    public static OpAnswer Cancel { get; } = new(false, "Cancelled.") { Cancelled = true };
    public static OpAnswer No(string reason) => new(false, reason);
}

/// <summary>Something to do to the PC, by the helper program's name for it.</summary>
public sealed record Op(string Verb, JsonObject Args)
{
    /// Begins the line that says it failed: "Could not end Contoso Notes".
    public string? Head { get; init; }
    /// Windows' own question, asked when the helper program has none of its own.
    public Question? Ask { get; init; }
    /// The person set the <see cref="Question.Option"/> of <see cref="Ask"/> and said yes ("Don't ask me again").
    public Action? Option { get; init; }
    /// The yes button when the helper program asks and names none.
    public string OkWord { get; init; } = "OK";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);
    /// The kinds of the helper program's question ("system", "mantle") that already had a yes in the same press. "critical" is
    /// asked every time.
    internal ISet<string>? Agreed { get; init; }

    /// <summary>For one process. The time it started goes with its number, so another program that was given the number
    /// since is left alone.</summary>
    public static Op On(string verb, int pid, string created, JsonObject? more = null)
    {
        var args = more ?? new JsonObject();
        args["pid"] = pid;
        args["created"] = created;
        return new Op(verb, args);
    }
}

/// <summary>Asks the helper program, and the administrator one when Windows refuses the first.</summary>
public sealed partial class TaskCalls
{
    public const string Hint = "Set up administrator access to let Mantle do this (Windows asks once).";
    public const string Gone = "That process is no longer running (or its number now belongs to a different process).";
    public const string Protected = "Windows protects this: even an administrator may not do that";
    public static string NoCommand(string id) => $"This Mantle can't do that yet (no \"{id}\" command).";

    // the questions the administrator helper answers; it refuses every other one
    private static readonly HashSet<string> Admin = new(StringComparer.Ordinal)
    {
        "taskmgr.endpid", "taskmgr.priority", "taskmgr.affinity", "taskmgr.efficiency", "taskmgr.uacvirt", "taskmgr.dump",
        "taskmgr.service", "taskmgr.userop", "taskmgr.details", "taskmgr.affinityget", "taskmgr.waitchain", "taskmgr.netsample",
        "taskmgr.apphistory", "taskmgr.startupimpact",
    };

    private readonly TaskShellHost _host;
    internal TaskCalls(TaskShellHost host) { _host = host; }

    /// The administrator helper is set up, and not an older one.
    public bool HasAdmin => _host.Admin is not null && _host.AdminReady?.Invoke() != false;

    public async ValueTask<OpAnswer> AskAsync(string verb, JsonObject args, TimeSpan timeout, bool retry = true)
    {
        var a = await SendAsync(_host.Call, verb, args, timeout).ConfigureAwait(true);
        if (!a.NeedsAdmin || !retry || !Admin.Contains(verb)) return a;
        if (!HasAdmin) return a with { Setup = true, Reason = WithHint(a.Reason) };
        return await AdminAsync(verb, args, TimeSpan.FromSeconds(Math.Max(10, timeout.TotalSeconds))).ConfigureAwait(true);
    }

    public async ValueTask<OpAnswer> AdminAsync(string verb, JsonObject args, TimeSpan timeout)
    {
        if (!HasAdmin || _host.Admin is not { } send)
            return new OpAnswer(false, "Windows keeps this for administrators. " + Hint) { NeedsAdmin = true, Setup = true };
        var a = await SendAsync(send, verb, args, timeout, "the administrator helper failed ({0})", "the administrator helper did not answer").ConfigureAwait(true);
        // the helper itself was refused: there is nobody left to ask, and setting it up (again) would not help
        return a.NeedsAdmin && a.Result.ValueKind == JsonValueKind.Object ? a with { NeedsAdmin = false, Reason = Protected } : a;
    }

    private static string WithHint(string? reason)
    {
        var r = (reason ?? "").Trim();
        if (r.Contains("Set up administrator access", StringComparison.Ordinal)) return r;
        return (r.EndsWith('.') ? r : r + ".") + " " + Hint;
    }

    private static async ValueTask<OpAnswer> SendAsync(Func<string, JsonObject, TimeSpan, ValueTask<PlatformReply>> send, string verb, JsonObject args,
        TimeSpan timeout, string? threw = null, string? silent = null)
    {
        PlatformReply r;
        try { r = await send(verb, (JsonObject)args.DeepClone(), timeout).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return OpAnswer.No(threw is null ? PlatformWords.Why(e) : string.Format(System.Globalization.CultureInfo.InvariantCulture, threw, PlatformWords.Why(e)));
        }
        if (silent is not null && r.Outcome == PlatformOutcome.TimedOut) return OpAnswer.No(silent) with { TimedOut = true };
        return Shape(r);
    }

    [GeneratedRegex(@"access (is )?denied|needs administrator|error 5\b|ERROR_ACCESS_DENIED", RegexOptions.IgnoreCase)]
    private static partial Regex Denied();
    [GeneratedRegex(@"\s*\(error -?\d+\)", RegexOptions.IgnoreCase)]
    private static partial Regex Code();
    [GeneratedRegex("unknown command|no such|not a command", RegexOptions.IgnoreCase)]
    private static partial Regex Unknown();

    internal static bool IsTooOld(PlatformReply r) => !r.Ok && Unknown().IsMatch(r.Error ?? "");

    /// The helper program's answer in one shape, whichever way it said no.
    internal static OpAnswer Shape(PlatformReply r)
    {
        var o = r.Result;
        var ok = r.Ok && Json.Bool(o, "ok") != false;
        var reason = Json.Str(o, "reason") ?? Json.Str(o, "why") ?? r.Error;
        var asks = Json.Obj(o, "confirm") ?? o;
        var confirm = Json.Bool(o, "needsConfirm") == true;
        var title = Json.Str(asks, "title");
        if (!ok) reason ??= confirm ? title ?? "It asks for a yes first." : "it did not work";
        var admin = !ok && !confirm && (Json.Bool(o, "needsAdmin") == true || Denied().IsMatch(reason ?? ""));
        if (!ok) reason = Code().Replace(reason!, "");   // "(error 6)" says nothing to a person; Denied has had its look at it
        if (admin && !reason!.Contains("administrator", StringComparison.OrdinalIgnoreCase)) reason = "needs administrator: " + reason;
        return new OpAnswer(ok, reason)
        {
            NeedsAdmin = admin, NeedsConfirm = confirm, Title = title, Text = Json.Str(asks, "text") ?? Json.Str(asks, "body"),
            Check = Json.Str(asks, "check"), Button = Json.Str(asks, "button"), DryRun = Json.Bool(o, "dryRun") == true, TooOld = IsTooOld(r),
            TimedOut = r.Outcome == PlatformOutcome.TimedOut, Result = o,
        };
    }

    /// <summary>
    /// Does it, with every question that belongs before it. The helper program's own question is always the one shown:
    /// it is found out with a dry run first, which changes nothing. <see cref="Op.Ask"/> is shown when it has none.
    /// A test Mantle stops at the dry run.
    /// </summary>
    internal async ValueTask<OpAnswer> DoAsync(Op op, AskQueue asks)
    {
        ValueTask<OpAnswer> Send(bool dry, bool yes)
        {
            var args = (JsonObject)op.Args.DeepClone();
            if (dry || _host.Test) args["dryRun"] = true;
            if (yes) args["confirmed"] = true;
            return AskAsync(op.Verb, args, op.Timeout);
        }

        async ValueTask<bool> Sure(OpAnswer a)
        {
            var kind = Json.Str(a.Result, "kind");
            if (kind is not null && op.Agreed?.Contains(kind) == true) return true;
            var yes = (await asks.AskAsync(new Question(a.Title ?? a.Reason ?? "Are you sure?", a.Text)
            {
                Ok = a.Button ?? op.OkWord, Danger = true, Check = a.Check,
            }).ConfigureAwait(true)).Yes;
            if (yes && kind is ("system" or "mantle")) op.Agreed?.Add(kind);
            return yes;
        }

        if (op.Ask is { } own)
        {
            var before = await Send(true, false).ConfigureAwait(true);
            if (before.NeedsConfirm)
                return await Sure(before).ConfigureAwait(true) ? await Send(false, true).ConfigureAwait(true) : OpAnswer.Cancel;
            if (!before.Ok) return before;
            var said = await asks.AskAsync(own).ConfigureAwait(true);
            if (!said.Yes) return OpAnswer.Cancel;
            if (said.Option) op.Option?.Invoke();
        }
        var a = await Send(false, false).ConfigureAwait(true);
        if (!a.NeedsConfirm) return a;
        return await Sure(a).ConfigureAwait(true) ? await Send(false, true).ConfigureAwait(true) : OpAnswer.Cancel;
    }
}
