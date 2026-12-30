using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.Pages.DetailsRig;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// What the buttons and the menu of the Details page do, against a made-up helper program.
public sealed class DetailsDoTests
{
    private const string Done = """{"ok":true}""", Pc = "Windows says no",
        Denied = """{"ok":false,"how":"none","needsAdmin":true,"why":"access denied: it runs as administrator or another user"}""",
        Critical = """{"ok":false,"needsConfirm":true,"kind":"critical","confirm":{"title":"Do you want to end the system process 'Host Process'?","body":"Ending this process will shut down the operating system immediately.","check":"Abandon unsaved data and shut down.","button":"Shut down"}}""";

    private static void T(Func<ShellRig, Task> body, bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null) => HostLoop.Run(async (_, time) =>
    {
        var r = await Open(Make(time), test, admin, setUp);
        await body(r);
        Assert.Null(r.Shell.Asks.Now);
        r.Shell.Close();
    });
    private static OpenAsk Now(ShellRig r) => r.Shell.Asks.Now ?? throw new InvalidOperationException("nothing is asked");
    private static string Id(int pid) => $"{{\"pid\":{pid},\"created\":\"{pid * 7}\"";

    // ------------------------------------------------------------------ what is there to press

    [Fact]
    public void The_command_bar_has_Windows_four_buttons_and_says_why_one_is_off() => T(r =>
    {
        Assert.Equal(new[] { "Run new task", "End task", "Properties", "Efficiency mode" }, r.Shell.Commands.Select(c => c.Label));
        Assert.Equal(new[] { "End task (choose a process first)", "Properties (choose a process first)", "Efficiency mode (choose a process first)" }, r.Shell.Commands.Skip(1).Select(c => c.Off));
        r.List().Select(Pad);
        Assert.All(r.Shell.Commands, c => Assert.Null(c.Off));
        Assert.NotEqual(true, r.Shell.Commands[3].Checked);
        r.List().Select(Draw);
        Assert.Equal(true, r.Shell.Commands[3].Checked);
        r.List().Select(Sys);
        Assert.Equal(TaskShell.WhyNeverEnded(4, "System"), r.Shell.Commands[1].Off);
        Assert.Equal("Windows keeps this one to itself", r.Shell.Commands[2].Off);
        return Task.CompletedTask;
    });

    [Fact]
    public void The_row_menu_is_Windows_in_its_order() => T(r =>
    {
        Assert.Equal("End task / End process tree / Efficiency mode / - / Set priority / Set affinity / - / Analyze wait chain / UAC virtualization / Create memory dump file / - / Open file location / Search online / Properties / Go to service(s)", r.Menu(Pad));
        Assert.Contains("[x] Efficiency mode", r.Menu(Draw));
        Assert.Contains("[x] UAC virtualization", r.Menu(Draw));
        Assert.Equal("Realtime / High / Above normal / [x] Normal / Below normal / Low", r.Entry(Pad, "Set priority").Items!.Words());
        Assert.Equal("Realtime / High / [x] Above normal / Normal / Below normal / Low", r.Entry(Draw, "Set priority").Items!.Words());
        Assert.Equal("Realtime / High / Above normal / Normal / Below normal / [x] Low", r.Entry(Host, "Set priority").Items!.Words());
        Assert.StartsWith("(End task) / (End process tree)", r.Menu(Sys));
        Assert.Equal("UAC virtualization is not allowed for this process", r.Entry(Host, "UAC virtualization").Off);
        Assert.Equal("Windows did not let Mantle read this for this process", r.Entry(Other, "UAC virtualization").Off);
        Assert.Equal("Windows did not let Mantle see where its file is", r.Entry(Other, "Properties").Off);
        Assert.Equal(r.Entry(Other, "Properties").Off, r.Entry(Other, "Open file location").Off);
        r.List().Select(Pad);
        r.Shell.ShowRowMenu(Pad);
        Assert.Equal("End task", r.Shell.Menu!.Model.Items[0].Label);
        r.Shell.CloseMenu();
        return Task.CompletedTask;
    });

    // ------------------------------------------------------------------ End task and the tree

    [Theory]
    [InlineData("Delete", false)]
    [InlineData("E", true)]
    public void Delete_and_Alt_E_ask_once_however_long_they_are_held(string key, bool alt) => T(async r =>
    {
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.endpid"] = a => a["dryRun"] is not null ? new(gate.Task) : new(ShellRig.Ok(Done));
        r.List().Select(Pad);
        void Press()
        {
            if (alt) r.Shell.Press(new(key, Alt: true));
            else if (r.List().Press(TableKey.Delete, 10) == TableAsk.Delete) _ = r.Shell.EndTaskAsync();
        }
        Press(); Press(); await r.Settle();                         // held before the question is there
        gate.SetResult(ShellRig.Ok(Done)); await r.Settle();
        var asked = Now(r);
        Assert.Equal("Do you want to end notes.exe?", asked.Title);
        Press(); Press(); await r.Settle();                         // and behind it
        Assert.Same(asked, Now(r));
        Assert.Empty(r.Shell.Notes);
        Assert.Equal(1, r.Count("taskmgr.endpid"));
        await asked.PressAsync("ok"); await r.Settle();
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal((2, 10, false), (r.Count("taskmgr.endpid"), r.Last("taskmgr.endpid").Args["pid"]!.GetValue<int>(), r.Last("taskmgr.endpid").Flag("dryRun")));
    });

