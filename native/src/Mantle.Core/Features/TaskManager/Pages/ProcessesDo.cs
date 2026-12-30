using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Pages;

// What the Processes page does: its buttons, its menus, and what came of them, said on the row.
public sealed partial class ProcessesPage
{
    private const int NoteMs = 12_000, ClosedMs = 4_000;
    private const string NotSwitched = "Not switched to", Gone = "It has closed";

    private sealed record Local(RowNote Note, double At);

    private readonly Dictionary<string, Local> _notes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asking = new(StringComparer.Ordinal);
    private readonly HashSet<(string Key, string Action)> _busy = new();

    private double Now => Shell.Host.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    private ProcRow? Chosen => _table.SelectedRow;

    // ------------------------------------------------------------------ the buttons and the menus

    public override IReadOnlyList<PageCommand> Commands
    {
        get
        {
            var r = Chosen;
            var end = r is { IsExplorer: true }
                ? new PageCommand("end", "Restart", ProcIcons.Restart) { Tip = "Restart Windows Explorer (Delete)", Keys = "Delete" }
                : new PageCommand("end", "End task", ProcIcons.End) { Keys = "Delete", Off = r is null ? "End task (choose a process first)" : WhyNoEnd(r) };
            return new[]
            {
                end,
                new PageCommand("eff", "Efficiency mode", ProcIcons.Leaf) { Off = WhyNoEfficiency(r), Checked = r?.Efficiency == true },
                new PageCommand("view", "View", ProcIcons.View) { Menu = ViewMenu() },
            };
        }
    }

    private IReadOnlyList<MenuItem> ViewMenu() => new[]
    {
        new MenuItem("Group by type", "group") { Checked = _grouped },
        new MenuItem("Expand all", "expandall"),
        new MenuItem("Collapse all", "collapseall"),
        MenuItem.Separator,
        new MenuItem("Status values", "")
        {
            Items = new[]
            {
                new MenuItem("Show suspended status", "status:susp") { Checked = _showSuspended },
                new MenuItem("Show efficiency mode status", "status:eff") { Checked = _showEfficiency },
                new MenuItem("Hide status", "status:hide") { Checked = !_showSuspended && !_showEfficiency },
            },
        },
        ValuesMenu(),
    };

