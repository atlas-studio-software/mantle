using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Kit;

// The code in native/docs/lanes/taskmgr-kit.md, compiled and run. Change it here and there together.

internal sealed record Job(string Id, string Name, string State, double? Memory, int Pid, string Created);

[TaskPage("jobs")]
internal sealed class JobsPage : TaskPage
{
    private readonly Table<Job> _table;
    private readonly Dictionary<string, RowNote> _notes = new();
    private IReadOnlyList<Job> _jobs = Array.Empty<Job>();

    public JobsPage()
    {
        _table = new Table<Job>(new TableSpec<Job>("jobs", Columns(), j => j.Id)
        {
            Match = (j, find) => j.Name.Contains(find, StringComparison.OrdinalIgnoreCase),
            Note = j => _notes.GetValueOrDefault(j.Id),
        });
    }

    public override string Title => "Jobs"; public override string Icon => "M2 4h12M2 8h12M2 12h12";
    public override int Order => 65; public override ITaskTable Table => _table;

    public override IReadOnlyList<PageRead> Reads { get; } = new[]
    {
        new PageRead("jobs", "example.jobs") { Every = TimeSpan.FromSeconds(5) },
    };
    public override string? Main => "jobs";

    public override void Take(string read, JsonElement result) => _jobs = Json.Rows(result, "rows").Select(o => new Job(
        Json.Str(o, "id") ?? "", Json.Str(o, "name") ?? "", Json.Str(o, "state") ?? "", Json.Num(o, "mem"),
        (int)(Json.Num(o, "pid") ?? 0), Json.Str(o, "created") ?? "")).ToArray();

    public override void Sampled() => _table.Update(_jobs);

    private static IReadOnlyList<Column<Job>> Columns() => new[]
    {
        new Column<Job>("name", "Name") { Words = j => j.Name, Flex = true, Fixed = true, Width = 160 },
        new Column<Job>("state", "Status") { Words = j => j.State, Width = 100, Narrow = 80 },
        new Column<Job>("mem", "Memory")
        {
            Value = j => j.Memory, Format = v => Fmt.Mb(v),
            Why = _ => "Windows gives no memory for a job that is not running",
            Heat = j => Fmt.Heat(j.Memory / 1048576, 50, 200, 500, 1000, 2000), Shown = false,
        },
    };

    public override IReadOnlyList<PageCommand> Commands => new[]
    {
        new PageCommand("stop", "Stop", "M4 4h8v8H4z") { Off = WhyNotStop(_table.SelectedRow) },
        new PageCommand("clear", "Clear messages", "M4 4l8 8M12 4l-8 8") { More = true },
    };

    private static string? WhyNotStop(Job? job) =>
        job is null ? "Choose a job first" : job.State != "Running" ? "It is not running" : null;

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row) => Of(row) is not { } job ? Array.Empty<MenuItem>() : new[]
    {
        new MenuItem("Stop", "stop") { Off = WhyNotStop(job) },
        MenuItem.Separator,
        new MenuItem("Go to process", "process") { Off = job.Pid == 0 ? "It is not running" : null },
    };

    private static Job? Of(TableItem? row) => (row as TableItem<Job>)?.Row;

    public override ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        var job = Of(row) ?? _table.SelectedRow;
        switch (id)
        {
            case "clear": _notes.Clear(); _table.Again(); return new(OpAnswer.Yes);
            case "stop" when job is not null: return StopAsync(job);
            case "process" when job is not null:
                Shell.Go("processes", new PageArg(job.Pid, job.Created)); return new(OpAnswer.Yes);
            default: return base.DoAsync(id, row);
        }
    }

    private async ValueTask<OpAnswer> StopAsync(Job job)
    {
        if (WhyNotStop(job) is { } why) return OpAnswer.No(why);
        var a = await Shell.OpAsync(new Op("example.stop", new JsonObject { ["id"] = job.Id })
        {
            Head = "The job did not stop",
            Ask = new Question($"Stop {job.Name}?", "What it was doing is lost.") { Ok = "Stop", Danger = true },
        });
        if (a.Cancelled) return a;
        _notes[job.Id] = a.Ok && !a.DryRun ? new RowNote("Stopped", NoteLook.Good) : new RowNote(a.Reason ?? "", a.Ok ? NoteLook.Busy : NoteLook.Bad);
        _table.Again();
        return a with { Told = true };
    }
}

