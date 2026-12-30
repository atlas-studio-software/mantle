using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Tests.Look is a namespace

public class PageSessionTests
{
    static JsonObject On(Val v) => new() { ["on"] = v.Node };
    static readonly Read Get = Read.Verb("x", "x.get");
    static readonly ToggleRow Flip = new("a.b.on", "Thing") { From = "x", ReadLead = "The thing", Show = r => Look.Of(r["x"].Yes("on")), Write = Write.Verb("x.set", On) };
    static PageDef Def(Read[] reads, params RowDef[] rows) => new("b", "B") { Reads = reads, Groups = [new GroupDef("Card", rows)] };
    static FakeRoad Road(bool on = false) => new FakeRoad().Answer("x.get", $$"""{"on":{{(on ? "true" : "false")}}}""").Answer("x.set", """{"ok":true}""");
    static PageTest Open(FakeRoad road, params RowDef[] rows) => PageTest.Open("a", Def([Get], rows), road);

    // ---- reading ----

    [Fact]
    public void A_row_waits_until_its_read_answers_then_shows_it()
    {
        var road = new FakeRoad(); var late = road.Hold("x.get");
        using var t = Open(road, Flip);
        Assert.True(t["a.b.on"].Waiting); Assert.True(t["a.b.on"].Disabled);
        late.Reply("""{"on":true}""");
        Assert.False(t["a.b.on"].Disabled); Assert.True(t["a.b.on"].Value.On);
    }

    [Fact]
    public void A_failed_read_greys_the_row_with_why_and_the_next_answer_brings_it_back()
    {
        var road = new FakeRoad().Answer("x.get", """{"ok":false,"reason":"the sidecar did not answer \"x.get\" within 8s"}""");
        using var t = PageTest.Open("a", Def([Get with { Every = TimeSpan.FromSeconds(10) }], Flip), road);
        Assert.True(t["a.b.on"].Disabled);
        Assert.Equal("The thing could not be read: Windows took too long to answer. Try again in a moment", t["a.b.on"].Reason);
        road.Answer("x.get", """{"on":true}""");
        t.AdvanceMs(10_000);
        Assert.False(t["a.b.on"].Disabled); Assert.Null(t["a.b.on"].Reason); Assert.True(t["a.b.on"].Value.On);
    }

    [Fact]
    public void Nothing_is_read_timed_or_held_while_the_page_is_hidden()
    {
        var road = Road();
        var read = Get with { Every = TimeSpan.FromSeconds(1), On = ["battery"], QsWatch = true };
        using var t = PageTest.Open("a", Def([read], Flip), road, show: false);
        Assert.Empty(road.Calls); Assert.Equal(0, road.QsHeld); Assert.Equal(0, road.Subscriptions);
        t.Page.Show();
        Assert.Equal(1, road.Count("x.get")); Assert.Equal(1, road.QsHeld);
        t.AdvanceMs(3000);
        Assert.Equal(4, road.Count("x.get"));
        road.Push("battery");
        Assert.Equal(5, road.Count("x.get"));
        t.Page.Hide();
        Assert.Equal(0, road.QsHeld); Assert.Equal(0, road.Subscriptions); Assert.Equal(0, t.Time.PendingTimers);
        t.AdvanceMs(60_000);
        Assert.Equal(5, road.Count("x.get"));
        t.Page.Show();
        Assert.Equal(6, road.Count("x.get"));   // at once, not at the next tick
    }

    [Fact]
    public void The_next_poll_waits_for_the_last_answer_and_is_never_faster_than_250_ms()
    {
        var road = new FakeRoad(); var late = road.Hold("x.get");
        using var t = PageTest.Open("a", Def([Get with { Every = TimeSpan.FromMilliseconds(1) }], Flip), road);
        t.AdvanceMs(5000);
        Assert.Equal(1, road.Count("x.get"));
        late.Reply("{}");
        t.AdvanceMs(249); Assert.Equal(1, road.Count("x.get"));
        t.AdvanceMs(1); Assert.Equal(2, road.Count("x.get"));
    }

    [Fact]
    public void Pace_follows_what_was_read()
    {
        var road = new FakeRoad().Answer("x.get", """{"checking":true}""");
        var read = Get with { Pace = r => r["x"].Yes("checking") ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(60) };
        using var t = PageTest.Open("a", Def([read], Flip), road);
        t.AdvanceMs(4000); Assert.Equal(3, road.Count("x.get"));
        road.Answer("x.get", "{}");
        t.AdvanceMs(2000); Assert.Equal(4, road.Count("x.get"));
        t.AdvanceMs(59_000); Assert.Equal(4, road.Count("x.get"));
        t.AdvanceMs(1000); Assert.Equal(5, road.Count("x.get"));
    }

    [Fact]
    public void A_throw_in_one_rows_Show_greys_that_row_only()
    {
        var bad = new ToggleRow("a.b.bad", "Bad") { From = "x", Show = _ => throw new InvalidOperationException("Sequence contains no elements") };
        using var t = Open(Road(true), bad, Flip);
        Assert.True(t["a.b.bad"].Disabled);
        Assert.Equal("This setting could not be shown. Something went wrong inside Mantle. Try again; if it keeps happening, restart Mantle", t["a.b.bad"].Reason);
        Assert.True(t["a.b.on"].Value.On); Assert.False(t["a.b.on"].Disabled);
        Assert.Equal(["settings page a/b: a.b.bad: InvalidOperationException"], t.Logged);
    }

