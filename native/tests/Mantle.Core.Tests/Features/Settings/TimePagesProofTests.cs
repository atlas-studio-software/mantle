using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The other half of the Time &amp; language rows: waiting, failed reads, what Windows holds back, and test runs.
public partial class TimePagesTests
{
    const string Dry = """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}""";
    static string Said(PageTest t, string id) => t[id].Reason + " " + t[id].Info;

    [Fact]
    public void Until_the_clock_answers_its_rows_are_loading_and_not_a_fault()
    {
        FakeRoad.Late? late = null;
        var (t, _, pc) = DateTime(null, r => late = r.Hold("systime.get")); using var _ = t;
        foreach (var id in new[] { "now", "autoTime", "zone", "sync", "clock1" }) Assert.Equal((true, null), (t[D + id].Waiting, t[D + id].Reason));
        late!.Reply(pc.ToJsonString());
        Assert.Equal((false, "9:14 PM, Monday, September 28, 2026"), (t[D + "now"].Waiting, t[D + "now"].Value.Text));
    }

    [Fact]
    public void A_clock_that_fails_leaves_a_dash_and_says_so_even_without_a_reason()
    {
        var (t, _, _) = DateTime(null, r => r.Answer("systime.get", """{"ok":false}""")); using var _ = t;
        Assert.Equal("—", t[D + "now"].Value.Text);
        foreach (var id in new[] { "now", "autoTime", "autoZone", "zone", "dst", "manual", "sync", "traySeconds", "clock1", "clock1.zone", "clock1.name", "clock2" })
            Assert.Matches("^Date and time could not be read: .+", t[D + id].Reason);
        foreach (var id in new[] { "autoTime", "autoZone", "zone", "dst", "manual", "sync", "traySeconds", "clock1", "clock1.zone", "clock1.name" }) Assert.True(t[D + id].Disabled, id);
    }

    [Fact]
    public void A_zone_with_nothing_to_choose_from_can_not_be_opened()
    {
        var (t, _, _) = DateTime(pc => { pc["zone"]!["key"] = null; pc["zone"]!["name"] = null; }, r => r.Answer("systime.zones", """{"ok":true,"zones":[]}""")); using var _ = t;
        Assert.True(t[D + "zone"].Disabled); Assert.Empty(t[D + "zone"].Options);
        Assert.True(t[D + "clock2.zone"].Disabled);
    }

    [Fact]
    public void Daylight_saving_says_the_helpers_own_reason_when_it_has_one()
    {
        var (t, _, _) = DateTime(pc => { pc["zone"]!["supportsDst"] = false; pc["zone"]!["dstReason"] = "Hawaii stays on one time"; }); using var _ = t;
        Assert.Equal((true, "Read only here: Hawaii stays on one time"), (t[D + "dst"].Disabled, t[D + "dst"].Reason));
    }

    [Fact]
    public void An_editor_windows_shut_stays_shut_and_opens_fresh()
    {
        var (t, road, pc) = DateTime(); using var _ = t;
        t.Page.Press(D + "manual");
        Assert.StartsWith("Year-month-day, e.g. ", t[D + "manual.date"].Help); Assert.StartsWith("24-hour hours:minutes, seconds optional", t[D + "manual.time"].Help);
        t.Page.Change(D + "manual.date", "2027-01-01");
        pc["clock"]!["reason"] = "your organisation holds the clock"; t.AdvanceMs(15_000);
        Assert.Equal((false, true, "your organisation holds the clock"), (t.Has(D + "manual.date"), t[D + "manual"].Disabled, t[D + "manual"].Reason));
        pc["clock"]!["reason"] = null; t.AdvanceMs(15_000);
        Assert.Equal((false, false), (t.Has(D + "manual.date"), t[D + "manual"].Disabled));
        t.Page.Press(D + "manual");
        Assert.Equal("2026-09-28", t[D + "manual.date"].Value.Text);   // not the words typed before
        Assert.Equal(0, road.Count("time.setClock"));
    }

