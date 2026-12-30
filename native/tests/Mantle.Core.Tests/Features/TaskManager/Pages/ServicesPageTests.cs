using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// <summary>Task Manager's Services page over made-up services (files-taskmgr.md, TM-334..358). Nothing here can reach a real one.</summary>
public class ServicesPageTests
{
    const string Verb = "taskmgr.services", Do = "taskmgr.service", Refusal = "Windows says access is denied";
    static readonly Func<ValueTask<OpAnswer>> SetUp = () => new(OpAnswer.Yes);

    static string Svc(string name, string? display, string? status, int? pid = null, string? desc = null, string? group = null, string more = "")
    {
        static string S(string? s) => s is null ? "null" : $"\"{s}\"";
        return $$"""{"name":"{{name}}","display":{{S(display)}},"pid":{{pid?.ToString() ?? "null"}},"desc":{{S(desc)}},"status":{{S(status)}},"group":{{S(group)}}{{more}}}""";
    }

    // out of order, as Windows gives them
    static readonly string[] Few =
    {
        Svc("WuSync", "Contoso Update", "Stopped", desc: "Finds and installs updates.", group: "netsvcs"),
        Svc("AudioHub", "Contoso Audio", "Running", 1012, "Plays sound for every program.", "LocalServiceNetwork"),
        Svc("Clock", "Contoso Clock", "Running", 1012, group: "LocalServiceNetwork"),
        Svc("Dial", "Contoso Dialler", "Running", 1012, group: "LocalServiceNetwork"),
        Svc("Printer", "Fabrikam Print Queue", "Running", 2040),
        Svc("Kernel", "Contoso Core", "Running", 900, group: "DcomLaunch", more: ""","canStop":false"""),
        Svc("Moving", "Contoso Mover", "Stopping", 77),
    };
    static readonly string Paused = Svc("Waits", "Contoso Waits", "Paused", 78);
    static string List(params string[] rows) => $$"""{"rows":[{{string.Join(",", rows)}}],"ms":5,"elevated":false,"fresh":true}""";

