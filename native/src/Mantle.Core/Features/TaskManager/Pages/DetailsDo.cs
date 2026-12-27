using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// What the Details page does to a process. Each thing goes by number and start time, once at a time, and says on the row
/// what came of it.
public sealed partial class DetailsPage
{
    private const string NoPath = "Windows did not let Mantle see where its file is", ChooseFirst = "Choose a process first",
        PropertiesIcon = "M4 2.5h5l3 3v8H4z M9 2.5v3h3 M6 8.5h4 M6 11h4",
        TreeHead = "The process tree was not ended";
    /// How long a good or a test word stays on the row. A failure stays until the next try.
    private static readonly TimeSpan GoodTime = TimeSpan.FromSeconds(15), LookAgain = TimeSpan.FromSeconds(3);
    private static readonly (string Id, string Label)[] Priorities =
        { ("realtime", "Realtime"), ("high", "High"), ("abovenormal", "Above normal"), ("normal", "Normal"), ("belownormal", "Below normal"), ("low", "Low") };

    private readonly Dictionary<string, RowNote> _notes = new(StringComparer.Ordinal);
    private readonly HashSet<(string Key, string Action)> _busy = new();

    /// Where the last dump file of a row is.
    private readonly Dictionary<string, string> _dumps = new(StringComparer.Ordinal);

    private RowNote? NoteOf(DetailsRow r) => _notes.GetValueOrDefault(r.Key);
    private static RowNote Good(string words) => new(words, NoteLook.Good);

    // ------------------------------------------------------------------ the buttons and the menu

