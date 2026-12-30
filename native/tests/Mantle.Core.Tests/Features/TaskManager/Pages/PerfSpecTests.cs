using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

public class PerfSpecTests
{
    static PerfSeries Taken(Action<JsonNode>? perf = null, Action<JsonNode>? gpu = null)
    {
        var (p, g, s) = (PerfData.Perf(), PerfData.Gpu(), new PerfSeries());
        perf?.Invoke(p); gpu?.Invoke(g);
        s.TakePerf(p.El()); s.TakeGpu(g.El());
        return s;
    }
    static PerfPane Pane(PerfSeries s, string key, PerfChoices? choices = null) => PerfSpec.Pane(PerfSpec.Cards(s).Single(c => c.Key == key), choices ?? new());
    static string Big(PerfPane p) => string.Join(" / ", p.Big.SelectMany(r => r).Select(x => $"{x.Label} {x.Value.Show}"));
    static string Facts(PerfPane p) => string.Join(" / ", p.Facts.Select(x => $"{x.Label} {x.Value.Show}"));
    static string Graph(PerfGraph g) => $"{g.Left} {g.Right?.Show}{string.Concat(g.Asides.Select(a => $" ({a.Words})"))}";

    [Fact]
    public void The_cards_stand_in_windows_order_with_their_live_lines()
    {
        Assert.Equal(new[]
        {
            "CPU: 23%\u20022.83 GHz", "Memory: 10.6/16.0 GB (66%)", "Disk 0 (C:): SSD (NVMe), 3%", "Disk 1 (D:): HDD, 0%",
            "Wi-Fi: Wi-Fi, S: 0.2 R: 3.3 Mbps", "Ethernet: Ethernet, Not connected", "GPU 0: Contoso Graphics, 12%", "NPU 0: Contoso Neural, 4%",
        }, PerfSpec.Cards(Taken()).Select(c => $"{c.Title}: {string.Join(", ", c.Lines.Select(l => l.Show))}"));
    }

    [Fact]
    public void A_cards_small_graph_is_its_use_and_a_networks_is_both_ways()
    {
        var cards = PerfSpec.Cards(Taken());
        Assert.All(cards.Where(c => c.Kind != PerfKind.Network), c => { Assert.True(c.Spark.Single().Fill); Assert.Equal(100, c.Spark[0].Max); });
        var net = cards.Single(c => c.Title == "Wi-Fi").Spark;
        Assert.Equal((PerfInk.Main, true, 3300000d), (net[0].Ink, net[0].Fill, net[0].Max));
        Assert.Equal((PerfInk.Second, false), (net[1].Ink, net[1].Fill));
    }

    [Fact]
    public void An_npu_in_the_middle_of_the_list_comes_last_and_is_never_a_gpu()
    {
        var s = Taken(gpu: g => { var all = g["gpus"]!.AsArray(); var npu = all[1]!; all.RemoveAt(1); npu.AsObject().Remove("index"); all.Insert(0, npu); });
        Assert.Equal(new[] { "GPU 0", "NPU 0" }, PerfSpec.Cards(s).TakeLast(2).Select(c => c.Title));
    }

    [Fact]
    public void Cpu()
    {
        var p = Pane(Taken(), "cpu");
        Assert.Equal(("CPU", "Contoso Core 8"), (p.Title, p.Model.Show));
        Assert.Equal("% Utilization 100%", Graph(p.Groups.Single().Graphs.Single()));
        Assert.True(p.Groups[0].Graphs[0].Foot);
        Assert.Equal("Utilization 23% / Speed 2.83 GHz / Processes 301 / Threads 4011 / Handles 151234 / Up time 1:02:03:04", Big(p));
        Assert.Equal("Base speed: 1.20 GHz / Sockets: 1 / Cores: 6 / Logical processors: 8 / Virtualization: Enabled / L1 cache: 544 KB / L2 cache: 4.5 MB / L3 cache: 10.0 MB", Facts(p));
    }

