using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// The Users page with made-up people. Every answer is made up too: no session and no process is ever touched.
public sealed class UsersPageTests
{
    private const string Alex = "u1", Morgan = "u2", Notes = "u1>p10|70", Draw = "u1>p11|77", Host = "u1>p12|84", Paint = "u2>p20|140";
    private const string Done = """{"ok":true}""", Dry = """{"ok":true,"dryRun":true,"reason":"dry run: would do it"}""";

    private static string Proc(int session, int pid, string file, long mb, long cpu = 0, long io = 0, string? desc = null) =>
        ShellRig.Proc(pid, file, mb, cpu: cpu, io: io, desc: desc).Replace("\"session\":1", $"\"session\":{session}");

    private static string[] Procs(long cpu = 0, long io = 0) => new[]
    {
        Proc(0, 4, "System", 1), Proc(1, 10, "notes.exe", 100, cpu, io, "Contoso Notes"), Proc(1, 11, "draw.exe", 655, desc: "Fabrikam Draw"),
        Proc(1, 12, "svchost.exe", 30, desc: "Host Process"), Proc(2, 20, "paint.exe", 40, desc: "Northwind Paint"),
    };

    private const string Person1 = """{"session":1,"user":"alex","domain":"PC","fullName":"Alex Made-Up","status":null,"state":"active","logon":"111","self":true}""";
    private const string Person2 = """{"session":2,"user":"morgan","domain":"PC","fullName":null,"status":"Disconnected","state":"disconnected","logon":"222","self":false}""";
    private const string Person3 = """{"session":3,"user":"kim","domain":"PC","fullName":"Kim Made-Up","status":null,"state":"active","logon":"333","self":false,"why":{}}""";
    private static string People(params string[] rows) => $$"""{"rows":[{{string.Join(",", rows)}}],"ms":2}""";

