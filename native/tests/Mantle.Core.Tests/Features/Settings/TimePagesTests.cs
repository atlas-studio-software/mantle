using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Time &amp; language, its four pages, on a made-up PC (Electron: ui/settings/sections/time.test.js).</summary>
public partial class TimePagesTests
{
    // ---- a PC that remembers what it is told ----
    static JsonNode J(string s) => JsonNode.Parse(s)!;
    static JsonNode Clock() => J("""
        {"ok":true,"now":{"local":"2026-09-28T21:14:05","date":"Monday, September 28, 2026","time":"9:14:05 PM","timeShort":"9:14 PM"},
         "zone":{"key":"Pacific Standard Time","name":"(UTC-08:00) Pacific Time (US & Canada)","daylightName":"Pacific Daylight Time","offsetMinutes":-420,"daylightNow":true,"supportsDst":true,"dstAuto":true,"dstReason":null,"writable":true,"reason":null},
         "autoTime":{"on":false,"servers":["time.example.net","b.example.net"],"service":{"state":"stopped"},"lastGood":"2026-09-28T03:28:05","lastGoodReason":null,"reason":null},
         "autoZone":{"on":false,"works":true,"blocked":null,"reason":null},"clock":{"reason":null},"sync":{"server":"time.example.net","reason":null},
         "tray":{"showSeconds":{"on":false,"info":"not set: Windows' default (off) applies"},"clockHidden":{"on":false,"reason":null}},
         "extraClocks":[{"slot":1,"on":true,"name":"Tokyo office","zone":"Tokyo Standard Time","zoneName":"(UTC+09:00) Osaka, Sapporo, Tokyo","info":null},{"slot":2,"on":false,"name":null,"zone":null,"zoneName":null,"info":"not set up"}],
         "problems":[]}
        """);
    const string Zones = """{"ok":true,"zones":[{"zone":"Hawaiian Standard Time","name":"(UTC-10:00) Hawaii"},{"zone":"Tokyo Standard Time","name":"(UTC+09:00) Osaka, Sapporo, Tokyo"},{"zone":"Plain Time","name":""}]}""";
    static (PageTest T, FakeRoad Road, JsonNode Pc) DateTime(System.Action<JsonNode>? edit = null, System.Action<FakeRoad>? more = null)
    {
        var pc = Clock(); edit?.Invoke(pc);
        var road = new FakeRoad().Answer("systime.get", _ => pc.ToJsonString()).Answer("systime.zones", Zones);
        more?.Invoke(road);
        return (PageTest.Open("time", DateTimePage.Page, road), road, pc);
    }
    const string D = "time.datetime.", R = "time.region.", Ty = "time.typing.", S = "time.speech.";

    [Fact]
    public void Date_and_time_shows_the_clock_its_zone_its_server_and_the_extra_clocks()
    {
        var (t, road, pc) = DateTime(); using var _ = t;
        Assert.Equal("9:14 PM, Monday, September 28, 2026", t[D + "now"].Value.Text);
        Assert.Null(t[D + "now"].Reason);
        Assert.Equal(("Windows keeps the time you set", "You choose the time zone below"), (t[D + "autoTime"].Help, t[D + "autoZone"].Help));
        // the PC's own zone is not in the list: it comes first, by its own name; a zone without a name by its key
        Assert.Equal(["(UTC-08:00) Pacific Time (US & Canada)", "(UTC-10:00) Hawaii", "(UTC+09:00) Osaka, Sapporo, Tokyo", "Plain Time"], t[D + "zone"].Options.Select(o => o.Label));
        Assert.Equal(("Pacific Standard Time", "Now UTC−07:00 (Pacific Daylight Time)"), (t[D + "zone"].Value.Text, t[D + "zone"].Help));
        Assert.True(t[D + "dst"].Value.On);
        Assert.Equal("Last known good time 2026-09-28 03:28 · Time server: time.example.net", t[D + "sync"].Help);
        Assert.Equal((false, "not set: Windows' default (off) applies"), (t[D + "traySeconds"].Value.On, t[D + "traySeconds"].Info));
        Assert.Equal("Not hidden by a policy", t[D + "trayClock"].Value.Text);
        Assert.StartsWith("Read only here: Windows 11 keeps this switch", t[D + "trayClock"].Reason);
        Assert.Equal("Not read", t[D + "calendar"].Value.Text);
        Assert.StartsWith("Read only here: Windows keeps this choice", t[D + "calendar"].Reason);
        Assert.Equal((true, "Tokyo Standard Time", "Tokyo office"), (t[D + "clock1"].Value.On, t[D + "clock1.zone"].Value.Text, t[D + "clock1.name"].Value.Text));
        Assert.Equal((false, "Pacific Standard Time", "", "not set up"), (t[D + "clock2"].Value.On, t[D + "clock2.zone"].Value.Text, t[D + "clock2.name"].Value.Text, t[D + "clock2"].Info));
        Assert.Equal("No zone chosen yet: turning the clock on uses your own zone", t[D + "clock2.zone"].Info);

        pc["now"]!["timeShort"] = null; pc["problems"] = J("""["one","two"]""");
        t.AdvanceMs(15_000);   // the page's own pace; the zones are read once
        Assert.Equal(("9:14:05 PM, Monday, September 28, 2026", "one; two"), (t[D + "now"].Value.Text, t[D + "now"].Reason));
        Assert.Equal((2, 1), (road.Count("systime.get"), road.Count("systime.zones")));
    }

