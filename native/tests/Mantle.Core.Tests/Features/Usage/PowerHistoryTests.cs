using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// Stored power use, with the checks of lib/features/_usage-core.test.js (buckets, and privacy's migration). Made-up apps only.
public class PowerHistoryTests
{
    static readonly UsageDays Days = UsageDaysTests.East;
    static long T(int d, int h, int m = 0, int s = 0) => Days.Ms(new DateTime(2026, 11, d, h, m, s));
    static (PowerBucket? Bucket, bool Mended) Parse(string json) { using var d = JsonDocument.Parse(json); return PowerBucket.Parse(d.RootElement); }

    static PowerSample At(long t, double secs, PowerBattery b) => PowerShareTests.Sample(t, secs) with { Battery = b };
    static readonly PowerBattery Battery = PowerShareTests.Draining, Mains = PowerShareTests.OnMains;
    /// 10:00 -> 10:05 on battery, 1000 mWh less at the end.
    static PowerBucket Five(PowerBetween? o) =>
        PowerHistory.MakeBucket(At(T(18, 10), 0, Battery), At(T(18, 10, 5), 300, Battery with { Remaining = 49_000 }), o).Bucket!;

    static PowerBucket B(long t) => new(t, 300) {
        Pkg = 8000, Cores = 5000, Gfx = 1000, Rest = 2000, Total = 12_000, TotalHow = "capacity", Ac = false, Pct = 50, PerApp = true,
        Apps = [new("beta.exe", "Example App", 4000, 0.6), new("game.exe", "Game", 1500, 0.3), new("windows", "Windows", 500, 0.1)],
    };
    static PowerBucket[] List() => [B(T(17, 9)), B(T(18, 10)), B(T(18, 10, 5)), B(T(18, 10, 57, 30)), B(T(18, 11, 10)) with { Total = null, TotalHow = null, Ac = true }];
    static readonly long Noon = T(18, 11, 30);
    static PowerHistoryView View(IEnumerable<PowerBucket> list, bool today = true, Dictionary<string, string>? live = null) => PowerHistory.View(list, today, Noon, Days, live);
    static PowerHistoryRow Row(PowerHistoryView v, string key) => v.Rows.Single(r => r.Key == key);
    static void SumsToOne(PowerHistoryView v) => Assert.Equal(1, v.Rows.Sum(r => r.Share ?? 0), 0.001);

    [Fact]
    public void Privacy_with_Screen_time_off_a_bucket_names_no_app()
    {
        foreach (var o in new PowerBetween?[] { null, new(), new(PerApp: false) }) {
            var b = Five(o);
            Assert.False(b.PerApp);
            Assert.Empty(b.Apps);
            Assert.Equal((12_000d, 10_000d, 6000d, 2000d, 2000d), (b.Total!.Value, b.Pkg!.Value, b.Cores!.Value, b.Gfx!.Value, b.Rest!.Value));
            Assert.Equal($$"""{"t":{{T(18, 10)}},"dur":300,"pkg":10000,"cores":6000,"gfx":2000,"rest":2000,"total":12000,"totalHow":"capacity","ac":false,"pct":50,"perApp":false,"apps":[]}""", b.ToJson());
        }
    }

    [Fact]
    public void With_Screen_time_on_a_bucket_keeps_its_apps_by_exe_name_only()
    {
        var b = Five(new(PerApp: true));
        Assert.Equal((12_000d, "capacity", 300d, (double)T(18, 10), false, 50d), (b.Total!.Value, b.TotalHow, b.Dur, b.T, b.Ac!.Value, b.Pct!.Value));
        Assert.Equal(new PowerBucketApp("beta.exe", "Example App", 5100, 0.6), b.Apps[0]);
        Assert.Equal(new PowerBucketApp("windows", "Windows", 600, 0.1), b.Apps[^1]);
        Assert.Equal(["beta.exe", "alpha.exe", "windows"], b.Apps.Select(a => a.Key));          // an app that used nothing has no row
        Assert.DoesNotContain("Apps\\", b.ToJson());
        Assert.Contains("\"apps\":[[\"beta.exe\",\"Example App\",5100,0.6],", b.ToJson());
        var back = Parse(b.ToJson());
        Assert.False(back.Mended);
        Assert.Equal(b.ToJson(), back.Bucket!.ToJson());
        Assert.DoesNotContain("beta", b.ToString() + b.Apps[0]);                                 // nor in a log line
    }

    [Fact]
    public void Ten_apps_are_stored_at_most_and_the_Windows_row()
    {
        var b = PowerHistory.MakeBucket(PowerShareTests.Sample(T(18, 10), 0, 12), PowerShareTests.Sample(T(18, 10, 5), 300, 12), new(PerApp: true)).Bucket!;
        Assert.Equal(11, b.Apps.Count);
        Assert.Equal("windows", b.Apps[^1].Key);
    }