    [Fact]
    public void End_task_asks_Windows_question_and_a_yes_ends_that_process_with_force() => T(async r =>
    {
        r.Answer("taskmgr.endpid", """{"ok":true,"how":"terminate","pids":[10],"failed":[]}""");
        r.List().Select(Pad);
        var going = r.Shell.EndTaskAsync().AsTask(); await r.Settle();
        Assert.Equal(("Do you want to end notes.exe?", "If an open program is associated with this process, it will close and you will lose any unsaved data. If you end a system process, it might result in system instability. Are you sure you want to continue?"),
            (Now(r).Title, Now(r).Text));
        Assert.Equal(new[] { "End process", "Cancel" }, Now(r).Buttons.Select(b => b.Label));
        Assert.Equal("cancel", Now(r).Focus);
        Assert.Equal("", r.NoteAt(Pad));                            // nothing is being ended yet
        Assert.Equal((1, true), (r.Count("taskmgr.endpid"), r.Last("taskmgr.endpid").Flag("dryRun")));
        await Now(r).PressAsync("ok"); await going;
        var a = r.Last("taskmgr.endpid").Args;
        Assert.False(r.Last("taskmgr.endpid").Flag("dryRun"));
        Assert.Equal((10, "70", false, true), (a["pid"]!.GetValue<int>(), a["created"]!.GetValue<string>(), a["tree"]?.GetValue<bool>() ?? false, a["force"]!.GetValue<bool>()));
        Assert.Equal(2, r.Count("taskmgr.endpid"));                 // the look before, and the one that ends it
        Assert.Equal(0, r.Count("taskmgr.close"));
        Assert.Equal("Ending...", r.NoteAt(Pad));
        r.Gone(10);
        await r.Next();
        Assert.DoesNotContain("notes.exe", r.Names());
    });

    [Fact]
    public void Cancel_ends_nothing_and_leaves_no_word() => T(async r =>
    {
        r.Answer("taskmgr.endpid", Done);
        var going = await r.Begin("end", Pad);
        Now(r).Cancel();
        Assert.True((await going).Cancelled);
        await r.Settle();
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.endpid")), c => Assert.True(c.Flag("dryRun")));
        Assert.Equal("", r.NoteAt(Pad));
        Assert.Empty(r.Shell.Notes);
        Assert.Contains("notes.exe", r.Names());
    });

