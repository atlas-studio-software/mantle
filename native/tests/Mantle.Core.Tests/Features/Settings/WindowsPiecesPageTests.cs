using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM, Windows pieces (ui/settings/sections/ramreclaim.js). Written answers, and what the page draws without the
// feature; RamReclaimFeatureTests draws it from what the feature really answers.
public class WindowsPiecesPageTests
{
    static readonly string Since = new DateTimeOffset(new DateTime(2026, 10, 12, 15, 4, 0, DateTimeKind.Local)).ToUniversalTime().ToString("o");
    static JsonObject Piece(string id, string state = "off", string more = "") => JsonNode.Parse($$"""
        {"id":"{{id}}","state":"{{state}}","wanted":{{(state is "off" or "locked" ? "false" : "true")}},"help":"What it is.","breaks":"What goes.","why":"It needs an administrator.","how":"Use the policy."{{more}}}
        """)!.AsObject();
    static JsonObject List(params JsonObject[] change)
    {
        var all = new[] { "widgets-prelaunch", "search-highlights", "lockscreen-widgets" }.Select(id => Piece(id))
            .Concat(new[] { "search-window", "widgets-all", "widgets-package" }.Select(id => Piece(id, "locked"))).Append(Piece("start-menu", "stays", ""","ram":{"running":true,"mb":31.4}"""));
        return new() { ["ok"] = true, ["on"] = true, ["pieces"] = new JsonArray(all.Select(p => (JsonNode?)(change.FirstOrDefault(c => c["id"]!.GetValue<string>() == p["id"]!.GetValue<string>()) ?? p)).ToArray()) };
    }
    static PageTest Open(JsonObject list) => Open(new FakeRoad().Answer("ramreclaim.list", _ => list.ToJsonString()));
    static PageTest Open(FakeRoad road) => PageTest.Open("ramreclaim", WindowsPiecesPage.Page, road);

    [Fact]
    public void Three_switches_three_locked_pieces_and_what_stays()
    {
        using var t = Open(List());
        Assert.Equal("0 pieces", t["ramreclaim.status"].Value.ToString());
        var on = t["ramreclaim.widgets-prelaunch"];
        Assert.Equal((false, false, "What it is. Turning it off: What goes.", "Memory not shown right now. Windows runs it"), (on.Value.On, on.Disabled, on.Help, on.Info));
        foreach (var id in new[] { "search-window", "widgets-all", "widgets-package" })
        {
            var row = t["ramreclaim." + id];
            Assert.Equal((false, true, "What it is. If it is done: What goes."), (row.Value.On, row.Disabled, row.Help));
            Assert.Equal("Memory not shown right now. Off and locked: It needs an administrator. How: Use the policy.", row.Info);
        }
        Assert.True(t.Has("ramreclaim.yours"));
        Assert.Equal(("Uses 31.4 MB now", "What it is."), (t["ramreclaim.start-menu"].Value.ToString(), t["ramreclaim.start-menu"].Help));
    }

    [Theory]
    [InlineData("applied", "", "Off since Oct 12, 3:04 PM. Saves memory from your next sign-in")]
    [InlineData("applied", ""","effect":"next restart" """, "Off since Oct 12, 3:04 PM. Saves memory from your next restart")]
    [InlineData("applied", ""","keptForSignOut":true""", "Kept off through your last sign-out, so Windows skipped it at sign-in")]
    [InlineData("already", "", "Windows already has this off: nothing to change")]
    [InlineData("paused", "", "Saved as on, but turning off Windows pieces is switched off in Mantle’s features, so Windows runs it")]
    [InlineData("off", ""","reason":"Put back when you signed out" """, "Put back when you signed out")]
    public void The_state_in_words(string state, string more, string said)
    {
        using var t = Open(List(Piece("search-highlights", state, more + $",\"since\":\"{Since}\"")));
        Assert.Equal("Memory not shown right now. " + said, t["ramreclaim.search-highlights"].Info);
        Assert.Null(t["ramreclaim.search-highlights"].Reason);
    }

    [Theory]
    [InlineData("error", ""","reason":"Windows would not write it" """, "Windows would not write it")]
    [InlineData("drift", "", "Mantle gave no reason")]
    public void A_piece_in_trouble_says_why(string state, string more, string said)
    {
        using var t = Open(List(Piece("lockscreen-widgets", state, more)));
        Assert.Equal((said, "Memory not shown right now"), (t["ramreclaim.lockscreen-widgets"].Reason, t["ramreclaim.lockscreen-widgets"].Info));
    }

    [Fact]
    public void What_is_still_loaded_is_counted_once_and_not_the_shared_memory()
    {
        using var t = Open(List(Piece("widgets-prelaunch", "applied", ""","ram":{"running":true,"mb":120.5}"""),
            Piece("search-highlights", "applied", ""","ramNote":"Shared with search","ram":{"running":true,"mb":90}"""),
            Piece("lockscreen-widgets", "applied", ""","ram":{"running":false}""")));
        Assert.Equal(("3 pieces", "Still loaded from before: 120.5 MB. It goes at your next sign-in."), (t["ramreclaim.status"].Value.ToString(), t["ramreclaim.status"].Info));
        Assert.StartsWith("Uses 120.5 MB now. ", t["ramreclaim.widgets-prelaunch"].Info);
        Assert.StartsWith("Shared with search (Windows’ search uses 90 MB now). ", t["ramreclaim.search-highlights"].Info);
        Assert.StartsWith("Not running now. ", t["ramreclaim.lockscreen-widgets"].Info);
    }

