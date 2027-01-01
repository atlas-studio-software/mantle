using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// Screen time's every rule, with the checks of lib/features/_usage-core.test.js (screenTime, privacy, mantleRule, cost). Made-up apps only.
public class ScreenTimeTests
{
    const long Min = 60_000, DayMs = 86_400_000;
    const string D18 = "2026-11-18", Png = "data:image/png;base64,QUJD";
    const string Secret = @"D:\Example Person\Tools\Gamma.exe";

    static readonly UsageDays Days = UsageDaysTests.East;
    static long T(int d, int h, int m = 0, int s = 0) => Days.Ms(new DateTime(2026, 11, d, h, m, s));
    static UsageEvent Fg(string file, string? desc = null, string? path = null, string? cls = null) =>
        new("fg") { Pid = 10, File = file, Path = path ?? @"C:\Apps\" + file, Desc = desc ?? file.Replace(".exe", ""), Cls = cls };
    static UsageEvent Idle(double ms) => new("idle") { IdleMs = ms };
    static UsageEvent Active(double ms) => new("active") { AgoMs = ms };
    static ScreenTime New() => new(Days);
    static double Sec(ScreenTime st, string key, string day = D18) => st.Data.Days.TryGetValue(day, out var d) ? d.Apps.GetValueOrDefault(key) : 0;
    static string Disk(ScreenTime st) => Encoding.UTF8.GetString(st.Data.ToJson());
    static (ScreenTimeData? Data, bool Mended, string? Problem) Parse(string json) { using var d = JsonDocument.Parse(json); return ScreenTimeData.Parse(d.RootElement); }

    [Fact]
    public void Time_is_split_at_midnight()
    {
        var st = New();
        st.Apply(Fg("alpha.exe"), T(18, 23, 50));
        st.Settle(T(19, 0, 10), 0);
        Assert.Equal(600, Sec(st, "alpha.exe"));
        Assert.Equal(600, st.Data.Days[D18].Hours[23]);
        Assert.Equal(600, Sec(st, "alpha.exe", "2026-11-19"));
        Assert.Equal(600, st.Data.Days["2026-11-19"].Hours[0]);
    }

    [Fact]
    public void Time_is_split_on_every_hour()
    {
        var st = New();
        st.Apply(Fg("alpha.exe"), T(18, 10, 50));
        st.Settle(T(18, 12, 5), 0);
        Assert.Equal(new double[] { 0, 600, 3600, 300, 0 }, st.Data.Days[D18].Hours[9..14]);
        Assert.Equal(4500, st.Data.Days[D18].Hours.Sum());
    }

    [Fact]
    public void A_day_with_a_clock_change_counts_its_real_23_or_25_hours()
    {
        var st = New();
        st.Apply(Fg("alpha.exe"), Days.Ms(new DateTime(2026, 11, 1)));
        st.Cut(Days.Ms(new DateTime(2026, 11, 2)));
        Assert.Equal(25 * 3600, Sec(st, "alpha.exe", "2026-11-01"));
        Assert.Equal(7200, st.Data.Days["2026-11-01"].Hours[1]);
        st = New();
        st.Apply(Fg("alpha.exe"), Days.Ms(new DateTime(2026, 3, 8)));
        st.Cut(Days.Ms(new DateTime(2026, 3, 9)));
        Assert.Equal(23 * 3600, Sec(st, "alpha.exe", "2026-03-08"));
        Assert.Equal(0, st.Data.Days["2026-03-08"].Hours[2]);
        Assert.Single(st.Data.Days);
    }

    [Fact]
    public void Idle_lock_sleep_shell_and_the_switch_stop_the_count()
    {
        var st = New();
        double Chr() => Sec(st, "beta.exe");
        st.Apply(Fg("Beta.exe"), T(18, 10));
        st.Apply(Idle(5 * Min), T(18, 10, 20));
        Assert.Equal(900, Chr());                                           // cut at the last input
        Assert.Equal("idle", st.Paused);
        Assert.False(st.Counting);
        Assert.Equal("beta.exe", st.InFront?.Key);
        st.Apply(Active(Min), T(18, 10, 30));
        Assert.Equal(T(18, 10, 29), st.OpenSince);
        st.Apply(Idle(5 * Min), T(18, 10, 40));
        Assert.Equal(1260, Chr());
        st.Apply(Active(30 * Min), T(18, 10, 50));
        Assert.Equal(T(18, 10, 35), st.OpenSince);                          // never before the last cut: no minute twice
        st.Apply(new("lock"), T(18, 11));
        Assert.Equal(2760, Chr());
        Assert.Equal("locked", st.Paused);
        Assert.Null(st.OpenSince);
        st.Apply(Fg("LockApp.exe"), T(18, 11, 1));
        st.Apply(new("unlock"), T(18, 11, 10));
        st.Apply(Fg("Beta.exe"), T(18, 11, 10));
        Assert.Equal(0, Sec(st, "lockapp.exe"));
        Assert.Equal(T(18, 11, 10), st.OpenSince);
        st.Apply(new("suspend"), T(18, 11, 20));
        Assert.Equal(3360, Chr());
        Assert.Equal("asleep", st.Paused);
        st.Apply(new("resume"), T(18, 19));
        Assert.Equal(T(18, 19), st.OpenSince);
        Assert.Equal(3360, Chr());
        st.Apply(new("shell"), T(18, 19, 5));
        Assert.Null(st.OpenSince);
        Assert.Null(st.Paused);
        Assert.Equal(3660, Chr());
        st.Apply(Fg("alpha.exe"), T(18, 19, 6));
        st.SetOn(false, T(18, 19, 16));
        Assert.Null(st.OpenSince);
        Assert.Equal("off", st.Paused);
        Assert.Equal(600, Sec(st, "alpha.exe"));
        st.Apply(Fg("Beta.exe"), T(18, 19, 20));
        Assert.Null(st.OpenSince);
        st.SetOn(true, T(18, 19, 30));
        Assert.Equal("beta.exe", st.OpenKey);
        Assert.Equal(T(18, 19, 30), st.OpenSince);
    }

    [Fact]
    public void A_held_settle_leaves_room_for_a_later_idle_event()
    {
        var st = New();
        st.Apply(Fg("beta.exe"), T(18, 9));
        st.Settle(T(18, 9, 10), 5 * Min);
        Assert.Equal(300, Sec(st, "beta.exe"));
        Assert.Equal(T(18, 9, 5), st.OpenSince);
        st.Apply(Idle(5 * Min + 30_000), T(18, 9, 12));
        Assert.Equal(390, Sec(st, "beta.exe"));
    }

    [Fact]
    public void A_sleep_the_events_missed_is_cut_at_the_last_beat()
    {
        var st = New();
        st.Apply(Fg("beta.exe"), T(18, 9));
        st.Cut(T(18, 9, 5), T(18, 17));
        Assert.Equal(300, Sec(st, "beta.exe"));
        Assert.Equal(T(18, 17), st.OpenSince);
        st.Cut(T(18, 17, 2));
        Assert.Null(st.OpenSince);
    }

    [Fact]
    public void The_view_shows_the_running_minute_and_changes_nothing_stored()
    {
        var st = New();
        st.Apply(Fg("beta.exe"), T(16, 9)); st.Cut(T(16, 10));
        st.Apply(Fg("alpha.exe"), T(18, 9)); st.Settle(T(18, 9, 30), 0);
        st.Dirty = false;
        string before = Disk(st);
        var v = st.View(T(18, 9, 45));
        Assert.Equal(2700, v.Today.TotalSec);
        Assert.Equal(new ScreenAppRow("alpha.exe", "alpha", null, 2700), Assert.Single(v.Today.Apps));
        Assert.Equal(2700, v.Today.Hours![9]);
        Assert.Equal(before, Disk(st));
        Assert.False(st.Dirty);
        Assert.Equal(Enumerable.Range(12, 7).Select(d => "2026-11-" + d), v.Days.Select(d => d.Date));
        Assert.Equal(30, v.KeptDays);
        Assert.Equal(3600, v.Days[4].TotalSec);
        Assert.Equal("beta", v.Days[4].Apps[0].Name);
        Assert.Null(v.Days[4].Hours);
        Assert.Equal(("alpha.exe", "alpha"), v.Current);
        Assert.Null(v.Paused);
        Assert.Equal(T(18, 9), v.Since);
        st.Apply(new("lock"), T(18, 9, 50));
        v = st.View(T(18, 9, 55));
        Assert.Null(v.Current);
        Assert.Equal("locked", v.Paused);
        Assert.Null(v.Since);
    }

    [Fact]
    public void The_7_day_list_keeps_8_apps_a_day_and_today_has_them_all()
    {
        var st = New();
        for (int i = 0; i < 10; i++) st.Apply(Fg($"app{i}.exe"), T(18, 9, i * 2));
        var v = st.View(T(18, 9, 20));
        Assert.Equal(10, v.Today.Apps.Count);
        Assert.Equal(8, v.Days[6].Apps.Count);
        Assert.Equal(1200, v.Days[6].TotalSec);
        Assert.Equal("app0", v.Today.Apps[0].Name);                          // a tie goes by name
    }

    [Fact]
    public void Thirty_days_are_kept_and_clear_takes_everything()
    {
        var st = New();
        foreach (var (file, back) in new[] { ("old.exe", 31), ("edge.exe", 29) }) {
            st.Apply(Fg(file), T(18, 9) - back * DayMs); st.Cut(T(18, 9, 30) - back * DayMs);
        }
        st.Apply(Fg("alpha.exe"), T(18, 9));
        Assert.Equal(2, st.Prune(T(18, 10)));                                // the day and its app
        Assert.Equal(["2026-10-20"], st.Data.Days.Keys);
        Assert.Equal(["edge.exe"], st.Data.Apps.Keys);
        Assert.Equal(1, st.Clear(T(18, 10)));
        st.Settle(T(18, 10, 10), 0);
        Assert.Equal([D18], st.Data.Days.Keys);
        Assert.Equal(600, Sec(st, "alpha.exe"));
        Assert.Equal(["alpha.exe"], st.Data.Apps.Keys);
    }

    [Fact]
    public void Privacy_a_path_is_held_in_memory_only()
    {
        var st = New();
        st.Apply(Fg("Gamma.exe", "Example App", Secret), T(18, 9)); st.Settle(T(18, 9, 10), 0);
        Assert.Equal("gamma.exe", st.InFront!.Key);
        Assert.Equal(Secret, st.InFront.Path);
        Assert.Equal("Example App", st.Data.Apps["gamma.exe"].Name);
        Assert.Equal("""{"v":1,"apps":{"gamma.exe":{"name":"Example App","file":"Gamma.exe"}},"days":{"2026-11-18":{"apps":{"gamma.exe":600},"hours":[0,0,0,0,0,0,0,0,0,600,0,0,0,0,0,0,0,0,0,0,0,0,0,0]}}}""", Disk(st));
        Assert.DoesNotContain("Person", st.View(T(18, 9, 20)).ToString() + string.Join(",", st.View(T(18, 9, 20)).Today.Apps));
        Assert.DoesNotContain("amma", st.InFront.ToString() + Fg("Gamma.exe", "Example App", Secret));      // nor in a log line
    }

    [Fact]
    public void An_icon_is_kept_with_its_app_capped_and_asked_once()
    {
        var st = New();
        st.Apply(Fg("gamma.exe"), T(18, 9)); st.Settle(T(18, 9, 10), 0);
        Assert.False(st.IconKnown("gamma.exe"));
        Assert.True(st.SetIcon("gamma.exe", Png));
        Assert.True(st.IconKnown("gamma.exe"));
        Assert.Equal(Png, st.View(T(18, 9, 20)).Today.Apps[0].Icon);
        st.SetIcon("gamma.exe", "data:image/png;base64," + new string('A', UsageApps.IconMax));
        Assert.Null(st.Data.Apps["gamma.exe"].Icon);
        Assert.True(st.IconKnown("gamma.exe"));
        st.Settle(T(18, 9, 12), 0);                                          // a later count keeps "it has none"
        Assert.True(st.IconKnown("gamma.exe"));
        Assert.Contains("\"icon\":null", Disk(st));
        Assert.False(st.SetIcon("nobody.exe", Png));
        int gen = st.Gen;
        st.Clear(T(18, 9, 30));
        Assert.Equal(gen + 1, st.Gen);
        Assert.False(st.IconKnown("gamma.exe"));
        Assert.Empty(st.Data.Days);
        Assert.Null(UsageApps.IconOf("javascript:alert(1)"));
        Assert.Null(UsageApps.IconOf(null));
        Assert.Equal("data:image/svg+xml,<svg/>", UsageApps.IconOf("data:image/svg+xml,<svg/>"));
    }

    [Theory]
    [InlineData("StartMenuExperienceHost.exe")]
    [InlineData("SearchHost.exe")]
    [InlineData("SearchApp.exe")]
    [InlineData("ShellExperienceHost.exe")]
    [InlineData("ShellHost.exe")]
    [InlineData("LockApp.exe")]
    [InlineData("explorer.exe")]
    public void The_shell_is_not_counted(string file)
    {
        var st = New();
        st.Apply(Fg(file, cls: "Windows.UI.Core.CoreWindow"), T(18, 9)); st.Settle(T(18, 9, 5), 0);
        Assert.Null(st.InFront);
        Assert.Null(st.OpenSince);
        Assert.Empty(st.Data.Days);
    }

    [Fact]
    public void A_File_Explorer_window_counts_and_Explorers_other_windows_stop_it()
    {
        var st = New();
        st.Apply(Fg("explorer.exe", cls: "CabinetWClass"), T(18, 9)); st.Settle(T(18, 9, 5), 0);
        st.Apply(Fg("explorer.exe", cls: "#32770"), T(18, 9, 5)); st.Settle(T(18, 9, 8), 0);
        Assert.Equal(300, Sec(st, "explorer.exe"));
        Assert.Null(st.OpenSince);
    }

    [Fact]
    public void Two_programs_with_one_exe_name_share_one_row()
    {
        var st = New();
        st.Apply(Fg("app.exe", "First", @"C:\A\app.exe"), T(18, 9));
        st.Apply(Fg("App.exe", "Second", @"D:\B\App.exe"), T(18, 9, 1)); st.Settle(T(18, 9, 2), 0);
        Assert.Equal(["app.exe"], st.Data.Days[D18].Apps.Keys);
        Assert.Equal(120, Sec(st, "app.exe"));
    }

    [Fact]
    public void A_stored_title_is_dropped_and_small_faults_are_mended()
    {
        var r = Parse("""{"v":1,"apps":{"a.exe":{"name":"A","file":"a.exe","title":"SECRET"}},"days":{"2026-11-18":{"apps":{"a.exe":12,"b.exe":-3},"hours":[1,2]}}}""");
        Assert.True(r.Mended);
        Assert.DoesNotContain("SECRET", Encoding.UTF8.GetString(r.Data!.ToJson()));
        Assert.Equal(["a.exe"], r.Data.Days[D18].Apps.Keys);
        Assert.Equal(24, r.Data.Days[D18].Hours.Length);
        Assert.Equal(3, r.Data.Days[D18].Hours.Sum());
    }

    [Theory]
    [InlineData("""{"v":2,"apps":{},"days":{}}""", "it is version 2, not 1")]
    [InlineData("""{"apps":{},"days":{}}""", "it is version undefined, not 1")]
    [InlineData("[]", "it is not a screen time record")]
    [InlineData("""{"v":1,"days":{}}""", "its app list is missing")]
    [InlineData("""{"v":1,"apps":{}}""", "its day list is missing")]
    [InlineData("""{"v":1,"apps":{},"days":{"nov 18":{}}}""", "its day \"nov 18\" is not readable")]
    public void A_wrong_version_or_shape_is_a_problem_in_words(string json, string why)
    {
        var r = Parse(json);
        if (json == "[]") Assert.NotNull(r.Problem); else Assert.Equal(why, r.Problem);
        Assert.Null(r.Data);
    }

    [Fact]
    public void An_old_file_loses_its_paths_and_keeps_its_seconds()
    {
        var r = Parse("""
            {"v":1,"apps":{"d:\\example person\\z.exe":{"name":"Z","file":"z.exe","path":"D:\\Example Person\\z.exe"},"file:y.exe":{"name":"Y","file":"y.exe","path":null},"e:\\z.exe":{"name":"Z2","file":"z.exe","path":"E:\\z.exe"}},
             "days":{"2026-11-17":{"apps":{"d:\\example person\\z.exe":60,"e:\\z.exe":30,"file:y.exe":5},"hours":[]}}}
            """);
        Assert.True(r.Mended);
        Assert.Equal(90, r.Data!.Days["2026-11-17"].Apps["z.exe"]);
        Assert.Equal(5, r.Data.Days["2026-11-17"].Apps["y.exe"]);
        Assert.Equal("Z", r.Data.Apps["z.exe"].Name);
        string disk = Encoding.UTF8.GetString(r.Data.ToJson());
        Assert.DoesNotContain("erson", disk);
        Assert.DoesNotContain("path", disk);
        Assert.DoesNotContain('\\', disk);
    }

    [Fact]
    public void What_is_written_reads_back_the_same_and_needs_no_mending()
    {
        var st = New();
        st.Apply(Fg("alpha.exe", "Example \"App\" é"), T(18, 9)); st.Settle(T(18, 9, 10), 0);
        st.SetIcon("alpha.exe", null);
        var r = Parse(Disk(st));
        Assert.False(r.Mended);
        Assert.Equal(Disk(st), Encoding.UTF8.GetString(r.Data!.ToJson()));
    }

    [Fact]
    public void Mantles_own_windows_are_the_app_or_the_shell()
    {
        Assert.Equal("123", UsageApps.NormHwnd("0x7b"));
        Assert.Equal("123", UsageApps.NormHwnd("123"));
        Assert.Null(UsageApps.NormHwnd("nope"));
        Assert.Null(UsageApps.NormHwnd("0"));
        UsageOwnWindow[] wins = [new("123", true, false), new("456", true, true), new("789", false, false)];
        Assert.Equal("app", UsageApps.MantleWindow("0x7b", 5, wins, 5));
        Assert.Equal("shell", UsageApps.MantleWindow("456", 0, wins, 5));
        Assert.Equal("shell", UsageApps.MantleWindow("789", 0, wins, 5));
        Assert.Equal("shell", UsageApps.MantleWindow("999", 5, wins, 5));
        Assert.Null(UsageApps.MantleWindow("999", 6, wins, 5));
        var st = New();
        st.Apply(Fg("shell-host.exe") with { Mantle = "app" }, T(18, 9)); st.Settle(T(18, 9, 1), 0);
        Assert.Equal(["mantle"], st.Data.Days[D18].Apps.Keys);
        Assert.Equal("Mantle", st.Data.Apps["mantle"].Name);
    }

    [Fact]
    public void An_app_is_named_by_its_description_else_by_its_file()
    {
        var a = UsageApps.AppOf(Fg("beta.exe", "Example App", @"C:\Apps\Beta.exe"));
        Assert.Equal(("beta.exe", "Example App"), (a.Key, a.Name));
        a = UsageApps.AppOf(new("fg") { File = "Game.exe" });
        Assert.Equal(("game.exe", "Game", null), (a.Key, a.Name, a.Path));
        Assert.Equal(UsageApps.Unknown, UsageApps.AppOf(new("fg")).Key);
    }

    [Theory]
    [InlineData(@"icon failed: D:\Example Person\Gamma.exe was not found", "icon failed: <a path>")]
    [InlineData("Gamma.EXE exited", "<a program> exited")]
    [InlineData("within 3s", "within 3s")]
    [InlineData(null, "")]
    public void Privacy_the_logs_words_name_no_program_and_no_path(string? text, string want) => Assert.Equal(want, UsageWords.Scrub(text));

    [Fact]
    public void The_cost_is_a_share_of_the_whole_machine()
    {
        var c = new UsageCost(1000) { Samples = 4, SampleMs = 80, SidecarCpuMs = 40, NodeCpuUs = 20_000, FgEvents = 7 };
        Assert.Equal(new UsageCostReply(1000, 4, 20, 40, 20, 20, 7, 0.0033), c.Reply(601_000, 4, 20));
        Assert.Null(c.Reply(601_000, 4, null).WatchCpuMs);
        Assert.Null(new UsageCost(0).Reply(1, 4, null).SampleMsAvg);
    }
}
