using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>
/// The Processes page: one row per app with its processes and windows under it, in Windows' three groups.
/// Port of Electron's ui/taskmgr/pages/processes.js and the row half of lib/features/_taskmgr-model.js. What the buttons
/// do is in ProcessesDo.cs.
/// </summary>
[TaskPage("processes")]
public sealed partial class ProcessesPage : TaskPage
{
    private const string ExtraName = "extra", WindowsName = "windows";
    private const string
        NoPower = "Windows' power estimate comes from its energy estimation engine, which apps cannot read",
        ChildPower = "Mantle reads power use for the whole app (its row above), not for each of its processes",
        ChildPublisher = "Mantle reads the publisher for the whole app (its row above), not for each of its processes",
        ChildCmdline = "Mantle reads the command line of the app's main process only (its row above)",
        NoPublisher = "Windows did not report a publisher for this file",
        NoCmdline = "Windows did not let Mantle read its command line",
        NoRate = "the first sample has no rate yet",
        JustStarted = "not measured yet: it takes two samples of a program to know its CPU use",
        DiskPercent = "Disk as a percent is not shown: Windows does not report how much of the disk one process uses, only its MB/s",
        NetPercent = "Network as a percent is not shown: the link speed per process is not measured, only its Mbps",
        MemPercent = "Total memory was not reported, so no percent can be worked out";

    private readonly Table<ProcRow> _table;
    private IReadOnlyList<ProcRow> _apps = Array.Empty<ProcRow>();
    private Dictionary<string, TaskProc> _live = new();
    private Dictionary<string, ProcExtra> _extra = new();
    private Dictionary<int, List<ProcWindow>> _windows = new();
    private string? _extraWhy = World.NotYet;
    private bool _windowsRead;
    private bool _grouped = true, _showSuspended = true, _showEfficiency = true;
    private bool _memPercent, _diskPercent, _netPercent;
    private PageArg? _want;

    public ProcessesPage()
    {
        _table = new Table<ProcRow>(new TableSpec<ProcRow>("processes", Columns(), r => r.Key)
        {
            SortBy = "mem", SortDir = -1, CanOpen = r => r.CanOpen, Children = ChildrenOf, Match = Matches, Note = NoteOf,
            HeadMenu = () => new[] { ValuesMenu() }, Icon = r => r.Path, Lit = r => r.Hung,
        });
        _table.Opened += (r, open) => { if (open && r.Windows > 0 && Attached) _ = Shell.RefreshAsync(); };
    }

    public override string Title => "Processes";
    public override string ListWords => "Processes. Up and down to choose, Right to open an app, Left to close it, Delete to end the task, the menu key for more.";
    public override string Icon => ProcIcons.Page;
    public override int Order => 10;
    public override ITaskTable Table => _table;
    public override string Empty => "Reading running apps...";

    /// The last few outcomes, newest first, for the strip over the list.
    public IReadOnlyList<(string Text, bool Ok)> Recent =>
        Attached ? World.Acts.Recent.Take(3).Select(r => ($"{r.Name}: {r.Text}", r.Ok)).ToArray() : Array.Empty<(string, bool)>();

    public override IReadOnlyList<PageRead> Reads => _reads ??= new[]
    {
        PageRead.Gpu, PageRead.Net,
        new PageRead(ExtraName, "taskmgr.procextra") { AfterList = true, Timeout = TimeSpan.FromSeconds(4), Args = _ => ExtraArgs() },
        new PageRead(WindowsName, "layouts.windows") { AfterList = true, Timeout = TimeSpan.FromSeconds(4), Args = _ => AnyWindowsOpen() ? new JsonObject() : null },
    };
    private PageRead[]? _reads;

    protected override void Made()
    {
        _grouped = Flag(Shell.Load("proc.group")) ?? true;
        if (Shell.Load("proc.status2") is JsonObject s) (_showSuspended, _showEfficiency) = (Flag(s["susp"]) ?? true, Flag(s["eff"]) ?? true);
        else if (Word(Shell.Load("proc.status")) is { } was) (_showSuspended, _showEfficiency) = (was == "suspended", was == "efficiency");
        if (Shell.Load("proc.res") is JsonObject r)
            (_memPercent, _diskPercent, _netPercent) = (Word(r["mem"]) == "percents", Word(r["disk"]) == "percents", Word(r["net"]) == "percents");
    }

