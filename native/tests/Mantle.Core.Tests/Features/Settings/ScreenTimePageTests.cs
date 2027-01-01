using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Features.Tray;
using Xunit;
using static Mantle.Core.Features.Settings.Sections.ScreenTimeWords;

namespace Mantle.Core.Tests.Features.Settings;

// USE-048: Settings, Screen time (ui/settings/sections/screentime.js), over written answers of usage.screentime.*.
public class ScreenTimePageTests
{
    const string Png = "data:image/png;base64,iVBORw0KGgo=", Today = "2026-11-18";
    static JsonObject App(string key, string name, int seconds, string? icon = null) => new() { ["key"] = key, ["name"] = name, ["icon"] = icon, ["seconds"] = seconds };
    static JsonObject Day(string date, int total, params JsonObject[] apps) => new() { ["date"] = date, ["totalSec"] = total, ["apps"] = new JsonArray(apps) };
    static JsonObject Hours(JsonObject day, params (int Hour, int Seconds)[] at)
    {
        day["hours"] = new JsonArray(Enumerable.Range(0, 24).Select(h => (JsonNode?)at.Where(x => x.Hour == h).Sum(x => x.Seconds)).ToArray());
        return day;
    }
    /// Wed 18 Nov 2026, with a week behind it.
    static JsonObject Full()
    {
        var days = new[] { ("2026-11-12", 0), ("2026-11-13", 3600), ("2026-11-14", 40), ("2026-11-15", 14400), ("2026-11-16", 7800), ("2026-11-17", 5400) }
            .Select(d => d.Item2 == 0 ? Day(d.Item1, 0) : Day(d.Item1, d.Item2, App("editor.exe", "Made-up Editor", d.Item2)))
            .Append(Day(Today, 7200, App("editor.exe", "Made-up Editor", 4320)));
        return new()
        {
            ["ok"] = true, ["on"] = true, ["idleMin"] = 5, ["keptDays"] = 30, ["paused"] = null, ["notes"] = new JsonArray(), ["current"] = new JsonObject { ["key"] = "editor.exe", ["name"] = "Made-up Editor" },
            ["today"] = Hours(Day(Today, 7200, App("player.exe", "Made-up Player", 2880), App("editor.exe", "Made-up Editor", 4320, Png), App("gone.exe", "Never", 0)), (9, 1800), (14, 2880), (15, 2520)),
            ["days"] = new JsonArray(days.ToArray<JsonNode?>()),
        };
    }
    static JsonObject With(JsonObject o, string key, JsonNode? v) { o[key] = v; return o; }
    /// On or off with nothing kept.
    static JsonObject Nothing(bool on) => With(With(With(With(Full(), "on", on), "today", Day(Today, 0)), "days", new JsonArray(Day("2026-11-17", 0), Day(Today, 0))), "paused", on ? null : "off");
    static FakeRoad Road(JsonObject get) => new FakeRoad().Answer("usage.screentime.get", _ => get.ToJsonString());
    static PageTest Open(FakeRoad road) => PageTest.Open("screentime", ScreenTimePage.Page, road);
    static PageTest Open(JsonObject get) => Open(Road(get));
    static string[] Cards(PageTest t) => t.Page.View.Cards.Select(c => c.Title ?? "").ToArray();
    static string[] States(PageTest t) => new[] { "loading", "off", "retry", "turnon", "empty", "today" }.Where(x => t.Has("screentime." + x)).ToArray();
    static Reading Read(string json) => FakeRoad.Read(json);

    // ---- the words ----

    [Theory]
    [InlineData(null, "0 min"), InlineData(0d, "0 min"), InlineData(-5d, "0 min"), InlineData(double.NaN, "0 min"), InlineData(40d, "under a minute"), InlineData(60d, "1 min"), InlineData(480d, "8 min")]
    [InlineData(3569d, "59 min"), InlineData(3570d, "1 h"), InlineData(4320d, "1 h 12 min"), InlineData(7200d, "2 h"), InlineData(90000d, "25 h")]
    public void A_time_in_words(double? seconds, string said) => Assert.Equal(said, Duration(seconds));

