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

    // ---- the states, pace and words the tests above leave out
    static string Net(string more) => """{"ok":true,"on":true,"networks":[{"hex":"41","action":"connect" """ + more + "}]}";

    [Theory]
    [InlineData(""","ssid":"A","security":"WPA2","signal":40,"secure":true""", "A", "WPA2 · Signal 40%")]
    [InlineData(""","ssid":"A","secure":true""", "A", "Secured")]
    [InlineData(""","ssid":"A","secure":false,"signal":5""", "A", "Open · Signal 5%")]
    [InlineData(""","ssid":"","hidden":true,"known":true,"security":"WPA3" """, "Hidden network", "Saved · WPA3")]
    [InlineData(""","ssid":"A","known":true,"connected":true,"security":"WPA3" """, "A", "Connected · WPA3")]
    public void A_network_is_named_and_described(string net, string label, string help)
    {
        using var t = Open(Pc().Answer("qs.wifi.list", Net(net)));
        var item = t["network.networks"].Items.Single().Item;
        Assert.Equal((label, help), (item.Label, item.Help));
    }

    [Theory]
    [InlineData("""{"ok":true,"present":true,"on":true,"connected":true,"ssid":"On"}""", true, false, "Connected to On", null)]
    [InlineData("""{"ok":true,"present":true,"on":true,"connected":true,"ssid":""}""", true, false, "Connected to a network", null)]
    [InlineData("""{"ok":true,"present":true,"on":true,"connected":false}""", true, false, "On, not connected", null)]
    [InlineData("""{"ok":true,"present":true,"on":false}""", false, false, "Off", null)]
    [InlineData("""{"ok":true,"present":false}""", false, true, null, "This PC has no Wi-Fi adapter")]
    [InlineData("""{"ok":false,"present":true,"reason":"The WLAN service is stopped"}""", false, true, null, "The WLAN service is stopped")]
    public void The_radio_says_what_it_does_or_why_it_cannot(string wifi, bool on, bool off, string? help, string? why)
    {
        using var t = Open(Pc().Answer("qs.get", $$"""{"ok":true,"wifi":{{wifi}} }"""));
        var row = t["network.wifi"];
        Assert.Equal((on, off, why), (row.Value.On, row.Disabled, row.Reason));
        if (help != null) Assert.Equal(help, row.Help);
    }

    [Fact]
    public void Each_part_waits_and_a_part_that_was_not_read_says_so_in_its_place()
    {
        var road = Pc();
        FakeRoad.Late qs = road.Hold("qs.get"), nets = road.Hold("qs.wifi.list"), known = road.Hold("netwifi.known"), props = road.Hold("netwifi.props");
        using var t = Open(road);
        Assert.Equal(("Reading the radio…", true), (t["network.wifi"].Help, t["network.wifi"].Waiting));
        Assert.Equal(("Reading the networks in range…", "Reading the saved networks…"), (t["network.networks"].Empty, t["network.wifi.known"].Empty));
        const string no = """{"ok":false,"error":"the WLAN service is stopped"}""";
        qs.Reply(no); nets.Reply(no); known.Reply(no); props.Reply(no);
        Assert.True(t["network.wifi"].Disabled);
        foreach (var (row, lead) in new[] { ("network.wifi", "The Wi-Fi radio"), ("network.networks", "The networks in range"), ("network.wifi.known", "The saved networks"), ("network.wifi.props", "The connected network") })
            Assert.Equal(lead + " could not be read: the WLAN service is stopped", t[row].Reason);
        Assert.Null(t["network.networks"].Empty);   // the reason alone, not "none" beside it
        using var bare = Open(Pc().Answer("qs.get", """{"ok":true}"""));
        Assert.Equal((true, "The Wi-Fi radio could not be read"), (bare["network.wifi"].Disabled, bare["network.wifi"].Reason));
        using var none = Open(Pc().Answer("qs.wifi.list", """{"ok":true,"on":true,"networks":[]}""").Answer("netwifi.known", """{"ok":true,"present":true,"profiles":[]}""")
            .Answer("netwifi.props", """{"ok":true,"connected":false}"""));
        Assert.Equal(("No networks in range. Press Refresh to look again.", "No saved networks"), (none["network.networks"].Empty, none["network.wifi.known"].Empty));
        Assert.Equal(("Not connected", "Wi-Fi is not connected"), (none["network.wifi.props"].Value.ToString(), none["network.wifi.props"].Info));
    }

    [Fact]
    public void It_reads_again_every_five_seconds_and_when_the_network_changes()
    {
        using var t = Open(Pc());
        (int, int, int, int) Asked() => (t.Road.Count("qs.get"), t.Road.Count("qs.wifi.list"), t.Road.Count("netwifi.props"), t.Road.Count("netwifi.known"));
        var (qs, nets, props, known) = Asked();
        t.AdvanceMs(4999);
        Assert.Equal((qs, nets, props, known), Asked());
        t.AdvanceMs(1);
        Assert.Equal((qs + 1, nets + 1, props, known), Asked());
        t.Road.Push("net");
        t.AdvanceMs(1000);
        Assert.Equal((qs + 2, nets + 1, props + 1, known), Asked());
        t.Page.Hide();
        var hidden = Asked();
        t.AdvanceMs(20_000);
        Assert.Equal(hidden, Asked());
    }

    [Theory]
    [InlineData("connect", 500)] [InlineData("disconnect", 500)] [InlineData("radio", 900)]
    public void What_was_done_is_read_again_a_moment_later(string what, int after)
    {
        var road = Pc().Answer("qs.set", """{"ok":true,"state":{"wifi":{"on":false}}}""");
        using var t = Open(road);
        if (what == "radio") { road.Answer("qs.get", """{"ok":true,"wifi":{"ok":true,"present":true,"on":false,"connected":false}}"""); t.Page.Change("network.wifi", false); Assert.Equal((false, 1), (t["network.wifi"].Value.On, road.Count("qs.set"))); }
        else t.Page.Press("network.networks", what, what == "connect" ? Saved : On);
        int qs = road.Count("qs.get"), nets = road.Count("qs.wifi.list"), props = road.Count("netwifi.props");
        t.AdvanceMs(after - 1);
        Assert.Equal((qs, nets, props), (road.Count("qs.get"), road.Count("qs.wifi.list"), road.Count("netwifi.props")));
        t.AdvanceMs(1);
        Assert.Equal((qs + 1, nets + 1, props + 1), (road.Count("qs.get"), road.Count("qs.wifi.list"), road.Count("netwifi.props")));
    }

    [Theory]
    [InlineData("the Wi-Fi radio is off, so there is nothing to scan with")]
    [InlineData("Windows refused to scan (access is denied)")]
    public void A_look_around_lists_again_and_a_refused_one_says_why(string why)
    {
        var road = Pc().Answer("qs.wifi.scan", """{"ok":true,"on":true,"networks":[]}""");
        using var t = Open(road);
        int n = road.Count("qs.wifi.list");
        t.Page.Press("network.wifi.scan");
        Assert.Equal((n + 1, null), (road.Count("qs.wifi.list"), t["network.wifi.scan"].Reason));
        road.Answer("qs.wifi.scan", new JsonObject { ["ok"] = false, ["reason"] = why }.ToJsonString());
        t.Page.Press("network.wifi.scan");
        Assert.Contains(why, t["network.wifi.scan"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_open_network_joins_at_once_without_a_password()
    {
        using var t = Open(Pc().Answer("qs.wifi.list", """{"ok":true,"on":true,"networks":[{"ssid":"Cafe","hex":"43616665","action":"open","secure":false,"signal":60}]}"""));
        t.Page.Press("network.networks", "connect", t["network.networks"].Items.Single().Item.Key);
        Assert.False(t.Has("network.wifi.join.password"));
        Assert.Equal("""wlan {"op":"connect","auto":true,"hex":"43616665"}""", t.Road.Last("wlan"));
    }

    [Fact]
    public void A_network_windows_cannot_join_says_so_even_without_a_reason_of_its_own()
    {
        using var t = Open(Pc().Answer("qs.wifi.list", """{"ok":true,"on":true,"networks":[{"ssid":"Work","hex":"576f726b","action":"none","secure":true}]}"""));
        var a = t["network.networks"].Items.Single().Actions.Single();
        Assert.Equal(("Connect", true, "Mantle cannot join this kind of network (enterprise sign-in)"), (a.Text, a.Disabled, a.Reason));
    }

    [Fact]
    public void The_join_card_shows_its_security_joins_by_itself_later_and_closes()
    {
        using var t = Open(Pc());
        t.Page.Press("network.networks", "connect", Locked);
        Assert.Equal(("WPA3", true), (t["network.wifi.join"].Value.ToString(), t["network.wifi.join.auto"].Value.On));
        t.Page.Change("network.wifi.join.password", Pass);
        int nets = t.Road.Count("qs.wifi.list"), known = t.Road.Count("netwifi.known");
        t.Page.Press("network.wifi.join.go");
        Assert.Equal("""wlan {"op":"connect","auto":true,"hex":"4c6f636b6564","password":"made-up-pass-77"}""", t.Road.Last("wlan"));
        t.AdvanceMs(500);
        Assert.True(t.Road.Count("qs.wifi.list") > nets && t.Road.Count("netwifi.known") > known);
    }

    [Theory]
    [InlineData("""“Locked” needs its password""")]
    [InlineData("Windows refused the network profile (the key is not right)")]
    [InlineData("Windows did not find or join the hidden network within 25 s")]
    public void A_join_that_failed_says_so_where_it_was_pressed(string why)
    {
        var no = new JsonObject { ["ok"] = false, ["error"] = why }.ToJsonString();
        using var t = Open(Pc().Answer("wlan", no));
        t.Page.Press("network.networks", "connect", Saved);
        Assert.Contains(why, t.ItemOf("network.networks", Saved).Reason, StringComparison.OrdinalIgnoreCase);
        t.Page.Press("network.networks", "connect", Locked);
        t.Page.Change("network.wifi.join.password", Pass);
        t.Page.Press("network.wifi.join.go");
        Assert.Contains(why, t["network.wifi.join.go"].Reason, StringComparison.OrdinalIgnoreCase);
        t.Page.Change("network.wifi.hidden.name", "Example hidden");
        t.Page.Change("network.wifi.hidden.password", Pass);
        t.Page.Press("network.wifi.hidden");
        Assert.Contains(why, t["network.wifi.hidden"].Reason, StringComparison.OrdinalIgnoreCase);
        Clean(t);
    }

    [Fact]
    public void A_hidden_network_starts_as_wpa2_and_its_password_is_gone_once_it_was_used()
    {
        using var t = Open(Pc());
        Assert.Equal("wpa2", t["network.wifi.hidden.security"].Value.Text);
        t.Page.Press("network.wifi.hidden");
        Assert.Contains("which network? (its name)", t["network.wifi.hidden"].Reason, StringComparison.OrdinalIgnoreCase);
        t.Page.Change("network.wifi.hidden.name", "Example hidden");
        t.Page.Change("network.wifi.hidden.password", Pass);
        int nets = t.Road.Count("qs.wifi.list");
        t.Page.Press("network.wifi.hidden");
        Assert.Contains(Pass, t.Road.Last("wlan"));
        t.AdvanceMs(500);
        Assert.True(t.Road.Count("qs.wifi.list") > nets);
        t.Page.Press("network.wifi.hidden");
        Assert.Equal(1, t.Road.Count("wlan"));   // it would need its password again
        Assert.Contains("type the hidden network's password", t["network.wifi.hidden"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, "Test run, nothing changed: Mantle would turn Wi-Fi off", "Test run, nothing changed: Mantle would disconnect Wi-Fi from this network")]
    [InlineData(false, "Test run, nothing changed: Mantle would turn Wi-Fi on", null)]
    public void A_test_run_says_what_it_would_have_done(bool on, string radio, string? leave)
    {
        var road = Pc(on);
        road.Test = true;
        using var t = Open(road);
        t.Page.Change("network.wifi", !on);
        Assert.Equal((radio, on), (t["network.wifi"].Info ?? t["network.wifi"].Reason, t["network.wifi"].Value.On));
        if (leave != null)
        {
            t.Page.Press("network.networks", "disconnect", On);
            Assert.Equal(leave, t.ItemOf("network.networks", On).Info ?? t.ItemOf("network.networks", On).Reason);
        }
        t.Page.Change("network.wifi.hidden.name", "Example hidden");
        t.Page.Change("network.wifi.hidden.security", "open");
        t.Page.Press("network.wifi.hidden");
        Assert.StartsWith("Test run, nothing changed: Mantle would join the hidden network", t["network.wifi.hidden"].Info ?? t["network.wifi.hidden"].Reason);
        Assert.Equal((0, 0), (road.Count("wlan"), road.Count("qs.set")));
    }

    [Fact]
    public void The_connected_network_shows_all_its_properties()
    {
        using var t = Open(Pc().Answer("netwifi.props", """
            {"ok":true,"connected":true,"ssid":"","protocol":"Wi-Fi 4","security":"Open","band":"2.4 GHz","channel":6,"rxMbps":72,"txMbps":65,"signal":41,"description":"Example wifi card",
             "addressing":{"ipv4":["192.0.2.10"],"ipv6":["2001:db8::2"],"gateway":["192.0.2.1"],"dns4":["192.0.2.53"],"dns6":["2001:db8::53"],"dnsManual":true,"dhcp":false,"mac":"02-00-5E-00-00-01","bytesIn":1024,"bytesOut":0},
             "driver":{"provider":"Example","version":"1.2.3","date":"2026-01-02"} }
            """));
        Assert.Equal(["(not text)", "Wi-Fi 4", "Open", "2.4 GHz", "6", "72 / 65 Mbps", "41%", "192.0.2.10", "2001:db8::2", "192.0.2.1", "192.0.2.53, 2001:db8::53 (typed in)", "Manual",
            "02-00-5E-00-00-01", "Example wifi card · Example · version 1.2.3 · 2026-01-02", "0 B sent · 1.0 KB received (since it was last turned on)"],
            new[] { "ssid", "protocol", "security", "band", "channel", "speed", "signal", "ipv4", "ipv6", "gateway", "dns", "assign", "mac", "driver", "traffic" }.Select(id => t["network.wifi.props." + id].Value.ToString()));
    }

    static string One(string more) => """{"ok":true,"present":true,"iface":"{0}","profiles":[{"profile":"Beta" """ + more + "}]}";

    [Fact]
    public void Saved_networks_stand_connected_first_then_by_name_with_their_words()
    {
        using var t = Open(Pc().Answer("netwifi.known", """
            {"ok":true,"present":true,"iface":"{0}","profiles":[
             {"profile":"zeta","security":"WPA2","autoConnect":false,"hidden":true,"allUsers":true,"canEdit":true},
             {"profile":"Alpha","ssid":"Alpha","allUsers":true,"autoConnect":true,"canEdit":true,"reason":"Windows gave a profile Mantle could not read"},
             {"profile":"beta","security":"Open","allUsers":true,"autoConnect":true,"canEdit":false,"editWhy":"your organization's policy set up this network, so only it can change it"},
             {"profile":"On","ssid":"On","security":"WPA3","connected":true,"autoConnect":true,"allUsers":false,"canEdit":true}]}
            """));
        var items = t["network.wifi.known"].Items;
        Assert.Equal(["On", "Alpha", "beta", "zeta"], items.Select(i => i.Item.Label));
        Assert.Equal(["Connected · WPA3 · Connects automatically · Only you", "Connects automatically", "Open · Connects automatically", "WPA2 · Connects when you choose · Hidden"], items.Select(i => i.Item.Help));
        Assert.Equal([null, "Windows gave a profile Mantle could not read", "your organization's policy set up this network, so only it can change it", null], items.Select(i => i.Reason));
        Assert.All(items, i => Assert.Equal("Properties", i.Actions.Single().Text));
    }

    [Theory]
    [InlineData(""","canEdit":true,"security":"WPA2","keySaved":true,"randomMac":"daily" """, "WPA2", "A password is saved for it", "daily", null)]
    [InlineData(""","canEdit":true,"randomMacWhy":"this saved network has no setting of its own, so Windows' default applies" """, "—", null, "off", "this saved network has no setting of its own, so Windows' default applies")]
    public void A_saved_networks_card_shows_how_it_is_set(string more, string security, string? key, string mac, string? macWhy)
    {
        using var t = Open(Pc().Answer("netwifi.known", One(more)));
        t.Page.Press("network.wifi.known", "edit", NetworkParts.Key("Beta"));
        const string pre = "network.wifi.known.";
        Assert.Equal((security, key, mac, macWhy), (t[pre + "security"].Value.ToString(), t[pre + "security"].Info, t[pre + "random"].Value.Text, t[pre + "random"].Info));
        Assert.True(t[pre + "metered"].Value.IsNone);
        Assert.Equal("Windows does not tell other apps what a saved network's metered setting is, so neither is shown as chosen; pick one to set it", t[pre + "metered"].Info);
    }

    [Fact]
    public void What_windows_would_not_change_or_forget_says_why()
    {
        var road = Pc().Answer("netwifi.set", """{"ok":false,"error":"needs randomMac: off, on or daily"}""").Answer("netwifi.forget", """{"ok":false,"error":"Windows did not delete it"}""");
        using var t = Open(road);
        t.Page.Press("network.wifi.known", "edit", NetworkParts.Key("Beta"));
        t.Page.Change("network.wifi.known.random", "daily");
        Assert.Equal("off", t["network.wifi.known.random"].Value.Text);
        Assert.Contains("needs randomMac: off, on or daily", t["network.wifi.known.random"].Reason, StringComparison.OrdinalIgnoreCase);
        t.Page.Change("network.wifi.known.metered", "off");
        Assert.Equal("""netwifi.set {"profile":"Beta","iface":"{0}","metered":false}""", road.Last("netwifi.set"));
        Assert.Equal("Forget", t["network.wifi.known.forget"].Text);
        t.Page.Press("network.wifi.known.forget");
        Assert.Equal("Yes, forget it", t["network.wifi.known.forget"].Text);
        t.Page.Press("network.wifi.known.forget");
        Assert.Equal("Forget", t["network.wifi.known.forget"].Text);
        Assert.Contains("Windows did not delete it", t["network.wifi.known.forget"].Reason, StringComparison.OrdinalIgnoreCase);
        road.Answer("netwifi.forget", _ => { road.Answer("netwifi.known", """{"ok":true,"present":true,"profiles":[]}"""); return """{"ok":true}"""; });
        t.Page.Press("network.wifi.known.forget"); t.Page.Press("network.wifi.known.forget");
        t.AdvanceMs(1000);
        Assert.False(t.Has("network.wifi.known.forget"));
        Assert.Equal("No saved networks", t["network.wifi.known"].Empty);
    }
}