    [Fact]
    public void The_full_read_asks_for_the_processors_as_the_helper_reads_it()
    {
        // the helper takes "cores" as true or false only: a word is read as false, and no processor comes
        var a = PageRead.FullPerf.Args!(true)!;
        Assert.Equal((JsonValueKind.True, JsonValueKind.True), (a["full"]!.GetValueKind(), a["cores"]!.GetValueKind()));
    }

    [Fact]
    public void Logical_processors_are_a_graph_each_with_their_kernel_time()
    {
        var g = Pane(Taken(), "cpu", new(true, true)).Groups.Single();
        Assert.Equal((PerfShape.Cores, 4, "% Utilization over 60 seconds", "100%"), (g.Shape, g.Columns, g.Left, g.Right));
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"CPU {i}"), g.Graphs.Select(x => x.Tip));
        Assert.All(g.Graphs, x => Assert.Equal(new[] { PerfInk.Main, PerfInk.Kernel }, x.Traces.Select(t => t.Ink)));
        Assert.Equal(new[] { 1, 2, 4, 4, 4, 5, 8 }, new[] { 1, 2, 4, 8, 16, 20, 64 }.Select(PerfSpec.CoreColumns));
    }

    [Fact]
    public void What_the_cpu_graph_cannot_show_is_said_over_it()
    {
        var noKernelEach = Taken(p => p["cpu"]!.AsObject().Remove("perCoreKernel"));
        Assert.Equal("kernel times: whole CPU only", Pane(noKernelEach, "cpu", new(true, true)).Groups[0].Asides.Single().Words);
        var noCores = Taken(p => p["cpu"]!.AsObject().Remove("perCore"));
        Assert.Equal("% Utilization 100% (logical processors not reported)", Graph(Pane(noCores, "cpu", new(true)).Groups[0].Graphs[0]));
        // the pane is made again only when its shape changes, so what is said over a graph is part of the shape
        Assert.NotEqual(Pane(noCores, "cpu", new(false)).Shape, Pane(noCores, "cpu", new(true)).Shape);
        Assert.NotEqual(Pane(noKernelEach, "cpu", new(true)).Shape, Pane(noKernelEach, "cpu", new(true, true)).Shape);
        var noKernel = Taken(p => p["cpu"]!.AsObject().Remove("kernelPct"));
        Assert.Equal("% Utilization 100% (kernel times not reported)", Graph(Pane(noKernel, "cpu", new(false, true)).Groups[0].Graphs[0]));
        Assert.Equal(new[] { "m", "k" }, Pane(Taken(), "cpu", new(false, true)).Groups[0].Graphs[0].Traces.Select(t => t.Id));
    }

    [Fact]
    public void Memory()
    {
        var p = Pane(Taken(), "mem");
        Assert.Equal(("Memory", "16.0 GB"), (p.Title, p.Model.Show));
        Assert.Equal("Memory usage 16.0 GB", Graph(p.Groups.Single().Graphs.Single()));
        Assert.Equal("In use (Compressed) 10.6 GB (402 MB) / Available 5.4 GB / Committed 14.0/18.0 GB / Cached 5.0 GB / Paged pool 700 MB / Non-paged pool 500 MB", Big(p));
        Assert.Equal("Speed: 4267 MT/s / Slots used: 2 of 2 / Form factor: SODIMM / Hardware reserved: 200 MB", Facts(p));
        Assert.Equal(new[] { "In use (10.4 GB)", "Modified (205 MB)", "Standby (4.7 GB)", "Free (717 MB)" }, p.Split!.Parts.Select(x => x.Tip.Split('\n')[0]));
        Assert.Equal(1, p.Split.Parts.Sum(x => x.Share), 6);
        Assert.True(p.Split.Parts[0].Share > p.Split.Parts[2].Share && p.Split.Parts[2].Share > p.Split.Parts[3].Share);
    }

    [Fact]
    public void A_part_of_the_memory_that_was_not_said_is_a_dash_and_not_0_MB()
    {
        var s = new PerfSeries();
        var said = PerfData.Perf();
        Assert.True(said["mem"]!["composition"]!.AsObject().Remove("modified"));
        s.TakePerf(said.El());
        Assert.Equal(new[] { "In use (10.4 GB)", "Modified (\u2014)", "Standby (4.7 GB)", "Free (717 MB)" }, Pane(s, "mem").Split!.Parts.Select(x => x.Tip.Split('\n')[0]));
    }

    [Fact]
    public void Disk()
    {
        var p = Pane(Taken(), "disk:0");
        Assert.Equal(("Disk 0 (C:)", "Contoso SSD 512"), (p.Title, p.Model.Show));
        Assert.Equal(new[] { "Active time 100%", "Disk transfer rate 5 MB/s" }, p.Groups.Select(g => Graph(g.Graphs[0])));
        Assert.Equal(new[] { true, false }, p.Groups[1].Graphs[0].Traces.Select(t => t.Fill));
        Assert.Equal("Active time 3% / Average response time 0.4 ms / Read speed 1.2 MB/s / Write speed 60 KB/s", Big(p));
        Assert.Equal(new PerfInk?[] { null, null, PerfInk.Main, PerfInk.Second }, p.Big.SelectMany(r => r).Select(b => b.Line));
        Assert.Equal("Capacity: 477 GB / Formatted: 476 GB / System disk: Yes / Page file: Yes / Type: SSD (NVMe)", Facts(p));
        Assert.StartsWith("Capacity: 1.8 TB", Facts(Pane(Taken(), "disk:1")));
    }

    [Fact]
    public void Network()
    {
        var p = Pane(Taken(), "net:w");
        Assert.Equal("Throughput 5 Mbps", Graph(p.Groups.Single().Graphs.Single()));
        Assert.Equal("Send 208 Kbps / Receive 3.3 Mbps", Big(p));
        Assert.Equal("Adapter name: Wi-Fi / SSID: Home / Connection type: 802.11ax / IPv4 address: 192.0.2.10 / IPv6 address: 2001:db8::10 / Signal strength: 3 of 4 bars (62%)", Facts(p));
        Assert.Equal(3, p.Facts[^1].Value.Bars);
        var wire = Pane(Taken(), "net:e");
        Assert.Equal("Throughput 100 Kbps (not connected)", Graph(wire.Groups[0].Graphs[0]));
        Assert.DoesNotContain(wire.Facts, f => f.Label is "SSID:" or "Signal strength:");
        Assert.Equal("The cable is not plugged in", wire.Facts.Single(f => f.Label == "IPv4 address:").Value.Tip);
    }

    [Fact]
    public void Gpu_and_npu()
    {
        var p = Pane(Taken(), "gpu:g0");
        Assert.Equal((PerfShape.Quad, 2), (p.Groups[0].Shape, p.Groups[0].Columns));
        Assert.Equal(new[] { "3D 12%", "Copy 1%", "Video Encode 0%", "Video Decode 5%", "Dedicated GPU memory usage 128 MB", "Shared GPU memory usage 7.9 GB" }, p.Groups.SelectMany(g => g.Graphs).Select(Graph));
        Assert.Equal("Utilization 12% / Dedicated GPU memory 100/128 MB / GPU Memory 1.2/8.0 GB / Shared GPU memory 1.1/7.9 GB", Big(p));
        Assert.Equal("Driver version: 1.2.3 / Driver date: 3/9/2026 / DirectX version: 12 (FL 12.1) / Physical location: PCI bus 0, device 2, function 0 / Hardware reserved memory: 0 MB", Facts(p));
        Assert.Equal(PerfShape.One, Pane(Taken(), "gpu:g0", new(SingleEngine: true)).Groups[0].Shape);
        var none = Pane(Taken(gpu: g => g["gpus"]![0]!.AsObject().Remove("engines")), "gpu:g0");
        Assert.Equal("% Utilization 100% (engines not reported)", Graph(none.Groups[0].Graphs.Single()));
        var npu = Pane(Taken(), "npu:n0");
        Assert.Equal("Utilization 4% / Shared memory 0.1/7.9 GB", Big(npu));
        Assert.Equal("Driver version: 9.9 / Driver date: 1/31/2026 / Physical location: PCI bus 0, device 11", Facts(npu));
    }

    [Fact]
    public void What_windows_did_not_say_is_a_dash_with_the_reason_in_every_pane()
    {
        var s = new PerfSeries();
        s.TakePerf(JsonNode.Parse("""{"cpu":{},"mem":{},"static":{"cpu":{},"mem":{}},"disks":[{"id":"0"}],"nets":[{"id":"w","kind":"Wi-Fi"}]}""")!.El());
        s.TakeGpu(JsonNode.Parse("""{"gpus":[{"id":"g"},{"id":"n","kind":"npu"}]}""")!.El());
        foreach (var c in PerfSpec.Cards(s))
        {
            var p = PerfSpec.Pane(c, new());
            var words = p.Facts.Select(f => (f.Label, f.Value)).Concat(p.Big.SelectMany(r => r).Select(b => (b.Label, b.Value))).Where(x => x.Label != "Adapter name:").ToArray();
            Assert.All(words, w => { Assert.StartsWith(PerfWord.Dash, w.Value.Show); Assert.True(w.Value.Tip!.Length > 12, w.Label); });
            Assert.DoesNotContain("NaN", p.Copy());
        }
        Assert.Equal("Windows did not report the memory speed", Pane(s, "mem").Facts[0].Value.Tip);
        Assert.Equal("No network name (not connected to Wi-Fi, or Windows did not say)", Pane(s, "net:w").Facts.Single(f => f.Label == "SSID:").Value.Tip);
        Assert.Empty(Pane(s, "mem").Split!.Parts);
        Assert.Equal("Windows did not report how memory is split (in use, modified, standby, free)", Pane(s, "mem").Split!.Why);
        Assert.Single(PerfSpec.Cards(s).Single(c => c.Kind == PerfKind.Disk).Lines);
    }

    [Fact]
    public void The_shape_changes_with_the_parts_and_never_with_the_numbers()
    {
        var s = Taken();
        string was = Pane(s, "disk:0").Shape;
        var p = PerfData.Perf();
        p["disks"]![0]!["readBps"] = 900e6; p["disks"]![0]!["model"] = null;
        s.TakePerf(p.El());
        Assert.Equal(was, Pane(s, "disk:0").Shape);
        Assert.Equal("Disk transfer rate 1 GB/s", Graph(Pane(s, "disk:0").Groups[1].Graphs[0]));
        Assert.NotEqual(Pane(s, "cpu").Shape, Pane(s, "cpu", new(true)).Shape);
        Assert.NotEqual(Pane(s, "gpu:g0").Shape, Pane(s, "gpu:g0", new(SingleEngine: true)).Shape);
    }

    [Theory]
    [InlineData(0, "100 KB/s")] [InlineData(102400, "100 KB/s")] [InlineData(102401, "500 KB/s")] [InlineData(600000, "1 MB/s")] [InlineData(60e6, "100 MB/s")] [InlineData(2e9, "5 GB/s")]
    public void The_disk_scale_is_the_smallest_step_that_holds_the_minute(double top, string label)
    {
        var r = new PerfRing(); r.Push(top); r.Push(0);
        Assert.Equal(label, PerfUnits.DiskLabel(PerfUnits.DiskTop(r)));
    }

    [Theory]
    [InlineData(0, "100 Kbps")] [InlineData(1e5 + 1, "500 Kbps")] [InlineData(7e5, "1 Mbps")] [InlineData(3e8, "500 Mbps")] [InlineData(6e10, "100 Gbps")]
    public void The_network_scale_too(double top, string label)
    {
        var r = new PerfRing(); r.Push(top);
        Assert.Equal(label, PerfUnits.NetLabel(PerfUnits.NetTop(r, new PerfRing())));
    }

    [Fact]
    public void Copy_is_the_text_windows_gives()
    {
        string cpu = Pane(Taken(), "cpu").Copy();
        Assert.StartsWith("CPU\r\n\r\n\tContoso Core 8\r\n\r\n\tBase speed:\t1.20 GHz\r\n", cpu);
        Assert.Contains("\tL3 cache:\t10.0 MB\r\n\r\n\tUtilization\t23%\r\n", cpu);
        Assert.EndsWith("\tUp time\t1:02:03:04\r\n", cpu);
        Assert.Contains("\tIn use (Compressed)\t10.6 GB (402 MB)\r\n", Pane(Taken(), "mem").Copy());
    }
}