    [Fact]
    public void Google_calendar_stands_after_the_additional_clocks()
    {
        var (t, road, _) = DateTime(null, r => r.Answer("gcal.status", """{"ok":true,"enabled":true,"client":true,"canEncrypt":true,"signedIn":true,"account":"someone@example.com","calendars":[{"id":"b1","name":"Calendar B","on":true}]}""")); using var _ = t;
        var ids = t.Page.View.Rows.Select(r => r.Id).ToList();
        int first = ids.IndexOf(D + "gcal");
        Assert.True(first > 0);
        Assert.Equal(D + "clock2.name", ids[first - 1]);
        Assert.All(ids.Skip(first), id => Assert.StartsWith(D + "gcal", id));   // and nothing of the page's own after it
        Assert.Equal(["Additional clocks", "Google Calendar"], t.Page.View.Cards.Where(c => c.Title is "Additional clocks" or "Google Calendar").Select(c => c.Title));
        Assert.Equal("Signed in as someone@example.com", t[D + "gcal"].Value.Text);
        Assert.Contains(t.Page.View.Rows, r => r.Label == "Calendar B" && r.Value.On);
        Assert.Equal(1, road.Count("gcal.status"));
        road.Answer("gcal.status", """{"ok":true,"enabled":true,"client":true,"canEncrypt":true}"""); road.Push("gcal.status");   // the part's push reaches it here too
        Assert.Equal(("Not connected", 1), (t[D + "gcal"].Value.Text, road.Count("systime.get")));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("refused")]
    [InlineData("throws")]
    [InlineData("silent")]
    public void Without_the_calendar_part_the_rest_of_date_and_time_stands(string how)
    {
        var (t, road, _) = DateTime(null, r =>
        {
            if (how == "refused") r.Answer("gcal.status", """{"ok":false,"reason":"unknown command"}""");
            if (how == "throws") r.Answer("gcal.status", _ => throw new System.InvalidOperationException("made-up fault"));
            if (how == "silent") r.Hold("gcal.status");
        }); using var _ = t;
        Assert.Equal(("9:14 PM, Monday, September 28, 2026", null), (t[D + "now"].Value.Text, t[D + "now"].Reason));
        Assert.Equal(("Pacific Standard Time", false, 4), (t[D + "zone"].Value.Text, t[D + "zone"].Disabled, t[D + "zone"].Options.Count));
        Assert.Equal((true, "Tokyo office"), (t[D + "clock1"].Value.On, t[D + "clock1.name"].Value.Text));
        foreach (var id in new[] { "autoTime", "autoZone", "dst", "traySeconds", "clock1", "clock2" }) Assert.Equal((false, null), (t[D + id].Disabled, t[D + id].Reason));
        if (how == "throws")
        {
            Assert.False(string.IsNullOrEmpty(t[D + "gcal"].Reason));
            Assert.StartsWith("Your calendars could not be read: ", t[D + "gcal.cals"].Label);   // the list's own line carries the why itself
            return;
        }
        // the calendar's own line says it, and is all there is of it
        Assert.Equal([D + "gcal"], t.Page.View.Rows.Select(r => r.Id).Where(id => id.StartsWith(D + "gcal")));
        if (how == "silent") Assert.True(t[D + "gcal"].Waiting);
        else { Assert.Equal("Off", t[D + "gcal"].Value.Text); Assert.StartsWith("Mantle's Google Calendar part is not running", t[D + "gcal"].Reason); }
        Assert.Equal(1, road.Count("gcal.status"));
    }

    [Theory]
    [InlineData(true, """["a.example","b.example"]""", "running", "Windows syncs with a.example, b.example · Windows Time service running")]
    [InlineData(true, """["a.example"]""", "stopped", "Windows syncs with a.example · Windows Time service stopped (it starts itself when needed)")]
    [InlineData(true, "[]", null, "No time server is set")]
    [InlineData(false, """["a.example"]""", "stopped", "Windows keeps the time you set")]
    public void The_automatic_time_says_who_it_syncs_with(bool on, string servers, string? state, string help)
    {
        var (t, _, _) = DateTime(p => { p["autoTime"]!["on"] = on; p["autoTime"]!["servers"] = J(servers); p["autoTime"]!["service"]!["state"] = state; }); using var _ = t;
        Assert.Equal(help, t[D + "autoTime"].Help);
    }

