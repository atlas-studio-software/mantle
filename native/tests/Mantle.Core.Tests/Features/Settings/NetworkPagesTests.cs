using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Network &amp; internet, every page but Wi-Fi (WifiPageTests). Every adapter, address and name is made up.
public class NetworkPagesTests
{
    const string EthId = "{00000000-0000-0000-0000-00000000000e}", WifiId = "{00000000-0000-0000-0000-00000000000f}";

    static string Adapter(string id, string name, string kind, string status, bool toggle = true, string dns = "[]", bool dhcp = true, double speed = 1e9) => $$"""
        {"adapter":"{{id}}","name":"{{name}}","description":"Example {{kind}} card","kind":"{{kind}}","status":"{{status}}","enabled":{{(status != "disabled" ? "true" : "false")}},
         "canToggle":{{(toggle ? "true" : "false")}},"toggleWhy":"Windows does not let this adapter be turned off","speedBps":{{speed}},
         "addressing":{"ipv4":["192.0.2.10"],"ipv6":[],"gateway":["192.0.2.1"],"dns4":["192.0.2.53"],"dns6":[],"dnsManual":{{(dns == "[]" ? "false" : "true")}},"manualDns":{{dns}},
          "dhcp":{{(dhcp ? "true" : "false")}},"mac":"02-00-5E-00-00-01","bytesIn":1536,"bytesOut":1048576},
         "driver":{"provider":"Example","version":"1.2.3","date":"2026-01-02"} }
        """;
    static string Adapters(params string[] a) => $$"""{"ok":true,"adapters":[{{string.Join(",", a)}}]}""";
    static FakeRoad Pc(params string[] a) => new FakeRoad().Answer("netadapt.list", Adapters(a.Length > 0 ? a
        : [Adapter(EthId, "Ethernet", "ethernet", "disconnected"), Adapter(WifiId, "Wi-Fi", "wifi", "connected", speed: 866.7e6)]));

