using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Web;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// What is said between Mantle and a web wallpaper, both ways, and what its page is refused.
public class WebWallTalkTests
{
    const string Ready = """{"kind":"ready","listener":true,"sysinfo":true}""", Loaded = """{"kind":"loaded"}""";
    readonly ManualScheduler _h = new();
    readonly List<string> _posted = new(), _said = new(), _log = new();
    (int, int)? _at;
    int _reads;

    static DeskItem Item(bool sys = false, bool input = false, params (string, JsonNode?)[] props)
        => new("w", "t", WallpaperKinds.Web, null, WallpaperLook.Plain, false, null, props.Select(p => new KeyValuePair<string, JsonNode?>(p.Item1, p.Item2)).ToArray(), sys, input);

    WebWallTalk Talk(DeskItem i, bool held = false)
        => new(i, held, j => _posted.Add(Short(j)), _h.Delay, () => _h.NowMs, new WebWallFeeds(_h.Delay, () => "{" + ++_reads + "}", () => _at),
            () => _said.Add("drawn"), why => _said.Add("failed " + why), n => _said.Add("note " + n), _log.Add);

    static string Short(string json)
    {
        var o = (JsonObject)JsonNode.Parse(json)!;
        Assert.Equal("wp", (string?)o["mantle"]);
        o.Remove("mantle");
        string kind = (string)o["kind"]!;
        o.Remove("kind");
        return (kind + " " + string.Join(" ", o.Select(p => p.Value?.ToJsonString() ?? "null"))).TrimEnd();
    }
    string[] Posted() { var a = _posted.ToArray(); _posted.Clear(); return a; }
    string[] Said() { var a = _said.ToArray(); _said.Clear(); return a; }

    [Fact]
    public void A_page_that_is_ready_gets_its_settings_in_order_and_is_seen()
    {
        using var t = Talk(Item(false, false, ("b", 2), ("a", "x"), ("none", null)));
        t.Heard(Loaded);
        Assert.Empty(Said());
        t.Heard(Ready);
        Assert.Equal(new[] { "drawn" }, Said());
        Assert.Equal(new[] { """props [["b",2],["a","x"],["none",null]]""" }, Posted());
        _h.Advance(60_000);
        Assert.Empty(Said().Concat(Posted()));
    }

    [Fact]
    public void One_that_cannot_hear_is_drawn_and_its_card_says_what_it_misses()
    {
        using (var t = Talk(Item(true, false, ("a", 1)))) t.Heard("""{"kind":"ready"}""");
        Assert.Equal(new[] { "drawn", "note " + WebWallTalk.NoListener + "; " + WebWallTalk.NoReceiver }, Said());
        using (var t = Talk(Item())) t.Heard("""{"kind":"ready","listener":"true"}""");
        Assert.Equal(new[] { "drawn" }, Said());   // it asked for neither, so it misses neither
    }

    [Fact]
    public void A_page_without_the_bridge_is_given_up_after_four_seconds_and_what_it_says_later_counts_for_nothing()
    {
        using var t = Talk(Item());
        t.Heard(Loaded);
        _h.Advance(3900);
        Assert.Empty(Said());
        _h.Advance(200);
        Assert.Equal(new[] { "failed " + WebWallTalk.NoBridge }, Said());
        t.Heard(Ready); t.Heard("""{"kind":"error","reason":"x"}"""); t.Hold(true); t.Item(Item(true)); t.Press("w", "a", true);
        Assert.Empty(Said().Concat(Posted()));
    }

    [Fact]
    public void One_that_loads_itself_again_hears_everything_again_but_not_for_ever()
    {
        using var t = Talk(Item(false, false, ("a", 1)));
        for (int i = 0; i < WebWallTalk.MostLoads; i++) { t.Heard(Loaded); t.Heard(Ready); }
        Assert.Equal(WebWallTalk.MostLoads, Posted().Count(p => p == """props [["a",1]]"""));
        Assert.Equal(new[] { "drawn" }, Said());
        _h.Advance(61_000);
        for (int i = 0; i < WebWallTalk.MostLoads; i++) t.Heard(Loaded);
        Assert.Empty(Said());
        t.Heard(Loaded);
        Assert.Equal(new[] { "failed " + WebWallTalk.Reloads }, Said());
    }

    [Fact]
    public void Five_complaints_a_load_are_passed_on_cut_short_and_never_logged()
    {
        using var t = Talk(Item());
        t.Heard(Loaded); t.Heard(Ready); Said();
        t.Heard(new JsonObject { ["kind"] = "error", ["reason"] = new string('x', 3000) }.ToJsonString());
        Assert.True(Said().Single().Length <= "note ".Length + WebWallTalk.MostText + 1);
        foreach (var r in new[] { "\"\"", "7", "null", "\"boom (a.js:3)\"", "\"sixth\"", "\"seventh\"" }) t.Heard($$"""{"kind":"error","reason":{{r}}}""");
        Assert.Equal(new[] { "note an error without a message", "note an error without a message", "note an error without a message", "note boom (a.js:3)" }, Said());
        t.Heard(Loaded);
        t.Heard("""{"kind":"error","reason":"again"}""");
        Assert.Equal(new[] { "note again" }, Said());
        Assert.Empty(_log);
    }