    [Fact]
    public void One_that_ended_while_its_question_was_open_is_said_and_not_ended() => T(async r =>
    {
        r.Answer("taskmgr.endpid", Done);
        // gone from the list of processes, its row still there
        var going = await r.Begin("end", Pad);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(2000, Procs().Where(p => !p.Contains("\"pid\":10,")).ToArray()));
        await r.Next();
        await Now(r).PressAsync("ok"); await going;
        Assert.Contains(TaskCalls.Gone, r.NoteAt(Pad));
        // and one whose row went too: the page says it
        going = await r.Begin("end", Draw);
        r.Gone(10, 20);
        await r.Next();
        await Now(r).PressAsync("ok"); await going;
        Assert.DoesNotContain("draw.exe", r.Names());
        Assert.Contains(r.Shell.Notes, n => n.Text == TaskCalls.Gone);
        Assert.Equal(2, r.Count("taskmgr.endpid"));
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.endpid")), c => Assert.True(c.Flag("dryRun")));
    });

    [Fact]
    public void A_process_that_is_still_there_and_a_refusal_say_so_on_the_row() => T(async r =>
    {
        r.Answer("taskmgr.endpid", """{"ok":true,"how":"terminate","pids":[10],"failed":[]}""");
        await r.Yes("end", Pad);
        await r.Pass(3100); await r.Settle();
        Assert.Contains(TaskShell.StillThere, r.NoteAt(Pad));
        r.Fail("taskmgr.endpid", Pc);
        await r.Shell.PickAsync("end", r.Item(Draw));
        Assert.Equal($"Not ended: {Pc}", r.NoteAt(Draw));
        Assert.Equal(NoteLook.Bad, r.Item(Draw).Note!.Look);
    });

    [Fact]
    public void What_Windows_never_ends_is_not_even_tried() => T(async r =>
    {
        foreach (var id in new[] { "end", "endtree" })
        {
            await r.Shell.PickAsync(id, r.Item(Sys));
            Assert.Contains(TaskShell.WhyNeverEnded(4, "System")!, r.NoteAt(Sys));
        }
        Assert.Equal(0, r.Count("taskmgr.endpid"));
    });

    [Theory]
    [InlineData("end")]
    [InlineData("endtree")]
    [InlineData("eff")]
    [InlineData("priority:high")]
    [InlineData("uac")]
    [InlineData("properties")]
    [InlineData("reveal")]
    [InlineData("search")]
    public void A_test_Mantle_changes_nothing_and_says_that_it_did_not(string id) => T(async r =>
    {
        foreach (var v in new[] { "taskmgr.endpid", "taskmgr.efficiency", "taskmgr.priority", "taskmgr.uacvirt", "taskmgr.properties" }) r.Answer(v, """{"ok":true,"dryRun":true}""");
        var going = await r.Begin(id, Pad);
        if (r.Shell.Asks.Now is { } ask) await ask.PressAsync("ok");
        await going;
        Assert.StartsWith("Test Mantle", r.NoteAt(Pad));
        Assert.All(r.Calls.Where(c => c.Args.ContainsKey("pid") && !c.Is("taskmgr.details")), c => Assert.True(c.Flag("dryRun")));
        Assert.Empty(r.Opened);
    }, test: true);

    [Fact]
    public void The_tree_is_asked_first_with_Windows_words_and_only_a_yes_ends_it() => T(async r =>
    {
        r.Answer("taskmgr.endpid", """{"ok":true,"how":"terminate","pids":[10,20],"failed":[]}""");
        var going = await r.Begin("endtree", Pad);
        Assert.Equal("Do you want to end the process tree of notes.exe?", Now(r).Title);
        Assert.StartsWith("If open programs are associated with this process tree, they will close", Now(r).Text);
        Assert.Equal(new[] { "End process tree", "Cancel" }, Now(r).Buttons.Select(b => b.Label));
        Assert.Equal("cancel", Now(r).Focus);
        Now(r).Cancel();
        Assert.True((await going).Cancelled);
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.endpid")), c => Assert.True(c.Flag("dryRun")));
        Assert.Equal("", r.NoteAt(Pad));
        await r.Yes("endtree", Pad);
        var a = r.Last("taskmgr.endpid");
        Assert.Equal((true, true, false), (a.Flag("tree"), a.Flag("force"), a.Flag("dryRun")));
        Assert.StartsWith(Id(10), a.Args.InOrder());
        Assert.Equal("Ending the process tree...", r.NoteAt(Pad));
    });

    [Fact]
    public void A_critical_process_gets_only_the_helpers_own_question_and_its_tick_opens_the_button() => T(async r =>
    {
        r.Own["taskmgr.endpid"] = a => new(ShellRig.Ok(a["confirmed"]?.GetValueKind() == System.Text.Json.JsonValueKind.True ? Done : Critical));
        foreach (var id in new[] { "end", "endtree" })
        {
            var going = await r.Begin(id, Host);
            Assert.Equal("Do you want to end the system process 'Host Process'?", Now(r).Title);
            Assert.Equal("Abandon unsaved data and shut down.", Now(r).Question.Check);
            Assert.Equal(("Shut down", true), (Now(r).Buttons[0].Label, Now(r).Buttons[0].Off));
            Now(r).Tick(true);
            Assert.False(Now(r).Buttons[0].Off);
            await Now(r).PressAsync("ok");
            await going;
            Assert.True(r.Last("taskmgr.endpid").Flag("confirmed"));
            Assert.Null(r.Shell.Asks.Now);
        }
    });

    // ------------------------------------------------------------------ priority, UAC, Efficiency mode

    [Theory]
    [InlineData("realtime", "Realtime")]
    [InlineData("high", "High")]
    [InlineData("abovenormal", "Above normal")]
    [InlineData("normal", "Normal")]
    [InlineData("belownormal", "Below normal")]
    [InlineData("low", "Low")]
    public void A_priority_is_asked_set_and_said(string cls, string label) => T(async r =>
    {
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.priority"] = a => a["dryRun"]?.GetValue<bool>() == true ? new(ShellRig.Ok(Done)) : new(gate.Task);
        var going = await r.Begin("priority:" + cls, Pad);
        Assert.Equal(("Do you want to change the priority of notes.exe?", "Changing the priority of certain processes could cause system instability.", "Change priority"),
            (Now(r).Title, Now(r).Text, Now(r).Buttons[0].Label));
        var ok = Now(r).PressAsync("ok"); await r.Settle();
        Assert.Equal($"Setting priority to {label}...", r.NoteAt(Pad));
        gate.SetResult(ShellRig.Ok(Done));
        await ok; await going;
        Assert.Equal(Id(10) + $",\"cls\":\"{cls}\"}}", r.Last("taskmgr.priority").Args.InOrder());
        Assert.Equal($"Priority set to {label}", r.NoteAt(Pad));
        await r.Pass(15100);
        Assert.Equal("", r.NoteAt(Pad));
    });

    [Fact]
    public void A_priority_the_helper_asks_about_is_asked_once_and_an_unknown_one_not_at_all() => T(async r =>
    {
        r.Own["taskmgr.priority"] = a => new(ShellRig.Ok(a["confirmed"] is not null ? Done : Critical));
        var going = await r.Begin("priority:high", Host);
        Assert.Equal("Do you want to end the system process 'Host Process'?", Now(r).Title);
        Now(r).Tick(true);
        await Now(r).PressAsync("ok"); await going;
        Assert.Null(r.Shell.Asks.Now);
        Assert.True(r.Last("taskmgr.priority").Flag("confirmed"));
        var n = r.Count("taskmgr.priority");
        await r.Shell.PickAsync("priority:turbo", r.Item(Pad));
        Assert.Equal(n, r.Count("taskmgr.priority"));
    });

    [Fact]
    public void UAC_virtualization_goes_the_other_way_and_only_where_Windows_allows_it() => T(async r =>
    {
        r.Answer("taskmgr.uacvirt", Done);
        var going = await r.Begin("uac", Pad);
        Assert.Equal(("Do you want to change UAC virtualization for notes.exe?", "Change virtualization"), (Now(r).Title, Now(r).Buttons[0].Label));
        await Now(r).PressAsync("ok"); await going;
        Assert.Equal((true, "UAC virtualization enabled"), (r.Last("taskmgr.uacvirt").Flag("on"), r.NoteAt(Pad)));
        await r.Yes("uac", Draw);
        Assert.Equal((false, "UAC virtualization disabled"), (r.Last("taskmgr.uacvirt").Flag("on"), r.NoteAt(Draw)));
        var n = r.Count("taskmgr.uacvirt");
        await r.Shell.PickAsync("uac", r.Item(Host));
        Assert.Equal(n, r.Count("taskmgr.uacvirt"));
    });

    [Fact]
    public void Efficiency_mode_asks_until_it_is_told_not_to_and_turning_it_off_never_asks() => T(async r =>
    {
        r.Answer("taskmgr.efficiency", Done);
        var going = await r.Begin("eff", Pad);
        Assert.Equal(("Turn on Efficiency mode?", "Don't ask me again"), (Now(r).Title, Now(r).Question.Option));
        Now(r).Cancel(); await going;
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.efficiency")), c => Assert.True(c.Flag("dryRun")));
        Assert.True(r.Shell.Settings.AskBeforeEfficiency);
        going = await r.Begin("eff", Pad);
        Now(r).SetOption(true);
        await Now(r).PressAsync("ok"); await going; await r.Settle();
        Assert.Equal(Id(10) + ",\"on\":true}", r.Last("taskmgr.efficiency").Args.InOrder());
        Assert.False(r.Shell.Settings.AskBeforeEfficiency);
        Assert.Contains(r.Saved.Values, v => v.ToJsonString().Contains("\"askBeforeEfficiency\":false"));
        await r.Shell.PickAsync("eff", r.Item(MadeUp));      // nothing is asked any more
        Assert.Equal(Id(60) + ",\"on\":true}", r.Last("taskmgr.efficiency").Args.InOrder());
        await r.Shell.PickAsync("eff", r.Item(Draw));
        Assert.Equal(Id(20) + ",\"on\":false}", r.Last("taskmgr.efficiency").Args.InOrder());
    });

    // ------------------------------------------------------------------ affinity

    private static async Task<(Task<OpAnswer> Going, AffinityBody Body)> Affinity(ShellRig r, string answer, string row = Pad)
    {
        r.Answer("taskmgr.affinityget", answer);
        r.Answer("taskmgr.affinity", Done);
        var going = await r.Begin("affinity", row);
        return (going, Assert.IsType<AffinityBody>(Now(r).Question.Body));
    }

    [Fact]
    public void Affinity_ticks_what_it_is_now_and_sends_what_is_ticked() => T(async r =>
    {
        var (going, b) = await Affinity(r, """{"mask":"255","systemMask":"255","logical":8}""");
        Assert.Equal(("Processor affinity", "Which processors are allowed to run notes.exe?"), (Now(r).Title, Now(r).Text));
        Assert.Equal(Id(10) + "}", r.Last("taskmgr.affinityget").Args.InOrder());
        Assert.Equal((8, true, 255UL), (b.Cpus.Count, b.All, b.Mask));
        b.SetAll(false);
        Assert.Equal((false, "The process must have affinity with at least one processor.", true), (b.All, b.Wrong, Now(r).Buttons[0].Off));
        b.Set(0, true); b.Set(2, true);
        Assert.Equal((null, null, false), (b.All, b.Wrong, Now(r).Buttons[0].Off));
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.affinity"] = _ => new(gate.Task);
        var ok = Now(r).PressAsync("ok"); await r.Settle();
        Assert.Equal("Setting affinity...", r.NoteAt(Pad));
        gate.SetResult(ShellRig.Ok(Done));
        await ok; await going;
        Assert.Equal(Id(10) + ",\"mask\":\"5\"}", r.Last("taskmgr.affinity").Args.InOrder());
        Assert.Equal("Affinity set", r.NoteAt(Pad));
    });

    [Theory]
    [InlineData("""{"mask":"1","systemMask":"0x17"}""", "0,1,2,4", 1UL, null)]          // a gap: this PC has no processor 3
    [InlineData("""{"mask":"3","logical":4}""", "0,1,2,3", 3UL, null)]
    [InlineData("""{"systemMask":"15","maskWhy":"access denied."}""", "0,1,2,3", 15UL, "Mantle could not read its current affinity (access denied); every processor is ticked.")]
    [InlineData("""{"ok":false,"reason":"it stopped"}""", "", 0UL, "Mantle could not tell how many processors this PC has (it stopped).")]
    [InlineData("{}", "", 0UL, "Mantle could not tell how many processors this PC has.")]
    public void Affinity_shows_the_processors_there_are_and_says_what_it_could_not_read(string answer, string cpus, ulong mask, string? why) => T(async r =>
    {
        var (going, b) = await Affinity(r, answer);
        Assert.Equal((cpus, mask, why), (string.Join(",", b.Cpus), b.Mask, b.Why));
        Assert.Equal(mask == 0, Now(r).Buttons[0].Off);
        Now(r).Cancel(); await going;
        Assert.Equal(0, r.Count("taskmgr.affinity"));
        Assert.Equal("", r.NoteAt(Pad));
    });

    [Fact]
    public void All_sixty_four_processors_fit_and_a_refused_change_says_so() => T(async r =>
    {
        var (going, b) = await Affinity(r, """{"mask":"18446744073709551615","systemMask":"18446744073709551615"}""");
        Assert.Equal((64, ulong.MaxValue), (b.Cpus.Count, b.Mask));
        r.Fail("taskmgr.affinity", Pc);
        await Now(r).PressAsync("ok"); await going;
        Assert.Equal("18446744073709551615", r.Last("taskmgr.affinity").Args["mask"]!.GetValue<string>());
        Assert.Equal($"Affinity not changed: {Pc}", r.NoteAt(Pad));
    });

    // ------------------------------------------------------------------ the wait chain

    private const string Chain = """
        {"threadCount":3,"threads":[
          {"tid":4012,"waiting":true,"chain":[{"type":"thread","status":"blocked","pid":20,"tid":4012},{"type":"alpc","status":"owned"},{"type":"thread","status":"blocked","pid":60,"tid":5120}]},
          {"tid":4013,"waiting":true,"chain":[{"type":"thread","status":"blocked","pid":20,"tid":4013}]},
          {"tid":4014,"chain":[],"error":"the thread ended"}]}
        """;

    private static async Task<(Task<OpAnswer> Going, WaitBody Body)> Wait(ShellRig r, string answer, string row = Draw)
    {
        r.Answer("taskmgr.waitchain", answer);
        r.Answer("taskmgr.endpid", Done);
        var going = await r.Begin("wait", row);
        return (going, Assert.IsType<WaitBody>(Now(r).Question.Body));
    }

    [Fact]
    public void The_wait_chain_shows_who_it_waits_for_and_ends_only_what_is_ticked() => T(async r =>
    {
        var (going, b) = await Wait(r, Chain);
        Assert.Equal(Id(20) + "}", r.Last("taskmgr.waitchain").Args.InOrder());
        Assert.Equal(new[] { "draw.exe is not responding.", "draw.exe is waiting for another process (made-up.exe).", "End processes in the tree below that are not responding to continue running draw.exe." }, b.Lines);
        Assert.Equal(new[] { "draw.exe (PID 20)", "Thread 4012 is waiting", "Waiting for an ALPC call (owned)", "made-up.exe (PID 60), thread 5120 (waiting)" }, b.Tree.Select(l => l.Text));
        Assert.Equal(new int?[] { null, null, null, 60 }, b.Tree.Select(l => l.Pid));     // no box on itself
        Assert.Equal(new[] { "One more thread is waiting on something Windows' wait chain analysis does not follow, so it cannot say what.", "Windows answered nothing for one thread: the thread ended." }, b.Notes);
        Assert.Equal(("End process", true), (Now(r).Buttons[0].Label, Now(r).Buttons[0].Off));
        b.Tick(20, true);
        Assert.Empty(b.Chosen);
        b.Tick(60, true);
        Assert.False(Now(r).Buttons[0].Off);
        await Now(r).PressAsync("end"); await going;
        Assert.StartsWith(Id(60), r.Last("taskmgr.endpid").Args.InOrder());
        Assert.Equal((1, "Ending..."), (r.Count("taskmgr.endpid"), r.NoteAt(MadeUp)));
    });

    [Fact]
    public void One_that_ended_while_the_dialog_was_open_is_not_ended_twice() => T(async r =>
    {
        var (going, b) = await Wait(r, Chain);
        b.Tick(60, true);
        r.Gone(60);
        await r.Next();
        await Now(r).PressAsync("end"); await going;
        Assert.Equal(0, r.Count("taskmgr.endpid"));
        Assert.Equal("PID 60 was not ended: it is not in the list any more", r.NoteAt(Draw));
    });

    [Theory]
    [InlineData("""{"threads":[]}""", "notes.exe is running normally.")]
    [InlineData("""{"threads":[{"tid":1,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":1},{"type":"socketIo"}]}]}""", "One or more threads of notes.exe are waiting to finish network I/O.")]
    [InlineData("""{"threads":[{"tid":1,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":1},{"type":"mutex","name":"made-up"}]}]}""", "notes.exe is not waiting for another process.")]
    [InlineData("""{"threads":[{"tid":1,"deadlock":true,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":1},{"type":"thread","pid":10,"tid":2}]}]}""", "notes.exe is not waiting for another process.\nOne of its threads is in a deadlock: a loop of waits that cannot end on its own.")]
    [InlineData("""{"threads":[{"tid":1,"chain":[{"type":"thread","pid":10,"tid":1},{"type":"thread","pid":4,"tid":2},{"type":"thread","pid":999,"tid":3}]}]}""", "notes.exe is waiting for another process (System, PID 999).")]
    [InlineData("{}", "Mantle got no list of the threads of notes.exe back, so it cannot say what it waits for.")]
    [InlineData("""{"ok":false,"reason":"it stopped"}""", "The wait chain was not read: it stopped")]
    public void A_wait_chain_says_in_words_what_there_is(string answer, string text) => T(async r =>
    {
        var (going, _) = await Wait(r, answer, Pad);
        Assert.Equal(text, Now(r).Text);
        Assert.Equal(new[] { "Close" }, Now(r).Buttons.Select(b => b.Label));     // nothing in it can be ended
        Now(r).Cancel(); await going;
        Assert.Equal(0, r.Count("taskmgr.endpid"));
    });

    // ------------------------------------------------------------------ the dump, and what opens elsewhere

    [Fact]
    public void A_dump_shows_its_dialog_and_leaves_the_path_and_its_button_on_the_row() => T(async r =>
    {
        r.Answer("taskmgr.dump", """{"ok":true,"path":"C:\\Dumps\\notes.dmp"}""");
        var going = await r.Begin("dump", Pad);
        Assert.IsType<DumpBody>(Now(r).Question.Body);
        Assert.Equal(new[] { true, false }, r.Calls.Where(c => c.Is("taskmgr.dump")).Select(c => c.Flag("dryRun")));
        Assert.Equal(("Dump process", "The file has been created successfully.", @"C:\Dumps\notes.dmp"), (Now(r).Title, Now(r).Text, ((DumpBody)Now(r).Question.Body!).File));
        Assert.Equal(new[] { "Open file location", "OK" }, Now(r).Buttons.Select(b => b.Label));
        await Now(r).PressAsync("open");
        Assert.Equal((Outside.Reveal, @"C:\Dumps\notes.dmp"), r.Opened.Single());
        r.Opened.Clear();
        if (r.Shell.Asks.Now is { } still) still.Cancel();
        await going;
        Assert.Equal(@"The file has been created successfully: C:\Dumps\notes.dmp", r.NoteAt(Pad));
        var note = r.Item(Pad).Note!;
        Assert.Equal("Open file location", note.DoLabel);
        await r.Shell.PickAsync(note.Do!, r.Item(Pad));
        Assert.Equal((Outside.Reveal, @"C:\Dumps\notes.dmp"), r.Opened.Single());
    });

    [Fact]
    public void A_dump_that_fails_and_a_test_one_say_that_there_is_no_file() => T(async r =>
    {
        r.Answer("taskmgr.dump", """{"ok":true,"dryRun":true}""");
        var going = await r.Begin("dump", Pad);
        Now(r).Cancel(); await going;
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.dump")), c => Assert.True(c.Flag("dryRun")));
        Assert.StartsWith("Test Mantle", r.NoteAt(Pad));
        r.Fail("taskmgr.dump", "the disk is full");
        await r.Shell.PickAsync("dump", r.Item(Draw));
        Assert.Equal("The dump file was not created: the disk is full", r.NoteAt(Draw));
    }, test: true);

    [Fact]
    public void A_test_dump_names_the_file_it_would_have_been() => T(async r =>
    {
        r.Answer("taskmgr.dump", """{"ok":true,"dryRun":true,"path":"C:\\Dumps\\notes.dmp"}""");
        var going = await r.Begin("dump", Pad);
        var body = Assert.IsType<DumpBody>(Now(r).Question.Body);
        Assert.Equal(("Test Mantle: no dump file was written. It would have been:", @"C:\Dumps\notes.dmp"), (body.Text, body.File));
        Assert.Equal("ok", string.Join(",", body.Buttons.Select(b => b.Id)));
        Now(r).Cancel(); await going;
    }, test: true);

    [Fact]
    public void Location_search_and_properties_open_for_that_file() => T(async r =>
    {
        r.Answer("taskmgr.properties", Done);
        await r.Shell.PickAsync("reveal", r.Item(Pad));
        await r.Shell.PickAsync("search", r.Item(Pad));
        await r.Shell.PickAsync("properties", r.Item(Pad));
        Assert.Equal(new[] { (Outside.Reveal, @"C:\Apps\notes.exe"), (Outside.Url, "https://www.bing.com/search?q=notes.exe") }, r.Opened);
        Assert.Equal(@"C:\Apps\notes.exe", r.Last("taskmgr.properties").Args["path"]!.GetValue<string>());
        Assert.Equal("", r.NoteAt(Pad));
        r.OpenWhy = "no program is set for it";
        await r.Shell.PickAsync("search", r.Item(Pad));
        Assert.Equal("The search did not open: no program is set for it", r.NoteAt(Pad));
        r.Fail("taskmgr.properties", Pc);
        await r.Shell.PickAsync("properties", r.Item(Pad));
        Assert.Equal($"Properties did not open: {Pc}", r.NoteAt(Pad));
    });

    [Fact]
    public void Location_opens_in_Mantle_Files_and_in_File_Explorer_only_when_Files_cannot() => T(async r =>
    {
        var asked = new List<string>();
        string? why = null;
        r.Files = p => { asked.Add(p); return why; };
        r.Start(pages: new (string, Func<TaskPage>)[] { ("details", () => new DetailsPage()) });
        r.Shell.View(true, true); r.Shell.Open("details"); await r.Settle();
        await r.Shell.PickAsync("reveal", r.Item(Pad));
        Assert.Equal((@"C:\Apps\notes.exe", 0, ""), (asked.Single(), r.Opened.Count, r.NoteAt(Pad)));
        why = TaskShellHost.FilesOff;
        await r.Shell.PickAsync("reveal", r.Item(Pad));
        Assert.Equal((Outside.Reveal, @"C:\Apps\notes.exe"), r.Opened.Single());
        Assert.Equal("Mantle Files is switched off, so it opened in File Explorer.", r.NoteAt(Pad));
        why = "40 windows are open";
        r.OpenWhy = "nothing opens folders here";
        await r.Shell.PickAsync("reveal", r.Item(Pad));
        Assert.Equal("Mantle Files did not open (40 windows are open), and File Explorer did not open either (nothing opens folders here).", r.NoteAt(Pad));
    });

    [Fact]
    public void Go_to_services_goes_there_only_when_it_has_some() => T(async r =>
    {
        r.Answer("taskmgr.servicesByPid", """{"names":[]}""");
        await r.Shell.PickAsync("services", r.Item(Pad));
        Assert.Equal(("No services run in notes.exe (PID 10).", "Details"), (r.NoteAt(Pad), r.Shell.Page!.Title));
        r.Fail("taskmgr.servicesByPid", Pc);
        await r.Shell.PickAsync("services", r.Item(Host));
        Assert.Equal($"Its services were not found: {Pc}", r.NoteAt(Host));
        r.Answer("taskmgr.servicesByPid", """{"names":["MadeUpOne","MadeUpTwo"]}""");
        await r.Shell.PickAsync("services", r.Item(Host)); await r.Settle();
        Assert.Equal("Services", r.Shell.Page!.Title);
        Assert.Equal(50, r.Last("taskmgr.servicesByPid").Args["pid"]!.GetValue<int>());
    });

    // ------------------------------------------------------------------ what goes wrong

    [Theory]
    [InlineData("end", "taskmgr.endpid")]
    [InlineData("endtree", "taskmgr.endpid")]
    [InlineData("priority:high", "taskmgr.priority")]
    [InlineData("eff", "taskmgr.efficiency")]
    [InlineData("uac", "taskmgr.uacvirt")]
    [InlineData("dump", "taskmgr.dump")]
    public void Without_the_rights_the_row_says_why_nothing_is_asked_and_the_button_sets_it_up(string id, string verb)
    {
        var set = 0;
        T(async r =>
        {
            r.Answer(verb, Denied);
            var going = await r.Begin(id, Pad);
            Assert.Null(r.Shell.Asks.Now);
            await going;
            Assert.Contains("access denied: it runs as administrator or another user", r.NoteAt(Pad));
            Assert.Equal("Set up administrator access", r.Item(Pad).Note!.DoLabel);
            await r.Shell.PickAsync(r.Item(Pad).Note!.Do!, r.Item(Pad));
            Assert.Equal(1, set);
        }, setUp: () => { set++; return new(OpAnswer.Yes); });
    }

    [Fact]
    public void With_the_administrator_helper_the_refused_thing_goes_through_it() => T(async r =>
    {
        r.Answer("taskmgr.priority", Denied);
        r.AnswerAdmin("taskmgr.priority", Done);
        await r.Yes("priority:high", Other);
        Assert.StartsWith("admin " + Id(30), r.Went("taskmgr.priority")[^1]);
        Assert.Equal("Priority set to High", r.NoteAt(Other));
    }, admin: true);

    [Fact]
    public void A_helper_that_cannot_do_it_is_said_on_the_row_and_nothing_is_asked() => T(async r =>
    {
        r.Fail("taskmgr.uacvirt", "unknown command: taskmgr.uacvirt");
        await r.Shell.PickAsync("uac", r.Item(Pad));
        Assert.Equal("UAC virtualization not changed: unknown command: taskmgr.uacvirt", r.NoteAt(Pad));
        await r.Shell.PickAsync("nothing-like-it", r.Item(Pad));
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("nothing-like-it"));
    });

    [Fact]
    public void One_thing_at_a_time_for_one_row() => T(async r =>
    {
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.endpid"] = a => a["dryRun"] is not null ? new(ShellRig.Ok(Done)) : new(gate.Task);
        var going = await r.Begin("end", Pad);
        var ok = Now(r).PressAsync("ok"); await r.Settle();
        Assert.Equal("Ending...", r.NoteAt(Pad));
        await r.Shell.PickAsync("end", r.Item(Pad));
        Assert.Equal(2, r.Count("taskmgr.endpid"));
        Assert.Contains(r.Shell.Notes, n => n.Text == "notes.exe: the last change is still being made. Try again in a moment.");
        gate.SetResult(ShellRig.Ok(Done));
        await ok; await going;
    });

    [Fact]
    public void A_row_that_went_away_meanwhile_leaves_its_word_on_the_page() => T(async r =>
    {
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.properties"] = _ => new(gate.Task);
        var going = await r.Begin("properties", Pad);
        r.Gone(10);
        await r.Next();
        gate.SetResult(PlatformReply.Fail(PlatformOutcome.Failed, Pc));
        await going;
        Assert.Contains(r.Shell.Notes, n => n.Text == $"Properties did not open: {Pc}");
    });

    [Fact]
    public void The_log_has_no_name_and_no_path() => T(async r =>
    {
        r.Fail("taskmgr.endpid", Pc);
        await r.Shell.PickAsync("end", r.Item(Pad));
        await r.Shell.PickAsync("reveal", r.Item(Pad));
        Assert.DoesNotContain(r.Log, l => l.Contains("notes", StringComparison.OrdinalIgnoreCase) || l.Contains(@"C:\") || l.Contains("alex"));
    });

    // ------------------------------------------------------------------ the smaller words

    [Theory]
    [InlineData("affinity", "taskmgr.affinityget", "Reading its current affinity...", true)]
    [InlineData("wait", "taskmgr.waitchain", "Analyzing notes.exe...", false)]
    public void A_dialog_says_it_is_reading_until_the_answer_is_there(string id, string verb, string words, bool hasOk) => T(async r =>
    {
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own[verb] = _ => new(gate.Task);
        string Said() => Now(r).Question.Body is AffinityBody a ? a.Loaded ? "" : AffinityBody.Reading : Now(r).Question.Body!.Text!;
        var going = await r.Begin(id, Pad);
        Assert.Contains(words, Said());
        Assert.Equal(hasOk, Now(r).Buttons[0].Off);
        gate.SetResult(ShellRig.Ok("""{"mask":"3","systemMask":"3","threads":[]}"""));
        await r.Settle();
        Assert.DoesNotContain(words, Said());
        Assert.False(Now(r).Buttons[0].Off);
        Now(r).Cancel(); await going;
    });

    [Theory]
    [InlineData("criticalSection", "notOwned", null, "Waiting for a critical section (not owned)")]
    [InlineData("sendMessage", null, null, "Waiting for a window message (SendMessage)")]
    [InlineData("mutex", "abandoned", "made-up", "Waiting for a mutex \"made-up\" (abandoned)")]
    [InlineData("com", null, null, "Waiting for a COM call")]
    [InlineData("threadWait", null, null, "Waiting for a thread to end")]
    [InlineData("processWait", null, null, "Waiting for a process to end")]
    [InlineData("comActivation", null, null, "Waiting for a COM activation")]
    [InlineData("socketIo", null, null, "Waiting for network I/O")]
    [InlineData("smbIo", null, null, "Waiting for file share (SMB) I/O")]
    [InlineData("unknown", "noAccess", null, "Waiting for an object Windows did not identify (access denied)")]
    public void Each_kind_of_wait_has_its_plain_words(string type, string? status, string? name, string want) => T(async r =>
    {
        var node = new System.Text.Json.Nodes.JsonObject { ["type"] = type, ["status"] = status, ["name"] = name }.ToJsonString();
        var (going, b) = await Wait(r, $$"""{"threads":[{"tid":1,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":1},{{node}}]}]}""", Pad);
        Assert.Equal(want, b.Tree[^1].Text);
        Now(r).Cancel(); await going;
    });

    [Fact]
    public void Deadlocks_come_first_one_process_has_one_tick_and_a_missing_box_says_why() => T(async r =>
    {
        var (going, b) = await Wait(r, """
            {"truncated":true,"threadCount":900,"threads":[
              {"tid":1,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":1},{"type":"thread","pid":60,"tid":7},{"type":"thread","pid":4,"tid":8},{"type":"thread","pid":999,"tid":9}]},
              {"tid":2,"deadlock":true,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":2},{"type":"thread","pid":60,"tid":7}]},
              {"tid":3,"deadlock":true,"waiting":true,"chain":[{"type":"thread","pid":10,"tid":3},{"type":"mutex"}]}]}
            """, Pad);
        Assert.Contains("2 of its threads are in a deadlock: a loop of waits that cannot end on its own.", b.Lines);
        Assert.Equal(new[] { "Mantle analyzed the first 3 of its 900 threads." }, b.Notes);
        Assert.Equal(new[] { ("Thread 2 is waiting in a deadlock", true), ("Thread 3 is waiting in a deadlock", true), ("Thread 1 is waiting", false) }, b.Tree.Where(l => l.Depth == 1).Select(l => (l.Text, l.Bad)));
        Assert.Equal(2, b.Tree.Count(l => l.Pid == 60));
        b.Tick(60, true);
        Assert.Equal(new[] { (60, "420") }, b.Chosen);
        Assert.Equal("Windows does not let the System process be ended", b.Tree.Single(l => l.Text.StartsWith("System (PID 4)", StringComparison.Ordinal)).Tip);
        Assert.Equal("It is not in the list any more, so Mantle cannot end it", b.Tree.Single(l => l.Text.Contains("(PID 999)")).Tip);
        Now(r).Cancel(); await going;
    });

    [Fact]
    public void A_wait_chain_that_needs_an_administrator_has_the_button_for_it()
    {
        var set = 0;
        T(async r =>
        {
            r.Answer("taskmgr.waitchain", Denied);
            var going = await r.Begin("wait", Pad);
            Assert.Equal(new[] { "Set up administrator access", "Close" }, Now(r).Buttons.Select(b => b.Label));
            await Now(r).PressAsync(TaskShell.SetUpDo); await going;
            Assert.Equal(1, set);
        }, setUp: () => { set++; return new(OpAnswer.Yes); });
    }

    [Fact]
    public void Efficiency_mode_on_a_critical_process_asks_only_the_helpers_question() => T(async r =>
    {
        r.Own["taskmgr.efficiency"] = a => new(ShellRig.Ok(a["confirmed"] is not null ? Done : Critical));
        var going = await r.Begin("eff", Host);
        Assert.Equal("Do you want to end the system process 'Host Process'?", Now(r).Title);
        Now(r).Tick(true);
        await Now(r).PressAsync("ok"); await going;
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal((true, true), (r.Last("taskmgr.efficiency").Flag("on"), r.Last("taskmgr.efficiency").Flag("confirmed")));
    });

    [Fact]
    public void A_process_that_ended_a_moment_ago_is_not_touched() => T(async r =>
    {
        r.Answer("taskmgr.snapshot", ShellRig.Snap(2000, Procs().Where(p => !p.Contains("\"pid\":10,")).ToArray()));   // still in the page's own list
        await r.Next();
        foreach (var (id, verb) in new[] { ("end", "taskmgr.endpid"), ("priority:high", "taskmgr.priority"), ("affinity", "taskmgr.affinityget"), ("wait", "taskmgr.waitchain"), ("dump", "taskmgr.dump"), ("services", "taskmgr.servicesByPid") })
        {
            await r.Shell.PickAsync(id, r.Item(Pad));
            Assert.Contains(TaskCalls.Gone, r.NoteAt(Pad));
            Assert.Equal(0, r.Count(verb));
        }
    });

    [Fact]
    public void The_word_of_a_row_goes_with_the_row() => T(async r =>
    {
        r.Fail("taskmgr.endpid", Pc);
        await r.Shell.PickAsync("end", r.Item(Pad));
        Assert.NotEqual("", r.NoteAt(Pad));
        r.Gone(10);
        await r.Next();
        r.Answer("taskmgr.snapshot", ShellRig.Snap(3000, Procs()));
        r.Answer("taskmgr.details", Read(3000, Lines()));
        await r.Next();
        Assert.Equal("", r.NoteAt(Pad));
    });

    [Fact]
    public void A_folder_that_does_not_open_is_said_and_a_very_long_name_is_searched_by_its_start() => T(async r =>
    {
        r.OpenWhy = "the folder is gone";
        await r.Shell.PickAsync("reveal", r.Item(Pad));
        Assert.Equal("The file location did not open: the folder is gone", r.NoteAt(Pad));
        await r.Shell.PickAsync("search", r.Item(Pad));
        Assert.Equal("The search did not open: the folder is gone", r.NoteAt(Pad));
        r.OpenWhy = null;
        r.Answer("taskmgr.details", Read(2000, Line(10, new string('a', 230))));
        await r.Next();
        await r.Shell.PickAsync("search", r.Item(Pad));
        Assert.Equal((Outside.Url, "https://www.bing.com/search?q=" + new string('a', 200)), r.Opened[^1]);
    });
}