    [Fact]
    public void Hidden_rows_and_empty_cards_are_not_drawn_and_a_repeated_id_says_so()
    {
        using var t = Open(Road(), new StatusRow("a.b.s", "S") { Show = _ => Look.Hide });
        Assert.Empty(t.Page.View.Cards);
        using var u = Open(Road(), Flip, Flip);
        Assert.Equal(["a.b.on", "a.b.on+"], u.Page.View.Rows.Select(r => r.Id));
        Assert.IsType<NoteRow>(u["a.b.on+"].Def);
    }

    [Fact]
    public void An_unchanged_row_stays_the_same_object_and_nothing_is_raised()
    {
        var road = Road();
        using var t = PageTest.Open("a", Def([Get with { Every = TimeSpan.FromSeconds(1) }], Flip), road);
        var row = t["a.b.on"]; int drawn = t.Drawn;
        t.AdvanceMs(5000);
        Assert.Same(row, t["a.b.on"]); Assert.Equal(drawn, t.Drawn);
    }

    // ---- a change ----

    [Fact]
    public void A_change_shows_at_once_and_the_answer_decides()
    {
        var road = Road(); var late = road.Hold("x.set");
        using var t = Open(road, Flip);
        t.Page.Change("a.b.on", true);
        Assert.True(t["a.b.on"].Value.On); Assert.True(t["a.b.on"].Busy);
        Assert.Equal("""x.set {"on":true}""", road.Last("x.set"));
        road.Answer("x.get", """{"on":true}""");
        late.Reply("""{"ok":true}""");
        Assert.True(t["a.b.on"].Value.On); Assert.False(t["a.b.on"].Busy); Assert.Null(t["a.b.on"].Reason);
        Assert.Equal(2, road.Count("x.get"));   // the row's own read again
    }

    [Theory]
    [InlineData("""{"ok":false,"reason":"Windows said no"}""", "Windows said no", null)]
    [InlineData("""{"ok":false,"reason":"cancelled","cancelled":true}""", null, Words.Cancelled)]
    [InlineData("""{"ok":true,"dryRun":true}""", null, Words.TestRun)]
    [InlineData("""{"ok":true,"dryRun":true,"reason":"Only looked"}""", null, "Only looked")]
    public void What_did_not_take_springs_back_with_its_words(string answer, string? reason, string? info)
    {
        var road = Road(); var late = road.Hold("x.set");
        using var t = Open(road, Flip);
        t.Page.Change("a.b.on", true);
        int rev = t["a.b.on"].Rev;
        late.Reply(answer);
        var row = t["a.b.on"];
        Assert.False(row.Value.On); Assert.False(row.Busy); Assert.Equal(reason, row.Reason); Assert.Equal(info, row.Info);
        Assert.True(row.Rev > rev);
    }

    [Fact]
    public void A_throw_in_a_write_springs_back_too()
    {
        using var t = Open(Road(), Flip with { Write = new Write((_, _) => throw new InvalidOperationException("x")) });
        t.Page.Change("a.b.on", true);
        Assert.False(t["a.b.on"].Value.On); Assert.Equal(PlainWords.Broken, t["a.b.on"].Reason);
        using var u = Open(Road(), Flip with { Write = new Write((_, _) => Task.FromException<Answer>(new InvalidOperationException("x"))) });
        u.Page.Change("a.b.on", true);
        Assert.False(u["a.b.on"].Value.On); Assert.Equal(PlainWords.Broken, u["a.b.on"].Reason);
    }

    [Fact]
    public void The_value_Windows_answers_with_wins_and_a_note_is_quiet()
    {
        var road = Road().Answer("x.set", """{"ok":true,"level":40,"note":"It goes up to 40"}""");
        using var t = PageTest.Open("a", Def([], new SliderRow("a.b.l", "Level") { Write = Write.Verb("x.set", On, r => r.Value("level")) }), road);
        t.Page.Change("a.b.l", 90);
        Assert.Equal(40, t["a.b.l"].Value.Number); Assert.Equal("It goes up to 40", t["a.b.l"].Info); Assert.Equal(1, t["a.b.l"].Rev);
    }

    [Fact]
    public void A_second_press_while_busy_is_dropped()
    {
        var road = Road(); road.Hold("x.set");
        using var t = Open(road, Flip);
        t.Page.Change("a.b.on", true); t.Page.Change("a.b.on", false); t.Page.Change("a.b.on", true);
        Assert.Equal(1, road.Count("x.set")); Assert.True(t["a.b.on"].Value.On);
    }

