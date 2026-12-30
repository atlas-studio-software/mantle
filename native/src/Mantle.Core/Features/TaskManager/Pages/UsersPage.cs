using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>
/// The Users page: everybody who is signed in to this PC, with their processes under them. Port of Electron's
/// ui/taskmgr/pages/users.js and of usersRows in lib/features/_taskmgr-model.js. What the buttons do is in UsersDo.cs.
/// </summary>
[TaskPage("users")]
public sealed partial class UsersPage : TaskPage
{
    private const string ReadName = "users";
    private const string
        NoCpu = "CPU use was not reported",
        NoMem = "Memory was not reported",
        NoRate = "Not measured yet (the first sample has no rate)",
        UserNet = "Network use per user needs administrator access to measure (Windows counts it per process only for administrators)",
        ProcNet = "Network use per process needs administrator access to measure (Windows counts it per process only for administrators)",
        NoFullName = "Windows did not report a full name for this account",
        NoSession = "Mantle does not read the session name yet",
        NoClient = "Mantle does not read the client name yet (it is blank for a session on this PC)";

    /// What Windows said of one session, kept between two reads.
    private sealed record Seen(int Session, string User, string? Domain, string? FullName, string? NameWhy, string? Logon, string? Status, bool Self);

    private readonly Table<UserRow> _table;
    private IReadOnlyList<Seen> _seen = Array.Empty<Seen>();
    private IReadOnlyList<UserRow> _users = Array.Empty<UserRow>();
    private string? _why;
    private bool _down;
    private string _found = "";
    // the users a search opened, to close again after it: what the person opened stays open
    private readonly HashSet<string> _opened = new(StringComparer.Ordinal);

    public UsersPage()
    {
        _table = new Table<UserRow>(new TableSpec<UserRow>("users", Columns(), r => r.Key)
        {
            SortBy = "name", SortDir = 1, CanOpen = r => r.IsUser && r.Procs.Count > 0, Children = ChildrenOf, Match = Matches, Note = NoteOf,
            Icon = r => r.Path,
        });
    }

    public override string Title => "Users";
    public override string ListWords => "Users. Up and down to choose, Right to open a user, Left to close it, the menu key for more.";
    public override string Icon => UserIcons.Page;
    public override int Order => 50;
    public override ITaskTable Table => _table;
    // a failed read is said in this page's own words (Empty); the shell has the ones for "still reading" and "too old"
    public override string? Main => Attached && Shell.ReadOf(ReadName).State == ReadState.Failed ? "" : ReadName;
    public override string Empty => _why is null ? "No signed-in users were reported." : $"Mantle could not read the signed-in users: {_why}";

    public override IReadOnlyList<PageRead> Reads { get; } = new[]
    {
        PageRead.Gpu, PageRead.Net, new PageRead(ReadName, "taskmgr.users") { Timeout = TimeSpan.FromSeconds(4) },
    };

    // ------------------------------------------------------------------ what it reads

    public override void Take(string read, JsonElement result)
    {
        if (read != ReadName) return;
        _why = null;
        var seen = new List<Seen>();
        foreach (var r in Json.Rows(result, "rows"))
        {
            if (Json.Num(r, "session") is not { } session || Json.Str(r, "user") is not { Length: > 0 } user) continue;
            seen.Add(new Seen((int)session, user, Json.Str(r, "domain"), Json.Str(r, "fullName") is { Length: > 0 } full ? full : null,
                Json.Obj(r, "why") is { } why ? Json.Str(why, "fullName") : null, Json.Str(r, "logon"), Json.Str(r, "status"), Json.Bool(r, "self") == true));
        }
        _seen = seen;
    }

    public override void Failed(string read, string why)
    {
        if (read != ReadName) return;
        _why = why;
        _seen = Array.Empty<Seen>();
    }

    // ------------------------------------------------------------------ the rows

    public override void Sampled()
    {
        var by = (World.Snap?.Procs ?? Array.Empty<TaskProc>()).ToLookup(p => p.Session);
        _users = _seen.Select(s => Person(s, by[s.Session].OrderByDescending(p => p.Pws).ThenBy(p => p.Pid).ToArray())).ToArray();
        Forget();
        _table.Update(_users);
        SearchMoved();
        Redraw();
    }

    private UserRow Person(Seen s, TaskProc[] procs)
    {
        var (gpu, engine) = GpuOf(procs);
        var known = World.Snap is not null;
        return new UserRow
        {
            Key = "u" + s.Session.ToString(CultureInfo.InvariantCulture), Session = s.Session, User = s.User, Domain = s.Domain, FullName = s.FullName, NameWhy = s.NameWhy,
            Logon = s.Logon, Status = s.Status, Self = s.Self, Procs = procs, Name = s.User,
            Cpu = World.Prev is not null && Known(World.Cpu, procs) is { } cpu ? Math.Round(Math.Min(100, cpu), 1, MidpointRounding.AwayFromZero) : null,
            Mem = known ? procs.Sum(p => (double)p.Pws) : null, Disk = World.Io is { } io ? Known(io, procs) : null,
            Net = World.Net is { } net ? procs.Select(p => p.Pid).Distinct().Sum(p => net.GetValueOrDefault(p)) : null, Gpu = gpu, Engine = engine,
        };
    }

