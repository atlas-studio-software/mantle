using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

public class PerformancePageTests
{
    static void T(Func<ShellRig, PerformancePage, Task> body, Action<ShellRig>? first = null) => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time);
        r.Answer("taskmgr.perf", PerfData.Perf().ToJsonString());
        r.Answer("taskmgr.gpu", PerfData.Gpu().ToJsonString());
        first?.Invoke(r);
        r.Start(pages: new (string, Func<TaskPage>)[] { ("processes", () => new ListPage("Processes", 10)), ("performance", () => new PerformancePage()) });
        r.Shell.View(true, true, false);
        r.Shell.Open("performance");
        await r.Settle();
        await body(r, (PerformancePage)r.Shell.Page!);
        r.Shell.Close();
    });
    static async Task Do(ShellRig r, string id) { _ = r.Shell.PickAsync(id); await r.Settle(); }
    static string Labels(System.Collections.Generic.IEnumerable<MenuItem> m) => string.Join(", ", m.Where(i => i != MenuItem.Separator).Select(i => i.Label + (i.Checked == true ? "*" : "")));
    static PerfRing Cpu(PerformancePage p) => p.Series.Cpu.Hist;

    [Fact]
    public void It_opens_on_the_cpu_with_every_device_in_the_list() => T((r, p) =>
    {
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.Equal((false, "Search works on the list pages"), (r.Shell.CanSearch, r.Shell.SearchTip));
        Assert.Equal(new[] { "cpu", "mem", "disk:0", "disk:1", "net:w", "net:e", "gpu:g0", "npu:n0" }, p.Cards.Select(c => c.Key));
        Assert.Equal(("cpu", "CPU"), (p.Here!.Key, p.Pane!.Title));
        Assert.Empty(p.Missing);
        return Task.CompletedTask;
    });

    [Fact]
    public void One_point_for_each_answer_and_none_while_away_or_hidden() => T(async (r, p) =>
    {
        int points = Cpu(p).ToArray().Count(v => v is not null), sent = r.Count("taskmgr.perf");
        r.Shell.SetNote("x", "drawn again without an answer");
        Assert.Equal(points, Cpu(p).ToArray().Count(v => v is not null));
        for (int i = 0; i < 4; i++) await r.Pass(1000);
        int more = r.Count("taskmgr.perf") - sent;
        Assert.True(more >= 3, $"{more} answers");
        Assert.Equal(points + more, Cpu(p).ToArray().Count(v => v is not null));
        r.Shell.View(false, false, false);
        await r.Pass(1000);
        points = Cpu(p).ToArray().Count(v => v is not null); int gpu = r.Count("taskmgr.gpu");
        for (int i = 0; i < 5; i++) await r.Pass(1000);
        Assert.Equal(points, Cpu(p).ToArray().Count(v => v is not null));
        Assert.Equal(gpu, r.Count("taskmgr.gpu"));
    });

    [Fact]
    public void The_history_never_grows() => T(async (r, p) =>
    {
        for (int i = 0; i < 90; i++) await r.Pass(1000);
        Assert.Equal(60, Cpu(p).ToArray().Length);
        Assert.All(Cpu(p).ToArray(), v => Assert.NotNull(v));
    });

    [Fact]
    public void Up_down_home_and_end_choose_and_the_choice_is_kept() => T((r, p) =>
    {
        string At(string key) { Assert.True(p.Step(key)); return p.Here!.Title; }
        Assert.Equal(new[] { "Memory", "NPU 0", "NPU 0", "GPU 0", "CPU", "CPU" }, new[] { At("Down"), At("End"), At("Down"), At("Up"), At("Home"), At("Up") });
        Assert.False(p.Step("Left"));
        p.Select("mem");
        Assert.Equal("mem", (string?)r.Saved["perf.sel"]);
        Assert.Equal("Memory", p.Pane!.Title);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_chosen_device_that_goes_away_shows_the_cpu_and_is_back_when_it_is_back() => T(async (r, p) =>
    {
        Assert.Equal("disk:1", p.Here!.Key);
        var less = PerfData.Perf(); less["disks"]!.AsArray().RemoveAt(1);
        r.Answer("taskmgr.perf", less.ToJsonString());
        await r.Pass(1100);
        Assert.Equal("cpu", p.Here!.Key);
        r.Answer("taskmgr.perf", PerfData.Perf().ToJsonString());
        await r.Pass(1100);
        Assert.Equal("disk:1", p.Here!.Key);
    }, r => r.Saved["perf.sel"] = JsonValue.Create("disk:1"));

    [Fact]
    public void The_cpus_menu_and_what_it_does() => T(async (r, p) =>
    {
        Assert.Equal("Change graph to, Show kernel times, Graph summary view, View, Copy", Labels(p.GraphMenu()));
        Assert.Equal("Overall utilization*, Logical processors", Labels(p.GraphMenu()[0].Items!));
        Assert.Equal("CPU*, Memory, Disk 0 (C:), Disk 1 (D:), Wi-Fi, Ethernet, GPU 0, NPU 0", Labels(p.GraphMenu().Single(m => m.Label == "View").Items!));
        await Do(r, "cpu:logical");
        Assert.Equal(PerfShape.Cores, p.Pane!.Groups[0].Shape);
        await Do(r, "kernel");
        Assert.Equal("Change graph to, Show kernel times*, Graph summary view, View, Copy", Labels(p.GraphMenu()));
        Assert.Equal(2, p.Pane!.Groups[0].Graphs[0].Traces.Count);
        Assert.Equal(("logical", true), ((string?)r.Saved["perf.cpuGraph"], (bool)r.Saved["perf.kernel"]!));
        await Do(r, "view:mem");
        Assert.Equal("Graph summary view, View, Copy", Labels(p.GraphMenu()));
    });

    [Fact]
    public void The_graphics_menu_and_the_engine_of_each_place() => T(async (r, p) =>
    {
        Assert.Equal("Change graph to, Graph summary view, View, Copy", Labels(p.GraphMenu()));
        Assert.Equal("3D*, Copy, Video Encode, Video Decode, Compute", Labels(p.EngineMenu(0)));
        await Do(r, p.EngineMenu(0)[3].Do);
        Assert.Equal(new[] { "Video Decode", "Copy", "Video Encode", "Video Decode" }, p.Pane!.Groups[0].Graphs.Select(g => g.Left));
        Assert.Equal("""{"g0":["Video Decode","Copy","Video Encode","Video Decode"]}""", r.Saved["perf.gpuEng"].ToJsonString());
        await Do(r, "gpu:single");
        Assert.Equal("Video Decode", p.Pane!.Groups[0].Graphs.Single().Left);
        Assert.Empty(p.EngineMenu(1));
        await Do(r, p.EngineMenu(0)[4].Do);
        await Do(r, "gpu:multi");
        Assert.Equal(new[] { "Compute", "Copy", "Video Encode", "Video Decode" }, p.Pane!.Groups[0].Graphs.Select(g => g.Left));
    }, r => r.Saved["perf.sel"] = JsonValue.Create("gpu:g0"));

    [Fact]
    public void Saved_choices_are_there_again_and_broken_ones_are_the_defaults()
    {
        T((r, p) =>
        {
            Assert.True(p.HideGraphs);
            Assert.Equal("Compute", p.Pane!.Groups[0].Graphs.Single().Left);
            return Task.CompletedTask;
        }, r =>
        {
            r.Saved["perf.sel"] = JsonValue.Create("gpu:g0"); r.Saved["perf.hideGraphs"] = JsonValue.Create(true); r.Saved["perf.gpuGraph"] = JsonValue.Create("single");
            r.Saved["perf.gpuEng"] = JsonNode.Parse("""{"g0":["Compute"]}""")!;
        });
        T((r, p) => { Assert.Equal("cpu", p.Here!.Key); Assert.False(p.Alone); return Task.CompletedTask; }, r =>
        {
            foreach (var k in new[] { "sel", "hideGraphs", "gsv", "sumv", "kernel", "cpuGraph", "gpuGraph" }) r.Saved["perf." + k] = JsonNode.Parse("[1]")!;
            r.Saved["perf.gpuEng"] = JsonNode.Parse("""{"g0":[4,null],"x":3}""")!;
        });
    }

    [Fact]
    public void The_summary_views_fill_the_window_and_esc_leaves_them() => T(async (r, p) =>
    {
        var esc = new KeyPress("Escape", false, false, false);
        Assert.False(r.Shell.Alone);
        await Do(r, "gsv");
        Assert.True(r.Shell.Alone && p.GraphOnly);
        Assert.Contains("Graph summary view*", Labels(p.GraphMenu()));
        Assert.NotEqual(ShellAsk.None, r.Shell.Press(esc)); await r.Settle();
        Assert.False(r.Shell.Alone);
        Assert.False((bool)r.Saved["perf.gsv"]!);
        Assert.Equal("Hide graphs, Summary view, Copy", Labels(p.ListMenu()));
        await Do(r, "sumv");
        Assert.True(r.Shell.Alone && p.ListOnly);
        await Do(r, "gsv");
        Assert.True(p.GraphOnly && !p.ListOnly);
        r.Shell.Press(esc); await r.Settle();
        Assert.True(p.ListOnly);
        r.Shell.Press(esc); await r.Settle();
        Assert.False(r.Shell.Alone);
        await Do(r, "gsv");
        r.Shell.Go("processes"); await r.Settle();
        Assert.False(r.Shell.Alone);
    });

    [Fact]
    public void A_read_that_fails_says_why_in_place_of_the_graphs_and_the_first_numbers_take_its_place() => T(async (r, p) =>
    {
        Assert.Equal(StateKind.Failed, r.Shell.State.Kind);
        Assert.Contains("no counters", r.Shell.State.Text);
        r.Answer("taskmgr.perf", PerfData.Perf().ToJsonString());
        for (var i = 0; i < 3; i++) await r.Pass(1000);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
    }, r => r.Fail("taskmgr.perf", "no counters"));

    [Fact]
    public void A_summary_view_waits_for_the_first_numbers() => T((r, p) =>
    {
        Assert.False(r.Shell.Alone);
        Assert.NotEqual(StateKind.Ready, r.Shell.State.Kind);
        return Task.CompletedTask;
    }, r => { r.Saved["perf.gsv"] = JsonValue.Create(true); r.Fail("taskmgr.perf", "no counters"); });

    [Fact]
    public void Ctrl_c_copies_the_shown_device_and_a_no_says_why() => T(async (r, p) =>
    {
        Assert.NotEqual(ShellAsk.None, r.Shell.Press(new KeyPress("C", true, false, false))); await r.Settle();
        Assert.Equal((Outside.Copy, p.Pane!.Copy()), r.Opened.Single());
        r.OpenWhy = "Another app is using the clipboard";
        await Do(r, "copy");
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("Nothing was copied: Another app is using the clipboard"));
        r.OpenWhy = null;
        await Do(r, "copy");
        Assert.DoesNotContain(r.Shell.Notes, n => n.Text.Contains("copied"));
    });

    [Fact]
    public void Before_the_numbers_there_is_nothing_to_copy() => T(async (r, p) =>
    {
        await Do(r, "copy");
        Assert.Empty(r.Opened);
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("the performance numbers have not arrived yet"));
    }, r => r.Fail("taskmgr.perf", "no counters"));

    [Fact]
    public void Resource_monitor_is_windows_own_and_a_no_says_why() => T(async (r, p) =>
    {
        Assert.Equal(new[] { "Open Resource Monitor", "Copy", "Graph summary view" }, p.Commands.Select(c => c.Label));
        await Do(r, "resmon");
        Assert.Equal(Outside.Run, r.Opened.Single().What);
        Assert.EndsWith(@"\System32\resmon.exe", r.Opened[0].Arg, StringComparison.OrdinalIgnoreCase);
        r.OpenWhy = "Windows could not find it";
        await Do(r, "resmon");
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("Resource Monitor did not open: Windows could not find it"));
    });

    [Fact]
    public void A_read_that_fails_later_keeps_the_graphs_and_says_why() => T(async (r, p) =>
    {
        r.Fail("taskmgr.perf", "the counters stopped");
        for (int i = 0; i < 4; i++) await r.Pass(1500);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.NotNull(p.Pane);
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("the counters stopped"));
        r.Answer("taskmgr.perf", PerfData.Perf().ToJsonString());
        for (int i = 0; i < 12; i++) await r.Pass(1500);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Text.Contains("the counters stopped"));
    });

    [Fact]
    public void Graphics_that_cannot_be_read_are_a_line_under_the_list() => T((r, p) =>
    {
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.Equal("GPU", p.Missing.Single().What);
        Assert.Contains("no graphics counters", p.Missing[0].Why);
        Assert.DoesNotContain(p.Cards, c => c.Kind == PerfKind.Gpu);
        return Task.CompletedTask;
    }, r => r.Fail("taskmgr.gpu", "no graphics counters"));
}