    [Fact]
    public void A_page_that_was_stopped_from_leaving_is_a_refusal_and_nothing_else()
    {
        int left = 0;
        using var t = new WebWallTalk(Item(), false, j => _posted.Add(Short(j)), _h.Delay, () => _h.NowMs, new WebWallFeeds(_h.Delay, () => "", () => _at),
            () => _said.Add("drawn"), why => _said.Add("failed " + why), n => _said.Add("note " + n), _log.Add, () => left++);
        t.Heard("""{"kind":"leave","url":"https://example.com"}""");
        Assert.Equal(1, left);
        Assert.Empty(Said().Concat(Posted()).Concat(_log));     // no word on its card, and where it wanted to go is not kept
        t.Dispose();
        t.Heard("""{"kind":"leave"}""");
        Assert.Equal(1, left);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("[]")]
    [InlineData("\"ready\"")]
    [InlineData("""{"kind":5}""")]
    [InlineData("""{"kind":"READY"}""")]
    [InlineData("""{"kind":"open","url":"https://example.com"}""")]
    [InlineData("""{"kind":"ready","kind":"ready"}""")]
    [InlineData("""{"kind":{"a":{"b":{"c":{"d":1}}}}}""")]
    [InlineData("""{"mantle":"wp"}""")]
    public void Anything_else_it_says_is_left_alone_and_said_once(string? json)
    {
        using var t = Talk(Item());
        t.Heard(json); t.Heard(json);
        Assert.Empty(Said().Concat(Posted()));
        Assert.Equal("a message that is not one of the bridge's was left alone", _log.Single());
    }

    [Fact]
    public void A_message_that_is_too_long_is_not_even_looked_at()
    {
        using var t = Talk(Item());
        t.Heard("""{"kind":"ready","pad":" """ + new string('x', WebWallTalk.MostMessage) + "\"}");
        Assert.Empty(Said());
    }

    [Fact]
    public void A_changed_setting_is_told_alone_and_a_button_is_only_pressed()
    {
        using var t = Talk(Item(false, false, ("a", 1), ("b", "x")));
        t.Item(Item(false, false, ("a", 2), ("b", "x")));
        Assert.Empty(Posted());   // not ready: it hears them all when it is
        t.Press("w", "go", true);
        t.Heard(Ready);
        Assert.Equal(new[] { """props [["a",2],["b","x"]]""" }, Posted());
        t.Item(Item(false, false, ("a", 2), ("b", "x")));
        Assert.Empty(Posted());
        t.Item(Item(false, false, ("a", 2), ("b", "y"), ("c", null)));
        Assert.Equal(new[] { """prop "b" "y" """.TrimEnd(), """prop "c" null""" }, Posted());
        t.Press("w", "go", true); t.Press("other", "go", true);
        Assert.Equal(new[] { """prop "go" true""" }, Posted());
        t.Item(Item(false, false, ("a", 9)) with { Id = "other" });
        Assert.Empty(Posted());
    }

    [Fact]
    public void Pause_holds_the_page_and_both_feeds_and_go_on_starts_them_again()
    {
        using var t = Talk(Item(true, true));
        _h.Advance(5000);
        Assert.Equal(0, _reads);   // nothing runs before the page is there
        t.Heard(Ready);
        _at = (3, 4);
        _h.Advance(2050);
        Assert.Equal(new[] { "cursor 3 4", "sysinfo \"{2}\"", "sysinfo \"{3}\"" }, Posted().Order(StringComparer.Ordinal));
        t.Hold(true); t.Hold(true);
        _at = (5, 6);
        int reads = _reads;
        _h.Advance(10_000);
        Assert.Equal(new[] { "pause" }, Posted());
        Assert.Equal(reads, _reads);
        t.Hold(false);
        _h.Advance(1050);
        Assert.Equal(new[] { "resume", "cursor 5 6", $"sysinfo \"{{{reads + 2}}}\"" }, Posted());
        t.Dispose();
        _h.Advance(10_000);
        Assert.Empty(Posted());
    }

    [Fact]
    public void One_that_is_ready_while_paused_is_told_to_hold_and_fed_nothing()
    {
        using var t = Talk(Item(true, true), held: true);
        _at = (1, 1);
        t.Heard(Ready);
        _h.Advance(5000);
        Assert.Equal(new[] { "pause" }, Posted());
        t.Heard(Loaded); t.Heard(Ready);
        Assert.Equal(new[] { "pause" }, Posted());   // one that loads itself again is held again
        Assert.Equal(0, _reads);
    }

    [Fact]
    public void Its_page_stays_its_page_and_each_refusal_is_a_line_without_the_address()
    {
        var log = new List<string>();
        var g = new WebWallGuard("w1", log.Add);
        Assert.True(g.MayOpen("mantle-wp://mantle/"));
        Assert.True(g.MayFrame("mantle-wp://w1.wp/index.html"));
        Assert.True(g.MayFrame("mantle-wp://w1.wp/two.html?x"));
        Assert.Empty(log);
        foreach (var u in new[] { "https://example.com/secret", "mantle-wp://w2.wp/", "mantle-wp://mantle/", "file:///C:/x", "about:blank", "javascript:alert(1)", "data:text/html,x", "", null }) Assert.False(g.MayFrame(u));
        foreach (var u in new[] { "https://example.com/secret", "mantle-wp://w1.wp/", null }) Assert.False(g.MayOpen(u));
        Assert.Equal(new[] { "wallpaper w1: refused: leaving its page", "wallpaper w1: refused: leaving its page", "wallpaper w1: refused: leaving its page (and it is not said again)" }, log);
        Assert.False(g.Refuse("the camera"));
        Assert.Equal("wallpaper w1: refused: the camera", log[^1]);
    }
}
