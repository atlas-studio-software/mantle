using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>How the last start, stop or restart of a service ended: it goes on after the helper program answered.</summary>
public sealed record ServiceEnd(string Op, bool Ok, string? Reason, bool NeedsAdmin, double At);

public sealed record ServiceRow(string Name)
{
    public string? Display { get; init; }
    public string? About { get; init; }
    public int? Pid { get; init; }
    public string? Status { get; init; }
    public string? Group { get; init; }
    public bool? CanStop { get; init; }
    public ServiceEnd? Last { get; init; }

    public string Key => KeyOf(Name);
    public bool Stopped => Is("stopped");
    public bool Running => Is("running") || Is("paused");
    /// On its way from one state to another.
    public bool Between => Status is { } s && Ways.Any(w => s.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] Ways = { "pending", "starting", "stopping", "continu", "pausing" };
    private bool Is(string what) => string.Equals(Status, what, StringComparison.OrdinalIgnoreCase);

    public static string KeyOf(string name) => "v" + name;

    public static ServiceRow? Read(JsonElement o)
    {
        if (Json.Str(o, "name") is not { } name) return null;
        ServiceEnd? last = null;
        if (Json.Obj(o, "lastOp") is { } l && Json.Str(l, "op") is { } op)
            last = new ServiceEnd(op, Json.Bool(l, "ok") != false, Json.Str(l, "reason"), Json.Bool(l, "needsAdmin") == true, Json.Num(l, "at") ?? 0);
        return new ServiceRow(name)
        {
            Display = Json.Str(o, "display"), About = Json.Str(o, "desc"), Pid = Json.Num(o, "pid") is { } p and > 0 ? (int)p : null,
            Status = Json.Str(o, "status"), Group = Json.Str(o, "group"), CanStop = Json.Bool(o, "canStop"), Last = last,
        };
    }
}

/// <summary>Task Manager's Services page: every service of this PC, its process, its state, and start, stop and restart.</summary>
[TaskPage("services")]
public sealed partial class ServicesPage : TaskPage
{
    private const string ListName = "services", WantNote = "services-want";
    private const string NoPidStopped = "Not running, so it has no process", NoPid = "Windows did not say which process runs it";
    private const string NoStatus = "Windows did not report its status";

    private readonly Table<ServiceRow> _table;
    private readonly SysSays _says;
    private IReadOnlyList<ServiceRow> _rows = Array.Empty<ServiceRow>();

    // arriving from Details with the names of the services in a process
    private readonly HashSet<string> _marked = new(StringComparer.OrdinalIgnoreCase);
    private bool _want, _choosing;
    private int _missed;
    private string? _chose;

    public ServicesPage()
    {
        _table = new Table<ServiceRow>(new TableSpec<ServiceRow>("services", new Column<ServiceRow>[]
        {
            new("name", "Name")
            {
                Width = 160, Flex = true, Fixed = true, Words = r => r.Name,
                Mark = r => _marked.Contains(r.Name) ? new Mark(SysIcons.Arrow, "Runs in the process you came from") : null,
            },
            new("pid", "PID")
            {
                Width = 70, Value = r => r.Pid, Format = v => ((long)v).ToString(CultureInfo.InvariantCulture), Why = WhyNoPid,
            },
            new("desc", "Description")
            {
                Width = 300, Narrow = 180, Words = r => r.Display, CellTip = r => r.About ?? r.Display, Why = _ => "Windows did not report its display name",
            },
            new("status", "Status") { Width = 96, Words = r => r.Status, Why = _ => NoStatus },
            new("group", "Group")
            {
                Width = 200, Narrow = 120, Words = r => r.Group,
                Why = _ => "Not in a shared service host group (it runs in its own process), or Windows did not say",
            },
        }, r => r.Key)
        {
            SortBy = "name", SortDir = 1, Note = NoteOf,
            Match = (r, q) => Has(r.Name, q) || Has(r.Display, q) || Has(r.Pid?.ToString(CultureInfo.InvariantCulture), q),
        });
        _table.Changed += _ => Unmark();
        _says = new SysSays(() => Shell, k => _table[k] is not null, () => { _table.Again(); Redraw(); });
    }