    [Theory]
    [InlineData("2026-11-18", "Today", "Today"), InlineData("2026-11-17", "Yesterday", "Tue"), InlineData("2026-11-16", "Mon 16 Nov", "Mon"), InlineData("2026-02-30", "2026-02-30", "?"), InlineData("", "A day", "?"), InlineData(null, "A day", "?")]
    public void A_day_in_words(string? date, string name, string brief) => Assert.Equal((name, brief), (DayName(date, Today), DayShort(date, Today)));

    [Fact]
    public void Yesterday_is_yesterday_over_a_new_year_and_over_a_clock_change()
    {
        Assert.Equal("Yesterday", DayName("2026-12-31", "2027-01-01"));
        Assert.Equal(1, Ago("2026-03-29", "2026-03-30")); Assert.Equal(1, Ago("2026-10-25", "2026-10-26"));
    }

    [Theory]
    [InlineData(0, "12 am"), InlineData(6, "6 am"), InlineData(12, "12 pm"), InlineData(13, "1 pm"), InlineData(24, "12 am")]
    public void An_hour_in_words(int hour, string said) => Assert.Equal(said, Hour(hour));

    [Fact]
    public void Apps_go_by_time_and_only_a_picture_address_is_a_picture()
    {
        var apps = Apps(Read("""{"a":[{"key":"b.exe","name":"B","seconds":60},{"key":"z.exe","name":"  ","seconds":60,"icon":"C:\\x\\z.png","title":"a secret"},{"key":"c.exe","name":"C","seconds":180,"icon":"data:image/png;base64,AA=="},{"key":"n.exe","name":"N","seconds":0}]}""").List("a"), 200, "today");
        Assert.Equal(["c.exe", "z.exe", "b.exe"], apps.Select(a => a.Key));   // the same time: by name
        Assert.Equal(["data:image/png;base64,AA==", null, null], apps.Select(a => a.Picture)); Assert.Equal("An app", apps[1].Label);
        Assert.Equal((0.6, "60% of today", "3 min"), (apps[0].Share, apps[0].ShareName, apps[0].Value));   // 300 s of apps in a day said to be 200: of the 300
        Assert.DoesNotContain("secret", string.Join("|", apps));
    }

    [Theory]
    [InlineData("""{"ok":true,"cleared":1}""", "Cleared 1 day of screen time"), InlineData("""{"ok":true,"cleared":4}""", "Cleared 4 days of screen time")]
    [InlineData("""{"ok":true,"cleared":0}""", "There was no screen time to clear"), InlineData("""{"ok":true}""", "Cleared your screen time history")]
    public void What_was_cleared(string answer, string said) => Assert.Equal(said, Cleared(Read(answer)));

    // ---- the states ----

    [Fact]
    public void Until_it_answers_it_says_that_it_reads_and_nothing_can_be_pressed()
    {
        var road = new FakeRoad(); var late = road.Hold("usage.screentime.get");
        using var t = Open(road);
        Assert.Equal(["loading"], States(t));
        Assert.Equal("Reading your screen time…", t["screentime.loading"].Label);
        Assert.True(t["screentime.record"].Disabled); Assert.True(t["screentime.clear"].Disabled);
        late.Reply(Full().ToJsonString());
        Assert.Equal(["today"], States(t));
        Assert.Equal((true, false, "Recording now: Made-up Editor"), (t["screentime.record"].Value.On, t["screentime.record"].Disabled, t["screentime.record"].Info));
    }

    [Fact]
    public void The_feature_off_says_so_and_where_its_switch_is_and_that_is_true()
    {
        using var t = Open(new JsonObject { ["ok"] = false, ["off"] = true, ["reason"] = "Power use and screen time is off: turn it on in Mantle's tray menu" });
        Assert.Equal(["off"], States(t));
        Assert.Equal("Power use and screen time is off: turn it on in Mantle's tray menu", t["screentime.off"].Label);
        Assert.Equal((true, false, true), (t["screentime.record"].Disabled, t["screentime.record"].Value.On, t["screentime.clear"].Disabled));
        Assert.False(t.Page.View.Failed);   // off is not a failure: no "Try again"

        string where = t["screentime.off.where"].Label, label = Mantle.Core.Commands.Catalogs.Features.Single(f => f.Name == "usage").Label;
        var tray = TrayModel.Template(new TrayInputs(false, false, [], null, "up", false, true, true, true, [new TrayItem(TrayItemKind.Checkbox, label)], null));
        Assert.Contains(Assert.Single(tray, i => i.Label == "Features").Submenu!, i => i.Label == label);
        Assert.Equal("Its switch is in Mantle’s tray menu, under Features: " + label, where);
    }