    [Fact]
    public void What_windows_holds_back_is_greyed_with_why()
    {
        var (t, _, _) = DateTime(p =>
        {
            p["zone"]!["writable"] = false; p["zone"]!["reason"] = "Windows picks the zone"; p["clock"]!["reason"] = "it is set by itself"; p["sync"]!["reason"] = "no server";
            p["autoZone"]!["on"] = true; p["autoZone"]!["works"] = false; p["autoZone"]!["blocked"] = "location is off"; p["autoTime"]!["reason"] = "a policy sets this";
            p["autoTime"]!["lastGood"] = null; p["autoTime"]!["lastGoodReason"] = "never synced"; p["tray"]!["clockHidden"]!["on"] = true; p["tray"]!["clockHidden"]!["reason"] = "a policy";
        }); using var _ = t;
        Assert.Equal((true, "Read only here: Windows picks the zone"), (t[D + "zone"].Disabled, t[D + "zone"].Reason));
        Assert.Equal((true, "Read only here: Windows picks the zone"), (t[D + "dst"].Disabled, t[D + "dst"].Reason));
        Assert.Equal((true, "it is set by itself"), (t[D + "manual"].Disabled, t[D + "manual"].Reason));
        Assert.Equal((true, "no server", "Last good time not known (never synced) · Time server: time.example.net"), (t[D + "sync"].Disabled, t[D + "sync"].Reason, t[D + "sync"].Help));
        Assert.Equal((false, "location is off", "Windows picks the zone from your location"), (t[D + "autoZone"].Disabled, t[D + "autoZone"].Reason, t[D + "autoZone"].Help));
        Assert.Equal((true, "a policy sets this"), (t[D + "autoTime"].Disabled, t[D + "autoTime"].Reason));
        Assert.Equal(("Hidden by a policy", "a policy"), (t[D + "trayClock"].Value.Text, t[D + "trayClock"].Reason));
    }

    [Fact]
    public void A_zone_without_daylight_saving_says_so()
    {
        var (t, _, _) = DateTime(p => p["zone"]!["supportsDst"] = false); using var _ = t;
        Assert.Equal((true, "Read only here: this time zone has no daylight saving time"), (t[D + "dst"].Disabled, t[D + "dst"].Reason));
    }

    [Fact]
    public void When_the_clock_cannot_be_read_every_control_says_why_and_a_failed_zone_list_too()
    {
        using (var t = PageTest.Open("time", DateTimePage.Page, new FakeRoad().Answer("systime.get", """{"ok":false,"reason":"it is away"}""").Answer("systime.zones", Zones)))
            foreach (var id in new[] { "autoTime", "autoZone", "zone", "dst", "traySeconds", "manual", "sync" })
                Assert.Equal((true, "Date and time could not be read: it is away"), (t[D + id].Disabled, t[D + id].Reason));
        var (z, _, _) = DateTime(null, r => r.Answer("systime.zones", """{"ok":false,"reason":"no list"}""")); using var _ = z;
        Assert.Equal(("The time zones could not be read: no list", 1), (z[D + "zone"].Reason, z[D + "zone"].Options.Count));
    }

    [Fact]
    public void Zone_daylight_saving_and_the_tray_seconds_are_changed_and_read_again()
    {
        var (t, road, pc) = DateTime(); using var _ = t;
        road.Answer("systime.setZone", a => { pc["zone"]!["key"] = a!["zone"]!.GetValue<string>(); return """{"ok":true,"now":"Tokyo Standard Time"}"""; });
        t.Page.Change(D + "zone", "Tokyo Standard Time");
        Assert.Equal("""systime.setZone {"zone":"Tokyo Standard Time"}""", road.Last("systime.setZone"));
        Assert.Equal("Tokyo Standard Time", t[D + "zone"].Value.Text);
        int reads = road.Count("systime.get");
        t.AdvanceMs(400);
        Assert.Equal(reads + 1, road.Count("systime.get"));   // Windows moves the clock a moment later

        road.Answer("systime.setDst", a => { pc["zone"]!["dstAuto"] = a!["on"]!.GetValue<bool>(); return """{"ok":true,"now":false}"""; });
        t.Page.Change(D + "dst", false);
        Assert.Equal(("""systime.setDst {"on":false}""", false), (road.Last("systime.setDst"), t[D + "dst"].Value.On));
        road.Answer("systime.setTray", a => { pc["tray"]!["showSeconds"]!["on"] = a!["value"]!.GetValue<bool>(); return """{"ok":true,"now":true}"""; });
        t.Page.Change(D + "traySeconds", true);
        Assert.Equal(("""systime.setTray {"key":"showSeconds","value":true}""", true), (road.Last("systime.setTray"), t[D + "traySeconds"].Value.On));
    }

    [Fact]
    public void The_automatic_switches_and_the_sync_each_ask_one_administrator_and_a_no_springs_back()
    {
        var (t, road, pc) = DateTime(); using var _ = t;
        Assert.Equal("turn setting the time automatically on or off", DateTimePage.Page.Rows.Single(r => r.Id == D + "autoTime").Write!.Admin);
        Assert.Equal("turn setting the time zone automatically on or off", DateTimePage.Page.Rows.Single(r => r.Id == D + "autoZone").Write!.Admin);
        Assert.Equal("sync the clock with the time server now", DateTimePage.Page.Rows.Single(r => r.Id == D + "sync").Write!.Admin);
        Assert.Equal("set this PC's date and time", DateTimePage.Page.Rows.Single(r => r.Id == D + "manual.set").Write!.Admin);
        road.Answer("time.setAutoSync", """{"ok":false,"cancelled":true}""");
        t.Page.Change(D + "autoTime", true);
        Assert.Equal((false, "You said no to the administrator prompt; nothing changed."), (t[D + "autoTime"].Value.On, t[D + "autoTime"].Reason ?? t[D + "autoTime"].Info));
        Assert.Equal("""time.setAutoSync {"on":true}""", road.Last("time.setAutoSync"));
        road.Answer("time.setAutoZone", a => { pc["autoZone"]!["on"] = a!["on"]!.GetValue<bool>(); return """{"ok":true}"""; });
        t.Page.Change(D + "autoZone", true);
        Assert.Equal(("""time.setAutoZone {"on":true}""", true), (road.Last("time.setAutoZone"), t[D + "autoZone"].Value.On));
        road.Answer("time.syncNow", """{"ok":true}""");
        t.Page.Press(D + "sync");
        Assert.Equal((1, 1, 1), (road.Count("time.setAutoSync"), road.Count("time.setAutoZone"), road.Count("time.syncNow")));
    }

