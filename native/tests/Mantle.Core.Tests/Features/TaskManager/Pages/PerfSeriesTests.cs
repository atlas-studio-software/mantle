using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Pages;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

public class PerfSeriesTests
{
    static PerfSeries Taken() { var s = new PerfSeries(); s.TakePerf(PerfData.Perf().El()); s.TakeGpu(PerfData.Gpu().El()); return s; }

    [Fact]
    public void A_ring_keeps_the_last_60_with_the_newest_at_the_end_and_nothing_before_the_first()
    {
        var r = new PerfRing();
        Assert.False(r.Any);
        r.Push(1);
        Assert.Equal(60, r.ToArray().Length);
        Assert.Equal(1, r[59]);
        Assert.Null(r[58]);
        for (int i = 2; i <= 200; i++) r.Push(i);
        Assert.Equal(Enumerable.Range(141, 60).Select(i => (double?)i), r.ToArray());
        Assert.Equal(200, r.Top);
        r.Push(double.NaN);
        Assert.Null(r[59]);
    }

    [Fact]
    public void A_flat_line_that_stays_flat_is_the_same_picture()
    {
        var r = new PerfRing();
        for (int i = 0; i < 60; i++) r.Push(5);
        int v = r.Version;
        r.Push(5);
        Assert.Equal(v, r.Version);
        r.Push(6);
        Assert.NotEqual(v, r.Version);
    }

    [Fact]
    public void One_answer_is_one_point_in_every_graph()
    {
        var s = Taken();
        Assert.Equal(new double?[] { 23, 8, 66.3, 3, 1258291, 61440, 208000, 3300000, 12, 12 },
            new[] { s.Cpu.Hist, s.Cpu.Kernel, s.Mem.Hist, s.Disks[0].Active, s.Disks[0].Reads, s.Disks[0].Writes, s.Nets[0].Send, s.Nets[0].Receive, s.Gpus[0].Hist, s.Gpus[0].Engines[0].Hist }.Select(r => r[59]));
        Assert.Equal(8, s.Cpu.Cores.Count);
        Assert.All(s.Cpu.Cores, r => Assert.Null(r[58]));
        Assert.Equal(80, s.Cpu.Cores[7][59]);
    }

    [Fact]
    public void The_cpu_number_of_the_header_goes_before_the_answer()
    {
        var s = new PerfSeries();
        s.TakePerf(PerfData.Perf().El(), 41.5);
        Assert.Equal(41.5, s.Cpu.Hist[59]);
        Assert.Equal(41.5, s.Cpu.Num("pct"));
    }

    [Fact]
    public void A_device_that_goes_takes_its_history_with_it_and_starts_fresh_when_it_is_back()
    {
        var s = Taken();
        var without = PerfData.Perf();
        without["disks"]!.AsArray().RemoveAt(1);
        s.TakePerf(without.El());
        Assert.Equal(new[] { "0" }, s.Disks.Select(d => d.Id));
        s.TakePerf(PerfData.Perf().El());
        Assert.Null(s.Disks[1].Active[58]);
        Assert.Equal(3, s.Disks[0].Active[57]);
    }

    [Fact]
    public void A_list_that_is_missing_once_leaves_a_gap_and_says_why()
    {
        var s = Taken();
        var none = PerfData.Perf();
        none.AsObject().Remove("disks");
        none["why"] = new JsonObject { ["disks"] = "the counters are busy" };
        s.TakePerf(none.El());
        Assert.Empty(s.Disks);
        Assert.Equal("the counters are busy", s.DisksWhy);
        s.TakePerf(PerfData.Perf().El());
        Assert.Null(s.DisksWhy);
        Assert.Equal(new double?[] { 3, null, 3 }, s.Disks[0].Active.ToArray()[57..]);
    }

    [Fact]
    public void Another_number_of_processors_starts_their_graphs_again()
    {
        var s = Taken();
        var four = PerfData.Perf();
        four["cpu"]!["perCore"] = new JsonArray(1, 2, 3, 4);
        s.TakePerf(four.El());
        Assert.Equal(4, s.Cpu.Cores.Count);
        Assert.Null(s.Cpu.Cores[0][58]);
    }

    [Fact]
    public void Graphics_that_fail_once_keep_their_graphs_for_the_next_answer()
    {
        var s = Taken();
        s.NoGpus("the driver is starting again");
        Assert.Empty(s.Gpus);
        Assert.Equal("the driver is starting again", s.GpusWhy);
        s.TakeGpu(PerfData.Gpu().El());
        Assert.Equal(12, s.Gpus[0].Hist[58]);
        Assert.Null(s.GpusWhy);
    }

    [Fact]
    public void An_engine_keeps_its_line_when_the_order_changes()
    {
        var s = Taken();
        var g = PerfData.Gpu();
        var engines = g["gpus"]![0]!["engines"]!.AsArray();
        var first = engines[0]!; engines.RemoveAt(0); engines.Add(first);
        s.TakeGpu(g.El());
        Assert.Equal(12, s.Gpus[0].Engines.Single(e => e.Name == "3D").Hist[58]);
    }

    [Fact]
    public void Facts_that_are_still_being_read_say_so()
    {
        var s = new PerfSeries();
        var p = PerfData.Perf();
        p.AsObject().Remove("static");
        p["staticPending"] = true;
        s.TakePerf(p.El());
        Assert.Equal("still reading the hardware facts", s.Cpu.Why("baseGHz"));
        Assert.Null(s.Cpu.Num("baseGHz"));
    }

    [Fact]
    public void Wrong_shapes_do_not_throw()
    {
        foreach (var bad in new[] { "{}", "[]", "null", "3", """{"cpu":5,"mem":[],"disks":{},"nets":[1,{"id":null}],"static":"x","why":3}""", """{"gpus":[{},{"id":{}},{"id":7,"engines":5}]}""" })
        {
            var s = new PerfSeries();
            var e = System.Text.Json.JsonDocument.Parse(bad).RootElement;
            s.TakePerf(e); s.TakeGpu(e);
            foreach (var c in PerfSpec.Cards(s)) Assert.NotEmpty(PerfSpec.Pane(c, new(true, true, false)).Copy());
        }
    }
}
