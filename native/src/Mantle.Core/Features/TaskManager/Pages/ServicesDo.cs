using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

// Start, stop and restart, and what came of it on the row.
public sealed partial class ServicesPage
{
    private const string StartDo = "start", StopDo = "stop", RestartDo = "restart", OpenDo = "open", WebDo = "search", DetailsDo = "details";

    private sealed record OpWords(string Label, string Busy, string Done, string Head, string Past);

    private static OpWords? WordsOf(string op) => op switch
    {
        StartDo => new("Start", "Starting...", "Started", "Not started", "started"),
        StopDo => new("Stop", "Stopping...", "Stopped", "Not stopped", "stopped"),
        RestartDo => new("Restart", "Restarting...", "Restarted", "Not restarted", "restarted"),
        _ => null,
    };

    /// Null when Windows allows it now, else why not.
    private string? WhyNot(ServiceRow? r, string op)
    {
        if (r is null) return "choose a service first";
        if (_says.Busy(r.Key)) return "Mantle is still waiting for the last one";
        if (r.Between) return $"it is {r.Status!.ToLowerInvariant()}";
        if (r.Status is null) return NoStatus;
        if (op == StartDo) return r.Stopped ? null : "it is already running";
        if (!r.Running) return "it is not running";
        return r.CanStop == false ? "Windows does not let this service be stopped" : null;
    }

    private string? Off(ServiceRow? r, string op) => WhyNot(r, op) is { } why ? $"{WordsOf(op)!.Label} ({why})" : null;

    public override IReadOnlyList<PageCommand> Commands
    {
        get
        {
            var r = _table.SelectedRow;
            return new[]
            {
                new PageCommand(StartDo, "Start", SysIcons.Play) { Off = Off(r, StartDo) },
                new PageCommand(StopDo, "Stop", SysIcons.Stop) { Off = Off(r, StopDo) },
                new PageCommand(RestartDo, "Restart", ProcIcons.Restart) { Off = Off(r, RestartDo) },
                new PageCommand(OpenDo, "Open services", SysIcons.Open),
            };
        }
    }

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row)
    {
        if ((row as TableItem<ServiceRow>)?.Row is not { } r) return Array.Empty<MenuItem>();
        return new[]
        {
            new MenuItem("Start", StartDo) { Off = Off(r, StartDo) },
            new MenuItem("Stop", StopDo) { Off = Off(r, StopDo) },
            new MenuItem("Restart", RestartDo) { Off = Off(r, RestartDo) },
            MenuItem.Separator,
            new MenuItem("Open Services", OpenDo),
            new MenuItem("Search online", WebDo),
            new MenuItem("Go to details", DetailsDo) { Off = r.Pid is null ? WhyNoPid(r) : null },
        };
    }

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        // the row as it is now, not as it was when a menu was opened
        var it = row is null ? _table.Selected : _table[row.Key];
        var r = (it as TableItem<ServiceRow>)?.Row;
        switch (id)
        {
            case OpenDo:
                return await Shell.OutsideAsync(Outside.Run, Path.Combine(Environment.SystemDirectory, "services.msc"), "Services did not open").ConfigureAwait(true);
            case WebDo when r is not null:
                return await Shell.OutsideAsync(Outside.Url, SearchUrl(r.Name), "The search did not open").ConfigureAwait(true);
            case DetailsDo when r is not null:
                if (r.Pid is not { } pid) return OpAnswer.No(WhyNoPid(r));
                Shell.Go("details", new PageArg(pid, CreatedOf(pid)));
                return OpAnswer.Yes;
            case StartDo or StopDo or RestartDo:
                if (Off(r, id) is { } off) return OpAnswer.No(off);
                return await ServiceAsync(r!, id, WordsOf(id)!).ConfigureAwait(true);
        }
        return OpAnswer.No(r is null && id is WebDo or DetailsDo ? "That service is no longer in the list." : TaskCalls.NoCommand(id));
    }

    internal static string SearchUrl(string name) => "https://www.bing.com/search?q=" + Uri.EscapeDataString(name.Length > 200 ? name[..200] : name);

    private string? CreatedOf(int pid)
    {
        foreach (var p in World.Snap?.Procs ?? Array.Empty<TaskProc>()) if (p.Pid == pid) return p.Created;
        return null;
    }

    private ValueTask<OpAnswer> ServiceAsync(ServiceRow r, string op, OpWords w) => _says.DoAsync(r.Key,
        new SysOp("taskmgr.service", () => new JsonObject { ["name"] = r.Name, ["op"] = op }, TimeSpan.FromSeconds(10))
        {
            Head = w.Head, Busy = w.Busy, Done = w.Done,
            Dry = found => $"Test Mantle: {r.Name} was not {w.Past}{(found?.TrimEnd('.', ' ') is { Length: > 0 } f ? $" ({f})" : "")}.",
            // Windows is still at it when it answers: the list is read again a moment later
            After = () => Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(1500), () => { if (Shell.PageId == "services") _ = Shell.RefreshAsync(); }),
        });

    private readonly HashSet<string> _timed = new(StringComparer.Ordinal);

    /// How it ended in Windows, when that is newer than what this page said itself; else what the page said.
    private RowNote? NoteOf(ServiceRow r)
    {
        if (!Attached) return null;
        if (r.Last is not { } l || WordsOf(l.Op) is not { } w || _says.At(r.Key) >= l.At) return _says.Of(r.Key);
        if (!l.Ok) return _says.Bad(w.Head, l.Reason, l.NeedsAdmin);
        var age = _says.Now - l.At;
        if (age >= SysSays.StayMs) return null;
        if (_timed.Add($"{r.Name}|{l.At}")) _says.Later(SysSays.StayMs - age);
        return new RowNote(l.Reason ?? w.Done, NoteLook.Good);
    }
}