    /// Nobody's processes use nothing; processes that were not in the sample before have no number yet, and that is not 0.
    private static double? Known(IReadOnlyDictionary<string, double> by, TaskProc[] procs) => procs.Length == 0 ? 0 : World.Known(by, procs.Select(p => p.Key));

    private UserRow Process(UserRow of, TaskProc p, int rank)
    {
        var (gpu, engine) = GpuOf(new[] { p });
        return new UserRow
        {
            Key = "p" + p.Key, Of = of, Session = of.Session, Pid = p.Pid, Created = p.Created, File = p.File, Path = p.Path, Name = TaskMgrCore.NameOf(p), Rank = rank,
            Cpu = World.Known(World.Cpu, new[] { p.Key }), Mem = p.Pws, Disk = World.Io is { } io ? World.Known(io, new[] { p.Key }) : null,
            Net = World.Net is { } net ? net.GetValueOrDefault(p.Pid) : null, Gpu = gpu, Engine = engine,
        };
    }

    private (double? Pct, string? Engine) GpuOf(IReadOnlyList<TaskProc> procs)
    {
        if (World.Gpu is not { } gpu) return (null, null);
        double sum = 0, most = -1;
        string? engine = null;
        foreach (var pid in procs.Select(p => p.Pid).Distinct())
            if (gpu.TryGetValue(pid, out var use))
            {
                sum += use.Pct;
                if (use.Pct > most) (most, engine) = (use.Pct, use.Engine);
            }
        return (World.Clamp(sum), engine);
    }

    private IReadOnlyList<UserRow> ChildrenOf(UserRow r)
    {
        _down = _table.Saved.SortDir < 0;
        SearchMoved();
        r.Kids ??= r.Procs.Select((p, i) => Process(r, p, i)).ToArray();
        // a search that found the user shows everything of theirs, one that found a process only that
        return _table.Find is { Length: > 0 } q && !Named(r, q) ? r.Kids.Where(k => Has(k, q)).ToArray() : r.Kids;
    }

    // ------------------------------------------------------------------ the search

    private static bool Has(string? s, string q) => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    private static bool Named(UserRow user, string q) => Has(user.User, q) || Has(user.FullName, q);
    private static bool Has(UserRow p, string q) => Has(p.Name, q) || Has(p.File, q) || PidText(p.Pid).Contains(q, StringComparison.Ordinal);
    private static bool Has(TaskProc p, string q) => Has(TaskMgrCore.NameOf(p), q) || Has(p.File, q) || PidText(p.Pid).Contains(q, StringComparison.Ordinal);
    private static string PidText(int pid) => pid.ToString(CultureInfo.InvariantCulture);

    private bool Matches(UserRow r, string q)
    {
        SearchMoved();
        return Named(r, q) || r.Procs.Any(p => Has(p, q));
    }

    /// Opening a row lays the table out again, so never from inside it: right after.
    private void SearchMoved()
    {
        if (!Attached || (_table.Find == _found && _found.Length == 0)) return;
        if (_table.Find == _found && !ToOpen().Any()) return;
        if (_waits) return;
        _waits = true;
        Shell.Host.Clock.Later(TimeSpan.Zero, () => { _waits = false; OpenFound(); });
    }
    private bool _waits;
    // once for each search: one the person closed again stays closed
    private readonly HashSet<string> _done = new(StringComparer.Ordinal);

    private IEnumerable<UserRow> ToOpen() => _table.Find is { Length: > 0 } q
        ? _users.Where(u => !_done.Contains(u.Key) && !Named(u, q) && u.Procs.Any(p => Has(p, q)))
        : Array.Empty<UserRow>();

    private void OpenFound()
    {
        if (_table.Find != _found)
        {
            _found = _table.Find;
            _done.Clear();
            var keep = ToOpen().Select(u => u.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in _opened.Where(k => !keep.Contains(k)).ToArray())
            {
                // not in the list now: nothing to close yet, so it waits for the next search
                if (_table[key] is not { } row) continue;
                _opened.Remove(key);
                if (row.Open) _table.Toggle(key);
            }
        }
        foreach (var u in ToOpen().ToArray())
        {
            _done.Add(u.Key);
            if (_table[u.Key] is { Open: false } && _table.Toggle(u.Key)) _opened.Add(u.Key);
        }
    }

    // ------------------------------------------------------------------ the columns

    private bool Full => Attached && Shell.Settings.FullAccountName;
    private string NameOf(UserRow u) => Full && u.FullName is { } full ? full : u.User;

    private string NameTip(UserRow r)
    {
        if (!r.IsUser) return r.File.Length > 0 ? r.File : r.Name;
        if (!Full) return r.User;
        return r.FullName is { } full ? $"{full} ({r.User})" : $"{r.User}: {r.NameWhy ?? NoFullName}";
    }