    private static bool Has(string? text, string q) => text?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    private static string WhyNoPid(ServiceRow r) => r.Stopped ? NoPidStopped : NoPid;

    public override string Title => "Services";
    public override string Icon => "M3 5.2h2.3a1.4 1.4 0 1 1 2.6 0h2.3v2.3a1.4 1.4 0 1 1 0 2.6v2.4H7.9a1.4 1.4 0 1 0-2.6 0H3z";
    public override int Order => 70;
    public override ITaskTable? Table => _table;
    public override string Empty => "No services were reported.";
    public override string? Main => ListName;

    public override IReadOnlyList<PageRead> Reads { get; } = new[]
    {
        new PageRead(ListName, "taskmgr.services")
        {
            Every = TimeSpan.FromSeconds(3), Timeout = TimeSpan.FromSeconds(8), Beside = true,
            Args = fresh => fresh ? new JsonObject { ["fresh"] = true } : new JsonObject(),
        },
    };

    public override void Shown(PageArg? arg)
    {
        Shell.SetNote(WantNote, null);
        _marked.Clear();
        (_chose, _missed) = (null, 0);
        foreach (var n in (arg?.Text ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) _marked.Add(n);
        _want = _marked.Count > 0;
        _table.Rewrite();
    }

    public override void Hidden()
    {
        Shell.SetNote(WantNote, null);
        _marked.Clear();
        _want = false;
    }

    public override void Take(string read, JsonElement result)
    {
        if (read != ListName) return;
        _rows = Json.Rows(result, "rows").Select(ServiceRow.Read).OfType<ServiceRow>().DistinctBy(r => r.Key).ToArray();
        _table.Update(_rows);
        Find();
        Redraw();
    }

    // ------------------------------------------------------------------ arriving with names

    /// Chooses the first of the services it was sent here for, once the list was read for this visit.
    private void Find()
    {
        if (_marked.Count == 0) return;
        if (!_want) { if (_table.Selected is not null) return; _want = true; }
        if (First() is null && Shell.Search.Length > 0 && _rows.Any(r => _marked.Contains(r.Name))) Shell.SetSearch("");
        if (First() is { } key)
        {
            _choosing = true;
            try { _table.Select(key); }
            finally { _choosing = false; }
            (_chose, _want, _missed) = (key, false, 0);
            return;
        }
        if (_rows.Count == 0 || ++_missed < 3) return;
        Shell.SetNote(WantNote, $"{string.Join(", ", _marked)} {(_marked.Count == 1 ? "is" : "are")} not in the list of services.");
        _marked.Clear();
        (_want, _missed) = (false, 0);
    }

    private string? First() => _table.Rows.FirstOrDefault(i => i.Row is { } r && _marked.Contains(r.Name))?.Key;

    /// Choosing another service: the marks have done their work.
    private void Unmark()
    {
        if (_choosing || _want || _marked.Count == 0 || _table.Selected is not { } now || now.Key == _chose) return;
        _marked.Clear();
        _table.Rewrite();
    }
}

/// The pictures of the Services and the Startup apps page (16x16).
internal static class SysIcons
{
    public const string
        Play = "M5 3.2v9.6L12.6 8z",
        Stop = "M5.2 4h5.6A1.2 1.2 0 0 1 12 5.2v5.6a1.2 1.2 0 0 1-1.2 1.2H5.2A1.2 1.2 0 0 1 4 10.8V5.2A1.2 1.2 0 0 1 5.2 4z",
        Open = "M9 2.5h4.5V7 M13.5 2.5 7.5 8.5 M11.5 9.5v3a1 1 0 0 1-1 1h-7a1 1 0 0 1-1-1v-7a1 1 0 0 1 1-1h3",
        Enable = "M8 2.4a5.6 5.6 0 1 1 0 11.2A5.6 5.6 0 0 1 8 2.4z M5.4 8.2 7.2 10l3.4-3.8",
        Disable = "M8 2.4a5.6 5.6 0 1 1 0 11.2A5.6 5.6 0 0 1 8 2.4z M4.1 11.9 11.9 4.1",
        Props = "M4.5 2.5h7a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-7a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2z M5.5 6h5 M5.5 8.5h5 M5.5 11h3",
        Arrow = "M3 8h9 M8.5 4.5 12 8l-3.5 3.5";
}