    [Theory]
    [InlineData("Office")] [InlineData("A made-up network name of 32 b.")]
    public void A_name_becomes_the_same_hash_as_in_Electron(string name)
    {
        // the rule of internet.js keyOf, worked out here a second way
        uint x = 5381;
        foreach (var c in name) x = (uint)(((ulong)x * 33) & 0xffffffff) ^ c;
        var s = "";
        for (var n = x; n > 0; n /= 36) s = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(n % 36)] + s;
        Assert.Equal("k" + s, NetworkParts.Key(name));
        Assert.DoesNotContain(name, NetworkParts.Key(name));
    }

    [Theory]
    [InlineData(null, "—")] [InlineData(0d, "0 B")] [InlineData(1023d, "1023 B")] [InlineData(1536d, "1.5 KB")] [InlineData(157286400d, "150.0 MB")]
    public void Bytes_are_written_as_in_Electron(double? n, string text) => Assert.Equal(text, NetworkParts.Bytes(n));

    [Theory]
    [InlineData(null, null)] [InlineData(0d, null)] [InlineData(1e9, "1 Gbps")] [InlineData(2.5e9, "2.5 Gbps")] [InlineData(866.7e6, "867 Mbps")]
    public void A_link_speed_is_written_as_in_Electron(double? bps, string? text) => Assert.Equal(text, NetworkParts.Speed(bps));

    // ---- Status
    [Theory]
    [InlineData("""{"ok":true,"kind":"wifi","internet":true,"wifi":{"ssid":"Example net"}}""", "Wi-Fi · Example net · Internet", Tone.Ok, false)]
    [InlineData("""{"ok":true,"kind":"ethernet","internet":false}""", "Ethernet · No internet", Tone.Warn, true)]
    [InlineData("""{"ok":true,"kind":"none"}""", "Not connected", Tone.Warn, false)]
    [InlineData("""{"ok":true,"kind":"other","adapter":"Example VPN"}""", "Connected (Example VPN)", Tone.Ok, false)]
    public void Status_says_what_carries_the_connection(string net, string text, Tone tone, bool why)
    {
        using var t = PageTest.Open("internet", NetworkStatusPage.Page, Pc().Answer("net.get", net));
        var row = t["network.status"];
        Assert.Equal((text, tone, why), (row.Value.ToString(), row.Tone, row.Reason == "Connected, but Windows' own check found no internet through it"));
    }

    [Fact]
    public void Status_draws_the_connected_adapters_properties_and_every_adapters_traffic()
    {
        using var t = PageTest.Open("internet", NetworkStatusPage.Page, Pc().Answer("net.get", """{"ok":true,"kind":"wifi","internet":true}"""));
        string At(string id) => t["network.status.props" + id].Value.ToString();
        Assert.Equal("Wi-Fi (Example wifi card)", At(""));
        Assert.Equal(("867 Mbps", "192.0.2.10", "—", "192.0.2.1"), (At(".speed"), At(".ipv4"), At(".ipv6"), At(".gateway")));
        Assert.Equal(("192.0.2.53 (automatic, from DHCP)", "Automatic (DHCP)", "02-00-5E-00-00-01"), (At(".dns"), At(".assign"), At(".mac")));
        Assert.Equal(("Example wifi card · Example · version 1.2.3 · 2026-01-02", "1.0 MB sent · 1.5 KB received (since it was last turned on)"), (At(".driver"), At(".traffic")));
        Assert.Equal(["Ethernet · 1.5 KB received · 1.0 MB sent", "Wi-Fi · 1.5 KB received · 1.0 MB sent"], t["network.status.usage"].Items.Select(i => i.Item.Help));
        Assert.Equal("Read-only", t["network.status.apps"].Value.ToString());
        int n = t.Road.Count("netadapt.list");
        t.AdvanceMs(8000);
        Assert.Equal(n + 1, t.Road.Count("netadapt.list"));
    }

    [Fact]
    public void Status_without_a_connection_or_an_answer_says_so_once()
    {
        using var none = PageTest.Open("internet", NetworkStatusPage.Page, Pc(Adapter(EthId, "Ethernet", "ethernet", "disabled")).Answer("net.get", """{"ok":true,"kind":"none"}"""));
        Assert.Equal("No adapter is connected, so there are no connection properties", none["network.status.props"].Reason);
        Assert.False(none.Has("network.status.props.ipv4"));
        Assert.Equal("Ethernet · turned off", none["network.status.usage"].Items.Single().Item.Help);
        using var bad = PageTest.Open("internet", NetworkStatusPage.Page, new FakeRoad().Answer("netadapt.list", """{"ok":false,"error":"no answer"}""").Answer("net.get", """{"ok":false,"error":"no answer"}"""));
        Assert.StartsWith("The connection could not be read", bad["network.status"].Reason);
        Assert.StartsWith("The adapters could not be read", bad["network.status.usage"].Reason);
        Assert.False(bad.Has("network.status.props.ipv4"));
    }

    // ---- Ethernet
    [Fact]
    public void Ethernet_draws_each_wired_adapter()
    {
        using var t = PageTest.Open("internet", EthernetPage.Page, Pc(Adapter(EthId, "Ethernet", "ethernet", "connected", dhcp: false), Adapter(WifiId, "Wi-Fi", "wifi", "connected")));
        Assert.Equal("1 wired adapter, 1 connected", t["network.ethernet"].Value.ToString());
        var pre = "network.ethernet." + NetworkParts.Key(EthId);
        Assert.Equal(("Connected · 1 Gbps", "Manual", "Read-only"), (t[pre + ".status"].Value.ToString(), t[pre + ".ipassign"].Value.ToString(), t[pre + ".metered"].Value.ToString()));
        Assert.Equal("Manual", t[pre + ".props.assign"].Value.ToString());
        Assert.False(t.Has("network.ethernet." + NetworkParts.Key(WifiId) + ".status"));
    }

    [Fact]
    public void Ethernet_without_an_adapter_says_so()
    {
        using var t = PageTest.Open("internet", EthernetPage.Page, Pc(Adapter(WifiId, "Wi-Fi", "wifi", "connected")));
        Assert.Equal(("No Ethernet adapter", "This PC has no wired network adapter turned on or plugged in"), (t["network.ethernet"].Value.ToString(), t["network.ethernet"].Info));
    }

    [Fact]
    public void Dns_servers_are_saved_by_an_administrator_and_go_back_to_automatic()
    {
        var road = Pc(Adapter(EthId, "Ethernet", "ethernet", "connected"));
        road.Answer("network.setDns", a =>
        {
            road.Answer("netadapt.list", Adapters(Adapter(EthId, "Ethernet", "ethernet", "connected", dns: a["servers"]!.ToJsonString())));
            return """{"ok":true}""";
        });
        using var t = PageTest.Open("internet", EthernetPage.Page, road);
        var pre = "network.ethernet." + NetworkParts.Key(EthId) + ".dns.";
        Assert.Equal(("Automatic (from DHCP)", true), (t[pre + "save"].Help, t[pre + "save"].Shield));
        Assert.Contains("change this adapter's DNS servers", t[pre + "save"].Info);
        Assert.True(t[pre + "auto"].Disabled);
        t.Page.Change(pre + "edit", "192.0.2.1, 192.0.2.2");
        Assert.Equal(0, road.Count("network.setDns"));
        t.Page.Press(pre + "save");
        Assert.Equal($$"""network.setDns {"adapter":"{{EthId}}","servers":["192.0.2.1","192.0.2.2"]}""", road.Last("network.setDns"));
        t.AdvanceMs(600);
        Assert.Equal(("Manual: 192.0.2.1, 192.0.2.2", "192.0.2.1, 192.0.2.2"), (t[pre + "save"].Help, t[pre + "edit"].Value.ToString()));
        t.Page.Press(pre + "auto");
        Assert.EndsWith("""
            "servers":[]}
            """.Trim(), road.Last("network.setDns"));
    }

    [Theory]
    [InlineData("""{"ok":false,"error":"192.0.2 is not an address"}""", "192.0.2 is not an address")]
    [InlineData("""{"ok":false,"cancelled":true}""", null)]
    public void Refused_dns_keeps_what_was_typed(string answer, string? why)
    {
        var road = Pc(Adapter(EthId, "Ethernet", "ethernet", "connected")).Answer("network.setDns", answer);
        using var t = PageTest.Open("internet", EthernetPage.Page, road);
        var pre = "network.ethernet." + NetworkParts.Key(EthId) + ".dns.";
        t.Page.Change(pre + "edit", "192.0.2");
        t.Page.Press(pre + "save");
        Assert.Equal("192.0.2", t[pre + "edit"].Value.ToString());
        if (why != null) Assert.Contains(why, t[pre + "save"].Reason);
    }

    // ---- Advanced
    [Fact]
    public void An_adapter_is_turned_off_and_on_by_an_administrator()
    {
        var road = Pc();
        road.Answer("network.setAdapterEnabled", a =>
        {
            road.Answer("netadapt.list", Adapters(Adapter(EthId, "Ethernet", "ethernet", a["on"]!.GetValue<bool>() ? "disconnected" : "disabled"), Adapter(WifiId, "Wi-Fi", "wifi", "connected", toggle: false)));
            return """{"ok":true}""";
        });
        using var t = PageTest.Open("internet", AdvancedNetworkPage.Page, road);
        const string list = "network.advanced.adapters";
        var key = NetworkParts.Key(EthId);
        Assert.Equal("Example ethernet card · Not connected · 1 Gbps", t.ItemOf(list, key).Item.Help);
        t.Page.Press(list, "disable", key);
        Assert.Equal($$"""network.setAdapterEnabled {"adapter":"{{EthId}}","on":false}""", road.Last("network.setAdapterEnabled"));
        t.AdvanceMs(1200);
        Assert.Contains("Turned off", t.ItemOf(list, key).Item.Help);
        t.Page.Press(list, "enable", key);
        Assert.Contains("\"on\":true", road.Last("network.setAdapterEnabled"));
        t.AdvanceMs(1200);
        var fixedOne = t.ItemOf(list, NetworkParts.Key(WifiId)).Actions.Single(a => a.Id != "details");
        Assert.Equal((true, "Windows does not let this adapter be turned off"), (fixedOne.Disabled, fixedOne.Reason));
    }

    [Fact]
    public void Details_open_the_adapters_properties_and_dns()
    {
        using var t = PageTest.Open("internet", AdvancedNetworkPage.Page, Pc());
        t.Page.Press("network.advanced.adapters", "details", NetworkParts.Key(EthId));
        Assert.Equal(("Ethernet", "Example ethernet card"), (t["network.advanced.adapter.props.kind"].Value.ToString(), t["network.advanced.adapter.props.desc"].Value.ToString()));
        Assert.True(t.Has("network.advanced.adapter.dns.save"));
        t.Page.Press("network.advanced.adapters", "details", NetworkParts.Key(EthId));
        Assert.False(t.Has("network.advanced.adapter.dns.save"));
    }

    [Fact]
    public void Network_reset_needs_a_second_press()
    {
        var road = Pc().Answer("system.networkReset", """{"ok":true,"note":"Restart the PC to finish"}""");
        using var t = PageTest.Open("internet", AdvancedNetworkPage.Page, road);
        t.Page.Press("network.advanced.reset");
        Assert.Equal(0, road.Count("system.networkReset"));
        t.Page.Press("network.advanced.reset");
        Assert.Equal(1, road.Count("system.networkReset"));
    }

    // ---- VPN and dial-up
    static string Vpn(bool on) => $$"""
        {"ok":true,"entries":[{"entry":"Example VPN","kind":"vpn","type":"IKEv2","server":"vpn.example.org","connected":{{(on ? "true" : "false")}},"allUsers":true},
         {"entry":"Example line","kind":"broadband","type":"PPPoE","connected":false}]}
        """;

    [Fact]
    public void A_vpn_connects_and_disconnects_and_each_page_has_its_own_kinds()
    {
        var road = new FakeRoad().Answer("netvpn.list", Vpn(false));
        road.Answer("netvpn.connect", a => { road.Answer("netvpn.list", Vpn(a["on"]!.GetValue<bool>())); return $$"""{"ok":true,"now":{{a["on"]!.ToJsonString()}}}"""; });
        using (var t = PageTest.Open("internet", VpnPage.Page, road))
        {
            var item = t["network.vpn.list"].Items.Single();
            Assert.Equal((NetworkParts.Key("Example VPN"), "Not connected · IKEv2 · vpn.example.org · For everyone"), (item.Item.Key, item.Item.Help));
            t.Page.Press("network.vpn.list", "connect", item.Item.Key);
            Assert.Equal("""netvpn.connect {"entry":"Example VPN","on":true}""", road.Last("netvpn.connect"));
            t.AdvanceMs(500);
            Assert.StartsWith("Connected", t.ItemOf("network.vpn.list", item.Item.Key).Item.Help);
            t.Page.Press("network.vpn.list", "disconnect", item.Item.Key);
            Assert.Contains("\"on\":false", road.Last("netvpn.connect"));
            Assert.True(t["network.vpn.add"].Disabled);
            Assert.Equal(("Read-only", "Read-only"), (t["network.vpn.metered"].Value.ToString(), t["network.vpn.roaming"].Value.ToString()));
        }
        using var d = PageTest.Open("internet", DialUpPage.Page, road);
        Assert.Equal("Example line", d["network.dialup.list"].Items.Single().Item.Label);
        Assert.Equal("Set up a new connection", d["network.dialup.add"].Label);
    }

    [Fact]
    public void A_vpn_that_is_refused_says_why_on_its_own_line()
    {
        var road = new FakeRoad().Answer("netvpn.list", Vpn(false)).Answer("netvpn.connect", """{"ok":false,"error":"the server did not answer"}""");
        using var t = PageTest.Open("internet", VpnPage.Page, road);
        var key = NetworkParts.Key("Example VPN");
        t.Page.Press("network.vpn.list", "connect", key);
        Assert.Contains("the server did not answer", t.ItemOf("network.vpn.list", key).Reason);
    }

    [Fact]
    public void Hotspot_says_why_it_is_not_there()
    {
        using var t = PageTest.Open("internet", HotspotPage.Page, new FakeRoad());
        Assert.Equal(("Not available in Mantle yet", "Read-only"), (t["network.hotspot.state"].Value.ToString(), t["network.hotspot.props"].Value.ToString()));
        Assert.All(new[] { "state", "props" }, id => Assert.NotNull(t["network.hotspot." + id].Reason));
    }

    // ---- Airplane mode
    static string Radios(bool wifi, bool bt) => $$"""{"ok":true,"wifi":{"ok":true,"present":true,"on":{{(wifi ? "true" : "false")}} },"bluetooth":{"ok":true,"present":true,"on":{{(bt ? "true" : "false")}} } }""";

    [Fact]
    public void Airplane_mode_and_the_two_radios_are_switched()
    {
        var road = new FakeRoad().Answer("netair.get", """{"ok":true,"airplane":false,"canSet":true}""").Answer("qs.get", Radios(true, true));
        road.Answer("netair.set", """{"ok":true,"now":true}""").Answer("qs.set", """{"ok":true,"part":"wifi","state":{"present":true,"on":false}}""");
        using var t = PageTest.Open("internet", AirplanePage.Page, road);
        t.Page.Change("network.airplane", true);
        Assert.Equal("""netair.set {"on":true}""", road.Last("netair.set"));
        Assert.True(t["network.airplane.bluetooth"].Value.On);
        t.Page.Change("network.airplane.wifi", false);
        Assert.Equal("""qs.set {"part":"wifi","value":false}""", road.Last("qs.set"));
        t.Page.Change("network.airplane.bluetooth", false);
        Assert.Equal("""qs.set {"part":"bluetooth","value":false}""", road.Last("qs.set"));
    }

    [Fact]
    public void Airplane_mode_that_cannot_be_set_and_missing_radios_say_why()
    {
        using var t = PageTest.Open("internet", AirplanePage.Page, new FakeRoad().Answer("netair.get", """{"ok":true,"airplane":false,"canSet":false,"reason":"no radio on this PC"}""")
            .Answer("qs.get", """{"ok":true,"wifi":{"present":false},"bluetooth":{"present":false}}"""));
        Assert.True(t["network.airplane"].Disabled);
        Assert.Contains("no radio on this PC", t["network.airplane"].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("This PC has no Wi-Fi adapter", "This PC has no Bluetooth radio"), (t["network.airplane.wifi"].Reason, t["network.airplane.bluetooth"].Reason));
    }

    [Fact]
    public void A_test_run_never_reaches_the_radios()
    {
        var road = new FakeRoad { Test = true }.Answer("netair.get", """{"ok":true,"airplane":false,"canSet":true}""").Answer("qs.get", Radios(true, true));
        using var t = PageTest.Open("internet", AirplanePage.Page, road);
        t.Page.Change("network.airplane.wifi", false);
        Assert.Equal(0, road.Count("qs.set"));
        Assert.True(t["network.airplane.wifi"].Value.On);
        Assert.Equal("Test run, nothing changed: Mantle would turn Wi-Fi off", t["network.airplane.wifi"].Info ?? t["network.airplane.wifi"].Reason);
    }

    // ---- Proxy
    const string Proxy = """{"ok":true,"autoDetect":true,"script":{"on":false,"url":"http://proxy.example/a.pac"},"manual":{"on":false,"server":"proxy.example","port":8080,"bypass":["*.example.org","10.*"],"local":true}}""";

    [Fact]
    public void Proxy_reads_and_writes_each_part()
    {
        var road = new FakeRoad().Answer("netproxy.get", Proxy);
        road.Answer("netproxy.set", a => $$"""{"ok":true,"now":{"autoDetect":{{(a["autoDetect"]?.ToJsonString() ?? "true")}},"script":{"on":true,"url":"x"},"manual":{"on":true} } }""");
        using var t = PageTest.Open("internet", ProxyPage.Page, road);
        Assert.Equal((true, "http://proxy.example/a.pac", "proxy.example", 8080d, "*.example.org; 10.*", true), (t["network.proxy.detect"].Value.On, t["network.proxy.script.url"].Value.Text,
            t["network.proxy.manual.server"].Value.Text, t["network.proxy.manual.port"].Value.Number, t["network.proxy.manual.bypass"].Value.Text, t["network.proxy.manual.local"].Value.On));
        t.Page.Change("network.proxy.detect", false);
        Assert.Equal("""netproxy.set {"autoDetect":false}""", road.Last("netproxy.set"));
        t.Page.Change("network.proxy.script", true);
        Assert.Equal("""netproxy.set {"script":{"on":true,"url":"http://proxy.example/a.pac"}}""", road.Last("netproxy.set"));
        t.Page.Change("network.proxy.manual", true);
        Assert.Equal("""netproxy.set {"manual":{"on":true,"server":"proxy.example","port":8080}}""", road.Last("netproxy.set"));
        int n = road.Count("netproxy.set");
        t.Page.Change("network.proxy.manual.port", 3128);
        t.Page.Change("network.proxy.manual.bypass", "a.example; b.example");
        t.Page.Change("network.proxy.manual.local", false);
        Assert.Equal(n, road.Count("netproxy.set"));
        t.Page.Press("network.proxy.manual.save");
        Assert.Equal("""netproxy.set {"manual":{"on":false,"server":"proxy.example","port":3128,"bypass":["a.example","b.example"],"local":false}}""", road.Last("netproxy.set"));
        Assert.Equal(8080d, t["network.proxy.manual.port"].Value.Number);   // the form is Windows' again
        t.Page.Change("network.proxy.script.url", "http://proxy.example/b.pac");
        t.Page.Press("network.proxy.script.save");
        Assert.Equal("""netproxy.set {"script":{"on":false,"url":"http://proxy.example/b.pac"}}""", road.Last("netproxy.set"));
    }

    [Fact]
    public void A_refused_proxy_springs_back_and_an_unreadable_one_is_off()
    {
        var road = new FakeRoad().Answer("netproxy.get", """{"ok":true,"autoDetect":true,"script":{"on":false,"url":""},"manual":{"on":false,"server":"","port":0,"bypass":[],"local":false}}""")
            .Answer("netproxy.set", """{"ok":false,"error":"type the proxy server first"}""");
        using var t = PageTest.Open("internet", ProxyPage.Page, road);
        t.Page.Change("network.proxy.manual", true);
        Assert.Equal("""netproxy.set {"manual":{"on":true}}""", road.Last("netproxy.set"));
        Assert.False(t["network.proxy.manual"].Value.On);
        Assert.Contains("type the proxy server first", t["network.proxy.manual"].Reason, StringComparison.OrdinalIgnoreCase);
        using var bad = PageTest.Open("internet", ProxyPage.Page, new FakeRoad().Answer("netproxy.get", """{"ok":false,"error":"no answer"}"""));
        Assert.All(new[] { "detect", "script", "manual" }, id => Assert.StartsWith("The proxy settings could not be read", bad["network.proxy." + id].Reason));
    }
}