    /// What a text column sorts a process by: under any order of the users, the one with the most memory first.
    private string Placed(UserRow p) => (_down ? 99_999 - p.Rank : p.Rank).ToString("D5", CultureInfo.InvariantCulture);
    private Func<UserRow, string?> Theirs(Func<UserRow, string?> user) => r => r.IsUser ? user(r) : Placed(r);

    private static int Heat(double? v) => Fmt.Heat(v, .5, 3, 10, 25, 50);

    private Total? Sum(string label, Func<World, (double? Pct, string? Why)> of)
    {
        if (!Attached) return null;
        var (pct, why) = of(World);
        return pct is { } v ? new Total(Fmt.Pct0(v), $"{label}: {Fmt.Pct0(v)} in use", Math.Floor(v + .5) >= 80) : Total.None($"{label}: {why ?? "not measured on this PC"}");
    }

    // the kit's own words when they are a reason; ours when they only say that nobody asked yet
    private string NoNet(UserRow r) => World.NetWhy is { } why && why != World.NetNeedsAdmin && why != World.NotYet ? why : r.IsUser ? UserNet : ProcNet;
    private string NoGpu(UserRow r, string head) => World.GpuWhy is { } why && why != World.GpuElsewhere && why != World.NotYet ? $"{head}: {why}" : head;

    private Column<UserRow>[] Columns() => new[]
    {
        new Column<UserRow>("name", "User")
        {
            Width = 180, Narrow = 122, Flex = true, Fixed = true, By = Theirs(NameOf), CellTip = NameTip,
            Words = r => r.IsUser ? $"{NameOf(r)} ({r.Procs.Count.ToString(CultureInfo.InvariantCulture)})" : r.Name,
            Mark = r => r.IsUser ? new Mark(UserIcons.User, NameTip(r)) : null,
        },
        new Column<UserRow>("session", "ID")
        { Shown = false, Width = 56, Value = r => r.IsUser ? r.Session : null, Format = v => v.ToString("F0", CultureInfo.InvariantCulture), Tip = "Session ID", Why = _ => "" },
        new Column<UserRow>("sessionName", "Session") { Shown = false, Width = 100, Words = _ => null, By = Theirs(_ => null), Why = r => r.IsUser ? NoSession : "" },
        new Column<UserRow>("client", "Client name") { Shown = false, Width = 110, Words = _ => null, By = Theirs(_ => null), Why = r => r.IsUser ? NoClient : "" },
        // Windows leaves an active session blank
        new Column<UserRow>("status", "Status") { Width = 110, Narrow = 92, Words = r => r.Status ?? "", By = Theirs(r => r.Status ?? "") },
        new Column<UserRow>("cpu", "CPU")
        { Width = 76, Narrow = 56, Value = r => r.Cpu, Format = v => Fmt.Pct(v), Heat = r => Heat(r.Cpu), Why = _ => NoCpu, Total = () => Sum("CPU", w => (w.CpuTotal, World.NotYet)) },
        new Column<UserRow>("mem", "Memory")
        {
            Width = 100, Narrow = 84, Tip = "Memory (active private working set)", Value = r => r.Mem, Format = v => Fmt.Mb(v), Why = _ => NoMem,
            Heat = r => r.IsUser ? Fmt.Heat(r.Mem / 1048576, 500, 1500, 4000, 9000, 16000) : Fmt.Heat(r.Mem / 1048576, 50, 150, 400, 900, 1600),
            Total = () => Sum("Memory", w => (w.Mem?.Pct, World.NotYet)),
        },
        new Column<UserRow>("disk", "Disk")
        {
            Width = 84, Narrow = 70, Value = r => r.Disk, Format = v => Fmt.Rate(v), Heat = r => Fmt.Heat(r.Disk / 1048576, .1, 1, 5, 20, 60), Why = _ => NoRate,
            Total = () => Sum("Disk", w => (w.DiskTotal, w.DiskWhy)),
        },
        new Column<UserRow>("net", "Network")
        {
            Width = 88, Narrow = 76, Value = r => r.Net, Format = v => Fmt.Mbps(v), Heat = r => Fmt.Heat(r.Net * 8 / 1e6, .1, 1, 5, 25, 100), Why = NoNet,
            Total = () => Sum("Network", w => (w.NetTotal, w.NetTotalWhy)),
        },
        new Column<UserRow>("gpu", "GPU")
        {
            Shown = false, Width = 70, Value = r => r.Gpu, Format = v => Fmt.Pct(v), Heat = r => Heat(r.Gpu),
            Why = r => NoGpu(r, r.IsUser ? "GPU use per user was not measured" : "GPU use for this process was not measured"),
            Total = () => Sum("GPU", w => (w.GpuTotal, w.GpuWhy)),
        },
        new Column<UserRow>("gpuEngine", "GPU engine")
        {
            Shown = false, Width = 110, Words = r => r.Engine, By = Theirs(r => r.Engine),
            Why = r => NoGpu(r, r.IsUser ? "GPU engine per user was not reported" : "GPU engine for this process was not reported"),
        },
    };
}
