using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Generated;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The sidebar, deep links, claims and crumbs over made-up sections, and the standing check of the real ones.
public class SettingsMapTests
{
    internal static SectionSource Sec(string id, string title, double order, params PageDef[] pages) => Sec(new SectionDef(id, title) { Order = order }, pages);
    internal static SectionSource Sec(SectionDef def, params PageDef[] pages) => new(def.Id, () => def, pages.Select(p => new PageSource(p.Id, () => p)).ToArray());
    internal static PageDef Page(string id, string title, params RowDef[] rows) => new(id, title) { Groups = [new GroupDef(null, rows)] };

    static SettingsMap Map() => new(
    [
        Sec("system", "System", 10,
            Page("display", "Display", new ToggleRow("display.nightlight", "Night light") { Uris = ["ms-settings:nightlight"] }) with { Order = 1, Replaces = ["display"], Uris = ["ms-settings:display"] },
            Page("power", "Power & battery", new StatusRow("power.battery", "Battery")) with { Order = 2, Replaces = ["power"], Uris = ["ms-settings:powersleep"] }),
        Sec(new SectionDef("about", "About Mantle") { Group = SectionGroup.Mantle, Order = 1020 }, Page("about", "About Mantle", new StatusRow("about.version", "Mantle version"))),
        Sec(new SectionDef("mantle", "Mantle") { Group = SectionGroup.Mantle, Order = 1000 }, Page("mantle", "Mantle")),
        Sec(new SectionDef("home", "Home") { Group = SectionGroup.Home, Order = 0 }, Page("home", "Home")),
    ]);

    /// Every page lane relies on this one: a wrong id, a double row id, a throw in a page's class shows here and not on screen.
    [Fact] public void Every_real_section_and_page_loads() => Assert.Empty(new SettingsMap(SettingsMap.Real).Faults);

    /// The app reads this list; it once read an empty one of its own, and Settings opened with an empty sidebar.
    [Fact]
    public void The_list_the_app_gets_is_the_real_one()
    {
        Assert.Same(SettingsCatalog.All, SettingsMap.Real);
        Assert.Superset(new HashSet<string> { "home", "system", "devices", "internet", "personalization", "mantle", "about", "update" }, new SettingsMap(SettingsMap.Real).Sections.Select(s => s.Id).ToHashSet());
    }

    [Fact]
    public void Not_one_section_is_a_fault_and_a_log_line()
    {
        var lines = new List<string>();
        Assert.Equal(["settings: " + SettingsMap.Nothing], new SettingsMap([], lines.Add).Faults);
        Assert.Equal(["settings: there is not one section to show"], lines);
    }

    [Fact]
    public void Home_first_then_windows_then_mantle_each_by_order()
        => Assert.Equal(["home", "system", "mantle", "about"], Map().Sections.Select(s => s.Id));

    [Theory]
    [InlineData("system", null, null, "system", null, null)]                                        // its list of pages
    [InlineData("system", "power", null, "system", "power", null)]
    [InlineData("power", null, null, "system", "power", null)]                                      // an old id
    [InlineData("display", null, "display.nightlight", "system", "display", "display.nightlight")]
    [InlineData(null, null, "display.nightlight", "system", "display", "display.nightlight")]       // a row alone
    [InlineData("system", "power", "display.nightlight", "system", "display", "display.nightlight")] // a row's own place wins
    [InlineData(null, null, "display.made-while-running", "system", "display", "display.made-while-running")]
    [InlineData(null, null, "mantle.feature.gamemode", "mantle", null, "mantle.feature.gamemode")]
    [InlineData("about", null, null, "about", null, null)]                                          // one page: no page name
    [InlineData("about", "about", null, "about", null, null)]
    [InlineData("system", "nope", null, "system", null, null)]
    [InlineData("nope", null, null, "home", null, null)]
    [InlineData(null, null, null, "home", null, null)]
    public void A_link_lands(string? section, string? page, string? row, string at, string? atPage, string? atRow)
        => Assert.Equal(new Spot(at, atPage, atRow), Map().Resolve(section, page, row));

    [Fact]
    public void A_page_of_windows_settings_that_mantle_has_is_claimed()
    {
        var m = Map();
        Assert.Equal(new Place("system", "display", "display.nightlight"), m.ClaimOf("ms-settings:nightlight"));
        Assert.Equal(new Place("system", "power"), m.ClaimOf("MS-SETTINGS:PowerSleep"));
        Assert.Null(m.ClaimOf("ms-settings:colors"));
    }

