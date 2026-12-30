using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.Pages.ProcRig;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// What the Processes page shows (ui/taskmgr/pages/processes.page.test.js, _taskmgr-model.test.js).
public sealed class ProcessesPageTests
{
    [Fact]
    public void Three_groups_with_counts_biggest_memory_first_and_an_empty_group_is_not_drawn() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.Equal(new[] { "g:apps", Draw, Mail, "g:background", Sync, "g:windows", Explorer, Host }, r.Keys());
        Assert.Equal(new[] { "Apps (2)", "Background processes (1)", "Windows processes (2)" }, r.Table().Items.Where(i => i.Kind == ItemKind.Group).Select(i => i.Title));
        Assert.Equal("Contoso Mail (3)", r.Cell(Mail, "name").Text);
        Assert.Equal("Fabrikam Draw", r.Cell(Draw, "name").Text);
        Assert.Equal(@"C:\Apps\mail.exe", r.Row(Mail).Icon);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs().Where(p => !p.Contains("sync.exe\",\"path") || p.Contains("mailsync")).ToArray()));
        await r.Pass(1000);
        Assert.DoesNotContain("g:background", r.Keys());
    });

    [Fact]
    public void Default_columns_are_Windows_own_and_the_sort_is_memory() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.Equal("Name,Status,CPU,Memory,Disk,Network", string.Join(",", r.Table().Heads.Select(h => h.Title)));
        Assert.Equal(("mem", -1), (r.Table().Saved.SortBy, r.Table().Saved.SortDir));
        r.Show("type", "publisher", "pid", "processName", "cmdline", "gpu", "gpuEngine", "power", "powerTrend");
        Assert.Equal("Name,Type,Status,Publisher,PID,Process name,Command line,CPU,Memory,Disk,Network,GPU,GPU engine,Power usage,Power usage trend",
            string.Join(",", r.Table().Heads.Select(h => h.Title)));
    });

    [Fact]
    public void Totals_stand_over_the_columns_and_80_or_more_is_marked() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Total T(string id) => r.Table().Heads.Single(h => h.Id == id).Total!;
        Assert.Equal("\u2014", T("cpu").Text);                                    // a dash, not a blank heading
        Assert.StartsWith("CPU: ", T("cpu").Tip);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 30_800_000, Procs()));
        await r.Pass(1000);
        Assert.Equal(new Total("23%", "CPU: 23% in use", false), T("cpu"));
        Assert.Equal(new Total("66%", "Memory: 66% in use", false), T("mem"));
        Assert.Equal(new Total("3%", "Disk: 3% in use", false), T("disk"));
        Assert.Equal(new Total("1%", "Network: 1% in use", false), T("net"));
        r.Show("gpu");
        Assert.Equal("12%", T("gpu").Text);
        r.Answer("taskmgr.perf", """{"totals":{"disk":79.6,"net":null},"why":{"totals.net":"No network adapter answered"}}""");
        r.Answer("taskmgr.gpu", """{"totals":{"gpu":140},"byPid":{}}""");
        await r.Pass(1000);
        Assert.Equal(("80%", true), (T("disk").Text, T("disk").High));
        Assert.Equal(("\u2014", "Network: No network adapter answered"), (T("net").Text, T("net").Tip));
        Assert.Equal("100%", T("gpu").Text);
    });

    [Fact]
    public void Numbers_carry_their_units_and_heavier_use_is_warmer() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Admin["taskmgr.netsample"] = a => new(ShellRig.Ok(a["action"]!.GetValue<string>() == "read"
            ? """{"rows":[{"pid":10,"sendBps":300000,"recvBps":100000},{"pid":12,"sendBps":12500,"recvBps":0}]}""" : "{}"));
        await Open(r, admin: true);
        Assert.Equal((Table<ProcRow>.Dash, "the first sample has no rate yet"), (r.Cell(Mail, "disk").Text, r.Cell(Mail, "disk").Tip));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs(cpu: 2_480_000, io: 1_677_722)));
        await r.Pass(1000);
        Assert.Equal("6.2%", r.Cell(Mail, "cpu").Text);
        Assert.Equal("200.0 MB", r.Cell(Mail, "mem").Text);
        Assert.Equal("1.6 MB/s", r.Cell(Mail, "disk").Text);
        Assert.Equal("3.3 Mbps", r.Cell(Mail, "net").Text);
        Assert.Equal(new[] { 2, 2, 2, 2 }, new[] { "cpu", "mem", "disk", "net" }.Select(c => r.Cell(Mail, c).Heat));
        Assert.Equal(3, r.Cell(Draw, "mem").Heat);
        Assert.Equal(0, r.Cell(Draw, "cpu").Heat);
    });

    [Theory]
    [InlineData("cpu", new[] { "0.4%", "0.5%", "3.0%", "10%", "25%", "50%" })]
    [InlineData("gpu", new[] { "0.4%", "0.5%", "3.0%", "10%", "25%", "50%" })]
    [InlineData("mem", new[] { "49.0 MB", "50.0 MB", "150.0 MB", "400.0 MB", "900.0 MB", "1,600.0 MB" })]
    [InlineData("disk", new[] { "0 MB/s", "0.1 MB/s", "1.0 MB/s", "5.0 MB/s", "20.0 MB/s", "60.0 MB/s" })]
    [InlineData("net", new[] { "0 Mbps", "0.1 Mbps", "1.0 Mbps", "5.0 Mbps", "25.0 Mbps", "100.0 Mbps" })]
    public void Each_number_reads_and_warms_at_its_own_steps(string column, string[] words) => HostLoop.Run(async (loop, time) =>
    {
        double[] pct = { .4, .5, 3, 10, 25, 50 }, disk = { .04, .11, 1, 5, 20, 60 }, net = { .04, .1, 1, 5, 25, 100 };
        long[] mb = { 49, 50, 150, 400, 900, 1600 };
        string[] Six(bool later) => Enumerable.Range(0, 6).Select(i => ShellRig.Proc(100 + i, $"app{i}.exe", mb[i],
            cpu: later ? (long)(pct[i] * 400_000) : 0, io: later ? (long)Math.Ceiling(disk[i] * 1048576) : 0)).ToArray();
        var r = Make(time);
        r.Answer("taskmgr.gpu", "{\"byPid\":{" + string.Join(",", pct.Select((p, i) => FormattableString.Invariant($"\"{100 + i}\":{{\"pct\":{p},\"engine\":\"GPU 0 - 3D\"}}"))) + "}}");
        r.Admin["taskmgr.netsample"] = a => new(ShellRig.Ok(a["action"]!.GetValue<string>() == "read"
            ? "{\"rows\":[" + string.Join(",", net.Select((n, i) => FormattableString.Invariant($"{{\"pid\":{100 + i},\"sendBps\":{n * 125_000},\"recvBps\":0}}"))) + "]}" : "{}"));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, Six(false)));
        await Open(r, admin: true);
        r.Show("gpu");
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Six(true)));
        await r.Pass(1000);
        var cells = Enumerable.Range(0, 6).Select(i => r.Cell($"{100 + i}|{(100 + i) * 7}", column)).ToArray();
        Assert.Equal(words, cells.Select(c => c.Text));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, cells.Select(c => c.Heat));
    });

    [Fact]
    public void Every_column_has_Electrons_width_wide_and_narrow() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Show("type", "publisher", "pid", "processName", "cmdline", "gpu", "gpuEngine", "power", "powerTrend");
        string Widths() => string.Join(" ", r.Table().Heads.Select(h => $"{h.Id}:{h.Width}"));
        Assert.Equal("name:180 type:140 status:110 publisher:170 pid:70 processName:150 cmdline:280 cpu:76 mem:100 disk:84 net:88 gpu:70 gpuEngine:120 power:110 powerTrend:130", Widths());
        r.Shell.Width = 719;
        Assert.Equal("name:134 type:140 status:80 publisher:170 pid:70 processName:150 cmdline:280 cpu:56 mem:84 disk:70 net:76 gpu:70 gpuEngine:120 power:110 powerTrend:130", Widths());
        Assert.Equal("Memory (active private working set)", r.Table().Heads.Single(h => h.Id == "mem").Tip);
    });

    [Fact]
    public void A_press_on_a_heading_sorts_most_first_then_the_other_way_and_the_groups_stay() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs(cpu: 2_480_000)));
        await r.Pass(1000);
        r.Table().SortBy("cpu");
        Assert.Equal(new[] { "g:apps", Mail, Draw }, r.Keys().Take(3));
        r.Table().SortBy("cpu");
        Assert.Equal(new[] { "g:apps", Draw, Mail }, r.Keys().Take(3));
        r.Table().SortBy("name");
        Assert.Equal(new[] { "g:apps", Mail, Draw, "g:background" }, r.Keys().Take(4));
    });

    [Fact]
    public void Suspended_and_efficiency_marks_and_the_status_values_menu() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, Procs(drawSuspended: true)));
        await Open(r);
        await r.Pass(1000);
        Assert.Equal(("", "This process is suspended"), (r.Cell(Draw, "status").Text, r.Cell(Draw, "status").Mark?.Tip));
        Assert.Equal("This process is running in Efficiency mode", r.Cell(Sync, "status").Mark?.Tip);
        Assert.Null(r.Cell(Mail, "status").Mark);   // only one of its processes is in Efficiency mode
        string Menu() => r.Shell.Commands.Single(c => c.Do == "view").Menu!.Single(i => i.Label == "Status values").Items.Words();
        Assert.Equal("[x] Show suspended status / [x] Show efficiency mode status / Hide status", Menu());
        await r.Do("status:susp");
        Assert.Null(r.Cell(Draw, "status").Mark);
        Assert.NotNull(r.Cell(Sync, "status").Mark);
        await r.Do("status:hide");
        Assert.Null(r.Cell(Sync, "status").Mark);
        Assert.Equal("Show suspended status / Show efficiency mode status / [x] Hide status", Menu());
        Assert.Equal("""{"susp":false,"eff":false}""", r.Saved["proc.status2"].ToJsonString());
        await r.Do("status:hide");
        Assert.NotNull(r.Cell(Draw, "status").Mark);
    });

    [Theory]
    [InlineData("suspended", true, false)]
    [InlineData("efficiency", false, true)]
    [InlineData("hide", false, false)]
    public void The_older_status_choice_is_still_understood(string was, bool pause, bool leaf) => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Saved["proc.status"] = JsonValue.Create(was);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, Procs(drawSuspended: true)));
        await Open(r);
        await r.Pass(1000);
        Assert.Equal((pause, leaf), (r.Cell(Draw, "status").Mark is not null, r.Cell(Sync, "status").Mark is not null));
    });

    [Fact]
    public void Resource_values_as_percents_and_back_and_what_cannot_be_a_percent_says_why() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        var menu = r.Shell.Commands.Single(c => c.Do == "view").Menu!.Single(i => i.Label == "Resource values");
        Assert.Equal("Memory / Disk / Network", menu.Items.Words());
        Assert.All(menu.Items, i => Assert.Equal("[x] Values / Percents", i.Items.Words()));
        await r.Do("res:mem:percents");
        Assert.Equal("1.2%", r.Cell(Mail, "mem").Text);
        await r.Do("res:disk:percents");
        await r.Do("res:net:percents");
        Assert.StartsWith("Disk as a percent is not shown", r.Cell(Mail, "disk").Tip);
        Assert.StartsWith("Network as a percent is not shown", r.Cell(Mail, "net").Tip);
        Assert.True(r.Cell(Mail, "net").Missing);
        Assert.Equal("""{"mem":"percents","disk":"percents","net":"percents"}""", r.Saved["proc.res"].ToJsonString());
        // the heading's own menu has the same choice
        r.Shell.ShowHeadMenu();
        var from = r.Shell.Menu!.Model.Items.Single(i => i.Label == "Resource values").Items[0];
        Assert.Equal("Values / [x] Percents", from.Items.Words());
        await r.Do(from.Items[0].Do!);
        Assert.Equal("200.0 MB", r.Cell(Mail, "mem").Text);
        // kept for the next time
        var again = Make(time);
        again.Saved["proc.res"] = r.Saved["proc.res"].DeepClone();
        await Open(again);
        Assert.StartsWith("Disk as a percent is not shown", again.Cell(Mail, "disk").Tip);
        Assert.Equal("200.0 MB", again.Cell(Mail, "mem").Text);
    });

    [Fact]
    public void Group_by_type_goes_off_and_on_and_is_kept() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Do("group");
        Assert.Equal(new[] { Draw, Mail, Explorer, Host, Sync }, r.Keys());
        Assert.False(r.Saved["proc.group"].GetValue<bool>());
        var again = Make(time);
        again.Saved["proc.group"] = JsonValue.Create(false);
        await Open(again);
        Assert.Equal(5, again.Keys().Length);
        await again.Do("group");
        Assert.Equal(8, again.Keys().Length);
    });

    [Fact]
    public void An_app_opens_to_its_processes_and_a_process_to_its_windows() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Do("toggle", Mail);
        await r.Settle();
        Assert.Equal(new[] { Mail, "10|70>p10|70", MailChild, "10|70>p12|84" }, r.Keys().Skip(2).Take(4));
        Assert.Equal(("Contoso Mail Viewer", "60.0 MB", 1), (r.Cell(MailChild, "name").Text, r.Cell(MailChild, "mem").Text, r.Row(MailChild).Depth - r.Row(Mail).Depth));
        Assert.True(r.Row(MailChild).CanOpen);
        Assert.False(r.Row("10|70>p12|84").CanOpen);
        await r.Do("toggle", MailChild);
        await r.Settle();
        Assert.Equal("New message", r.Cell(MailChild + ">w11:102", "name").Text);
        await r.Do("toggle", Mail);
        Assert.Equal(8, r.Keys().Length);
    });

    [Fact]
    public void An_app_of_one_process_opens_to_its_window_and_falls_back_to_its_own_title() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.Equal(0, r.Count("layouts.windows"));   // the windows are read only when a row that has some is open
        await r.Do("toggle", Draw);
        await r.Settle();
        Assert.Equal("Sketch", r.Cell(Draw + ">w20:201", "name").Text);
        Assert.Equal("", r.Cell(Draw + ">w20:201", "mem").Text);
        Assert.False(r.Cell(Draw + ">w20:201", "mem").Missing);
        r.Fail("layouts.windows", "no answer");
        await r.Pass(1000);
        Assert.Equal("Sketch", r.Cell(Draw + ">w20:0", "name").Text);
    });

    [Fact]
    public void A_process_under_its_app_says_what_is_read_for_the_app_and_a_window_is_only_its_title() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Show("type", "publisher", "pid", "processName", "cmdline", "gpu", "gpuEngine", "power", "powerTrend");
        await r.Do("expandall"); await r.Settle(); await r.Do("toggle", MailChild); await r.Settle(); await r.Pass(1000);
        foreach (var c in new[] { "publisher", "cmdline", "power", "powerTrend" })
            Assert.Contains("(its row above)", r.Cell(MailChild, c).Tip!);
        Assert.Equal(("", "11", "mailview.exe", "60.0 MB", "9.0%", "GPU 0 - Video Decode"), (r.Cell(MailChild, "type").Text, r.Cell(MailChild, "pid").Text,
            r.Cell(MailChild, "processName").Text, r.Cell(MailChild, "mem").Text, r.Cell(MailChild, "gpu").Text, r.Cell(MailChild, "gpuEngine").Text));
        Assert.Equal(("", false), (r.Cell(Sync, "gpuEngine").Text, r.Cell(Sync, "gpuEngine").Missing));   // measured, and it uses none
        var window = r.Row(MailChild + ">w11:102");
        Assert.Equal(new[] { "New message" }, window.Cells.Where(c => c.Text.Length > 0).Select(c => c.Text));
    });

    [Fact]
    public void Expand_all_and_collapse_all() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        await r.Do("expandall");
        await r.Settle(); await r.Pass(1000);
        Assert.Contains(MailChild, r.Keys());
        Assert.Contains(Draw + ">w20:201", r.Keys());
        await r.Do("collapseall");
        Assert.DoesNotContain(r.Table().Items, i => i.Depth > r.Row(Mail).Depth);
    });

    [Theory]
    [InlineData("contoso", Mail)]
    [InlineData("draw.exe", Draw)]
    [InlineData("sketch", Draw)]
    [InlineData("mailsync", Mail)]
    [InlineData("50", Host)]
    [InlineData("12", Mail)]
    [InlineData("new mess", Mail)]
    public void Search_finds_a_name_a_file_a_title_a_publisher_a_pid_and_a_child(string words, string key) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Shell.SetSearch(words);
        await r.Pass(300);
        Assert.Contains(key, r.Keys());
        Assert.Equal(1, r.Table().Found);
        r.Shell.SetSearch("nothing here");
        await r.Pass(300);
        Assert.Equal(0, r.Table().Found);
        r.Shell.SetSearch("");
        await r.Pass(300);
        Assert.Equal(8, r.Keys().Length);
    });

    [Fact]
    public void A_missing_number_is_a_dash_with_its_reason_never_a_nought() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Fail("taskmgr.gpu", "The graphics driver did not answer");
        r.Answer("taskmgr.perf", """{"totals":{"disk":null},"why":{"totals.disk":"Windows kept the disk counters"}}""");
        await Open(r);
        await r.Pass(1000);
        r.Show("publisher", "cmdline", "gpu", "gpuEngine", "power", "powerTrend", "pid", "processName", "type");
        void Why(string key, string column, string why)
        {
            var c = r.Cell(key, column);
            Assert.Equal((Table<ProcRow>.Dash, true, why), (c.Text, c.Missing, c.Tip));
        }
        Why(Mail, "net", World.NetNeedsAdmin);
        Why(Mail, "gpu", "The graphics driver did not answer");
        Why(Mail, "gpuEngine", "The graphics driver did not answer");
        Why(Mail, "power", "Windows' power estimate comes from its energy estimation engine, which apps cannot read");
        Why(Mail, "powerTrend", "Windows' power estimate comes from its energy estimation engine, which apps cannot read");
        Why(Sync, "publisher", "Windows did not report a publisher for this file");
        Why(Sync, "cmdline", "Windows did not let Mantle read its command line");
        Assert.Equal(("", false), (r.Cell(Mail, "pid").Text, r.Cell(Mail, "pid").Missing));
        Assert.Equal("20", r.Cell(Draw, "pid").Text);
        Assert.Equal(("Contoso", "mail.exe --start", "mail.exe", "App"), (r.Cell(Mail, "publisher").Text, r.Cell(Mail, "cmdline").Text, r.Cell(Mail, "processName").Text, r.Cell(Mail, "type").Text));
        Assert.Equal(("Background process", "Windows process"), (r.Cell(Sync, "type").Text, r.Cell(Host, "type").Text));
        Assert.Equal("Disk: Windows kept the disk counters", r.Table().Heads.Single(h => h.Id == "disk").Total!.Tip);
        await r.Do("toggle", Mail);
        Why(MailChild, "publisher", "Mantle reads the publisher for the whole app (its row above), not for each of its processes");
        Why(MailChild, "cmdline", "Mantle reads the command line of the app's main process only (its row above)");
        Why(MailChild, "power", "Mantle reads power use for the whole app (its row above), not for each of its processes");
        Assert.Equal("11", r.Cell(MailChild, "pid").Text);
        r.Fail("taskmgr.procextra", "the helper stopped");
        await r.Pass(1000);
        Why(Draw, "publisher", "the helper stopped");
    });

    // ------------------------------------------------------------------ the sums (_taskmgr-model.test.js)

    [Fact]
    public void An_app_is_the_sum_of_its_processes_and_the_busiest_engine() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.gpu", """{"totals":{"gpu":99},"byPid":{"10":{"pct":60,"engine":"GPU 0 - 3D"},"11":{"pct":70,"engine":"GPU 0 - Video Decode"}}}""");
        await Open(r);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, ShellRig.Proc(10, "mail.exe", windows: 1, io: 100, suspended: true), ShellRig.Proc(11, "mailview.exe", ppid: 10, io: 50, suspended: true),
            ShellRig.Proc(12, "mailsync.exe", ppid: 10)));
        await r.Pass(1000);
        var row = r.Row(Mail).Row!;
        Assert.Equal((150.0, 100.0, "GPU 0 - Video Decode"), (row.Disk, row.Gpu, row.Engine));
        Assert.False(row.Suspended);   // one of three still runs
        Assert.Null(row.Net);
        Assert.Equal("Contoso", row.Publisher);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(3000, 0, ShellRig.Proc(10, "mail.exe", windows: 1, io: 100, suspended: true), ShellRig.Proc(11, "mailview.exe", ppid: 10, io: 50, suspended: true)));
        await r.Pass(1000);
        Assert.True(r.Row(Mail).Row!.Suspended);
        Assert.Equal("This process is suspended", r.Cell(Mail, "status").Mark?.Tip);
    });

    [Fact]
    public void Disk_rates_come_from_two_samples_of_the_same_process() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        string P(int pid, long io, string? created = null) => ShellRig.Proc(pid, $"app{pid}.exe", io: io).Replace($"\"created\":\"{pid * 7}\"", $"\"created\":\"{created ?? (pid * 7).ToString()}\"");
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, P(1010, 1000), P(1020, 1000), P(1030, 9000)));
        await Open(r);
        Assert.Null(r.Shell.World.Io);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(3000, 0, P(1010, 5000), P(1020, 5000, "99"), P(1030, 10), P(1040, 77)));
        await r.Pass(1000);
        double? D(string key) => r.Row(key).Row!.Disk;
        Assert.Equal(2000, D("1010|7070"));
        Assert.Null(D("1020|99"));     // the pid was used again by another process
        Assert.Null(D("1030|7210"));   // a counter that fell is not a rate
        Assert.Null(D("1040|7280"));   // new since the last sample
        Assert.Equal("Windows did not report how much of the disk it uses", r.Cell("1040|7280", "disk").Tip);
    });

    [Fact]
    public void A_program_that_just_started_has_no_CPU_use_yet_and_not_0() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, ShellRig.Proc(1010, "app.exe"), ShellRig.Proc(1020, "two.exe", desc: "Two"), ShellRig.Proc(1021, "three.exe", 10, 1020, desc: "Two")));
        await Open(r);
        Assert.Equal((Table<ProcRow>.Dash, World.NotYet), (r.Cell("1010|7070", "cpu").Text, r.Cell("1010|7070", "cpu").Tip));
        // four processors for two seconds: 80,000,000
        r.Answer("taskmgr.snapshot", ProcRig.Snap(3000, 0, ShellRig.Proc(1010, "app.exe"), ShellRig.Proc(1020, "two.exe", desc: "Two", cpu: 4_000_000), ShellRig.Proc(1040, "new.exe", cpu: 9_000_000)));
        await r.Pass(1000);
        Assert.Equal(("0%", "5.0%"), (r.Cell("1010|7070", "cpu").Text, r.Cell("1020|7140", "cpu").Text));
        Assert.Equal((Table<ProcRow>.Dash, "not measured yet: it takes two samples of a program to know its CPU use"), (r.Cell("1040|7280", "cpu").Text, r.Cell("1040|7280", "cpu").Tip));
    });

    [Fact]
    public void Not_responding_wins_over_the_other_states() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, ShellRig.Proc(20, "draw.exe", windows: 1, hung: 1, suspended: true, desc: "Fabrikam Draw")));
        await Open(r);
        Assert.Equal(("Not responding", (Mark?)null), (r.Cell(Draw, "status").Text, r.Cell(Draw, "status").Mark));
    });

    // ------------------------------------------------------------------ opened with a process, and the window's size

    [Fact]
    public void A_program_that_is_not_responding_lights_its_whole_row_until_it_answers_again() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        Assert.All(r.Table().Items, i => Assert.False(i.Lit));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs(drawHung: 1)));
        await r.Pass(1000);
        Assert.Equal(new[] { Draw }, r.Table().Items.Where(i => i.Lit).Select(i => i.Key));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(3000, 0, Procs()));
        await r.Pass(1000);
        Assert.False(r.Row(Draw).Lit);
    });

    [Fact]
    public void Opened_with_a_process_it_chooses_its_row_and_opens_its_app() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Start(false, false, null, ("processes", () => new ProcessesPage()), ("details", () => new ListPage("Details", 60)));
        r.Shell.Open("processes", new PageArg(11, "77"));
        r.Shell.View(true, true);
        await r.Settle();
        Assert.Equal(MailChild, r.Table().Selected?.Key);
        r.Shell.Go("processes", new PageArg(20, "140"));
        Assert.Equal(Draw, r.Table().Selected?.Key);
        Assert.Equal(2, r.Table().Sought);                 // both brought on screen
        r.Shell.Go("processes", new PageArg(20, "999"));   // the pid is another process now
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains(TaskCalls.Gone));
    });

    [Fact]
    public void A_process_asked_for_waits_for_the_windows_own_first_list() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        var pages = new (string, Func<TaskPage>)[] { ("processes", () => new ProcessesPage()) };
        r.Start(false, false, null, pages);
        r.Shell.Open("processes");
        r.Shell.View(true, true);
        await r.Settle();
        r.Shell.Close();
        var (own, gate) = (r.Own["taskmgr.snapshot"], new TaskCompletionSource<PlatformReply>());
        r.Own["taskmgr.snapshot"] = _ => new(gate.Task);
        r.Start(false, false, null, pages);
        r.Shell.Open("processes", new PageArg(20, "999"));
        r.Shell.View(true, true);
        Assert.True(r.Shell.World.Old);
        Assert.True(r.Table().Count > 0);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Text.Contains(TaskCalls.Gone));
        gate.SetResult(await own(new JsonObject()));
        await r.Settle();
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains(TaskCalls.Gone));
    });

    [Fact]
    public void The_columns_shown_first_fit_a_window_560_wide() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Table().Narrow = true;
        Assert.True(r.Table().Heads.Sum(h => h.Width) <= 560 - 48, $"{r.Table().Heads.Sum(h => h.Width)}");
    });

    [Fact]
    public void Rows_hold_still_under_the_pointer_and_the_numbers_go_on() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(time);
        r.Table().Held = true;
        var before = r.Keys();
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, Procs().Select(p => p.Replace($"\"pws\":{100 * 1048576}", $"\"pws\":{2000L * 1048576}")).ToArray()));
        await r.Pass(1000);
        Assert.Equal(before, r.Keys());
        Assert.Equal("2,100.0 MB", r.Cell(Mail, "mem").Text);
        r.Table().Held = false;
        Assert.Equal(new[] { "g:apps", Mail, Draw }, r.Keys().Take(3));
    });

    [Fact]
    public void Mantles_own_row_has_a_lock_and_End_task_is_the_only_thing_that_would_end_it() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.MantlePid = 20;
        await Open(r);
        Assert.Contains("Mantle can't close itself here", r.Cell(Draw, "name").Mark!.Tip);
        Assert.Empty(r.Shell.Page!.RowButtons(r.Row(Draw)));
        Assert.Null(r.Shell.Page.RowMenu(r.Row(Draw)).Single(i => i.Do == "end").Off);
        Assert.StartsWith("Mantle itself", r.Shell.Page.RowMenu(r.Row(Draw)).Single(i => i.Do == "eff").Off);
        await r.Do("force", Draw);
        Assert.Equal("Not force closed: Mantle can't close itself here", r.Said(Draw));
        Assert.Equal((0, 0), (r.Count("taskmgr.close"), r.Count("taskmgr.endpid")));
    });
}