    [Fact]
    public void The_total_comes_from_the_charge_used_else_from_the_rates_else_it_is_not_known()
    {
        var b = PowerHistory.MakeBucket(At(T(18, 10), 0, Battery with { Rate = -11_000 }), At(T(18, 10, 5), 300, Battery with { Rate = -13_000 }), new(Rates: [-12_000, 400])).Bucket!;
        Assert.Equal((12_000d, "rate"), (b.Total!.Value, b.TotalHow));
        b = PowerHistory.MakeBucket(At(T(18, 10), 0, Battery), At(T(18, 10, 5), 300, Battery with { Remaining = 49_000, Rate = -9000 }), new(AcFlip: true)).Bucket!;
        Assert.Equal((10_500d, "rate"), (b.Total!.Value, b.TotalHow));                           // the charger came and went: not the charge
        b = PowerHistory.MakeBucket(At(T(18, 10), 0, Battery with { Rate = null }), At(T(18, 10, 5), 300, Battery with { Rate = 0 })).Bucket!;
        Assert.Equal((null, null, false), (b.Total, b.TotalHow, b.Ac));
        b = PowerHistory.MakeBucket(At(T(18, 10), 0, Mains), At(T(18, 10, 5), 300, Mains)).Bucket!;
        Assert.Equal((null, null, true), (b.Total, b.TotalHow, b.Ac));
        Assert.Equal(10_000, b.Pkg);
    }

    [Fact]
    public void Readings_that_cannot_make_a_bucket_say_why()
    {
        static string? Gap(PowerSample? a, PowerSample? b, PowerBetween? o = null) { var r = PowerHistory.MakeBucket(a, b, o); Assert.Null(r.Bucket); return r.Gap; }
        var first = At(T(18, 10), 0, Mains);
        Assert.Equal("there is no earlier reading", Gap(null, first));
        Assert.Equal("the readings are 480 s apart, not about 5 minutes", Gap(first, At(T(18, 10, 8), 480, Mains)));
        Assert.Equal("the readings are 30 s apart, not about 5 minutes", Gap(first, At(T(18, 10, 0, 30), 30, Mains)));
        Assert.Equal("the PC slept in between", Gap(first, At(T(18, 10, 5), 300, Mains), new(Slept: true)));
        Assert.Equal("the energy meter restarted", Gap(At(T(18, 10), 900, Mains), At(T(18, 10, 5), 300, Mains)));
        Assert.Equal("the charger was plugged in", Gap(At(T(18, 10), 0, Battery with { Remaining = 40_000 }), At(T(18, 10, 5), 300, Mains with { Remaining = 41_000 })));
    }

    [Theory]
    [InlineData("""{"t":1,"dur":300,"apps":[]}""", true)]
    [InlineData("""{"t":"x","dur":300,"apps":[]}""", false)]
    [InlineData("""{"t":1,"dur":0,"apps":[]}""", false)]
    [InlineData("""{"t":1,"dur":300}""", false)]
    [InlineData("null", false)]
    public void A_line_that_is_not_a_bucket_is_refused(string json, bool ok) => Assert.Equal(ok, Parse(json).Bucket != null);

    [Theory]
    [InlineData("", 0, true)]                       // from before the per-app rule
    [InlineData("\"perApp\":false,", 0, true)]      // says off but names an app
    [InlineData("\"perApp\":\"yes\",", 0, true)]
    [InlineData("\"perApp\":true,", 2, true)]       // kept; the path key becomes the exe name
    public void Privacy_an_old_line_loses_its_apps_or_its_paths(string perApp, int rows, bool mended)
    {
        var r = Parse("{\"t\":1,\"dur\":300," + perApp + """ "pkg":7,"apps":[["d:\\example person\\z.exe","Z",5,0.5],["windows","Windows",1,0.1]]}""");
        Assert.Equal(mended, r.Mended);
        Assert.Equal(rows, r.Bucket!.Apps.Count);
        Assert.Equal(7, r.Bucket.Pkg);
        string json = r.Bucket.ToJson();
        Assert.DoesNotContain("erson", json);
        if (rows == 0) Assert.DoesNotContain("indows", json); else Assert.Equal("z.exe", r.Bucket.Apps[0].Key);
    }

    [Fact]
    public void Privacy_switching_Screen_time_off_leaves_only_the_totals()
    {
        Assert.False(Parse("""{"t":1,"dur":300,"perApp":false,"apps":[]}""").Mended);
        var b = B(1).WithoutApps();
        Assert.False(b.PerApp);
        Assert.Equal((8000d, 12_000d), (b.Pkg!.Value, b.Total!.Value));
        Assert.DoesNotContain(".exe", b.ToJson());
    }