    [Fact]
    public void The_clock_is_set_by_hand_in_an_editor_that_opens_checks_the_words_and_closes()
    {
        var (t, road, _) = DateTime(); using var _ = t;
        Assert.False(t.Has(D + "manual.date"));
        t.Page.Press(D + "manual");
        Assert.Equal(("2026-09-28", "21:14:05"), (t[D + "manual.date"].Value.Text, t[D + "manual.time"].Value.Text));
        t.Page.Change(D + "manual.date", "28/09/2026");
        t.Page.Press(D + "manual.set");
        Assert.Equal("The date must look like 2026-09-28", t[D + "manual.set"].Reason);
        t.Page.Change(D + "manual.date", "2026-10-01"); t.Page.Change(D + "manual.time", "2pm");
        t.Page.Press(D + "manual.set");
        Assert.Equal("The time must look like 14:05 or 14:05:30", t[D + "manual.set"].Reason);
        Assert.Equal(0, road.Count("time.setClock"));

        t.Page.Change(D + "manual.time", "14:05");
        road.Answer("time.setClock", """{"ok":false,"cancelled":true}""");
        t.Page.Press(D + "manual.set");
        Assert.Equal(("2026-10-01", "14:05"), (t[D + "manual.date"].Value.Text, t[D + "manual.time"].Value.Text));   // a no keeps what was typed
        road.Answer("time.setClock", """{"ok":true}""");
        t.Page.Press(D + "manual.set");
        Assert.Equal("""time.setClock {"year":2026,"month":10,"day":1,"hour":14,"minute":5,"second":0}""", road.Last("time.setClock"));
        Assert.False(t.Has(D + "manual.set"));

        t.Page.Press(D + "manual");
        Assert.Equal("2026-09-28", t[D + "manual.date"].Value.Text);   // it opens with the clock's own time again
        t.Page.Press(D + "manual.cancel");
        Assert.False(t.Has(D + "manual.date"));
        Assert.Equal(2, road.Count("time.setClock"));
    }

    [Fact]
    public void An_extra_clock_is_sent_whole_with_the_own_zone_when_none_is_chosen()
    {
        var (t, road, pc) = DateTime(); using var _ = t;
        road.Answer("systime.setExtraClock", a =>
        {
            var c = pc["extraClocks"]![(int)a!["slot"]!.GetValue<int>() - 1]!;
            c["on"] = a["on"]!.GetValue<bool>(); c["zone"] = a["zone"]!.GetValue<string>(); c["name"] = a["name"]!.GetValue<string>(); c["info"] = null;
            return """{"ok":true}""";
        });
        t.Page.Change(D + "clock2", true);
        Assert.Equal("""systime.setExtraClock {"slot":2,"on":true,"zone":"Pacific Standard Time","name":""}""", road.Last("systime.setExtraClock"));
        t.Page.Change(D + "clock2.zone", "Hawaiian Standard Time");
        t.Page.Change(D + "clock2.name", "  Beach  ");
        Assert.Equal("""systime.setExtraClock {"slot":2,"on":true,"zone":"Hawaiian Standard Time","name":"Beach"}""", road.Last("systime.setExtraClock"));
        Assert.Equal("Beach", t[D + "clock2.name"].Value.Text);
        t.Page.Change(D + "clock1.name", "A name of 16 char");
        Assert.Equal("Windows allows at most 15 characters", t[D + "clock1.name"].Reason);
        Assert.Equal(3, road.Count("systime.setExtraClock"));
    }

