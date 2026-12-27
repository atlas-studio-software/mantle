using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>A line over the list. <paramref name="SetUp"/> = with the button that sets up administrator access.</summary>
public sealed record HistoryLine(string Text, string? Tip = null, bool Bad = false, bool SetUp = false);

/// <summary>
/// The App history page: what each app has used since the record began. Windows' own history needs an administrator; without
/// one it is Mantle's own record (<see cref="AppRecord"/>), which counts CPU time only, and the page says which it is.
/// Port of Electron's ui/taskmgr/pages/apphistory.js. What the buttons do is in AppHistoryDo.cs.
/// </summary>
[TaskPage("apphistory")]
public sealed partial class AppHistoryPage : TaskPage
{
    private const string ReadName = "apphistory";
    private const double Mb = 1048576;

    /// Windows' own history, as it was last read.
    private sealed record Windows(IReadOnlyList<AppHistoryRow> Rows, double? Since, bool AllUsers, string? Basis, IReadOnlyList<string> Notes);

    private readonly Table<AppHistoryRow> _table;
    private readonly AppPaths _paths;
    private AppRecord? _own;
    private Windows? _windows;
    private string? _why;
    private int _reading;

    public AppHistoryPage() : this(new AppPaths()) { }
    public AppHistoryPage(AppPaths paths)
    {
        _paths = paths;
        _table = new Table<AppHistoryRow>(new TableSpec<AppHistoryRow>("apphistory", Columns(), r => r.Key)
        {
            SortBy = "name", SortDir = 1, Match = (r, q) => Has(r.Name, q) || Has(r.Identity, q), Note = NoteOf, Icon = r => r.Path,
        });
    }

    public override string Title => "App history";
    public override string Icon => "M2.5 8a5.5 5.5 0 1 0 1.7-4M2.4 2.6v2.6h2.6M8 5v3.2l2.2 1.4";
    public override int Order => 30;
    public override ITaskTable Table => _table;
    public override string Empty => "No data available";
    // the list of processes is what Mantle's own record is made from, so the page's state is that read's
    public override IReadOnlyList<PageRead> Reads { get; } = new[]
    {
        new PageRead(ReadName, "taskmgr.apphistory") { Road = ReadRoad.Admin, Every = TimeSpan.FromSeconds(60), Timeout = TimeSpan.FromSeconds(90), Beside = true },
    };

    private static bool Has(string s, string q) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
    /// The rows are Windows' own.
    private bool Theirs => Attached && Shell.Calls.HasAdmin && _windows is not null;

    // ------------------------------------------------------------------ what it reads

