using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.Pages.ProcRig;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// End task, with the same rights as Windows' own. Every answer is made up: no process is ever touched.
public sealed class ProcessesEndTests
{
    private const string End = "taskmgr.endpid";
    private const string Denied = """{"ok":false,"how":"none","needsAdmin":true,"why":"access denied: it runs as administrator or another user"}""";

    private static string Ended(params int[] pids) => $$"""{"ok":true,"how":"terminate","pids":[{{string.Join(",", pids)}}],"failed":[]}""";
    private static string Asks(string kind, string title = "Do you want to end it?") =>
        $$$"""{"ok":false,"needsConfirm":true,"kind":"{{{kind}}}","confirm":{"title":"{{{title}}}","body":"Unsaved data is lost.","button":"End process"}}""";
    /// "10 tree" for the tree of 10, "11" for 11 alone, "11 yes" once the question had its yes.
    private static string Sent(ShellRig r, bool admin = false) => string.Join(", ", r.Calls.Where(c => c.Is(End) && c.Admin == admin).Select(c =>
        $"{c.Args["pid"]}{(c.Flag("tree") ? " tree" : "")}{(c.Flag("confirmed") ? " yes" : "")}"));
    private static int Pid(JsonObject a) => a["pid"]!.GetValue<int>();
    private static void Now(ShellRig r, params string[] procs) => r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, procs));
    private static string[] Without(params int[] pids) => Procs().Where(p => !pids.Any(x => p.Contains($"\"pid\":{x},"))).ToArray();

    [Theory]   // the button, Delete, the menu of the app and the menu of its window are one road
    [InlineData("button")]
    [InlineData("key")]
    [InlineData("menu")]
    [InlineData("window")]
    public void End_task_ends_an_ordinary_app_and_all_its_processes_without_a_question(string from) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Own[End] = _ => { Now(r, Without(10, 11, 12)); return new(ShellRig.Ok(Ended(10, 11, 12))); };
        r.Table().Select(Mail);
        if (from == "window") { await r.Do("toggle", Mail); await r.Do("toggle", MailChild); await r.Settle(); }
        if (from == "button") await r.Do("end");
        else if (from == "key") await r.Shell.EndTaskAsync();
        else if (from == "menu") await r.Do("end", Mail);
        else await r.Do("end", MailChild + ">w11:102");
        await r.Settle();
        var a = r.Calls.Single(c => c.Is(End));
        Assert.Equal((10, "70", true, true, false), (Pid(a.Args), a.Args["created"]!.GetValue<string>(), a.Flag("force"), a.Flag("tree"), a.Flag("confirmed")));
        Assert.Null(r.Shell.Asks.Now);
        Assert.DoesNotContain(Mail, r.Keys());
        Assert.Equal(0, r.Count("taskmgr.close"));   // never the strict road, and never a polite close
        Assert.Empty(r.Shell.Notes);
    });

    [Fact]
    public void The_row_says_Ending_while_it_goes_and_a_second_press_sends_nothing() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own[End] = _ => new(gate.Task);
        var first = r.Do("end", Draw);
        await r.Settle();
        Assert.Equal("Ending...", r.Said(Draw));
        await r.Do("end", Draw);
        Assert.Equal("20", Sent(r));
        Now(r, Without(20));
        gate.SetResult(ShellRig.Ok(Ended(20)));
        await first; await r.Settle();
        Assert.DoesNotContain(Draw, r.Keys());
        Assert.DoesNotContain(r.Table().Items, i => i.Note is not null);   // no line about memory: that is Close's
    });

    [Theory]   // the programs it started keep running: only it goes
    [InlineData("end", 50)]
    [InlineData("endonly", 40)]
    public void Ending_a_Windows_process_or_Explorer_leaves_the_programs_it_started(string how, int root) => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0,
            ShellRig.Proc(40, "explorer.exe", 90, desc: "Windows Explorer"), ShellRig.Proc(41, "explorer.exe", 30, 40, desc: "Windows Explorer"),
            ShellRig.Proc(42, "draw.exe", 200, 40, windows: 1, desc: "Fabrikam Draw"),
            ShellRig.Proc(50, "svchost.exe", 30, desc: "Host Process"), ShellRig.Proc(51, "svchost.exe", 20, 50, desc: "Host Process"),
            ShellRig.Proc(52, "sync.exe", 20, 50, desc: "Northwind Sync")));
        r.Own[End] = a => new(ShellRig.Ok(Ended(Pid(a))));
        await Open(r);
        var row = r.Table().Items.OfType<TableItem<ProcRow>>().Select(i => i.Row).First(x => x is { Top: true } && x.Pid == root)!;
        Assert.Equal(1, row.App.Count);                       // what it started has rows of its own
        foreach (var own in new[] { 41, 42, 51, 52 }) Assert.Contains($"{own}|{own * 7}", r.Keys());
        await r.Do(how, row.Key);
        await r.Settle();
        Assert.Equal($"{root}", Sent(r));                     // one, without its tree
        Assert.Equal(0, r.Count("taskmgr.close"));
    });

    [Fact]
    public void What_was_there_and_is_there_still_is_ended_one_by_one_and_a_newcomer_is_left_alone() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Own[End] = a =>
        {
            // the tree lost one of its branches; 13 came meanwhile and nobody chose it
            Now(r, Without(10, 11).Append(ShellRig.Proc(13, "mail.exe", 5, desc: "Contoso Mail")).ToArray());
            return new(ShellRig.Ok(a["tree"]!.GetValue<bool>() ? Ended(10, 11) : Ended(Pid(a))));
        };
        await r.Do("end", Mail);
        Assert.Equal("10 tree, 12", Sent(r));
        Assert.All(r.Calls.Where(c => c.Is(End)), c => Assert.True(c.Flag("force")));
    });

    [Fact]
    public void A_number_Windows_gave_to_another_program_is_never_ended() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Own[End] = a =>
        {
            Now(r, Without(10, 11, 12).Append(ShellRig.Proc(12, "other.exe").Replace("\"created\":\"84\"", "\"created\":\"9999\"")).ToArray());
            return new(ShellRig.Ok(Ended(10, 11)));
        };
        await r.Do("end", Mail);
        Assert.Equal("10 tree", Sent(r));
        // and when the sidecar finds it out first, that is no failure: the one that was chosen is gone
        r = await Open(time);
        r.Own[End] = a => new(ShellRig.Ok(a["tree"]!.GetValue<bool>() ? Ended(10, 11)
            : """{"ok":false,"how":"none","why":"refused: that pid is now a different process (Windows reused the number)"}"""));
        await r.Do("end", Mail);
        Assert.Equal("10 tree, 12", Sent(r));
        Assert.Equal("Ending...", r.Said(Mail));
    });

    [Fact]
    public void A_program_with_a_row_of_its_own_is_not_taken_along() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        // a launcher and its helper, and a game it started, which is a row of its own
        Now(r, ShellRig.Proc(60, "steam.exe", 90, desc: "Launcher"), ShellRig.Proc(61, "steamwebhelper.exe", 60, 60, desc: "Launcher"), ShellRig.Proc(62, "cs2.exe", 900, 61, windows: 1, desc: "Contoso Game"));
        await Open(r);
        Assert.Contains("62|434", r.Keys());
        r.Own[End] = a => new(ShellRig.Ok(Ended(Pid(a))));
        await r.Do("end", "60|420");
        Assert.Equal("60, 61", Sent(r));
        // the game's own row ends too, which the strict road refuses
        await r.Do("end", "62|434");
        Assert.Equal("60, 61, 62", Sent(r));
    });

    [Fact]
    public void One_process_of_an_app_goes_by_itself() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Do("toggle", Mail);
        r.Answer(End, Ended(11));
        await r.Do("end", MailChild);
        var a = r.Last(End);
        Assert.Equal((11, "77", false, true), (Pid(a.Args), a.Args["created"]!.GetValue<string>(), a.Flag("tree"), a.Flag("force")));
        Assert.Equal((1, 0), (r.Count(End), r.Count("taskmgr.close")));
        r.Fail(End, "it is protected");
        await r.Pass(4000);
        await r.Do("end", MailChild);
        Assert.Equal("Not ended: it is protected", r.Said(MailChild));
        Assert.Equal("", r.Said(Mail));
    });

    [Fact]
    public void A_frozen_app_and_a_protected_one_end_like_any_other() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        Now(r, ShellRig.Proc(20, "draw.exe", windows: 1, hung: 1, desc: "Fabrikam Draw"), ShellRig.Proc(63, "vgc.exe", desc: "Guard"), ShellRig.Proc(64, "livelywpf.exe", desc: "Wall"));
        r.Own[End] = a => new(ShellRig.Ok(Ended(Pid(a))));
        await Open(r);
        foreach (var key in new[] { Draw, "63|441", "64|448" }) await r.Do("end", key);
        Assert.Equal("20, 63, 64", Sent(r));
        Assert.Equal(0, r.Count("taskmgr.close"));
    });

    [Theory]
    [InlineData("system", ProcRig.Host, 50)]
    [InlineData("critical", ProcRig.Host, 50)]
    [InlineData("mantle", ProcRig.Draw, 20)]
    public void A_Windows_a_critical_and_a_Mantle_process_ask_first_and_a_no_ends_nothing(string kind, string row, int pid) => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        if (kind == "mantle") r.MantlePid = 20;
        await Open(r);
        r.Own[End] = a => new(ShellRig.Ok(a["confirmed"] is null ? Asks(kind) : Ended(Pid(a))));
        var going = r.Do("end", row);
        await r.Settle();
        Assert.Equal("Do you want to end it?", r.Shell.Asks.Now!.Title);
        r.Shell.Asks.Now.Cancel();
        await going;
        Assert.Equal((pid.ToString(), ""), (Sent(r), r.Said(row)));
        going = r.Do("end", row);
        await r.Settle();
        await r.Shell.Asks.Now!.PressAsync("ok");
        await going;
        Assert.Equal($"{pid}, {pid}, {pid} yes", Sent(r));
        Assert.All(r.Calls.Where(c => c.Is(End)), c => Assert.Equal((false, true), (c.Flag("tree"), c.Flag("force"))));
    });

    [Theory]   // Windows' own words shown once for a kind; a critical one asks every time
    [InlineData("system", 1)]
    [InlineData("critical", 3)]
    public void A_group_asks_once_for_a_kind_and_every_time_for_a_critical_one(string kind, int questions) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Own[End] = a => new(ShellRig.Ok(a["confirmed"] is null ? Asks(kind) : a["tree"]!.GetValue<bool>() ? Ended(10) : Ended(Pid(a))));
        var going = r.Do("end", Mail);
        var asked = 0;
        for (; asked < 9; asked++)
        {
            await r.Settle();
            if (r.Shell.Asks.Now is not { } now) break;
            await now.PressAsync("ok");
        }
        await going;
        Assert.Equal((questions, "10 tree, 10 tree yes, 11, 11 yes, 12, 12 yes"), (asked, Sent(r)));
    });

    [Theory]
    [InlineData(4, "System")]
    [InlineData(5, "Registry")]
    [InlineData(6, "Secure System")]
    [InlineData(7, "Memory Compression")]
    public void What_Windows_lets_nobody_end_says_so_and_nothing_is_sent(int pid, string file) => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        Now(r, ShellRig.Proc(pid, file), ShellRig.Proc(20, "draw.exe", desc: "Fabrikam Draw"));
        await Open(r);
        var key = $"{pid}|{pid * 7}";
        r.Table().Select(key);
        Assert.Equal("Windows does not let anyone end this", r.Shell.Commands.Single(c => c.Do == "end").Off);
        Assert.Equal("Windows does not let anyone end this", r.Shell.Page!.RowMenu(r.Row(key)).Single(i => i.Do == "end").Off);
        await r.Shell.Page.DoAsync("end", r.Row(key));
        Assert.Equal("Not ended: Windows does not let anyone end this", r.Said(key));
        Assert.Equal(0, r.Count(End));
    });

    [Fact]
    public void An_administrators_program_goes_to_the_helper_and_without_it_the_row_says_how_to_get_it() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer(End, Denied);
        r.Admin[End] = a => new(ShellRig.Ok(Ended(Pid(a))));
        await Open(r, admin: true);
        await r.Do("end", Draw);
        Assert.Equal(("20", "20"), (Sent(r), Sent(r, admin: true)));
        Assert.True(r.Last(End) is { Admin: true } last && last.Flag("force") && last.Args["created"]!.GetValue<string>() == "140");

        r = Make(time);
        r.Answer(End, Denied);
        await Open(r, setUp: () => new(OpAnswer.Yes));
        await r.Do("end", Draw);
        var note = r.Row(Draw).Note!;
        Assert.Equal("Not ended: access denied: it runs as administrator or another user. " + TaskCalls.Hint, note.Text);
        Assert.Equal((TaskShell.SetUpDo, "Set up administrator access"), (note.Do, note.DoLabel));
    });

    [Fact]
    public void What_the_helper_may_not_end_either_is_Windows_own_protection() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer(End, Denied);
        r.AnswerAdmin(End, Denied);
        await Open(r, admin: true);
        await r.Do("end", Draw);
        Assert.Equal("Not ended: Windows protects this: even an administrator may not do that", r.Said(Draw));
        Assert.Null(r.Row(Draw).Note!.Do);
    });

    [Fact]
    public void A_tree_that_cannot_go_whole_goes_as_far_as_it_can_and_says_how_many_stayed() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Own[End] = a => new(ShellRig.Ok(a["tree"]!.GetValue<bool>() || Pid(a) == 12
            ? """{"ok":false,"how":"none","why":"it is being debugged"}""" : Ended(Pid(a))));
        await r.Do("end", Mail);
        Assert.Equal("10 tree, 10, 11, 12", Sent(r));
        Assert.Equal("1 of 3 processes were not ended: it is being debugged", r.Said(Mail));
        // some of the tree went before Windows refused one
        r = await Open(time);
        r.Own[End] = a => new(ShellRig.Ok(a["tree"]!.GetValue<bool>()
            ? """{"ok":false,"how":"terminate","pids":[10,11,12],"failed":[{"pid":12,"why":"error 6"}],"why":"error 6"}""" : Ended(Pid(a))));
        await r.Do("end", Mail);
        Assert.Equal("10 tree, 12", Sent(r));
    });

    [Fact]
    public void One_that_is_still_there_three_seconds_later_says_so() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer(End, Ended(20));
        await r.Do("end", Draw);
        await r.Pass(1000);
        Assert.Equal("Ending...", r.Said(Draw));
        await r.Pass(1000); await r.Pass(1100); await r.Settle();
        Assert.Equal("Not ended: Windows was told to end it, but it is still running", r.Said(Draw));
        Assert.Equal(NoteLook.Bad, r.Row(Draw).Note!.Look);
    });

    [Fact]
    public void A_test_Mantle_only_says_what_it_would_end() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer(End, """{"ok":true,"dryRun":true,"how":"terminate","pids":[10,11,12],"why":"dry run: would end 3 process(es)"}""");
        await Open(r, test: true);
        await r.Do("end", Mail);
        Assert.True(r.Calls.Single(c => c.Is(End)).Flag("dryRun"));
        Assert.Equal("dry run: would end 3 process(es)", r.Said(Mail));
    });

    [Fact]
    public void Close_stays_the_polite_one_and_Force_keeps_its_question() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.close", """{"done":true,"how":"wm_close"}""");
        await r.Do("close", Mail);
        Assert.False(r.Last("taskmgr.close").Flag("force"));
        await r.Do("force", Draw);
        Assert.Equal((1, "Force close Fabrikam Draw? Anything unsaved in it is lost."), (r.Count("taskmgr.close"), r.Said(Draw)));
        Assert.Equal(0, r.Count(End));
    });
}
