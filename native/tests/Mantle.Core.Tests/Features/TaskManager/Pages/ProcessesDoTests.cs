using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.Pages.ProcRig;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// What the Processes page does. Every answer is made up: no process is ever touched.
public sealed class ProcessesDoTests
{
    private const string Done = """{"ok":true}""";
    private static string Closed(string how) => $$"""{"done":true,"how":"{{how}}"}""";
    private static string[] Without(string file) => Procs().Where(p => !p.Contains($"\"file\":\"{file}\"")).ToArray();

    // ------------------------------------------------------------------ the menus and the bar

    [Fact]
    public void The_menu_of_an_app_a_child_a_window_and_a_Windows_process() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        string Menu(string key) => r.Shell.Page!.RowMenu(r.Row(key)).Words();
        Assert.Equal("Expand / Switch to / End task / - / Resource values / - / Efficiency mode / Create memory dump file / - / Go to details / Open file location / Search online / Properties / - / Trim memory", Menu(Mail));
        await r.Do("toggle", Mail);
        Assert.StartsWith("Collapse / Switch to / End task", Menu(Mail));
        await r.Do("toggle", MailChild);
        await r.Settle();
        Assert.Equal("Collapse / End task / - / Resource values / - / [x] Efficiency mode / Create memory dump file / - / Go to details / Open file location / Search online / Properties", Menu(MailChild));
        Assert.Equal("Switch to / Bring to front / Minimize / Maximize / - / End task", Menu(MailChild + ">w11:102"));
        Assert.Equal("End task / - / Resource values / - / (Efficiency mode) / Create memory dump file / - / Go to details / Open file location / Search online / Properties", Menu(ProcRig.Host));
        Assert.StartsWith("Restart / End task / - / Resource values", Menu(Explorer));
    });

    [Fact]
    public void The_bar_follows_the_chosen_row_and_says_why_a_button_is_off() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        PageCommand C(string id) => r.Shell.Commands.Single(c => c.Do == id);
        Assert.Equal("Run new task,End task,Efficiency mode,View", string.Join(",", r.Shell.Commands.Select(c => c.Label)));
        Assert.Equal(("End task (choose a process first)", "Choose a process first"), (C("end").Off, C("eff").Off));
        Assert.Equal("Choose a process first.", (await r.Do("end")).Reason);
        r.Table().Select(Mail);
        Assert.Equal((null, null), (C("end").Off, C("eff").Off));
        r.Table().Select(Sync);
        Assert.True(C("eff").Checked);
        r.Table().Select(ProcRig.Host);
        Assert.Equal("Windows does not allow Efficiency mode for Windows processes", C("eff").Off);
        r.Table().Select(Explorer);
        Assert.Equal(("Restart", null), (C("end").Label, C("end").Off));
        Assert.Equal("[x] Group by type / Expand all / Collapse all / - / Status values / Resource values", C("view").Menu!.Words());
    });

    [Fact]
    public void Tips_and_reasons_are_said_in_Electrons_words() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.MantlePid = 20;
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, Procs()).Replace("\"total\":17179869184", "\"total\":null"));
        await Open(r);
        r.Show("pid");
        MenuItem Item(string key, string id) => r.Shell.Page!.RowMenu(r.Row(key)).Single(i => i.Do == id);
        Assert.EndsWith("An app of several processes has no single PID: expand it to see each one", r.Table().Heads.Single(h => h.Id == "pid").Tip);
        await r.Do("res:mem:percents"); await r.Do("res:disk:percents"); await r.Do("res:net:percents");
        const string disk = "Disk as a percent is not shown: Windows does not report how much of the disk one process uses, only its MB/s",
            net = "Network as a percent is not shown: the link speed per process is not measured, only its Mbps";
        Assert.Equal(("Total memory was not reported, so no percent can be worked out", disk, net), (r.Cell(Mail, "mem").Tip, r.Cell(Mail, "disk").Tip, r.Cell(Mail, "net").Tip));
        var res = r.Shell.Commands.Single(c => c.Do == "view").Menu!.Single(i => i.Label == "Resource values").Items;
        Assert.Equal((disk, net), (res[1].Items[1].Tip, res[2].Items[1].Tip));
        r.Table().Select(Explorer);
        Assert.Equal("Restart Windows Explorer (Delete)", r.Shell.Commands.Single(c => c.Do == "end").Tip);
        r.Table().Select(Draw);
        Assert.Null(r.Shell.Commands.Single(c => c.Do == "end").Off);   // Windows' own ends it too: the sidecar asks first
        Assert.Equal("Hands its unused memory back to Windows; it keeps running (Mantle)", Item(Mail, "trim").Tip);
        Assert.Equal("Mantle itself: Efficiency mode would slow the task manager you are using", Item(Draw, "eff").Off);
        await r.Do("toggle", Mail); await r.Do("toggle", MailChild); await r.Settle();
        r.Table().Select(MailChild + ">w11:102");
        Assert.Equal("A window has no Efficiency mode: choose its process", r.Shell.Commands.Single(c => c.Do == "eff").Off);
        r.Fail("taskview.activate", "it is busy"); r.Fail("topbar.window", "it is busy");
        await r.Do("front", MailChild + ">w11:102");
        Assert.Equal("Not brought to front: it is busy", r.Said(Mail));
        r.OpenWhy = "no browser";
        await r.Do("search", Mail);
        Assert.Equal("The search did not open: no browser", r.Said(Mail));
    });

    [Fact]
    public void The_heading_menu_chooses_columns_and_they_are_kept() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Shell.ShowHeadMenu();
        var words = r.Shell.Menu!.Model.Items.Words();
        Assert.StartsWith("Type / [x] Status / Publisher / PID", words);
        Assert.EndsWith("- / Resource values / Select columns", words);
        await r.Do(TableDo.Column + "gpu");
        Assert.True(r.Table().IsShown("gpu"));
        var going = r.Do(TableDo.Columns);
        await r.Settle();
        ((ColumnsBody)r.Shell.Asks.Now!.Question.Body!).Set("net", false);
        await r.Shell.Asks.Now.PressAsync("ok");
        await going;
        Assert.False(r.Table().IsShown("net"));
        await r.Pass(1000);
        var again = Make(time);
        foreach (var (k, v) in r.Saved) again.Saved[k] = v.DeepClone();
        await Open(again);
        Assert.Equal((true, false), (again.Table().IsShown("gpu"), again.Table().IsShown("net")));
    });

    [Fact]
    public void The_keyboard_walks_opens_and_finds_by_letter() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var t = r.Table();
        t.Press(TableKey.Home, 5);
        Assert.Equal(Draw, t.Selected!.Key);
        t.Press(TableKey.Down, 5);
        Assert.Equal(Mail, t.Selected!.Key);
        t.Press(TableKey.Right, 5);
        await r.Settle();
        Assert.True(r.Row(Mail).Open);
        t.Press(TableKey.Left, 5);
        Assert.False(r.Row(Mail).Open);
        await r.Shell.EnterAsync();
        Assert.True(r.Row(Mail).Open);
        t.Letter('n', 0);
        Assert.Equal(Sync, t.Selected!.Key);
        Assert.Equal(TableAsk.Delete, t.Press(TableKey.Delete, 5));
    });

    // ------------------------------------------------------------------ End task, Close and Force

    [Fact]
    public void Close_asks_politely_and_says_what_came_of_it_on_the_row_and_in_the_strip() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.close", Closed("wm_close"));
        await r.Do("close", Mail);
        var sent = r.Last("taskmgr.close").Args;
        Assert.Equal("""[{"pid":10,"created":"70"},{"pid":11,"created":"77"},{"pid":12,"created":"84"}]""", sent["procs"]!.ToJsonString());
        Assert.False(r.Last("taskmgr.close").Flag("force"));
        Assert.Equal("Ending...", r.Said(Mail));
        Assert.Empty(r.Shell.Page!.RowButtons(r.Row(Mail)));
        await r.Do("close", Mail);   // a second press is not a second close
        Assert.Equal(1, r.Count("taskmgr.close"));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs().Skip(3).ToArray()));
        r.Table().Select(Mail);
        await r.Pass(1000);
        // the design's line for four seconds on a row that nothing can be done with, then the row leaves the list
        var page = (ProcessesPage)r.Shell.Page;
        Assert.Equal(new RowNote("Closed · freed 200 MB", NoteLook.Good), r.Row(Mail).Note);
        Assert.Equal((false, 0, 0), (r.Row(Mail).CanOpen, page.RowMenu(r.Row(Mail)).Count, page.RowButtons(r.Row(Mail)).Count));
        Assert.Equal("It has closed", r.Shell.Commands.Single(c => c.Do == "end").Off);
        Assert.Equal("It has closed.", (await r.Do("end", Mail)).Reason);
        Assert.Equal("It has closed.", (await r.Do("force", Mail)).Reason);
        for (var i = 0; i < 3; i++) await r.Pass(1000);
        Assert.Contains(Mail, r.Keys());
        for (var i = 0; i < 2; i++) await r.Pass(1000);
        Assert.DoesNotContain(Mail, r.Keys());
        Assert.Null(r.Table().Selected);
        Assert.Equal(("Contoso Mail: Closed · freed 200 MB", true), page.Recent.Single());
        Assert.Equal("It has closed.", r.Shell.Notes.Single().Text);   // only the refused presses above; the close itself needs no word here
        Assert.Equal(0, r.Count("taskmgr.endpid"));
    });

    [Fact]
    public void An_app_that_stays_says_so_and_offers_Force_close_which_asks_once_on_the_row() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.close", Closed("wm_close"));
        await r.Do("close", Mail);
        for (var i = 0; i < 8; i++) await r.Pass(1000);
        var note = r.Row(Mail).Note!;
        Assert.StartsWith("It did not close: it ignored the close request or is asking to save something.", note.Text);
        Assert.Equal(("force", "Force close", NoteLook.Bad), (note.Do, note.DoLabel, note.Look));
        r.Table().Select(Mail);
        Assert.DoesNotContain(r.Shell.Commands, c => c.Label.Contains("Force"));   // only ever on the row
        await r.Do(note.Do!, Mail);
        note = r.Row(Mail).Note!;
        Assert.Equal(new RowNote("Force close Contoso Mail? Anything unsaved in it is lost.", NoteLook.Bad, "forceyes", "Force close") { Danger = true, No = "forceno", NoLabel = "Cancel" }, note);
        Assert.Equal(1, r.Count("taskmgr.close"));
        Assert.Equal(ShellAsk.Handled, r.Shell.Press(new KeyPress("Escape")));
        Assert.StartsWith("It did not close", r.Said(Mail));
        await r.Do("force", Mail);
        await r.Do("forceno", Mail);
        Assert.StartsWith("It did not close", r.Said(Mail));
        await r.Do("force", Mail);
        await r.Do("forceyes", Mail);
        Assert.Equal(2, r.Count("taskmgr.close"));
        Assert.True(r.Last("taskmgr.close").Flag("force"));
        Assert.Equal("Ending...", r.Said(Mail));
    });

    [Fact]
    public void Close_and_Force_stand_on_every_row_that_may_be_closed() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Do("toggle", Mail);
        string Buttons(string key) => r.Shell.Page!.RowButtons(r.Row(key)).Words();
        Assert.Equal("Close / Force", Buttons(Mail));
        Assert.Equal("Close / Force", Buttons(Sync));
        Assert.Equal(("", "", ""), (Buttons(Explorer), Buttons(ProcRig.Host), Buttons(MailChild)));
    });

    [Fact]
    public void A_refusal_is_said_on_the_row_and_leaves_after_twelve_seconds() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Fail("taskmgr.close", "Windows denied access");
        await r.Do("close", Draw);
        Assert.Contains("Windows denied access", r.Said(Draw));
        Assert.StartsWith("Not ", r.Said(Draw));
        Assert.Equal(NoteLook.Bad, r.Row(Draw).Note!.Look);
        Assert.Empty(r.Shell.Notes);   // said once, on the row
        r.Fail("taskmgr.properties", "no such page");
        await r.Do("properties", Sync);
        Assert.Equal("Properties did not open: no such page", r.Said(Sync));
        for (var i = 0; i < 13; i++) await r.Pass(1000);
        Assert.Equal("", r.Said(Sync));
    });

    [Fact]
    public void Ending_one_process_names_it_by_pid_and_start_time() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Do("toggle", Mail);
        r.Answer("taskmgr.endpid", Done);
        await r.Do("end", MailChild);
        var a = r.Last("taskmgr.endpid").Args;
        Assert.Equal((11, "77"), (a["pid"]!.GetValue<int>(), a["created"]!.GetValue<string>()));
        Assert.Equal(0, r.Count("taskmgr.close"));
        r.Fail("taskmgr.endpid", "it is protected");
        await r.Do("end", MailChild);
        Assert.Equal("Not ended: it is protected", r.Said(MailChild));
        Assert.Equal("", r.Said(Mail));
    });

    [Theory]   // Windows' own words, as the sidecar has them, come through whole
    [InlineData("end", ProcRig.Host, "taskmgr.endpid", "Do you want to end 'Host Process'?", "If an open program is associated with this process, it will close and you will lose any unsaved data. If you end a system process, it might result in system instability. Are you sure you want to continue?", null, "End process")]
    [InlineData("end", ProcRig.Host, "taskmgr.endpid", "Do you want to end the system process 'Host Process'?", "Ending this process will shut down the operating system immediately. You will lose all unsaved data. Are you sure you want to continue?", "Abandon unsaved data and shut down.", "Shut down")]
    [InlineData("end", ProcRig.MailChild, "taskmgr.endpid", "Do you want to end 'Mail helper'?", "This is part of Mantle. Ending it closes Mantle's bar, panels and this window until Mantle starts again.", null, "End process")]
    [InlineData("eff", ProcRig.Draw, "taskmgr.efficiency", "Turn on Efficiency mode for 'Fabrikam Draw'?", "Efficiency mode lowers the process priority and improves power efficiency. Turning it on for a system process could cause system instability.", null, "Turn on Efficiency mode")]
    [InlineData("dump", ProcRig.Host, "taskmgr.dump", "Create a memory dump of 'Host Process'?", "The dump file holds everything in this process's memory, which can include passwords and other secrets.", null, "Create dump file")]
    public void The_sidecars_question_is_asked_in_its_own_words_before_anything_is_done(string id, string row, string verb, string title, string text, string? check, string button) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var q = new JsonObject { ["ok"] = false, ["needsConfirm"] = true, ["confirm"] = new JsonObject { ["title"] = title, ["text"] = text, ["check"] = check, ["button"] = button } }.ToJsonString();
        r.Own[verb] = a => new(ShellRig.Ok(a["confirmed"]?.GetValueKind() == System.Text.Json.JsonValueKind.True ? """{"ok":true,"path":"C:\\Dumps\\a.dmp"}""" : q));
        if (row == MailChild) await r.Do("toggle", Mail);
        var going = r.Do(id, row);
        await r.Settle();
        var now = r.Shell.Asks.Now!;
        Assert.Equal((title, text, check), (now.Title, now.Text, now.Question.Check));
        Assert.Equal((button, true, check is not null), (now.Buttons[0].Label, now.Buttons[0].Danger, now.Buttons[0].Off));
        now.Cancel();
        await going;
        Assert.DoesNotContain(r.Calls, c => c.Is(verb) && c.Flag("confirmed"));
        Assert.Equal("", r.Said(row));
        going = r.Do(id, row);
        await r.Settle();
        r.Shell.Asks.Now!.Tick(true);
        await r.Shell.Asks.Now.PressAsync("ok");
        await r.Settle();
        Assert.True(r.Last(verb).Flag("confirmed"));
        if (id == "dump") { Assert.Equal("Dump process", r.Shell.Asks.Now!.Title); await r.Shell.Asks.Now.PressAsync("ok"); }
        await going;
        Assert.Null(r.Shell.Asks.Now);
    });

    [Fact]
    public void Windows_Explorer_is_restarted_by_the_button_and_Delete_and_ended_only_from_its_menu() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.restartexplorer", Done);
        r.Answer("taskmgr.endpid", Done);
        r.Table().Select(Explorer);
        await r.Shell.EndTaskAsync();
        await r.Do("restart", Explorer);
        Assert.Equal((2, 0), (r.Count("taskmgr.restartexplorer"), r.Count("taskmgr.endpid")));
        await r.Do("endonly", Explorer);
        Assert.Equal(40, r.Last("taskmgr.endpid").Args["pid"]!.GetValue<int>());
        r.Fail("taskmgr.restartexplorer", "it did not come back");
        await r.Do("restart", Explorer);
        Assert.Equal("Windows Explorer did not restart: it did not come back", r.Said(Explorer));
    });

    [Fact]
    public void Something_that_needs_the_administrator_road_offers_to_set_it_up() => HostLoop.Run(async (loop, time) =>
    {
        var asked = 0;
        var r = Make(time);
        r.Fail("taskmgr.endpid", "Access is denied");
        await Open(r, setUp: () => { asked++; return new(OpAnswer.Yes); });
        await r.Do("end", ProcRig.Host);
        var note = r.Row(ProcRig.Host).Note!;
        Assert.Equal((TaskShell.SetUpDo, "Set up administrator access"), (note.Do, note.DoLabel));
        await r.Do(note.Do!, ProcRig.Host);
        Assert.Equal(1, asked);
    });

    // ------------------------------------------------------------------ Trim

    [Fact]
    public void Trim_says_how_much_came_back() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.trim", $$"""{"before":{{655L * 1048576}},"after":{{214L * 1048576}},"trimmed":1}""");
        await r.Do("trim", Draw);
        Assert.Equal("""[{"pid":20,"created":"140"}]""", r.Last("taskmgr.trim").Args["procs"]!.ToJsonString());
        Assert.Equal("Memory trimmed: 655 MB → 214 MB", r.Said(Draw));
        r.Fail("taskmgr.trim", "Windows denied access");
        await r.Do("trim", Draw);
        Assert.StartsWith("Not trimmed: ", r.Said(Draw));
        Assert.Contains("Windows denied access", r.Said(Draw));
    });

    // ------------------------------------------------------------------ Efficiency mode

    [Fact]
    public void Efficiency_mode_asks_first_until_told_not_to() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.efficiency", Done);
        int Real() => r.Calls.Count(c => c.Is("taskmgr.efficiency") && !c.Flag("dryRun"));
        var going = r.Do("eff", Draw);
        await r.Settle();
        var q = r.Shell.Asks.Now!;
        Assert.Equal("Turn on Efficiency mode?", q.Title);
        Assert.Equal("Efficiency mode lowers the priority of Fabrikam Draw and improves power efficiency. This might cause instability for some processes.", q.Text);
        Assert.Equal("Don't ask me again", q.Question.Option);
        q.Cancel();
        await going;
        Assert.Equal(0, Real());
        going = r.Do("eff", Draw);
        await r.Settle();
        r.Shell.Asks.Now!.SetOption(true);
        await r.Shell.Asks.Now.PressAsync("ok");
        await going;
        var a = r.Last("taskmgr.efficiency").Args;
        Assert.Equal((20, "140", true), (a["pid"]!.GetValue<int>(), a["created"]!.GetValue<string>(), a["on"]!.GetValue<bool>()));
        Assert.False(r.Shell.Settings.AskBeforeEfficiency);
        await r.Do("eff", Draw);
        Assert.Equal(2, Real());
        await r.Do("eff", Sync);   // it is on: off, and nothing is asked
        Assert.False(r.Last("taskmgr.efficiency").Args["on"]!.GetValue<bool>());
        r.Fail("taskmgr.efficiency", "Windows said no");
        await r.Do("eff", Sync);
        Assert.Equal("Efficiency mode was not turned off: Windows said no", r.Said(Sync));
        Assert.Equal("Windows does not allow Efficiency mode for Windows processes.", (await r.Do("eff", ProcRig.Host)).Reason);
    });

    // ------------------------------------------------------------------ the windows

    [Fact]
    public void Switch_front_minimize_and_maximize_reach_the_right_window() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskview.activate", Done);
        r.Answer("topbar.window", Done);
        await r.Do("expandall"); await r.Settle(); await r.Pass(1000);
        await r.Do("toggle", MailChild); await r.Settle();
        const string win = MailChild + ">w11:102", sketch = Draw + ">w20:201";
        await r.Do("switch", win);
        Assert.Equal("102", r.Last("taskview.activate").Args["hwnd"]!.GetValue<string>());
        Assert.Equal(0, r.Minimized);
        await r.Shell.SetAsync("minimizeOnUse", JsonValue.Create(true));
        await r.Do("front", win);
        Assert.Equal(0, r.Minimized);
        r.Table().Select(win);
        await r.Shell.EnterAsync();
        Assert.Equal((3, 1), (r.Count("taskview.activate"), r.Minimized));
        await r.Do("minimize", win);
        Assert.Equal(("102", "minimize"), (r.Last("topbar.window").Args["hwnd"]!.GetValue<string>(), r.Last("topbar.window").Args["action"]!.GetValue<string>()));
        await r.Do("maximize", win);
        Assert.Equal("zoom", r.Last("topbar.window").Args["action"]!.GetValue<string>());
        await r.Do("maximize", sketch);   // it is maximized already
        Assert.Equal(2, r.Count("topbar.window"));
        r.Answer("layouts.windows", """{"windows":[]}""");
        await r.Do("switch", Draw);
        Assert.Equal("Not switched to: Fabrikam Draw has no window on this desktop to switch to.", r.Said(Draw));
        r.Fail("layouts.windows", "no answer");
        await r.Do("minimize", win);
        Assert.StartsWith("Not minimized: Mantle could not list the windows", r.Said(Mail));   // a window's app says it
    });

    [Theory]
    [InlineData("switch", 0)]      // its own dialog is in front already
    [InlineData("switch", 150)]
    [InlineData("front", 150)]
    [InlineData("switch", 0, ShellRig.NoAnswer, PlatformOutcome.TimedOut)]      // the answer came too late, the window did not
    [InlineData("front", 150, ShellRig.NoAnswer, PlatformOutcome.TimedOut)]
    public void A_refused_switch_that_worked_after_all_is_not_called_a_failure(string op, int late, string words = ShellRig.KeptFront, PlatformOutcome how = PlatformOutcome.Failed) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Shell.SetAsync("minimizeOnUse", JsonValue.Create(true));
        await r.Do("toggle", Mail);
        await r.Do("toggle", MailChild); await r.Settle();
        var (said, _) = await r.Refused(words, ms => ms >= late, () => r.Do(op, MailChild + ">w11:102"), how);
        Assert.True(said.Ok, said.Reason);
        Assert.Equal(("", op == "switch" ? 1 : 0), (r.Said(Mail), r.Minimized));
        Assert.All(r.Looked, h => Assert.Equal("102", h));
        Assert.InRange(r.Looked.Count, late == 0 ? 1 : 2, late == 0 ? 1 : 7);
    });

    [Theory]
    [InlineData(ShellRig.KeptFront)]
    [InlineData(ShellRig.KeptFront + ", and this window is not responding")]
    [InlineData(ShellRig.NoAnswer, PlatformOutcome.TimedOut)]
    public void A_refused_switch_with_another_app_in_front_is_said(string words, PlatformOutcome how = PlatformOutcome.Failed) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Shell.SetAsync("minimizeOnUse", JsonValue.Create(true));
        var (said, ms) = await r.Refused(words, _ => false, () => r.Do("switch", Draw), how);
        Assert.Equal((false, "Not switched to: " + words, 0), (said.Ok, r.Said(Draw), r.Minimized));
        Assert.InRange(r.Looked.Count, 2, 7);
        Assert.InRange(ms, LateSwitch.WaitMs, LateSwitch.WaitMs + 200);
    });

    [Theory]
    [InlineData("switch", "that window closed before Mantle could switch to it", false)]
    [InlineData("switch", "access denied", false)]
    [InlineData("switch", ShellRig.KeptFront, true)]
    [InlineData("minimize", ShellRig.KeptFront, false)]
    public void The_front_window_is_not_looked_at_for_another_refusal_or_in_a_test_run(string op, string words, bool test) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time), test);
        r.Fail("topbar.window", words);
        var (said, _) = await r.Refused(words, _ => true, () => r.Do(op, Mail));
        Assert.Equal((false, 0, 0), (said.Ok, r.Looked.Count, r.Minimized));
        Assert.Contains(words, r.Said(Mail));
    });

    // ------------------------------------------------------------------ the dump file

    [Fact]
    public void A_dump_says_it_is_working_then_where_the_file_is() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.dump"] = a => a["dryRun"] is null ? new(gate.Task) : new(ShellRig.Ok("""{"ok":true,"dryRun":true,"path":"C:\\Dumps\\draw.dmp"}"""));
        var going = r.Do("dump", Draw);
        await r.Settle();
        var d = r.Shell.Asks.Now!;
        Assert.Equal(("Dumping process", "Dumping Fabrikam Draw (PID 20)...", "OK", true), (d.Title, d.Text, d.Buttons.Single().Label, d.Buttons.Single().Off));
        gate.SetResult(ShellRig.Ok("""{"ok":true,"path":"C:\\Dumps\\draw.dmp"}"""));
        await r.Settle();
        Assert.Equal(("Dump process", "The file has been created successfully."), (d.Title, d.Text));
        Assert.Equal(@"C:\Dumps\draw.dmp", ((DumpBody)d.Question.Body!).File);
        r.OpenWhy = "the folder is gone";
        await d.PressAsync("open");
        Assert.Contains("the folder is gone", ((DumpBody)d.Question.Body!).Why);
        r.OpenWhy = null;
        await d.PressAsync("open");
        await going;
        Assert.Equal((Outside.Reveal, @"C:\Dumps\draw.dmp"), r.Opened[^1]);
        Assert.Equal("", r.Said(Draw));
    });

    [Fact]
    public void A_dump_that_fails_says_why_in_the_dialog_or_on_the_row_when_it_was_closed() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.dump"] = a => a["dryRun"] is null ? new(gate.Task) : new(ShellRig.Ok(Done));
        var going = r.Do("dump", Draw);
        await r.Settle();
        var d = r.Shell.Asks.Now!;
        gate.SetResult(PlatformReply.Fail(PlatformOutcome.Failed, "the disk is full"));
        await r.Settle();
        Assert.Equal("The dump file was not created: the disk is full", d.Text);
        await d.PressAsync("ok");
        await going;
        Assert.Equal("", r.Said(Draw));
        gate = new TaskCompletionSource<PlatformReply>();
        going = r.Do("dump", Draw);
        await r.Settle();
        r.Shell.Asks.Now!.Cancel();
        gate.SetResult(PlatformReply.Fail(PlatformOutcome.Failed, "the disk is full"));
        await going;
        Assert.Equal("The dump file was not created: the disk is full", r.Said(Draw));
    });

    // ------------------------------------------------------------------ the rest of the menu

    [Fact]
    public void Location_opens_in_Mantle_Files_and_the_row_says_when_File_Explorer_did_it() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        string? why = null;
        var asked = 0;
        r.Files = p => { Assert.Equal(@"C:\Apps\draw.exe", p); asked++; return why; };
        await Open(r);
        await r.Do("reveal", Draw);
        Assert.Equal((1, 0, ""), (asked, r.Opened.Count, r.Said(Draw)));
        why = TaskMgrFeature.FilesWhy(CommandResult.Fail(FilesFeature.OffWords));
        await r.Do("reveal", Draw);
        Assert.Equal((Outside.Reveal, @"C:\Apps\draw.exe"), r.Opened.Single());
        Assert.Equal("Mantle Files is switched off, so it opened in File Explorer.", r.Said(Draw));
        why = TaskMgrFeature.FilesWhy(CommandResult.Fail(FilesFeature.FullWords));
        await r.Do("reveal", Draw);
        Assert.Equal($"Mantle Files did not open ({FilesFeature.FullWords}), so it opened in File Explorer.", r.Said(Draw));
    });

    [Fact]
    public async Task Files_that_is_not_there_counts_as_switched_off()
    {
        Assert.Null(TaskMgrFeature.FilesWhy(CommandResult.Success()));
        Assert.Equal(TaskShellHost.FilesOff, TaskMgrFeature.FilesWhy(CommandResult.Fail(FilesFeature.StoppedWords)));
        Assert.Equal(TaskShellHost.FilesOff, TaskMgrFeature.FilesWhy(await new CommandBus().CallAsync("files.open")));
    }

    [Fact]
    public void Details_search_location_and_properties() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.properties", Done);
        await r.Do("search", Draw);
        Assert.Equal((Outside.Url, "https://www.bing.com/search?q=draw.exe"), r.Opened[^1]);
        await r.Do("reveal", Draw);
        Assert.Equal((Outside.Reveal, @"C:\Apps\draw.exe"), r.Opened[^1]);
        r.OpenWhy = "nothing opens folders here";
        await r.Do("reveal", Draw);
        Assert.Equal("The file location did not open: nothing opens folders here", r.Said(Draw));
        r.OpenWhy = null;
        await r.Do("properties", Draw);
        Assert.Equal(@"C:\Apps\draw.exe", r.Last("taskmgr.properties").Args["path"]!.GetValue<string>());
        await r.Do("toggle", Mail);
        await r.Do("details", MailChild);
        Assert.Equal("details", r.Shell.PageId);
        Assert.Equal(new PageArg(11, "77"), ((ListPage)r.Shell.Page!).Arg);
    });

    [Fact]
    public void A_file_Windows_does_not_show_has_no_location_and_no_properties() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, ShellRig.Proc(20, "draw.exe").Replace("\"path\":\"C:\\\\Apps\\\\draw.exe\"", "\"path\":null")));
        await Open(r);
        var off = r.Shell.Page!.RowMenu(r.Row(Draw)).Where(i => i.Do is "reveal" or "properties").Select(i => i.Off);
        Assert.All(off, o => Assert.Equal("Windows did not let Mantle see where its file is", o));
        await r.Do("properties", Draw);
        Assert.Equal(0, r.Count("taskmgr.properties"));
    });

    // ------------------------------------------------------------------ the guards

    [Fact]
    public void A_process_that_has_gone_is_not_touched_even_when_its_number_is_used_again() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var old = r.Row(Draw);
        await r.Do("toggle", Mail);
        var child = r.Row(MailChild);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Without("draw.exe").Where(p => !p.Contains("mailview.exe")).Concat(new[]
            { ShellRig.Proc(20, "other.exe").Replace("\"created\":\"140\"", "\"created\":\"999\""), ShellRig.Proc(11, "other2.exe").Replace("\"created\":\"77\"", "\"created\":\"998\"") }).ToArray()));
        await r.Pass(1000);
        foreach (var (id, row) in new[] { ("end", old), ("force", old), ("forceyes", old), ("trim", old), ("dump", old), ("switch", old), ("end", child), ("dump", child) })
            await r.Shell.PickAsync(id, row);
        Assert.All(new[] { "taskmgr.close", "taskmgr.trim", "taskmgr.endpid", "taskmgr.dump", "taskview.activate" }, v => Assert.Equal(0, r.Count(v)));
        Assert.NotEmpty(r.Shell.Notes);
    });

    [Fact]
    public void A_test_Mantle_changes_nothing_and_says_so() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        foreach (var v in new[] { "taskmgr.close", "taskmgr.trim", "taskmgr.endpid", "taskmgr.efficiency", "taskmgr.dump", "taskmgr.restartexplorer", "taskview.activate", "topbar.window" })
            r.Answer(v, """{"ok":true,"dryRun":true,"how":"wm_close"}""");
        await Open(r, test: true);
        await r.Shell.SetAsync("askBeforeEfficiency", JsonValue.Create(false));
        await r.Do("end", Draw);
        await r.Do("trim", Mail);
        await r.Do("end", ProcRig.Host);
        await r.Do("eff", Draw);
        await r.Do("restart", Explorer);
        await r.Do("switch", Draw);
        await r.Do("minimize", Draw);
        var going = r.Do("dump", Draw);
        await r.Settle();
        Assert.StartsWith("Test Mantle: no dump file was written.", r.Shell.Asks.Now!.Text);
        await r.Shell.Asks.Now.PressAsync("ok");
        await going;
        var did = r.Calls.Where(c => c.Verb is not ("taskmgr.snapshot" or "taskmgr.perf" or "taskmgr.gpu" or "taskmgr.procextra" or "layouts.windows" or "taskmgr.icon" or "taskmgr.netsample")).ToArray();
        Assert.True(did.Length >= 8);
        Assert.All(did, c => Assert.True(c.Flag("dryRun"), c.Verb));
        Assert.NotEqual("", r.Said(ProcRig.Host));
    });

    [Fact]
    public void The_strict_road_never_carries_a_yes_to_Windows_question_and_the_other_road_always_names_the_process() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.close", Closed("wm_close"));
        r.Answer("taskmgr.trim", """{"before":0,"after":0,"trimmed":0}""");
        r.Answer("taskmgr.endpid", Done);
        await r.Do("toggle", Mail);
        await r.Do("trim", Sync); await r.Do("close", Sync); await r.Do("end", MailChild); await r.Do("end", ProcRig.Host);
        await r.Do("trim", ProcRig.Host); await r.Do("force", ProcRig.Host); await r.Do("force", Explorer); await r.Do("trim", Explorer);
        Assert.All(r.Calls.Where(c => c.Verb is "taskmgr.close" or "taskmgr.trim"), c => Assert.False(c.Args.ContainsKey("confirmed")));
        Assert.Equal((1, 1), (r.Count("taskmgr.close"), r.Count("taskmgr.trim")));   // Windows' own and Explorer never go down it
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.endpid")), c => Assert.True(c.Args["pid"] is not null && c.Args["created"]!.GetValue<string>().Length > 0));
        Assert.StartsWith("Not trimmed: ", r.Said(Explorer));
    });

    [Fact]
    public void The_log_never_has_a_name_a_title_or_a_path() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.close", Closed("wm_close"));
        r.Fail("taskmgr.trim", "no");
        await r.Do("close", Mail); await r.Do("trim", Draw); await r.Do("end", ProcRig.Host); await r.Do("dump", Draw); await r.Do("reveal", Draw);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs().Skip(3).ToArray()));
        await r.Pass(1000);
        Assert.NotEmpty(r.Log);
        var all = string.Join("\n", r.Log);
        foreach (var word in new[] { "Contoso", "Fabrikam", "mail", "draw", "Inbox", "Sketch", "Apps", "Host Process", "svchost" }) Assert.DoesNotContain(word, all, StringComparison.OrdinalIgnoreCase);
    });
}