    [Fact]
    public void A_choice_side_by_side_picked_while_the_last_one_is_written_is_written_next()
    {
        var three = new ChoiceRow("a.b.c", "C") { Style = ChoiceStyle.Segmented, Options = [new("one", "One"), new("two", "Two"), new("six", "Six")], Start = "one", Write = Write.Verb("x.set", v => new() { ["v"] = v.Node }) };
        var road = Road(); var late = road.Hold("x.set");
        using (var t = Open(road, three))
        {
            t.Page.Change("a.b.c", "two"); t.Page.Change("a.b.c", "one"); t.Page.Change("a.b.c", "six");
            Assert.Equal(1, late.Count); Assert.Equal("six", t["a.b.c"].Value.Text);
            late.Reply("{}");
            Assert.Equal(["""x.set {"v":"two"}""", """x.set {"v":"six"}"""], road.Calls.Where(c => c.StartsWith("x.set")));
            late.Reply("{}");
            Assert.Equal("six", t["a.b.c"].Value.Text); Assert.False(t["a.b.c"].Busy);
            t.Page.Change("a.b.c", "one"); t.Page.Change("a.b.c", "two");
            late.Reply("""{"ok":false,"reason":"No"}""");   // refused: the one after it is not tried
            Assert.Equal(0, late.Count); Assert.Equal("No", t["a.b.c"].Reason); Assert.Equal("six", t["a.b.c"].Value.Text);
        }
        // a list that opens, and one Windows asks an administrator about, take one at a time
        foreach (var one in new[] { three with { Style = ChoiceStyle.Dropdown }, three with { Write = Write.Elevated("x.set", "do it", On) } })
        {
            var r = Road(); r.Hold("x.set");
            using var t = Open(r, one);
            t.Page.Change("a.b.c", "two"); t.Page.Change("a.b.c", "six");
            Assert.Equal(1, r.Count("x.set")); Assert.Equal("two", t["a.b.c"].Value.Text);
        }
    }

    [Fact]
    public void An_answer_after_the_page_closed_is_dropped()
    {
        var road = Road(); var late = road.Hold("x.set");
        var t = Open(road, Flip);
        t.Page.Change("a.b.on", true);
        var view = t.Page.View;
        t.Dispose();
        late.Reply("""{"ok":false,"reason":"no"}""");
        Assert.Same(view, t.Page.View); Assert.Equal(1, road.Count("x.get")); Assert.Equal(0, t.Time.PendingTimers);
    }

    [Fact]
    public void A_read_from_before_the_change_never_undoes_it()
    {
        var road = Road();
        using var t = PageTest.Open("a", Def([Get with { Every = TimeSpan.FromSeconds(1) }], Flip), road);
        var late = road.Hold("x.get");
        t.AdvanceMs(1000);                       // a poll is on its way
        t.Page.Change("a.b.on", true);           // and the change is done before it is back
        late.Reply("""{"on":false}""");
        Assert.True(t["a.b.on"].Value.On);
        late.Reply("""{"on":true}""");           // it was asked again
        Assert.True(t["a.b.on"].Value.On);
    }

    [Fact]
    public void AgainMs_reads_once_more_later_and_not_while_hidden()
    {
        var road = Road();
        using var t = Open(road, Flip with { Write = Write.Verb("x.set", On) with { AgainMs = [1500] } });
        t.Page.Change("a.b.on", true);
        Assert.Equal(2, road.Count("x.get"));
        t.AdvanceMs(1500); Assert.Equal(3, road.Count("x.get"));
        t.Page.Change("a.b.on", true); t.Page.Hide(); t.AdvanceMs(5000);
        Assert.Equal(4, road.Count("x.get"));
    }

    [Fact]
    public void A_choice_takes_only_its_options_and_a_number_only_its_range()
    {
        var road = Road();
        using var t = PageTest.Open("a", Def([],
            new ChoiceRow("a.b.c", "C") { Options = [new("one", "One"), new("two", "Two")], Start = "one", Write = Write.Verb("x.set", On) },
            new NumberRow("a.b.n", "N") { Min = 1, Max = 65535, Start = 80, Write = Write.Verb("x.set", On) }), road);
        Assert.True(t["a.b.c"].Segmented);
        t.Page.Change("a.b.c", "one"); t.Page.Change("a.b.c", "three");
        Assert.Empty(road.Calls); Assert.Equal("one", t["a.b.c"].Value.Text);
        t.Page.Change("a.b.n", 70000);
        Assert.Empty(road.Calls); Assert.Equal(80, t["a.b.n"].Value.Number); Assert.Equal("It has to be from 1 to 65535", t["a.b.n"].Reason);
        t.Page.Change("a.b.n", 8080);
        Assert.Equal("""x.set {"on":8080}""", road.Last("x.set")); Assert.Null(t["a.b.n"].Reason);
    }

    [Fact]
    public void A_live_slider_sends_one_call_at_a_time_and_the_newest_value_next()
    {
        var road = new FakeRoad().Answer("x.get", """{"v":10}"""); var late = road.Hold("x.set");
        var row = new SliderRow("a.b.v", "Volume") { Live = true, From = "x", Show = r => Look.Of(r["x"].Num("v") is { } v ? v : default(Val)), Write = Write.Verb("x.set", v => new() { ["v"] = v.Node }) };
        using var t = Open(road, row);
        t.Page.Hold("a.b.v", true);
        foreach (var v in new[] { 20, 30, 40 }) t.Page.Change("a.b.v", v);
        Assert.Equal(1, late.Count); Assert.Equal(40, t["a.b.v"].Value.Number);
        late.Reply("{}");
        Assert.Equal(["""x.set {"v":20}""", """x.set {"v":40}"""], road.Calls.Where(c => c.StartsWith("x.set")));
        Assert.Equal(40, t["a.b.v"].Value.Number);
        late.Reply("{}");
        Assert.Equal(40, t["a.b.v"].Value.Number);   // held: the read's 10 does not move it
        t.Page.Change("a.b.v", 50); t.Page.Change("a.b.v", 60);
        late.Reply("""{"ok":false,"reason":"No device"}""");
        Assert.Equal(0, late.Count); Assert.Equal("No device", t["a.b.v"].Reason); Assert.Equal(40, t["a.b.v"].Value.Number);
        t.Page.Hold("a.b.v", false);
        Assert.Equal(10, t["a.b.v"].Value.Number);
    }

