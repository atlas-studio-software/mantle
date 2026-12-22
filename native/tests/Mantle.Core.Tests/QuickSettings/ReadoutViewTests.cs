using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.QuickSettings;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>What the status island's speaker, network and battery buttons say and draw (bar.js volumeGlyph, net.js, battery.js).</summary>
public class ReadoutViewTests
{
    static JsonObject O(string json) => (JsonObject)JsonNode.Parse(json)!;
    static NetShow Net(string json) => NetView.Describe(O(json));
    static BatteryShow Bat(string json) => BatteryView.Describe(O(json));

    [Theory]
    [InlineData(null, false, 0)]
    [InlineData(0.0, false, 0)]
    [InlineData(0.5, false, 0)]
    [InlineData(1.0, false, 1)]
    [InlineData(33.0, false, 1)]
    [InlineData(34.0, false, 2)]
    [InlineData(66.0, false, 2)]
    [InlineData(67.0, false, 3)]
    [InlineData(100.0, true, 0)]
    public void The_speaker_has_a_wave_per_third_and_a_cross_when_muted(double? level, bool muted, int waves)
    {
        var g = VolumeView.Glyph(level, muted);
        Assert.Equal(waves, VolumeView.Waves(level, muted));
        Assert.Equal(1 + waves + (muted ? 1 : 0), g.Count);
        Assert.True(g[0].Fill);
        Assert.Equal(muted, g.Any(p => p.Stroke == 1.3));
    }

    [Fact]
    public void The_speakers_tooltip_says_the_level_muted_or_why_there_is_none()
    {
        Assert.Equal("Volume 63%\nClick: quick settings", VolumeView.Tip(62.5, false, null));
        Assert.Equal("Muted\nClick: quick settings", VolumeView.Tip(40, true, null));
        Assert.Equal("Volume unavailable — the sidecar is down\nClick: quick settings", VolumeView.Tip(null, false, "the sidecar is down"));
        Assert.Equal("Volume unavailable — no reason given", VolumeView.Words(null, false, " "));
    }

    [Fact]
    public void A_wheel_notch_is_two_percent_and_stays_in_range()
    {
        Assert.Equal(42, VolumeView.Wheel(40.2, true));
        Assert.Equal(38, VolumeView.Wheel(40, false));
        Assert.Equal(100, VolumeView.Wheel(99, true));
        Assert.Equal(0, VolumeView.Wheel(1, false));
    }

    [Fact]
    public void The_network_is_said_in_windows_words()
    {
        var up = Net("{\"ok\":true,\"state\":\"connected\",\"kind\":\"wifi\",\"internet\":true,\"wifi\":{\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Home\",\"signal\":71.6}}");
        Assert.Equal(("Home", "Internet access", 72, 3), (up.Title, up.Detail, up.Signal, up.Bars));
        Assert.Equal("Home\nInternet access · signal 72%\nClick: quick settings", up.Tip);
        Assert.Equal("Home, Internet access", up.Label);

        Assert.Equal("Home\nNo internet access\nClick: quick settings", Net("{\"ok\":true,\"state\":\"no-internet\",\"kind\":\"wifi\",\"wifi\":{\"ssid\":\"Home\"}}").Tip);
        Assert.Equal("Not connected, Wi-Fi is turned off", Net("{\"ok\":true,\"state\":\"wifi-off\",\"kind\":\"none\",\"wifi\":{\"present\":true,\"on\":false}}").Label);
        Assert.Equal("Not connected, Wi-Fi is on but not connected to a network", Net("{\"ok\":true,\"state\":\"disconnected\",\"kind\":\"none\",\"wifi\":{\"present\":true,\"on\":true}}").Label);
        Assert.Equal("Not connected, No connections are available", Net("{\"ok\":true,\"state\":\"disconnected\",\"kind\":\"none\",\"wifi\":{\"present\":false,\"on\":true}}").Label);
        Assert.Equal("Network, Not read yet", NetView.Describe(null).Label);
        Assert.Equal("Network state unknown, the sidecar is down", Net("{\"ok\":false,\"reason\":\"the sidecar is down\"}").Label);
        Assert.Equal("Network state unknown, " + NetView.NoReason, Net("{\"ok\":false}").Label);
        Assert.Contains("(\"new\")", Net("{\"ok\":true,\"state\":\"new\"}").Detail);
    }

