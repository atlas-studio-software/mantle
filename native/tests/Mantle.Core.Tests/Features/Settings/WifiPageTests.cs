using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Network &amp; internet > Wi-Fi. Every network, address and password is made up.
public class WifiPageTests
{
    const string Pass = "made-up-pass-77";
    static readonly string Locked = "n" + NetworkParts.Key("4c6f636b6564"), Saved = "n" + NetworkParts.Key("5361766564"), Work = "n" + NetworkParts.Key("576f726b"), On = "n" + NetworkParts.Key("4f6e");

    static FakeRoad Pc(bool on = true) => new FakeRoad()
        .Answer("qs.get", $$"""{"ok":true,"wifi":{"ok":true,"present":true,"on":{{(on ? "true" : "false")}},"connected":true,"ssid":"On"} }""")
        .Answer("qs.wifi.list", $$"""
            {"ok":true,"on":{{(on ? "true" : "false")}},"networks":[
             {"ssid":"On","hex":"4f6e","action":"connect","security":"WPA2","signal":90,"known":true,"connected":true,"secure":true},
             {"ssid":"Saved","hex":"5361766564","action":"connect","security":"WPA2","signal":70,"known":true,"secure":true},
             {"ssid":"Locked","hex":"4c6f636b6564","action":"password","security":"WPA3","signal":50,"secure":true},
             {"ssid":"Work","hex":"576f726b","action":"none","why":"It signs in with a company account","security":"Enterprise","secure":true}]}
            """)
        .Answer("netwifi.props", """
            {"ok":true,"connected":true,"ssid":"On","protocol":"Wi-Fi 6","security":"WPA2-Personal","cipher":"AES","band":"5 GHz","channel":36,"rxMbps":866,"txMbps":780,"signal":90,
             "addressing":{"ipv4":["192.0.2.10"],"dhcp":true}}
            """)
        .Answer("netwifi.known", Known(true, null)).Answer("wlan", """{"ok":true}""");
    static string Known(bool canEdit, string? auto) => $$"""
        {"ok":true,"present":true,"iface":"{0}","profiles":[
         {"profile":"Beta","ssid":"Beta","security":"WPA2","autoConnect":{{auto ?? "true"}},"hidden":false,"allUsers":true,"keySaved":true,"canEdit":{{(canEdit ? "true" : "false")}},"editWhy":"Your organisation set this one","randomMac":"off"},
         {"profile":"On","ssid":"On","security":"WPA2","autoConnect":true,"connected":true,"allUsers":false,"canEdit":true}]}
        """;
    static PageTest Open(FakeRoad road) => PageTest.Open("internet", WifiPage.Page, road);

    /// Nothing a view, a log or the page's own memory shows may have the password in it.
    static void Clean(PageTest t)
    {
        foreach (var r in t.Page.View.Cards.SelectMany(c => c.Rows))
        {
            Assert.DoesNotContain(Pass, string.Join("|", r.Label, r.Value, r.Help, r.Info, r.Reason));
            Assert.All(r.Items, i => Assert.DoesNotContain(Pass, string.Join("|", i.Item.Label, i.Item.Value, i.Item.Help, i.Reason)));
        }
        Assert.DoesNotContain(Pass, string.Join("|", t.Logged));
    }

    [Fact]
    public void The_page_shows_the_radio_the_connection_and_every_network()
    {
        using var t = Open(Pc());
        Assert.Equal((true, "Connected to On"), (t["network.wifi"].Value.On, t["network.wifi"].Help));
        string At(string id) => t["network.wifi.props" + id].Value.ToString();
        Assert.Equal(("Connected", "On", "Wi-Fi 6", "WPA2-Personal · AES", "5 GHz", "36"), (At(""), At(".ssid"), At(".protocol"), At(".security"), At(".band"), At(".channel")));
        Assert.Equal(("866 / 780 Mbps", "90%", "192.0.2.10"), (At(".speed"), At(".signal"), At(".ipv4")));
        var items = t["network.networks"].Items;
        Assert.Equal(["Connected · WPA2 · Signal 90%", "Saved · WPA2 · Signal 70%", "WPA3 · Signal 50%", "Enterprise"], items.Select(i => i.Item.Help));
        Assert.Equal([On, Saved, Locked, Work], items.Select(i => i.Item.Key));
        var work = items[3].Actions.Single();
        Assert.Equal((true, "It signs in with a company account"), (work.Disabled, work.Reason));
        Assert.Equal(["On", "Beta"], t["network.wifi.known"].Items.Select(i => i.Item.Label));
        Assert.Equal("Connected · WPA2 · Connects automatically · Only you", t["network.wifi.known"].Items[0].Item.Help);
        int n = t.Road.Count("qs.wifi.list"), k = t.Road.Count("netwifi.known");
        t.AdvanceMs(5000);
        Assert.Equal((n + 1, k), (t.Road.Count("qs.wifi.list"), t.Road.Count("netwifi.known")));
    }