    [Fact]
    public void An_administrator_row_says_so_before_and_while_it_asks()
    {
        var road = Road(); var late = road.Hold("sys.hib");
        using var t = Open(road, Flip with { Write = Write.Elevated("sys.hib", "turn hibernation on or off", On) });
        Assert.True(t["a.b.on"].Shield);
        Assert.Equal("Windows will ask for administrator permission to turn hibernation on or off.", t["a.b.on"].Info);
        t.Page.Change("a.b.on", true);
        Assert.Equal(Words.WaitingForAdmin, t["a.b.on"].Info);
        late.Reply("""{"ok":false,"cancelled":true,"reason":"cancelled"}""");
        Assert.Equal(Words.Cancelled, t["a.b.on"].Info); Assert.False(t["a.b.on"].Value.On);
    }

    [Fact]
    public void An_administrator_row_that_cannot_be_pressed_has_no_shield()
    {
        var admin = Flip with { Write = Write.Elevated("sys.hib", "turn hibernation on or off", On) };
        var road = Road(); var late = road.Hold("sys.hib");
        using (var t = Open(road, admin))
        {
            t.Page.Change("a.b.on", true);
            Assert.Equal((true, true, false), (t["a.b.on"].Shield, t["a.b.on"].Busy, t["a.b.on"].Disabled));   // the question is on screen: it keeps it
        }
        using (var t = Open(Road(), admin with { Show = _ => Look.Off("Read only here: a policy sets it") }))
            Assert.Equal((true, false, "Read only here: a policy sets it"), (t["a.b.on"].Disabled, t["a.b.on"].Shield, t["a.b.on"].Reason));
    }

    // ---- buttons ----

    [Fact]
    public void A_confirm_asks_first_and_hiding_the_page_takes_the_question_back()
    {
        var road = Road();
        using var t = Open(road, new ButtonRow("a.b.r", "Reset") { Text = "Reset", Confirm = new("Yes, reset", "Everything goes. Press again to confirm."), Write = Write.Verb("x.set", On) });
        t.Page.Press("a.b.r");
        Assert.Equal("Yes, reset", t["a.b.r"].Text); Assert.Equal("Everything goes. Press again to confirm.", t["a.b.r"].Reason); Assert.Equal(0, road.Count("x.set"));
        t.Page.Hide(); t.Page.Show();
        Assert.Equal("Reset", t["a.b.r"].Text);
        t.Page.Press("a.b.r"); t.Page.Press("a.b.r");
        Assert.Equal(1, road.Count("x.set")); Assert.Equal("Reset", t["a.b.r"].Text);
    }

    [Fact]
    public void A_button_goes_to_a_place_or_to_a_Windows_page()
    {
        var road = Road().Answer("settings.openWindows", """{"ok":true,"dryRun":true}""");
        using var t = Open(road, new ButtonRow("a.b.g", "G") { Go = new("system", "power") }, new ButtonRow("a.b.w", "W") { Windows = "ms-settings:about" });
        t.Page.Press("a.b.g"); t.Page.Press("a.b.w");
        Assert.Equal([new Place("system", "power")], t.Went);
        Assert.Equal("""settings.openWindows {"uri":"ms-settings:about"}""", road.Last("settings.openWindows")); Assert.Equal(Words.TestRun, t["a.b.w"].Info);
    }

    [Fact]
    public void A_Windows_page_that_does_not_open_says_so_once_with_its_reason()
    {
        var road = Road().Answer("settings.openWindows", """{"ok":false,"reason":"it is blocked here"}""");
        using var t = Open(road, new ButtonRow("a.b.w", "W") { Windows = "ms-settings:about" });
        t.Page.Press("a.b.w");
        Assert.Equal("Windows Settings did not open: it is blocked here", t["a.b.w"].Reason);
        road.Answer("settings.openWindows", """{"ok":false}""");
        t.Page.Press("a.b.w");
        Assert.StartsWith("Windows Settings did not open: it said no without a ", t["a.b.w"].Reason);
    }

    // ---- a line that says what happened, and leaving ----

    [Fact]
    public void A_line_that_says_it_took_goes_after_six_seconds_and_one_that_says_why_not_stays()
    {
        var road = Road().Answer("x.set", """{"ok":true,"note":"Takes effect at the next sign-in"}""");
        using var t = Open(road, Flip);
        t.Page.Change("a.b.on", true);
        t.AdvanceMs(5999); Assert.Equal("Takes effect at the next sign-in", t["a.b.on"].Info);
        t.AdvanceMs(1); Assert.Null(t["a.b.on"].Info);
        road.Answer("x.set", """{"ok":false,"reason":"it is blocked here"}""");
        t.Page.Change("a.b.on", true);
        t.AdvanceMs(60_000); Assert.Equal("it is blocked here", t["a.b.on"].Reason);
    }

    [Fact]
    public void A_newer_line_has_its_own_six_seconds()
    {
        var road = Road().Answer("x.set", """{"ok":true,"note":"Done"}""");
        using var t = Open(road, Flip);
        t.Page.Change("a.b.on", true); t.AdvanceMs(4000);
        t.Page.Change("a.b.on", true); t.AdvanceMs(4000);       // the PC still says off, so this is asked again
        Assert.Equal("Done", t["a.b.on"].Info);
        t.AdvanceMs(2000); Assert.Null(t["a.b.on"].Info);
    }

