using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One program that Windows starts at sign-in, or would if it were not turned off.</summary>
public sealed record StartupRow(string Item, string Name)
{
    public bool Enabled { get; init; }
    /// "Registry, this user"
    public string? Kind { get; init; }
    public string? Command { get; init; }
    public DateTimeOffset? DisabledAt { get; init; }
    public string? Path { get; init; }
    public string? Publisher { get; init; }
    public string? Impact { get; init; }
    public double? CpuMs { get; init; }
    public double? DiskIO { get; init; }
    /// Null = its file is not known, so neither is this.
    public bool? Running { get; init; }

    public string Key => "s" + Item;

    public static StartupRow? Read(JsonElement o)
    {
        if (Json.Str(o, "item") is not { } item) return null;
        return new StartupRow(item, Json.Str(o, "name") ?? item)
        {
            Enabled = Json.Bool(o, "enabled") == true, Kind = Json.Str(o, "sourceLabel") ?? Json.Str(o, "source"),
            Command = Json.Str(o, "command"), DisabledAt = Time(o, "disabledAt"),
        };
    }

    private static DateTimeOffset? Time(JsonElement o, string name)
    {
        if (Json.Num(o, name) is { } ms and > 0 and < 253402300799000) return DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
        return DateTimeOffset.TryParse(Json.Str(o, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }
}

/// <summary>
/// Task Manager's Startup apps page. The list and the switch are the helper program's <c>startup.list</c> and
/// <c>startup.set</c>, the same two that Settings &gt; Apps &gt; Startup asks, so the two pages cannot differ.
/// The file, the publisher and Windows' own measurement of each entry come beside it.
/// </summary>
[TaskPage("startup")]
public sealed partial class StartupPage : TaskPage
{
    private const string ListName = "startup", MetaName = "startupmeta", ImpactName = "startupimpact", PartNote = "startup-part";
    private const int MaxCommands = 256;

    private readonly Table<StartupRow> _table;
    private readonly SysSays _says;
    private IReadOnlyList<StartupRow> _entries = Array.Empty<StartupRow>();
    private Dictionary<string, (string? Path, string? Publisher)> _files = new(StringComparer.Ordinal);
    private Dictionary<string, (string? Impact, double? CpuMs, double? DiskIO)> _measured = new(StringComparer.Ordinal);
    private string _asked = "";
    private string? _problems, _metaWhy, _impactWhy, _publisherWhy;
    private double? _bios;
    private bool _metaRead, _measureRead;
    private string _sent = "";
    private double _sentAt;

    public StartupPage()
    {
        _table = new Table<StartupRow>(new TableSpec<StartupRow>("startup", new Column<StartupRow>[]
        {
            new("name", "Name")
            {
                Width = 200, Flex = true, Fixed = true, Words = r => r.Name,
                Mark = r => r.Enabled ? null : new Mark(SysIcons.Disable, "Disabled: Windows does not start it at sign-in"),
            },
            new("publisher", "Publisher")
            {
                Width = 190, Narrow = 110, Words = r => r.Publisher,
                Why = _ => _metaWhy ?? _publisherWhy ?? "Its file names no publisher, or Windows did not let Mantle read it",
            },
            new("status", "Status") { Width = 96, Words = r => r.Enabled ? "Enabled" : "Disabled" },
            new("impact", "Startup impact")
            {
                Width = 120, Words = r => r.Impact, By = r => Rank(r.Impact).ToString(CultureInfo.InvariantCulture),
                Why = _ => _impactWhy ?? "Windows has not measured this one yet, or Mantle could not read its measurement",
            },
            new("type", "Startup type")
            {
                Width = 110, Shown = false, Words = r => Short(r.Kind), CellTip = r => r.Kind, Why = _ => "Windows did not say where this entry is registered",
            },
            new("diskIO", "Disk I/O at startup")
            {
                Width = 130, Shown = false, Value = r => r.DiskIO, Format = v => Fmt.Mb(v),
                Why = _ => NotMeasured ?? "Windows has not measured its disk use at startup, or reading it needs administrator rights",
            },
            new("cpuMs", "CPU at startup")
            {
                Width = 110, Shown = false, Value = r => r.CpuMs, Format = v => Fmt.Num(v) + " ms",
                Why = _ => NotMeasured ?? "Windows has not measured its CPU time at startup, or reading it needs administrator rights",
            },
            new("running", "Running now")
            {
                Width = 100, Shown = false, Words = r => r.Running is { } on ? on ? "Running" : "" : null, Why = _ => "Mantle could not tell whether it is running",
            },
            new("disabledAt", "Disabled time")
            {
                Width = 150, Shown = false, Words = r => r.Enabled ? "" : When(r.DisabledAt),
                By = r => r.Enabled ? "" : r.DisabledAt?.UtcDateTime.ToString("s", CultureInfo.InvariantCulture) ?? "",
                Why = _ => "Windows did not record when it was disabled",
            },
            new("cmdline", "Command line") { Width = 280, Shown = false, Words = r => r.Command, Why = _ => "Windows did not say what this entry runs" },
        }, r => r.Key)
        {
            SortBy = "name", SortDir = 1, Icon = r => r.Path, Note = r => Attached ? _says!.Of(r.Key) : null,
            Match = (r, q) => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Publisher?.Contains(q, StringComparison.OrdinalIgnoreCase) == true,
        });
        _says = new SysSays(() => Shell, k => _table[k] is not null, () => { _table.Again(); Redraw(); });
    }

    // Windows' column says Registry or Folder; the whole of it is the cell's tooltip
    private static string? Short(string? kind) =>
        kind is null ? null : kind.StartsWith("registry", StringComparison.OrdinalIgnoreCase) ? "Registry" : kind.Contains("folder", StringComparison.OrdinalIgnoreCase) ? "Folder" : kind;

    // why there is no measurement at all; once there is one, each column has its own words
    private string? NotMeasured => _measureRead ? null : _impactWhy;

    private static int Rank(string? impact) => impact?.ToLowerInvariant() switch { "high" => 5, "medium" => 4, "low" => 3, "none" => 2, null => 0, _ => 1 };

    private string? When(DateTimeOffset? at) =>
        at is { } t ? TimeZoneInfo.ConvertTime(t, Shell.Host.Clock.Time.LocalTimeZone).ToString("M/d/yyyy h:mm tt", CultureInfo.InvariantCulture) : null;

    public override string Title => "Startup apps";
    public override string Icon => "M2.6 11.5a5.6 5.6 0 1 1 10.8 0 M8 10.2 10.6 6.4 M8 9.4a1 1 0 1 1 0 2A1 1 0 0 1 8 9.4z";
    public override int Order => 40;
    public override ITaskTable? Table => _table;
    public override string Empty => "There are no startup items to display.";
    public override string? Main => ListName;

    public override string? Extra => !_metaRead ? null
        : _bios is { } s ? $"Last BIOS time: {s.ToString("0.0", CultureInfo.InvariantCulture)} seconds"
        : "Last BIOS time: Windows did not record it on this PC";

    public override IReadOnlyList<PageRead> Reads => _reads ??= new[]
    {
        new PageRead(ListName, "startup.list") { Every = TimeSpan.FromSeconds(10), Timeout = TimeSpan.FromSeconds(6) },
        new PageRead(MetaName, "taskmgr.startupmeta") { Every = TimeSpan.FromSeconds(60), Timeout = TimeSpan.FromSeconds(6), Beside = true, Args = _ => MetaArgs() },
        new PageRead(ImpactName, "taskmgr.startupimpact") { Every = TimeSpan.FromSeconds(60), Timeout = TimeSpan.FromSeconds(8), Beside = true, Road = ReadRoad.Admin },
    };
    private PageRead[]? _reads;

    private string[] Asked() => _entries.Select(r => r.Command).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaxCommands).ToArray();

    // Not before the list is in: it names what the list holds. A new list asks at once, and when the same round
    // got there first, one question is enough.
    private JsonObject? MetaArgs()
    {
        var now = _says.Now;
        if (_asked.Length == 0 || (_sent == _asked && now - _sentAt < 500)) return null;
        (_sent, _sentAt) = (_asked, now);
        return new JsonObject { ["commands"] = new JsonArray(Asked().Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()) };
    }

    public override void Take(string read, JsonElement result)
    {
        switch (read)
        {
            case ListName:
                _entries = Json.Rows(result, "items").Select(StartupRow.Read).OfType<StartupRow>().DistinctBy(r => r.Key).ToArray();
                _problems = Said(result, "problems");
                // new entries: their files are asked for now, not at the next turn
                var asked = "+" + string.Join('\n', Asked());
                if (asked != _asked) { _asked = asked; _ = Shell.RefreshAsync(); }
                break;
            case MetaName:
                _files = new(StringComparer.Ordinal);
                foreach (var r in Json.Rows(result, "rows"))
                    if (Json.Str(r, "command") is { } c) _files[c] = (Json.Str(r, "path"), Json.Str(r, "publisher"));
                _bios = Json.Num(result, "biosSec");
                _publisherWhy = Json.Obj(result, "why") is { } why ? Json.Str(why, "publisher") : null;
                (_metaRead, _metaWhy) = (true, null);
                if (_sent != _asked) _ = Shell.RefreshAsync();   // the list changed while this was under way
                break;
            case ImpactName:
                _measured = new(StringComparer.Ordinal);
                foreach (var r in Json.Rows(result, "rows"))
                    if (Json.Str(r, "item") is { } item) _measured[item] = (Json.Str(r, "impact"), Json.Num(r, "cpuMs"), Json.Num(r, "diskIO"));
                _measureRead = Json.Str(result, "source") == "wdi";
                _impactWhy = Json.Str(result, "note") ?? (Json.Str(result, "source") == "wdi"
                    ? "Windows has not measured this one yet (\"Not measured\")" : "Windows' startup measurement could not be read");
                break;
        }
        Build();
    }

    public override void Failed(string read, string why)
    {
        if (read == MetaName) _metaWhy = $"Mantle could not read the startup details: {why}";
        if (read == ImpactName)
        {
            _measured.Clear();
            _measureRead = false;
            _impactWhy = Shell.Calls.HasAdmin ? $"Windows' startup measurement could not be read through the administrator helper ({why.TrimEnd('.', ' ')})"
                : "Windows measures startup impact itself and keeps it for administrators. " + TaskCalls.Hint;
        }
        Build();
    }

    public override void Sampled() => Build();
    public override void Hidden() => Shell.SetNote(PartNote, null);

    private static string? Said(JsonElement o, string name)
    {
        var all = Json.Rows(o, name).Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()).Where(s => s is { Length: > 0 }).ToArray();
        return all.Length == 0 ? null : string.Join("; ", all);
    }

    private void Build()
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in World.Snap?.Procs ?? Array.Empty<TaskProc>()) if (p.Path is { } at) running.Add(at);
        _table.Update(_entries.Select(e =>
        {
            var f = e.Command is { } c ? _files.GetValueOrDefault(c) : default;
            var m = _measured.GetValueOrDefault(e.Item);
            return e with
            {
                Path = f.Path, Publisher = f.Publisher, Running = f.Path is { } p ? running.Contains(p) : null,
                Impact = e.Enabled ? m.Impact : "None", CpuMs = m.CpuMs, DiskIO = m.DiskIO,
            };
        }).ToArray());
        var part = new[] { _problems, _metaWhy }.OfType<string>().ToArray();
        Shell.SetNote(PartNote, part.Length == 0 ? null : "Part of this list could not be read: " + string.Join("; ", part));
        Redraw();
    }
}
