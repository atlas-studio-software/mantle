using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Kit;

// the one road for questions, the two for administrator rights, and Run new task
public class AskCallsTests
{
    static readonly TimeSpan T = TimeSpan.FromSeconds(8);
    static readonly Question Own = new("Turn it on?", "It may be slow.") { Ok = "Turn on" };
    static ShellRig Rig(ManualTime time, bool test = false, bool admin = false) =>
        new ShellRig(time).Start(test, admin, null, ("processes", () => new ListPage("Processes", 10)));
    static Op End(Question? ask = null) => Op.On("taskmgr.endpid", 10, "70") with { Ask = ask, OkWord = "End process" };

    // ------------------------------------------------------------------ questions

    [Fact]
    public void One_question_at_a_time_Cancel_has_the_keys_and_closing_the_window_says_no_to_all() => HostLoop.Run(async (loop, time) =>
    {
        var q = new AskQueue();
        var (a, b, c) = (q.AskAsync(new("A")), q.AskAsync(new("B")), q.AskAsync(new("C")));
        Assert.Equal(("A", "cancel"), (q.Now!.Question.Title, q.Now.Focus));
        await q.Now.EnterAsync(q.Now.Focus);
        Assert.False((await a).Yes);
        Assert.Equal("B", q.Now!.Question.Title);
        await q.Now.EnterAsync();                   // nothing has the keys: the yes button
        Assert.True((await b).Yes);
        var d = q.AskAsync(new("D"));
        q.CancelAll();
        Assert.False((await c).Yes); Assert.False((await d).Yes);
        Assert.Null(q.Now);
    });

    [Fact]
    public void A_tick_that_has_to_be_set_greys_yes_and_an_option_is_told_back() => HostLoop.Run(async (loop, time) =>
    {
        var q = new AskQueue();
        var a = q.AskAsync(new("A") { Check = "Abandon unsaved data and shut down.", Option = "Don't ask me again" });
        Assert.True(q.Now!.Buttons[0].Off);
        await q.Now.PressAsync("ok");
        Assert.False(a.IsCompleted);
        q.Now.Tick(true); q.Now.SetOption(true);
        await q.Now.PressAsync("ok");
        Assert.Equal(new AskAnswer(true, true, "ok"), await a);
    });

    // ------------------------------------------------------------------ doing something