    [Fact]
    public void A_test_run_of_any_date_and_time_control_springs_back_says_so_and_reads_nothing_again()
    {
        string[] verbs = ["time.setAutoZone", "time.setClock", "systime.setDst", "systime.setTray", "systime.setExtraClock"];
        var (t, road, _) = DateTime(null, r => { foreach (var v in verbs) r.Answer(v, Dry); }); using var _ = t;
        t.Page.Change(D + "autoZone", true); t.Page.Change(D + "dst", false); t.Page.Change(D + "traySeconds", true);
        t.Page.Change(D + "clock1", false); t.Page.Change(D + "clock1.zone", "Hawaiian Standard Time"); t.Page.Change(D + "clock1.name", "Office");
        t.Page.Press(D + "manual"); t.Page.Press(D + "manual.set");
        Assert.Equal([1, 1, 1, 1, 3], verbs.Select(road.Count));
        Assert.Equal((false, true, false, true), (t[D + "autoZone"].Value.On, t[D + "dst"].Value.On, t[D + "traySeconds"].Value.On, t[D + "clock1"].Value.On));
        Assert.Equal(("Tokyo Standard Time", "Tokyo office"), (t[D + "clock1.zone"].Value.Text, t[D + "clock1.name"].Value.Text));
        foreach (var id in new[] { "autoZone", "dst", "traySeconds", "clock1", "clock1.zone", "clock1.name", "manual.set" })
            Assert.Contains("nothing changed", Said(t, D + id), StringComparison.OrdinalIgnoreCase);
        Assert.True(t.Has(D + "manual.date"));   // the clock was not set, so the editor stays
        int before = road.Count("systime.get"); t.AdvanceMs(2000);
        Assert.Equal(before, road.Count("systime.get"));
    }

    [Fact]
    public void The_extra_clocks_say_what_they_are_for_and_a_blank_name_shows_its_number()
    {
        var (t, _, _) = DateTime(); using var _ = t;
        foreach (int n in new[] { 1, 2 })
        {
            Assert.Equal(("Show additional clock " + n, "Windows shows it in its taskbar clock's pop-up and tooltip"), (t[$"{D}clock{n}"].Label, t[$"{D}clock{n}"].Help));
            Assert.Equal("Clock " + n, Assert.IsType<TextRow>(t[$"{D}clock{n}.name"].Def).Placeholder);
        }
    }

    // ---- language and region ----

    [Fact]
    public void A_locale_windows_holds_back_greys_the_format_and_its_reset_with_why()
    {
        var (t, _, _) = RegionOn(pc => pc["locale"]!["reason"] = "your organisation chose the format"); using var _ = t;
        foreach (var id in new[] { "format", "reset" }) Assert.Equal((true, "Read only here: your organisation chose the format"), (t[R + id].Disabled, t[R + id].Reason));
        Assert.False(t[R + "country"].Disabled); Assert.False(t[R + "previewAs"].Disabled);   // looking at another one changes nothing
    }

    [Fact]
    public void Without_the_lists_country_format_and_preview_each_say_why()
    {
        var (t, _, _) = RegionOn(null, r => r.Answer("sysregion.lists", """{"ok":false,"reason":"the registry was busy"}""")); using var _ = t;
        foreach (var id in new[] { "country", "format", "previewAs" }) Assert.Equal("The lists of formats and regions could not be read: the registry was busy", t[R + id].Reason);
        Assert.True(t[R + "format"].Disabled); Assert.True(t[R + "previewAs"].Disabled);
        Assert.Equal(("US", "United States"), (t[R + "country"].Value.Text, t[R + "country"].Options.Single().Label));   // its own name still stands
    }

    [Fact]
    public void A_test_run_of_a_region_control_springs_back_and_says_so()
    {
        var (t, road, _) = RegionOn(null, r => r.Answer("sysregion.setGeo", Dry).Answer("sysregion.setFormat", Dry).Answer("sysregion.setLocale", Dry)); using var _ = t;
        t.Page.Change(R + "country", "FR"); t.Page.Change(R + "firstDay", "0"); t.Page.Press(R + "reset");
        Assert.Equal(("US", "6", false), (t[R + "country"].Value.Text, t[R + "firstDay"].Value.Text, t[R + "reset"].Disabled));
        foreach (var id in new[] { "country", "firstDay", "reset" }) Assert.Contains("nothing changed", Said(t, R + id), StringComparison.OrdinalIgnoreCase);
        int before = road.Count("sysregion.get"); t.AdvanceMs(2000);
        Assert.Equal(before, road.Count("sysregion.get"));
    }

    [Fact]
    public void The_nine_samples_each_show_their_own_part_of_the_format()
    {
        var (t, _, _) = RegionOn(pc => pc["preview"] = J("""{"shortDate":"a1","longDate":"a2","shortTime":"a3","longTime":"a4","number":"a5","currency":"a6","firstDay":"a7","measure":"a8","calendar":"a9"}""")); using var _ = t;
        Assert.Equal([("Short date", "a1"), ("Long date", "a2"), ("Short time", "a3"), ("Long time", "a4"), ("Number", "a5"), ("Currency", "a6"), ("First day of week", "a7"), ("Measurement system", "a8"), ("Calendar", "a9")],
            t.Page.View.Rows.Where(r => r.Id.StartsWith(R + "preview.")).Select(r => (r.Label, r.Value.Text!)));
    }

