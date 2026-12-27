using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Pages;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// The cases of Electron's _taskmgr-details.test.js, one by one.
public sealed class DetailsRowTests
{
    private const string One = """
        {"pid":100,"created":"133000000000000000","name":"app.exe","cpuTime100ns":10000000,"ws":1000,"wsPeak":2000,"privateWs":600,"sharedWs":400,"commit":700,
         "pageFaults":50,"handles":20,"threads":3,"osContext":"Windows 10","platform":"64 bit","arch":"x64","uacVirt":"Disabled","dep":"Enabled","enterprise":"Personal",
         "powerThrottling":"Allowed","shadowStack":"Compatible modules only","user":"alex","userFull":"PC\\alex","packageName":"","elevated":false}
        """;

    private static DetailsSample From(double t, DetailsSample? before, string more = "{}", int cpus = 4)
    {
        var o = JsonNode.Parse(One)!.AsObject();
        foreach (var (k, v) in JsonNode.Parse(more)!.AsObject()) o[k] = v?.DeepClone();
        using var d = JsonDocument.Parse($$"""{"t":{{t}},"cpus":{{cpus}},"rows":[{{o.ToJsonString()}}]}""");
        return DetailsSample.From(d.RootElement, before);
    }

    [Theory]   // 100 ns of CPU time against the time gone by, on four processors
    [InlineData(20000000, 2000, 25.0)]      // one whole processor of four
    [InlineData(12000000, 2000, 5.0)]
    [InlineData(10000000, 2000, 0.0)]
    [InlineData(990000000, 2000, 100.0)]    // never past the whole machine
    [InlineData(5000000, 2000, 0.0)]        // and never under nothing
    [InlineData(20000000, 1000, null)]      // no time went by: no number, not infinity
    [InlineData(20000000, 900, null)]
    public void Cpu_is_the_share_of_the_whole_machine_since_the_last_sample(long time, double t, double? want)
        => Assert.Equal(want, From(t, From(1000, null), $$"""{"cpuTime100ns":{{time}}}""").Rows[0].Cpu);

    [Fact]
    public void The_first_sample_has_no_cpu_and_no_changes_and_the_next_one_has()
    {
        var a = From(1000, null);
        Assert.Equal((null, null, null), (a.Rows[0].Cpu, a.Rows[0].WsDelta, a.Rows[0].PfDelta));
        Assert.Equal((1.0, 600.0, "100|133000000000000000"), (a.Rows[0].CpuSeconds, a.Rows[0].PrivateWs, a.Rows[0].Key));
        var b = From(2000, a, """{"ws":1500,"pageFaults":65}""");
        Assert.Equal((500.0, 15.0), (b.Rows[0].WsDelta, b.Rows[0].PfDelta));
        Assert.Equal((0.0, 0.0), (From(3000, b, """{"ws":1500,"pageFaults":65}""").Rows[0].WsDelta, From(3000, b, """{"ws":1500,"pageFaults":65}""").Rows[0].PfDelta));
    }

    [Fact]
    public void A_number_Windows_gave_to_another_program_starts_fresh()
    {
        var r = From(2000, From(1000, null), """{"created":"133000000009999999","cpuTime100ns":90000000,"ws":9000}""").Rows[0];
        Assert.Equal((null, null, null), (r.Cpu, r.WsDelta, r.PfDelta));
    }

    [Theory]
    [InlineData("""{"t":1,"cpus":4,"rows":[]}""")]
    [InlineData("""{"t":1}""")]
    [InlineData("""{"rows":[{"name":"no number"},5,null]}""")]
    public void An_answer_without_rows_is_an_empty_list(string json)
    {
        using var d = JsonDocument.Parse(json);
        Assert.Empty(DetailsSample.From(d.RootElement, null).Rows);
    }

    [Fact]
    public void The_user_is_the_short_name_or_the_full_one_and_never_made_up()
    {
        var r = From(1, null).Rows[0];
        Assert.Equal(("alex", @"PC\alex"), (r.UserAs(false), r.UserAs(true)));
        r = From(1, null, """{"user":null,"userFull":null}""").Rows[0];
        Assert.Equal((null, null), (r.UserAs(false), r.UserAs(true)));
        Assert.Equal("alex", From(1, null, """{"userFull":null}""").Rows[0].UserAs(true));
    }

    [Fact]
    public void No_package_and_a_false_are_not_the_same_as_not_read()
    {
        var r = From(1, null).Rows[0];
        Assert.Equal((null, false), (r.PackageName, r.Elevated));     // the sample row has an empty package name
        Assert.Null(From(1, null, """{"elevated":null}""").Rows[0].Elevated);
    }

    [Fact]
    public void What_an_ordinary_Mantle_may_not_read_is_nothing_and_says_why()
    {
        var r = From(1, null, """
            {"user":null,"userFull":null,"path":null,"cmdline":null,"arch":null,"elevated":null,"userObjects":null,"needsAdmin":true,
             "why":"Windows needs an administrator to read this one","unread":["user","path","cmdline","arch","elevated","userObjects"]}
            """).Rows[0];
        Assert.True(r.NeedsAdmin);
        Assert.Equal("Windows needs an administrator to read this one", r.Why);
        Assert.Equal(6, r.Unread.Count);
        Assert.All(new object?[] { r.User, r.Path, r.Cmdline, r.Arch, r.Elevated, r.UserObjects }, Assert.Null);
        // the counters come from the list of processes, which everybody may read
        Assert.Equal((1000.0, 20.0, 3.0), (r.Ws, r.Handles, r.Threads));
    }
}