    private MenuItem ValuesMenu()
    {
        MenuItem One(string label, string id, bool percent, string? tip) => new(label, "")
        {
            Items = new[]
            {
                new MenuItem("Values", $"res:{id}:values") { Checked = !percent, Radio = true },
                new MenuItem("Percents", $"res:{id}:percents") { Checked = percent, Radio = true, Tip = tip },
            },
        };
        return new MenuItem("Resource values", "")
        {
            Items = new[] { One("Memory", "mem", _memPercent, "Percent of this PC's memory"), One("Disk", "disk", _diskPercent, DiskPercent), One("Network", "net", _netPercent, NetPercent) },
        };
    }

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row)
    {
        if (row is not TableItem<ProcRow> { Row: { Closed: false } r } it) return Array.Empty<MenuItem>();
        var m = new List<MenuItem>();
        var noEnd = WhyNoEnd(r);
        if (r.Kind == ProcKind.Window)
        {
            m.Add(new MenuItem("Switch to", "switch"));
            m.Add(new MenuItem("Bring to front", "front"));
            m.Add(new MenuItem("Minimize", "minimize"));
            m.Add(new MenuItem("Maximize", "maximize"));
            m.Add(MenuItem.Separator);
            m.Add(new MenuItem("End task", "end") { Keys = "Delete", Off = noEnd });
            return m;
        }
        if (it.CanOpen) m.Add(new MenuItem(it.Open ? "Collapse" : "Expand", "toggle"));
        if (r is { Top: true, Windows: > 0, App.Kind: "app" or "mantle" }) m.Add(new MenuItem("Switch to", "switch"));
        if (r.IsExplorer) m.Add(new MenuItem("Restart", "restart") { Keys = "Delete" });
        m.Add(r.IsExplorer ? new MenuItem("End task", "endonly") { Off = noEnd } : new MenuItem("End task", "end") { Keys = "Delete", Off = noEnd });
        m.Add(MenuItem.Separator);
        m.Add(ValuesMenu());
        m.Add(MenuItem.Separator);
        m.Add(new MenuItem("Efficiency mode", "eff") { Checked = r.Efficiency == true, Off = WhyNoEfficiency(r) });
        m.Add(new MenuItem("Create memory dump file", "dump") { Off = r.Pid > 0 ? null : "No process ID was reported" });
        m.Add(MenuItem.Separator);
        var noPath = string.IsNullOrEmpty(r.Path) ? "Windows did not let Mantle see where its file is" : null;
        m.Add(new MenuItem("Go to details", "details"));
        m.Add(new MenuItem("Open file location", "reveal") { Off = noPath });
        m.Add(new MenuItem("Search online", "search"));
        m.Add(new MenuItem("Properties", "properties") { Off = noPath });
        if (r.Top && TaskMgrCore.ActionsFor(r.App).Trim)
        {
            m.Add(MenuItem.Separator);
            m.Add(new MenuItem("Trim memory", "trim") { Tip = "Hands its unused memory back to Windows; it keeps running (Mantle)" });
        }
        return m;
    }

    /// Close and Force on the row, as the task manager has them today.
    public override IReadOnlyList<MenuItem> RowButtons(TableItem row)
    {
        if (row is not TableItem<ProcRow> { Row: { Top: true, Closed: false } r } || !TaskMgrCore.ActionsFor(r.App).Close || World.Acts.StateOf(r.Key)?.State == "closing")
            return Array.Empty<MenuItem>();
        return new[] { new MenuItem("Close", "close") { Tip = "Asks it to close (it can save first)" }, new MenuItem("Force", "force") { Tip = "Ends it now; what is not saved is lost", Danger = true } };
    }

    /// Null = End task may be pressed: what Windows' own may end, this may.
    private static string? WhyNoEnd(ProcRow r) => r.Kind == ProcKind.Window ? WhyNoEnd(r.AppRow) : r.Closed ? Gone : TaskShell.WhyNeverEnded(r.Pid, r.File);

    private static string? WhyNoEfficiency(ProcRow? r) => r switch
    {
        null => "Choose a process first",
        { Closed: true } => Gone,
        { Kind: ProcKind.Window } => "A window has no Efficiency mode: choose its process",
        { IsMantle: true } => "Mantle itself: Efficiency mode would slow the task manager you are using",
        { IsWindows: true } => "Windows does not allow Efficiency mode for Windows processes",
        _ => null,
    };

    // ------------------------------------------------------------------ pressed

    public override ValueTask<OpAnswer>? EndTask() => Chosen is { Closed: false } r ? EndAsync(r, restart: true) : null;

    public override ValueTask<OpAnswer>? Enter(TableItem row)
    {
        if (row is TableItem<ProcRow> { Row: { Kind: ProcKind.Window } w }) return SwitchAsync(w, "switch");
        _table.Toggle(row.Key);
        return null;
    }

    public override bool Press(KeyPress key)
    {
        if (key.Key != "Escape" || _asking.Count == 0) return false;
        _asking.Clear();
        _table.Again();
        return true;
    }

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        switch (id)
        {
            case "group": _grouped = !_grouped; Shell.Keep("proc.group", JsonValue.Create(_grouped)); return Remade();
            case "expandall": _table.OpenAll(); return OpAnswer.Yes;
            case "collapseall": _table.CloseAll(); return OpAnswer.Yes;
            case "status:susp": _showSuspended = !_showSuspended; return StatusKept();
            case "status:eff": _showEfficiency = !_showEfficiency; return StatusKept();
            case "status:hide": _showSuspended = _showEfficiency = !_showSuspended && !_showEfficiency; return StatusKept();
        }
        if (id.StartsWith("res:", StringComparison.Ordinal)) return ValuesKept(id.Split(':'));

        var item = (row ?? _table.Selected) as TableItem<ProcRow>;
        if (item?.Row is not { } r) return OpAnswer.No("Choose a process first.");
        if (r.AppRow.Closed) return OpAnswer.No(Gone + ".");
        switch (id)
        {
            case "toggle": _table.Toggle(item.Key); return OpAnswer.Yes;
            case "end": return await EndAsync(r, restart: true).ConfigureAwait(true);
            case "endonly": return await EndAsync(r, restart: false).ConfigureAwait(true);
            case "restart": return await RestartAsync(r).ConfigureAwait(true);
            case "close": return await ActAsync(r.AppRow, "close", false).ConfigureAwait(true);
            case "force": return Ask(r.AppRow);
            case "forceyes": Unask(r.AppRow); return await ActAsync(r.AppRow, "force", true).ConfigureAwait(true);
            case "forceno": Unask(r.AppRow); return OpAnswer.Yes;
            case "trim": return await ActAsync(r.AppRow, "trim", false).ConfigureAwait(true);
            case "eff": return await EfficiencyAsync(r).ConfigureAwait(true);
            case "dump": return await DumpAsync(r).ConfigureAwait(true);
            case "switch" or "front" or "minimize" or "maximize": return await SwitchAsync(r, id).ConfigureAwait(true);
            case "details": Shell.Go("details", new PageArg(r.Pid, r.Created)); return OpAnswer.Yes;
            case "search":
                var name = r.File.Length > 0 ? r.File : r.Name;
                return await OnRow(r, id, () => Shell.OutsideAsync(Outside.Url, "https://www.bing.com/search?q=" + Uri.EscapeDataString(name.Length > 200 ? name[..200] : name), "The search did not open")).ConfigureAwait(true);
            case "reveal" or "properties" when string.IsNullOrEmpty(r.Path): return OpAnswer.No("Windows did not let Mantle see where its file is.");
            case "reveal": return await OnRow(r, id, () => Shell.OutsideAsync(Outside.Reveal, r.Path!, "The file location did not open")).ConfigureAwait(true);
            case "properties":
                return await OnRow(r, id, () => Shell.OpAsync(new Op("taskmgr.properties", new JsonObject { ["path"] = r.Path }) { Head = "Properties did not open" })).ConfigureAwait(true);
        }
        return OpAnswer.No(TaskCalls.NoCommand(id));
    }

    private OpAnswer Remade() { _table.Update(Grouped()); Redraw(); return OpAnswer.Yes; }

    private OpAnswer StatusKept()
    {
        Shell.Keep("proc.status2", new JsonObject { ["susp"] = _showSuspended, ["eff"] = _showEfficiency });
        _table.Rewrite();
        Redraw();
        return OpAnswer.Yes;
    }

    private OpAnswer ValuesKept(string[] id)
    {
        var percent = id[^1] == "percents";
        if (id[1] == "mem") _memPercent = percent; else if (id[1] == "disk") _diskPercent = percent; else _netPercent = percent;
        static string W(bool p) => p ? "percents" : "values";
        Shell.Keep("proc.res", new JsonObject { ["mem"] = W(_memPercent), ["disk"] = W(_diskPercent), ["net"] = W(_netPercent) });
        _table.Rewrite();
        Redraw();
        return OpAnswer.Yes;
    }

    // ------------------------------------------------------------------ End task

    /// A person's own End task ends it, as Windows' own does: an app with all its processes, one process by itself.
    private async ValueTask<OpAnswer> EndAsync(ProcRow r, bool restart)
    {
        if (r.Kind == ProcKind.Window) r = r.AppRow;
        if (r.IsExplorer && restart) return await RestartAsync(r).ConfigureAwait(true);
        if (WhyNoEnd(r) is { } never) return Tell(r, OpAnswer.No($"{TaskShell.NotEnded}: {never}"));
        // of Windows' own only the process itself: what it started has its own place in Windows
        var procs = r.Top && !r.IsWindows && !r.IsExplorer ? r.App.Procs.OrderByDescending(p => p.Pid == r.Pid).ToArray() : new[] { (r.Pid, r.Created) };
        return await OnRow(r, "end", async () =>
        {
            var ending = new RowNote("Ending...");
            Write(r, ending);
            var a = await Shell.EndAsync(procs, late => Tell(r, late)).ConfigureAwait(true);
            // "Ending..." stays until the row goes, or until it is still there
            if ((!a.Ok || a.DryRun) && _notes.TryGetValue(r.Key, out var now) && now.Note == ending) { _notes.Remove(r.Key); _table.Again(); }
            return a;
        }).ConfigureAwait(true);
    }

    private ValueTask<OpAnswer> RestartAsync(ProcRow r) => OnRow(r, "restart", () => Shell.OpAsync(new Op("taskmgr.restartexplorer", new JsonObject())
        { Head = "Windows Explorer did not restart", OkWord = "Restart", Timeout = TimeSpan.FromSeconds(15) }));

    /// Force close asks on the row itself.
    private OpAnswer Ask(ProcRow app)
    {
        if (TaskMgrCore.ActionsFor(app.App) is { Force: false } can) return Tell(app, OpAnswer.No($"Not force closed: {can.Why}"));
        _asking.Clear();
        _asking.Add(app.Key);
        _table.Again();
        return OpAnswer.Yes;
    }

    private void Unask(ProcRow app) { if (_asking.Remove(app.Key)) _table.Again(); }

    /// Close, Force close and Trim: the strict road, which refuses more than a person's own End task does.
    private async ValueTask<OpAnswer> ActAsync(ProcRow app, string action, bool confirmed)
    {
        if (!_busy.Add((app.Key, action))) return OpAnswer.Cancel;
        try
        {
            _notes.Remove(app.Key);
            using var args = JsonDocument.Parse(new JsonObject { ["key"] = app.Key, ["action"] = action, ["confirmed"] = confirmed, ["dryRun"] = Shell.Test }.ToJsonString());
            var going = World.Acts.ActAsync(args.RootElement);
            _table.Again();   // "Ending..." at once
            var o = await going.ConfigureAwait(true);
            bool Is(string name) => o[name]?.GetValueKind() == JsonValueKind.True;
            if (Is("already")) return OpAnswer.Cancel;
            if (Is("needsConfirm")) return Ask(app);
            var state = World.Acts.StateOf(app.Key);
            if (!Is("ok"))
            {
                if (state?.State == "failed") { _table.Again(); Redraw(); return Told(OpAnswer.No(Word(o["reason"]) ?? "")); }
                var head = action switch { "force" => "Not force closed", "trim" => "Not trimmed", _ => "Not ended" };
                var why = Word(o["reason"]) ?? "Windows gave no reason";
                return Tell(app, OpAnswer.No(why.StartsWith("Not ", StringComparison.Ordinal) ? why : $"{head}: {why}"));
            }
            if (Is("dryRun")) { _table.Again(); Redraw(); return Told(new OpAnswer(true, state?.Why) { DryRun = true }); }
            if (action == "trim")
                Write(app, new RowNote($"Memory trimmed: {Fmt.MbWhole(Bytes(o["before"]))} → {Fmt.MbWhole(Bytes(o["after"]))}{(state?.Why is { } more ? " · " + more : "")}", NoteLook.Good));
            _table.Again();
            _ = Shell.RefreshAsync();
            return OpAnswer.Yes;
        }
        finally { _busy.Remove((app.Key, action)); }

        static double Bytes(JsonNode? n) => n?.GetValueKind() == JsonValueKind.Number ? n.GetValue<long>() : 0;
    }

    // ------------------------------------------------------------------ the other lines of the menu

    private ValueTask<OpAnswer> EfficiencyAsync(ProcRow r)
    {
        if (WhyNoEfficiency(r) is { } off) return new(OpAnswer.No(off + "."));
        var on = r.Efficiency != true;
        var ask = on && Shell.Settings.AskBeforeEfficiency
            ? new Question("Turn on Efficiency mode?", $"Efficiency mode lowers the priority of {r.Name} and improves power efficiency. This might cause instability for some processes.")
            { Ok = "Turn on Efficiency mode", Option = "Don't ask me again" }
            : null;
        return OnRow(r, "eff", () => Shell.OpOnAsync("taskmgr.efficiency", r.Pid, r.Created, new JsonObject { ["on"] = on }, op => op with
        {
            Head = on ? "Efficiency mode was not turned on" : "Efficiency mode was not turned off", OkWord = "Turn on Efficiency mode", Ask = ask,
            Option = () => _ = Shell.SetAsync("askBeforeEfficiency", JsonValue.Create(false)),
        }));
    }

    private ValueTask<OpAnswer> SwitchAsync(ProcRow r, string op)
    {
        var head = op switch { "front" => "Not brought to front", "minimize" => "Not minimized", "maximize" => "Not maximized", _ => NotSwitched };
        return OnRow(r, op, async () =>
        {
            var a = await WindowAsync(r, op).ConfigureAwait(true);
            return a.Ok || a.NeedsAdmin ? a : a with { Reason = $"{head}: {a.Reason}" };
        });
    }

    private async ValueTask<OpAnswer> WindowAsync(ProcRow r, string op)
    {
        var wait = TimeSpan.FromSeconds(4);
        var pids = (r.Top || (r.Kind == ProcKind.Window && r.Parent!.Top) ? r.App.Procs : new[] { (r.Pid, r.Created) })
            .Where(p => World.Find(p.Item1, p.Item2) is not null).Select(p => p.Item1).ToArray();
        if (pids.Length == 0) return OpAnswer.No("That process is no longer running.");
        var list = await Shell.Calls.AskAsync("layouts.windows", new JsonObject(), wait, retry: false).ConfigureAwait(true);
        if (!list.Ok) return OpAnswer.No($"Mantle could not list the windows ({list.Reason})");
        var by = WindowsBy(list.Result);
        var w = pids.SelectMany(p => by.GetValueOrDefault(p) ?? new List<ProcWindow>()).FirstOrDefault(x => r.Window is null || x.Hwnd == r.Window.Hwnd);
        if (w is null)
            return OpAnswer.No($"{r.App.Name} has no window on this desktop to {op switch { "switch" => "switch to", "front" => "bring to front", _ => op }}.");
        // already maximized: it stays as it is
        if (op == "maximize" && w.State == "max") return OpAnswer.Yes;
        var a = op is "minimize" or "maximize"
            ? await Shell.Calls.AskAsync("topbar.window", new JsonObject { ["hwnd"] = w.Hwnd, ["action"] = op == "minimize" ? "minimize" : "zoom", ["dryRun"] = Shell.Test }, wait, retry: false).ConfigureAwait(true)
            : await Shell.Calls.AskAsync("taskview.activate", new JsonObject { ["hwnd"] = w.Hwnd, ["dry"] = Shell.Test, ["dryRun"] = Shell.Test }, wait, retry: false).ConfigureAwait(true);
        if (!a.Ok && !a.NeedsAdmin && op is "switch" or "front"
            && await LateSwitch.CameAfterAll(w.Hwnd, a.Reason, a.TimedOut, Shell.Host.InFront, Shell.Host.Clock, Shell.Test).ConfigureAwait(true)) a = OpAnswer.Yes;
        if (a.Ok && op == "switch" && !Shell.Test && Shell.Settings.MinimizeOnUse) Shell.Host.Minimize();
        return Shell.Test && a.Ok ? a with { DryRun = true } : a;
    }

    private ValueTask<OpAnswer> DumpAsync(ProcRow r) => OnRow(r, "dump", async () =>
    {
        if (World.Find(r.Pid, r.Created) is null) return OpAnswer.No(TaskCalls.Gone);
        var (a, seen) = await DumpBody.WriteAsync(Shell, r.Name, r.Pid, r.Created).ConfigureAwait(true);
        // the dialog said it, unless it was closed before the end
        return a.Ok || seen ? Told(a) : a;
    });

    // ------------------------------------------------------------------ what came of it, on the row

    private static OpAnswer Told(OpAnswer a) => a with { Told = true };

    /// Does one thing for one row, once at a time, and says on the row what came of it.
    private async ValueTask<OpAnswer> OnRow(ProcRow r, string action, Func<ValueTask<OpAnswer>> go)
    {
        var said = r.Said;
        if (!_busy.Add((said.Key, action))) return OpAnswer.Cancel;
        try
        {
            if (_notes.Remove(said.Key)) _table.Again();
            return Tell(r, await go().ConfigureAwait(true));
        }
        finally { _busy.Remove((said.Key, action)); }
    }

    private OpAnswer Tell(ProcRow r, OpAnswer a)
    {
        if (a.Cancelled || a.Told || a.Quiet) return a;
        var said = r.Said;
        // the row is gone: the page says it instead
        if (World.Find(said.Pid, said.Created) is null) return a;
        var setUp = a.NeedsAdmin && !Shell.Calls.HasAdmin && Shell.Host.SetUpAdmin is not null;
        Write(said, a.Ok
            ? new RowNote(a.Reason ?? "Test Mantle: nothing was done.")
            : new RowNote(a.Reason ?? "It did not work, and no reason came back.", NoteLook.Bad, setUp ? TaskShell.SetUpDo : null, setUp ? "Set up administrator access" : null));
        return Told(a);
    }

    private void Write(ProcRow r, RowNote note)
    {
        _notes[r.Key] = new Local(note, Now);
        _table.Again();
        Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(NoteMs + 50), () => _table.Again());
    }

    private RowNote? NoteOf(ProcRow r)
    {
        if (r.Kind == ProcKind.Window || !Attached) return null;
        if (r.Closed) return World.Acts.StateOf(r.Key) is { } gone ? new RowNote(gone.Freed > 0 ? TaskMgrLook.Closed(gone.Freed) : "Closed", NoteLook.Good) : null;
        if (_asking.Contains(r.Key))
            return new RowNote(TaskMgrLook.ForceLine(r.Name), NoteLook.Bad, "forceyes", "Force close") { Danger = true, No = "forceno", NoLabel = "Cancel" };
        if (_notes.TryGetValue(r.Key, out var own) && Now - own.At > NoteMs) { _notes.Remove(r.Key); own = null; }
        var state = r.Top ? World.Acts.StateOf(r.Key) : null;
        if (own is not null && (state is null || own.At >= state.At)) return own.Note;
        if (state is null) return null;
        var old = Now - state.At > NoteMs;
        switch (state.State)
        {
            case "closing": return new RowNote(state.Why is null ? "Ending..." : "Ending... " + state.Why);
            case "trimming": return new RowNote("Trimming memory...");
            case "closed" or "trimmed": return null;   // a closed one has its own line above, a trimmed one the page's own note
            case "dry": return old ? null : new RowNote(state.Why ?? "Test Mantle: nothing was done.");
            case "still-running":
                var force = TaskMgrCore.ActionsFor(r.App).Force;
                return new RowNote(state.Why ?? "It is still running.", NoteLook.Bad, force ? "force" : null, force ? "Force close" : null);
            default:
                return new RowNote(state.Why is not { Length: > 0 } why ? "It did not work, and no reason came back." : why.StartsWith("Not ", StringComparison.Ordinal) ? why : (state.How == "taskkill_force" ? "Not force closed: " : "Not ended: ") + why, NoteLook.Bad);
        }
    }
}

