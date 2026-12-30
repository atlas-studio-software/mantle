using System;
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
using static Mantle.Core.Tests.Features.TaskManager.Pages.ProcRig;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// What a row, the strip above the list and the heads say, in the words a person reads. Every answer is made up: no process is ever touched.
public sealed class ProcessesRowTests
{
    private const string End = "taskmgr.endpid", Close = "taskmgr.close";
    private const string Sent = """{"done":true,"how":"wm_close"}""", Forced = """{"done":true,"how":"taskkill_force"}""";
    private static void Now(ShellRig r, params string[] procs) => r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, procs));
    private static string[] Without(params int[] pids) => Procs().Where(p => !pids.Any(x => p.Contains($"\"pid\":{x},"))).ToArray();
    private static async Task<OpAnswer> Force(ShellRig r, string key) { await r.Do("force", key); return await r.Do("forceyes", key); }
    private static async Task Wait(ShellRig r, int ms) { for (; ms > 0; ms -= 1000) await r.Pass(1000); await r.Settle(); }

    [Fact]
    public void A_refusal_says_why_without_Windows_error_number() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time), setUp: () => new(OpAnswer.Yes));
        r.Fail(End, "Windows would not end it (error 6)");
        await r.Do("end", Draw);
        Assert.Contains("Windows would not end it", r.Said(Draw));
        Assert.DoesNotContain("error", r.Said(Draw));
        // number 5 is Windows' no for want of rights: it is not said either, and still leads to the set-up
        r.Fail(End, "Windows would not open it (error 5)");
        await r.Do("end", Sync);
        Assert.DoesNotContain("error", r.Said(Sync));
        Assert.Contains("administrator", r.Said(Sync), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TaskShell.SetUpWords, r.Row(Sync).Note!.DoLabel);
    });

    [Fact]
    public void A_refused_Force_close_is_not_called_a_refused_End_task() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Fail(Close, "Windows keeps it from Mantle");
        await Force(r, Draw);
        Assert.Equal("Not force closed: Windows keeps it from Mantle", r.Said(Draw));
        await r.Do("close", Sync);
        Assert.Equal("Not ended: Windows keeps it from Mantle", r.Said(Sync));
    });

    [Fact]
    public void The_newer_of_two_outcomes_is_the_one_on_the_row() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Fail(Close, "Windows keeps it from Mantle");
        r.Fail(End, "it is being debugged");
        await Force(r, Draw);
        await r.Pass(1000);
        await r.Do("end", Draw);
        Assert.Contains("it is being debugged", r.Said(Draw));
        await r.Pass(1000);
        await Force(r, Draw);
        Assert.Equal("Not force closed: Windows keeps it from Mantle", r.Said(Draw));
    });

    [Theory]
    [InlineData("wm_close", false, "It did not close: it ignored the close request or is asking to save something. Check its window, or Force close.")]
    [InlineData("wm_close", true, "Its window closed but it kept running in the background (probably in the tray). Force close ends it.")]
    [InlineData("taskkill", false, "Still running after Windows asked it to close. Force close ends it.")]
    [InlineData("taskkill_force", false, "Still running after Force close: Windows did not end it (it may be protected or elevated).")]
    public void One_that_stays_says_why_by_how_it_was_asked(string how, bool windowGone, string why) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer(Close, $$"""{"done":true,"how":"{{how}}"}""");
        if (how == "taskkill_force") await Force(r, Draw); else await r.Do("close", Draw);
        if (windowGone) Now(r, Without(20).Append(ShellRig.Proc(20, "draw.exe", 655, desc: "Fabrikam Draw")).ToArray());
        await Wait(r, 9000);
        Assert.Equal(why, r.Said(Draw));
        Assert.Equal(("force", "Force close", NoteLook.Bad), (r.Row(Draw).Note!.Do, r.Row(Draw).Note!.DoLabel, r.Row(Draw).Note!.Look));
    });

    [Fact]
    public void Force_close_ends_nothing_until_its_question_has_a_yes() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer(Close, Forced);
        await r.Do("force", Draw);
        Assert.DoesNotContain(r.Calls, c => c.Is(Close) && !c.Flag("dryRun"));
        await r.Do("forceno", Draw);
        Assert.Equal((0, ""), (r.Count(Close), r.Said(Draw)));
        await Force(r, Draw);
        Assert.Equal((1, true), (r.Count(Close), r.Last(Close).Flag("force")));
    });

    [Fact]
    public void The_strip_holds_the_last_three_outcomes_newest_first_with_their_reason() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer(Close, Sent);
        var page = (ProcessesPage)r.Shell.Page!;
        await r.Do("close", Sync); Now(r, Without(30)); await Wait(r, 3000);
        await r.Do("close", Mail); Now(r, Without(30, 10, 11, 12)); await Wait(r, 3000);
        Assert.Equal(new[] { ("Contoso Mail: Closed · freed 200 MB", true), ("Northwind Sync: Closed · freed 20 MB", true) }, page.Recent);
        for (var i = 0; i < 2; i++) { await r.Do("close", Draw); await Wait(r, 9000); }
        Assert.Equal(3, page.Recent.Count);
        Assert.Equal((false, false, true), (page.Recent[0].Ok, page.Recent[1].Ok, page.Recent[2].Ok));
        Assert.StartsWith("Fabrikam Draw: It did not close: it ignored the close request", page.Recent[0].Text);
        Assert.StartsWith("Contoso Mail: Closed", page.Recent[2].Text);     // the oldest one went
    });

    [Fact]
    public void A_total_that_was_not_measured_is_a_dash_that_says_why_and_never_0() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Own["taskmgr.perf"] = _ => new(new TaskCompletionSource<PlatformReply>().Task);
        r.Own["taskmgr.gpu"] = _ => new(new TaskCompletionSource<PlatformReply>().Task);
        await Open(r);
        r.Show("gpu");
        foreach (var id in new[] { "cpu", "disk", "net", "gpu" })
        {
            var t = r.Table().Heads.Single(h => h.Id == id).Total!;
            Assert.Equal("\u2014", t.Text);
            if (id != "gpu") Assert.Contains("not read yet (the first sample is on its way)", t.Tip);
            else Assert.False(string.IsNullOrWhiteSpace(t.Tip));
        }
        // a page that does not read the GPU leaves the reason for the next one
        r = await Open(time);
        await r.Pass(1000);
        r.Shell.Go("details");
        await r.Pass(1000);
        Assert.Equal((null, "GPU use is read on the Processes, Performance and Users pages"), (r.Shell.World.GpuTotal, r.Shell.World.GpuWhy));
    });

    [Fact]
    public void Mantles_own_helpers_are_not_slowed_either_and_say_so() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.MantlePid = 10;
        const string helper = Mail + ">p13|91";
        Now(r, Procs().Append(ShellRig.Proc(13, "Mantle.Sidecar.exe", 5, 10)).ToArray());
        await Open(r);
        r.Table().Toggle(Mail);
        const string why = "Mantle itself: Efficiency mode would slow the task manager you are using";
        foreach (var key in new[] { Mail, helper })
            Assert.Equal(why, r.Shell.Page!.RowMenu(r.Row(key)).Single(i => i.Do == "eff").Off);
        var before = r.Calls.Count;
        await r.Do("eff", helper);
        Assert.DoesNotContain(r.Calls.Skip(before), c => c.Verb.Contains("eff", StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public void A_search_sends_at_most_200_letters_of_a_name() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        var name = new string('n', 300);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, ShellRig.Proc(60, name + ".exe", 10, desc: name)));
        await Open(r);
        await r.Do("search", r.Keys().Single(k => k.StartsWith("60|", StringComparison.Ordinal)));
        var sent = r.Opened.Single(o => o.Arg.Contains("nnn")).Arg;
        Assert.Equal(200, sent.Count(c => c == 'n') - "https://www.bing.com/search?q=".Count(c => c == 'n'));
    });

    [Fact]
    public void A_dry_dump_names_the_file_it_would_have_written_and_opens_no_folder() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time), test: true);
        r.Answer("taskmgr.dump", """{"ok":true,"dryRun":true,"path":"C:\\Dumps\\draw.dmp"}""");
        var going = r.Do("dump", Draw);
        await r.Settle();
        var now = r.Shell.Asks.Now!;
        var body = Assert.IsType<DumpBody>(now.Question.Body);
        Assert.Equal(("Test Mantle: no dump file was written. It would have been:", @"C:\Dumps\draw.dmp"), (body.Text, body.File));
        Assert.Equal("ok", now.Buttons.Single().Id);       // there is no file to show the place of
        await now.PressAsync("ok");
        await going;
        Assert.All(r.Calls.Where(c => c.Is("taskmgr.dump")), c => Assert.True(c.Flag("dryRun")));
        Assert.Empty(r.Opened);
    });

    [Fact]
    public void Each_page_asks_only_for_what_it_shows() => HostLoop.Run(async (loop, time) =>
    {
        async Task<ShellRig> At(string id, Func<TaskPage> make)
        {
            var r = Make(time);
            r.Start(false, false, null, (id, make));
            r.Shell.Open(id);
            r.Shell.View(true, true);
            for (var i = 0; i < 4; i++) await r.Pass(1000);
            r.Shell.Close();
            return r;
        }
        foreach (var (id, make, gpu, extra, cores) in new (string, Func<TaskPage>, bool, bool, bool)[]
        {
            ("processes", () => new ProcessesPage(), true, true, false),
            ("performance", () => new PerformancePage(), true, false, true),
            ("users", () => new UsersPage(), true, false, false),
            ("details", () => new DetailsPage(), false, false, false),
            ("services", () => new ServicesPage(), false, false, false),
            ("startup", () => new StartupPage(), false, false, false),
        })
        {
            var r = await At(id, make);
            Assert.True(r.Count("taskmgr.perf") > 0, id);          // the heads' numbers, on every page
            Assert.All(r.Calls.Where(c => c.Is("taskmgr.perf")), c => Assert.True(c.Flag("cores") == cores, $"{id}: {c.Args}"));
            Assert.True(r.Count("taskmgr.gpu") > 0 == gpu, id + " gpu");
            Assert.True(r.Count("taskmgr.procextra") > 0 == extra, id + " extra");
            Assert.True(r.Count("layouts.windows") == 0, id + " window titles");
        }
        // titles of windows: only once a row that owns some is open
        var p = await Open(time);
        p.Table().Toggle(Sync);
        await p.Pass(1000);
        Assert.Equal(0, p.Count("layouts.windows"));
        p.Table().Toggle(Mail);
        await p.Pass(1000); await p.Pass(1000);
        Assert.True(p.Count("layouts.windows") > 0);
    });
}