    [Fact]
    public void Off_missing_and_unreadable_each_say_so()
    {
        using var off = Open(Pc(false));
        Assert.Equal("Wi-Fi is off, so no networks are listed. Turn it on above.", off["network.networks"].Reason);
        Assert.True(off["network.wifi.scan"].Disabled);
        using var none = Open(Pc().Answer("qs.get", """{"ok":true,"wifi":{"present":false}}""").Answer("netwifi.known", """{"ok":true,"present":false,"reason":"This PC has no Wi-Fi adapter"}""")
            .Answer("netwifi.props", """{"ok":true,"connected":false,"reason":"This PC has no Wi-Fi adapter"}"""));
        Assert.Equal(("This PC has no Wi-Fi adapter", true), (none["network.wifi"].Reason, none["network.wifi"].Disabled));
        Assert.Equal(("Not connected", "This PC has no Wi-Fi adapter"), (none["network.wifi.props"].Value.ToString(), none["network.wifi.known"].Reason));
        Assert.False(none.Has("network.wifi.props.ssid"));
        using var bad = Open(Pc().Answer("netwifi.known", """{"ok":false,"error":"the Wi-Fi service is not running"}"""));
        Assert.StartsWith("The saved networks could not be read", bad["network.wifi.known"].Reason);
    }