    [Fact]
    public void A_line_nobody_saw_waits_for_the_page_to_come_back()
    {
        var road = Road().Answer("x.set", """{"ok":true,"note":"Done"}""");
        using var t = Open(road, Flip);
        t.Page.Change("a.b.on", true);
        t.Page.Hide();
        Assert.Equal(0, t.Time.PendingTimers);
        t.AdvanceMs(60_000); t.Page.Show();
        Assert.Equal("Done", t["a.b.on"].Info);
        t.AdvanceMs(6000); Assert.Null(t["a.b.on"].Info);
    }

    [Fact]
    public void Leaving_the_page_runs_what_it_asks_for_once_and_a_throw_is_no_harm()
    {
        int left = 0;
        var road = Road();
        var t = PageTest.Open("a", Def([Get], Flip) with { Left = p => { left++; Assert.Same(road, p.Road); throw new InvalidOperationException("no"); } }, road);
        Assert.Equal(0, left);
        t.Page.Hide(); t.Page.Hide(); Assert.Equal(1, left);
        t.Dispose(); Assert.Equal(1, left);          // it was left already
        t = PageTest.Open("a", Def([Get], Flip) with { Left = _ => { left++; return Task.CompletedTask; } }, road);
        t.Dispose(); Assert.Equal(2, left);
    }

    // ---- rows made from answers ----

    static readonly PageDef Mixer = new("b", "B")
    {
        Reads = [Read.Verb("mix", "mix.get") with { Every = TimeSpan.FromSeconds(2) }],
        Groups = [GroupDef.Live("a.b.mix", "mix", r => r["mix"].List("apps").Select(app => new GroupDef(app.Text("name"),
            new SliderRow("a.b.mix." + GroupDef.Key(app.Text("name")!), "Volume") { Show = _ => Look.Of(app.Num("v")!.Value), Write = Write.Verb("mix.set", v => new() { ["v"] = v.Node }) })), "The apps")],
    };

    [Fact]
    public void Live_cards_match_by_id_so_a_row_being_dragged_is_not_rebuilt()
    {
        var road = new FakeRoad().Answer("mix.get", """{"apps":[{"name":"One","v":10},{"name":"Two","v":20}]}""");
        using var t = PageTest.Open("a", Mixer, road);
        Assert.Equal(["One", "Two"], t.Page.View.Cards.Select(c => c.Title));
        var two = t["a.b.mix.two"];
        t.Page.Hold("a.b.mix.one", true);
        road.Answer("mix.get", """{"apps":[{"name":"New","v":5},{"name":"One","v":99},{"name":"Two","v":20}]}""");
        t.AdvanceMs(2000);
        Assert.Equal(["New", "One", "Two"], t.Page.View.Cards.Select(c => c.Title));
        Assert.Equal(10, t["a.b.mix.one"].Value.Number); Assert.Same(two, t["a.b.mix.two"]);
        t.Page.Hold("a.b.mix.one", false);
        Assert.Equal(99, t["a.b.mix.one"].Value.Number);
    }

    [Fact]
    public void Live_cards_say_why_there_are_none()
    {
        var road = new FakeRoad().Answer("mix.get", """{"ok":false,"reason":"No sound device"}""");
        using var t = PageTest.Open("a", Mixer, road);
        Assert.Equal("The apps could not be read: No sound device", t["a.b.mix"].Label); Assert.Equal(Tone.Warn, t["a.b.mix"].Tone);
        road.Answer("mix.get", """{"apps":[{"v":1}]}""");   // no name: the page's own code throws
        t.AdvanceMs(2000);
        Assert.StartsWith("The apps could not be shown.", t["a.b.mix"].Label);
    }

    // ---- a list whose item opens its own rows ----

    static readonly PageDef Wifi = new("b", "B")
    {
        Reads = [Read.Verb("nets", "nets.get") with { Every = TimeSpan.FromSeconds(5) },
                 Read.Verb("net", "net.get", 8000, p => new() { ["key"] = p.Readings.OpenIn("a.b.nets") }) with { When = r => r.OpenIn("a.b.nets") != null }],
        Groups = [new GroupDef(null, new ListRow("a.b.nets", "Networks")
        {
            From = "nets",
            Show = r => new Look { Items = r["nets"].List("nets").Select(n => new ListItem(n.Text("k")!, n.Text("k")!) { Help = n.Text("help"), Actions = [new("open", "Connect") { Opens = true }, new("forget", "Forget") { Confirm = new("Yes, forget", "Its password is removed.") }], Rows = _ => Form(n.Text("k")!) }).ToArray() },
            Act = (item, _) => Write.Verb("net.forget", _ => new() { ["key"] = item.Key }),
        })],
    };
    static RowDef[] Form(string k) =>
    [
        new StatusRow("a.b.net.info", "Security") { From = "net", Show = r => Look.Of(r["net"].Text("sec")) },
        new TextRow("a.b.net.pw", "Password") { Secret = true, Write = Write.Keep() },
        new ButtonRow("a.b.net.go", "Join") { From = "nets", Write = Write.Verb("net.join", (p, _) => new() { ["key"] = k, ["pw"] = p.Readings.ValueOf("a.b.net.pw").Text }) with { Clears = ["a.b.net.pw"] } },
    ];
    static FakeRoad Nets() => new FakeRoad().Answer("nets.get", """{"nets":[{"k":"n1"},{"k":"n2"}]}""").Answer("net.get", a => $$"""{"sec":"for {{a!["key"]}}"}""");

