using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// "Power use now", with the checks of lib/features/_usage-core.test.js (power). Made-up apps only.
public class PowerShareTests
{
    static double PWh(double joules) => joules / 3.6e-9;

    static TaskProc P(int pid, int ppid, string file, double cpu, int windows = 0, int session = 1, string? desc = null) =>
        new(pid, ppid, (pid * 10).ToString(), file, file == "System" ? null : (session == 0 || file == "explorer.exe" ? @"C:\Windows\" : @"C:\Apps\") + file,
            desc, session, 0, (long)cpu, windows, 0, null);

    /// A reading at t ms after the counters ran for secs: 10 W for the processor, 6 of it the cores, 2 the graphics. Mantle = 100.
    internal static PowerSample Sample(double t, double secs = 0, int more = 0)
    {
        var procs = new List<TaskProc> {
            P(4, 0, "System", 1e7 * secs, session: 0), P(50, 4, "svchost.exe", 0, session: 0), P(60, 1, "explorer.exe", 0, windows: 1),
            P(100, 60, "Mantle.exe", 0, windows: 3), P(200, 60, "beta.exe", 4e7 * secs, windows: 2, desc: "Example App"),
            P(201, 200, "beta.exe", 2e7 * secs, desc: "Example App"), P(300, 60, "Alpha.exe", 3e7 * secs, windows: 1),
        };
        for (int i = 0; i < more; i++) procs.Add(P(1000 + i, 60, $"app{i}.exe", 1e6 * (i + 1) * secs, windows: 1));
        return new(new TaskSnapshot(t, 4, 0, 100, procs)) {
            Energy = new(true, secs * 1000, PWh(10 * secs), PWh(6 * secs), PWh(2 * secs)),
            Gpu = new(true, new Dictionary<int, double> { [200] = 3e6 * secs, [300] = 1e6 * secs }),
            Battery = OnMains,
        };
    }

    internal static readonly PowerBattery OnMains = new() { Present = true, Percent = 50, Ac = true, Charging = true, Remaining = 50_000, Rate = 5000 };
    internal static readonly PowerBattery Draining = new() { Present = true, Percent = 50, Ac = false, SecondsLeft = 3600, Remaining = 50_000, Rate = -12_000 };
    static readonly PowerBattery None = new() { Present = false, Ac = true };

    static PowerNow Now(Func<PowerSample, PowerSample>? with = null, int more = 0) =>
        PowerShare.Now((with ?? (s => s))(Sample(1000, 0, more)), (with ?? (s => s))(Sample(11_000, 10, more)));
    static PowerRow Row(PowerNow r, string key) => r.Rows.Single(x => x.Key == key);
    static void SumsToOne(IEnumerable<PowerRow> rows) => Assert.Equal(1, rows.Sum(x => x.Share ?? 0), 0.001);

    [Fact]
    public void The_energy_counters_become_watts()
    {
        static PowerSample E(double t, PowerEnergy e) => new(new TaskSnapshot(t, 4, 0, 0, [])) { Energy = e };
        Assert.Equal(7114.6, PowerShare.EnergyMw(E(0, new(true, 0, 0)), E(2002, new(true, 2002, 3_956_510_833))).PkgMw!.Value, 0.5);
        Assert.Equal(3600, PowerShare.EnergyMw(E(0, new(true, null, 0)), E(1000, new(true, null, 1e9))).PkgMw!.Value, 0.5);      // no time of its own
        var r = PowerShare.EnergyMw(E(0, new(true, 0, 5)), E(1000, new(true, 1000, 4)));
        Assert.Equal((false, true, "the energy meter restarted"), (r.Ok, r.Reset, r.Why));
        Assert.True(PowerShare.EnergyMw(E(0, new(true, 2000, 5)), E(1000, new(true, 1000, 6))).Reset);
        Assert.Equal("the energy meter did not move", PowerShare.EnergyMw(E(0, new(true, 1, 5)), E(0, new(true, 1, 6))).Why);
        Assert.Equal("the energy meter did not move", PowerShare.EnergyMw(E(0, new(true, 0, null)), E(1000, new(true, 1000, 6))).Why);
        Assert.Equal(UsageWords.NoEnergy, PowerShare.EnergyMw(null, E(0, new(true, 1, 6))).Why);
    }

    [Fact]
    public void On_mains_the_shares_are_of_the_processor()
    {
        var r = Now();
        Assert.Equal(("ac", "chip"), (r.Source, r.ShareOf));
        Assert.Equal(new PowerTotal(null, UsageWords.OnMains), r.Total);
        Assert.Equal(new PowerChip(10_000, 6000, 2000, null), r.Chip);
        Assert.Equal(10_000, r.WindowMs);
        var app = Row(r, "beta.exe");                                       // .6 x 6 W + .75 x 2 W, its two processes together
        Assert.Equal((5100L, 0.51, "Example App"), (app.Mw!.Value, app.Share!.Value, app.Name));
        Assert.Equal(2300, Row(r, "alpha.exe").Mw);
        Assert.Equal(600, Row(r, "windows").Mw);
        Assert.Equal(2000, Row(r, "chip-rest").Mw);
        SumsToOne(r.Rows);
        Assert.Equal((null, null, UsageWords.OnMains), (Row(r, "pc-rest").Mw, Row(r, "pc-rest").Share, Row(r, "pc-rest").Why));
        Assert.Equal((5000d, true), (r.Battery.ChargeMw!.Value, r.Battery.Charging));
        Assert.Equal("beta.exe", r.Rows[0].Key);
        Assert.Equal(["windows", "chip-rest", "pc-rest"], r.Rows.TakeLast(3).Select(x => x.Kind));
        Assert.Equal(("Mantle", "app"), (Row(r, "mantle").Name, Row(r, "mantle").Kind));
        Assert.Equal("app", Row(r, "explorer.exe").Kind);
        Assert.Equal(UsageWords.CaptionFor("chip"), r.Caption);
        Assert.StartsWith(UsageWords.Caption, r.Caption);
    }

    [Fact]
    public void On_battery_the_shares_are_of_the_whole_PC()
    {
        var r = Now(s => s with { Battery = Draining, Meter = new(true, 25_000) });
        Assert.Equal(("battery", "pc", 25_000L), (r.Source, r.ShareOf, r.Total.Mw!.Value));
        Assert.Equal((15_000L, 0.6), (Row(r, "pc-rest").Mw!.Value, Row(r, "pc-rest").Share!.Value));
        Assert.Equal(0.204, Row(r, "beta.exe").Share);
        SumsToOne(r.Rows);
        r = Now(s => s with { Battery = Draining with { Rate = -18_000 } });
        Assert.Equal((18_000L, "pc"), (r.Total.Mw!.Value, r.ShareOf));       // no meter: the battery's own rate
        r = Now(s => s with { Battery = Draining with { Rate = 0 } });
        Assert.Equal(("chip", null, UsageWords.NotYet), (r.ShareOf, r.Total.Mw, Row(r, "pc-rest").Why));
        SumsToOne(r.Rows);
    }

    [Fact]
    public void A_PC_without_a_battery_or_with_a_silent_one_says_so()
    {
        var r = Now(s => s with { Battery = None });
        Assert.Equal("nobattery", r.Source);
        Assert.Equal("This PC has no battery", r.Total.Why);
        Assert.Equal("This PC has no battery", r.Battery.Why);
        Assert.Equal("This PC has no battery", Row(r, "pc-rest").Why);
        r = Now(s => s with { Battery = null });
        Assert.Equal(("unknown", UsageWords.NoSource, UsageWords.NoBatteryReading), (r.Source, r.Total.Why, r.Battery.Why));
        r = Now(s => s with { Battery = new() { Ok = false, Reason = "the battery did not answer" } });
        Assert.Equal(("unknown", "the battery did not answer", "the battery did not answer"), (r.Source, r.Total.Why, r.Battery.Why));
    }

    [Fact]
    public void Without_an_energy_meter_the_shares_are_of_processor_time_and_there_are_no_watts()
    {
        var r = Now(s => s with { Energy = new(false, null, null, Reason: "no energy meter on this PC") });
        Assert.Equal("cpu", r.ShareOf);
        Assert.All(r.Rows, x => Assert.Null(x.Mw));
        Assert.Equal(new PowerChip(null, null, null, "no energy meter on this PC"), r.Chip);
        Assert.Equal((0.6, 0.3, 0.1), (Row(r, "beta.exe").Share!.Value, Row(r, "alpha.exe").Share!.Value, Row(r, "windows").Share!.Value));
        SumsToOne(r.Rows);
        Assert.Equal((null, "no energy meter on this PC"), (Row(r, "chip-rest").Share, Row(r, "chip-rest").Why));
        Assert.Equal(UsageWords.OnMains, Row(r, "pc-rest").Why);
        r = Now(s => s with { Energy = null, Battery = Draining });
        Assert.Equal(UsageWords.NoSplit, Row(r, "pc-rest").Why);            // the total is known, the split is not
    }

    [Fact]
    public void Without_graphics_use_per_app_that_power_stays_in_the_rest_of_the_processor()
    {
        var r = Now(s => s with { Gpu = new(false, new Dictionary<int, double>(), "no graphics counters") });
        Assert.Equal((3600L, 4000L), (Row(r, "beta.exe").Mw!.Value, Row(r, "chip-rest").Mw!.Value));
        Assert.Equal("Graphics use per app could not be read (no graphics counters), so graphics power is in \"Rest of the processor\"", Assert.Single(r.Notes));
        SumsToOne(r.Rows);
    }

    [Fact]
    public void Without_separate_cores_or_without_a_list_of_apps_it_says_what_is_missing()
    {
        var r = Now(s => s with { Energy = s.Energy! with { Cores = null } });
        Assert.Equal(8000, r.Chip.CoresMw);                                 // the package less its graphics
        Assert.Contains("does not report its cores separately", Assert.Single(r.Notes));
        r = Now(s => s with { Snap = s.Snap with { Procs = [] } });
        Assert.Equal(["windows", "chip-rest", "pc-rest"], r.Rows.Select(x => x.Key));
        Assert.Equal(1, Row(r, "chip-rest").Share);
        Assert.Contains("did not list the running apps", Assert.Single(r.Notes));
    }

    [Fact]
    public void The_top_8_apps_are_shown_and_all_of_them_are_counted()
    {
        var r = Now(more: 12);
        Assert.Equal(8, r.Rows.Count(x => x.Kind == "app"));
        Assert.Equal(11, r.Rows.Count);
        var a = PowerShare.Attribute(Sample(1000, 0, 12), Sample(11_000, 10, 12), 0, null, null);
        Assert.Equal(16, a.Apps.Count);
        SumsToOne([.. a.Apps, a.Windows, a.ChipRest]);
    }

    [Fact]
    public void A_process_that_started_in_between_counts_from_its_start_and_never_more_than_the_machine()
    {
        var first = Sample(1000);
        first = first with { Snap = first.Snap with { Procs = first.Snap.Procs.Where(p => p.Pid != 300).ToArray() } };
        var last = Sample(11_000, 10);
        Assert.Equal(0.3, PowerShare.Attribute(first, last, 0, null, null).Apps.Single(x => x.Key == "alpha.exe").CpuShare);
        last = last with { Snap = last.Snap with { Procs = last.Snap.Procs.Select(p => p.Pid == 300 ? p with { Cpu = 9_000_000_000_000 } : p).ToArray() } };
        // 10 s of 4 processors = 4e8; the others used 7e8 in this made-up reading
        Assert.Equal(0.3636, PowerShare.Attribute(first, last, 0, null, null).Apps.Single(x => x.Key == "alpha.exe").CpuShare);
    }

    [Fact]
    public void Privacy_a_power_row_in_a_log_line_names_nothing()
    {
        var r = Now();
        Assert.Equal(@"C:\Apps\beta.exe", Row(r, "beta.exe").Path);         // in memory, for its icon
        Assert.DoesNotContain("beta", Row(r, "beta.exe").ToString() + Sample(1));
    }
}