    // ---- Language & region ----
    static JsonNode Region() => J("""
        {"ok":true,"locale":{"name":"en-US","display":"English (United States)","reason":null},"geo":{"code":"US","name":"United States","reason":null},
         "formats":{
          "shortDate":{"value":"yyyy-MM-dd","default":"M/d/yyyy","override":true,"options":[{"value":"yyyy-MM-dd","label":"2026-09-28"},{"value":"M/d/yyyy","label":"9/28/2026"}],"reason":null},
          "longDate":{"value":"D","default":"D","override":false,"options":[{"value":"D","label":"Monday"}],"reason":null},
          "shortTime":{"value":"H:mm","default":"H:mm","override":false,"options":[{"value":"h:mm tt","label":"9:14 PM"},{"value":"H:mm","label":"21:14"},{"value":"HH:mm","label":"21:14"}],"reason":null},
          "longTime":{"value":"T","default":"T","override":false,"options":[{"value":"T","label":"21:14:05"}],"reason":"a policy"},
          "firstDayOfWeek":{"value":"6","default":"6","override":false,"options":[{"value":"0","label":"Monday"},{"value":"6","label":"Sunday"}],"reason":null}},
         "overrides":["shortDate"],
         "preview":{"shortDate":"2026-09-28","currency":"$1.00","firstDay":"Sunday"},
         "systemLocale":{"name":"en-US","display":"English (United States)","reason":"it needs a restart"}}
        """);
    const string Lists = """{"ok":true,"locales":[{"locale":"en-GB","name":"English (United Kingdom)"},{"locale":"en-US","name":"English (United States)"}],"geos":[{"geo":"FR","name":"France"},{"geo":"US","name":"United States"}]}""";
    static JsonNode Lang() => J("""
        {"ok":true,"display":{"now":"en-US","name":"English (United States)","pending":"fr-FR","reason":"only at the next sign-in"},
         "languages":[{"tag":"en-US","name":"English (United States)","keyboards":[{"name":"US"},{"name":"Dvorak"}]},{"tag":"fr-FR","name":"French (France)","keyboards":[]}],
         "languagesReason":null,"addReason":"it is a download","orderReason":"the order is shown but not changed",
         "typing":[{"key":"autocorrect","label":"x","on":true,"info":"Not set on this PC","registry":"HKCU\\Software\\Made\\Up"},{"key":"insights","label":"x","on":false,"info":null,"registry":"HKCU\\Other"}],
         "keyboard":{"defaultInput":{"text":"Use language list (recommended)","reason":"not wired"},"perAppInput":{"on":false,"reason":null},"languageBar":{"text":"not set (default)","reason":"Windows' own"}},
         "speech":{"voices":[{"token":"V1","name":"Voice One","languageName":"English (United States)","gender":"Male","source":"Windows (OneCore)","isDefault":true},{"token":"V2","name":"Voice Two","language":"en-GB","gender":null,"source":"Desktop apps (SAPI 5)","isDefault":false}],
          "recognizers":[{"token":"R1","name":"Recognizer","languageName":"English (United States)","gender":null,"source":"SAPI"},{"token":"R2","name":"Another","languageName":"English (United States)","source":"SAPI"}],"defaultVoice":"V1","reason":"they are downloads"}}
        """);
    static (PageTest T, FakeRoad Road, JsonNode Pc) RegionOn(System.Action<JsonNode>? edit = null, System.Action<FakeRoad>? more = null)
    {
        var pc = Region(); edit?.Invoke(pc);
        var road = new FakeRoad().Answer("sysregion.get", _ => pc.ToJsonString()).Answer("sysregion.lists", Lists).Answer("syslang.get", Lang().ToJsonString())
            .Answer("sysregion.preview", """{"ok":true,"display":"English (United Kingdom)","preview":{"shortDate":"28/09/2026","currency":"£1.00","firstDay":"Monday"}}""");
        more?.Invoke(road);
        return (PageTest.Open("time", RegionPage.Page, road), road, pc);
    }

    [Fact]
    public void Language_and_region_shows_the_languages_the_formats_and_a_sample()
    {
        var (t, _, _) = RegionOn(); using var _ = t;
        Assert.Equal(("English (United States)", "Read only here: only at the next sign-in", "Changes to fr-FR at your next sign-in"), (t[R + "display"].Value.Text, t[R + "display"].Reason, t[R + "display"].Info));
        Assert.Equal([("English (United States)", "First choice", "Keyboards: US, Dvorak"), ("French (France)", null, "No keyboards listed")], t[R + "languages"].Items.Select(i => (i.Item.Label, i.Item.Value, i.Item.Help)));
        Assert.Equal("Read only here: the order is shown but not changed", t[R + "languagesWhy"].Label);
        Assert.Equal((true, "Read only here: it is a download"), (t[R + "addLanguage"].Disabled, t[R + "addLanguage"].Reason));
        Assert.Equal(("US", 2), (t[R + "country"].Value.Text, t[R + "country"].Options.Count));
        Assert.Equal("en-US", t[R + "format"].Value.Text);
        Assert.Equal(("Your regional format now", "2026-09-28", "—"), (t[R + "preview"].Value.Text, t[R + "preview.shortDate"].Value.Text, t[R + "preview.calendar"].Value.Text));
        Assert.Equal("Custom: the regional format's own is 9/28/2026", t[R + "shortDate"].Info);
        Assert.Equal(["9:14 PM", "21:14  (H:mm)", "21:14  (HH:mm)"], t[R + "shortTime"].Options.Select(o => o.Label));
        Assert.Equal((true, "a policy"), (t[R + "longTime"].Disabled, t[R + "longTime"].Reason));
        Assert.Equal((true, "Windows did not report this format"), (t[R + "measure"].Disabled, t[R + "measure"].Reason));
        Assert.Equal((false, "1 custom format (resetting also re-applies the regional format)"), (t[R + "reset"].Disabled, t[R + "reset"].Info));
        Assert.Equal(("English (United States)", "Read only here: it needs a restart"), (t[R + "systemLocale"].Value.Text, t[R + "systemLocale"].Reason));
        t.AdvanceMs(120_000);
        Assert.Equal(1, t.Road.Count("sysregion.get"));   // nothing here moves by itself
    }