public class KitDocTests
{
    static async Task<ShellRig> Rig(ManualTime time, bool test = false)
    {
        var r = new ShellRig(time);
        r.Answer("example.jobs", """{"rows":[{"id":"a","name":"Contoso Backup","state":"Running","mem":104857600,"pid":10,"created":"70"},{"id":"b","name":"Fabrikam Index","state":"Stopped"}]}""");
        r.Answer("example.stop", "{}");
        r.Start(test, pages: new (string, Func<TaskPage>)[] { ("jobs", () => new JobsPage()), ("processes", () => new ListPage("Processes", 10)) });
        r.Shell.Open("jobs"); r.Shell.View(true, true);
        await r.Settle();
        return r;
    }

    static bool Stops(ShellRig.Sent c) => c.Is("example.stop") && !c.Flag("dryRun");

    [Fact]
    public void Stop_asks_first_and_the_row_says_what_came_of_it() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Rig(time); var table = r.Shell.Page!.Table!;
        table.Select("a");
        var asked = r.Shell.PickAsync("stop");
        await r.Settle();
        Assert.Equal("Stop Contoso Backup?", r.Shell.Asks.Now!.Title);
        Assert.DoesNotContain(r.Calls, Stops);      // so far only a dry run, for a question of the helper's own
        await r.Shell.Asks.Now.PressAsync("ok"); await asked;
        Assert.Single(r.Calls, Stops);
        Assert.Equal("Stopped", table.Selected!.Note!.Text);
    });

    [Fact]
    public void The_rest_of_the_example_works_too() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Rig(time);
        var table = r.Shell.Page!.Table!;
        Assert.Equal(new[] { "Contoso Backup", "Fabrikam Index" }, table.Items.Select(i => i.Cells[0].Text));
        Assert.Equal("Choose a job first", r.Shell.Commands.Single(c => c.Do == "stop").Off);
        Assert.Equal("clear", r.Shell.More.First().Do);
        table.SetShown("mem", true);
        Assert.Equal(new[] { "100.0 MB", "—" }, table.Items.Select(i => i.Cells[2].Text));
        r.Shell.ShowRowMenu("b");
        Assert.Equal("It is not running", r.Shell.Menu!.Model.Items[0].Off);
        r.Shell.CloseMenu();
        table.Select("a");
        r.Fail("example.stop", "Windows said no");
        await r.Shell.PickAsync("stop");           // no question for something that cannot be done
        Assert.Equal("The job did not stop: Windows said no", table.Selected!.Note!.Text);
        await r.Shell.PickAsync("clear");
        Assert.Null(table.Selected!.Note);
        await r.Shell.PickAsync("process");
        Assert.Equal(new PageArg(10, "70"), ((ListPage)r.Shell.Page!).Arg);
    });

    [Fact]
    public void Every_line_of_code_in_the_kits_document_is_in_this_file()
    {
        var doc = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "..", "..", "..", "docs", "lanes", "taskmgr-kit.md")));
        var here = Flat(File.ReadAllText(Here()));
        var blocks = Regex.Matches(doc, "```csharp\r?\n(.*?)```", RegexOptions.Singleline).SelectMany(m => m.Groups[1].Value.Split("// ...")).Select(Flat).ToArray();
        Assert.True(blocks.Length >= 6);
        Assert.All(blocks, b => Assert.Contains(b, here));
        Assert.True(doc.TrimEnd().Split('\n').Length <= 150);
    }

    static string Flat(string s) => string.Join("\n", s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    static string Here([CallerFilePath] string path = "") => path;
}