    private static bool? Flag(JsonNode? n) => n?.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    private static string? Word(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;

    // ------------------------------------------------------------------ what it reads

    private JsonObject? ExtraArgs()
    {
        var procs = new JsonArray();
        foreach (var g in World.Built.Groups)
            foreach (var (pid, created) in g.Procs)
                if (procs.Count < 4096) procs.Add((JsonNode?)new JsonObject { ["pid"] = pid, ["created"] = created });
        return procs.Count == 0 ? null : new JsonObject { ["procs"] = procs };
    }

    private bool AnyWindowsOpen()
    {
        foreach (var it in _table.Items)
            if (it is TableItem<ProcRow> { Open: true, Row: { Windows: > 0 } }) return true;
        return false;
    }

    public override void Take(string read, JsonElement result)
    {
        if (read == ExtraName)
        {
            _extraWhy = null;
            _extra = new Dictionary<string, ProcExtra>(StringComparer.Ordinal);
            foreach (var r in Json.Rows(result, "rows"))
                if (Json.Num(r, "pid") is { } pid)
                    _extra[$"{(int)pid}|{Json.Str(r, "created")}"] = new ProcExtra(Json.Bool(r, "efficiency"), Said(r, "publisher"), Said(r, "cmdline"));
        }
        else if (read == WindowsName)
        {
            _windowsRead = true;
            _windows = WindowsBy(result);
        }

        static string? Said(JsonElement r, string name) => Json.Str(r, name) is { } s && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    public override void Failed(string read, string why)
    {
        if (read == ExtraName) { _extraWhy = why; _extra.Clear(); }
        // no titles, then: the row falls back to the title it has
        else if (read == WindowsName) { _windowsRead = true; _windows.Clear(); }
    }

    private static Dictionary<int, List<ProcWindow>> WindowsBy(JsonElement result)
    {
        var by = new Dictionary<int, List<ProcWindow>>();
        foreach (var w in Json.Rows(result, "windows"))
        {
            if (Handle(w) is not { } hwnd) continue;
            var it = new ProcWindow(hwnd, (Json.Str(w, "title") ?? "").Trim(), Json.Str(w, "state"));
            int pid = (int)(Json.Num(w, "pid") ?? 0), app = (int)(Json.Num(w, "appPid") ?? 0);
            Put(pid, it);
            if (app != pid) Put(app, it);
        }
        return by;

        void Put(int pid, ProcWindow it)
        {
            if (pid <= 0) return;
            if (!by.TryGetValue(pid, out var list)) by[pid] = list = new List<ProcWindow>();
            list.Add(it);
        }
    }

    private static string? Handle(JsonElement w) => w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("hwnd", out var h) ? null : h.ValueKind switch
    {
        JsonValueKind.String => h.GetString() is { Length: > 0 } s && s != "0" ? s : null,
        JsonValueKind.Number => h.GetRawText() is var n && n != "0" ? n : null,
        _ => null,
    };

    // ------------------------------------------------------------------ the rows

    public override void Sampled()
    {
        _live = new Dictionary<string, TaskProc>(StringComparer.Ordinal);
        foreach (var p in World.Snap?.Procs ?? Array.Empty<TaskProc>()) _live[p.Key] = p;
        _apps = World.Built.Groups.Select(AppRow).Concat(JustClosed()).ToArray();
        _table.Update(Grouped());
        if (_want is { } want && World.Snap is not null && !World.Old) { _want = null; Find(want); }
        Redraw();
    }

    /// The apps a Close or Force close ended a moment ago: gone from Windows' list, in this one until their line was read.
    private List<ProcRow> JustClosed()
    {
        var running = new HashSet<string>(World.Built.Groups.Select(g => g.Key), StringComparer.Ordinal);
        var some = new List<ProcRow>();
        foreach (var r in _apps)
        {
            if (running.Contains(r.Key) || !SaysClosed(r)) continue;
            if (!r.Closed)
            {
                r.Closed = true;
                Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(ClosedMs + 50), Leave);
            }
            some.Add(r);
        }
        return some;
    }

    private bool SaysClosed(ProcRow r) => World.Acts.StateOf(r.Key) is { State: "closed" } s && Now - s.At <= ClosedMs;

    private void Leave()
    {
        if (!Attached || _apps.All(r => !r.Closed || SaysClosed(r))) return;
        _apps = _apps.Where(r => !r.Closed || SaysClosed(r)).ToArray();
        _table.Update(Grouped());
        Redraw();
    }

    private IReadOnlyList<RowGroup<ProcRow>> Grouped()
    {
        if (!_grouped) return new[] { new RowGroup<ProcRow>("all", null, _apps) };
        return new[]
        {
            new RowGroup<ProcRow>("apps", "Apps", _apps.Where(r => r.Group is not ("background" or "windows")).ToArray()),
            new RowGroup<ProcRow>("background", "Background processes", _apps.Where(r => r.Group == "background").ToArray()),
            new RowGroup<ProcRow>("windows", "Windows processes", _apps.Where(r => r.Group == "windows").ToArray()),
        };
    }

    private ProcRow AppRow(TaskGroup g)
    {
        // a member that exited while the list was read is left out of the sums
        var live = g.Procs.Select(p => $"{p.Pid}|{p.Created}").Where(_live.ContainsKey).ToArray();
        var extras = live.Select(k => _extra.GetValueOrDefault(k)).ToArray();
        var root = _extra.GetValueOrDefault(g.Key) ?? extras.FirstOrDefault();
        var known = extras.Where(e => e?.Efficiency is not null).ToArray();
        var (gpu, engine) = GpuOf(g.Procs.Select(p => p.Pid));
        return new ProcRow
        {
            Kind = ProcKind.App, Key = g.Key, App = g, Pid = g.Root, Created = g.Created, Name = g.Name, File = g.File, Title = g.Title, Path = g.Path,
            Windows = g.Windows, Mem = g.Mem, Cpu = CpuOf(live), Disk = DiskOf(live), Net = NetOf(g.Procs.Select(p => p.Pid)), Gpu = gpu, Engine = engine,
            Hung = g.Hung, Suspended = live.Length > 0 && live.All(k => _live[k].Suspended),
            Efficiency = known.Length == 0 ? null : known.All(e => e!.Efficiency == true),
            Publisher = root?.Publisher ?? extras.FirstOrDefault(e => e?.Publisher is not null)?.Publisher, Cmdline = root?.Cmdline,
        };
    }

    private ProcRow ChildRow(ProcRow app, TaskMember m)
    {
        var key = $"{m.Pid}|{m.Created}";
        var p = _live.GetValueOrDefault(key);
        var (gpu, engine) = GpuOf(new[] { m.Pid });
        return new ProcRow
        {
            Kind = ProcKind.Child, Key = "p" + key, App = app.App, Parent = app, Pid = m.Pid, Created = m.Created, File = m.File, Windows = m.Windows,
            Name = p is null ? m.File : TaskMgrCore.NameOf(p), Title = p?.Title, Path = p?.Path, Mem = m.Mem, Cpu = CpuOf(new[] { key }),
            Disk = DiskOf(new[] { key }), Net = NetOf(new[] { m.Pid }), Gpu = gpu, Engine = engine,
            Hung = p is { Hung: > 0, Windows: > 0 } && p.Hung >= p.Windows, Suspended = p?.Suspended == true,
            Efficiency = _extra.GetValueOrDefault(key)?.Efficiency,
        };
    }

    /// The titled windows of one process; its own title when Windows' list does not have it.
    private IReadOnlyList<ProcRow>? WindowRows(ProcRow of)
    {
        var pids = of.Top ? of.App.Procs.Select(p => p.Pid) : new[] { of.Pid };
        var found = pids.SelectMany(p => _windows.GetValueOrDefault(p) ?? new List<ProcWindow>()).Where(w => w.Title.Length > 0).DistinctBy(w => w.Hwnd).ToArray();
        if (found.Length > 0) return found.Select(w => One(w.Hwnd, w.Title, w)).ToArray();
        if (!_windowsRead) return null;
        return string.IsNullOrWhiteSpace(of.Title) ? Array.Empty<ProcRow>() : new[] { One("0", of.Title, null) };

        ProcRow One(string hwnd, string title, ProcWindow? w) => new()
        {
            Kind = ProcKind.Window, Key = $"w{of.Pid}:{hwnd}", App = of.App, Parent = of, Pid = of.Pid, Created = of.Created, Name = title, File = of.File, Path = of.Path, Window = w,
        };
    }

    private IReadOnlyList<ProcRow>? ChildrenOf(ProcRow r) =>
        r.Kids ??= r.Several ? r.App.Members.Select(m => ChildRow(r, m)).ToArray() : WindowRows(r);

    /// A process that was not in the sample before has no CPU use yet, and that is not 0.
    private double? CpuOf(IReadOnlyList<string> keys) => World.Known(World.Cpu, keys) is { } sum ? Math.Round(World.Clamp(sum), 1, MidpointRounding.AwayFromZero) : null;

    private double? DiskOf(IReadOnlyList<string> keys) => World.Io is { } io ? World.Known(io, keys) : null;

    private double? NetOf(IEnumerable<int> pids) => World.Net is { } net ? Math.Round(pids.Distinct().Sum(p => net.GetValueOrDefault(p)), MidpointRounding.AwayFromZero) : null;

    private (double? Pct, string? Engine) GpuOf(IEnumerable<int> pids)
    {
        if (World.Gpu is not { } gpu) return (null, null);
        double sum = 0, most = -1;
        string? engine = null;
        foreach (var pid in pids.Distinct())
            if (gpu.TryGetValue(pid, out var use))
            {
                sum += use.Pct;
                if (use.Pct > most) (most, engine) = (use.Pct, use.Engine);
            }
        return (World.Clamp(sum), engine);
    }

    private bool Matches(ProcRow r, string q)
    {
        bool Has(string? s) => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
        bool Pid(int pid) => pid.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal);
        if (Has(r.Name) || Has(r.File) || Has(r.Title) || Has(r.Publisher) || Pid(r.Pid)) return true;
        foreach (var m in r.App.Members)
        {
            if (Has(m.File) || Pid(m.Pid)) return true;
            if (_live.GetValueOrDefault($"{m.Pid}|{m.Created}") is { } p && (Has(p.Desc) || Has(p.Title))) return true;
            if (_windows.TryGetValue(m.Pid, out var own) && own.Any(w => Has(w.Title))) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ the columns

    private static bool IsWindow(ProcRow r) => r.Kind == ProcKind.Window;
    private static bool IsChild(ProcRow r) => r.Kind == ProcKind.Child;
    private static Func<ProcRow, string?> Blank(Func<ProcRow, string?> why) => r => IsWindow(r) ? "" : why(r);
    private string? ExtraWhy(ProcRow r, string child, string none) => IsChild(r) ? child : _extraWhy ?? none;

    private string StatusOf(ProcRow r) => r.Hung ? "Not responding" : _showSuspended && r.Suspended ? "Suspended" : _showEfficiency && r.Efficiency == true ? "Efficiency mode" : "";

    private static string NameTip(ProcRow r)
    {
        // a one-process app with windows shows its title on the row under it
        var title = r.Title is { Length: > 0 } t && !(r.Top && !r.Several && r.Windows > 0) ? " · " + t : "";
        return r.Name + title;
    }

    private static int CpuHeat(double? v) => Fmt.Heat(v, .5, 3, 10, 25, 50);
    private static int MbHeat(double? bytes, params ReadOnlySpan<double> steps) => Fmt.Heat(bytes / 1048576, steps);

    private Total Sum(string label, double? pct, string? why) => pct is { } v
        ? new Total(Fmt.Pct0(v), $"{label}: {Fmt.Pct0(v)} in use", Math.Floor(v + .5) >= 80)
        : Total.None($"{label}: {why ?? "not measured on this PC"}");

    private Column<ProcRow>[] Columns() => new[]
    {
        new Column<ProcRow>("name", "Name")
        {
            Width = 180, Narrow = 134, Flex = true, Fixed = true, Words = r => r.Label, By = r => r.Name, CellTip = NameTip,
            Mark = r => r.Top && r.App.Protected is { } why ? new Mark(ProcIcons.Lock, why) : null,
        },
        new Column<ProcRow>("type", "Type")
        {
            Shown = false, Width = 140, Why = r => r.Top ? "Mantle did not say which group this row is in" : "",
            Words = r => !r.Top ? null : r.Group switch { "app" or "mantle" => "App", "background" => "Background process", "windows" => "Windows process", _ => null },
        },
        new Column<ProcRow>("status", "Status")
        {
            Width = 110, Narrow = 80, Words = r => r.Hung ? "Not responding" : "", By = StatusOf,
            Mark = r => IsWindow(r) ? null : StatusOf(r) switch
            {
                "Suspended" => new Mark(ProcIcons.Pause, "This process is suspended"),
                "Efficiency mode" => new Mark(ProcIcons.Leaf, "This process is running in Efficiency mode"),
                _ => null,
            },
        },
        new Column<ProcRow>("publisher", "Publisher")
        { Shown = false, Width = 170, Words = r => IsWindow(r) ? null : r.Publisher, Why = Blank(r => ExtraWhy(r, ChildPublisher, NoPublisher)) },
        new Column<ProcRow>("pid", "PID")
        {
            Shown = false, Width = 70, Value = r => IsWindow(r) || r.Several ? null : r.Pid, Format = v => v.ToString("F0", System.Globalization.CultureInfo.InvariantCulture),
            Tip = "Process ID. An app of several processes has no single PID: expand it to see each one", Why = _ => "",
        },
        new Column<ProcRow>("processName", "Process name") { Shown = false, Width = 150, Words = r => IsWindow(r) ? null : r.File, Why = Blank(_ => "Windows did not report a file name") },
        new Column<ProcRow>("cmdline", "Command line")
        { Shown = false, Width = 280, Words = r => IsWindow(r) ? null : r.Cmdline, CellTip = r => r.Cmdline, Why = Blank(r => ExtraWhy(r, ChildCmdline, NoCmdline)) },
        new Column<ProcRow>("cpu", "CPU")
        { Width = 76, Narrow = 56, Value = r => r.Cpu, Format = v => Fmt.Pct(v), Heat = r => CpuHeat(r.Cpu), Total = () => Attached ? Sum("CPU", World.CpuTotal, World.NotYet) : null, Why = Blank(_ => World.Cpu.Count == 0 ? World.NotYet : JustStarted) },
        new Column<ProcRow>("mem", "Memory")
        {
            Width = 100, Narrow = 84, Tip = "Memory (active private working set)", Value = r => r.Mem, Heat = r => MbHeat(r.Mem, 50, 150, 400, 900, 1600),
            Format = v => !_memPercent ? Fmt.Mb(v) : World.Mem is { Total: > 0 } m ? Fmt.Pct(100 * v / m.Total) : null,
            Why = Blank(_ => _memPercent ? MemPercent : World.NotYet), Total = () => Attached ? Sum("Memory", World.Mem?.Pct, World.NotYet) : null,
        },
        new Column<ProcRow>("disk", "Disk")
        {
            Width = 84, Narrow = 70, Value = r => r.Disk, Heat = r => _diskPercent ? 0 : MbHeat(r.Disk, .1, 1, 5, 20, 60), Format = v => _diskPercent ? null : Fmt.Rate(v),
            Why = Blank(_ => _diskPercent ? DiskPercent : World.Io is null ? NoRate : "Windows did not report how much of the disk it uses"),
            Total = () => Attached ? Sum("Disk", World.DiskTotal, World.DiskWhy) : null,
        },
        new Column<ProcRow>("net", "Network")
        {
            Width = 88, Narrow = 76, Value = r => r.Net, Heat = r => _netPercent ? 0 : Fmt.Heat(r.Net * 8 / 1e6, .1, 1, 5, 25, 100), Format = v => _netPercent ? null : Fmt.Mbps(v),
            Why = Blank(_ => _netPercent ? NetPercent : World.NetWhy ?? World.NotYet), Total = () => Attached ? Sum("Network", World.NetTotal, World.NetTotalWhy) : null,
        },
        new Column<ProcRow>("gpu", "GPU")
        {
            Shown = false, Width = 70, Value = r => r.Gpu, Format = v => Fmt.Pct(v), Heat = r => CpuHeat(r.Gpu), Why = Blank(_ => NoGpu()),
            Total = () => Attached ? Sum("GPU", World.GpuTotal, World.GpuWhy) : null,
        },
        new Column<ProcRow>("gpuEngine", "GPU engine") { Shown = false, Width = 120, Words = r => IsWindow(r) ? null : r.Engine, Why = r => IsWindow(r) || r.Gpu is not null ? "" : NoGpu() },
        new Column<ProcRow>("power", "Power usage") { Shown = false, Width = 110, Words = _ => null, Why = Blank(r => IsChild(r) ? ChildPower : NoPower) },
        new Column<ProcRow>("powerTrend", "Power usage trend") { Shown = false, Width = 130, Words = _ => null, Why = Blank(r => IsChild(r) ? ChildPower : NoPower) },
    };

    private string NoGpu() => World.GpuWhy ?? "GPU use per process was not measured";

    // ------------------------------------------------------------------ opened with a process

    public override void Shown(PageArg? arg)
    {
        if (arg is not { Pid: > 0 }) return;
        if (World.Snap is null || World.Old) _want = arg; else Find(arg);
    }

    /// Chooses the row of one process, opening its app when it is one of several.
    private void Find(PageArg want)
    {
        var app = _apps.FirstOrDefault(r => r.App.Procs.Any(p => p.Pid == want.Pid && (want.Created is null || p.Created == want.Created)));
        if (app is null) { Shell.Say(OpAnswer.No(TaskCalls.Gone)); return; }
        if (_table.Find.Length > 0) Shell.SetSearch("");
        if (app.Pid == want.Pid || !app.Several) { _table.Seek(app.Key); return; }
        if (_table[app.Key] is { Open: false }) _table.Toggle(app.Key);
        var child = app.App.Procs.First(p => p.Pid == want.Pid);
        _table.Seek($"{app.Key}>p{child.Pid}|{child.Created}");
    }
}