    [Fact]
    public void Today_is_local_midnight_to_now_hour_by_hour()
    {
        var v = View(List());
        Assert.Equal(("today", T(18, 0), Noon), (v.Range, v.From, v.To));
        Assert.Equal(4 * 300_000, v.Totals.CoveredMs);                                           // yesterday's is left out
        Assert.Equal(Enumerable.Range(0, 12).Select(h => T(18, h)), v.Hours.Select(h => h.T));
        Assert.Equal(new PowerHour(T(18, 10), 1.667, 2.5, "battery", 0.208), v.Hours[10]);       // 8 W for 12.5 minutes
        Assert.Equal(new PowerHour(T(18, 11), 1, null, "mixed", 0.25), v.Hours[11]);             // a bucket over 11:00 is split
        Assert.Equal(new PowerHour(T(18, 3), null, null, null, 0), v.Hours[3]);
    }

    [Fact]
    public void Part_of_the_time_on_mains_the_shares_are_of_the_processor()
    {
        var v = View(List(), live: new() { ["beta.exe"] = @"C:\Apps\beta.exe" });
        Assert.Equal("chip", v.ShareOf);
        Assert.Null(v.Totals.TotalWh);
        Assert.Equal(UsageWords.PartOnMains, v.Totals.TotalWhy);
        Assert.Equal(UsageWords.PartOnMains, Row(v, "pc-rest").Why);
        Assert.Equal(new PowerHistoryRow("beta.exe", "app", "Example App", @"C:\Apps\beta.exe", 0.5, 1.333, null), v.Rows[0]);
        Assert.Equal(("game.exe", null), (v.Rows[1].Key, v.Rows[1].Path));                       // not running: no path, so no icon
        Assert.Equal(["windows", "chip-rest", "pc-rest"], v.Rows.TakeLast(3).Select(r => r.Kind));
        Assert.Equal(("all", null), (v.PerApp, v.PerAppWhy));
        SumsToOne(v);
    }

    [Fact]
    public void The_last_24_hours_on_battery_are_shares_of_the_whole_PC()
    {
        var v = View(List()[..4], today: false);
        Assert.Equal(("24h", 24, T(17, 12), "pc"), (v.Range, v.Hours.Count, v.From, v.ShareOf));
        Assert.Equal((3d, 3 * 300_000d), (v.Totals.TotalWh!.Value, v.Totals.CoveredMs));
        Assert.Equal(0.3333, Row(v, "pc-rest").Share);
        SumsToOne(v);
    }

    [Fact]
    public void Time_with_Screen_time_off_is_one_row_with_the_reason()
    {
        var v = View([B(T(18, 10)), B(T(18, 10, 5)).WithoutApps()]);
        Assert.Equal(("part", UsageWords.PerAppPart), (v.PerApp, v.PerAppWhy));
        Assert.Equal(["beta.exe", "game.exe", "windows", "apps", "chip-rest", "pc-rest"], v.Rows.Select(r => r.Key));
        Assert.Equal(("Apps and Windows", 0.5, 0.25), (Row(v, "apps").Name, Row(v, "apps").Wh!.Value, Row(v, "apps").Share!.Value));
        SumsToOne(v);
        v = View([B(T(18, 10)).WithoutApps()]);
        Assert.Equal(("none", UsageWords.PerAppWhy), (v.PerApp, v.PerAppWhy));
        Assert.Equal(["apps", "chip-rest", "pc-rest"], v.Rows.Select(r => r.Key));
        SumsToOne(v);
    }

    [Fact]
    public void Without_an_energy_meter_the_history_is_of_processor_time()
    {
        var v = View([B(T(18, 10)) with { Pkg = null, Cores = null, Gfx = null, Rest = null, Apps = [new("beta.exe", "Example App", null, 0.75), new("windows", "Windows", null, 0.25)] }]);
        Assert.Equal("cpu", v.ShareOf);
        Assert.Equal((0.75, null), (v.Rows[0].Share!.Value, v.Rows[0].Wh));
        Assert.Null(v.Totals.ChipWh);
        Assert.Equal(UsageWords.NoEnergy, Row(v, "chip-rest").Why);
        Assert.Equal(UsageWords.NoSplit, Row(v, "pc-rest").Why);
        SumsToOne(v);
    }

    [Fact]
    public void Nothing_measured_says_so()
    {
        var v = View([]);
        Assert.True(v.Empty);
        Assert.StartsWith("Nothing measured yet today", v.EmptyWhy);
        Assert.Empty(v.Rows);
        Assert.Null(v.ShareOf);
        Assert.Null(v.PerApp);
        Assert.StartsWith("Nothing measured in the last 24 hours", View([], today: false).EmptyWhy);
    }

    [Fact]
    public void A_day_with_a_clock_change_has_23_or_25_hours_in_the_history()
    {
        long last = Days.Ms(new DateTime(2026, 11, 1, 23, 30, 0)), spring = Days.Ms(new DateTime(2026, 3, 8, 23, 30, 0));
        Assert.Equal(25, PowerHistory.View([], true, last, Days).Hours.Count);
        Assert.Equal(23, PowerHistory.View([], true, spring, Days).Hours.Count);
    }
}