    static void T(Func<ShellRig, Task> body, Action<ShellRig>? first = null, bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null, PageArg? arg = null) => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time);
        r.Answer(Verb, List(Few));
        r.Own[Do] = a => new(ShellRig.Ok(a["dryRun"] is null ? """{"ok":true,"state":"Running"}""" : """{"ok":true,"dryRun":true,"reason":"Windows would allow it"}"""));
        first?.Invoke(r);
        r.Start(test, admin, setUp, ("services", () => new ServicesPage()), ("details", () => new ListPage("Details", 60)));
        r.Shell.Open("services", arg);
        r.Shell.View(true, true);
        await r.Settle();
        await body(r);
        r.Shell.Close();
    });

    static Table<ServiceRow> Tab(ShellRig r) => (Table<ServiceRow>)r.Shell.Page!.Table!;
    static TableItem<ServiceRow> Row(ShellRig r, string name) => Tab(r)["v" + name] ?? throw new InvalidOperationException("no row " + name);
    static string[] Names(ShellRig r) => Tab(r).Rows.Select(i => i.Row!.Name).ToArray();
    static Cell Cell(ShellRig r, string name, string column) => Row(r, name).Cells[Tab(r).Heads.ToList().FindIndex(h => h.Id == column)];
    static string Said(ShellRig r, string name) => Row(r, name).Note?.Text ?? "";
    static void Choose(ShellRig r, string name) => Tab(r).Select("v" + name);
    static PageCommand Button(ShellRig r, string id) => r.Shell.Commands.Single(c => c.Do == id);
    static string Bar(ShellRig r) => string.Join(" / ", r.Shell.Commands.Skip(1).Select(c => c.Off is null ? c.Label : $"({c.Label})"));
    static Task<OpAnswer> Pick(ShellRig r, string id, string? name = null) => r.Shell.PickAsync(id, name is null ? null : Row(r, name)).AsTask();
    static ShellRig.Sent[] Ops(ShellRig r) => r.Calls.Where(c => c.Is(Do)).ToArray();
    static string[] Sorted => new[] { "AudioHub", "Clock", "Dial", "Kernel", "Moving", "Printer", "WuSync" };

    // ---------------------------------------------------------------- the list

    [Fact]
    public void Every_service_is_drawn_in_five_columns_by_name() => T(r =>
    {
        Assert.Equal("Services", r.Shell.Title);
        Assert.Equal(new[] { "Name", "PID", "Description", "Status", "Group" }, Tab(r).Heads.Select(h => h.Title));
        Assert.Equal(Sorted, Names(r));
        Assert.Equal(new[] { "AudioHub", "1012", "Contoso Audio", "Running", "LocalServiceNetwork" }, Row(r, "AudioHub").Cells.Select(c => c.Text));
        Assert.Equal("Plays sound for every program.", Cell(r, "AudioHub", "desc").Tip);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.Empty(r.Shell.Notes);
        return Task.CompletedTask;
    });

    [Fact]
    public void What_Windows_did_not_say_is_a_dash_with_its_reason() => T(r =>
    {
        Assert.True(Cell(r, "WuSync", "pid").Missing);
        Assert.Equal("Not running, so it has no process", Cell(r, "WuSync", "pid").Tip);
        Assert.True(Cell(r, "Printer", "group").Missing);
        Assert.StartsWith("Not in a shared service host group", Cell(r, "Printer", "group").Tip);
        Assert.Equal("Contoso Clock", Cell(r, "Clock", "desc").Text);        // no description: its name is still there
        Assert.Equal("Contoso Clock", Cell(r, "Clock", "desc").Tip);
        Assert.True(Cell(r, "Bare", "status").Missing);
        Assert.Equal("Windows did not report its status", Cell(r, "Bare", "status").Tip);
        Assert.Equal("Windows did not say which process runs it", Cell(r, "Bare", "pid").Tip);
        Assert.True(Cell(r, "Bare", "desc").Missing);
        Choose(r, "Bare");
        Assert.Equal("(Start) / (Stop) / (Restart) / Open services", Bar(r));
        Assert.Contains("Windows did not report its status", Button(r, "start").Off);
        return Task.CompletedTask;
    }, r => r.Answer(Verb, List(Few.Append(Svc("Bare", null, null)).ToArray())));

    [Fact]
    public void Capital_letters_do_not_split_the_order_and_columns_have_Electrons_widths() => T(r =>
    {
        Assert.Equal(new[] { "alpha", "Beta", "gamma" }, Names(r));
        string Widths() => string.Join(" ", Tab(r).Heads.Skip(1).Select(h => $"{h.Id}:{h.Width}"));
        Assert.Equal("pid:70 desc:300 status:96 group:200", Widths());
        r.Shell.Width = 560;
        Assert.Equal("pid:70 desc:180 status:96 group:120", Widths());
        return Task.CompletedTask;
    }, r => r.Answer(Verb, List(Svc("gamma", "G", "Running", 1), Svc("Beta", "B", "Running", 2), Svc("alpha", "A", "Running", 3))));

    [Fact]
    public void A_heading_sorts_and_the_pid_sorts_as_a_number() => T(r =>
    {
        Tab(r).SortBy("status");
        var states = Tab(r).Rows.Select(i => i.Row!.Status!).ToArray();
        Assert.True(states.SequenceEqual(states.Order(StringComparer.Ordinal)) || states.SequenceEqual(states.OrderDescending(StringComparer.Ordinal)), string.Join(" ", states));
        Tab(r).SortBy("pid");
        var pids = Tab(r).Rows.Select(i => i.Row!.Pid).OfType<int>().ToArray();
        Assert.True(pids.SequenceEqual(pids.Order()) || pids.SequenceEqual(pids.OrderDescending()), string.Join(" ", pids));
        return Task.CompletedTask;
    });

    [Fact]
    public void The_keys_walk_the_list_and_letters_go_to_a_name() => T(async r =>
    {
        var t = Tab(r);
        t.Press(TableKey.Home, 5);
        Assert.Equal("vAudioHub", t.Selected!.Key);
        t.Press(TableKey.Down, 5);
        Assert.Equal("vClock", t.Selected!.Key);
        t.Press(TableKey.End, 5);
        Assert.Equal("vWuSync", t.Selected!.Key);
        t.Press(TableKey.Home, 5);
        t.Letter('w', 5000); t.Letter('u', 5100);
        Assert.Equal("vWuSync", t.Selected!.Key);
        Assert.Equal(TableAsk.Menu, t.Press(TableKey.Menu, 5));
        // Enter and a double click do nothing here, as in Windows
        var before = r.Calls.Count;
        await r.Shell.EnterAsync();
        Assert.Equal(before, r.Calls.Count);
        Assert.Empty(r.Opened);
        Assert.Equal("services", r.Shell.PageId);
    });

    [Fact]
    public void Search_finds_by_name_description_and_pid() => T(r =>
    {
        r.Shell.SetSearch("1012");
        Assert.Equal(new[] { "AudioHub", "Clock", "Dial" }, Names(r));
        r.Shell.SetSearch("wusy");
        Assert.Equal(new[] { "WuSync" }, Names(r));
        r.Shell.SetSearch("print queue");
        Assert.Equal(new[] { "Printer" }, Names(r));
        r.Shell.SetSearch("zzzz");
        Assert.Equal(StateKind.NoResults, r.Shell.State.Kind);
        Assert.Contains("zzzz", r.Shell.State.Text);
        r.Shell.SetSearch("");
        Assert.Equal(7, Names(r).Length);
        return Task.CompletedTask;
    });

    [Fact]
    public void It_is_read_every_three_seconds_and_afresh_on_arrival() => T(async r =>
    {
        Assert.True(r.Calls.First(c => c.Is(Verb)).Flag("fresh"));
        int was = r.Count(Verb);
        for (var i = 0; i < 6; i++) await r.Pass(1000);
        Assert.InRange(r.Count(Verb) - was, 1, 3);
        Assert.False(r.Calls.Last(c => c.Is(Verb)).Flag("fresh"));
        r.Shell.Go("details");
        await r.Settle();
        was = r.Count(Verb);
        for (var i = 0; i < 6; i++) await r.Pass(1000);
        Assert.Equal(was, r.Count(Verb));                                     // not on screen: not read
        r.Shell.Go("services");
        await r.Settle();
        Assert.True(r.Calls.Last(c => c.Is(Verb)).Flag("fresh"));
    });

    [Fact]
    public void A_change_in_Windows_shows_on_the_same_row() => T(async r =>
    {
        var row = Row(r, "WuSync");
        Choose(r, "WuSync");
        r.Answer(Verb, List(Few.Skip(1).Append(Svc("WuSync", "Contoso Update", "Running", 3300, group: "netsvcs")).ToArray()));
        await r.Pass(3400);                                                   // 3 s, at the beat that runs from the early second sample
        Assert.Same(row, Row(r, "WuSync"));
        Assert.Equal(("Running", "3300"), (Cell(r, "WuSync", "status").Text, Cell(r, "WuSync", "pid").Text));
        Assert.Equal("(Start) / Stop / Restart / Open services", Bar(r));
        Assert.Equal("vWuSync", Tab(r).Selected!.Key);
    });

    [Fact]
    public void A_list_that_cannot_be_read_says_why() => T(r =>
    {
        Assert.Equal(StateKind.Failed, r.Shell.State.Kind);
        Assert.Contains("the service manager did not answer", r.Shell.State.Text);
        return Task.CompletedTask;
    }, r => r.Fail(Verb, "the service manager did not answer"));

    [Fact]
    public void A_later_read_that_fails_keeps_the_rows_and_says_so() => T(async r =>
    {
        r.Fail(Verb, "the service manager did not answer");
        for (var i = 0; i < 7; i++) await r.Pass(1000);
        Assert.Equal((StateKind.Ready, 7), (r.Shell.State.Kind, Names(r).Length));
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("the service manager did not answer"));
        r.Answer(Verb, List(Few));
        for (var i = 0; i < 7; i++) await r.Pass(1000);
        Assert.Empty(r.Shell.Notes);
    });

    [Fact]
    public void A_helper_that_does_not_know_the_page_offers_Windows_own() => T(r =>
    {
        Assert.Equal((StateKind.TooOld, TaskShell.WindowsDo), (r.Shell.State.Kind, r.Shell.State.Do));
        return Task.CompletedTask;
    }, r => r.Fail(Verb, "unknown command: " + Verb));

    [Fact]
    public void No_services_at_all_is_said() => T(r =>
    {
        Assert.Equal((StateKind.Empty, "No services were reported."), (r.Shell.State.Kind, r.Shell.State.Text));
        return Task.CompletedTask;
    }, r => r.Answer(Verb, List()));

    // ---------------------------------------------------------------- the bar and the menu

    [Fact]
    public void The_bar_goes_by_the_chosen_service_and_says_why_not() => T(r =>
    {
        Assert.Equal("(Start) / (Stop) / (Restart) / Open services", Bar(r));
        Assert.Contains("choose a service first", Button(r, "start").Off);
        Choose(r, "WuSync");
        Assert.Equal("Start / (Stop) / (Restart) / Open services", Bar(r));
        Assert.Contains("it is not running", Button(r, "stop").Off);
        Choose(r, "AudioHub");
        Assert.Equal("(Start) / Stop / Restart / Open services", Bar(r));
        Assert.Contains("it is already running", Button(r, "start").Off);
        Choose(r, "Kernel");
        Assert.Equal("(Start) / (Stop) / (Restart) / Open services", Bar(r));
        Assert.Contains("Windows does not let this service be stopped", Button(r, "stop").Off);
        Choose(r, "Moving");
        Assert.Equal("(Start) / (Stop) / (Restart) / Open services", Bar(r));
        Assert.Contains("it is stopping", Button(r, "stop").Off);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_paused_service_can_be_stopped_or_restarted() => T(r =>
    {
        Choose(r, "Waits");
        Assert.Equal("(Start) / Stop / Restart / Open services", Bar(r));
        return Task.CompletedTask;
    }, r => r.Answer(Verb, List(Paused)));

    [Fact]
    public void The_menu_has_Windows_order_and_goes_by_its_row() => T(r =>
    {
        r.Shell.ShowRowMenu("vAudioHub");
        Assert.Equal("(Start) / Stop / Restart / - / Open Services / Search online / Go to details", r.Shell.Menu!.Model.Items.Words());
        Assert.Equal("vAudioHub", Tab(r).Selected!.Key);
        r.Shell.CloseMenu();
        r.Shell.ShowRowMenu("vWuSync");
        Assert.Equal("Start / (Stop) / (Restart) / - / Open Services / Search online / (Go to details)", r.Shell.Menu!.Model.Items.Words());
        Assert.Equal("Not running, so it has no process", r.Shell.Menu.Model.Items[^1].Off);
        return Task.CompletedTask;
    });

    [Fact]
    public void Open_services_search_and_go_to_details() => T(async r =>
    {
        await Pick(r, "open");                                               // from the bar, with nothing chosen
        await Pick(r, "open", "AudioHub");
        await Pick(r, "search", "AudioHub");
        Assert.Equal(new[] { Outside.Run, Outside.Run, Outside.Url }, r.Opened.Select(o => o.What));
        Assert.EndsWith("services.msc", r.Opened[0].Arg);
        Assert.EndsWith("q=AudioHub", r.Opened[2].Arg);
        r.OpenWhy = "it is blocked";
        await Pick(r, "open");
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("Services did not open") && n.Text.Contains("it is blocked"));
        Assert.Equal(0, r.Count(Do));
        await Pick(r, "details", "AudioHub");
        Assert.Equal("details", r.Shell.PageId);
        Assert.Equal(new PageArg(1012, "7084"), ((ListPage)r.Shell.Page!).Arg);
    }, r => r.Answer("taskmgr.snapshot", ShellRig.Snap(1000, ShellRig.Proc(1012, "host.exe"))));

    // ---------------------------------------------------------------- start, stop, restart

    [Theory]
    [InlineData("start", "WuSync", "Starting...", "Started")]
    [InlineData("stop", "AudioHub", "Stopping...", "Stopped")]
    [InlineData("restart", "AudioHub", "Restarting...", "Restarted")]
    public void It_is_found_out_first_then_done_and_the_row_says_so(string op, string name, string busy, string done) => T(async r =>
    {
        var wait = new TaskCompletionSource<PlatformReply>();
        var dry = r.Own[Do];
        r.Own[Do] = a => a["dryRun"] is not null ? dry(a) : new(wait.Task);
        Choose(r, name);
        var going = Pick(r, op);
        await r.Settle();
        Assert.Equal(busy, Said(r, name));
        Assert.All(new[] { "start", "stop", "restart" }, b => Assert.Contains("Mantle is still waiting", Button(r, b).Off));
        int reads = r.Count(Verb);
        wait.SetResult(ShellRig.Ok("""{"ok":true}"""));
        await going;
        Assert.Equal((done, NoteLook.Good), (Said(r, name), Row(r, name).Note!.Look));
        Assert.Equal(2, Ops(r).Length);
        Assert.All(Ops(r), c => Assert.Equal((name, op), ((string?)c.Args["name"], (string?)c.Args["op"])));
        Assert.Equal(new[] { true, false }, Ops(r).Select(c => c.Flag("dryRun")));
        Assert.All(Ops(r), c => Assert.Null(c.Args["confirmed"]));
        Assert.Null(r.Shell.Asks.Now);
        await r.Pass(1600);
        Assert.True(r.Count(Verb) > reads);                                   // read again a moment later
        await r.Pass(15000);
        Assert.Equal("", Said(r, name));
        Assert.Empty(r.Shell.Notes);
    });

    [Fact]
    public void The_menu_does_the_same_as_the_bar() => T(async r =>
    {
        await Pick(r, "restart", "AudioHub");
        Assert.Equal(new[] { "restart", "restart" }, Ops(r).Select(c => (string?)c.Args["op"]));
        Assert.Equal("Restarted", Said(r, "AudioHub"));
        var a = await Pick(r, "start", "AudioHub");                           // refused by its state: nothing is sent
        Assert.False(a.Ok);
        Assert.Equal(2, Ops(r).Length);
    });

    [Theory, InlineData("start", "WuSync", "started"), InlineData("stop", "AudioHub", "stopped"), InlineData("restart", "AudioHub", "restarted")]
    public void A_test_Mantle_only_finds_out(string op, string name, string past) => T(async r =>
    {
        await Pick(r, op, name);
        Assert.True(Assert.Single(Ops(r)).Flag("dryRun"));
        Assert.Equal($"Test Mantle: {name} was not {past} (Windows would allow it).", Said(r, name));
        await r.Pass(15100);
        Assert.Equal("", Said(r, name));
    }, test: true);

    static void Asks(ShellRig r) => r.Own[Do] = a => new(ShellRig.Ok(a["confirmed"] is null
        ? """{"ok":false,"needsConfirm":true,"title":"Do you want to stop AudioHub?","text":"Two others need it.","check":"Stop it with everything that needs it","button":"Stop"}"""
        : """{"ok":true}"""));

    [Fact]
    public void Its_question_has_its_own_words_and_Cancel_does_nothing() => T(async r =>
    {
        var going = Pick(r, "stop", "AudioHub");
        await r.Settle();
        var q = r.Shell.Asks.Now!;
        Assert.Equal(("Do you want to stop AudioHub?", "Two others need it.", "Stop", true), (q.Title, q.Text, q.Question.Ok, q.Question.Danger));
        Assert.True(q.Buttons[0].Off);                                       // the box first
        Assert.Equal("", Said(r, "AudioHub"));                               // nothing is being done yet
        q.Cancel();
        await going;
        Assert.Single(Ops(r));
        Assert.Equal("", Said(r, "AudioHub"));
        Assert.Empty(r.Shell.Notes);
    }, Asks);

    [Fact]
    public void A_yes_is_sent_once() => T(async r =>
    {
        var going = Pick(r, "stop", "AudioHub");
        await r.Settle();
        r.Shell.Asks.Now!.Tick(true);
        await r.Shell.Asks.Now.PressAsync("ok");
        await going;
        Assert.Equal(new[] { false, true }, Ops(r).Select(c => c.Flag("confirmed")));
        Assert.False(Ops(r)[1].Flag("dryRun"));
        Assert.Equal("Stopped", Said(r, "AudioHub"));
    }, Asks);

    [Fact]
    public void A_yes_in_a_test_Mantle_is_still_a_dry_run() => T(async r =>
    {
        var going = Pick(r, "stop", "AudioHub");
        await r.Settle();
        r.Shell.Asks.Now!.Tick(true);
        await r.Shell.Asks.Now.PressAsync("ok");
        await going;
        Assert.All(Ops(r), c => Assert.True(c.Flag("dryRun")));
        Assert.StartsWith("Test Mantle: AudioHub was not stopped", Said(r, "AudioHub"));
    }, Asks, test: true);

    static void Refuses(ShellRig r) => r.Answer(Do, """{"ok":false,"needsAdmin":true,"reason":"Windows needs administrator rights to stop this service"}""");

    [Fact]
    public void Without_the_administrator_helper_the_row_offers_to_set_it_up() => T(async r =>
    {
        await Pick(r, "stop", "AudioHub");
        Assert.Single(Ops(r));                                               // only the dry run
        var n = Row(r, "AudioHub").Note!;
        Assert.StartsWith("Not stopped: Windows needs administrator rights to stop this service.", n.Text);
        Assert.Equal((NoteLook.Bad, TaskShell.SetUpDo, "Set up administrator access"), (n.Look, n.Do, n.DoLabel));
        Assert.Empty(r.Shell.Notes);                                         // said once, on the row
        await r.Pass(60000);
        Assert.StartsWith("Not stopped", Said(r, "AudioHub"));               // a failure stays
    }, Refuses, setUp: SetUp);

    [Fact]
    public void Where_it_cannot_be_set_up_there_is_no_button() => T(async r =>
    {
        await Pick(r, "stop", "AudioHub");
        Assert.StartsWith("Not stopped", Said(r, "AudioHub"));
        Assert.Null(Row(r, "AudioHub").Note!.Do);
    }, Refuses);

    [Fact]
    public void With_the_helper_it_goes_through_it() => T(async r =>
    {
        await Pick(r, "stop", "AudioHub");
        Assert.Equal(new[] { (true, false), (true, true), (false, false), (false, true) }, Ops(r).Select(c => (c.Flag("dryRun"), c.Admin)));
        Assert.Equal("Stopped", Said(r, "AudioHub"));
    }, r => { Refuses(r); r.AnswerAdmin(Do, """{"ok":true}"""); }, admin: true, setUp: SetUp);

    [Fact]
    public void A_service_Windows_keeps_from_the_helper_too_has_no_set_up_button() => T(async r =>
    {
        await Pick(r, "stop", "AudioHub");
        Assert.StartsWith("Not stopped: ", Said(r, "AudioHub"));
        Assert.Contains(TaskCalls.Protected, Said(r, "AudioHub"));
        Assert.Null(Row(r, "AudioHub").Note!.Do);
        Assert.All(Ops(r), c => Assert.True(c.Flag("dryRun")));
    }, r => { Refuses(r); r.AnswerAdmin(Do, """{"ok":false,"needsAdmin":true,"reason":"Access denied"}"""); }, admin: true, setUp: SetUp);

    [Fact]
    public void A_failure_has_its_reason_and_stays_until_the_next_try() => T(async r =>
    {
        r.Own[Do] = a => new(ShellRig.Ok(a["dryRun"] is null ? """{"ok":false,"reason":"The service did not respond in time"}""" : """{"ok":true,"dryRun":true}"""));
        await Pick(r, "start", "WuSync");
        Assert.Equal(("Not started: The service did not respond in time", NoteLook.Bad), (Said(r, "WuSync"), Row(r, "WuSync").Note!.Look));
        Assert.Null(Row(r, "WuSync").Note!.Do);
        await r.Pass(30000);
        Assert.StartsWith("Not started", Said(r, "WuSync"));
        r.Answer(Do, """{"ok":true}""");
        await Pick(r, "start", "WuSync");
        Assert.Equal("Started", Said(r, "WuSync"));
    });

    [Theory, InlineData("stop", "Not stopped"), InlineData("restart", "Not restarted")]
    public void A_stop_or_restart_that_fails_says_which(string op, string head) => T(async r =>
    {
        r.Own[Do] = a => new(ShellRig.Ok(a["dryRun"] is null ? """{"ok":false,"reason":"The service did not respond in time"}""" : """{"ok":true,"dryRun":true}"""));
        await Pick(r, op, "AudioHub");
        Assert.Equal((head + ": The service did not respond in time", NoteLook.Bad), (Said(r, "AudioHub"), Row(r, "AudioHub").Note!.Look));
    });

    [Fact]
    public void A_service_that_went_meanwhile_is_said_on_the_page() => T(async r =>
    {
        r.Own[Do] = a =>
        {
            r.Answer(Verb, List(Few.Skip(1).ToArray()));
            Tab(r).Update(Tab(r).Rows.Select(i => i.Row!).Where(x => x.Name != "WuSync").ToArray());
            return new(ShellRig.Ok("""{"ok":false,"reason":"It is no longer installed"}"""));
        };
        await Pick(r, "start", "WuSync");
        Assert.Contains(r.Shell.Notes, n => n.Text == "Not started: It is no longer installed");
    });

    // ---------------------------------------------------------------- how the last one ended

    static string Last(ShellRig r, string op, bool ok, double ago, string? reason = null, bool admin = false) =>
        List(Few.Skip(1).Append(Svc("WuSync", "Contoso Update", "Stopped", more:
            $$""","lastOp":{"op":"{{op}}","ok":{{(ok ? "true" : "false")}},"reason":{{(reason is null ? "null" : $"\"{reason}\"")}},"needsAdmin":{{(admin ? "true" : "false")}},"at":{{r.Time.GetUtcNow().ToUnixTimeMilliseconds() - ago}}}""")).ToArray());

    [Fact]
    public void An_end_that_Windows_reports_later_is_on_the_row()
    {
        T(r =>
        {
            Assert.Equal(("Not started: It stopped again at once", NoteLook.Bad), (Said(r, "WuSync"), Row(r, "WuSync").Note!.Look));
            return Task.CompletedTask;
        }, r => r.Answer(Verb, Last(r, "start", false, 600000, "It stopped again at once")));
        T(async r =>
        {
            Assert.Equal(("Restarted", NoteLook.Good), (Said(r, "WuSync"), Row(r, "WuSync").Note!.Look));
            await r.Pass(14000);
            Assert.Equal("", Said(r, "WuSync"));
        }, r => r.Answer(Verb, Last(r, "restart", true, 2000)));
        T(r => { Assert.Equal("", Said(r, "WuSync")); return Task.CompletedTask; }, r => r.Answer(Verb, Last(r, "restart", true, 60000)));
        T(r => { Assert.Equal("setup", Row(r, "WuSync").Note!.Do); return Task.CompletedTask; }, r => r.Answer(Verb, Last(r, "start", false, 60000, Refusal, true)), setUp: SetUp);
    }

    // ---------------------------------------------------------------- arriving with names

    [Fact]
    public void Arriving_with_names_marks_them_and_chooses_the_first() => T(async r =>
    {
        Assert.Equal("vAudioHub", Tab(r).Selected!.Key);
        Assert.Equal(1, Tab(r).Sought);                                       // brought on screen, once
        Assert.Equal(new[] { "AudioHub", "Dial" }, Names(r).Where(n => Cell(r, n, "name").Mark is not null));
        Assert.Equal("Runs in the process you came from", Cell(r, "Dial", "name").Mark!.Tip);
        await r.Pass(3100);                                                   // a tick keeps them
        Assert.NotNull(Cell(r, "Dial", "name").Mark);
        Choose(r, "Clock");
        Assert.All(Names(r), n => Assert.Null(Cell(r, n, "name").Mark));
        await r.Pass(3100);
        Assert.Equal("vClock", Tab(r).Selected!.Key);
    }, arg: new PageArg(1012, null, "Dial, audiohub"));

    [Fact]
    public void A_search_that_would_hide_it_is_cleared() => T(async r =>
    {
        r.Shell.Go("details");
        r.Shell.SetSearch("fabrikam");
        r.Shell.Go("services", new PageArg(1012, null, "AudioHub"));
        await r.Settle();
        Assert.Equal("", r.Shell.Search);
        Assert.Equal("vAudioHub", Tab(r).Selected!.Key);
    });

    [Fact]
    public void A_service_that_is_not_there_is_said_after_a_few_reads() => T(async r =>
    {
        Assert.Empty(r.Shell.Notes);
        await r.Pass(3100); await r.Pass(3100); await r.Pass(3100);
        Assert.Contains(r.Shell.Notes, n => n.Text == "Gone is not in the list of services.");
        r.Shell.Go("details");
        Assert.Empty(r.Shell.Notes);
    }, arg: new PageArg(1012, null, "Gone"));

    [Fact]
    public void Settings_offers_both_pages_as_the_start_page_and_opens_there() => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time);
        r.Saved["tm"] = new JsonObject { ["startPage"] = "services" };
        r.Start(false, false, null, ("processes", () => new ListPage("Processes", 10)), ("startup", () => new StartupPage()), ("services", () => new ServicesPage()), ("settings", () => new SettingsPage()));
        r.Shell.View(true, true);
        r.Shell.Open();
        Assert.Equal("services", r.Shell.PageId);
        r.Shell.Go("settings");
        await r.Settle();
        var row = ((SettingsPage)r.Shell.Page!).Cards.SelectMany(c => c.Rows).Single(x => x.Key == "startPage");
        Assert.Equal(new[] { "processes", "startup", "services" }, row.Choices.Select(c => c.Id));
        Assert.Equal("Services", row.Words);
        r.Shell.Close();
    });

    [Fact]
    public void Both_pages_are_in_this_Mantle() =>
        Assert.Superset(new HashSet<string> { "services", "startup" }, Mantle.Generated.TaskPageCatalog.All.Select(p => p.Id).ToHashSet());

    [Fact]
    public void The_helper_program_asks_before_it_stops_a_service_Windows_needs()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "sidecar", "TaskMgrSvc.cs"))) dir = dir.Parent;
        var source = System.IO.File.ReadAllText(System.IO.Path.Combine(dir!.FullName, "sidecar", "TaskMgrSvc.cs"));
        var from = source.IndexOf("HashSet<string> Critical =", StringComparison.Ordinal);
        var list = source[from..source.IndexOf("};", from, StringComparison.Ordinal)];
        foreach (var name in new[] { "RpcSs", "DcomLaunch", "EventLog", "Dhcp", "Dnscache", "AudioSrv", "WinDefend", "BFE" }) Assert.Contains($"\"{name}\"", list);
        var asks = source.IndexOf("Critical.Contains(name) && !Json.GetBool(req, \"confirmed\", false)", StringComparison.Ordinal);
        Assert.True(asks > 0 && asks < source.IndexOf("HostPassiveRefusal()", asks, StringComparison.Ordinal));     // the question comes before anything else
    }
}