    [Fact]
    public void Another_format_can_be_looked_at_without_changing_a_thing()
    {
        var (t, road, _) = RegionOn(); using var _ = t;
        Assert.Equal(0, road.Count("sysregion.preview"));
        t.Page.Change(R + "previewAs", "en-GB");
        Assert.Equal("""sysregion.preview {"locale":"en-GB"}""", road.Last("sysregion.preview"));
        Assert.Equal(("English (United Kingdom)", "28/09/2026", "Monday", "—"), (t[R + "preview"].Value.Text, t[R + "preview.shortDate"].Value.Text, t[R + "preview.firstDay"].Value.Text, t[R + "preview.number"].Value.Text));
        Assert.Equal("en-US", t[R + "format"].Value.Text);
        t.Page.Hide(); t.Page.Show();
        Assert.Equal("en-GB", t[R + "previewAs"].Value.Text);   // a new reading does not take it away
        t.Page.Change(R + "previewAs", "en-US");
        Assert.Equal(("Your regional format now", "2026-09-28"), (t[R + "preview"].Value.Text, t[R + "preview.shortDate"].Value.Text));
        Assert.DoesNotContain(road.Calls, c => c.Contains(".set"));
    }

    [Fact]
    public void A_test_run_shows_what_the_picked_format_would_have_done()
    {
        var (t, road, _) = RegionOn(); using var _ = t;
        road.Answer("sysregion.setLocale", """{"ok":true,"dryRun":true,"reason":"test run: nothing was changed","preview":{"shortDate":"28/09/2026","firstDay":"Monday"}}""");
        t.Page.Change(R + "format", "en-GB");
        Assert.Equal("en-US", t[R + "format"].Value.Text);   // nothing changed, and the row does not claim it did
        Assert.EndsWith("(a test run: shown, not applied)", t[R + "preview"].Value.Text);
        Assert.Equal(("28/09/2026", "Monday"), (t[R + "preview.shortDate"].Value.Text, t[R + "preview.firstDay"].Value.Text));
        t.AdvanceMs(1000);
        Assert.Equal("28/09/2026", t[R + "preview.shortDate"].Value.Text);   // the page's own second reading does not take it away
        t.Page.Change(R + "previewAs", "en-GB");
        Assert.Equal("English (United Kingdom)", t[R + "preview"].Value.Text);
        t.Page.Change(R + "previewAs", "en-US");
        Assert.Equal(("Your regional format now", "2026-09-28"), (t[R + "preview"].Value.Text, t[R + "preview.shortDate"].Value.Text));
    }

    [Theory]
    [InlineData("firstDay", "firstDayOfWeek", "0")]
    [InlineData("shortDate", "shortDate", "M/d/yyyy")]
    [InlineData("shortTime", "shortTime", "HH:mm")]
    public void A_format_is_changed_by_its_own_key(string row, string key, string value)
    {
        var (t, road, pc) = RegionOn(); using var _ = t;
        road.Answer("sysregion.setFormat", a => { pc["formats"]![key]!["value"] = a!["value"]!.GetValue<string>(); return $$"""{"ok":true,"now":"{{value}}"}"""; });
        t.Page.Change(R + row, value);
        Assert.Equal($$"""sysregion.setFormat {"key":"{{key}}","value":"{{value}}"}""", road.Last("sysregion.setFormat"));
        Assert.Equal(value, t[R + row].Value.Text);
    }

    [Theory]
    [InlineData("longDate")]
    [InlineData("longTime")]
    [InlineData("measure")]
    public void The_other_formats_send_their_own_key_too(string key)
    {
        var (t, road, pc) = RegionOn(p => p["formats"]![key] = J("""{"value":"a","default":"a","override":false,"options":[{"value":"a","label":"A"},{"value":"b","label":"B"}],"reason":null}""")); using var _ = t;
        road.Answer("sysregion.setFormat", """{"ok":false,"reason":"Windows said no"}""");
        t.Page.Change(R + key, "b");
        Assert.Equal($$"""sysregion.setFormat {"key":"{{key}}","value":"b"}""", road.Last("sysregion.setFormat"));
        Assert.Equal(("a", "Windows said no"), (t[R + key].Value.Text, t[R + key].Reason));
    }

    [Fact]
    public void Country_format_and_reset_are_sent_and_the_page_reads_again()
    {
        var (t, road, pc) = RegionOn(); using var _ = t;
        road.Answer("sysregion.setGeo", a => { pc["geo"]!["code"] = "FR"; return """{"ok":true,"now":"FR"}"""; });
        t.Page.Change(R + "country", "FR");
        Assert.Equal(("""sysregion.setGeo {"geo":"FR"}""", "FR"), (road.Last("sysregion.setGeo"), t[R + "country"].Value.Text));
        road.Answer("sysregion.setLocale", a => { pc["locale"]!["name"] = a!["locale"]!.GetValue<string>(); pc["overrides"] = new JsonArray(); return """{"ok":true}"""; });
        t.Page.Press(R + "reset");
        Assert.Equal("""sysregion.setLocale {"locale":"en-US"}""", road.Last("sysregion.setLocale"));
        Assert.Equal((true, "No custom formats: every format is the regional format's own"), (t[R + "reset"].Disabled, t[R + "reset"].Info));
        t.Page.Change(R + "format", "en-GB");
        Assert.Equal(("""sysregion.setLocale {"locale":"en-GB"}""", "en-GB"), (road.Last("sysregion.setLocale"), t[R + "format"].Value.Text));
        int reads = road.Count("sysregion.get"); t.AdvanceMs(400);
        Assert.True(road.Count("sysregion.get") > reads);
    }