    [Fact]
    public void The_crumb_names_the_page_only_when_there_is_a_choice()
    {
        var m = Map();
        Assert.Equal(["System", "Power & battery"], m.Crumb(m.Resolve("power")));
        Assert.Equal(["System"], m.Crumb(m.Resolve("system")));
        Assert.Equal(["About Mantle"], m.Crumb(m.Resolve("about")));
        Assert.Equal("power", m.PageAt(m.Resolve("power"))!.Id);
        Assert.Equal("about", m.PageAt(m.Resolve("about"))!.Id);
        Assert.Null(m.PageAt(m.Resolve("system")));
    }

    [Fact]
    public void The_foot_of_a_page_keeps_mantles_own_pages_in_mantle_and_leaves_itself_out()
    {
        var m = Map();
        var power = m.More(m.Resolve("power"));
        Assert.DoesNotContain(power, l => l.Uri == "ms-settings:powersleep");   // this page
        Assert.All(power, l => Assert.Null(l.To));
        Assert.Equal(["HDR", "Graphics"], m.More(m.Resolve("display")).Select(l => l.Label));   // Night light is a row of this page
        foreach (var s in m.Sections) Assert.All(m.More(new Spot(s.Id)), l => Assert.StartsWith("ms-settings:", l.Uri));
        var update = new SettingsMap([Sec(new SectionDef("home", "Home") { Group = SectionGroup.Home, Order = 0 }, Page("home", "Home")), Sec("aa", "Aa", 10, Page("up", "Update") with { Uris = ["ms-settings:windowsupdate"] }, Page("b", "B"))]);
        Assert.Equal([new Place("aa", "up"), null, null, null], update.More(new Spot("home")).Select(l => l.To));   // related, then the three only Windows has
    }

    [Fact]
    public void A_page_that_throws_is_the_only_one_down()
    {
        var ok = Page("fine", "Fine", new StatusRow("aa.x", "X"));
        var m = new SettingsMap([new SectionSource("aa", () => new SectionDef("aa", "Aa"), [new PageSource("bad", () => throw new InvalidOperationException("made up")), new PageSource("fine", () => ok)])]);
        Assert.Equal(["aa/bad: something went wrong in Mantle"], m.Faults);
        Assert.NotNull(m.PageAt(m.Resolve("aa", "fine")));
        var down = m.Resolve("aa", "bad", "aa.gone");
        Assert.Contains("something went wrong in Mantle", down.Down);
        Assert.Null(down.Row);
        Assert.Null(m.PageAt(down));
    }

    public static TheoryData<string, SectionSource[], string> Wrongs() => new()
    {
        { "id", [Sec("Aa", "Aa", 1, Page("p", "P"))], "must be lower-case letters" },
        { "no pages", [Sec("aa", "Aa", 1)], "it has no pages" },
        { "title", [Sec("aa", " ", 1, Page("p", "P"))], "it has no title" },
        { "row twice", [Sec("aa", "Aa", 1, Page("p", "P", new StatusRow("r", "R")), Page("q", "Q", new StatusRow("r", "R")))], "\"r\" is used twice" },
        { "row id", [Sec("aa", "Aa", 1, Page("p", "P", new StatusRow("a b", "R")))], "\"a b\" may have letters" },
        { "uri", [Sec("aa", "Aa", 1, Page("p", "P") with { Uris = ["http://x"] })], "must be an ms-settings: page" },
        { "no old section", [Sec("aa", "Aa", 1, Page("p", "P") with { Replaces = ["nope"] })], "which is not one of" },
        { "a living section", [Sec("aa", "Aa", 1, Page("p", "P") with { Replaces = ["sound"] }), Sec("sound", "Sound", 2, Page("sound", "Sound"))], "a section of its own" },
        { "taken", [Sec("aa", "Aa", 1, Page("p", "Pee") with { Replaces = ["sound"] }), Sec("bb", "Bb", 2, Page("q", "Q") with { Replaces = ["sound"] })], "which the page Pee already replaces" },
    };
    [Theory, MemberData(nameof(Wrongs))]
    public void A_mistake_is_one_fault_with_its_reason(string what, SectionSource[] sources, string why)
    {
        _ = what;
        Assert.Contains(why, Assert.Single(new SettingsMap(sources).Faults));
    }

    [Fact]
    public void The_dot_says_what_is_wrong()
    {
        var m = new SettingsMap([Sec("aa", "Aa", 1), Sec("mantle", "Mantle", 2, Page("mantle", "Mantle"))]);
        Assert.Equal("Could not be loaded: it has no pages", m.Dot(m.Section("aa")!, 3), ignoreCase: true);
        Assert.Equal("3 not healthy", m.Dot(m.Section("mantle")!, 3));
        Assert.Null(m.Dot(m.Section("mantle")!, 0));
    }
}