    [Fact]
    public void A_failed_read_says_why_and_Try_again_reads_again()
    {
        var road = Road(new() { ["ok"] = false, ["reason"] = "Mantle is closing" });
        using var t = Open(road);
        Assert.Equal(["retry"], States(t));
        Assert.Equal(("Screen time could not be read", "Mantle is closing"), (t["screentime.retry"].Label, t["screentime.retry"].Reason));
        road.Answer("usage.screentime.get", Full().ToJsonString());
        t.Page.Press("screentime.retry");
        Assert.Equal(["today"], States(t));
        Assert.Equal(2, road.Count("usage.screentime.get"));
    }

    [Fact]
    public void Off_and_never_on_it_invites_and_one_press_turns_it_on()
    {
        var road = Road(Nothing(false)).Answer("usage.screentime.set", """{"ok":true,"on":true}""");
        using var t = Open(road);
        Assert.Equal(["turnon"], States(t));
        Assert.Equal((false, "Nothing is recorded until you turn it on."), (t["screentime.record"].Value.On, t["screentime.record"].Info));
        Assert.Equal((true, "Nothing is kept yet"), (t["screentime.clear"].Disabled, t["screentime.clear"].Info));
        Assert.Equal(["", "", "History"], Cards(t));
        road.Answer("usage.screentime.get", Nothing(true).ToJsonString());
        t.Page.Press("screentime.turnon");
        Assert.Equal("""usage.screentime.set {"on":true}""", road.Last("usage.screentime.set"));
        Assert.Equal(["empty"], States(t));
        Assert.True(t["screentime.record"].Value.On);
    }

    [Theory]
    [InlineData("screentime.turnon"), InlineData("screentime.record")]
    public void A_switch_that_was_refused_goes_back_and_says_why(string row)
    {
        using var t = Open(Road(Nothing(false)).Answer("usage.screentime.set", """{"ok":false,"reason":"The setting was not saved"}"""));
        if (row == "screentime.record") t.Page.Change(row, true); else t.Page.Press(row);
        Assert.Equal((false, "The setting was not saved"), (t["screentime.record"].Value.On, t[row].Reason));
        Assert.Equal(["turnon"], States(t));
    }

    [Fact]
    public void Turned_off_with_history_it_keeps_showing_it()
    {
        var road = Road(Full()).Answer("usage.screentime.set", """{"ok":true,"on":false}""");
        using var t = Open(road);
        road.Answer("usage.screentime.get", With(With(Full(), "on", false), "paused", "off").ToJsonString());
        t.Page.Change("screentime.record", false);
        Assert.Equal("""usage.screentime.set {"on":false}""", road.Last("usage.screentime.set"));
        Assert.Equal((false, "Nothing is being recorded. The history below stays until you clear it."), (t["screentime.record"].Value.On, t["screentime.record"].Info));
        Assert.Equal(["today"], States(t));
        Assert.False(t["screentime.clear"].Disabled);
    }

    [Theory]
    [InlineData("locked", "Paused: the PC is locked"), InlineData("asleep", "Paused: the PC is asleep"), InlineData("idle", "Paused: no input for 7 min")]
    public void A_pause_says_why(string paused, string said)
    {
        using var t = Open(With(With(Full(), "paused", paused), "idleMin", 7));
        Assert.Equal(said, t["screentime.record"].Info);
        Assert.Contains("(no input for 7 min)", t["screentime.privacy"].Label);
    }

    [Fact]
    public void What_the_feature_has_to_say_is_said()
    {
        using var t = Open(With(Full(), "notes", new JsonArray("Mantle's helper program is restarting; try again in a moment", "Screen time may count too much: one.")));
        Assert.Equal(("Mantle's helper program is restarting; try again in a moment", "Screen time may count too much: one."), (t["screentime.note0"].Label, t["screentime.note1"].Label));
        Assert.False(t.Has("screentime.note2"));
    }