    [Fact]
    public void The_network_is_named_by_its_ssid_or_adapter_and_unknown_internet_says_why()
    {
        const string up = "{\"ok\":true,\"state\":\"connected\",\"internet\":true,";
        Assert.Equal("Wi-Fi", Net(up + "\"kind\":\"wifi\",\"wifi\":{\"connected\":true}}").Title);
        Assert.Equal("Ethernet 2", Net(up + "\"kind\":\"ethernet\",\"adapter\":\"Ethernet 2\"}").Title);
        Assert.Equal("Ethernet", Net(up + "\"kind\":\"ethernet\"}").Title);
        Assert.Equal("Work VPN", Net(up + "\"kind\":\"other\",\"adapter\":\"Work VPN\"}").Title);
        Assert.Equal("Network", Net(up + "\"kind\":\"other\"}").Title);
        Assert.Equal("Internet access unknown: Windows did not answer",
            Net("{\"ok\":true,\"state\":\"connected\",\"kind\":\"ethernet\",\"internet\":null,\"reason\":\"Windows did not answer\"}").Detail);
        Assert.DoesNotContain("signal", Net(up + "\"kind\":\"ethernet\",\"wifi\":{\"connected\":true,\"signal\":80}}").Tip);
    }

    [Fact]
    public void The_network_glyph_follows_kind_signal_and_state()
    {
        static NetShow Wifi(int signal) => Net("{\"ok\":true,\"state\":\"connected\",\"kind\":\"wifi\",\"internet\":true,\"wifi\":{\"connected\":true,\"signal\":" + signal + "}}");
        static int Lit(NetShow n) => NetView.Glyph(n).Count(p => !p.Fill && p.Opacity == 1);
        Assert.Equal(new[] { 1, 1, 2, 3 }, new[] { 0, 34, 35, 90 }.Select(s => Lit(Wifi(s))));
        var eth = NetView.Glyph(Net("{\"ok\":true,\"state\":\"connected\",\"kind\":\"ethernet\",\"internet\":true}"));
        Assert.Equal(2, eth.Count);
        Assert.All(eth, p => Assert.False(p.Fill));
        var none = NetView.Glyph(Net("{\"ok\":true,\"state\":\"no-internet\",\"kind\":\"ethernet\"}"));
        Assert.Equal(NetView.DimOpacity, none[0].Opacity);
        Assert.True(none.Last().Fill);           // the "!" disc, its mark cut out of one path
        Assert.Equal(1, none.Last().Opacity);
        Assert.StartsWith("M2.2 2.2", NetView.Glyph(Net("{\"ok\":true,\"state\":\"wifi-off\"}")).Last().Path);
        Assert.StartsWith("M2.2 2.2", NetView.Glyph(Net("{\"ok\":true,\"state\":\"disconnected\"}")).Last().Path);
        var bad = Net("{\"ok\":false,\"reason\":\"x\"}");
        Assert.True(bad.Dead);
        Assert.All(NetView.Glyph(bad), p => Assert.Equal(NetView.DimOpacity, p.Opacity));
    }

    [Fact]
    public void The_battery_is_said_in_windows_words_and_a_desktop_has_no_button()
    {
        Assert.Equal(("loading", "reading…"), (BatteryView.Describe(null).State, BatteryView.Describe(null).Words));
        var ch = Bat("{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":true,\"charging\":true}");
        Assert.Equal(("charging", "72% available (plugged in, charging)", true, false), (ch.State, ch.Words, ch.Bolt, ch.Plug));
        var pl = Bat("{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":true,\"charging\":false}");
        Assert.Equal(("plugged", "72% available (plugged in, not charging)", false, true), (pl.State, pl.Words, pl.Bolt, pl.Plug));
        var full = Bat("{\"ok\":true,\"present\":true,\"percent\":100,\"ac\":true,\"charging\":false}");
        Assert.Equal(("full", "fully charged (100%)", true), (full.State, full.Words, full.Plug));
        Assert.Equal("3 hr 12 min (72%) remaining", Bat("{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":false,\"secondsLeft\":11520}").Words);
        var on = Bat("{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":false}");
        Assert.Equal(("battery", "72%", "72% remaining", false, false), (on.State, on.Short, on.Words, on.Bolt, on.Plug));
        Assert.Contains("estimating time left", on.Footer);
        var none = Bat("{\"ok\":true,\"present\":false}");
        Assert.Equal((false, "no battery is detected"), (none.Show, none.Words));
        Assert.False(Bat("{\"ok\":false,\"present\":false,\"reason\":\"x\"}").Show);
    }

    [Fact]
    public void An_unread_battery_stays_as_a_dash_with_its_reason()
    {
        var b = Bat("{\"ok\":false,\"reason\":\"Windows is busy\"}");
        Assert.True(b.Show && b.Dead);
        Assert.Equal("—", b.Short);
        Assert.Equal("Battery status: unknown\nWindows is busy\nClick: quick settings", b.Tip);
        Assert.Equal(2, BatteryView.Glyph(b, true, "warn").Count);   // the case and its tip, no made-up level
        var u = Bat("{\"ok\":true,\"present\":true,\"percent\":255,\"ac\":false}");
        Assert.Equal(("unknown", "—"), (u.State, u.Short));
        Assert.Null(u.Level);
        Assert.Contains(QsBattery.PlainFail, Bat("{\"ok\":false,\"reason\":\"GetSystemPowerStatus failed: ENOENT\"}").Tip);
    }

