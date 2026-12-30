using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features;
using Xunit;
using static Mantle.Core.Tests.Features.Settings.SettingsMapTests;

namespace Mantle.Core.Tests.Features.Settings;
using Look = Mantle.Core.Features.Settings.Kit.Look;

/// The Settings window without its drawing: places, back, the page's life, search, dots, "Try again".
public class SettingsWindowModelTests
{
    sealed class W : IDisposable
    {
        public readonly FakeRoad Road = new();
        public readonly ManualTime Time = new();
        public readonly List<string> Logged = new();
        public readonly SettingsWindowModel M;
        public int Drawn, Made;
        public Func<IReadOnlyList<SectionSource>> Sources = Usual;
        public WindowView V => M.View;
        public W(Func<IReadOnlyList<SectionSource>>? sources = null)
        {
            SynchronizationContext.SetSynchronizationContext(null);
            if (sources != null) Sources = sources;
            Road.Answer("settings.mantle", """{"ok":true,"notHealthy":0,"features":[{"name":"corners","label":"Hot corners","enabled":true,"ok":true,"options":[]}]}""")
                .Answer("lid", """{"ok":true,"on":true}""").Answer("beep", """{"ok":true,"on":false}""");
            M = new SettingsWindowModel(() => { Made++; return new SettingsMap(Sources()); }, Road, HostClock(), [["Colors", "ms-settings:colors", "accent"], ["Night light", "ms-settings:nightlight", "blue"]], Logged.Add);
            M.Changed += () => Drawn++;
        }
        HostClock HostClock() => Mantle.Core.Features.HostClock.Inline(Time);
        public void Dispose() => M.Dispose();
    }

    static readonly PageDef Lid = Page("lid", "Lid",
        new ToggleRow("system.lid.on", "Close the lid") { From = "lid", Keywords = "laptop", Show = r => new Look { Value = r["lid"].Yes("on") }, Write = Write.Verb("lid.set", v => new JsonObject { ["on"] = v.On }) },
        new TextRow("system.lid.word", "A word") { Write = Write.Keep() }) with
    { Order = 2, Reads = [Read.Verb("lid", "lid")], Uris = ["ms-settings:nightlight"] };
    static readonly PageDef Beep = Page("beep", "Beep", new ToggleRow("system.beep.on", "Beep") { From = "beep", Show = r => new Look { Value = r["beep"].Yes("on") } }) with { Order = 1, Reads = [Read.Verb("beep", "beep")] };

    static IReadOnlyList<SectionSource> Usual() =>
    [
        Sec("system", "System", 10, Beep, Lid),
        Sec(new SectionDef("mantle", "Mantle") { Group = SectionGroup.Mantle, Order = 1000 }, Page("mantle", "Mantle", new NoteRow("mantle.note", "Switches"))),
        Sec(new SectionDef("home", "Home") { Group = SectionGroup.Home, Order = 0 }, Page("home", "Home", new NoteRow("home.note", "Hello"))),
    ];

    [Fact]
    public void It_starts_at_home_with_the_sidebar_and_reads_nothing_until_it_is_shown()
    {
        using var w = new W();
        Assert.Equal("home", w.V.At.Section);
        Assert.Equal(["home", "system", "mantle"], w.V.Side.Select(s => s.Id));
        Assert.False(w.V.CanBack);
        w.M.Go(new Place("system", "lid"));
        Assert.Empty(w.Road.Calls);
        w.M.Show(true);
        Assert.Equal(1, w.Road.Count("lid"));
        Assert.True(w.V.Page!.Row("system.lid.on")!.Value.On);
    }