    [Fact]
    public void An_open_item_shows_its_rows_and_its_read_runs_only_then()
    {
        var road = Nets();
        using var t = PageTest.Open("a", Wifi, road);
        Assert.Equal(0, road.Count("net.get")); Assert.Empty(t.ItemOf("a.b.nets", "n1").Rows);
        t.Page.Press("a.b.nets", "open", "n1");
        Assert.Equal("Close", t.ItemOf("a.b.nets", "n1").Actions[0].Text); Assert.Equal("for n1", t["a.b.net.info"].Value.Text);
        t.Page.Press("a.b.nets", "open", "n2");
        Assert.Empty(t.ItemOf("a.b.nets", "n1").Rows); Assert.Equal("for n2", t["a.b.net.info"].Value.Text);
        t.Page.Press("a.b.nets", "open", "n2");
        Assert.False(t.Has("a.b.net.info"));
    }

    [Fact]
    public void A_typed_password_survives_a_refusal_and_a_reread_but_never_moves_to_another_item()
    {
        var road = Nets().Answer("net.join", """{"ok":false,"reason":"Wrong password"}""");
        using var t = PageTest.Open("a", Wifi, road);
        t.Page.Press("a.b.nets", "open", "n1");
        t.Page.Change("a.b.net.pw", "made-up"); t.Page.Press("a.b.net.go");
        Assert.Equal("""net.join {"key":"n1","pw":"made-up"}""", road.Last("net.join"));
        Assert.Equal("Wrong password", t["a.b.net.go"].Reason); Assert.Equal("made-up", t["a.b.net.pw"].Value.Text);
        t.AdvanceMs(5000);
        Assert.Equal("made-up", t["a.b.net.pw"].Value.Text);
        road.Answer("net.join", """{"ok":true}""");
        int rev = t["a.b.net.pw"].Rev;
        t.Page.Press("a.b.net.go");
        Assert.True(t["a.b.net.pw"].Value.IsNone); Assert.True(t["a.b.net.pw"].Rev > rev);
        t.Page.Change("a.b.net.pw", "made-up");
        t.Page.Press("a.b.nets", "open", "n2");
        Assert.True(t["a.b.net.pw"].Value.IsNone);
    }

    [Fact]
    public void A_secret_with_its_own_write_is_always_emptied()
    {
        var road = Road().Answer("x.set", """{"ok":false,"reason":"No"}""");
        using var t = Open(road, new TextRow("a.b.k", "Key") { Secret = true, Write = Write.Verb("x.set", On) });
        t.Page.Change("a.b.k", "made-up");
        Assert.True(t["a.b.k"].Value.IsNone); Assert.Equal("No", t["a.b.k"].Reason);
    }

    [Fact]
    public void An_items_action_asks_is_busy_alone_and_keeps_its_note_until_the_item_changes()
    {
        var road = Nets(); var late = road.Hold("net.forget");
        using var t = PageTest.Open("a", Wifi, road);
        t.Page.Press("a.b.nets", "forget", "n1");
        Assert.Equal("Yes, forget", t.ItemOf("a.b.nets", "n1").Actions[1].Text); Assert.Equal(0, late.Count);
        t.Page.Press("a.b.nets", "forget", "n1");
        Assert.True(t.ItemOf("a.b.nets", "n1").Busy); Assert.False(t.ItemOf("a.b.nets", "n2").Busy);
        t.Page.Press("a.b.nets", "forget", "n1"); Assert.Equal(1, late.Count);
        late.Reply("""{"ok":false,"reason":"In use"}""");
        Assert.Equal("In use", t.ItemOf("a.b.nets", "n1").Reason);
        t.AdvanceMs(5000); Assert.Equal("In use", t.ItemOf("a.b.nets", "n1").Reason);
        road.Answer("nets.get", """{"nets":[{"k":"n1","help":"Saved"},{"k":"n2"}]}""");
        t.AdvanceMs(5000); Assert.Null(t.ItemOf("a.b.nets", "n1").Reason);
    }

    // ---- kept values ----

    [Fact]
    public void A_form_keeps_its_fields_until_one_Apply_took()
    {
        var road = Road().Answer("x.get", """{"port":80}""");
        using var t = PageTest.Open("a", Def([Get with { Every = TimeSpan.FromSeconds(1) }],
            new NumberRow("a.b.port", "Port") { From = "x", Show = r => Look.Of(r["x"].Num("port")!.Value), Write = Write.Keep() },
            new ButtonRow("a.b.apply", "Apply") { From = "x", Show = r => new Look { Disabled = r.ValueOf("a.b.port") == r["x"].Value("port") }, Write = Write.Verb("x.set", (p, _) => new() { ["port"] = p.Readings.ValueOf("a.b.port").Node }) with { Clears = ["a.b.port"] } }), road);
        Assert.True(t["a.b.apply"].Disabled);
        t.Page.Change("a.b.port", 8080);
        Assert.Equal(0, road.Count("x.set")); Assert.False(t["a.b.apply"].Disabled);
        t.AdvanceMs(3000); Assert.Equal(8080, t["a.b.port"].Value.Number);
        road.Answer("x.get", """{"port":8080}""");
        t.Page.Press("a.b.apply");
        Assert.Equal("""x.set {"port":8080}""", road.Last("x.set")); Assert.True(t["a.b.apply"].Disabled);
        road.Answer("x.get", """{"port":90}""");
        t.AdvanceMs(1000); Assert.Equal(90, t["a.b.port"].Value.Number);   // no longer kept
    }