/// <summary>The dialog of "Create memory dump file": first that it is being written, then where it is.</summary>
public sealed class DumpBody : AskBody
{
    private readonly TaskShell _shell;
    private OpAnswer? _answer;
    private bool _test;

    internal DumpBody(TaskShell shell, string name, int pid) { _shell = shell; Working = $"Dumping {name} (PID {pid})..."; }

    /// The whole of it, for Processes and Details alike: Windows' question if it has one, before anything is written, then the dialog.
    /// Seen: the dialog was still there when the answer came.
    internal static async ValueTask<(OpAnswer Answer, bool Seen)> WriteAsync(TaskShell shell, string name, int pid, string created)
    {
        ValueTask<OpAnswer> Ask(bool dry, bool sure)
        {
            var o = new JsonObject { ["pid"] = pid, ["created"] = created };
            if (dry) o["dryRun"] = true;
            if (sure) o["confirmed"] = true;
            return shell.Calls.AskAsync("taskmgr.dump", o, TimeSpan.FromSeconds(dry ? 12 : 120));
        }
        static OpAnswer Not(OpAnswer a) => a.Ok || a.NeedsAdmin ? a : a with { Reason = $"The dump file was not created: {a.Reason}" };

        var first = await Ask(true, false).ConfigureAwait(true);
        var yes = first.NeedsConfirm;
        if (yes)
        {
            var q = new Question(first.Title ?? first.Reason ?? "Are you sure?", first.Text) { Ok = first.Button ?? "Create dump file", Danger = true, Check = first.Check };
            if (!(await shell.Asks.AskAsync(q).ConfigureAwait(true)).Yes) return (OpAnswer.Cancel, false);
            if (shell.Test) first = await Ask(true, true).ConfigureAwait(true);
        }
        if (!first.Ok && !(yes && !shell.Test)) return (Not(first), false);

        var body = new DumpBody(shell, name, pid);
        var shown = shell.Asks.AskAsync(new Question("Dumping process") { Body = body, Width = 440 });
        var a = shell.Test ? first : await Ask(false, yes).ConfigureAwait(true);
        body.Done(a, shell.Test);
        var seen = !shown.IsCompleted;
        await shown.ConfigureAwait(true);
        return (Not(a), seen);
    }