    private static ShellRig Make(ManualTime time)
    {
        var r = new ShellRig(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, Procs()));
        r.Answer("taskmgr.perf", """{"totals":{"disk":3.2,"net":1}}""");
        r.Answer("taskmgr.gpu", """{"totals":{"gpu":12},"byPid":{"10":{"pct":4,"engine":"GPU 0 - 3D"},"11":{"pct":9,"engine":"GPU 0 - Video Decode"}}}""");
        r.Answer("taskmgr.users", People(Person1, Person2, Person3));
        return r;
    }

    private static async Task<ShellRig> Open(ShellRig r, bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null)
    {
        r.Start(test, admin, setUp, ("users", () => new UsersPage()), ("details", () => new ListPage("Details", 60)));
        r.Shell.Open("users");
        r.Shell.View(true, true);
        await r.Settle();
        return r;
    }
    private static Task<ShellRig> Open(ManualTime time) => Open(Make(time));

    private static Table<UserRow> T(ShellRig r) => (Table<UserRow>)r.Shell.Page!.Table!;
    private static string Keys(ShellRig r) => string.Join(" ", T(r).Items.Select(i => i.Key));
    private static TableItem<UserRow> Row(ShellRig r, string key) => T(r)[key] ?? throw new InvalidOperationException($"no row {key}: {Keys(r)}");
    private static Cell C(ShellRig r, string key, string column) => Row(r, key).Cells[T(r).Heads.ToList().FindIndex(h => h.Id == column)];
    private static string Said(ShellRig r, string key) => Row(r, key).Note?.Text ?? "";
    private static Task<OpAnswer> Do(ShellRig r, string id, string? key = null) => r.Shell.PickAsync(id, key is null ? null : Row(r, key)).AsTask();
    private static async Task Second(ShellRig r, long cpu = 0, long io = 0, long idle = 30_000_000)
    {
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, idle, Procs(cpu, io)));
        await r.Pass(1100);
    }
    /// Answers the dry run and the real thing, or whatever a test puts in its place.
    private static void Asks(ShellRig r, string title, string text, string button, string? then = null) => r.Own["taskmgr.userop"] = a => new(ShellRig.Ok(
        a["confirmed"] is null ? $$"""{"ok":false,"needsConfirm":true,"title":"{{title}}","text":"{{text}}","button":"{{button}}"}""" : then ?? (a["dryRun"] is null ? Done : Dry)));

    // ------------------------------------------------------------------ the rows

    [Fact]
    public void One_row_for_each_person_with_their_processes_under_them() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.Equal("u1 u3 u2", Keys(r));      // by name
        Assert.Equal(("alex (3)", "kim (0)", "morgan (1)"), (C(r, Alex, "name").Text, C(r, "u3", "name").Text, C(r, Morgan, "name").Text));
        Assert.NotNull(C(r, Alex, "name").Mark);
        Assert.Equal(("", "Disconnected"), (C(r, Alex, "status").Text, C(r, Morgan, "status").Text));
        Assert.Equal((true, false), (Row(r, Alex).CanOpen, Row(r, "u3").CanOpen));

        await Do(r, "toggle", Alex);
        // the most memory first, whichever way the names go
        Assert.Equal($"u1 {Draw} {Notes} {Host} u3 u2", Keys(r));
        Assert.Equal((@"C:\Apps\draw.exe", null), (Row(r, Draw).Icon, Row(r, Alex).Icon));
        T(r).SortBy("name");
        Assert.Equal($"u2 u3 u1 {Draw} {Notes} {Host}", Keys(r));
        T(r).SortBy("mem");
        T(r).SortBy("mem");
        Assert.StartsWith("u", Keys(r));

        // it stays open over the next reads, and it is the same line
        var line = Row(r, Notes);
        await Second(r);
        Assert.Same(line, Row(r, Notes));
        await Do(r, "toggle", Alex);
        Assert.DoesNotContain(">", Keys(r));
    });

    [Fact]
    public void Windows_columns_and_the_rest_from_the_headings_menu() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.Equal("User,Status,CPU,Memory,Disk,Network", string.Join(",", T(r).Heads.Select(h => h.Title)));
        var menu = T(r).HeadMenu().Words();
        foreach (var c in new[] { "ID", "Session", "Client name", "GPU", "GPU engine" }) Assert.Contains(c, menu);
        foreach (var c in new[] { "session", "sessionName", "client", "gpu", "gpuEngine" }) T(r).SetShown(c, true);
        await r.Pass(1100);
        await Do(r, "toggle", Alex);
        Assert.Equal(("1", ""), (C(r, Alex, "session").Text, C(r, Notes, "session").Text.Trim('—')));
        Assert.True(C(r, Alex, "sessionName") is { Missing: true, Tip: "Mantle does not read the session name yet" });
        Assert.True(C(r, Alex, "client") is { Missing: true, Tip: "Mantle does not read the client name yet (it is blank for a session on this PC)" });
        Assert.Equal(("13%", "4.0%", "GPU 0 - Video Decode", "GPU 0 - 3D"),
            (C(r, Alex, "gpu").Text, C(r, Notes, "gpu").Text, C(r, Alex, "gpuEngine").Text, C(r, Notes, "gpuEngine").Text));
        Assert.Equal("12%", T(r).Heads.Single(h => h.Id == "gpu").Total!.Text);
    });

    [Fact]
    public void Sums_totals_and_heat() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await Do(r, "toggle", Alex);
        // four processors for a second: 10,000,000 of 40,000,000
        await Second(r, cpu: 10_000_000, io: 2 * 1048576);
        Assert.Equal(("25%", "25%"), (C(r, Alex, "cpu").Text, C(r, Notes, "cpu").Text));
        Assert.Equal((Fmt.Mb(785d * 1048576), Fmt.Mb(655d * 1048576)), (C(r, Alex, "mem").Text, C(r, Draw, "mem").Text));
        Assert.Equal("2.0 MB/s", C(r, Alex, "disk").Text);
        Total? Of(string id) => T(r).Heads.Single(h => h.Id == id).Total;
        Assert.Equal(("66%", "3%", "1%"), (Of("mem")!.Text, Of("disk")!.Text, Of("net")!.Text));
        Assert.EndsWith("%", Of("cpu")!.Text);
        // a person and a process are coloured by different sums
        Assert.True(C(r, Alex, "cpu").Heat > 0 && C(r, Draw, "mem").Heat > C(r, Alex, "mem").Heat);

        r.Answer("taskmgr.snapshot", ProcRig.Snap(3000, 60_000_000, Procs()).Replace("11338713661", "15000000000"));
        r.Answer("taskmgr.perf", """{"totals":{"disk":null,"net":null},"why":{"disk":"the disk counters did not open"}}""");
        await r.Pass(1100);
        Assert.True(Of("mem")!.High);
        Assert.Equal("\u2014", Of("disk")!.Text);                              // a dash, not a blank heading
        Assert.StartsWith("Disk: ", Of("disk")!.Tip);
    });

    [Fact]
    public void A_program_that_just_started_has_no_CPU_or_disk_use_yet_and_not_0() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await Do(r, "toggle", Alex);
        var fresh = new[] { Proc(1, 90, "new.exe", 5, 9_000_000, 9_000_000), Proc(3, 91, "first.exe", 5, 9_000_000, 9_000_000) };
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs(10_000_000, 1048576).Concat(fresh).ToArray()));
        await r.Pass(1100);
        const string New = "u1>p90|630";
        Assert.True(C(r, New, "cpu") is { Text: "\u2014", Missing: true, Tip.Length: > 0 });
        Assert.True(C(r, New, "disk") is { Text: "\u2014", Missing: true, Tip.Length: > 0 });
        // the person's own sums are of what is known; with nothing known there is no sum
        Assert.Equal(("25%", "1.0 MB/s"), (C(r, Alex, "cpu").Text, C(r, Alex, "disk").Text));
        Assert.Equal(("\u2014", "\u2014"), (C(r, "u3", "cpu").Text, C(r, "u3", "disk").Text));
    });

    [Fact]
    public void What_is_not_known_is_a_dash_with_its_reason() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await Do(r, "toggle", Alex);
        Assert.True(C(r, Alex, "disk") is { Missing: true, Tip: "Not measured yet (the first sample has no rate)" });
        Assert.True(C(r, Alex, "net") is { Missing: true, Tip: "Network use per user needs administrator access to measure (Windows counts it per process only for administrators)" });
        Assert.True(C(r, Notes, "net") is { Missing: true, Tip: "Network use per process needs administrator access to measure (Windows counts it per process only for administrators)" });
    });

    [Fact]
    public void The_full_account_name_when_it_is_asked_for() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.Equal("alex", C(r, Alex, "name").Tip);
        await r.Shell.SetAsync("fullAccountName", JsonValue.Create(true));
        Assert.Equal(("Alex Made-Up (3)", "Alex Made-Up (alex)"), (C(r, Alex, "name").Text, C(r, Alex, "name").Tip));
        Assert.Equal(("morgan (1)", "morgan: Windows did not report a full name for this account"), (C(r, Morgan, "name").Text, C(r, Morgan, "name").Tip));
    });

    [Fact]
    public void The_switch_in_Settings_changes_the_names_at_once_both_ways() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time).Start(false, false, null, ("users", () => new UsersPage()), ("settings", () => new SettingsPage()));
        r.Shell.Open("users");
        r.Shell.View(true, true);
        await r.Settle();
        var plain = (C(r, Alex, "name").Text, C(r, Alex, "name").Tip);
        async Task Set(string value)
        {
            r.Shell.Go("settings");
            Assert.True((await r.Shell.PickAsync(SettingsPage.Set("fullAccountName", value))).Ok);
            r.Shell.Go("users");                                   // no sample is waited for: the names are there at once
        }
        await Set("true");
        Assert.Equal(("Alex Made-Up (3)", "Alex Made-Up (alex)"), (C(r, Alex, "name").Text, C(r, Alex, "name").Tip));
        await Set("false");
        Assert.Equal(plain, (C(r, Alex, "name").Text, C(r, Alex, "name").Tip));
        Assert.Equal("alex", plain.Tip);
    });

    [Fact]
    public void Search_finds_a_person_or_a_process_of_theirs() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        async Task<string> Find(string q) { r.Shell.SetSearch(q); await r.Pass(1); return Keys(r); }
        Assert.Equal("u2", await Find("MORGAN"));
        Assert.Equal("u1", await Find("alex"));
        Assert.Equal("u3", await Find("kim made"));     // the full name, shown or not
        Assert.Equal($"u2 {Paint}", await Find("paint"));
        Assert.Equal($"u1 {Draw}", await Find("draw"));
        // closed by hand, it stays closed
        await Do(r, "toggle", Alex);
        await r.Pass(1100);
        Assert.Equal("u1", Keys(r));
        await Find("nobody at all");
        Assert.Equal((StateKind.NoResults, "Clear search"), (r.Shell.State.Kind, r.Shell.State.DoLabel));
        // what a search opened, it closes again
        await Find("paint");
        Assert.Equal("u1 u3 u2", await Find(""));
    });

    [Fact]
    public void What_the_page_says_with_nobody_in_it() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        var late = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.users"] = _ => new(late.Task);
        await Open(r);
        Assert.Equal(StateKind.Reading, r.Shell.State.Kind);
        late.SetResult(ShellRig.Ok(People()));
        await r.Settle();
        Assert.Equal("No signed-in users were reported.", r.Shell.State.Text);

        r.Fail("taskmgr.users", "Made-up failure");
        await r.Shell.RefreshAsync(); await r.Settle();
        Assert.StartsWith("Mantle could not read the signed-in users", r.Shell.State.Text);
        Assert.Contains("Made-up failure", r.Shell.State.Text);
        r.Answer("taskmgr.users", People(Person1));
        await r.Shell.RefreshAsync(); await r.Settle();
        Assert.Equal((StateKind.Ready, "u1"), (r.Shell.State.Kind, Keys(r)));
    });

    // ------------------------------------------------------------------ the menus and the bar

    [Fact]
    public void The_menus_and_the_bar() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        IReadOnlyList<MenuItem> Menu(string key) => r.Shell.Page!.RowMenu(Row(r, key));
        PageCommand Bar(string id) => r.Shell.Commands.Single(c => c.Do == id);
        Assert.Equal("Expand / - / (Connect) / Disconnect / Sign off / - / Manage user accounts", Menu(Alex).Words());
        Assert.Equal("This is your own session: you are already connected to it", Menu(Alex).Single(i => i.Do == "connect").Off);
        Assert.Equal("Expand / - / Connect / (Disconnect) / Sign off / - / Manage user accounts", Menu(Morgan).Words());
        Assert.Equal("morgan is already disconnected", Menu(Morgan).Single(i => i.Do == "disconnect").Off);
        Assert.Equal("No processes were reported for this user", Menu("u3")[0].Off);
        await Do(r, "toggle", Alex);
        Assert.StartsWith("Collapse / ", Menu(Alex).Words());
        Assert.Equal("End task / - / Go to details / Open file location / Search online / Properties", Menu(Notes).Words());
        Assert.Equal("Delete", Menu(Notes)[0].Keys);

        Assert.Equal("Run new task,Disconnect,Manage user accounts", string.Join(",", r.Shell.Commands.Select(c => c.Label)));
        Assert.Equal("Disconnect (choose a user first)", Bar("disconnect").Off);
        Assert.Equal("Open the Settings page to manage user accounts", Bar("manage").Tip);
        T(r).Select(Notes);
        Assert.Null(Bar("disconnect").Off);
        T(r).Select(Morgan);
        Assert.Equal("morgan is already disconnected", Bar("disconnect").Off);
    });

    [Fact]
    public void A_process_without_a_path_has_no_file_to_show() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, Procs()).Replace("\"path\":\"C:\\\\Apps\\\\notes.exe\"", "\"path\":null"));
        await Open(r);
        await Do(r, "toggle", Alex);
        Assert.Equal("End task / - / Go to details / (Open file location) / Search online / (Properties)", r.Shell.Page!.RowMenu(Row(r, Notes)).Words());
    });

    // ------------------------------------------------------------------ a session

    [Fact]
    public void Signing_out_asks_first_and_sends_nothing_more_on_No() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Asks(r, "Sign out user", "Do you want to sign out alex? Any unsaved data for the user may be lost.", "Sign out user");
        var going = Do(r, "signoff", Alex);
        await r.Settle();
        var ask = r.Shell.Asks.Now!;
        Assert.Equal(("Sign out user", "Do you want to sign out alex? Any unsaved data for the user may be lost.", "Sign out user", "cancel"),
            (ask.Title, ask.Text, ask.Buttons[0].Label, ask.Focus));
        ask.Cancel();
        await going;
        var sent = r.Calls.Single(c => c.Is("taskmgr.userop"));
        Assert.Equal((true, "signoff", 1, "alex", "111"), (sent.Flag("dryRun"), (string?)sent.Args["op"], (int)sent.Args["session"]!, (string?)sent.Args["user"], (string?)sent.Args["logon"]));
        Assert.Equal("", Said(r, Alex));

        var reply = new TaskCompletionSource<PlatformReply>();
        var ask1 = r.Own["taskmgr.userop"];
        r.Own["taskmgr.userop"] = a => a["dryRun"] is null ? new(reply.Task) : ask1(a);
        going = Do(r, "signoff", Alex);
        await r.Settle();
        await r.Shell.Asks.Now!.PressAsync("ok");
        await r.Settle();
        Assert.Equal("Signing out alex...", Said(r, Alex));
        Assert.Equal("The last change to this user is still being made. Try again in a moment.", (await Do(r, "disconnect", Alex)).Reason);
        await r.Pass(20_000);                       // it is still at it
        Assert.Equal("Signing out alex...", Said(r, Alex));
        reply.SetResult(ShellRig.Ok(Done));
        await going;
        Assert.Equal(("alex signed out", NoteLook.Good), (Said(r, Alex), Row(r, Alex).Note!.Look));
        Assert.True(r.Calls.Last(c => c.Is("taskmgr.userop")) is var last && last.Flag("confirmed") && !last.Flag("dryRun"));
        await r.Pass(16_000);
        Assert.Equal("", Said(r, Alex));
    });

    [Fact]
    public void Disconnect_from_the_bar_goes_for_the_user_of_the_chosen_process() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Asks(r, "Disconnect user", "Do you want to disconnect alex?", "Disconnect user");
        await Do(r, "toggle", Alex);
        T(r).Select(Notes);
        var going = Do(r, "disconnect");
        await r.Settle();
        Assert.Equal(("Disconnect user", "Do you want to disconnect alex?"), (r.Shell.Asks.Now!.Title, r.Shell.Asks.Now.Text));
        await r.Shell.Asks.Now.PressAsync("ok");
        await going;
        Assert.Equal("alex disconnected", Said(r, Alex));
        Assert.Equal(2, r.Count("taskmgr.userop"));
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.userop")), c => Assert.Equal(1, (int)c.Args["session"]!));
    });

    [Fact]
    public void The_row_says_that_Windows_is_asked_until_the_question_comes() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var reply = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.userop"] = _ => new(reply.Task);
        var going = Do(r, "disconnect", Alex);
        await r.Settle();
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal(("Asking Windows...", NoteLook.Busy), (Said(r, Alex), Row(r, Alex).Note!.Look));
        reply.SetResult(ShellRig.Ok(Done));
        await r.Settle();
        Assert.Equal(("Disconnect user", ""), (r.Shell.Asks.Now!.Title, Said(r, Alex)));
        r.Shell.Asks.Now.Cancel();
        await going;
        Assert.Equal("", Said(r, Alex));
    });

    [Fact]
    public void Connect_asks_nothing_and_says_why_it_did_not() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Fail("taskmgr.userop", "connecting to morgan's session needs their password");
        await Do(r, "connect", Morgan);
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal(("Not connected to morgan: connecting to morgan's session needs their password", NoteLook.Bad), (Said(r, Morgan), Row(r, Morgan).Note!.Look));
        Assert.True(r.Calls.Single(c => c.Is("taskmgr.userop")).Flag("dryRun"));
        r.Answer("taskmgr.userop", Done);
        await Do(r, "connect", Morgan);
        Assert.Equal("", Said(r, Morgan));
        Assert.False(r.Calls.Last(c => c.Is("taskmgr.userop")).Flag("dryRun"));
    });

    [Fact]
    public void A_test_Mantle_only_ever_sends_dry_runs() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time), test: true);
        Asks(r, "Disconnect user", "Do you want to disconnect alex?", "Disconnect user");
        var going = Do(r, "disconnect", Alex);
        await r.Settle();
        await r.Shell.Asks.Now!.PressAsync("ok");
        await going;
        Assert.NotEqual("", Said(r, Alex));
        r.Answer("taskmgr.userop", Dry);
        await Do(r, "connect", Morgan);
        Assert.NotEqual("", Said(r, Morgan));
        Assert.Equal(3, r.Count("taskmgr.userop"));
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.userop")), c => Assert.True(c.Flag("dryRun")));
        Assert.Equal("Test Mantle: Settings > Accounts > Other users was not opened.", (await Do(r, "manage")).Reason);
        Assert.Empty(r.Opened);
    });

    [Fact]
    public void Windows_own_words_are_the_question_and_a_box_has_to_be_ticked() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Own["taskmgr.userop"] = a => new(ShellRig.Ok(a["confirmed"] is null
            ? """{"ok":false,"needsConfirm":true,"title":"Made-up title","text":"Made-up text","check":"Yes, I mean it","button":"Sign out"}""" : Done));
        var going = Do(r, "signoff", Alex);
        await r.Settle();
        var ask = r.Shell.Asks.Now!;
        Assert.Equal(("Made-up title", "Sign out", true), (ask.Title, ask.Buttons[0].Label, ask.Buttons[0].Off));
        ask.Tick(true);
        await ask.PressAsync("ok");
        await going;
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal(2, r.Count("taskmgr.userop"));
    });

    [Fact]
    public void Without_the_right_it_offers_the_set_up_and_sends_nothing_more() => HostLoop.Run(async (loop, time) =>
    {
        const string no = """{"ok":false,"needsAdmin":true,"reason":"Windows allows this only for an administrator"}""";
        var r = await Open(Make(time), setUp: () => new(OpAnswer.Yes));
        r.Answer("taskmgr.userop", no);
        await Do(r, "signoff", Morgan);
        Assert.StartsWith("morgan was not signed out: ", Said(r, Morgan));
        Assert.Equal("Set up administrator access", Row(r, Morgan).Note!.DoLabel);
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal(1, r.Count("taskmgr.userop"));

        // with it set up, the same question goes to the helper; its refusal has no set-up to offer
        r = await Open(Make(time), admin: true, setUp: () => new(OpAnswer.Yes));
        r.Answer("taskmgr.userop", no);
        r.AnswerAdmin("taskmgr.userop", """{"ok":false,"reason":"that sign-in is closing"}""");
        await Do(r, "signoff", Morgan);
        Assert.Contains("that sign-in is closing", Said(r, Morgan));
        Assert.Null(Row(r, Morgan).Note!.DoLabel);
        Assert.Contains(r.Calls, c => c.Is("taskmgr.userop") && c.Admin);
    });

    [Fact]
    public void Only_a_session_the_page_has_read_is_acted_on() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var old = Row(r, Morgan);
        // the same number, another sign-in
        var gone = old.Row!;
        r.Answer("taskmgr.users", People(Person1, Person2.Replace("222", "999")));
        await r.Shell.RefreshAsync(); await r.Settle();
        Assert.NotEqual(gone.Logon, Row(r, Morgan).Row!.Logon);
        r.Answer("taskmgr.users", People(Person1));
        await r.Shell.RefreshAsync(); await r.Settle();
        Assert.Equal("That user is no longer signed in (or the Users page has not read the sessions yet).", (await r.Shell.Page!.DoAsync("signoff", old)).Reason);
        Assert.Equal(0, r.Count("taskmgr.userop"));
    });

    [Fact]
    public void Manage_user_accounts_opens_Windows_page_or_says_why_not() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await Do(r, "manage");
        Assert.Equal((Outside.Run, "ms-settings:otherusers"), r.Opened.Single());
        r.OpenWhy = "Made-up failure";
        Assert.StartsWith("Manage user accounts did not open: ", (await Do(r, "manage", Alex)).Reason);
    });

    // ------------------------------------------------------------------ a process

    [Fact]
    public void Ending_a_process_of_a_user() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.endpid", """{"ok":true,"pids":[10]}""");
        await Do(r, "toggle", Alex);
        // Delete on a person does nothing
        T(r).Select(Alex);
        await r.Shell.EndTaskAsync();
        Assert.Equal((0, 0), (r.Count("taskmgr.endpid"), r.Count("taskmgr.userop")));

        T(r).Select(Notes);
        await r.Shell.EndTaskAsync();
        Assert.Equal((10, "70"), ((int)r.Calls.Single(c => c.Is("taskmgr.endpid")).Args["pid"]!, (string?)r.Calls.Single(c => c.Is("taskmgr.endpid")).Args["created"]));
        Assert.Null(r.Shell.Asks.Now);
        Assert.Equal("Ending...", Said(r, Notes));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs().Where(p => !p.Contains("notes.exe")).ToArray()));
        await r.Pass(1100);
        Assert.Equal($"u1 {Draw} {Host} u3 u2", Keys(r));

        r.Fail("taskmgr.endpid", "Access is denied");
        await Do(r, "end", Draw);
        Assert.StartsWith("Not ended: ", Said(r, Draw));
        Assert.Equal(NoteLook.Bad, Row(r, Draw).Note!.Look);
    });

    [Fact]
    public void Details_search_file_location_and_properties() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.properties", Done);
        await Do(r, "toggle", Alex);
        await Do(r, "search", Notes);
        await Do(r, "reveal", Notes);
        await Do(r, "properties", Notes);
        Assert.Equal(new[] { (Outside.Url, "https://www.bing.com/search?q=notes.exe"), (Outside.Reveal, @"C:\Apps\notes.exe") }, r.Opened);
        Assert.Equal(@"C:\Apps\notes.exe", (string?)r.Calls.Single(c => c.Is("taskmgr.properties")).Args["path"]);
        r.OpenWhy = "Made-up failure";
        await Do(r, "search", Notes);
        Assert.StartsWith("The search did not open: ", Said(r, Notes));
        await Do(r, "details", Notes);
        Assert.Equal(new PageArg(10, "70"), Assert.IsType<ListPage>(r.Shell.Page).Arg);
    });

    [Fact]
    public void Settings_offers_Users_to_start_on_and_the_full_name() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time).Start(pages: new (string, Func<TaskPage>)[] { ("users", () => new UsersPage()), ("settings", () => new SettingsPage()) });
        r.Shell.Open("settings");
        r.Shell.View(true, true);
        await r.Settle();
        var rows = ((SettingsPage)r.Shell.Page!).Cards.SelectMany(c => c.Rows).ToArray();
        Assert.Contains(rows.Single(x => x.Key == "startPage").Choices, c => c.Id == "users");
        Assert.Contains(rows, x => x.Key == "fullAccountName");
    });
}
