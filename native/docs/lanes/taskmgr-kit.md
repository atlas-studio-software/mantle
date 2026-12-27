# Task manager kit: how to add a page
For the page lanes. The kit is `src/Mantle.Core/Features/TaskManager/Kit/`, namespace `...TaskManager.Kit`. A page is one class in Core (what it reads, its rows, its buttons, what they do) plus one drawing file in the app. The Core class draws nothing. The code below is compiled and run by `KitDocTests.cs`, which also checks that this file still matches it. The biggest real example is `Pages/ProcessesPage.cs` and `ProcessesDo.cs`.

## A page
A new file `Pages/JobsPage.cs`. `[TaskPage("id")]` puts it in the rail; no list to edit. The id is lower-case and never changes.
```csharp
[TaskPage("jobs")]
internal sealed class JobsPage : TaskPage
{
    private readonly Table<Job> _table;
    private readonly Dictionary<string, RowNote> _notes = new();
    private IReadOnlyList<Job> _jobs = Array.Empty<Job>();
// ...
_table = new Table<Job>(new TableSpec<Job>("jobs", Columns(), j => j.Id)
{
    Match = (j, find) => j.Name.Contains(find, StringComparison.OrdinalIgnoreCase),
    Note = j => _notes.GetValueOrDefault(j.Id),
});
// ...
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
```
- `Order`: Processes 10; leave gaps. `Place`: `Main`, `Apart` (Get ready to game) or `Foot` (Settings). A page with no list: leave `Table` null and set `Main => ""`. Search is then greyed. `Extra` is a few words beside the title.
- `Main` is the read whose loading, failure and "too old" stand in place of the list. Null = the list of processes, `""` = none.
- Every page has these without asking: `World.Snap` (processes), `Built` (apps), `Cpu`, `Io`, `Mem`, `DiskTotal`, `NetTotal`, each with its reason. Add `PageRead.Gpu`, `Net`, `FullPerf` or `FullGpu` for more.
- `PageRead`: `Every` = its own pace, `Beside` = slow, nobody waits for it, `AfterList` = it names processes of this sample, `Args` returning null = not this time, `Road` = own helper, administrator first, or administrator only.
- `Take` copies what it keeps. `Failed(read, why)` is for a read that is not `Main`. `Sampled` runs once after all of them, and when a setting changes: make the rows there and nowhere else.
- `Shown(arg)` and `Hidden()` come each time. `Made()` is the place to read a saved choice: `Shell.Load("name")`; save with `Shell.Keep("name", json)`. Keep Electron's names. `Press(key)` gets the keys the shell has no use for (Ctrl+C on the graphs). `Redraw()` says the buttons changed without a sample.
- Groups: `_table.Update(new[] { new RowGroup<Job>("id", "Heading", rows) })`. Children: `CanOpen` and `Children` in the `TableSpec`; null children draw "Loading...".

## A column
```csharp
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
```
A number has `Value` and `Format`; words have `Words`. Null gives a dash with `Why` as its tip, never a zero; a `Why` of `""` leaves it blank. `Menu` puts the column in a part of the heading menu, `Total` stands over it, `Mark` is a small picture in the cell, `By` sorts by other words than are shown. The widths, order and sort that a person picks are saved by the shell.

## A command
```csharp
public override IReadOnlyList<PageCommand> Commands => new[]
{
    new PageCommand("stop", "Stop", "M4 4h8v8H4z") { Off = WhyNotStop(_table.SelectedRow) },
    new PageCommand("clear", "Clear messages", "M4 4l8 8M12 4l-8 8") { More = true },
};
private static string? WhyNotStop(Job? job) =>
    job is null ? "Choose a job first" : job.State != "Running" ? "It is not running" : null;
```
`Off` greys it and is the reason: a greyed button always has one. `More` puts it under See more, `Checked` keeps it pressed, `Menu` opens a menu. "Run new task" is always there.