    // ---- typing and speech ----

    static string Sidecar([CallerFilePath] string here = "") => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "..", "..", "sidecar", "SysTimeLang.cs"));

    /// The page writes its labels itself; a label on the wrong key would turn another of Windows' switches than the one named.
    [Fact]
    public void Each_typing_switch_has_the_label_the_helper_gives_its_key()
    {
        var table = Regex.Matches(Sidecar(), "\\{ \"(\\w+)\", (?:TipKey|InputKey), \"\\w+\", \"[01]\", \"([^\"]+)\" \\}").Select(m => (Key: m.Groups[1].Value, Label: m.Groups[2].Value)).ToArray();
        Assert.Equal(9, table.Length);
        var pc = Lang(); pc["typing"] = J("[" + string.Join(",", table.Select(x => $$"""{"key":"{{x.Key}}","on":true,"registry":"HKCU\\{{x.Key}}"}""")) + "]");
        using var t = PageTest.Open("time", TypingPage.Page, new FakeRoad().Answer("syslang.get", pc.ToJsonString()));
        foreach (var (key, label) in table) Assert.Equal((label, true, @"HKCU\" + key), (t[Ty + key].Label, t[Ty + key].Value.On, t[Ty + key].Help));
    }

    [Fact]
    public void What_typing_can_not_change_or_read_says_why()
    {
        var pc = Lang();
        pc["keyboard"] = J("""{"defaultInput":{},"perAppInput":{"on":null,"reason":"Windows did not say"},"languageBar":{}}""");
        using var t = PageTest.Open("time", TypingPage.Page, new FakeRoad().Answer("syslang.get", pc.ToJsonString()));
        Assert.Equal((true, "Windows did not say"), (t[Ty + "perApp"].Disabled, t[Ty + "perApp"].Reason));
        foreach (var id in new[] { "defaultInput", "languageBar" }) Assert.Equal(("—", "Read only here: no reason came back"), (t[Ty + id].Value.Text, t[Ty + id].Reason));

        using var bad = PageTest.Open("time", TypingPage.Page, new FakeRoad().Answer("syslang.get", """{"ok":false,"reason":"it is away"}"""));
        foreach (var id in new[] { "autocorrect", "insights", "perApp", "defaultInput", "languageBar" }) Assert.Equal("The typing settings could not be read: it is away", bad[Ty + id].Reason);
        Assert.True(bad[Ty + "perApp"].Disabled); Assert.True(bad[Ty + "autocorrect"].Disabled);
    }

    [Fact]
    public void A_test_run_of_a_typing_switch_springs_back_and_says_so()
    {
        using var t = PageTest.Open("time", TypingPage.Page, new FakeRoad().Answer("syslang.get", Lang().ToJsonString()).Answer("syslang.setTyping", Dry).Answer("syslang.setPerAppInput", Dry));
        t.Page.Change(Ty + "insights", true); t.Page.Change(Ty + "perApp", true);
        foreach (var id in new[] { "insights", "perApp" }) { Assert.False(t[Ty + id].Value.On); Assert.Contains("nothing changed", Said(t, Ty + id), StringComparison.OrdinalIgnoreCase); }
    }

    [Fact]
    public void Speech_without_anything_installed_or_read_says_which()
    {
        using var none = PageTest.Open("time", SpeechPage.Page, new FakeRoad().Answer("syslang.get", """{"ok":true,"speech":{"voices":[],"recognizers":[],"defaultVoice":"Voice Nine"}}"""));
        Assert.Equal("Voice Nine", none[S + "defaultVoice"].Value.Text);
        Assert.Equal(("No voices are installed", "No speech recognizers are installed"), (none[S + "voices"].Empty, none[S + "recognizers"].Empty));
        var road = new FakeRoad(); var late = road.Hold("syslang.get");
        using var t = PageTest.Open("time", SpeechPage.Page, road);
        foreach (var id in new[] { "language", "defaultVoice", "voices", "recognizers" }) Assert.True(t[S + id].Waiting, id);
        late.Reply("""{"ok":false,"reason":"it is away"}""");
        foreach (var id in new[] { "language", "defaultVoice", "voices", "recognizers" }) Assert.Equal((false, "The speech settings could not be read: it is away"), (t[S + id].Waiting, t[S + id].Reason));
    }
}
