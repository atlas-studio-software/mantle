using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Gaming: every read, every change, and what each row says when it cannot be changed. Made-up answers only.
public class GamingPagesTests
{
    const string Ca = "gaming.captures.", Gm = "gaming.game-mode.";
    static PageTest Open(PageDef page, FakeRoad road) => PageTest.Open("gaming", page, road);

    /// A made-up Windows that remembers what was changed.
    static (FakeRoad Road, JsonObject Game) Pc()
    {
        var game = JsonNode.Parse("""
            {"ok":true,"gameBar":true,"folder":{"path":"C:\\Clips","exists":true,"files":3},"values":{
             "controller":{"on":true,"set":true},"gameMode":{"on":true},"background":{"on":false,"set":true},"battery":{"on":false,"set":true},"wireless":{"on":false,"set":true},
             "buffer":{"value":30,"set":true,"options":[{"value":15,"label":"15 seconds"},{"value":30,"label":"30 seconds"}]},
             "maxLength":{"value":"custom","set":true,"why":"47 minutes","options":[{"value":120,"label":"2 hours"}]},
             "audio":{"on":true,"set":true},"mic":{"on":false,"set":true},"audioQuality":{"value":128,"set":true,"options":[{"value":96,"label":"96 kbps"},{"value":128,"label":"128 kbps"}]},
             "frameRate":{"value":30,"set":true,"options":[{"value":30,"label":"30 fps"},{"value":60,"label":"60 fps"}]},
             "quality":{"value":"standard","set":true,"options":[{"value":"standard","label":"Standard"},{"value":"high","label":"High"}]},"cursor":{"on":true,"set":true}}}
            """)!.AsObject();
        var road = new FakeRoad().Answer("gaming.get", _ => game.ToJsonString()).Answer("gaming.set", a =>
        {
            var one = game["values"]![(string)a!["key"]!]!;
            one[one["options"] != null ? "value" : "on"] = a["value"]!.DeepClone(); one["set"] = true;
            return new JsonObject { ["ok"] = true, ["now"] = a["value"]!.DeepClone() }.ToJsonString();
        });
        return (road, game);
    }

    [Fact]
    public void Game_Bar_shows_whether_it_is_installed_and_the_controller_button_is_sent()
    {
        var (road, game) = Pc();
        using var t = Open(GameBarPage.Page, road);
        Assert.Equal("Installed", t["gaming.game-bar.app"].Value.Text);
        t.Page.Change("gaming.game-bar.controller", false);
        Assert.Equal("""gaming.set {"key":"controller","value":false}""", road.Last("gaming.set"));
        Assert.False(t["gaming.game-bar.controller"].Value.On);
        game["gameBar"] = false; game["values"]!.AsObject().Remove("controller");
        using var bare = Open(GameBarPage.Page, road);
        Assert.Equal("Not installed", bare["gaming.game-bar.app"].Value.Text); Assert.Contains("Microsoft Store", bare["gaming.game-bar.app"].Reason);
        Assert.True(bare["gaming.game-bar.controller"].Disabled); Assert.StartsWith("Windows did not report this setting", bare["gaming.game-bar.controller"].Reason);
    }

    [Fact]
    public void Every_capture_setting_sends_its_own_key()
    {
        var (road, _) = Pc();
        using var t = Open(CapturesPage.Page, road);
        (string Row, string Key, Val To, string Json)[] all =
        [
            ("background", "background", true, "true"), ("battery", "battery", true, "true"), ("wireless", "wireless", true, "true"), ("buffer", "buffer", 15, "15"), ("max-length", "maxLength", 120, "120"),
            ("mic", "mic", true, "true"), ("audio-quality", "audioQuality", 96, "96"), ("audio", "audio", false, "false"),
            ("frame-rate", "frameRate", 60, "60"), ("quality", "quality", "high", "\"high\""), ("cursor", "cursor", false, "false"),
        ];
        foreach (var (row, key, to, json) in all)
        {
            t.Page.Change(Ca + row, to);
            Assert.Equal("gaming.set {\"key\":\"" + key + "\",\"value\":" + json + "}", road.Last("gaming.set"));
            Assert.Equal(to, t[Ca + row].Value);
        }
        Assert.Equal(all.Length, road.Count("gaming.set"));
    }

