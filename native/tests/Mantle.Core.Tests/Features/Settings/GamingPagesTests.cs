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

    static string Mantle(bool on = true, string extra = "") => """
        {"ok":true,"features":[{"name":"other","enabled":true},{"name":"gamemode","ok":true,"enabled":ON,"options":[
          {"key":"auto","label":"Turn on by itself","help":"For games it knows","value":true},{"key":"liftSaver","label":"Lift Energy saver","value":false,"note":"This PC has no battery"}]EXTRA}]}
        """.Replace("ON", on ? "true" : "false").Replace("EXTRA", extra);
    static FakeRoad Mode(string state, string? mantle = null) => Pc().Road.Answer("gamemode.state", state).Answer("settings.mantle", mantle ?? Mantle());

    [Fact]
    public void Windows_Game_Mode_is_shown_and_sent()
    {
        var road = Mode("""{"ok":true,"enabled":true,"on":false,"auto":true,"rest":{"on":false}}""");
        using var t = Open(GameModePage.Page, road);
        Assert.Equal("Not set yet: Windows treats it as on", t[Gm + "windows"].Info!.TrimEnd('.'));
        t.Page.Change(Gm + "windows", false);
        Assert.Equal("""gaming.set {"key":"gameMode","value":false}""", road.Last("gaming.set"));
        Assert.Null(t[Gm + "windows"].Info);
    }

    [Fact]
    public void Mantle_game_mode_follows_its_own_pushes()
    {
        using var t = Open(GameModePage.Page, Mode("""{"ok":true,"enabled":true,"on":false,"auto":true,"rest":{"on":false},"watching":false,"reason":"the watcher stopped"}"""));
        Assert.Equal("Off · waiting for a game", t[Gm + "mantle-status"].Value.Text);
        Assert.StartsWith("Games are not being watched: the watcher stopped", t[Gm + "mantle-status"].Reason);
        Assert.Equal("Nothing right now: Mantle game mode is off", t[Gm + "mantle-actions"].Empty);
        t.Road.Answer("gamemode.state", """
            {"ok":true,"enabled":true,"on":true,"how":"manual","watching":true,"game":{"title":"Some Game","file":"game.exe"},"actions":[
             {"key":"power","label":"Best power mode","status":"ok","text":"Was balanced"},{"key":"apps trim","label":"Free memory","status":"failed","text":"it was refused"},{"key":"x","status":"blocked"}]}
            """); t.Road.Push("gamemode.state");
        Assert.Equal("On · Some Game · by hand", t[Gm + "mantle-status"].Value.Text); Assert.Equal(Tone.Ok, t[Gm + "mantle-status"].Tone);
        var acts = t[Gm + "mantle-actions"].Items;
        Assert.Equal(["Done", "Failed", "Not possible"], acts.Select(i => i.Item.Value));
        Assert.Equal("Was balanced", acts[0].Item.Help); Assert.StartsWith("it was refused", acts[1].Reason, System.StringComparison.OrdinalIgnoreCase); Assert.Contains("no reason came back", acts[2].Reason, System.StringComparison.OrdinalIgnoreCase);
        t.Road.Answer("gamemode.state", """{"ok":true,"enabled":true,"on":false,"rest":{"on":true}}"""); t.Road.Push("gamemode.state");
        Assert.Equal("Resting for a game", t[Gm + "mantle-status"].Value.Text);
    }

    [Fact]
    public void Mantles_own_switch_and_options_are_sent_and_kept_while_it_is_off()
    {
        var mantle = Mantle();
        var road = Pc().Road.Answer("gamemode.state", """{"ok":true,"enabled":true,"on":false,"auto":false}""").Answer("settings.mantle", _ => mantle)
            .Answer("settings.enable", _ => { mantle = Mantle(false); return """{"ok":true,"feature":{"enabled":false}}"""; })
            .Answer("settings.option", """{"ok":true,"option":{"value":false}}""");
        using var t = Open(GameModePage.Page, road);
        Assert.Equal("Off · turns on only by hand", t[Gm + "mantle-status"].Value.Text);
        Assert.Equal("Turn on by itself", t[Gm + "mantle-auto"].Label); Assert.Equal("For games it knows", t[Gm + "mantle-auto"].Help);
        Assert.StartsWith("This PC has no battery", t[Gm + "mantle-saver"].Reason);
        Assert.True(t[Gm + "mantle-boost"].Disabled); Assert.StartsWith("Mantle game mode has no \"boost\" option in this build", t[Gm + "mantle-boost"].Reason);
        t.Page.Change(Gm + "mantle-auto", false);
        Assert.Equal("""settings.option {"feature":"gamemode","key":"auto","value":false}""", road.Last("settings.option"));
        t.Page.Change(Gm + "mantle", false);
        Assert.Equal("""settings.enable {"feature":"gamemode","on":false}""", road.Last("settings.enable"));
        Assert.Equal("Switched off", t[Gm + "mantle-status"].Value.Text);
        Assert.StartsWith("Kept for when Mantle game mode is switched on again", t[Gm + "mantle-auto"].Info);
        t.Page.Press(Gm + "mantle-more");
        Assert.Equal(new Place("mantle", null, "mantle.feature.gamemode"), t.Went.Single());
    }

    [Theory]
    [InlineData("mantle-auto", "auto")]
    [InlineData("mantle-saver", "liftSaver")]
    [InlineData("mantle-boost", "boost")]
    public void Each_option_sends_its_own_key(string row, string key)
    {
        string Opts(string v) => """{"ok":true,"features":[{"name":"gamemode","ok":true,"enabled":true,"options":[{"key":"auto","value":V},{"key":"liftSaver","value":V},{"key":"boost","value":V}]}]}""".Replace("V}", v + "}");
        var road = Mode("""{"ok":true,"enabled":true}""", Opts("false")).Answer("settings.option", """{"ok":true,"option":{"value":true}}""");
        using var t = Open(GameModePage.Page, road);
        road.Answer("settings.mantle", Opts("true"));
        t.Page.Change(Gm + row, true);
        Assert.Equal("settings.option {\"feature\":\"gamemode\",\"key\":\"" + key + "\",\"value\":true}", road.Last("settings.option"));
        Assert.True(t[Gm + row].Value.On); Assert.Null(t[Gm + row].Reason);
    }

    [Fact]
    public void A_missing_or_broken_game_mode_says_so()
    {
        using var none = Open(GameModePage.Page, Mode("""{"ok":false,"reason":"it is still starting"}""", """{"ok":true,"features":[]}"""));
        Assert.Equal("—", none[Gm + "mantle-status"].Value.Text); Assert.StartsWith("Mantle game mode could not be read: it is still starting", none[Gm + "mantle-status"].Reason);
        foreach (var id in new[] { "mantle", "mantle-auto", "mantle-saver", "mantle-boost" }) { Assert.True(none[Gm + id].Disabled); Assert.StartsWith("Mantle did not list its game mode feature", none[Gm + id].Reason); }
        using var broken = Open(GameModePage.Page, Mode("""{"ok":true}""", Mantle(false, ",\"reason\":\"a file is missing\"").Replace("\"gamemode\",\"ok\":true", "\"gamemode\",\"ok\":false")));
        Assert.True(broken[Gm + "mantle"].Disabled); Assert.StartsWith("Mantle game mode did not load: a file is missing", broken[Gm + "mantle"].Reason);
    }
}