## A row menu item
```csharp
public override IReadOnlyList<MenuItem> RowMenu(TableItem row) => Of(row) is not { } job ? Array.Empty<MenuItem>() : new[]
{
    new MenuItem("Stop", "stop") { Off = WhyNotStop(job) },
    MenuItem.Separator,
    new MenuItem("Go to process", "process") { Off = job.Pid == 0 ? "It is not running" : null },
};
private static Job? Of(TableItem? row) => (row as TableItem<Job>)?.Row;
```
`Items` makes a submenu, `Checked` a tick, `Checked` with `Radio` a dot, `Danger` red, `Keys` the key at the right. `RowButtons(row)` are buttons on the row itself. All of them, and the commands, arrive in one place:
```csharp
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
```

## A question, and doing something
```csharp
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
```
- `Shell.OpAsync` is the road for what a person asks for. It asks, sends, retries through the administrator helper where that is allowed, says the failure as `Head: reason`, and reads again after a yes. When the helper program has a question of its own, that one is shown, before anything is done. Never call the host for an action by another way.
- For a process use `Shell.OpOnAsync(verb, pid, created, more, with)`: always the number **and** the time it started. A process that has gone is not touched. End task is `Shell.EndAsync(procs)`, for an app's group, one process or a line of Details: forced like Windows' own, a tree only where it lies inside `procs`, Windows' question first where the helper has one, and the answer says what is left and why. Say no by yourself only for `Shell.WhyNeverEnded(pid, file)`.
- The other road, `World.Acts` (`taskmgr.close`, `taskmgr.trim`), is the strict one. Free up RAM, Trim and the game's memory step use only that one, and it never carries a yes to a question of Windows. Do not mix the two.
- With an `Ask` the program is first sent a dry run (`dryRun: true`), to hear its own question or that it cannot be done; the real call goes out only after the yes. In a test Mantle every action is a dry run by itself, and the answer has `DryRun` with the words to show.
- `return a` shows a failure on the line under the title; `Told = true` when the row says it (`RowNote`). A `RowNote` may have one button (`Do`, `DoLabel`) or two (`No`, `NoLabel`), which come back in `DoAsync`.
- `Question` also has `Check` (a box that must be ticked), `Option` ("Don't ask me again", answered in `Op.Option`) and `Body` (an `AskBody` of your own: see `RunTask.cs`). Without an action: `await Shell.Asks.AskAsync(question)`.
- Files, folders, web pages and the clipboard: `Shell.OutsideAsync(Outside.Reveal, path, "The folder did not open")`. The Settings page changes a choice with `Shell.SetAsync(key, value)`; it says no in words, and what is shown stays as it was when it could not be saved. Administrator rights come from `TaskShellHost.Admin`. `host.WithAdminHelper()` (`Helper/AdminHelper.cs`) fills it and `SetUpAdmin`, starts nothing and asks nothing; a test Mantle gets none. A page never calls the helper: the shell's roads do, for the verbs the helper allows.
- `Shell.Host.Log` takes numbers, counts and states. Never a name, a path, a title or a user.

## A test
`ShellRig` answers in place of Windows. `Answer`, `Fail` and `AnswerAdmin` set what comes back, `Calls`, `Count` and `Saved` say what was sent and kept, `Pass(ms)` moves the clock. Made-up names only.
```csharp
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
// ...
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
```
Test a page by its commands and menus, never by its private parts: the words, the reason on each greyed line, a dash with its reason, the question before the act, the row after a failure, a test Mantle, and the log. From `native/`: `dotnet test tests/Mantle.Core.Tests -c Release --filter TaskManager`. Then fill your rows in `docs/parity/files-taskmgr.md`.

## The drawing file
The window (lane 2) draws the rail, the bar, the table, menus, questions and notes from the shell, so a list page may need no drawing of its own. A page without a list has one file in the app, which reads its Core page's properties and redraws on `Changed`. It decides nothing: a word, a reason or a rule belongs in Core, where it has a test.
