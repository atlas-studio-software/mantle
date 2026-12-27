using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Desktop;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Generated;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Every link from one place in Settings to another, over the real pages (the registry, so a new page is in by
/// itself). A link to a place that isn't there never fails loudly: the map lands on Home or on a page with nothing marked.</summary>
public class SettingsLinksTests
{
    static readonly SettingsMap Map = new(SettingsCatalog.All);

    [Fact]
    public void System_has_its_fourteen_pages_in_order_and_took_over_the_four_old_sections()
    {
        var pages = Map.Section("system")!.Pages.Select(p => p.Def).ToList();
        Assert.Equal(["display", "sound", "notifications", "power", "storage", "multitasking", "nearby", "projecting", "remote", "clipboard", "aboutpc", "activation", "troubleshoot", "recovery"], pages.Select(p => p.Id));
        Assert.Equal(["Power & battery", "Nearby sharing", "Projecting to this PC", "Remote Desktop", "About"],
            new[] { "power", "nearby", "projecting", "remote", "aboutpc" }.Select(id => pages.Single(p => p.Id == id).Title));
        Assert.All(pages, p => { Assert.False(string.IsNullOrWhiteSpace(p.Help), p.Id); Assert.True(SettingsLook.Knows(p.Icon!), p.Id); });
        foreach (var (old, row) in new[] { ("display", "display.brightness"), ("sound", "sound.output"), ("notifications", "notifications.dnd"), ("power", "power.mode") })
        {
            Assert.Null(Map.Sections.FirstOrDefault(x => x.Id == old));                 // no section of its own any more
            Assert.Equal(new Spot("system", old), Map.Resolve(old));                    // the old section's id
            Assert.Equal(new Spot("system", old, row), Map.Resolve(old, null, row));    // an old link to a row in it
            Assert.Equal(new Spot("system", old, row), Map.Resolve(null, null, row));
        }
    }

    /// All of Mantle's features at once, so a link to one that isn't there shows. Home links to those that need a look.
    static readonly (string Name, Func<FeatureInfo, FeatureInfo> Is)[] Worlds =
    [
        ("all well", f => f),
        ("all broken", f => f with { Ok = false, Running = false, Reason = "made-up fault" }),
        ("all resting", f => f with { Running = false, Resting = "a game runs" }),
    ];
    static MantleFakes Fakes(Func<FeatureInfo, FeatureInfo> how) => new(Catalogs.Features.Select(d => how(MantleFakes.Info(d))));

    /// One page, opened: where it links to, and the rows it draws.
    static (List<(string From, Place To)> Links, HashSet<string> Rows) Look(string section, PageDef page, Func<FeatureInfo, FeatureInfo> how)
    {
        var road = Fakes(how).Road;
        var links = new List<(string, Place)>();
        var rows = page.Rows.Select(r => r.Id).ToHashSet();
        foreach (var b in page.Rows.OfType<ButtonRow>()) if (b.Go != null) links.Add((b.Id, b.Go));
        using var t = PageTest.Open(section, page, road);
        void See(IEnumerable<RowView> drawn)
        {
            foreach (var r in drawn)
            {
                rows.Add(r.Id);
                if (r.Def is ButtonRow { Go: { } go }) links.Add((r.Id, go));
                if (r.Data is HomeTilesData tiles) links.AddRange(tiles.Tiles.Select(x => (r.Id + " " + x.Title, x.Go)));
                foreach (var i in r.Items) See(i.Rows);
            }
        }
        See(t.Page.View.Rows);
        foreach (var r in t.Page.View.Rows.ToList())
        {
            if (r.Def is ButtonRow { Confirm: null }) t.Page.Press(r.Id);
            foreach (var i in r.Items)
                foreach (var a in i.Item.Actions.Where(a => a.Confirm == null))
                {
                    t.Page.Press(r.Id, a.Id, i.Item.Key);
                    if (a.Opens) See(t.Page.View.Rows.Where(x => x.Id == r.Id));   // an open item's own rows
                }
        }
        links.AddRange(t.Went.Select(w => (page.Id, w)));
        foreach (var call in road.Calls.Where(c => c.StartsWith("settings.open {", StringComparison.Ordinal)))
        {
            var a = JsonNode.Parse(call["settings.open ".Length..])!;
            links.Add((page.Id + " settings.open", new Place((string?)a["section"] ?? "home", (string?)a["page"], (string?)a["row"])));
        }
        return (links, rows);
    }

    /// Why a link lands nowhere, or null.
    static string? Lost(Place to, Func<string, PageDef, HashSet<string>> rows)
    {
        var at = Map.Resolve(to.Section);
        if (at.Section == "home" && to.Section != "home") return "no section " + to.Section;
        if (to.Page != null && Map.Section(at.Section)!.Pages.All(p => p.Def.Id != to.Page)) return $"no page {to.Page} in {at.Section}";
        if (to.Row == null) return null;
        var spot = Map.Resolve(to);
        if (Map.PageAt(spot) is not { } page) return $"no page has the row {to.Row}";
        return rows(spot.Section, page).Contains(to.Row) ? null : $"no row {to.Row} on {spot.Section}/{page.Id}";
    }

    [Fact]
    public void Every_link_inside_settings_lands_on_a_page_and_row_that_are_there()
    {
        var bad = new SortedSet<string>(StringComparer.Ordinal);
        var all = new HashSet<Place>();
        foreach (var (world, how) in Worlds)
        {
            var seen = new Dictionary<string, HashSet<string>>();
            var links = new List<(string From, Place To)>();
            foreach (var s in Map.Sections)
            {
                foreach (var p in s.Pages)
                {
                    var (l, r) = Look(s.Id, p.Def, how);
                    seen[s.Id + "/" + p.Def.Id] = r;
                    links.AddRange(l.Select(x => (s.Id + "/" + p.Def.Id + ": " + x.From, x.To)));
                    links.AddRange(Map.More(new Spot(s.Id, s.Single ? null : p.Def.Id)).Where(m => m.To != null).Select(m => (s.Id + "/" + p.Def.Id + " foot: " + m.Label, m.To!)));
                }
                links.AddRange(Map.More(new Spot(s.Id)).Where(m => m.To != null).Select(m => (s.Id + " foot: " + m.Label, m.To!)));
            }
            links.AddRange(new[] { true, false }.SelectMany(w => DeskMenu.Rows(w)).Where(r => r is { Command: "settings.open", Section: not null }).Select(r => ("desktop menu: " + r.Label, new Place(r.Section!))));
            var index = new SettingsSearch(Map, FakeRoad.Read(Fakes(how).Answer().ToJsonString()), SettingsTable.Pages).Index;
            links.AddRange(index.Where(f => f.To != null).Select(f => ("search: " + f.Id, f.To!)));

            foreach (var (from, to) in links)
            {
                all.Add(to);
                if (Lost(to, (s, p) => seen[s + "/" + p.Id]) is { } why) bad.Add($"{from} -> {why} ({world})");
            }
        }
        Assert.True(bad.Count == 0, bad.Count + " links go nowhere:\n" + string.Join("\n", bad.Take(60)));
        // the links were really found: a button, a list's button, a tile, one per feature that needs a look
        Assert.Contains(new Place("mantle", null, "mantle.corners"), all);
        Assert.Contains(new Place("mantle", null, SettingsSearch.FeatureRow("topbar")), all);
        Assert.Contains(new Place("network"), all);
        Assert.Contains(new Place("mantle", null, SettingsSearch.FeatureRow("gamemode")), all);
    }

    [Theory]
    [InlineData("nowhere", null, null, "no section nowhere")]
    [InlineData("system", "nowhere", null, "no page nowhere in system")]
    [InlineData("mantle", null, "mantle.feature.nowhere", "no row mantle.feature.nowhere on mantle/mantle")]
    [InlineData("power", null, null, null)]   // an old id a page took over
    public void A_link_to_a_place_that_is_not_there_is_found(string section, string? page, string? row, string? why)
        => Assert.Equal(why, Lost(new Place(section, page, row), (_, p) => p.Rows.Select(r => r.Id).ToHashSet()));
}