    // ---- today and the week ----

    [Fact]
    public void Today_in_total_by_hour_and_by_app()
    {
        using var t = Open(Full());
        Assert.Equal(["", "Today", "Last 7 days", "History"], Cards(t));
        Assert.Equal("2 h", t["screentime.today"].Value.Text);
        var hours = ((ColumnsData)t["screentime.hours"].Data!).Columns;
        Assert.Equal(24, hours.Count);
        Assert.Equal(["12 am", "6 am", "12 pm", "6 pm"], hours.Select(h => h.Label).Where(l => l != ""));
        Assert.Equal((1d, "2 pm, 48 min", 0d, null), (hours[14].Share, hours[14].Name, hours[3].Share, hours[14].Value));
        Assert.Equal("Most between 2 pm and 3 pm, 48 min", t["screentime.hours"].Help);
        Assert.Equal(["Made-up Editor 1 h 12 min 60% of today", "Made-up Player 48 min 40% of today"], t["screentime.today.apps"].Items.Select(i => $"{i.Item.Label} {i.Item.Value} {i.Item.ShareName}"));
        Assert.Equal((Png, null), (t["screentime.today.apps"].Items[0].Item.Picture, t["screentime.today.apps"].Items[1].Item.Picture));
    }

    [Fact]
    public void Nothing_by_hour_draws_no_flat_chart()
    {
        using var t = Open(With(Full(), "today", Day(Today, 0)));
        Assert.False(t.Has("screentime.hours"));
        Assert.Equal("Nothing recorded yet today", t["screentime.today.apps"].Empty);
    }

    [Fact]
    public void A_day_of_the_week_is_picked_and_stays_picked_over_the_next_answer()
    {
        var road = Road(Full());
        using var t = Open(road);
        var week = ((ColumnsData)t["screentime.week"].Data!).Columns;
        Assert.Equal("Thu Fri Sat Sun Mon Tue Today", string.Join(" ", week.Select(c => c.Label)));
        Assert.Equal(("Mon 16 Nov, 2 h 10 min", "2 h 10 min", "Yesterday, Tue 17 Nov, 1 h 30 min", 1d), (week[4].Name, week[4].Value, week[5].Name, week[3].Share));
        Assert.Equal((Today, "Today", "2 h", 2), (t["screentime.week"].Value.Text, t["screentime.day"].Label, t["screentime.day"].Value.Text, t["screentime.day.apps"].Items.Count));   // today has every app, its column's own list only one

        t.Page.Change("screentime.week", "2026-11-16");
        Assert.Equal(("2026-11-16", "Mon 16 Nov", "2 h 10 min"), (t["screentime.week"].Value.Text, t["screentime.day"].Label, t["screentime.day"].Value.Text));
        Assert.Equal("100% of that day", Assert.Single(t["screentime.day.apps"].Items).Item.ShareName);
        t.AdvanceMs(60_000);
        Assert.Equal(("2026-11-16", 2), (t["screentime.week"].Value.Text, road.Count("usage.screentime.get")));   // and picking asked nothing

        t.Page.Change("screentime.week", "2026-11-12");
        Assert.Equal("Nothing recorded that day", t["screentime.day.apps"].Empty);
        var next = Full(); ((JsonArray)next["days"]!).RemoveAt(0);
        road.Answer("usage.screentime.get", next.ToJsonString());
        t.AdvanceMs(60_000);
        Assert.Equal((Today, "Today"), (t["screentime.week"].Value.Text, t["screentime.day"].Label));   // the picked day left the week
    }

    [Fact]
    public void Nobody_picked_so_it_goes_on_to_the_new_day()
    {
        var road = Road(Full());
        using var t = Open(road);
        var next = Full(); next["today"] = Day("2026-11-19", 0); ((JsonArray)next["days"]!).RemoveAt(0); ((JsonArray)next["days"]!).Add(Day("2026-11-19", 0));
        road.Answer("usage.screentime.get", next.ToJsonString());
        t.AdvanceMs(60_000);
        Assert.Equal(("2026-11-19", "Today", "0 min"), (t["screentime.week"].Value.Text, t["screentime.day"].Label, t["screentime.day"].Value.Text));
    }