    [Fact]
    public void Rows_that_hang_on_another_are_read_only_while_it_is_off()
    {
        var (road, _) = Pc();
        using var t = Open(CapturesPage.Page, road);
        foreach (var id in new[] { "battery", "wireless", "buffer" }) { Assert.True(t[Ca + id].Disabled); Assert.StartsWith("Read only while \"Record what happened\" is off", t[Ca + id].Info); }
        Assert.False(t[Ca + "mic"].Disabled);
        Assert.StartsWith("Off, which is best for your frame rate", t[Ca + "background"].Info);
        t.Page.Change(Ca + "background", true);
        Assert.False(t[Ca + "battery"].Disabled); Assert.StartsWith("On: background recording keeps", t[Ca + "background"].Reason);
        t.Page.Change(Ca + "audio", false);
        foreach (var id in new[] { "mic", "audio-quality" }) { Assert.True(t[Ca + id].Disabled); Assert.StartsWith("Read only while \"Capture audio when recording a game\" is off", t[Ca + id].Info); }
    }

    [Fact]
    public void A_policy_a_custom_value_and_the_folder_say_what_they_are()
    {
        var (road, game) = Pc();
        game["policy"] = "a policy turned them off"; game["capturesOff"] = "Captures are off"; game["values"]!["cursor"]!["locked"] = "a policy sets it";
        using var t = Open(CapturesPage.Page, road);
        Assert.StartsWith("Every capture setting is read only here: a policy turned them off", t[Ca + "policy"].Text); Assert.StartsWith("Captures are off", t[Ca + "off"].Text);
        Assert.True(t[Ca + "cursor"].Disabled); Assert.StartsWith("Read only here: a policy sets it", t[Ca + "cursor"].Reason);
        Assert.Equal("Custom (set by another program)", t[Ca + "max-length"].Options[^1].Label); Assert.StartsWith("Custom: 47 minutes", t[Ca + "max-length"].Info);
        Assert.Equal("3 files", t[Ca + "folder"].Value.Text); Assert.Equal("C:\\Clips", t[Ca + "folder"].Help);
        game["folder"] = JsonNode.Parse("""{"why":"the Videos folder is missing"}"""); game.Remove("policy"); game.Remove("capturesOff");
        using var bare = Open(CapturesPage.Page, road);
        Assert.Equal("Not made yet", bare[Ca + "folder"].Value.Text); Assert.StartsWith("the Videos folder is missing", bare[Ca + "folder"].Reason, System.StringComparison.OrdinalIgnoreCase);
        Assert.False(bare.Has(Ca + "policy")); Assert.False(bare.Has(Ca + "off"));
    }

    [Fact]
    public void Open_Clips_opens_Mantles_gallery_and_a_test_run_opens_nothing()
    {
        var (road, _) = Pc(); road.Answer("clips.open", """{"ok":true}""");
        using var t = Open(CapturesPage.Page, road);
        t.Page.Press(Ca + "clips"); Assert.Equal(1, road.Count("clips.open"));
        road.Test = true; t.Page.Press(Ca + "clips"); Assert.Equal(1, road.Count("clips.open"));
    }

    [Fact]
    public void Windows_Game_Mode_is_shown_and_sent()
    {
        var road = Pc().Road.Answer("gamemode.state", """{"ok":true,"enabled":true,"on":true,"watching":true,"line":"No game open.","games":[]}""");
        using var t = Open(GameModePage.Page, road);
        Assert.Equal("Not set yet: Windows treats it as on", t[Gm + "windows"].Info!.TrimEnd('.'));
        t.Page.Change(Gm + "windows", false);
        Assert.Equal("""gaming.set {"key":"gameMode","value":false}""", road.Last("gaming.set"));
        Assert.Null(t[Gm + "windows"].Info);
    }
}