    [Fact]
    public void A_switch_is_sent_and_what_came_back_is_shown()
    {
        var list = List();
        var road = new FakeRoad().Answer("ramreclaim.list", _ => list.ToJsonString());
        road.Answer("ramreclaim.set", a => { list = List(Piece(a!["id"]!.GetValue<string>(), "applied", $",\"since\":\"{Since}\"")); return """{"ok":true}"""; });
        using var t = Open(road);
        t.Page.Change("ramreclaim.widgets-prelaunch", true);
        Assert.Equal("""ramreclaim.set {"id":"widgets-prelaunch","on":true}""", road.Last("ramreclaim.set"));
        Assert.True(t["ramreclaim.widgets-prelaunch"].Value.On);
        Assert.Contains("Off since Oct 12", t["ramreclaim.widgets-prelaunch"].Info);
        Assert.Equal("1 piece", t["ramreclaim.status"].Value.ToString());

        road.Answer("ramreclaim.set", """{"ok":false,"reason":"Windows would not write it"}""");
        t.Page.Change("ramreclaim.search-highlights", true);
        Assert.False(t["ramreclaim.search-highlights"].Value.On);
        Assert.Equal("Windows would not write it", t["ramreclaim.search-highlights"].Reason);
    }

    [Fact]
    public void A_locked_piece_cannot_be_switched()
    {
        var road = new FakeRoad().Answer("ramreclaim.list", _ => List().ToJsonString());
        using var t = Open(road);
        t.Page.Change("ramreclaim.widgets-all", true);
        Assert.Equal(0, road.Count("ramreclaim.set"));
    }

    [Fact]
    public void The_notes_above_the_list()
    {
        using (var quiet = Open(List())) Assert.DoesNotContain(quiet.Page.View.Rows, r => r.Id.StartsWith("ramreclaim.note."));
        var list = List(); list["test"] = true; list["on"] = false; list["journalError"] = "it is damaged"; list["measureReason"] = "Memory is not measured while a game runs";
        using var t = Open(list);
        Assert.Equal(["This is a test copy of Mantle: nothing is changed in Windows.",
            "Turning off Windows pieces is switched off in Mantle’s features, so Windows runs all of them.",
            "Mantle could not read its undo record: it is damaged", "Memory is not measured while a game runs"],
            t.Page.View.Rows.Where(r => r.Id.StartsWith("ramreclaim.note.")).Select(r => r.Label));
    }

    [Fact]
    public void A_piece_that_is_not_listed_says_so()
    {
        using var t = Open(new FakeRoad().Answer("ramreclaim.list", """{"ok":true,"on":true,"pieces":[]}"""));
        foreach (var id in new[] { "widgets-prelaunch", "widgets-all" })
            Assert.Equal((true, "Mantle did not list this piece"), (t["ramreclaim." + id].Disabled, t["ramreclaim." + id].Reason));
        Assert.Equal("Mantle did not list this piece", t["ramreclaim.start-menu"].Help);
    }

    [Fact]
    public void An_unreadable_list_says_why()
    {
        using var t = Open(new FakeRoad().Answer("ramreclaim.list", """{"ok":false,"reason":"it stopped"}"""));
        Assert.Contains("it stopped", t["ramreclaim.status"].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.False(t.Has("ramreclaim.missing"));
    }

    [Fact]
    public void A_Mantle_without_the_feature_says_so_once_and_draws_no_control()
    {
        using var t = Open(new FakeRoad().Answer("ramreclaim.list", """{"ok":false,"reason":"Mantle has no command called \"ramreclaim.list\""}"""));
        Assert.Equal([WindowsPiecesPage.Missing], t.Page.View.Rows.Select(r => r.Label));
    }

    [Fact]
    public void A_feature_that_did_not_start_is_said_with_the_reason_the_host_has()
    {
        var road = new FakeRoad().Answer("ramreclaim.list", """{"ok":false,"reason":"Mantle has no command called \"ramreclaim.list\""}""")
            .Answer("features.list", """[{"name":"levitate","reason":"working"},{"name":"ramreclaim","ok":false,"reason":"its record could not be opened"}]""");
        using var t = Open(road);
        Assert.Equal([WindowsPiecesPage.Missing + " Why: its record could not be opened"], t.Page.View.Rows.Select(r => r.Label));
        Assert.Equal(1, road.Count("features.list"));
        var fine = new FakeRoad().Answer("ramreclaim.list", _ => List().ToJsonString());
        using var on = Open(fine);
        Assert.Equal(0, fine.Count("features.list"));
    }

    [Fact]
    public void The_list_is_read_again_every_ten_seconds()
    {
        var road = new FakeRoad().Answer("ramreclaim.list", _ => List().ToJsonString());
        using var t = Open(road);
        t.AdvanceMs(10100);
        Assert.Equal(2, road.Count("ramreclaim.list"));
    }
}
