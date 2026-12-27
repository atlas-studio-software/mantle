using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM-064: Home reads the sound devices again every 10 s; everything else arrives by push.
public class HomeLiveTests
{
    static FakeRoad Pc() => new FakeRoad()
        .Answer("qs.get", """{"ok":true,"volume":{"ok":true,"level":41,"muted":false},"bluetooth":{"ok":true,"present":true,"on":true},"brightness":{"ok":true,"present":true,"level":60},"nightlight":{"ok":true,"on":false}}""")
        .Answer("qs.audio.devices", """{"ok":true,"devices":[{"name":"Desk speakers","isDefault":true}]}""")
        .Answer("net.get", """{"ok":true,"kind":"wifi","internet":true,"wifi":{"connected":true,"ssid":"Net-A"}}""")
        .Answer("battery.get", """{"ok":true,"present":true,"percent":72,"ac":true}""")
        .Answer("powermode.get", """{"ok":true,"mode":"balanced"}""")
        .Answer("settings.mantle", """{"ok":true,"features":[{"name":"a","label":"Clipboard","enabled":true,"ok":true}]}""");
    static PageTest Open(FakeRoad road) => PageTest.Open("home", HomePage.Page, road);
    static string Said(PageTest t) => string.Join("\n", ((HomeTilesData)t["home.tiles"].Data!).Tiles.Select(x => $"{x.Title}: {x.Value} / {x.Text}"));

    [Fact]
    public void Only_the_sound_devices_are_polled_every_ten_seconds()
    {
        var road = Pc();
        using var t = Open(road);
        var names = new[] { "qs.get", "net.get", "battery.get", "powermode.get", "settings.mantle" };
        var before = names.Select(road.Count).ToArray();
        Assert.Equal(1, road.Count("qs.audio.devices"));
        road.Answer("qs.audio.devices", """{"ok":true,"devices":[{"name":"Headphones","isDefault":true}]}""");
        t.AdvanceMs(9000);
        Assert.Contains("Desk speakers", Said(t));
        t.AdvanceMs(1500);
        Assert.Contains("Headphones", Said(t));
        t.AdvanceMs(10000);
        Assert.Equal(3, road.Count("qs.audio.devices"));
        Assert.Equal(before, names.Select(road.Count));
    }

    [Theory]
    [InlineData("qs", "qs.get", """{"ok":true,"volume":{"ok":true,"level":7,"muted":false},"bluetooth":{"ok":true,"present":true,"on":true},"brightness":{"ok":true,"present":true,"level":60},"nightlight":{"ok":true,"on":false}}""", "Sound: 7%")]
    [InlineData("net", "net.get", """{"ok":true,"kind":"wifi","internet":true,"wifi":{"connected":true,"ssid":"Net-B"}}""", "Net-B")]
    [InlineData("battery", "battery.get", """{"ok":true,"present":true,"percent":15,"ac":false}""", "15%")]
    [InlineData("powermode.state", "powermode.get", """{"ok":true,"mode":"performance"}""", "erformance")]
    [InlineData("settings.changed", "settings.mantle", """{"ok":true,"features":[{"name":"a","label":"Clipboard","enabled":false}]}""", "0 of 1")]
    public void A_push_changes_its_tile(string push, string read, string answer, string said)
    {
        var road = Pc();
        using var t = Open(road);
        Assert.DoesNotContain(said, Said(t));
        road.Answer(read, answer); road.Push(push); t.AdvanceMs(1000);
        Assert.Contains(said, Said(t));
    }

    [Fact]
    public void A_hidden_page_reads_nothing()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Hide(); var n = road.Calls.Count;
        t.AdvanceMs(60000);
        Assert.Equal((n, 0), (road.Calls.Count, road.Subscriptions));
    }
}