    [Fact]
    public void A_picker_rereads_what_depends_on_it_and_lets_go_of_an_option_that_is_gone()
    {
        var road = new FakeRoad().Answer("list.get", """{"s":["one","two"]}""").Answer("one.get", a => $$"""{"of":"{{a!["s"]}}"}""");
        using var t = PageTest.Open("a", Def([Read.Verb("list", "list.get") with { Every = TimeSpan.FromSeconds(1) }, Read.Verb("one", "one.get", 8000, p => new() { ["s"] = p.Readings.ValueOf("a.b.which").Node })],
            new ChoiceRow("a.b.which", "Which") { From = "list", Show = r => new Look { Value = r["list"].List("s")[0].Value("") is var _ ? "one" : default(Val), Options = r["list"].List("s").Select(x => new Option(Val.Of(x.Body), "Screen " + x.Body)).ToArray() }, Write = Write.Keep("one") },
            new StatusRow("a.b.of", "Of") { From = "one", Show = r => Look.Of(r["one"].Text("of")) }), road);
        t.Page.Change("a.b.which", "two");
        Assert.Equal("two", t["a.b.of"].Value.Text);
        road.Answer("list.get", """{"s":["one"]}""");
        t.AdvanceMs(1000);
        Assert.Equal("one", t["a.b.which"].Value.Text);
    }

    // ---- keep or go back ----

    [Fact]
    public void Keep_or_go_back_counts_down_and_the_same_token_never_starts_it_over()
    {
        var road = new FakeRoad().Answer("d.get", """{"pending":{"token":"t1","ms":15000}}""").Answer("d.keep", """{"ok":true}""");
        var row = new KeepRow("a.b.keep", "Keep these display settings?")
        {
            From = "d", Show = r => new Look { Data = r["d"].Text("pending.token") is { } k ? new PendingData(k, r["d"].Num("pending.ms")!.Value) : null },
            Keep = k => Write.Verb("d.keep", _ => new() { ["token"] = k }), Back = k => Write.Verb("d.back", _ => new() { ["token"] = k }),
        };
        using var t = PageTest.Open("a", Def([Read.Verb("d", "d.get") with { On = ["disp"] }], row), road);
        Assert.Equal("Going back in 15 s", t["a.b.keep"].Value.Text); Assert.True(t["a.b.keep"].KeepOrBack);
        t.AdvanceMs(5000); road.Push("disp");
        Assert.Equal("Going back in 10 s", t["a.b.keep"].Value.Text);
        int n = road.Count("d.get");
        t.AdvanceMs(10_000);
        Assert.Equal("Going back…", t["a.b.keep"].Value.Text);
        t.AdvanceMs(5000); Assert.Equal(n + 1, road.Count("d.get"));   // asked once how it went
        road.Answer("d.get", """{"pending":{"token":"t2","ms":15000}}"""); road.Push("disp");
        Assert.Equal("Going back in 15 s", t["a.b.keep"].Value.Text);
        road.Answer("d.get", "{}");
        t.Page.Press("a.b.keep", "keep");
        Assert.Equal("""d.keep {"token":"t2"}""", road.Last("d.keep"));
        Assert.Equal("Kept", t["a.b.keep"].Value.Text); Assert.False(t["a.b.keep"].KeepOrBack);
    }

    [Fact]
    public void With_nothing_waiting_there_is_no_keep_row_and_a_hidden_page_does_not_tick()
    {
        var road = new FakeRoad().Answer("d.get", "{}");
        var row = new KeepRow("a.b.keep", "Keep?") { From = "d", Show = r => new Look { Data = r["d"].Has("t") ? new PendingData("t", 9000) : null } };
        using var t = PageTest.Open("a", Def([Read.Verb("d", "d.get")], row), road);
        Assert.False(t.Has("a.b.keep"));
        road.Answer("d.get", """{"t":1}"""); t.Page.Hide(); t.Page.Show();
        Assert.True(t.Has("a.b.keep")); Assert.Equal(1, t.Time.PendingTimers);
        t.Page.Hide(); Assert.Equal(0, t.Time.PendingTimers);
    }

    // ---- pushes ----

    [Fact]
    public void A_pushed_read_is_missed_never_while_hidden_and_is_emptied_when_its_change_ended()
    {
        var road = new FakeRoad(); var late = road.Hold("bt.pair");
        using var t = PageTest.Open("a", Def([Read.Push("step", "bt")],
            new StatusRow("a.b.step", "Code") { From = "step", Show = r => Look.Of(r["step"].Text("pin")) },
            new ButtonRow("a.b.pair", "Pair") { Write = Write.Verb("bt.pair", _ => []) with { Clears = ["step"] } }), road);
        Assert.True(t["a.b.step"].Waiting);
        t.Page.Press("a.b.pair");
        road.Push("bt", """{"pin":"000001"}""");
        Assert.Equal("000001", t["a.b.step"].Value.Text);
        t.Page.Hide(); road.Push("bt", """{"pin":"000002"}"""); t.Page.Show();
        Assert.Equal("000002", t["a.b.step"].Value.Text);
        late.Reply("""{"ok":false,"reason":"It said no"}""");
        Assert.True(t["a.b.step"].Waiting);
        t.Dispose(); Assert.Equal(0, road.Subscriptions);
    }
}

