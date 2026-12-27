using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

public sealed partial class TaskShell
{
    /// <summary>Does something to the PC, with its questions first, and reads everything again after it. A page hands the
    /// answer back from <see cref="TaskPage.DoAsync"/> and the shell says it.</summary>
    public async ValueTask<OpAnswer> OpAsync(Op op)
    {
        var a = await Calls.DoAsync(op, Asks).ConfigureAwait(true);
        if (a.Ok && !a.DryRun) _ = RefreshAsync();
        if (!a.Ok && !a.NeedsAdmin && !a.Cancelled && op.Head is { } head) a = a with { Reason = $"{head}: {a.Reason ?? MutedWords}" };
        return a;
    }

    /// The same for a process, which has to be the same one still: <see cref="TaskCalls.Gone"/> otherwise.
    public ValueTask<OpAnswer> OpOnAsync(string verb, int pid, string? created, JsonObject? more = null, Func<Op, Op>? with = null)
    {
        if (World.Find(pid, created) is not { } p) return new(OpAnswer.No(TaskCalls.Gone));
        var op = Op.On(verb, p.Pid, p.Created, more);
        return OpAsync(with is null ? op : with(op));
    }

    /// Something outside Mantle: a web page, a folder, a program of Windows', the clipboard.
    public async ValueTask<OpAnswer> OutsideAsync(Outside what, string arg, string head)
    {
        if (Test) return new OpAnswer(true, "Test Mantle: nothing was opened.") { DryRun = true };
        // the person's file window is Mantle Files; File Explorer only when Files is off or did not open, and that is said
        string? files = null;
        if (what == Outside.Reveal && Host.InFiles is { } inFiles)
        {
            files = await WhyAsync(() => inFiles(arg)).ConfigureAwait(true);
            if (files is null) return OpAnswer.Yes;
            if (files != TaskShellHost.FilesOff) files = $"Mantle Files did not open ({files})";
        }
        var why = await WhyAsync(() => Host.Open(what, arg)).ConfigureAwait(true);
        if (why is null) return files is null ? OpAnswer.Yes : new OpAnswer(true, $"{files}, so it opened in File Explorer.") { Aside = true };
        return OpAnswer.No(files is null ? $"{head}: {why}" : $"{files}, and File Explorer did not open either ({why}).");
    }

    private static async ValueTask<string?> WhyAsync(Func<ValueTask<string?>> go)
    {
        try { return await go().ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { return PlatformWords.Why(e); }
    }

    public ValueTask<OpAnswer> WindowsAsync() => OutsideAsync(Outside.Run, TaskMgrFeature.WindowsTaskMgrExe, "Windows Task Manager did not open");

    private async ValueTask<OpAnswer> SetUpAsync()
    {
        if (Test) return new OpAnswer(true, "Test Mantle: administrator access is not set up here.") { DryRun = true };
        if (Host.SetUpAdmin is not { } setUp) return OpAnswer.No(TaskCalls.NoCommand(SetUpDo));
        var a = await setUp().ConfigureAwait(true);
        if (a.Ok) _ = RefreshAsync();
        return a.Ok || a.Cancelled ? a : a with { NeedsAdmin = false, Reason = $"Administrator access was not set up: {a.Reason ?? MutedWords}" };
    }

    // ------------------------------------------------------------------ Run new task

    private async ValueTask<OpAnswer> RunNewAsync()
    {
        if (Asks.Now?.Question.Body is RunTaskBody) return OpAnswer.Yes;
        var body = new RunTaskBody(this, RunTaskBody.Read(Host.Load("runHistory")));
        var a = await Asks.AskAsync(new Question(RunTaskBody.Heading, RunTaskBody.Words) { Body = body }).ConfigureAwait(true);
        if (!a.Yes) return OpAnswer.Cancel;
        return body.Would is { } would ? new OpAnswer(true, would) { DryRun = true } : OpAnswer.Yes;
    }

    internal async ValueTask<OpAnswer> RunLineAsync(string line, bool admin)
    {
        line = line.Trim();
        if (line.Length == 0) return OpAnswer.No(RunTaskBody.Blank);
        if (line.Length > RunTaskBody.MaxLine) return OpAnswer.No(RunTaskBody.TooLong);
        var args = new JsonObject { ["line"] = line, ["admin"] = admin };
        if (Test) args["dryRun"] = true;
        // administrator rights come from Windows' own prompt here, never from the administrator helper
        var a = await Calls.AskAsync("taskmgr.runtask", args, TimeSpan.FromSeconds(60), retry: false).ConfigureAwait(true);
        if (!a.Ok) return a;
        Keep("runHistory", RunTaskBody.Write(RunTaskBody.Add(RunTaskBody.Read(Host.Load("runHistory")), line)));
        if (!a.DryRun && !Test) _ = RefreshAsync();
        return Test ? a with { DryRun = true } : a;
    }
}