    [Fact]
    public void The_warning_uses_the_power_plans_levels_and_only_on_battery()
    {
        static BatteryShow At(int pct, string more = "\"ac\":false") => Bat("{\"ok\":true,\"present\":true,\"percent\":" + pct + "," + more + "}");
        Assert.Null(At(11).Warn);
        Assert.Equal("low", At(10).Warn);
        Assert.Equal("critical", At(5).Warn);
        Assert.Null(At(5, "\"ac\":true,\"charging\":true").Warn);
        Assert.Equal("low", At(20, "\"ac\":false,\"lowAt\":20,\"criticalAt\":7").Warn);
        Assert.Equal("critical", At(7, "\"ac\":false,\"lowAt\":20,\"criticalAt\":7").Warn);
        Assert.Contains("\nBattery low: plug in soon", At(10).Tip);
        Assert.Contains("low, plug in soon", At(10).Footer);
        Assert.Contains("\nBattery very low: plug in now", At(5).Tip);
        Assert.Contains("very low, plug in now", At(5).Footer);
        var low = BatteryView.Glyph(At(10), true, "warn");
        Assert.Equal(new[] { null, null, "warn" }, low.Select(p => p.Ink));            // the fill alone
        Assert.All(BatteryView.Glyph(At(5), true, "warn"), p => Assert.Equal("warn", p.Ink));   // the outline too
    }

    [Theory]
    [InlineData("\"secondsLeft\":-1", null)]
    [InlineData("\"secondsLeft\":4294967295", null)]
    [InlineData("\"minutesLeft\":71582788", null)]
    [InlineData("\"secondsLeft\":360000", null)]
    [InlineData("\"secondsLeft\":7200", "2 hr")]
    [InlineData("\"secondsLeft\":2700", "45 min")]
    [InlineData("\"secondsLeft\":20", "under 1 min")]
    public void Windows_unknown_times_are_no_estimate_and_a_fraction_rounds(string left, string? said)
    {
        var b = Bat("{\"ok\":true,\"present\":true,\"percent\":71.7,\"ac\":false," + left + "}");
        Assert.Equal("72%", b.Short);
        Assert.Equal(said == null ? "72% remaining" : said + " (72%) remaining", b.Words);
    }

    [Fact]
    public void The_battery_tooltip_adds_the_saver_and_the_reason_before_the_click_line()
        => Assert.Equal("Battery status: 72% available (plugged in, charging)\nEnergy saver on\nThe charger is slow\nClick: quick settings",
            Bat("{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":true,\"charging\":true,\"saver\":true,\"reason\":\"The charger is slow\"}").Tip);

    [Fact]
    public void The_battery_fill_is_as_wide_as_the_level_with_the_mark_cut_out()
    {
        static GlyphPart Fill(string more) => BatteryView.Glyph(Bat("{\"ok\":true,\"present\":true," + more + "}"), false, "warn")[2];
        Assert.Contains("h6.4 ", Fill("\"percent\":100,\"ac\":false").Path);     // 8.4 less its two 1 DIP corners
        Assert.Contains("h2.2 ", Fill("\"percent\":50,\"ac\":false").Path);
        Assert.DoesNotContain("L", Fill("\"percent\":50,\"ac\":false").Path);    // no mark, nothing cut
        Assert.Contains("L", Fill("\"percent\":100,\"ac\":true,\"charging\":true").Path);
        var bolt = BatteryView.Glyph(Bat("{\"ok\":true,\"present\":true,\"percent\":80,\"ac\":true,\"charging\":true}"), true, "warn");
        Assert.Equal(BatteryView.BoltPath, bolt.Last().Path);
        var plug = BatteryView.Glyph(Bat("{\"ok\":true,\"present\":true,\"percent\":80,\"ac\":true,\"charging\":false}"), true, "warn");
        Assert.Equal(BatteryView.PlugPath, plug.Last().Path);
    }

    [Fact]
    public void A_clip_keeps_only_what_is_inside_the_box()
    {
        var square = new List<(double X, double Y)> { (0, 0), (10, 0), (10, 10), (0, 10) };
        var cut = BarGlyph.Clip(square, 4, 2, 6, 20);
        Assert.Equal((4.0, 6.0, 2.0, 10.0), (cut.Min(p => p.X), cut.Max(p => p.X), cut.Min(p => p.Y), cut.Max(p => p.Y)));
        Assert.Empty(BarGlyph.Clip(square, 20, 20, 30, 30));
        Assert.Equal("", BarGlyph.Polygon(new List<(double X, double Y)>()));
    }
}