    [Fact]
    public void The_helpers_own_question_is_shown_and_only_a_yes_sends_it_confirmed() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Own["taskmgr.endpid"] = a => new(ShellRig.Ok(a["confirmed"] is null
            ? """{"ok":false,"needsConfirm":true,"confirm":{"title":"Do you want to end Contoso Notes?","text":"Unsaved data is lost.","check":"Abandon"}}""" : """{"ok":true}"""));
        var no = r.Shell.OpAsync(End());
        var q = r.Shell.Asks.Now!.Question;
        Assert.Equal(("Do you want to end Contoso Notes?", "Unsaved data is lost.", "Abandon", "End process", true), (q.Title, q.Text, q.Check, q.Ok, q.Danger));
        r.Shell.Asks.Now.Cancel();
        Assert.True((await no).Cancelled);
        Assert.Equal(1, r.Count("taskmgr.endpid"));
        var yes = r.Shell.OpAsync(End());
        r.Shell.Asks.Now!.Tick(true);
        await r.Shell.Asks.Now.PressAsync("ok");
        Assert.True((await yes).Ok);
        Assert.True(r.Calls[^1].Flag("confirmed"));
        Assert.Equal(("70", 10), (r.Calls[^1].Args["created"]!.GetValue<string>(), r.Calls[^1].Args["pid"]!.GetValue<int>()));
    });

    [Fact]
    public void With_a_question_of_Windows_the_dry_run_comes_first_and_the_helpers_words_win() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Answer("taskmgr.endpid", """{"ok":true}""");
        var a = r.Shell.OpAsync(End(Own));
        Assert.True(r.Calls.Single().Flag("dryRun"));
        Assert.Equal("Turn it on?", r.Shell.Asks.Now!.Question.Title);
        await r.Shell.Asks.Now.PressAsync("ok");
        Assert.True((await a).Ok);
        Assert.Equal(2, r.Count("taskmgr.endpid"));
        Assert.False(r.Calls[1].Flag("dryRun"));

        r.Calls.Clear();
        r.Own["taskmgr.endpid"] = x => new(ShellRig.Ok(x["confirmed"] is null ? """{"ok":false,"needsConfirm":true,"title":"Its own words"}""" : """{"ok":true}"""));
        a = r.Shell.OpAsync(End(Own));
        Assert.Equal("Its own words", r.Shell.Asks.Now!.Question.Title);
        await r.Shell.Asks.Now.PressAsync("ok");
        Assert.True((await a).Ok);
        Assert.Null(r.Shell.Asks.Now);              // never two questions

        r.Answer("taskmgr.endpid", """{"ok":false,"reason":"Windows protects it"}""");
        var no = await r.Shell.OpAsync(End(Own) with { Head = "Could not end Contoso Notes" });
        Assert.Equal("Could not end Contoso Notes: Windows protects it", no.Reason);
    });

    [Fact]
    public void A_test_Mantle_never_sends_anything_but_dry_runs() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time, test: true);
        r.Answer("taskmgr.endpid", """{"ok":true,"dryRun":true,"reason":"would end it"}""");
        var a = r.Shell.OpAsync(End(Own));
        await r.Shell.Asks.Now!.PressAsync("ok");
        Assert.True((await a).DryRun);
        await r.Shell.OpAsync(End());
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.endpid")), c => Assert.True(c.Flag("dryRun")));
        Assert.True((await r.Shell.WindowsAsync()).DryRun);
        Assert.Empty(r.Opened);
    });

    [Fact]
    public void A_process_whose_number_went_to_another_program_is_left_alone() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Answer("taskmgr.endpid", """{"ok":true}""");
        r.Shell.View(true, true); await r.Settle();
        Assert.Equal(TaskCalls.Gone, (await r.Shell.OpOnAsync("taskmgr.endpid", 10, "69")).Reason);
        Assert.Equal(0, r.Count("taskmgr.endpid"));
        Assert.True((await r.Shell.OpOnAsync("taskmgr.endpid", 10, "70")).Ok);
        Assert.Equal(1, r.Count("taskmgr.endpid"));
    });

    // ------------------------------------------------------------------ administrator rights

    [Fact]
    public void What_Windows_refuses_goes_to_the_administrator_helper_once_and_only_for_its_own_verbs() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time, admin: true);
        r.Answer("taskmgr.endpid", """{"ok":false,"reason":"access denied"}""");
        r.AnswerAdmin("taskmgr.endpid", """{"ok":true,"by":"helper"}""");
        var a = await r.Shell.Calls.AskAsync("taskmgr.endpid", new JsonObject { ["dryRun"] = true }, T);
        Assert.True(a.Ok);
        Assert.Equal("helper", a.Result.GetProperty("by").GetString());
        Assert.True(r.Calls[^1] is { Admin: true } last && last.Flag("dryRun"));

        a = await r.Shell.Calls.AskAsync("taskmgr.endpid", new JsonObject(), T, retry: false);
        Assert.Equal((false, true, "needs administrator: access denied"), (a.Ok, a.NeedsAdmin, a.Reason));
        r.Answer("taskmgr.close", """{"ok":false,"needsAdmin":true,"reason":"not yours"}""");
        a = await r.Shell.Calls.AskAsync("taskmgr.close", new JsonObject(), T);
        Assert.Equal((true, false, 1), (a.NeedsAdmin, a.Setup, r.Calls.Count(c => c.Admin)));

        r.Admin["taskmgr.endpid"] = _ => throw new InvalidOperationException("pipe gone");
        Assert.Equal("the administrator helper failed (pipe gone)", (await r.Shell.Calls.AskAsync("taskmgr.endpid", new JsonObject(), T)).Reason);
        r.Admin["taskmgr.endpid"] = _ => new(PlatformReply.Fail(PlatformOutcome.TimedOut, "late"));
        Assert.Equal("the administrator helper did not answer", (await r.Shell.Calls.AskAsync("taskmgr.endpid", new JsonObject(), T)).Reason);
    });

    [Fact]
    public void Without_the_helper_a_refusal_says_how_to_get_it_and_a_plain_failure_does_not() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Answer("taskmgr.priority", """{"ok":false,"reason":"Access is denied"}""");
        var a = await r.Shell.Calls.AskAsync("taskmgr.priority", new JsonObject(), T);
        Assert.Equal((true, true, "needs administrator: Access is denied. " + TaskCalls.Hint), (a.NeedsAdmin, a.Setup, a.Reason));
        r.Own["taskmgr.priority"] = _ => throw new InvalidOperationException("no pipe");
        a = await r.Shell.Calls.AskAsync("taskmgr.priority", new JsonObject(), T);
        Assert.Equal((false, false, "no pipe"), (a.NeedsAdmin, a.Setup, a.Reason));
        a = await r.Shell.Calls.AdminAsync("taskmgr.apphistory", new JsonObject(), T);
        Assert.True(a is { NeedsAdmin: true, Setup: true });
        r.Answer("taskmgr.priority", """{"ok":false}""");
        Assert.Equal("it did not work", (await r.Shell.Calls.AskAsync("taskmgr.priority", new JsonObject(), T)).Reason);
    });

    // ------------------------------------------------------------------ Run new task

    [Fact]
    public void Run_new_task_opens_on_the_last_line_runs_it_and_keeps_it_first() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Saved["runHistory"] = new JsonArray("winver", "notepad");
        r.Answer("taskmgr.runtask", """{"ok":true}""");
        var run = r.Shell.PickAsync(TaskShell.RunDo);
        var body = Assert.IsType<RunTaskBody>(r.Shell.Asks.Now!.Question.Body);
        Assert.Equal(("Create new task", "winver", "body"), (r.Shell.Asks.Now.Question.Title, body.Line, r.Shell.Asks.Now.Focus));
        Assert.Equal(new[] { "OK", "Cancel", "Browse..." }, r.Shell.Asks.Now.Buttons.Select(b => b.Label));
        await r.Shell.PickAsync(TaskShell.RunDo);   // it is open already
        body.Line = "  ";
        Assert.True(r.Shell.Asks.Now.Buttons[0].Off);
        body.Line = " NOTEPAD ";
        body.AsAdmin = true;
        await r.Shell.Asks.Now.EnterAsync();
        Assert.True((await run).Ok);
        var sent = r.Calls.Single(c => c.Is("taskmgr.runtask"));
        Assert.Equal(("NOTEPAD", true, false), (sent.Args["line"]!.GetValue<string>(), sent.Flag("admin"), sent.Admin));
        Assert.Equal(new[] { "NOTEPAD", "winver" }, RunTaskBody.Read(r.Saved["runHistory"]));
        Assert.Equal(RunTaskBody.MaxHistory, RunTaskBody.Add(Enumerable.Range(0, 40).Select(i => "l" + i).ToArray(), "new").Count);
    });

    [Fact]
    public void A_line_that_does_not_run_stays_in_the_box_with_the_reason() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Answer("taskmgr.runtask", """{"ok":false,"reason":"not found"}""");
        var run = r.Shell.PickAsync(TaskShell.RunDo);
        var body = (RunTaskBody)r.Shell.Asks.Now!.Question.Body!;
        body.Line = "nothere";
        await r.Shell.Asks.Now.PressAsync("ok");
        Assert.Equal("Windows cannot find 'nothere', or it did not start: not found", body.Failed!.Reason);
        Assert.False(run.IsCompleted);
        Assert.False(r.Saved.ContainsKey("runHistory"));
        r.Picked = new(@"C:\My Tools\a.exe");
        await r.Shell.Asks.Now.PressAsync("browse");
        Assert.Equal(("\"C:\\My Tools\\a.exe\"", null), (body.Line, body.Failed));
        r.Picked = new(null, "no box");
        await r.Shell.Asks.Now.PressAsync("browse");
        Assert.Equal("Browse did not open: no box", body.Failed!.Reason);
        body.Line = new string('x', RunTaskBody.MaxLine + 1);
        await r.Shell.Asks.Now.PressAsync("ok");
        Assert.Contains(RunTaskBody.TooLong, body.Failed!.Reason);
        r.Shell.Close();
        Assert.True((await run).Cancelled);
    });

    [Fact]
    public void In_a_test_Mantle_the_line_is_only_said() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time, test: true);
        r.Answer("taskmgr.runtask", """{"ok":true,"dryRun":true}""");
        var run = r.Shell.PickAsync(TaskShell.RunDo);
        ((RunTaskBody)r.Shell.Asks.Now!.Question.Body!).Line = "winver";
        await r.Shell.Asks.Now.PressAsync("ok");
        Assert.Equal("Test Mantle: \"winver\" was not run.", (await run).Reason);
        Assert.True(r.Calls.Single().Flag("dryRun"));
    });

    // ------------------------------------------------------------------ settings and numbers

    [Fact]
    public void Settings_read_what_they_know_and_refuse_the_rest_in_words()
    {
        var s = TmSettings.Read(JsonNode.Parse("""{"theme":"dark","updateSpeed":"warp","startPage":"apps","alwaysOnTop":true,"minimizeOnUse":"yes","other":1}"""));
        Assert.Equal(TmSettings.Default with { }, TmSettings.Read(null));
        Assert.Equal(("dark", "normal", "processes", true, false, true), (s.Theme, s.UpdateSpeed, s.StartPage, s.AlwaysOnTop, s.MinimizeOnUse, s.AskBeforeEfficiency));
        Assert.Equal(s, TmSettings.Read(s.Write()));
        Assert.Equal("theme is system, light or dark", s.With("theme", "pink").Why);
        Assert.Equal("update speed is high, normal, low or paused", s.With("updateSpeed", 5).Why);
        Assert.Equal("that is not a page", s.With("startPage", "settings").Why);
        Assert.Equal("alwaysOnTop is on or off (true/false)", s.With("alwaysOnTop", "on").Why);
        Assert.Equal(new[] { "processes", "processes", "processes", "game" }, new[] { "apps", null, "x", "game" }.Select(TmSettings.PageOf));
        Assert.Equal((500, 3000, 4000, 0), (s.With("updateSpeed", "high").Settings!.TickMs(true), s.With("updateSpeed", "high").Settings!.TickMs(false),
            s.With("updateSpeed", "low").Settings!.TickMs(false), s.With("updateSpeed", "paused").Settings!.TickMs(true)));
    }

    static TaskSnapshot Snap(double t, params (int Pid, string Created, double? Io)[] procs) =>
        new(t, 4, -1, 0, procs.Select(p => TaskMgrCoreTests.P(p.Pid, 1, "a.exe", 1) with { Created = p.Created, Io = p.Io }).ToArray());

    [Fact]
    public void Disk_use_is_bytes_a_second_of_the_same_process_only()
    {
        var r = World.Rates(Snap(1000, (1, "a", 1000), (2, "a", 500), (3, "a", 900), (5, "a", null)), Snap(3000, (1, "a", 5000), (2, "b", 9000), (3, "a", 100), (4, "a", 7), (5, "a", 3)))!;
        Assert.Equal(2000, r["1|a"]);
        Assert.Single(r);                           // reused number, fallen count, new process, never read: no rate
        Assert.Null(World.Rates(null, Snap(1000)));
        Assert.Null(World.Rates(Snap(1000), Snap(1000)));
    }

    [Fact]
    public void The_machines_numbers_are_0_to_100_with_one_decimal_and_a_missing_one_has_its_reason()
    {
        var w = new World(new TaskMgrActs((_, _) => throw new InvalidOperationException(), true, () => 0, _ => { }, 0));
        static JsonElement J(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
        w.PutPerf(J("""{"totals":{"disk":12.345,"net":130}}"""));
        Assert.Equal((12.3, 100, null), (w.DiskTotal, w.NetTotal, w.DiskWhy));
        w.PutPerf(J("""{"totals":{"disk":null,"net":-4},"why":{"totals.disk":"no counter"}}"""));
        Assert.Equal((null, "no counter", 0), (w.DiskTotal, w.DiskWhy, w.NetTotal));
        w.PutGpu(J("""{"totals":{"gpu":7.77},"byPid":{"10":{"pct":60,"engine":"3D"},"x":{"pct":1}}}"""));
        Assert.Equal((7.8, new GpuUse(60, "3D"), 1, null), (w.GpuTotal, w.Gpu![10], w.Gpu.Count, w.GpuWhy));
        w.PutGpu(J("""{"why":{"gpu":"no driver"}}"""));
        Assert.Equal((null, null, "no driver"), (w.GpuTotal, w.Gpu, w.GpuWhy));
    }
}
