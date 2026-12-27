using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

public class HomePageTests
{
    const string Qs = """{"ok":true,"volume":{"ok":true,"level":41,"muted":false},"bluetooth":{"ok":true,"present":true,"on":true},"brightness":{"ok":true,"present":true,"level":63.6},"nightlight":{"ok":true,"on":false}}""";
    static FakeRoad Well() => new FakeRoad()
        .Answer("qs.get", Qs)
        .Answer("qs.audio.devices", """{"ok":true,"devices":[{"name":"Desk speakers","isDefault":false},{"name":"Headphones","isDefault":true}]}""")
        .Answer("net.get", """{"ok":true,"kind":"wifi","internet":true,"wifi":{"connected":true,"ssid":"Home-5G","band":"5 GHz"}}""")
        .Answer("battery.get", """{"ok":true,"present":true,"percent":72,"ac":false,"secondsLeft":11040}""")
        .Answer("powermode.get", """{"ok":true,"mode":"balanced"}""")
        .Answer("settings.mantle", """{"ok":true,"features":[{"name":"a","label":"Clipboard","enabled":true,"ok":true},{"name":"b","label":"Notes","enabled":false}]}""");
    static PageTest Open(FakeRoad road) => PageTest.Open("home", HomePage.Page, road);
    static HomeTile[] Tiles(PageTest t) => ((HomeTilesData)t["home.tiles"].Data!).Tiles.ToArray();
    static string Said(HomeTile t) => $"{t.Title}: {t.Value} / {t.Text?.Replace('\u00a0', ' ')}{(t.Warn ? " (!)" : "")}";

    [Fact]
    public void Six_readings_at_a_glance()
    {
        using var t = Open(Well());
        Assert.Equal(
        [
            "Sound: 41% / Headphones",
            "Network: Home-5G / Connected to Home-5G · 5 GHz",
            "Bluetooth: On / Paired devices can connect",
            "Power & battery: 72% / Power mode: Balanced · on battery · 3 hr 4 min left",
            "Display: Brightness 64% / Night light off",
            "Mantle: 1 of 2 features on / All healthy",
        ], Tiles(t).Select(Said));
        Assert.Equal(["sound", "network", "bluetooth", "power", "display", "mantle"], Tiles(t).Select(x => x.Go.Section));
        Assert.False(t.Has("home.needs"));
        Assert.Single(t.Page.View.Cards);
    }

    [Fact]
    public void Each_tile_waits_for_its_own_answer()
    {
        var road = Well(); var net = road.Hold("net.get");
        using var t = Open(road);
        Assert.Equal("Network: … / Reading the network", Said(Tiles(t)[1]));
        Assert.Equal("Sound: 41% / Headphones", Said(Tiles(t)[0]));
        net.Reply("""{"ok":true,"kind":"ethernet","internet":true}""");
        Assert.Equal("Network: Ethernet / Ethernet", Said(Tiles(t)[1]));
    }

    [Fact]
    public void What_failed_says_why_and_is_named_above()
    {
        var road = Well().Answer("qs.get", """{"ok":false,"reason":"it is off"}""").Answer("powermode.get", """{"ok":false,"reason":"the mode is not known"}""");
        using var t = Open(road);
        var tiles = Tiles(t);
        Assert.Equal("Sound: Unavailable / Quick settings could not be read: it is off (!)", Said(tiles[0]));
        Assert.StartsWith("Power & battery: 72% / Power mode: the mode is not known", Said(tiles[3]));
        Assert.Equal("Needs a look: Sound, Bluetooth, Power & battery, Display", t["home.needs"].Label);
        road.Answer("qs.get", Qs); road.Push("qs"); t.AdvanceMs(1000);
        Assert.Equal("Needs a look: Power & battery", t["home.needs"].Label);
    }

    [Fact]
    public void A_pc_without_battery_radio_or_brightness()
    {
        using var t = Open(Well().Answer("battery.get", """{"ok":true,"present":false,"ac":true}""")
            .Answer("qs.get", """{"ok":true,"volume":{"ok":true,"level":10,"muted":true},"bluetooth":{"ok":true,"present":false},"brightness":{"ok":true,"present":false},"nightlight":{"ok":true,"on":true}}"""));
        var tiles = Tiles(t);
        Assert.Equal("Sound: Muted / Headphones", Said(tiles[0]));
        Assert.Equal("Bluetooth: No radio / This PC has no Bluetooth radio", Said(tiles[2]));
        Assert.Equal("Power & battery: Mains power / Power mode: Balanced", Said(tiles[3]));
        Assert.Equal("Display: No brightness control / This display does not expose its brightness (!)", Said(tiles[4]));
    }

    [Fact]
    public void Features_with_one_cause_stand_under_it_and_each_opens_its_own_row()
    {
        using var t = Open(Well().Answer("settings.mantle", """
            {"ok":true,"problems":["the settings file could not be saved"],"features":[
              {"name":"v","label":"Clipboard","enabled":true,"ok":true,"chords":["Win+V"],"keys":false,"keysReason":"Win+V: Windows' own"},
              {"name":"s","label":"Search (Win+S)","enabled":true,"ok":true,"chords":["Win+S"],"keys":false,"keysReason":"Win+S: Windows' own"},
              {"name":"b","label":"Notes","enabled":true,"ok":false,"reason":"the file is locked"},
              {"name":"r","label":"Recorder","enabled":true,"ok":true,"resting":"a game runs"}]}
            """));
        var card = t.Page.View.Cards[1];
        Assert.Equal("Mantle needs a look", card.Title);
        Assert.Equal(["home.own-0", "home.why-v", "home.attn-v", "home.attn-s", "home.attn-b", "home.attn-r"], card.Rows.Select(r => r.Id));
        Assert.Equal("The settings file could not be saved", Say.Cap(t["home.own-0"].Reason!));
        Assert.Equal("Their keys are Windows' own", t["home.why-v"].Label);
        Assert.Equal(("Win+V", null), (t["home.attn-v"].Help, t["home.attn-s"].Help));   // Search's label names its keys
        Assert.Equal("The file is locked", t["home.attn-b"].Reason);
        Assert.Equal("Resting while a game runs", t["home.attn-r"].Help);
        t.Page.Press("home.attn-b");
        Assert.Equal([new Place("mantle", null, "mantle.feature.b")], t.Went);
        Assert.Equal("Mantle: 4 of 4 features on / 3 features need a look (!)", Said(Tiles(t)[5]));
    }

    [Fact]
    public void Only_resting_is_no_fault()
    {
        using var t = Open(Well().Answer("settings.mantle", """{"ok":true,"features":[{"name":"r","label":"Recorder","enabled":true,"ok":true,"resting":"a game runs"}]}"""));
        Assert.Equal("Mantle is resting", t.Page.View.Cards[1].Title);
        Assert.Equal("Mantle: 1 of 1 features on / Resting: Recorder", Said(Tiles(t)[5]));
        Assert.False(t.Has("home.needs"));
    }

    [Fact]
    public void Quick_settings_are_watched_only_while_home_is_open()
    {
        var road = Well();
        using (var t = Open(road)) { Assert.Equal(1, road.QsHeld); t.Page.Hide(); Assert.Equal(0, road.QsHeld); t.Page.Show(); Assert.Equal(1, road.QsHeld); }
        Assert.Equal((0, 0), (road.QsHeld, road.Subscriptions));
    }
}