public class PlainWordsTests
{
    const string Down = "antle's connection to Windows is restarting. Try again in a moment", Broken = "omething went wrong inside Mantle. Try again; if it keeps happening, restart Mantle";

    // ui/settings/model.test.js 205-236, with its own words
    [Theory]
    [InlineData("Bluetooth is off", null)]
    [InlineData("Windows will ask for administrator permission to rename this PC.", null)]
    [InlineData("This PC has no battery: it always runs on mains power", null)]
    [InlineData("Test run: nothing was changed", null)]
    [InlineData(null, null)]
    [InlineData("the startup apps could not be read: could not send \"startup.list\" to the sidecar: it is not running (stopped, or restarting)", "the startup apps could not be read: M" + Down)]
    [InlineData("sysdisplay.get failed: the sidecar is not running", "M" + Down)]
    [InlineData("sidecar down: no exe at sidecar\\bin\\Mantle.Sidecar.exe", "M" + Down)]
    [InlineData("The sound devices could not be read: the sidecar did not answer \"syssound.get\" within 10s", "The sound devices could not be read: Windows took too long to answer. Try again in a moment")]
    [InlineData("the sidecar exe has no startup.set command yet (build the sidecar: npm run build:sidecar)", "This needs a newer version of Mantle. Restart Mantle to finish updating it")]
    [InlineData("the sidecar's answer to \"sysapps.installed\" was 9.1 MB, over the cap", "Windows sent back more than Mantle can show at once")]
    [InlineData("refused: sidecar is passive (test mode)", "This is a test run, so nothing was changed")]
    [InlineData("system.get failed (TypeError: Cannot read properties of undefined)", "S" + Broken)]
    [InlineData("Could not change it: Windows answered 0x80070005", "Could not change it: Windows did not allow it: it needs administrator rights")]
    [InlineData("[object Object]", "S" + Broken)]
    [InlineData("Windows would not report the power status (GetSystemPowerStatus failed, Win32 error 5)", "Windows would not report the power status")]
    [InlineData("Mantle's features could not be read: settings.mantle: the settings feature is not running (it failed to start: the feature seam threw)", "Mantle's features could not be read: this part of Mantle did not start. Restart Mantle to try again")]
    [InlineData("Windows says no (the service is stopped)", null)]
    [InlineData("see notes.txt: it is there", null)]
    [InlineData("The updates could not be read: update.list failed (the sidecar is not running)", "The updates could not be read: M" + Down)]
    [InlineData("The list failed: the sidecar sent \"x.y\" 0x8007000E back", "The list failed: Mantle's connection to Windows sent back")]
    public void Reasons_are_in_plain_words(string? said, string? drawn) => Assert.Equal(drawn ?? said, PlainWords.Of(said));

    [Fact]
    public void An_items_button_does_nothing_while_its_list_could_not_be_read()
    {
        var road = new FakeRoad().Answer("things", "{\"ok\":true}").Answer("thing.go", "{\"ok\":true}");
        var list = new ListRow("t.list", "Things")
        {
            From = "things", Show = _ => new Look { Items = [new ListItem("a", "A") { Actions = [new ListAction("go", "Go")] }] },
            Act = (_, _) => Write.Verb("thing.go", _ => new JsonObject()),
        };
        using var t = PageTest.Open("t", new PageDef("t", "T") { Reads = [Read.Verb("things", "things")], Groups = [new GroupDef(null, list)] }, road);
        t.Page.Press("t.list", "go", "a");
        Assert.Equal(1, road.Count("thing.go"));
        road.Answer("things", "{\"ok\":false,\"reason\":\"busy\"}");
        t.Page.Hide(); t.Page.Show();
        Assert.True(t["t.list"].Disabled);
        Assert.True(t.ItemOf("t.list", "a").Actions[0].Disabled);
        t.Page.Press("t.list", "go", "a");
        Assert.Equal(1, road.Count("thing.go"));
    }

    // ---- wallpapers ----

    [Fact]
    public void Shuffle_is_given_the_pressed_category_and_the_chosen_photo_stays_until_the_answer()
    {
        var road = new FakeRoad().Answer("x.get", """{"at":"w1"}""").Answer("x.shuffle", """{"ok":true}""");
        using var t = PageTest.Open("a", new PageDef("b", "B") { Reads = [Read.Verb("x", "x.get")], Groups = [new GroupDef("Card", new WallpaperGridRow("a.b.walls", "Wallpapers")
        {
            From = "x", Show = r => new Look { Value = r["x"].Value("at"), Data = new TilesData([new("w1", "Dunes") { Category = "Nature" }]) },
            Shuffle = Write.Verb("x.shuffle", v => new() { ["category"] = v.Node }),
        })] }, road);
        t.Page.Press("a.b.walls", "shuffle", "Nature");
        Assert.Equal("""x.shuffle {"category":"Nature"}""", road.Last("x.shuffle"));
        Assert.Equal("w1", t["a.b.walls"].Value.ToString());
        t.Page.Press("a.b.walls", "shuffle");
        Assert.Equal("""x.shuffle {"category":null}""", road.Last("x.shuffle"));   // All = no category
    }
}