    private string Working { get; }
    /// The file, or the one a test Mantle would have written. Null until it is done, and when it failed.
    public string? File => _answer is { Ok: true } a && a.Result.ValueKind == JsonValueKind.Object ? Json.Str(a.Result, "path") : null;
    public bool Failed => _answer is { Ok: false };
    /// Why the folder did not open.
    public string? Why { get; private set; }

    public override string? Title => _answer is null ? "Dumping process" : "Dump process";
    public override string? Text => _answer switch
    {
        null => Working,
        { Ok: false } a => $"The dump file was not created: {a.Reason}",
        _ when _test => "Test Mantle: no dump file was written." + (File is null ? "" : " It would have been:"),
        _ => "The file has been created successfully.",
    };
    public override string Focus => "ok";
    public override bool Ready => _answer is not null;
    public override IReadOnlyList<AskButton> Buttons
    {
        get
        {
            var ok = new AskButton("ok", "OK") { Primary = true, Off = !Ready };
            return File is null || _test ? new[] { ok } : new[] { new AskButton("open", "Open file location"), ok };
        }
    }

    internal void Done(OpAnswer answer, bool test) { _answer = answer; _test = test; Redraw(); }

    public override async ValueTask<bool> PressAsync(string button)
    {
        if (button != "open" || File is not { } file) return true;
        var a = await _shell.OutsideAsync(Outside.Reveal, file, "The file location did not open").ConfigureAwait(true);
        Why = a.Ok && !a.Aside ? null : a.Reason;
        if (Why is not null) Redraw();
        return Why is null;
    }
}
