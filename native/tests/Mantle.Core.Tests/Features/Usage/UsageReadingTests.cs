using System;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// The helper's usage.sample reply (the format in the header of sidecar/Usage.cs). Made-up apps only, no helper is asked.
public class UsageReadingTests
{
    const string Alpha = """{"pid":200,"ppid":60,"file":"alpha.exe","created":"2000","cpu":40000000,"session":1,"path":"C:\\Apps\\alpha.exe","desc":"Example App","windows":2}""";
    const string OnBattery = """{"ok":true,"present":true,"percent":50,"ac":false,"charging":false,"secondsLeft":3600,"reason":null,"capacity":{"remaining":50000,"full":90000,"rate":-12000}}""";

    static string Reply(string t = "1000", string procs = $"[{Alpha}]", string energy = """{"ok":true,"time":5000,"pkg":900,"cores":500,"gfx":100,"dram":null,"reason":null}""",
        string meter = """{"ok":true,"mw":11000,"reason":null}""", string gpu = """{"ok":true,"byPid":{"200":3000000},"reason":null}""", string battery = OnBattery) =>
        $$"""{"t":{{t}},"cpus":4,"idle":123,"procs":{{procs}},"selfPid":101,"parentPid":100,"energy":{{energy}},"meter":{{meter}},"gpu":{{gpu}},"battery":{{battery}},"ms":40,"cpuMs":15.6}""";

    static (PowerSample? Sample, string? Reason) Read(string json)
    {
        using var d = JsonDocument.Parse(json);
        return UsageReading.Read(d.RootElement);
    }
    static PowerSample Good(string json)
    {
        var (s, why) = Read(json);
        Assert.Null(why);
        return s!;
    }

    [Fact]
    public void A_full_reply_becomes_one_reading()
    {
        var s = Good(Reply());
        Assert.Equal((1000d, 4, 123L, 100), (s.T, s.Snap.Cpus, s.Snap.Idle, s.Snap.ParentPid));
        var p = Assert.Single(s.Snap.Procs);
        Assert.Equal((200, 60, "2000", "alpha.exe", @"C:\Apps\alpha.exe", "Example App"), (p.Pid, p.Ppid, p.Created, p.File, p.Path, p.Desc));
        Assert.Equal((1, 40_000_000L, 2), (p.Session, p.Cpu, p.Windows));
        Assert.Equal(new PowerEnergy(true, 5000, 900, 500, 100), s.Energy);
        Assert.Equal(new PowerMeter(true, 11_000), s.Meter);
        Assert.Equal((true, 3e6, null), (s.Gpu!.Ok, s.Gpu.ByPid[200], s.Gpu.Reason));
        Assert.Equal(new PowerBattery { Present = true, Percent = 50, Ac = false, SecondsLeft = 3600, Remaining = 50_000, Rate = -12_000 }, s.Battery);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("-1")]
    [InlineData("\"1000\"")]
    [InlineData("1e400")]
    [InlineData("253402300799999")]                                               // its local day could not end
    public void A_reading_without_a_usable_time_is_none_and_says_why(string t)
    {
        Assert.Equal((null, UsageReading.NoTime), Read(Reply(t)));
        foreach (string not in new[] { "{}", "null", "[]", "\"x\"" }) Assert.Equal((null, UsageReading.NoTime), Read(not));
    }

    [Fact]
    public void The_last_time_a_reading_may_have_still_has_a_day_everywhere()
    {
        long t = (long)Good(Reply(UsageReading.LastTime.ToString())).T;
        foreach (int hours in new[] { -14, 0, 14 })
            Assert.Equal(9999, new UsageDays(TimeZoneInfo.CreateCustomTimeZone("x", TimeSpan.FromHours(hours), "x", "x")).Wall(t).AddDays(1).Year);
    }

    [Fact]
    public void A_PC_without_a_battery_reads_as_one()
    {
        var b = Good(Reply(battery: """{"ok":true,"present":false,"percent":null,"ac":true,"charging":false,"secondsLeft":null,"reason":null,"capacity":null}""")).Battery!;
        Assert.Equal(new PowerBattery { Present = false, Ac = true }, b);
        Assert.Equal(("nobattery", UsageWords.NoBattery), (PowerShare.SourceOf(b), PowerShare.BatteryNow(b).Why));
    }

    [Fact]
    public void A_PC_without_the_energy_counters_says_so_in_the_helpers_words_or_in_ours()
    {
        var said = Good(Reply(energy: """{"ok":false,"time":null,"pkg":null,"cores":null,"gfx":null,"dram":null,"reason":"no such counter, asked by C:\\Apps\\alpha.exe"}"""));
        Assert.Equal(new PowerEnergy(false, null, null, Reason: "no such counter, asked by <a path>"), said.Energy);
        var silent = Good(Reply(energy: """{"ok":false,"reason":"  "}""", gpu: """{"ok":false,"byPid":{"200":5},"reason":""}""", battery: """{"ok":false}"""));
        Assert.Equal(new PowerEnergy(false, null, null, Reason: UsageWords.NoEnergy), silent.Energy);
        Assert.Equal((false, 0, UsageWords.NoGraphics), (silent.Gpu!.Ok, silent.Gpu.ByPid.Count, silent.Gpu.Reason));
        Assert.Equal(new PowerBattery { Ok = false, Reason = UsageWords.NoBatteryReading }, silent.Battery);
    }