    [Fact]
    public void Each_part_of_the_region_page_that_cannot_be_read_says_so_by_itself()
    {
        const string no = """{"ok":false,"reason":"it is away"}""";
        var (t, _, _) = RegionOn(null, r => r.Answer("sysregion.get", no).Answer("syslang.get", no)); using var _ = t;
        foreach (var id in new[] { "country", "format", "previewAs", "firstDay", "shortDate", "longDate", "shortTime", "longTime", "measure", "reset" })
            Assert.Equal((true, "The regional format could not be read: it is away"), (t[R + id].Disabled, t[R + id].Reason));
        Assert.Equal("The languages could not be read: it is away", t[R + "display"].Reason);
        var (l, _, _) = RegionOn(null, r => r.Answer("sysregion.lists", no)); using var __ = l;
        Assert.Equal((true, "The lists of formats and regions could not be read: it is away"), (l[R + "format"].Disabled, l[R + "format"].Reason));
        Assert.Equal("English (United States)", Assert.Single(l[R + "format"].Options).Label);
        var (e, _, _) = RegionOn(null, r => { var x = Lang(); x["languages"] = new JsonArray(); x["languagesReason"] = "none came back"; r.Answer("syslang.get", x.ToJsonString()); }); using var ___ = e;
        Assert.Equal((0, "none came back"), (e[R + "languages"].Items.Count, e[R + "languages"].Reason));
    }

    // ---- Typing and Speech ----
    [Fact]
    public void Typing_shows_what_the_sidecar_lists_and_changes_one_switch_at_a_time()
    {
        var pc = Lang();
        var road = new FakeRoad().Answer("syslang.get", _ => pc.ToJsonString());
        using var t = PageTest.Open("time", TypingPage.Page, road);
        Assert.Equal((true, "Not set on this PC", @"HKCU\Software\Made\Up"), (t[Ty + "autocorrect"].Value.On, t[Ty + "autocorrect"].Info, t[Ty + "autocorrect"].Help));
        Assert.False(t.Has(Ty + "highlight"));   // not in the answer
        Assert.Equal(("Use language list (recommended)", "Read only here: not wired"), (t[Ty + "defaultInput"].Value.Text, t[Ty + "defaultInput"].Reason));
        Assert.Equal("Not set (default)", t[Ty + "languageBar"].Value.Text);
        road.Answer("syslang.setTyping", a => { pc["typing"]![0]!["on"] = a!["value"]!.GetValue<bool>(); return """{"ok":true,"now":false}"""; });
        t.Page.Change(Ty + "autocorrect", false);
        Assert.Equal(("""syslang.setTyping {"key":"autocorrect","value":false}""", false), (road.Last("syslang.setTyping"), t[Ty + "autocorrect"].Value.On));
        road.Answer("syslang.setPerAppInput", a => { pc["keyboard"]!["perAppInput"]!["on"] = true; return """{"ok":true,"now":true}"""; });
        t.Page.Change(Ty + "perApp", true);
        Assert.Equal(("""syslang.setPerAppInput {"on":true}""", true), (road.Last("syslang.setPerAppInput"), t[Ty + "perApp"].Value.On));
        road.Answer("syslang.setTyping", """{"ok":false,"reason":"Windows refused"}""");
        t.Page.Change(Ty + "insights", true);
        Assert.Equal((false, "Windows refused"), (t[Ty + "insights"].Value.On, t[Ty + "insights"].Reason));
    }

    [Fact]
    public void The_emoji_panel_and_whether_it_closes_are_switched_on_the_typing_page()
    {
        bool on = true, close = false;
        string Mantle() => new JsonObject { ["ok"] = true, ["features"] = new JsonArray(new JsonObject { ["name"] = "emoji", ["label"] = "Emoji", ["enabled"] = on, ["ok"] = true, ["running"] = on,
            ["options"] = new JsonArray(new JsonObject { ["key"] = "closeAfterInsert", ["label"] = "Close after picking", ["value"] = close }) }) }.ToJsonString();
        var road = new FakeRoad().Answer("syslang.get", Lang().ToJsonString()).Answer("settings.mantle", _ => Mantle())
            .Answer("settings.enable", a => { on = (bool)a!["on"]!; return new JsonObject { ["ok"] = true, ["feature"] = new JsonObject { ["enabled"] = on } }.ToJsonString(); })
            .Answer("settings.option", a => { close = (bool)a!["value"]!; return new JsonObject { ["ok"] = true, ["option"] = new JsonObject { ["value"] = close } }.ToJsonString(); });
        using var t = PageTest.Open("time", TypingPage.Page, road);
        Assert.Equal((true, false, false), (t[Ty + "emoji"].Value.On, t[Ty + "emojiClose"].Value.On, t[Ty + "emojiClose"].Disabled));
        t.Page.Change(Ty + "emojiClose", true);
        Assert.Equal("""settings.option {"feature":"emoji","key":"closeAfterInsert","value":true}""", road.Last("settings.option"));
        Assert.True(t[Ty + "emojiClose"].Value.On);
        t.Page.Change(Ty + "emoji", false);
        Assert.Equal("""settings.enable {"feature":"emoji","on":false}""", road.Last("settings.enable"));
        Assert.Equal((false, true, true), (t[Ty + "emoji"].Value.On, t[Ty + "emojiClose"].Value.On, t[Ty + "emojiClose"].Disabled));   // kept for when it is on again

        using var none = PageTest.Open("time", TypingPage.Page, new FakeRoad().Answer("syslang.get", Lang().ToJsonString()).Answer("settings.mantle", """{"ok":true,"features":[]}"""));
        Assert.True(none[Ty + "emoji"].Disabled); Assert.False(none.Has(Ty + "emojiClose"));
    }