    public override IReadOnlyList<PageCommand> Commands
    {
        get
        {
            var r = _table.SelectedRow;
            return new[]
            {
                new PageCommand("end", "End task", ProcIcons.End) { Keys = "Delete", Off = r is null ? "End task (choose a process first)" : WhyNoEnd(r) },
                new PageCommand("properties", "Properties", PropertiesIcon) { Off = r is null ? "Properties (choose a process first)" : WhyNoPath(r) },
                new PageCommand("eff", "Efficiency mode", ProcIcons.Leaf) { Off = r is null ? "Efficiency mode (choose a process first)" : null, Checked = r is not null && Saves(r) },
            };
        }
    }

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row)
    {
        if (row is not TableItem<DetailsRow> { Row: { } r }) return Array.Empty<MenuItem>();
        var now = PriorityOf(r);
        return new[]
        {
            new MenuItem("End task", "end") { Keys = "Delete", Off = WhyNoEnd(r) },
            new MenuItem("End process tree", "endtree") { Off = WhyNoEnd(r) },
            new MenuItem("Efficiency mode", "eff") { Checked = Saves(r) },
            MenuItem.Separator,
            new MenuItem("Set priority", "") { Items = Priorities.Select(p => new MenuItem(p.Label, "priority:" + p.Id) { Radio = true, Checked = p.Id == now }).ToArray() },
            new MenuItem("Set affinity", "affinity"),
            MenuItem.Separator,
            new MenuItem("Analyze wait chain", "wait"),
            new MenuItem("UAC virtualization", "uac") { Checked = r.UacVirt == "Enabled", Off = WhyNoUac(r) },
            new MenuItem("Create memory dump file", "dump"),
            MenuItem.Separator,
            new MenuItem("Open file location", "reveal") { Off = WhyNoPath(r) },
            new MenuItem("Search online", "search"),
            new MenuItem("Properties", "properties") { Off = WhyNoPath(r) },
            new MenuItem("Go to service(s)", "services"),
        };
    }

    private static string? WhyNoEnd(DetailsRow r) => TaskShell.WhyNeverEnded(r.Pid, r.Name);
    private string? WhyNoPath(DetailsRow r) => string.IsNullOrEmpty(r.Path) ? WhyNot(r, "path") : null;
    private static bool Saves(DetailsRow r) => r.Efficiency == true || r.Status == "Efficiency mode";
    private static string? PriorityOf(DetailsRow r) => r.BasePriority?.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant() is { } p ? p == "idle" ? "low" : p : null;
    private string? WhyNoUac(DetailsRow r) => r.UacVirt switch
    {
        "Enabled" or "Disabled" => null,
        null => WhyNot(r, "uacVirt"),
        var state => $"UAC virtualization is {char.ToLowerInvariant(state[0])}{state[1..]} for this process",
    };

    // ------------------------------------------------------------------ pressed

    /// Delete, Alt+E. A key that is held down is one press: while the question or the ending is still there, the next ones are nothing.
    public override ValueTask<OpAnswer>? EndTask() => _table.SelectedRow is not { } r ? null
        : _busy.Contains((r.Key, "end")) ? new(OpAnswer.Cancel) : AskAndEndAsync(r);

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        if (((row ?? _table.Selected) as TableItem<DetailsRow>)?.Row is not { } r) return OpAnswer.No(ChooseFirst + ".");
        if (id.StartsWith("priority:", StringComparison.Ordinal)) return await PriorityAsync(r, id[9..]).ConfigureAwait(true);
        return id switch
        {
            "end" => await AskAndEndAsync(r).ConfigureAwait(true),
            "endtree" => await EndTreeAsync(r).ConfigureAwait(true),
            "eff" => await EfficiencyAsync(r).ConfigureAwait(true),
            "affinity" => await AffinityAsync(r).ConfigureAwait(true),
            "wait" => await WaitAsync(r).ConfigureAwait(true),
            "uac" => await UacAsync(r).ConfigureAwait(true),
            "dump" => await DumpAsync(r).ConfigureAwait(true),
            "reveal" or "properties" when WhyNoPath(r) is { } why => OpAnswer.No(why + "."),
            "reveal" => await OnRow(r, id, () => Shell.OutsideAsync(Outside.Reveal, r.Path!, "The file location did not open")).ConfigureAwait(true),
            "properties" => await OnRow(r, id, () => Shell.OpAsync(new Op("taskmgr.properties", new JsonObject { ["path"] = r.Path }) { Head = "Properties did not open" })).ConfigureAwait(true),
            "dumploc" when _dumps.GetValueOrDefault(r.Key) is { } file => await OnRow(r, id, () => Shell.OutsideAsync(Outside.Reveal, file, "The file location did not open")).ConfigureAwait(true),
            "search" => await OnRow(r, id, () => Shell.OutsideAsync(Outside.Url, "https://www.bing.com/search?q=" + Uri.EscapeDataString(r.Name.Length > 200 ? r.Name[..200] : r.Name), "The search did not open")).ConfigureAwait(true),
            "services" => await ServicesAsync(r).ConfigureAwait(true),
            TaskShell.SetUpDo => await Shell.PickAsync(TaskShell.SetUpDo).ConfigureAwait(true),
            _ => OpAnswer.No(TaskCalls.NoCommand(id)),
        };
    }

    /// <summary>End task on this page: Windows asks here before it ends any process, unlike on Processes. The helper program is asked
    /// first, without ending anything: where it has a question of its own (a Windows, critical or Mantle process) only that one is
    /// shown. After the yes it is the same road as on Processes, which looks again whether the process is still there.</summary>
    private ValueTask<OpAnswer> AskAndEndAsync(DetailsRow r) => OnRow(r, "end", async () =>
    {
        if (WhyNoEnd(r) is { } never) return OpAnswer.No($"{TaskShell.NotEnded}: {never}");
        if (World.Find(r.Pid, r.Created) is null) return OpAnswer.No(TaskCalls.Gone);
        var args = Ids(r);
        args["tree"] = false; args["force"] = true; args["dryRun"] = true;
        var before = await Shell.Calls.AskAsync("taskmgr.endpid", args, TimeSpan.FromSeconds(12)).ConfigureAwait(true);
        if (!before.NeedsConfirm)
        {
            if (!before.Ok) return before with { Reason = $"{TaskShell.NotEnded}: {before.Reason}" };
            var q = new Question($"Do you want to end {r.Name}?",
                "If an open program is associated with this process, it will close and you will lose any unsaved data. If you end a system process, it might result in system instability. Are you sure you want to continue?")
                { Ok = "End process" };
            if (!(await Shell.Asks.AskAsync(q).ConfigureAwait(true)).Yes) return OpAnswer.Cancel;
        }
        Write(r, new RowNote("Ending..."));
        var a = await EndNowAsync(r).ConfigureAwait(true);
        return a.Ok && !a.DryRun ? a with { Told = true } : a;    // "Ending..." stays until the row goes, or until it is still there
    });

    /// The wait chain's button: its tick was the question.
    private ValueTask<OpAnswer> EndAsync(DetailsRow r) => OnRow(r, "end", () =>
        WhyNoEnd(r) is { } never ? new(OpAnswer.No($"{TaskShell.NotEnded}: {never}")) : EndNowAsync(r), "Ending...");

    private ValueTask<OpAnswer> EndNowAsync(DetailsRow r) => Shell.EndAsync(new[] { (r.Pid, r.Created) }, late => Tell(r, late));

    /// Windows asks before it ends a tree, every time. The helper program walks the tree itself: number and start time of each.
    private ValueTask<OpAnswer> EndTreeAsync(DetailsRow r) => OnRow(r, "endtree", async () =>
    {
        if (WhyNoEnd(r) is { } never) return OpAnswer.No($"{TreeHead}: {never}");
        var a = await Shell.OpOnAsync("taskmgr.endpid", r.Pid, r.Created, new JsonObject { ["tree"] = true, ["force"] = true }, op => op with
        {
            Head = TreeHead, OkWord = "End process tree", Timeout = TimeSpan.FromSeconds(12),
            Ask = new Question($"Do you want to end the process tree of {r.Name}?",
                "If open programs are associated with this process tree, they will close and you will lose any unsaved data. If you end a system process, it might result in system instability. Are you sure you want to continue?")
                { Ok = "End process tree" },
        }).ConfigureAwait(true);
        if (a.Ok && !a.DryRun)
            Shell.Host.Clock.Later(LookAgain, () => { if (World.Find(r.Pid, r.Created) is not null && _notes.ContainsKey(r.Key)) Tell(r, OpAnswer.No($"{TreeHead}: {TaskShell.StillThere}")); });
        return a;
    }, "Ending the process tree...");

    private ValueTask<OpAnswer> PriorityAsync(DetailsRow r, string cls)
    {
        var label = Priorities.FirstOrDefault(p => p.Id == cls).Label;
        if (label is null) return new(OpAnswer.No("Choose Realtime, High, Above normal, Normal, Below normal or Low."));
        return OnRow(r, "priority", () => Shell.OpOnAsync("taskmgr.priority", r.Pid, r.Created, new JsonObject { ["cls"] = cls }, op => op with
        {
            Head = "Priority not changed", OkWord = "Change priority",
            Ask = new Question($"Do you want to change the priority of {r.Name}?", "Changing the priority of certain processes could cause system instability.") { Ok = "Change priority" },
        }), $"Setting priority to {label}...", _ => Good($"Priority set to {label}"));
    }

    private ValueTask<OpAnswer> UacAsync(DetailsRow r)
    {
        if (WhyNoUac(r) is { } off) return new(OpAnswer.No(off + "."));
        var on = r.UacVirt != "Enabled";
        return OnRow(r, "uac", () => Shell.OpOnAsync("taskmgr.uacvirt", r.Pid, r.Created, new JsonObject { ["on"] = on }, op => op with
        {
            Head = "UAC virtualization not changed", OkWord = "Change virtualization",
            Ask = new Question($"Do you want to change UAC virtualization for {r.Name}?", "Changing UAC virtualization might cause problems with this program. Are you sure you want to continue?") { Ok = "Change virtualization" },
        }), null, _ => Good($"UAC virtualization {(on ? "enabled" : "disabled")}"));
    }

    private ValueTask<OpAnswer> EfficiencyAsync(DetailsRow r)
    {
        var on = !Saves(r);
        var ask = on && Shell.Settings.AskBeforeEfficiency
            ? new Question("Turn on Efficiency mode?", $"Efficiency mode lowers the priority of {r.Name} and improves power efficiency. This might cause instability for some processes.")
            { Ok = "Turn on Efficiency mode", Option = "Don't ask me again" }
            : null;
        return OnRow(r, "eff", () => Shell.OpOnAsync("taskmgr.efficiency", r.Pid, r.Created, new JsonObject { ["on"] = on }, op => op with
        {
            Head = "Efficiency mode not changed", OkWord = "Turn on Efficiency mode", Ask = ask,
            Option = () => _ = Shell.SetAsync("askBeforeEfficiency", JsonValue.Create(false)),
        }));
    }

    private ValueTask<OpAnswer> AffinityAsync(DetailsRow r) => OnRow(r, "affinity", async () =>
    {
        if (World.Find(r.Pid, r.Created) is null) return OpAnswer.No(TaskCalls.Gone);
        var body = new AffinityBody();
        var shown = Shell.Asks.AskAsync(new Question("Processor affinity", $"Which processors are allowed to run {r.Name}?") { Body = body, Width = 400 });
        body.Read(await Shell.Calls.AskAsync("taskmgr.affinityget", Ids(r), TimeSpan.FromSeconds(5)).ConfigureAwait(true));
        if (!(await shown.ConfigureAwait(true)).Yes || body.Mask == 0) return OpAnswer.Cancel;
        Write(r, new RowNote("Setting affinity..."));
        // the helper program reads the mask as a decimal number
        return await Shell.OpOnAsync("taskmgr.affinity", r.Pid, r.Created, new JsonObject { ["mask"] = body.Mask.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            op => op with { Head = "Affinity not changed" }).ConfigureAwait(true);
    }, null, _ => Good("Affinity set"));

    private async ValueTask<OpAnswer> WaitAsync(DetailsRow r)
    {
        WaitBody? body = null;
        AskAnswer? said = null;
        var a = await OnRow(r, "wait", async () =>
        {
            if (World.Find(r.Pid, r.Created) is null) return OpAnswer.No(TaskCalls.Gone);
            body = new WaitBody(r, NameOf, Shell.Calls.HasAdmin || Shell.Host.SetUpAdmin is null ? null : "Set up administrator access");
            var shown = Shell.Asks.AskAsync(new Question(WaitBody.Heading) { Body = body, Width = 480 });
            body.Read(await Shell.Calls.AskAsync("taskmgr.waitchain", Ids(r), TimeSpan.FromSeconds(10)).ConfigureAwait(true));
            said = await shown.ConfigureAwait(true);
            return OpAnswer.Yes;
        }).ConfigureAwait(true);
        if (said is not { Yes: true } || body is null) return a;
        if (said.Button == TaskShell.SetUpDo) return await Shell.PickAsync(TaskShell.SetUpDo).ConfigureAwait(true);
        // after the dialog has closed, so that a critical process's own question is not behind it
        foreach (var (pid, created) in body.Chosen)
        {
            if (Find(pid) is { } row && row.Created == created) await EndAsync(row).ConfigureAwait(true);
            else Tell(r, OpAnswer.No($"PID {pid} was not ended: it is not in the list any more"));
        }
        return a;

        DetailsRow? Find(int pid) => _table.Rows.Select(x => x.Row).OfType<DetailsRow>().FirstOrDefault(x => x.Pid == pid);
        (string Name, string Created)? NameOf(int pid) => Find(pid) is { } x ? (x.Name, x.Created) : null;
    }

    /// The same steps, dialog and words as on Processes.
    private ValueTask<OpAnswer> DumpAsync(DetailsRow r) => OnRow(r, "dump", async () =>
    {
        if (World.Find(r.Pid, r.Created) is null) return OpAnswer.No(TaskCalls.Gone);
        // the row says it too: the path is still there once the dialog is gone
        return (await DumpBody.WriteAsync(Shell, r.Name, r.Pid, r.Created).ConfigureAwait(true)).Answer;
    }, null, a =>
    {
        if (a.Result.ValueKind != JsonValueKind.Object || Json.Str(a.Result, "path") is not { Length: > 0 } path) return Good("The file has been created successfully.");
        _dumps[r.Key] = path;
        return new RowNote($"The file has been created successfully: {path}", NoteLook.Good, "dumploc", "Open file location");
    });

    private ValueTask<OpAnswer> ServicesAsync(DetailsRow r) => OnRow(r, "services", async () =>
    {
        if (World.Find(r.Pid, r.Created) is null) return OpAnswer.No(TaskCalls.Gone);
        var a = await Shell.Calls.AskAsync("taskmgr.servicesByPid", new JsonObject { ["pid"] = r.Pid }, TimeSpan.FromSeconds(6), retry: false).ConfigureAwait(true);
        if (!a.Ok) return a.NeedsAdmin ? a : a with { Reason = $"Its services were not found: {a.Reason}" };
        var names = a.Result.ValueKind == JsonValueKind.Object && a.Result.TryGetProperty("names", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!).ToArray() : Array.Empty<string>();
        if (names.Length == 0) return Said(r, new RowNote($"No services run in {r.Name} (PID {r.Pid})."), OpAnswer.Yes);
        Shell.Go("services", new PageArg(r.Pid, r.Created, string.Join("\n", names)));
        return OpAnswer.Yes with { Told = true };
    });

    private static JsonObject Ids(DetailsRow r) => new() { ["pid"] = r.Pid, ["created"] = r.Created };

    // ------------------------------------------------------------------ what came of it, on the row

    /// <summary>Does one thing for one row, once at a time. <paramref name="busy"/> is on the row while it is at work and
    /// nothing is asked; <paramref name="done"/> makes the words of a success, and without it a success says nothing.</summary>
    private async ValueTask<OpAnswer> OnRow(DetailsRow r, string action, Func<ValueTask<OpAnswer>> go, string? busy = null, Func<OpAnswer, RowNote>? done = null)
    {
        if (!_busy.Add((r.Key, action)))
            return OpAnswer.No($"{(r.Name.Length > 0 ? r.Name : "That process")}: the last change is still being made. Try again in a moment.");
        try
        {
            Write(r, busy is null ? null : new RowNote(busy));
            var a = await go().ConfigureAwait(true);
            if (a.Told) return a;
            if (a.Cancelled) { Write(r, null); return a; }
            if (!a.Quiet) return Tell(r, a);
            if (done is not null) return Said(r, done(a), a);
            // "Ending..." stays until the row goes, or until it is still there
            if (busy is null) Write(r, null);
            return a;
        }
        finally { _busy.Remove((r.Key, action)); }
    }

    private OpAnswer Tell(DetailsRow r, OpAnswer a)
    {
        // the row is gone: the page says it instead
        if (_table[r.Key] is null) return a;
        if (a.Ok) return Said(r, new RowNote(a.Reason ?? "Test Mantle: nothing was changed."), a);
        var setUp = a.NeedsAdmin && !Shell.Calls.HasAdmin && Shell.Host.SetUpAdmin is not null;
        Write(r, new RowNote(a.Reason ?? "It did not work, and no reason came back.", NoteLook.Bad, setUp ? TaskShell.SetUpDo : null, setUp ? "Set up administrator access" : null));
        return a with { Told = true };
    }

    /// A word that goes by itself.
    private OpAnswer Said(DetailsRow r, RowNote note, OpAnswer a)
    {
        Write(r, note);
        Shell.Host.Clock.Later(GoodTime, () => { if (ReferenceEquals(_notes.GetValueOrDefault(r.Key), note)) Write(r, null); });
        return a with { Told = true };
    }

    private void Write(DetailsRow r, RowNote? note)
    {
        if (note is null) { if (!_notes.Remove(r.Key)) return; }
        else if (_table[r.Key] is null) return;
        else _notes[r.Key] = note;
        _table.Again();
    }
}