    [Fact]
    public void The_radio_is_switched_and_springs_back_when_refused()
    {
        var road = Pc().Answer("qs.set", """{"ok":true,"state":{"on":false}}""");
        using var t = Open(road);
        road.Hold("qs.get");
        t.Page.Change("network.wifi", false);
        Assert.Equal("""qs.set {"part":"wifi","value":false}""", road.Last("qs.set"));
        Assert.False(t["network.wifi"].Value.On);
        using var no = Open(Pc().Answer("qs.set", """{"ok":false,"reason":"the switch is off on the case"}"""));
        no.Page.Change("network.wifi", false);
        Assert.True(no["network.wifi"].Value.On);
        Assert.Contains("the switch is off on the case", no["network.wifi"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_saved_network_joins_by_one_press_and_the_connected_one_leaves()
    {
        using var t = Open(Pc().Answer("qs.wifi.scan", """{"ok":true,"on":true,"networks":[]}"""));
        t.Page.Press("network.networks", "connect", Saved);
        Assert.Equal("""wlan {"op":"connect","auto":true,"hex":"5361766564"}""", t.Road.Last("wlan"));
        t.Page.Press("network.networks", "disconnect", On);
        Assert.Equal("""wlan {"op":"disconnect"}""", t.Road.Last("wlan"));
        t.Page.Press("network.wifi.scan");
        Assert.Equal(1, t.Road.Count("qs.wifi.scan"));
    }

    [Theory]
    [InlineData("""{"ok":true}""")]
    [InlineData("""{"ok":false,"error":"the password is wrong"}""")]
    [InlineData("""{"ok":false,"error":"could not join with made-up-pass-77"}""")]
    public void A_password_is_sent_once_and_is_nowhere_afterwards(string answer)
    {
        using var t = Open(Pc().Answer("wlan", answer));
        t.Page.Press("network.networks", "connect", Locked);
        Assert.Equal(0, t.Road.Count("wlan"));
        Assert.Equal("Join Locked", t["network.wifi.join"].Label);
        t.Page.Change("network.wifi.join.password", Pass);
        Clean(t);
        Assert.Contains("Press Connect", t["network.wifi.join.password"].Info);
        t.Page.Change("network.wifi.join.auto", false);
        t.Page.Press("network.wifi.join.go");
        Assert.Equal("""wlan {"op":"connect","auto":false,"hex":"4c6f636b6564","password":"made-up-pass-77"}""", t.Road.Last("wlan"));
        Clean(t);
        if (t.Has("network.wifi.join.go"))
        {
            t.Page.Press("network.wifi.join.go");   // it was forgotten: a second press has none to send
            Assert.DoesNotContain(Pass, t.Road.Last("wlan"));
        }
    }

    [Fact]
    public void Closing_the_join_box_forgets_what_was_typed()
    {
        using var t = Open(Pc());
        t.Page.Press("network.networks", "connect", Locked);
        t.Page.Change("network.wifi.join.password", Pass);
        t.Page.Press("network.networks", "connect", Locked);
        Assert.False(t.Has("network.wifi.join.password"));
        t.Page.Press("network.networks", "connect", Locked);
        Assert.Null(t["network.wifi.join.password"].Info);
        t.Page.Press("network.wifi.join.go");
        Assert.DoesNotContain("password", t.Road.Last("wlan"));
    }

    [Fact]
    public void A_short_password_is_refused_before_anything_is_sent()
    {
        using var t = Open(Pc());
        t.Page.Press("network.networks", "connect", Locked);
        t.Page.Change("network.wifi.join.password", "short");
        t.Page.Press("network.wifi.join.go");
        Assert.Equal(0, t.Road.Count("wlan"));
        Assert.Contains("a Wi-Fi password is 8 to 63 characters (or 64 hex digits)", t["network.wifi.join.go"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_hidden_network_is_joined_with_its_name_security_and_password()
    {
        using var t = Open(Pc());
        t.Page.Change("network.wifi.hidden.name", "Example hidden");
        t.Page.Press("network.wifi.hidden");
        Assert.Contains("type the hidden network's password", t["network.wifi.hidden"].Reason, StringComparison.OrdinalIgnoreCase);
        t.Page.Change("network.wifi.hidden.security", "wpa3");
        t.Page.Change("network.wifi.hidden.password", Pass);
        Clean(t);
        t.Page.Press("network.wifi.hidden");
        Assert.Equal("""wlan {"op":"connect","auto":true,"ssid":"Example hidden","hidden":true,"security":"wpa3","password":"made-up-pass-77"}""", t.Road.Last("wlan"));
        Clean(t);
        t.Page.Change("network.wifi.hidden.security", "open");
        t.Page.Press("network.wifi.hidden");
        Assert.Equal("""wlan {"op":"connect","auto":true,"ssid":"Example hidden","hidden":true,"security":"open"}""", t.Road.Last("wlan"));
    }

    [Theory]
    [InlineData(null, null, false, null, null, "which network? (its name)")]
    [InlineData(null, "zz", false, null, null, "which network? (its name)")]
    [InlineData("ééééééééééééééééé", null, false, null, null, "a network name is at most 32 bytes")]
    [InlineData(null, "4142", true, "wpa2", Pass, "a hidden network needs its exact name")]
    [InlineData("A", null, true, "wep", Pass, "choose the hidden network's security (open, WPA2 or WPA3)")]
    [InlineData("A", null, true, "wpa2", null, "type the hidden network's password")]
    [InlineData("A", null, true, "open", Pass, "an open network takes no password")]
    [InlineData("A", null, false, null, "1234567", "a Wi-Fi password is 8 to 63 characters (or 64 hex digits)")]
    [InlineData("A", "41", false, null, Pass, null)]
    public void The_checks_are_Electrons_in_its_words(string? ssid, string? hex, bool hidden, string? security, string? password, string? why)
        => Assert.Equal(why, WifiJoin.Refusal(new(ssid, hex) { Hidden = hidden, Security = security }, password));

    [Fact]
    public void A_test_run_never_reaches_wlan_or_the_radio()
    {
        var road = Pc();
        road.Test = true;
        using var t = Open(road);
        t.Page.Press("network.networks", "connect", Saved);
        t.Page.Press("network.networks", "disconnect", On);
        t.Page.Change("network.wifi", false);
        t.Page.Press("network.networks", "connect", Locked);
        t.Page.Change("network.wifi.join.password", Pass);
        t.Page.Press("network.wifi.join.go");
        var go = t["network.wifi.join.go"];
        Assert.Equal("Test run, nothing changed: Mantle would join this network and connect to it automatically from now on", go.Info ?? go.Reason);
        Assert.Equal((0, 0), (road.Count("wlan"), road.Count("qs.set")));
        Clean(t);
    }

    [Theory]
    [InlineData("auto", "autoConnect", false, "false")]
    [InlineData("hidden", "hidden", true, "true")]
    [InlineData("random", "randomMac", "daily", "\"daily\"")]
    [InlineData("metered", "metered", "on", "true")]
    public void A_saved_networks_settings_are_written_one_at_a_time(string row, string key, object value, string sent)
    {
        var road = Pc().Answer("netwifi.set", $$"""{"ok":true,"now":{"{{key}}":{{sent}} } }""");
        using var t = Open(road);
        t.Page.Press("network.wifi.known", "edit", NetworkParts.Key("Beta"));
        Assert.Equal("A password is saved for it", t["network.wifi.known.security"].Info);
        t.Page.Change("network.wifi.known." + row, new Val(value));
        Assert.Equal($$$"""netwifi.set {"profile":"Beta","iface":"{0}","{{{key}}}":{{{sent}}}}""", road.Last("netwifi.set"));
    }

    [Fact]
    public void Forgetting_a_network_needs_a_second_press_and_a_locked_one_cannot()
    {
        var road = Pc().Answer("netwifi.forget", """{"ok":true}""");
        using var t = Open(road);
        t.Page.Press("network.wifi.known", "edit", NetworkParts.Key("Beta"));
        t.Page.Press("network.wifi.known.forget");
        Assert.Equal(0, road.Count("netwifi.forget"));
        Assert.Contains("Forget Beta? Press again to confirm.", string.Join("|", t["network.wifi.known.forget"].Reason, t["network.wifi.known.forget"].Info));
        t.Page.Press("network.wifi.known.forget");
        Assert.Equal("""netwifi.forget {"profile":"Beta","iface":"{0}"}""", road.Last("netwifi.forget"));
        using var locked = Open(Pc().Answer("netwifi.known", Known(false, null)));
        locked.Page.Press("network.wifi.known", "edit", NetworkParts.Key("Beta"));
        Assert.All(new[] { "auto", "hidden", "random", "metered", "forget" }, id => Assert.Equal((true, "Your organisation set this one"), (locked["network.wifi.known." + id].Disabled, locked["network.wifi.known." + id].Reason)));
    }
}
