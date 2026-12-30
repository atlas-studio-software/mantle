using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>
/// Details: every process on a row of its own, with all of Windows' own columns. The numbers come from
/// <c>taskmgr.details</c> with every sample; when that read fails the rows stay, with what the plain list of processes
/// knows, and a line says why. The buttons and menus are in DetailsDo.cs, the columns in DetailsColumns.cs.
/// </summary>
[TaskPage("details")]
public sealed partial class DetailsPage : TaskPage
{
    private const string ReadName = "details", NoteId = "details";
    /// Samples a process may be missing for before it is said to be gone: a new one arrives a moment later.
    private const int Misses = 3;

    private readonly Table<DetailsRow> _table;
    private DetailsSample? _sample;
    /// The page was away: the sample before says nothing about the last second.
    private bool _old;
    /// Why only the basic columns are there.
    private string? _basic;
    private PageArg? _want;
    private int _missed;

    public DetailsPage()
    {
        _table = new Table<DetailsRow>(new TableSpec<DetailsRow>("details", Columns(), r => r.Key)
        {
            SortBy = "name", SortDir = 1, Match = Matches, Note = NoteOf, Icon = r => r.Path, Lit = r => r.Hung,
        });
    }

    public override string Title => "Details";
    public override string ListWords => "Details. Up and down to choose, Delete to end the task, the menu key for more.";
    public override string Icon => "M2.5 4h11 M2.5 8h11 M2.5 12h11 M6 4v8";
    public override int Order => 60;
    public override ITaskTable Table => _table;
    public override string Empty => _sample is null && _basic is null ? "Reading processes..." : "No processes were reported.";

    public override IReadOnlyList<PageRead> Reads { get; } = new[]
    {
        new PageRead(ReadName, "taskmgr.details") { Road = ReadRoad.AdminFirst, Timeout = TimeSpan.FromSeconds(6) },
    };

    public override void Take(string read, JsonElement result)
    {
        _sample = DetailsSample.From(result, _old ? null : _sample);
        _old = false;
        _basic = null;
        Shell.SetNote(NoteId, null);
    }

    public override void Failed(string read, string why)
    {
        _basic = "only the basic columns: " + why;
        Shell.SetNote(NoteId, "Details: " + _basic);
    }

    public override void Sampled()
    {
        // the list of processes can be in before this page's own read: nothing half read is shown
        if (_sample is null && _basic is null) return;
        var rows = _basic is null ? _sample!.Rows : DetailsSample.Basic(World);
        var here = rows.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _notes.Keys.Where(k => !here.Contains(k)).ToArray()) _notes.Remove(gone);
        foreach (var gone in _dumps.Keys.Where(k => !here.Contains(k)).ToArray()) _dumps.Remove(gone);
        _table.Update(new[] { new RowGroup<DetailsRow>("all", null, rows) });
        if (_want is not null) Find();
        Redraw();
    }

    public override void Shown(PageArg? arg)
    {
        if (arg is not { Pid: > 0 }) return;
        _want = arg;
        _missed = 0;
        if (_table.Count > 0 && Has(arg) is not null) Find();
    }

    public override void Hidden()
    {
        _old = true;
        _want = null;
        Shell.SetNote(NoteId, null);
    }

    private DetailsRow? Has(PageArg want) =>
        (_basic is null ? _sample?.Rows : DetailsSample.Basic(World))?.FirstOrDefault(r => r.Pid == want.Pid && (want.Created is null || r.Created == want.Created));

    /// Chooses the row the page was opened with. A process that just started can be a sample late.
    private void Find()
    {
        if (_want is not { } want) return;
        if (Has(want) is { } r)
        {
            _want = null;
            if (_table.Find.Length > 0) Shell.SetSearch("");
            _table.Seek(r.Key);
        }
        else if (++_missed >= Misses)
        {
            _want = null;
            Shell.Say(OpAnswer.No($"PID {want.Pid} is not running any more."));
        }
    }

    private static bool Matches(DetailsRow r, string q) =>
        r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Pid.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal)
        || r.Desc?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
}