    [Fact]
    public void A_section_lists_its_pages_and_a_page_opens_under_it()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("system"));
        Assert.Equal(["Beep", "Lid"], w.V.Links.Select(l => l.Title));
        Assert.Null(w.V.Page);
        w.M.Go(new Place("system", "lid"));
        Assert.Equal(["System", "Lid"], w.V.Crumb);
        Assert.Empty(w.V.Links);
        w.M.Back();
        Assert.Equal(2, w.V.Links.Count);
        w.M.Forward();
        Assert.Equal("Lid", w.V.Title);
    }

    [Fact]
    public void Back_puts_the_scroll_where_it_was()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("system", "lid"));
        w.M.Scrolled(240);
        w.M.Go(new Place("mantle"));
        Assert.Equal(0, w.V.Scroll);
        int turn = w.V.Turn;
        w.M.Back();
        Assert.Equal(240, w.V.Scroll);
        Assert.True(w.V.Turn > turn);
    }

    [Fact]
    public void A_page_that_was_left_draws_at_once_with_what_it_had_and_reads_again()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("system", "lid"));
        w.M.Go(new Place("mantle"));
        var late = w.Road.Hold("lid");
        w.M.Go(new Place("system", "lid"));
        Assert.False(w.V.Page!.Row("system.lid.on")!.Waiting);
        Assert.True(w.V.Page.Row("system.lid.on")!.Value.On);
        late.Reply("""{"ok":true,"on":false}""");
        Assert.False(w.V.Page.Row("system.lid.on")!.Value.On);
    }

    [Fact]
    public void Closed_it_holds_no_push_and_no_read_and_forgets_what_was_typed()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("system", "lid"));
        w.M.Change("system.lid.word", "secret");
        Assert.Equal("secret", w.V.Page!.Row("system.lid.word")!.Value.ToString());
        w.M.Closed();
        Assert.Equal(0, w.Road.Subscriptions);
        Assert.Equal("", w.V.Page!.Row("system.lid.word")!.Value.ToString());
        int calls = w.Road.Calls.Count;
        w.Time.AdvanceMs(60_000);
        Assert.Equal(calls, w.Road.Calls.Count);
        w.M.Show(true);
        Assert.True(w.V.Page!.Row("system.lid.on")!.Value.On);
    }

    [Fact]
    public void A_link_to_a_row_marks_it()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Open(SettingsModel.Nav(SettingsModel.Parse("""{"row":"system.lid.on"}"""), 1));
        Assert.Equal("system.lid.on", w.V.Mark);
        Assert.Equal("Lid", w.V.Title);
    }

    [Fact]
    public void A_link_to_a_row_that_never_comes_says_so_after_two_and_a_half_seconds()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("mantle", null, "mantle.feature.gone"));
        w.Time.AdvanceMs(2300);
        Assert.Null(w.V.Said);
        for (int i = 0; i < 4; i++) w.Time.AdvanceMs(100);
        Assert.Equal(SettingsWindowModel.NoRow, w.V.Said);
        w.M.Go(new Place("home"));
        Assert.Null(w.V.Said);
    }

    [Fact]
    public void Search_finds_rows_and_windows_pages_and_back_closes_it()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("system", "beep"));
        w.M.Search("laptop");
        Assert.Contains(w.V.Found!.Mantle, f => f.Id == "system.lid.on");
        w.M.Search("colors");
        Assert.Single(w.V.Found!.Windows);
        w.M.Search("hot corners");
        Assert.Contains(w.V.Found!.Mantle, f => f.Kind == FindKind.Feature);
        w.M.Search("zzzz");
        Assert.True(w.V.Found!.None);
        w.M.Back();
        Assert.Null(w.V.Found);
        Assert.Equal("Beep", w.V.Title);
    }

    [Fact]
    public void A_result_jumps_to_its_row_and_closes_the_search()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Search("laptop");
        var f = w.V.Found!.Mantle.First(x => x.Id == "system.lid.on");
        w.M.Follow(f.To, f.Uri);
        Assert.Equal("", w.V.Query);
        Assert.Equal("system.lid.on", w.V.Mark);
    }

    [Fact]
    public void Enter_right_after_typing_goes_to_the_first_result_for_what_was_typed()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Search("laptop");
        var now = w.V.Found!.All.First();
        w.M.Search("beep");
        var want = w.V.Found!.All.First();
        Assert.NotEqual(now.To, want.To);
        w.M.Search("laptop");                      // what the window has drawn
        w.M.FollowFirst("beep");
        Assert.Equal("", w.V.Query);
        Assert.Equal((want.To.Section, want.To.Page), (w.V.At.Section, w.V.At.Page));
        w.M.FollowFirst("zzzz");                   // nothing found: said on the page, nothing opened
        Assert.True(w.V.Found!.None);
        Assert.Equal("zzzz", w.V.Query);
    }

    [Fact]
    public void The_search_says_when_the_features_could_not_be_looked_through()
    {
        using var w = new W();
        w.Road.Answer("settings.mantle", """{"ok":false,"reason":"the switches are busy"}""");
        w.M.Show(true);
        w.M.Search("lid");
        Assert.StartsWith("Mantle's features and shortcuts are not searched: ", w.V.NotSearched);
        Assert.NotEmpty(w.V.Found!.Mantle);
    }

    [Fact]
    public void Nothing_opens_windows_settings_where_a_page_of_mantles_covers_it()
    {
        using var w = new W(); w.M.Show(true);
        w.Road.Answer("settings.openWindows", """{"ok":true}""");
        w.M.OpenWindows("ms-settings:nightlight");
        Assert.Equal("Lid", w.V.Title);
        Assert.Equal(0, w.Road.Count("settings.openWindows"));
        w.M.OpenWindows("ms-settings:colors");
        Assert.Equal(1, w.Road.Count("settings.openWindows"));
        Assert.Null(w.V.Said);
        w.Road.Answer("settings.openWindows", """{"ok":false,"reason":"it is blocked here"}""");
        w.M.OpenWindows("ms-settings:colors");
        Assert.Equal("Windows Settings did not open: it is blocked here", w.V.Said);   // said once
        w.M.Hush();
        Assert.Null(w.V.Said);
    }

    [Fact]
    public void The_mantle_section_has_a_dot_while_a_feature_is_not_healthy()
    {
        using var w = new W(); w.M.Show(true);
        Assert.All(w.V.Side, s => Assert.Null(s.Dot));
        w.Road.Answer("settings.mantle", """{"ok":true,"notHealthy":2,"features":[]}""");
        w.Road.Push(SettingsFeature.ChangedEvent);
        Assert.Equal("2 not healthy", w.V.Side.Single(s => s.Id == "mantle").Dot);
    }

    [Fact]
    public void A_section_that_is_down_says_why_and_try_again_loads_it_again()
    {
        bool bad = true;
        using var w = new W(() => [.. Usual().Where(s => s.Id != "system"), bad ? new SectionSource("system", () => throw new InvalidOperationException("no"), []) : Usual()[0]]);
        w.M.Show(true);
        w.M.Go(new Place("system"));
        Assert.StartsWith(SettingsWindowModel.DownLead, w.V.Down);
        Assert.Null(w.V.Page);
        Assert.NotNull(w.V.Side.Single(s => s.Id == "system").Dot);
        Assert.Equal(3, w.V.Side.Count);   // the rest of the window is as it was
        bad = false;
        w.M.Retry();
        Assert.Null(w.V.Down);
        Assert.Equal(2, w.V.Links.Count);
    }

    [Fact]
    public void A_window_that_got_no_sections_says_so_and_try_again_brings_them()
    {
        using var w = new W(() => []);
        w.M.Show(true);
        Assert.Empty(w.V.Side);
        Assert.Contains(SettingsMap.Nothing, w.V.Down);
        w.Sources = Usual;
        w.M.Retry();
        Assert.Equal(["home", "system", "mantle"], w.V.Side.Select(s => s.Id));
        Assert.Equal("home", w.V.At.Section);
        Assert.Null(w.V.Down);
    }

    [Fact]
    public void A_read_that_failed_offers_try_again_and_that_reads_it_once_more()
    {
        using var w = new W();
        w.Road.Answer("lid", """{"ok":false,"reason":"it is busy"}""");
        w.M.Show(true);
        w.M.Go(new Place("system", "lid"));
        Assert.True(w.V.Page!.Failed);
        Assert.Contains("it is busy", w.V.Page.Row("system.lid.on")!.Reason, StringComparison.OrdinalIgnoreCase);
        var late = w.Road.Hold("lid");
        w.M.Retry(); w.M.Retry();
        Assert.True(w.V.Page.Retrying);
        Assert.Equal(1, late.Count);
        late.Reply("""{"ok":true,"on":true}""");
        Assert.False(w.V.Page.Failed);
        Assert.False(w.V.Page.Retrying);
        Assert.False(w.V.Page.Row("system.lid.on")!.Disabled);
    }

    [Fact]
    public void Only_the_last_eight_pages_are_kept()
    {
        using var w = new W(() => [.. Usual(), Sec("many", "Many", 20, Enumerable.Range(0, 12).Select(i => Page("p" + i, "Page " + i, new ToggleRow("many.p" + i, "A") { From = "lid" }) with { Reads = [Read.Verb("lid", "lid")] }).ToArray())]);
        w.M.Show(true);
        for (int i = 0; i < 12; i++) w.M.Go(new Place("many", "p" + i));
        Assert.Equal("Page 11", w.V.Title);
        w.Road.Hold("lid");                                                 // from here a page has only what it kept
        for (int i = 0; i < 7; i++) w.M.Back();
        Assert.Equal("Page 4", w.V.Title);
        Assert.False(w.V.Page!.Rows.Single().Waiting);
        w.M.Back();
        Assert.Equal("Page 3", w.V.Title);
        Assert.True(w.V.Page!.Rows.Single().Waiting);                       // made again
    }

    [Fact]
    public void A_part_that_did_not_change_is_the_same_object()
    {
        using var w = new W(); w.M.Show(true);
        w.M.Go(new Place("system", "lid"));
        var was = w.V;
        w.Road.Answer("lid.set", """{"ok":true}""");
        w.M.Change("system.lid.on", false);
        Assert.NotSame(was.Page, w.V.Page);
        Assert.Same(was.Side, w.V.Side);
        Assert.Same(was.More, w.V.More);
        Assert.Same(was.Page!.Row("system.lid.word"), w.V.Page!.Row("system.lid.word"));
        Assert.Equal(was.Turn, w.V.Turn);
    }
}
