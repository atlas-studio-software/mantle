using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Helper;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.Pages.DetailsRig;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// The Details list: its columns, its numbers, and what it says when something is missing.
public sealed class DetailsPageTests
{
    private const string First = "name,pid,status,user,cpu,mem,arch,desc";

    private static void T(Func<ShellRig, Task> body, Action<ShellRig>? first = null, bool admin = false) => HostLoop.Run(async (_, time) =>
    {
        var r = Make(time);
        first?.Invoke(r);
        await Open(r, admin: admin);
        await body(r);
        r.Shell.Close();
    });
    private static string Shown(ShellRig r) => string.Join(",", r.List().Heads.Select(h => h.Id));

    // ------------------------------------------------------------------ the columns

    [Fact]
    public void It_starts_with_Windows_eight_columns_by_name() => T(r =>
    {
        Assert.Equal(First, Shown(r));
        Assert.Equal(new[] { 200.0, 70, 110, 120, 56, 110, 96, 260 }, r.List().Heads.Select(h => h.Width));
        Assert.Equal(("name", 1), (r.List().Saved.SortBy, r.List().Saved.SortDir));
        Assert.Equal(new[] { "draw.exe", "made-up.exe", "notes.exe", "svchost.exe", "sync.exe", "System" }, r.Names());
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("name", "notes.exe")]
    [InlineData("pid", "10")]
    [InlineData("status", "Running")]
    [InlineData("user", "alex")]
    [InlineData("sessionId", "1")]
    [InlineData("cpuTimeSec", "0:00:01")]
    [InlineData("cycles", "123,456,789")]
    [InlineData("ws", "1,000 K")]
    [InlineData("wsPeak", "2,000 K")]
    [InlineData("mem", "600 K")]
    [InlineData("privateWs", "600 K")]
    [InlineData("sharedWs", "400 K")]
    [InlineData("commit", "700 K")]
    [InlineData("pagedPool", "100 K")]
    [InlineData("npPool", "10 K")]
    [InlineData("pageFaults", "1,500")]
    [InlineData("basePriority", "Normal")]
    [InlineData("handles", "20")]
    [InlineData("threads", "3")]
    [InlineData("userObjects", "5")]
    [InlineData("gdiObjects", "6")]
    [InlineData("ioReads", "7")]
    [InlineData("ioWrites", "8")]
    [InlineData("ioOther", "9")]
    [InlineData("ioReadBytes", "70,000")]
    [InlineData("ioWriteBytes", "80,000")]
    [InlineData("ioOtherBytes", "90,000")]
    [InlineData("path", @"C:\Apps\notes.exe")]
    [InlineData("cmdline", "app.exe --start")]
    [InlineData("osContext", "Windows 10")]
    [InlineData("platform", "64 bit")]
    [InlineData("arch", "x64")]
    [InlineData("elevated", "No")]
    [InlineData("uacVirt", "Disabled")]
    [InlineData("desc", "Contoso Notes")]
    [InlineData("dep", "Enabled")]
    [InlineData("enterprise", "Personal")]
    [InlineData("powerThrottling", "Allowed")]
    [InlineData("shadowStack", "Compatible modules only")]
    public void Every_column_shows_its_number_or_its_words(string column, string want) => T(r =>
    {
        var c = r.At(Pad, column);
        Assert.Equal((want, false), (c.Text, c.Missing));
        return Task.CompletedTask;
    });

    [Fact]
    public void Cpu_is_two_digits_and_the_changes_come_with_the_second_sample() => T(async r =>
    {
        foreach (var c in new[] { "cpu", "wsDelta", "pfDelta" }) Assert.Equal((true, World.NotYet), (r.At(Pad, c).Missing, r.At(Pad, c).Tip));
        r.Answer("taskmgr.details", Read(2000, Line(10, "notes.exe", null, """{"cpuTime100ns":12000000,"ws":1536000,"pageFaults":1515}"""), Line(20, "draw.exe")));
        await r.Next();
        Assert.Equal(("05", "500 K", "15"), (r.At(Pad, "cpu").Text, r.At(Pad, "wsDelta").Text, r.At(Pad, "pfDelta").Text));
        Assert.Equal(("00", "0 K", "0"), (r.At(Draw, "cpu").Text, r.At(Draw, "wsDelta").Text, r.At(Draw, "pfDelta").Text));
    });

    [Fact]
    public void After_another_page_the_last_second_is_not_made_up() => T(async r =>
    {
        r.Shell.Go("services"); await r.Settle();
        r.Answer("taskmgr.details", Read(60000, Line(10, "notes.exe", null, """{"cpuTime100ns":990000000}""")));
        r.Shell.Go("details"); await r.Settle(); await r.Settle();
        Assert.True(r.At(Pad, "cpu").Missing);
    });

    [Theory]   // the row's own words where it has them for that field, else the column's
    [InlineData(Other, "user", "Windows needs an administrator to read this one")]
    [InlineData(Other, "arch", "Windows needs an administrator to read this one")]
    [InlineData(Other, "path", "Windows did not let Mantle see where its file is")]
    [InlineData(Other, "desc", "Its file has no description, or Windows did not let Mantle read it")]
    [InlineData(Sys, "path", "Windows keeps this one to itself")]
    [InlineData(Pad, "jobId", "Mantle does not read job object IDs yet (Windows gives them only to an administrator)")]
    [InlineData(Pad, "packageName", "Not a packaged (Store) app")]
    [InlineData(Other, "uacVirt", "Windows did not let Mantle read this for this process")]
    [InlineData(MadeUp, "cmdline", "Windows did not let Mantle read its command line")]
    [InlineData(MadeUp, "pagedPool", "Windows did not report its pool use")]
    [InlineData(MadeUp, "npPool", "Windows did not report its pool use")]
    [InlineData(MadeUp, "arch", "Windows did not say what it is built for")]
    public void What_was_not_read_is_a_dash_that_says_why(string row, string column, string why) => T(r =>
    {
        var c = r.At(row, column);
        Assert.True(c.Missing);
        Assert.Equal(why, c.Tip);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_program_that_hangs_is_lit_and_the_others_are_not() => T(r =>
    {
        Assert.Equal(("Not responding", true), (r.At(Draw, "status").Text, r.Item(Draw).Lit));
        Assert.Equal(0, r.At(Draw, "status").Heat);   // the whole row, not one cell
        Assert.False(r.Item(Pad).Lit);
        return Task.CompletedTask;
    });

    [Fact]
    public void The_full_account_name_is_a_setting_that_Settings_shows_because_this_page_is_there() => T(async r =>
    {
        Assert.Equal("alex", r.At(Pad, "user").Text);
        r.Shell.Go("settings"); await r.Settle();
        Assert.Contains(((SettingsPage)r.Shell.Page!).Cards.SelectMany(c => c.Rows), x => x.Key == "fullAccountName");
        await r.Shell.PickAsync(SettingsPage.Set("fullAccountName", "true"));
        r.Shell.Go("details"); await r.Settle(); await r.Settle();
        Assert.Equal(@"PC\alex", r.At(Pad, "user").Text);
    });

    // ------------------------------------------------------------------ choosing them

    [Fact]
    public void The_columns_dialog_has_all_of_Windows_columns_and_never_the_name() => T(async r =>
    {
        var going = r.Shell.PickAsync(TableDo.Columns);
        await r.Settle();
        var body = Assert.IsType<ColumnsBody>(r.Shell.Asks.Now!.Question.Body);
        Assert.Equal("Select columns", r.Shell.Asks.Now.Title);
        Assert.Equal(new[]
        {
            "Package name", "PID", "Status", "User name", "Session ID", "Job object ID", "CPU", "CPU time", "Cycle", "Working set (memory)", "Peak working set (memory)",
            "Working set delta (memory)", "Memory (active private working set)", "Memory (private working set)", "Memory (shared working set)", "Commit size", "Paged pool",
            "NP pool", "Page faults", "PF delta", "Base priority", "Handles", "Threads", "User objects", "GDI objects", "I/O reads", "I/O writes", "I/O other", "I/O read bytes",
            "I/O write bytes", "I/O other bytes", "Image path name", "Command line", "Operating system context", "Platform", "Architecture", "Elevated", "UAC virtualization",
            "Description", "Data Execution Prevention", "Enterprise Context", "Power Throttling", "Hardware-enforced Stack Protection",
        }, body.Columns.Select(c => c.Title));
        Assert.Equal(First.Split(',')[1..], body.Columns.Where(c => body.IsOn(c.Id)).Select(c => c.Id));
        body.Set("handles", true);
        body.Set("arch", false);
        await r.Shell.Asks.Now.PressAsync("ok"); await going;
        Assert.Equal("name,pid,status,user,cpu,mem,handles,desc", Shown(r));
        going = r.Shell.PickAsync(TableDo.Columns);
        await r.Settle();
        ((ColumnsBody)r.Shell.Asks.Now!.Question.Body!).Set("handles", false);
        r.Shell.Asks.Now.Cancel(); await going;
        Assert.Equal("name,pid,status,user,cpu,mem,handles,desc", Shown(r));
    });

    [Fact]
    public void The_heading_menu_hides_a_column_and_brings_it_back_and_has_no_line_for_the_name() => T(async r =>
    {
        r.Shell.ShowHeadMenu();
        var items = r.Shell.Menu!.Model.Items;
        Assert.Equal("[x] PID / [x] Status / [x] User name / [x] CPU / [x] Memory (active private working set) / [x] Architecture / [x] Description", items.TakeWhile(i => i.Items.Count == 0).Words());
        Assert.Equal(new[] { "Input and output", "Memory", "Process", "Program" }, items.Where(i => i.Items.Count > 0).Select(i => i.Label).Order());
        Assert.Equal("Select columns", items[^1].Label);
        r.Shell.CloseMenu();
        await r.Shell.PickAsync(TableDo.Column + "desc");
        Assert.DoesNotContain("desc", Shown(r));
        await r.Shell.PickAsync(TableDo.Column + "desc");
        Assert.Equal(First, Shown(r));
    });

    [Fact]
    public void The_columns_their_widths_and_the_sort_are_there_again_in_the_next_window() => HostLoop.Run(async (_, time) =>
    {
        var r = await Open(time);
        await r.Shell.PickAsync(TableDo.Column + "threads");
        await r.Shell.PickAsync(TableDo.Column + "user");
        r.List().Resize("pid", 133);
        r.List().SortBy("pid");
        await r.Settle();
        r.Shell.Close();
        Assert.Contains("tbl.details", r.Saved.Keys);

        var next = Make(time);
        foreach (var (k, v) in r.Saved) next.Saved[k] = v.DeepClone();
        await Open(next);
        Assert.Equal("name,pid,status,cpu,mem,threads,arch,desc", Shown(next));
        Assert.Equal(133, next.List().Heads.Single(h => h.Id == "pid").Width);
        Assert.Equal(("pid", -1), (next.List().Saved.SortBy, next.List().Saved.SortDir));
        Assert.Equal(new[] { 60, 50, 30, 20, 10, 4 }, next.List().Rows.Select(i => i.Row!.Pid));
        next.Shell.Close();
    });

    // ------------------------------------------------------------------ reading

    [Fact]
    public void The_page_reads_with_every_sample_and_only_while_it_is_seen() => T(async r =>
    {
        var n = r.Count("taskmgr.details");
        Assert.True(n > 0);
        await r.Pass(r.Shell.TickMs); await r.Settle();
        Assert.Equal(n + 1, r.Count("taskmgr.details"));
        r.Shell.View(false, false); await r.Settle();
        n = r.Count("taskmgr.details");
        await r.Pass(r.Shell.TickMs * 3); await r.Settle();
        Assert.Equal(n, r.Count("taskmgr.details"));
    });

    [Fact]
    public void When_its_own_read_fails_the_plain_list_stands_in_and_says_so() => T(async r =>
    {
        Assert.Equal(("notes.exe", "Contoso Notes"), (r.At(Pad, "name").Text, r.At(Pad, "desc").Text));
        Assert.Equal((Fmt.Kb(100 * 1048576), "1", "Not responding"), (r.At(Pad, "mem").Text, r.At(Pad, "sessionId").Text, r.At(Draw, "status").Text));
        Assert.Contains(r.Shell.Notes, n => n.Text.StartsWith("Details: only the basic columns: the reader stopped", StringComparison.Ordinal));
        Assert.Equal(("12", "345"), (r.At(Pad, "threads").Text, r.At(Pad, "handles").Text));
        Assert.True(r.At(Draw, "threads").Missing);                          // a line that was not given is a gap, never a 0
        var c = r.At(Pad, "user");
        Assert.True(c.Missing);
        Assert.StartsWith("Only the basic columns: the reader stopped", c.Tip);
        r.Answer("taskmgr.details", Read(2000, Lines()));
        await r.Next();
        Assert.Equal("alex", r.At(Pad, "user").Text);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Text.Contains("basic columns"));
    }, r => r.Fail("taskmgr.details", "the reader stopped"));

    [Fact]
    public void With_the_administrator_helper_it_reads_through_it_and_without_its_answer_on_its_own() => T(async r =>
    {
        Assert.Equal("admin", string.Join(" ", r.Calls.Where(c => c.Is("taskmgr.details")).Select(c => c.Admin ? "admin" : "own")));
        Assert.Equal("morgan", r.At(Other, "user").Text);
        r.Admin["taskmgr.details"] = _ => new(PlatformReply.Fail(PlatformOutcome.Failed, "it is gone"));
        await r.Next();
        Assert.False(r.Calls.Last(c => c.Is("taskmgr.details")).Admin);
        Assert.Equal("alex", r.At(Pad, "user").Text);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Text.Contains("basic columns"));
    }, r => r.AnswerAdmin("taskmgr.details", Read(1000, Line(30, "sync.exe", null, """{"user":"morgan"}"""))), admin: true);

    [Fact]
    public void Nothing_read_yet_an_empty_list_and_no_list_each_say_what_they_are() => HostLoop.Run(async (_, time) =>
    {
        var r = Make(time);
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.details"] = _ => new(gate.Task);
        await Open(r);
        Assert.NotEqual(StateKind.Ready, r.Shell.State.Kind);
        Assert.StartsWith("Reading", r.Shell.State.Text);
        gate.SetResult(ShellRig.Ok(Read(1000)));
        await r.Settle();
        Assert.Equal((StateKind.Empty, "No processes were reported."), (r.Shell.State.Kind, r.Shell.State.Text));
        r.Shell.Close();

        r = Make(time);
        r.Fail("taskmgr.snapshot", "the list is locked");
        await Open(r);                                             // its own read is a whole list: that one stays, with a word about the other
        Assert.Equal((StateKind.Ready, 6), (r.Shell.State.Kind, r.List().Count));
        Assert.Contains(r.Shell.Notes, n => n.Id == "read" && n.Text.Contains("the list is locked"));
        r.Shell.Close();

        r = Make(time);
        r.Fail("taskmgr.snapshot", "the list is locked");
        r.Fail("taskmgr.details", "it stopped");
        await Open(r);
        Assert.Equal(StateKind.Failed, r.Shell.State.Kind);
        Assert.Contains("the list is locked", r.Shell.State.Text);
        r.Shell.Close();
    });

    // ------------------------------------------------------------------ finding a row

    [Theory]
    [InlineData("NOTES", "notes.exe")]
    [InlineData("fabrikam", "draw.exe")]
    [InlineData("50", "svchost.exe")]
    [InlineData("  sync ", "sync.exe")]
    public void The_search_looks_at_the_name_the_number_and_the_description(string find, string want) => T(r =>
    {
        r.Shell.SetSearch(find);
        Assert.Equal(new[] { want }, r.Names());
        r.Shell.SetSearch("nothing like it");
        Assert.Equal(StateKind.NoResults, r.Shell.State.Kind);
        Assert.StartsWith("No results for", r.Shell.State.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public void Another_page_opens_it_on_a_process_and_a_search_is_not_in_the_way() => T(async r =>
    {
        r.Shell.SetSearch("draw");
        r.Shell.Go("services"); await r.Settle();
        r.Shell.Go("details", new PageArg(10, "70")); await r.Settle(); await r.Settle();
        Assert.Equal(Pad, r.List().Selected?.Key);
        Assert.Equal("", r.Shell.Search);
        Assert.Equal(1, r.List().Sought);                                    // the drawing brings it on screen
        r.Shell.Go("services"); await r.Settle();
        r.Shell.Go("details", new PageArg(20)); await r.Settle(); await r.Settle();   // without a start time
        Assert.Equal(Draw, r.List().Selected?.Key);
        Assert.Equal(2, r.List().Sought);
        r.List().Select(Pad);                                                // a person's own choice is on screen already
        await r.Next();
        Assert.Equal(2, r.List().Sought);
        r.Shell.Go("services"); await r.Settle();
        r.Shell.Go("details", new PageArg(10, "70")); await r.Settle(); await r.Settle();
        Assert.Equal(3, r.List().Sought);                                    // the one already chosen, scrolled away since
    });

    [Fact]
    public void The_lists_name_says_the_keys_that_work_in_it() => T(r =>
    {
        Assert.Equal("Details. Up and down to choose, Delete to end the task, the menu key for more.", r.Shell.Page!.ListWords);
        Assert.Contains("Delete to end the task", new ProcessesPage().ListWords);
        Assert.StartsWith("Users. ", new UsersPage().ListWords);
        Assert.DoesNotContain("Delete", new UsersPage().ListWords + new ServicesPage().ListWords);   // nothing is ended there
        return Task.CompletedTask;
    });

    [Fact]
    public void A_process_that_comes_a_sample_later_is_found_and_one_that_never_comes_is_said() => T(async r =>
    {
        r.Gone(60);
        await r.Next();
        r.Shell.Go("services"); await r.Settle();
        r.Shell.Go("details", new PageArg(60, "420")); await r.Settle(); await r.Settle();
        Assert.Null(r.List().Selected);
        Assert.Empty(r.Shell.Notes);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(3000, Procs()));
        r.Answer("taskmgr.details", Read(3000, Lines()));
        await r.Next();
        Assert.Equal(MadeUp, r.List().Selected?.Key);

        r.Shell.Go("services"); await r.Settle();
        r.Shell.Go("details", new PageArg(777)); await r.Settle();
        for (var i = 0; i < 3; i++) await r.Next();
        Assert.Contains(r.Shell.Notes, n => n.Text == "PID 777 is not running any more.");
    });

    [Fact]
    public void The_keys_move_the_choice_letters_jump_and_Enter_does_nothing() => T(async r =>
    {
        var t = r.List();
        t.Select(Draw);
        Assert.Equal(TableAsk.Moved, t.Press(TableKey.Down, 10));
        Assert.Equal(MadeUp, t.Selected?.Key);
        t.Press(TableKey.Up, 10);
        Assert.Equal(Draw, t.Selected?.Key);
        Assert.True(t.Letter('s', 1000));
        Assert.True(t.Letter('y', 1100));
        Assert.Equal(Other, t.Selected?.Key);
        Assert.Equal(TableAsk.Menu, t.Press(TableKey.Menu, 10));
        Assert.Equal(TableAsk.Delete, t.Press(TableKey.Delete, 10));
        var sent = r.Calls.Count;
        await r.Shell.EnterAsync();
        Assert.Equal(sent, r.Calls.Count);
        Assert.Empty(r.Shell.Notes);
    });

    [Fact]   // it cannot be tried on this PC without the real helper, so the line itself is held on to
    public void The_window_gives_the_pages_the_administrator_helper()
    {
        var host = Path.Combine(AdminHelperTests.Root(), "native", "src", "Mantle.App", "Surfaces", "TaskManagerWindow", "TaskMgrSurface.Host.cs");
        Assert.Contains(".WithAdminHelper()", File.ReadAllText(host));
    }
}