    [Theory]
    [InlineData("""{"t":1000}""")]
    [InlineData("""{"t":1000,"cpus":null,"idle":"x","procs":null,"parentPid":1e30,"energy":null,"meter":[],"gpu":7,"battery":"x"}""")]
    [InlineData("""{"t":1000,"cpus":-4,"idle":-9,"procs":{"pid":1},"energy":{"ok":"true","pkg":1},"meter":{"ok":true},"gpu":{"ok":true,"byPid":[1]},"battery":{"ok":1,"capacity":4}}""")]
    [InlineData("""{"t":1000,"energy":{"ok":true,"pkg":-1},"meter":{"ok":true,"mw":2147483648},"gpu":{"ok":true},"battery":{"ok":null,"capacity":{"remaining":4294967295,"rate":-2147483648}}}""")]
    public void A_missing_or_odd_part_is_not_known_and_has_a_reason(string json)
    {
        var s = Good(json);
        Assert.Equal((0, -1L, 0, 0), (s.Snap.Cpus, s.Snap.Idle, s.Snap.ParentPid, s.Snap.Procs.Count));
        Assert.Equal((false, UsageWords.NoEnergy), (s.Energy!.Ok, s.Energy.Reason));
        Assert.False(s.Meter!.Ok);
        Assert.Equal((false, UsageWords.NoGraphics), (s.Gpu!.Ok, s.Gpu.Reason));
        Assert.Equal(new PowerBattery { Ok = false, Reason = UsageWords.NoBatteryReading }, s.Battery);
        var now = PowerShare.Now(s, s with { Snap = s.Snap with { T = 3000 } });
        Assert.Equal(("unknown", UsageWords.NoBatteryReading, UsageWords.NoEnergy), (now.Source, now.Total.Why, now.Chip.Why));
    }

    [Fact]
    public void A_battery_that_does_not_give_its_charge_has_a_reason_and_keeps_the_rest()
    {
        var b = Good(Reply(battery: """{"ok":true,"present":true,"percent":255,"ac":false,"charging":false,"secondsLeft":-1,"reason":null,"capacity":{"remaining":4294967295,"full":1,"rate":-2147483648}}""")).Battery!;
        Assert.Equal(new PowerBattery { Present = true, Ac = false, Reason = UsageWords.NoBatteryReading }, b);
    }

    [Fact]
    public void A_damaged_row_costs_only_itself()
    {
        var s = Good(Reply(procs: $$"""[{"file":"beta.exe"},{"pid":0,"file":"Idle"},{"pid":"7"},{"pid":1.0e12},null,5,{"pid":9,"cpu":-5,"file":4,"path":null,"title":"My letter"},{{Alpha}}]""",
            gpu: """{"ok":true,"byPid":{"x":1,"-3":1,"0":1," 8":1,"9":"1","99999999999":1,"\ud800":1,"200":7}}"""));
        Assert.Equal([9, 200], s.Snap.Procs.Select(p => p.Pid));
        var odd = s.Snap.Procs[0];
        Assert.Equal(("", "", null, 0L, null), (odd.Created, odd.File, odd.Path, odd.Cpu, odd.Title));
        Assert.Equal(7, Assert.Single(s.Gpu!.ByPid).Value);
    }

    [Fact]
    public void A_name_with_a_broken_character_keeps_its_app_and_all_the_others()
    {
        var s = Good(Reply(procs: $$"""[{"pid":9,"file":"be\ud800ta.exe","path":"C:\\Apps\\ud800\\be\ud800ta.exe","desc":"Half \udc00 \u00e9"},{{Alpha}}]""",
            energy: """{"ok":false,"reason":"broken \ud800 words","\ud800":1}"""));
        Assert.Equal(("be\ufffdta.exe", "C:\\Apps\\ud800\\be\ufffdta.exe", "Half \ufffd \u00e9"), (s.Snap.Procs[0].File, s.Snap.Procs[0].Path, s.Snap.Procs[0].Desc));
        Assert.Equal(200, s.Snap.Procs[1].Pid);
        Assert.Equal("broken \ufffd words", s.Energy!.Reason);
    }

    [Fact]
    public void Two_readings_in_a_row_become_the_power_view()
    {
        // 10 s apart: 10 W for the processor, 6 of it the cores, 2 the graphics; the battery gives 20 W. alpha 3/4 of the time, beta 1/4.
        static string At(int secs) => Reply((1_800_000_000_000 + secs * 1000).ToString(),
            $$"""[{"pid":200,"ppid":60,"file":"alpha.exe","created":"2000","cpu":{{secs * 3_000_000}},"session":1,"path":"C:\\Apps\\alpha.exe","desc":"Example App","windows":1},{"pid":300,"ppid":60,"file":"beta.exe","created":"3000","cpu":{{secs * 1_000_000}},"session":1,"path":"C:\\Apps\\beta.exe","desc":null,"windows":1}]""",
            $$"""{"ok":true,"time":{{secs * 1000}},"pkg":{{secs * 2_777_777_778L}},"cores":{{secs * 1_666_666_667L}},"gfx":{{secs * 555_555_556L}},"reason":null}""",
            """{"ok":true,"mw":20000,"reason":null}""", $$"""{"ok":true,"byPid":{"200":{{secs * 1_000_000}}},"reason":null}""");
        var r = PowerShare.Now(Good(At(5)), Good(At(15)), 100);
        Assert.Equal(("battery", "pc", 10_000d, 20_000L), (r.Source, r.ShareOf, r.WindowMs, r.Total.Mw!.Value));
        Assert.Equal(new PowerChip(10_000, 6000, 2000, null), r.Chip);
        Assert.Equal(new[] { ("alpha.exe", 6500L), ("beta.exe", 1500), ("windows", 0), ("chip-rest", 2000), ("pc-rest", 10_000) }, r.Rows.Select(x => (x.Key, x.Mw!.Value)));
        Assert.Equal("Example App", r.Rows[0].Name);
        Assert.Equal(1, r.Rows.Sum(x => x.Share ?? 0), 0.001);
        Assert.Empty(r.Notes);
    }
}
