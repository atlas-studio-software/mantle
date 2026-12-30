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

    // ---- the states, pace and words the tests above leave out
    [Fact]
    public void The_properties_are_of_the_adapter_that_carries_the_connection()
    {
        var eth = $$"""
            {"adapter":"{{EthId}}","name":"Ethernet","kind":"ethernet","status":"connected","enabled":true,
             "addressing":{"dns4":["192.0.2.1"],"dns6":["2001:db8::1"],"dnsManual":true,"dhcp":false,"reason":"Windows did not say every address"} }
            """;
        var road = Pc(Adapter(WifiId, "Wi-Fi", "wifi", "connected"), eth).Answer("net.get", """{"ok":true,"kind":"ethernet","internet":true}""");
        using var t = PageTest.Open("internet", NetworkStatusPage.Page, road);
        string At(string id) => t["network.status.props" + id].Value.ToString();
        Assert.Equal(("Ethernet (Ethernet)", "—", "—", "—", "—"), (At(""), At(".speed"), At(".ipv4"), At(".ipv6"), At(".gateway")));
        Assert.Equal(("192.0.2.1, 2001:db8::1 (typed in)", "Manual", "—", "—", "—"), (At(".dns"), At(".assign"), At(".mac"), At(".driver"), At(".traffic")));
        Assert.Equal("Windows did not say every address", t["network.status.props.note"].Label);
        using var other = PageTest.Open("internet", NetworkStatusPage.Page, Pc(Adapter(EthId, "Ethernet", "ethernet", "disconnected"), Adapter(WifiId, "Wi-Fi", "wifi", "connected"))
            .Answer("net.get", """{"ok":true,"kind":"other"}"""));
        Assert.Equal("Wi-Fi (Example wifi card)", other["network.status.props"].Value.ToString());   // none of its kind: any that is connected
    }

    [Fact]
    public void Data_usage_has_every_adapter_with_its_kind()
    {
        static string Quiet(int n, string kind) => $$"""{"adapter":"{{n}}","name":"N{{n}}","kind":"{{kind}}","status":"connected","enabled":true}""";
        var road = Pc(Adapter(EthId, "Ethernet", "ethernet", "disabled"), Quiet(1, "wifi"), Quiet(2, "bluetooth"), Quiet(3, "virtual"), Quiet(4, "other"), Quiet(5, "new")).Answer("net.get", """{"ok":true,"kind":"none"}""");
        using var t = PageTest.Open("internet", NetworkStatusPage.Page, road);
        Assert.Equal(["Ethernet · turned off", "Wi-Fi · no traffic counted", "Bluetooth network · no traffic counted", "Virtual adapter · no traffic counted", "Network adapter · no traffic counted", "Adapter · no traffic counted"],
            t["network.status.usage"].Items.Select(i => i.Item.Help));
        Assert.Equal(["Ethernet", "N1", "N2", "N3", "N4", "N5"], t["network.status.usage"].Items.Select(i => i.Item.Label));
        using var none = PageTest.Open("internet", NetworkStatusPage.Page, new FakeRoad().Answer("netadapt.list", Adapters()).Answer("net.get", """{"ok":true,"kind":"none"}"""));
        Assert.Equal("No network adapters", none["network.status.usage"].Empty);
        var road2 = new FakeRoad(); road2.Hold("netadapt.list"); road2.Hold("net.get");
        using var wait = PageTest.Open("internet", NetworkStatusPage.Page, road2);
        Assert.Equal((true, "Reading the adapters…"), (wait["network.status"].Waiting, wait["network.status.usage"].Empty));
    }

    public static TheoryData<string, string, string> Unread => new()
    {
        { "network", "network.status", "The connection" }, { "network", "network.status.props", "The adapters" }, { "network", "network.status.usage", "The adapters" },
        { "ethernet", "network.ethernet", "The adapters" }, { "vpn", "network.vpn.list", "The connections" }, { "dialup", "network.dialup.list", "The connections" },
        { "airplane", "network.airplane", "Airplane mode" }, { "airplane", "network.airplane.wifi", "The radio" }, { "airplane", "network.airplane.bluetooth", "The radio" },
        { "advanced", "network.advanced.adapters", "The adapters" }, { "proxy", "network.proxy.detect", "The proxy settings" }, { "proxy", "network.proxy.manual", "The proxy settings" },
    };
    static PageDef PageOf(string id) => id switch
    {
        "network" => NetworkStatusPage.Page, "ethernet" => EthernetPage.Page, "vpn" => VpnPage.Page, "dialup" => DialUpPage.Page, "airplane" => AirplanePage.Page,
        "advanced" => AdvancedNetworkPage.Page, "proxy" => ProxyPage.Page, _ => throw new ArgumentException(id),
    };
    static readonly string[] Verbs = ["net.get", "netadapt.list", "netvpn.list", "netair.get", "qs.get", "netproxy.get"];

    [Theory]
    [MemberData(nameof(Unread))]
    public void What_could_not_be_read_says_why_in_the_helpers_words(string page, string row, string lead)
    {
        FakeRoad All(string json) { var r = new FakeRoad(); foreach (var v in Verbs) r.Answer(v, json); return r; }
        using var t = PageTest.Open("internet", PageOf(page), All("""{"ok":false,"error":"the network service is stopped"}"""));
        Assert.Equal(lead + " could not be read: the network service is stopped", t[row].Reason);
        if (t[row].Def is ToggleRow) Assert.True(t[row].Disabled);
        using var dumb = PageTest.Open("internet", PageOf(page), All("""{"ok":false}"""));
        Assert.StartsWith(lead + " could not be read: ", dumb[row].Reason);
        Assert.True(dumb[row].Reason!.Length > (lead + " could not be read: ").Length);
    }

    [Theory]
    [InlineData("network", "net.get", 8000, true)] [InlineData("network", "netadapt.list", 8000, true)] [InlineData("ethernet", "netadapt.list", 0, true)] [InlineData("advanced", "netadapt.list", 0, false)]
    [InlineData("vpn", "netvpn.list", 6000, false)] [InlineData("dialup", "netvpn.list", 6000, false)] [InlineData("airplane", "netair.get", 5000, false)] [InlineData("airplane", "qs.get", 5000, false)]
    [InlineData("proxy", "netproxy.get", 0, false)]
    public void Each_page_reads_again_at_Electrons_pace_and_stops_when_it_is_not_shown(string page, string verb, int every, bool onNet)
    {
        var road = Pc().Answer("net.get", """{"ok":true,"kind":"wifi","internet":true}""").Answer("netvpn.list", Vpn(false)).Answer("netair.get", """{"ok":true,"airplane":false,"canSet":true}""")
            .Answer("qs.get", Radios(true, true)).Answer("netproxy.get", Proxy);
        using var t = PageTest.Open("internet", PageOf(page), road);
        Assert.Equal(1, road.Count(verb));
        if (every > 0)
        {
            t.AdvanceMs(every - 1);
            Assert.Equal(1, road.Count(verb));
            t.AdvanceMs(1);
        }
        else t.AdvanceMs(60_000);
        int n = every > 0 ? 2 : 1;
        Assert.Equal(n, road.Count(verb));
        road.Push("net");
        t.AdvanceMs(1000);
        Assert.Equal(onNet ? n + 1 : n, road.Count(verb));
        n = road.Count(verb);
        t.Page.Hide();
        road.Push("net");
        t.AdvanceMs(60_000);
        Assert.Equal(n, road.Count(verb));
    }

    [Theory]
    [InlineData("connected", "Connected · 1 Gbps", Tone.Ok, null, "1 wired adapter, 1 connected")]
    [InlineData("disabled", "Turned off", Tone.Warn, "Turn it back on under Advanced network settings", "1 wired adapter, 0 connected")]
    [InlineData("disconnected", "Not connected (unplugged)", Tone.Warn, null, "1 wired adapter, 0 connected")]
    public void A_wired_adapter_says_how_it_is_and_what_cannot_be_changed(string status, string words, Tone tone, string? info, string all)
    {
        using var t = PageTest.Open("internet", EthernetPage.Page, Pc(Adapter(EthId, "Ethernet", "ethernet", status)));
        var pre = "network.ethernet." + NetworkParts.Key(EthId);
        var row = t[pre + ".status"];
        Assert.Equal((all, "Example ethernet card", words, tone, info), (t["network.ethernet"].Value.ToString(), row.Label, row.Value.ToString(), row.Tone, row.Info));
        Assert.Equal(("Read-only", "Mantle cannot mark a wired network as metered: Windows keeps that setting inside its Data Usage service, which has no public way to change it"), (t[pre + ".metered"].Value.ToString(), t[pre + ".metered"].Reason));
        Assert.Equal(("Automatic (DHCP)", "Mantle cannot change the IP assignment yet; it shows what Windows uses"), (t[pre + ".ipassign"].Value.ToString(), t[pre + ".ipassign"].Reason));
        Assert.Equal(["1 Gbps", "192.0.2.10", "—", "192.0.2.1", "192.0.2.53 (automatic, from DHCP)", "Automatic (DHCP)", "02-00-5E-00-00-01", "Example ethernet card · Example · version 1.2.3 · 2026-01-02",
            "1.0 MB sent · 1.5 KB received (since it was last turned on)"],
            new[] { "speed", "ipv4", "ipv6", "gateway", "dns", "assign", "mac", "driver", "traffic" }.Select(id => t[$"{pre}.props.{id}"].Value.ToString()));
        Assert.Contains(t.Page.View.Cards, c => c.Title == "Ethernet" && c.Rows.Any(r => r.Id == pre + ".status"));   // the group is named after it
    }

    // ---- a refusal is said where it was asked, in the helper's words
    [Theory]
    [InlineData("dns", "\"192.0.2\" is not an IP address (like 1.1.1.1 or 2606:4700:4700::1111)")]
    [InlineData("dns", "at most 4 IPv4 DNS servers")] [InlineData("dns", "at most 4 IPv6 DNS servers")] [InlineData("dns", "at most 8 DNS servers")]
    [InlineData("dns", "which adapter? (adapter: its {GUID})")] [InlineData("dns", "Windows has no network adapter with that GUID")]
    [InlineData("toggle", "that adapter is not plugged in")] [InlineData("toggle", "change nothing: Ethernet is already on")] [InlineData("toggle", "Windows has no network adapter with that GUID")]
    [InlineData("vpn", "the VPN refused the saved user name or password (error 691)")] [InlineData("vpn", "this VPN needs a sign-in typed in each time, which Mantle cannot do yet (error 703)")]
    [InlineData("vpn", "Windows could not connect (RAS error 800)")] [InlineData("vpn", "Windows did not finish within 60 s")] [InlineData("vpn", "Windows has no VPN connection with that name")]
    [InlineData("vpn", "Windows' dialer (rasdial) is missing")]
    [InlineData("airplane", "Windows did not switch airplane mode (0x80070005)")] [InlineData("airplane", "change nothing: airplane mode is already on")]
    [InlineData("script", "type the setup script's address first")] [InlineData("script.save", "the script address must be a web address like http://proxy.example/proxy.pac")]
    [InlineData("manual", "type the proxy server's address and port first")] [InlineData("manual.save", "the proxy server must be a name or address (letters, digits, . - :)")]
    [InlineData("manual.save", "the port must be 1 to 65535")] [InlineData("manual.save", "\"a b\" is not an address Windows can skip the proxy for (letters, digits, . - : and *)")]
    [InlineData("manual.save", "change nothing: the proxy is already set that way")] [InlineData("manual.save", "Windows did not accept the proxy settings (error 5)")]
    public void A_refusal_keeps_the_helpers_words_on_its_own_row(string what, string why)
    {
        var no = new JsonObject { ["ok"] = false, ["error"] = why }.ToJsonString();
        var road = Pc().Answer("netvpn.list", Vpn(false)).Answer("netair.get", """{"ok":true,"airplane":false,"canSet":true}""").Answer("qs.get", Radios(true, true)).Answer("netproxy.get", Proxy);
        foreach (var v in new[] { "network.setDns", "network.setAdapterEnabled", "netvpn.connect", "netair.set", "netproxy.set" }) road.Answer(v, no);
        var page = what switch { "dns" => "ethernet", "toggle" => "advanced", "vpn" => "vpn", "airplane" => "airplane", _ => "proxy" };
        using var t = PageTest.Open("internet", PageOf(page), road);
        string? said;
        switch (what)
        {
            case "dns": var row = "network.ethernet." + NetworkParts.Key(EthId) + ".dns.save"; t.Page.Press(row); said = t[row].Reason; break;
            case "toggle": t.Page.Press("network.advanced.adapters", "disable", NetworkParts.Key(EthId)); said = t.ItemOf("network.advanced.adapters", NetworkParts.Key(EthId)).Reason; break;
            case "vpn": t.Page.Press("network.vpn.list", "connect", NetworkParts.Key("Example VPN")); said = t.ItemOf("network.vpn.list", NetworkParts.Key("Example VPN")).Reason; break;
            case "airplane": t.Page.Change("network.airplane", true); said = t["network.airplane"].Reason; Assert.False(t["network.airplane"].Value.On); break;
            case "script" or "manual": t.Page.Change("network.proxy." + what, true); said = t["network.proxy." + what].Reason; Assert.False(t["network.proxy." + what].Value.On); break;
            default: t.Page.Press("network.proxy." + what); said = t["network.proxy." + what].Reason; break;
        }
        // word for word, but for the code in brackets that no person can use
        Assert.Contains(why.Replace(" (0x80070005)", ""), said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0x", said);
    }

    [Theory]
    [InlineData("dns")] [InlineData("toggle")] [InlineData("reset")]
    public void An_administrator_prompt_that_was_declined_changes_nothing_and_is_said_quietly(string what)
    {
        const string no = """{"ok":false,"cancelled":true}""";
        var road = Pc().Answer("network.setDns", no).Answer("network.setAdapterEnabled", no).Answer("system.networkReset", no);
        using var t = PageTest.Open("internet", what == "dns" ? EthernetPage.Page : AdvancedNetworkPage.Page, road);
        var dns = "network.ethernet." + NetworkParts.Key(EthId) + ".dns.save";
        const string quiet = "You said no to the administrator prompt; nothing changed.";
        switch (what)
        {
            case "dns": t.Page.Press(dns); Assert.Equal((quiet, null), (t[dns].Info, t[dns].Reason)); break;
            case "reset":
                t.Page.Press("network.advanced.reset"); t.Page.Press("network.advanced.reset");
                Assert.Equal((quiet, null, "Reset now"), (t["network.advanced.reset"].Info, t["network.advanced.reset"].Reason, t["network.advanced.reset"].Text)); break;
            default:
                t.Page.Press("network.advanced.adapters", "disable", NetworkParts.Key(EthId));
                var i = t.ItemOf("network.advanced.adapters", NetworkParts.Key(EthId));
                Assert.Equal((quiet, null), (i.Info, i.Reason)); break;
        }
        Assert.Equal(1, road.Calls.Count(c => c.StartsWith("network.set") || c.StartsWith("system.")));   // one prompt for one press
    }

    [Fact]
    public void The_adapters_list_says_how_each_one_is_and_reads_again_after_a_change()
    {
        var road = Pc(Adapter(EthId, "Ethernet", "ethernet", "disabled"), Adapter(WifiId, "Wi-Fi", "wifi", "connected", toggle: false, speed: 0)).Answer("network.setAdapterEnabled", """{"ok":true}""");
        using var t = PageTest.Open("internet", AdvancedNetworkPage.Page, road);
        var items = t["network.advanced.adapters"].Items;
        Assert.Equal(["Example ethernet card · Turned off · 1 Gbps", "Example wifi card · Connected"], items.Select(i => i.Item.Help));
        Assert.Equal(["Details", "Enable"], items[0].Actions.Select(a => a.Text));
        Assert.Equal((true, "Windows does not let this adapter be turned off"), (items[1].Actions[1].Disabled, items[1].Actions[1].Reason));
        t.Page.Press("network.advanced.adapters", "details", NetworkParts.Key(EthId));
        t.Page.Press("network.advanced.adapters", "enable", NetworkParts.Key(EthId));
        int n = road.Count("netadapt.list");
        t.AdvanceMs(1199);
        Assert.Equal(n, road.Count("netadapt.list"));
        road.Answer("netadapt.list", Adapters(Adapter(EthId, "Ethernet", "ethernet", "connected", speed: 2.5e9)));
        t.AdvanceMs(1);
        Assert.Equal(n + 1, road.Count("netadapt.list"));
        Assert.Equal("2.5 Gbps", t["network.advanced.adapter.props.speed"].Value.ToString());   // the open card is the new reading
        using var none = PageTest.Open("internet", AdvancedNetworkPage.Page, new FakeRoad().Answer("netadapt.list", Adapters()));
        Assert.Equal("No network adapters", none["network.advanced.adapters"].Empty);
        var late = new FakeRoad(); late.Hold("netadapt.list");
        using var wait = PageTest.Open("internet", AdvancedNetworkPage.Page, late);
        Assert.Equal("Reading the adapters…", wait["network.advanced.adapters"].Empty);
    }

    [Fact]
    public void Each_connection_says_what_it_is_and_an_empty_page_says_there_is_none()
    {
        var road = new FakeRoad().Answer("netvpn.list", """
            {"ok":true,"entries":[{"entry":"A","kind":"vpn","type":"SSTP","server":"a.example","connected":true},{"entry":"B","kind":"vpn","type":"Automatic","allUsers":true},
             {"entry":"C","kind":"dialup","type":"Modem"},{"entry":"D","kind":"other"},{"entry":"E","kind":"broadband","type":"PPPoE","connected":true}]}
            """);
        using var v = PageTest.Open("internet", VpnPage.Page, road);
        using var d = PageTest.Open("internet", DialUpPage.Page, road);
        Assert.Equal([("A", "Connected · SSTP · a.example", "Disconnect"), ("B", "Not connected · Automatic · For everyone", "Connect")], v["network.vpn.list"].Items.Select(i => (i.Item.Label, i.Item.Help!, i.Actions.Single().Text)));
        Assert.Equal([("C", "Not connected · Modem", "Connect"), ("D", "Not connected", "Connect"), ("E", "Connected · PPPoE", "Disconnect")], d["network.dialup.list"].Items.Select(i => (i.Item.Label, i.Item.Help!, i.Actions.Single().Text)));
        road.Answer("netvpn.connect", """{"ok":true,"now":true}""");
        d.Page.Press("network.dialup.list", "connect", NetworkParts.Key("C"));
        Assert.Equal("""netvpn.connect {"entry":"C","on":true}""", road.Last("netvpn.connect"));
        var none = new FakeRoad().Answer("netvpn.list", """{"ok":true,"entries":[]}""");
        using var v0 = PageTest.Open("internet", VpnPage.Page, none);
        using var d0 = PageTest.Open("internet", DialUpPage.Page, none);
        Assert.Equal(("No VPN connections are set up on this PC", "No dial-up connections are set up on this PC"), (v0["network.vpn.list"].Empty, d0["network.dialup.list"].Empty));
    }

    [Fact]
    public void Airplane_mode_is_read_again_a_moment_after_it_was_switched()
    {
        var road = new FakeRoad().Answer("netair.get", """{"ok":true,"airplane":false,"canSet":true}""").Answer("qs.get", Radios(true, false)).Answer("netair.set", """{"ok":true,"now":true}""");
        using var t = PageTest.Open("internet", AirplanePage.Page, road);
        Assert.Equal((true, false), (t["network.airplane.wifi"].Value.On, t["network.airplane.bluetooth"].Value.On));
        road.Answer("netair.get", """{"ok":true,"airplane":true,"canSet":true}""");
        t.Page.Change("network.airplane", true);
        Assert.Equal((2, true), (road.Count("netair.get"), t["network.airplane"].Value.On));         // the switch itself is asked at once
        road.Answer("qs.get", Radios(false, false));
        t.AdvanceMs(799);
        Assert.Equal((2, true), (road.Count("netair.get"), t["network.airplane.wifi"].Value.On));
        t.AdvanceMs(1);
        Assert.Equal((3, false), (road.Count("netair.get"), t["network.airplane.wifi"].Value.On));   // the radios it took with it
    }
}