    public override void Take(string read, JsonElement result)
    {
        if (read != ReadName) return;
        var rows = new List<AppHistoryRow>();
        foreach (var r in Json.Rows(result, "rows"))
        {
            var id = Json.Str(r, "identity") ?? "";
            if ((Json.Str(r, "name") is { Length: > 0 } n ? n : id) is not { Length: > 0 } name) continue;
            rows.Add(new AppHistoryRow(name, id)
            {
                Cpu = Amount(r, "cpuTimeSec"), Net = Amount(r, "net"), Metered = Amount(r, "metered"), NonMetered = Amount(r, "nonMetered"),
                Down = Amount(r, "downloads"), Up = Amount(r, "uploads"), Tiles = Amount(r, "tiles"),
            });
        }
        var notes = result.TryGetProperty("notes", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length > 0).ToArray() : Array.Empty<string>();
        var since = DateTimeOffset.TryParse(Json.Str(result, "since"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() : (double?)null;
        _ = FindAsync(new Windows(rows, since, Json.Str(result, "scope") == "allUsers", Json.Str(result, "meteredBasis"), notes), ++_reading);
    }

    private static double? Amount(JsonElement r, string name) => Json.Num(r, name) is { } v and >= 0 ? v : null;

    private async Task FindAsync(Windows read, int turn)
    {
        var running = (World.Snap?.Procs ?? Array.Empty<TaskProc>()).Select(p => p.Path).OfType<string>().ToArray();
        IReadOnlyList<AppHistoryRow> rows;
        try { rows = await Task.Run(() => _paths.Find(read.Rows, running)).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { Shell.Host.Log($"app history: the files were not looked up ({e.GetType().Name})"); rows = read.Rows; }
        if (turn != _reading) return;
        _windows = read with { Rows = rows };
        _why = null;
        Sampled();
    }

    public override void Failed(string read, string why)
    {
        if (read != ReadName) return;
        _reading++;
        _why = why;
        _windows = null;
    }

    // ------------------------------------------------------------------ the rows

    public override void Shown(PageArg? arg) => _own = AppRecord.Read(Shell.Load(AppRecord.SaveKey), Now);

    public override void Sampled()
    {
        Record();
        var all = Shell.Settings.HistoryAllProcesses;
        var rows = Theirs ? _windows!.Rows : _own is null ? Array.Empty<AppHistoryRow>() : _own.Apps.Select(a => Own(a.Key, a.Value)).ToArray();
        _table.Update(rows.Where(r => all || r.Packaged).ToArray());
        Forget();
        Redraw();
    }

    private static AppHistoryRow Own(string id, RecordedApp a)
    {
        var file = a.Path ?? (AppRecord.IsPath(id) ? id : null);
        return new AppHistoryRow(a.Name, id)
        { Cpu = a.CpuSec, Path = file, Packaged = AppRecord.IsPackaged(file ?? id), PathWhy = file is null ? "Windows did not let Mantle see where this app's file is" : null };
    }

    /// Once a minute, from the list of processes the page has anyway. The record is read again each time: the feature's own
    /// timer adds to it too.
    private void Record()
    {
        if (_clearing || World.Old || World.Snap is not { } snap || (_own is { } mine && !mine.Due(Now))) return;
        _own = AppRecord.Read(Shell.Load(AppRecord.SaveKey), Now);
        if (!_own.Due(Now)) return;
        _own.Add(snap.Procs, Now);
        Shell.Keep(AppRecord.SaveKey, _own.Write());
    }

    // ------------------------------------------------------------------ the lines over the list

    /// "Resource usage since ...", as Windows says it.
    public HistoryLine SinceLine
    {
        get
        {
            if (!Attached) return new("");
            var who = Theirs && _windows!.AllUsers ? "for all user accounts." : Shell.Settings.HistoryAllProcesses ? "for current user and system accounts." : "for current user account.";
            var date = Day(Theirs ? _windows!.Since : _own?.Since);
            return new($"Resource usage since {date ?? Table<AppHistoryRow>.Dash} {who}",
                date is not null ? null : Theirs ? "Windows did not say when its record began" : "Mantle did not say when this record began");
        }
    }

    /// Whose record it is and what is missing from it; null = Windows' own, whole.
    public HistoryLine? SourceLine
    {
        get
        {
            if (!Attached) return null;
            if (Theirs) return _windows!.Notes.Count > 0 ? new($"Windows' App history: {string.Join("; ", _windows.Notes)}.") : null;
            var again = _own?.Trouble is { } t ? $" {char.ToUpperInvariant(t[0])}{t[1..]}." : "";
            if (Shell.Calls.HasAdmin)
                return _why is null ? new("Reading Windows' own App history (administrator access is set up)...")
                    : new($"Windows' own App history could not be read ({_why.TrimEnd('.')}), so this is Mantle's own record.{again}", Bad: true);
            var since = Day(_own?.Since) is { } d ? $", kept since {d}" : "";
            return new($"This is Mantle's own record{since}: Windows' full app history needs administrator access.{again}", Bad: again.Length > 0, SetUp: Shell.Host.SetUpAdmin is not null);
        }
    }

    private static string? Day(double? ms)
    {
        if (ms is not { } v || v is < 0 or > 253402300799000) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)v).ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    }

    // ------------------------------------------------------------------ the columns

    /// Windows writes every one of these in MB.
    private static string Size(double bytes) => bytes == 0 ? "0 MB" : (bytes / Mb).ToString("#,##0.0", CultureInfo.InvariantCulture) + " MB";

    private Column<AppHistoryRow> Bytes(string id, string title, string tip, Func<AppHistoryRow, double?> of, string own, string windows, double narrow, double width = 120, bool shown = true) =>
        new(id, title)
        {
            Tip = tip, Width = width, Narrow = narrow, Shown = shown, Value = of, Format = Size,
            Why = _ => Theirs ? windows : $"Mantle's own record does not count {own}; Windows' history (administrator access) does",
        };

    private Column<AppHistoryRow>[] Columns() => new[]
    {
        new Column<AppHistoryRow>("name", "Name") { Width = 220, Narrow = 134, Flex = true, Fixed = true, Words = r => r.Name, CellTip = r => r.Name },
        new Column<AppHistoryRow>("cpu", "CPU time")
        {
            Width = 100, Narrow = 76, Tip = "Amount of time spent by the CPU executing instructions", Value = r => r.Cpu, Format = v => Fmt.Hms(v),
            Why = _ => "Windows did not report CPU time for this app",
        },
        Bytes("net", "Network", "Amount of network activity, including downloads and uploads", r => r.Net, "network use per app", "Windows did not record network use for this app", 84),
        // on a cell Windows' own words for what it counts as metered, when it gave them
        Bytes("metered", "Metered network", "Network activity over a metered network connection", r => r.Metered, "metered network use", "Windows did not record which of its network use was metered", 114, 130)
            with { CellTip = _ => Theirs ? _windows!.Basis : null },
        Bytes("tiles", "Tile updates", "Total network usage for notifications", r => r.Tiles, "tile updates", "Windows did not record live tile or notification traffic for this app", 92)
            with { Why = _ => Theirs ? "Windows did not record live tile or notification traffic for this app" : "Windows keeps no tile-update count that apps can read" },
        Bytes("nonMetered", "Non-metered network", "Amount of network activity over a non-metered connection", r => r.NonMetered, "non-metered network use", "Windows did not record its non-metered network use", 142, 150, false),
        Bytes("downloads", "Downloads", "Downloads", r => r.Down, "downloads per app", "Windows did not record its downloads", 88, shown: false),
        Bytes("uploads", "Uploads", "Uploads", r => r.Up, "uploads per app", "Windows did not record its uploads", 88, shown: false),
    };
}