    [Fact]
    public void It_reads_once_a_minute_and_never_while_it_is_not_on_screen()
    {
        var road = Road(Full());
        using var t = Open(road);
        t.AdvanceMs(59_000); Assert.Equal(1, road.Count("usage.screentime.get"));
        t.AdvanceMs(61_000); Assert.Equal(3, road.Count("usage.screentime.get"));
        t.Page.Hide();
        t.AdvanceMs(600_000); Assert.Equal(3, road.Count("usage.screentime.get"));
        t.Page.Show(); Assert.Equal(4, road.Count("usage.screentime.get"));
        Assert.All(road.Calls, c => Assert.Equal("usage.screentime.get {}", c));
    }

    [Fact]
    public void The_same_answer_again_draws_nothing()
    {
        using var t = Open(Full());
        var was = t.Page.View; int drawn = t.Drawn;
        t.AdvanceMs(60_000);
        Assert.Equal(drawn, t.Drawn); Assert.Same(was, t.Page.View);
    }

    // ---- clear ----

    [Fact]
    public void Clear_asks_first_and_then_clears_and_says_how_much()
    {
        var road = Road(Full()).Answer("usage.screentime.clear", """{"ok":true,"cleared":6}""");
        using var t = Open(road);
        t.Page.Press("screentime.clear");
        Assert.Equal((true, "Yes, clear it", "Every day kept on this PC is deleted. This can’t be undone. Press again to confirm.", 0),
            (t["screentime.clear"].Asking, t["screentime.clear"].Text, t["screentime.clear"].Reason, road.Count("usage.screentime.clear")));
        t.Page.Hide(); t.Page.Show();
        Assert.False(t["screentime.clear"].Asking);   // leaving keeps the history
        t.Page.Press("screentime.clear");
        road.Answer("usage.screentime.get", Nothing(true).ToJsonString());
        t.Page.Press("screentime.clear");
        Assert.Equal(1, road.Count("usage.screentime.clear"));
        Assert.Equal(["empty"], States(t));
        Assert.Equal((true, "Cleared 6 days of screen time"), (t["screentime.clear"].Disabled, t["screentime.clear"].Info));   // what it did, alone
        t.AdvanceMs(60_000);
        Assert.Equal("Nothing is kept yet", t["screentime.clear"].Info);   // and once that is gone, why it is grey
    }

    [Fact]
    public void A_clear_that_did_not_work_says_why_and_can_be_tried_again()
    {
        using var t = Open(Road(Full()).Answer("usage.screentime.clear", """{"ok":false,"reason":"Screen time history was not fully deleted: it is in use"}"""));
        t.Page.Press("screentime.clear"); t.Page.Press("screentime.clear");
        Assert.Equal((false, false, "Screen time history was not fully deleted: it is in use"), (t["screentime.clear"].Disabled, t["screentime.clear"].Asking, t["screentime.clear"].Reason));
    }

    // ---- what it says is true, and search finds it ----

    [Fact]
    public void The_privacy_words_are_the_features_own_numbers()
    {
        using var t = Open(Full());
        string said = t["screentime.privacy"].Label;
        Assert.Contains($"for {Mantle.Core.Features.Usage.ScreenTime.KeepDays} days, then deletes them", said);
        Assert.Contains($"for {Mantle.Core.Features.Usage.UsageStore.PowerKeepDays} days while Power use is on", said);
        Assert.Contains($"for {Mantle.Core.Features.Usage.ScreenTime.KeepDays} days, and you can clear it", ScreenTimePage.Page.Rows.Single(r => r.Id == "screentime.turnon").Help);
    }

    [Theory]
    [InlineData("screen time"), InlineData("app usage"), InlineData("time spent")]
    public void Search_finds_it(string typed)
    {
        var one = new SettingsMap([new SectionSource("screentime", () => ScreenTimeSection.Section, [new PageSource("screentime", () => ScreenTimePage.Page)])]);
        Assert.Contains(new SettingsSearch(one, Reading.Waiting, []).For(typed).All, f => f.To?.Section == "screentime");
    }
}