    [Fact]
    public void Typing_has_a_row_for_each_of_the_nine_switches()
    {
        var pc = Lang();
        string[] keys = ["touchSuggestions", "hwSuggestions", "multilingual", "autocorrect", "highlight", "hwAutocorrect", "spaceAfter", "doubleTapPeriod", "insights"];
        pc["typing"] = new JsonArray(keys.Select(k => (JsonNode)new JsonObject { ["key"] = k, ["on"] = true }).ToArray());
        var road = new FakeRoad().Answer("syslang.get", _ => pc.ToJsonString()).Answer("syslang.setTyping", """{"ok":true,"now":false}""");
        using var t = PageTest.Open("time", TypingPage.Page, road);
        foreach (var k in keys) { t.Page.Change(Ty + k, false); Assert.Equal($$"""syslang.setTyping {"key":"{{k}}","value":false}""", road.Last("syslang.setTyping")); }
    }

    [Fact]
    public void Speech_lists_the_voices_and_what_can_listen()
    {
        using var t = PageTest.Open("time", SpeechPage.Page, new FakeRoad().Answer("syslang.get", Lang().ToJsonString()));
        Assert.Equal(("English (United States)", "Read only here: they are downloads"), (t[S + "language"].Value.Text, t[S + "language"].Reason));
        Assert.Equal("Voice One", t[S + "defaultVoice"].Value.Text);
        Assert.StartsWith("Read only here: Mantle lists the voices", t[S + "defaultVoice"].Reason);
        Assert.Equal([("Voice One", "Default", "English (United States) · Male · Windows (OneCore)"), ("Voice Two", null, "en-GB · Desktop apps (SAPI 5)")], t[S + "voices"].Items.Select(i => (i.Item.Label, i.Item.Value, i.Item.Help)));
        Assert.Equal(2, t[S + "recognizers"].Items.Count);
        Assert.Equal("Read only here: they are downloads", t[S + "why"].Label);
        using var none = PageTest.Open("time", SpeechPage.Page, new FakeRoad().Answer("syslang.get", """{"ok":true,"speech":{"voices":[],"recognizers":[]}}"""));
        Assert.Equal(("None installed", "Not set"), (none[S + "language"].Value.Text, none[S + "defaultVoice"].Value.Text));
        using var bad = PageTest.Open("time", SpeechPage.Page, new FakeRoad().Answer("syslang.get", """{"ok":false,"reason":"it is away"}"""));
        Assert.Equal("The speech settings could not be read: it is away", bad[S + "language"].Reason);
    }

    [Theory]
    [InlineData("", "k45h")]
    [InlineData("a", "k3t1g")]
    [InlineData("App One\u00e9", "kkieend")]
    public void An_items_key_is_the_letters_electron_makes(string text, string key) => Assert.Equal(key, HashKey.Of(text));

    [Fact]
    public void A_dry_run_springs_every_kind_of_control_back()
    {
        const string Dry = """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}""";
        var (t, road, _) = DateTime(); using var _ = t;
        var zone = t[D + "zone"].Value.Text;
        foreach (var verb in new[] { "time.setAutoSync", "time.syncNow", "systime.setZone" }) road.Answer(verb, Dry);
        t.Page.Change(D + "autoTime", !t[D + "autoTime"].Value.On); t.Page.Change(D + "zone", "Hawaiian Standard Time"); t.Page.Press(D + "sync");
        Assert.Equal(zone, t[D + "zone"].Value.Text);
        foreach (var id in new[] { "autoTime", "zone", "sync" })
            Assert.Contains("nothing changed", t[D + id].Info ?? t[D + id].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((1, 1, 1), (road.Count("time.setAutoSync"), road.Count("time.syncNow"), road.Count("systime.setZone")));
    }

    [Fact]
    public void The_section_has_its_four_pages_in_order()
    {
        PageDef[] all = [DateTimePage.Page, RegionPage.Page, TypingPage.Page, SpeechPage.Page];
        Assert.Equal(["Date & time", "Language & region", "Typing", "Speech"], all.OrderBy(p => p.Order).Select(p => p.Title));
        Assert.Equal(("time", "Time & language", 70), (TimeSection.Section.Id, TimeSection.Section.Title, TimeSection.Section.Order));
    }
}
