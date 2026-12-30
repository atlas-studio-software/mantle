using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Bluetooth &amp; devices > Devices. Every device, address and PIN is made up.
public class BluetoothPageTests
{
    const string Paired = "bluetooth.devices", Found = "devices.bluetooth.found", Search = "devices.bluetooth.add", Pin = "devices.bluetooth.pin", Code = "918273";
    const string BudsId = "made-up#02:00:5e:00:00:01", PadId = "made-up#02:00:5e:00:00:02", NewId = "made-up#02:00:5e:00:00:09";
    static readonly string Buds = NetworkParts.Key(BudsId), Pad = NetworkParts.Key(PadId), New = NetworkParts.Key(NewId);

    sealed class Pc
    {
        public bool On = true, Scanning, HasNew = true;
        public HashSet<string> Gone = new();
        public string Metered = "false";
        public readonly FakeRoad Road = new();
        public Pc()
        {
            Road.Answer("qs.get", _ => $$"""{"ok":true,"bluetooth":{"ok":true,"present":true,"on":{{B(On)}} } }""")
                .Answer("bluetooth", a => $$"""{"ok":true,"on":{{B(On = a!["on"]!.GetValue<bool>())}} }""")
                .Answer("qs.bt.list", _ => "{\"ok\":true,\"devices\":[" + string.Join(",", new[]
                {
                    (BudsId, $$"""{"id":"{{BudsId}}","name":"Example buds","kind":"headphones","connected":true,"battery":80,"canConnect":true}"""),
                    (PadId, $$"""{"id":"{{PadId}}","name":"Example pad","kind":"gamepad","connected":false,"canConnect":false,"connectWhy":"It connects itself when you press its button"}"""),
                }.Where(d => !Gone.Contains(d.Item1)).Select(d => d.Item2)) + "]}")
                .Answer("qs.bt.watch", """{"ok":true}""").Answer("btdevices", """{"ok":true}""")
                .Answer("devpair.unpair", a => { Gone.Add(a!["device"]!.ToString()); return """{"ok":true}"""; })
                .Answer("devpair.scan", a => { Scanning = a!["on"]!.GetValue<bool>(); return """{"ok":true}"""; })
                .Answer("devpair.list", _ => $$"""{"ok":true,"scanning":{{B(Scanning)}},"nameless":2,"devices":[{{(HasNew ? $$"""{"device":"{{NewId}}","name":"Example speaker","kind":"speaker","protocol":"le","signal":-50,"canPair":true},{"device":"far","name":"Far away","kind":"","protocol":"bt","signal":-90,"canPair":false}""" : "")}}]}""")
                .Answer("devpair.pair", """{"ok":true,"status":"Paired"}""")
                .Answer("devpair.respond", """{"ok":true}""").Answer("devpair.cancel", """{"ok":true,"cancelled":true,"note":"the pairing was stopped"}""")
                .Answer("devpair.options", _ => $$"""
                    {"ok":true,"options":[{"key":"swiftPair","label":"Show notifications to connect using Swift Pair","type":"toggle","value":true},
                     {"key":"discoveryMode","label":"Bluetooth devices discovery","type":"choice","choices":["default","advanced"],"value":"default","reason":"no value stored, so Windows' default holds"},
                     {"key":"meteredDownload","label":"Download over metered connections","type":"toggle","value":{{Metered}} }]}
                    """)
                .Answer("devpair.setOption", a => new JsonObject { ["ok"] = true, ["value"] = a!["value"]!.DeepClone() }.ToJsonString());
        }
        static string B(bool b) => b ? "true" : "false";
    }
    static PageTest Open(FakeRoad road) => PageTest.Open("devices", BluetoothPage.Page, road);
    static string Sent(FakeRoad road, string name) => road.Last(name)!.Split(' ', 2)[1];

    /// The PIN is in nothing a view, a log or the page's own memory shows.
    static void Clean(PageTest t, string secret = Code)
    {
        foreach (var r in t.Page.View.Cards.SelectMany(c => c.Rows))
        {
            Assert.DoesNotContain(secret, string.Join("|", r.Label, r.Value, r.Help, r.Info, r.Reason, r.Text));
            Assert.All(r.Items, i => Assert.DoesNotContain(secret, string.Join("|", i.Item.Label, i.Item.Value, i.Item.Help, i.Reason, i.Info)));
        }
        Assert.DoesNotContain(secret, string.Join("|", t.Logged));
    }

    [Fact]
    public void The_radio_is_shown_and_switched()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        Assert.Equal((true, "Paired devices can connect"), (t["bluetooth.radio"].Value.On, t["bluetooth.radio"].Help));
        t.Page.Change("bluetooth.radio", false);
        Assert.Equal("""{"on":false}""", Sent(pc.Road, "bluetooth"));
        t.AdvanceMs(800);
        Assert.Equal((false, "Paired devices cannot connect"), (t["bluetooth.radio"].Value.On, t["bluetooth.radio"].Help));
        int n = pc.Road.Count("qs.get");
        t.AdvanceMs(5000);
        Assert.True(pc.Road.Count("qs.get") > n);

        using var no = Open(new Pc().Road.Answer("bluetooth", """{"ok":false,"error":"the radio did not answer"}"""));
        no.Page.Change("bluetooth.radio", false);
        Assert.True(no["bluetooth.radio"].Value.On);
        Assert.Contains("the radio did not answer", no["bluetooth.radio"].Reason);
    }

    [Theory]
    [InlineData("""{"ok":true,"bluetooth":{"present":false} }""", "This PC has no Bluetooth radio")]
    [InlineData("""{"ok":true,"bluetooth":{"ok":false,"reason":"The Bluetooth service is stopped"} }""", "The Bluetooth service is stopped")]
    [InlineData("""{"ok":true}""", "The radio could not be read")]
    public void No_radio_and_a_broken_one_say_so(string qs, string says)
    {
        using var t = Open(new Pc().Road.Answer("qs.get", qs));
        Assert.Equal((true, says), (t["bluetooth.radio"].Disabled, t["bluetooth.radio"].Reason));
    }

    [Fact]
    public void Paired_devices_show_kind_state_and_battery_and_follow_the_push()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        Assert.Equal(["Headphones · Connected · Battery 80%", "Gamepad · Not connected"], t[Paired].Items.Select(i => i.Item.Help));
        Assert.All(t[Paired].Items, i => Assert.DoesNotContain("5e", i.Item.Key + i.Id));
        var a = t.ItemOf(Paired, Pad).Actions;
        Assert.Equal(("Connect", true, "It connects itself when you press its button"), (a[0].Text, a[0].Disabled, a[0].Reason));
        Assert.Equal("Disconnect", t.ItemOf(Paired, Buds).Actions[0].Text);
        pc.Gone.Add(PadId);
        pc.Road.Push("qs.btdevices");
        Assert.Equal(["Example buds"], t[Paired].Items.Select(i => i.Item.Label));
        int leases = pc.Road.Count("qs.bt.watch");
        t.AdvanceMs(30000);
        Assert.Equal(leases + 1, pc.Road.Count("qs.bt.watch"));
        Assert.Equal("""{"on":true}""", Sent(pc.Road, "qs.bt.watch"));
        pc.Gone.Add(BudsId);
        pc.Road.Push("qs.btdevices");
        Assert.Equal("No paired devices", t[Paired].Empty);
    }

    [Fact]
    public void A_device_is_disconnected_and_a_refusal_stands_on_it()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "disconnect", Buds);
        Assert.Equal($$"""{"op":"disconnect","device":"{{BudsId}}"}""", Sent(pc.Road, "btdevices"));
        pc.Road.Answer("btdevices", """{"ok":false,"error":"it is out of range"}""");
        t.Page.Press(Paired, "disconnect", Buds);
        Assert.Contains("it is out of range", t.ItemOf(Paired, Buds).Reason);
        t.Page.Press(Paired, "connect", Pad);   // disabled
        Assert.Equal(2, pc.Road.Count("btdevices"));
    }

    [Fact]
    public void A_test_run_never_connects_a_device()
    {
        var pc = new Pc(); pc.Road.Test = true;
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "disconnect", Buds);
        Assert.Equal(0, pc.Road.Count("btdevices"));
        Assert.NotNull(t.ItemOf(Paired, Buds).Info);
    }

    [Fact]
    public void Remove_needs_a_second_press()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "remove", Buds);
        Assert.Equal(0, pc.Road.Count("devpair.unpair"));
        Assert.Contains("Remove this device? It has to be paired again to use it.", t.ItemOf(Paired, Buds).Reason);
        t.Page.Press(Paired, "remove", Buds);
        Assert.Equal($$"""{"device":"{{BudsId}}"}""", Sent(pc.Road, "devpair.unpair"));
        t.AdvanceMs(400);
        Assert.Equal(["Example pad"], t[Paired].Items.Select(i => i.Item.Label));
    }

    [Fact]
    public void Leaving_the_page_ends_a_search()
    {
        var pc = new Pc();
        var t = Open(pc.Road);
        t.Page.Hide(); Assert.Equal(0, pc.Road.Count("devpair.scan"));
        t.Page.Show(); t.Page.Press(Search);
        t.Page.Hide(); Assert.Equal("""{"on":false,"leaseMs":30000}""", Sent(pc.Road, "devpair.scan"));
        t.Page.Show(); t.Page.Press(Search);
        t.Dispose(); Assert.Equal((4, """{"on":false,"leaseMs":30000}"""), (pc.Road.Count("devpair.scan"), Sent(pc.Road, "devpair.scan")));
    }

    [Fact]
    public void A_search_is_told_to_stop_exactly_once_however_the_page_is_left()
    {
        const string stop = """{"on":false,"leaseMs":30000}""";
        // left, opened and left again before the list is read again: one stop
        var pc = new Pc();
        var t = Open(pc.Road);
        t.Page.Press(Search);
        pc.Road.Hold("devpair.list");
        t.Page.Hide(); t.Page.Show(); t.Page.Hide(); t.Dispose();
        Assert.Equal((2, stop), (pc.Road.Count("devpair.scan"), Sent(pc.Road, "devpair.scan")));

        // left while the search is still being started: it is stopped too, and its late answer starts nothing
        pc = new Pc();
        t = Open(pc.Road);
        var late = pc.Road.Hold("devpair.scan");
        t.Page.Press(Search);
        t.Page.Hide();
        Assert.Equal((2, stop), (pc.Road.Count("devpair.scan"), Sent(pc.Road, "devpair.scan")));
        late.Reply("""{"ok":true}""");
        t.Page.Hide(); t.Dispose();
        Assert.Equal(2, pc.Road.Count("devpair.scan"));

        // a search that was refused has nothing to stop
        pc = new Pc();
        t = Open(pc.Road);
        pc.Road.Answer("devpair.scan", """{"ok":false,"reason":"Bluetooth is off"}""");
        t.Page.Press(Search);
        t.Page.Hide(); t.Dispose();
        Assert.Equal(1, pc.Road.Count("devpair.scan"));
    }

    [Fact]
    public void A_search_lists_what_it_finds_strongest_first_and_can_be_stopped()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        Assert.Equal((0, "Nothing found yet", "Search"), (t[Found].Items.Count, t[Found].Info, t[Search].Text));
        t.Page.Press(Search);
        Assert.Equal("""{"on":true,"leaseMs":30000}""", Sent(pc.Road, "devpair.scan"));
        Assert.Equal(("Stop", "Searching for about 30 seconds"), (t[Search].Text, t[Search].Info));
        Assert.Equal(["Speaker · Bluetooth LE · Signal -50 dBm", "Device · Bluetooth · Signal -90 dBm"], t[Found].Items.Select(i => i.Item.Help));
        Assert.Equal((New, false, true), (t[Found].Items[0].Item.Key, t[Found].Items[0].Actions[0].Disabled, t[Found].Items[1].Actions[0].Disabled));
        Assert.Contains("cannot be paired right now", t[Found].Items[1].Reason);
        pc.HasNew = false; pc.Road.Push("devpair", """{"kind":"removed"}""");
        Assert.Equal("Searching… (put the device in pairing mode)", t[Found].Info);
        t.Page.Press(Search);
        Assert.Equal("""{"on":false,"leaseMs":30000}""", Sent(pc.Road, "devpair.scan"));
        Assert.Equal("Search", t[Search].Text);
        Assert.Equal("Nothing found. Press Search with the device in pairing mode. (2 nameless devices hidden, as Windows hides them)", t[Found].Info);
    }

    [Fact]
    public void A_search_that_will_not_start_says_why()
    {
        using var t = Open(new Pc().Road.Answer("devpair.scan", """{"ok":false,"error":"Bluetooth is off"}"""));
        t.Page.Press(Search);
        Assert.Contains("Bluetooth is off", t[Search].Reason);
        Assert.Equal("Search", t[Search].Text);
    }

    [Fact]
    public void Pairing_without_a_question_takes_the_device_off_the_list()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        t.Page.Press(Search);
        t.Page.Press(Found, "pair", New);
        Assert.Equal($$"""{"device":"{{NewId}}"}""", Sent(pc.Road, "devpair.pair"));
        Assert.Equal(["Far away"], t[Found].Items.Select(i => i.Item.Label));
        Assert.True(pc.Road.Count("qs.bt.list") > 1);

        pc = new Pc(); pc.Road.Answer("devpair.pair", """{"ok":true,"status":"Failed","reason":"The device said no"}""");
        using var no = Open(pc.Road);
        no.Page.Press(Search);
        no.Page.Press(Found, "pair", New);
        Assert.Contains("The device said no", no.ItemOf(Found, New).Reason);
    }

    static (Pc, PageTest, FakeRoad.Late) Asking(string box)
    {
        var pc = new Pc();
        var late = pc.Road.Hold("devpair.pair");
        var t = Open(pc.Road);
        t.Page.Press(Search);
        t.Page.Press(Found, "pair", New);
        Assert.Equal("Pairing…", t.ItemOf(Found, New).Actions[0].Text);
        Assert.False(t.Has(Pin) || t.Has(Pin + ".no"));
        pc.Road.Push("devpair", box);
        return (pc, t, late);
    }

    [Theory]
    [InlineData(true, "yes")]
    [InlineData(false, "no")]
    public void A_pin_is_compared(bool accept, string button)
    {
        var (pc, t, late) = Asking("{\"kind\":\"confirm\",\"session\":\"s1\",\"how\":\"confirmPinMatch\",\"pin\":\"" + Code + "\"}");
        using var _ = t;
        Assert.Equal(("Does this PIN match the one on the device?", Code), (t[Pin].Label, t[Pin].Value.ToString()));
        Assert.Equal(("Yes, pair", "No"), (t[Pin + ".yes"].Text, t[Pin + ".no"].Text));
        t.Page.Press(Pin + "." + button);
        Assert.Equal($$"""{"session":"s1","accept":{{(accept ? "true" : "false")}}}""", Sent(pc.Road, "devpair.respond"));
        Assert.False(t.Has(Pin));
        Clean(t);
        late.Reply(accept ? """{"ok":true,"status":"Paired"}""" : """{"ok":false,"cancelled":true}""");
        Assert.Equal(!accept, t[Found].Items.Any(i => i.Item.Key == New));
        Clean(t);
    }

    [Fact]
    public void A_typed_pin_is_sent_once_and_kept_nowhere()
    {
        var (pc, t, late) = Asking("""{"kind":"confirm","session":"s1","how":"providePin"}""");
        using var _ = t;
        Assert.True(((TextRow)t[Pin].Def).Secret);
        Assert.Equal("Type the PIN the device shows (often 0000 or 1234)", t[Pin].Label);
        t.Page.Change(Pin, Code);
        Assert.Equal("", t[Pin].Value.ToString());
        Assert.NotNull(t[Pin].Info);
        Clean(t);
        pc.Road.Answer("devpair.respond", """{"ok":false,"error":"the pairing is over"}""");
        t.Page.Press(Pin + ".yes");
        Assert.Equal($$"""{"session":"s1","accept":true,"pin":"{{Code}}"}""", Sent(pc.Road, "devpair.respond"));
        Assert.Contains("the pairing is over", t[Pin + ".yes"].Reason);
        Clean(t);
        t.Page.Press(Pin + ".yes");   // the first press used it up
        Assert.Equal("""{"session":"s1","accept":true,"pin":""}""", Sent(pc.Road, "devpair.respond"));
        t.Page.Change(Pin, Code);
        pc.Road.Push("devpair", """{"kind":"ended","session":"s1"}""");
        late.Reply("""{"ok":false,"error":"the device did not take the PIN"}""");
        Assert.False(t.Has(Pin));
        Assert.Contains("the device did not take the PIN", t.ItemOf(Found, New).Reason);
        Clean(t);
        t.Page.Press(Found, "pair", New);
        pc.Road.Push("devpair", """{"kind":"confirm","session":"s2","how":"providePin"}""");
        Assert.Null(t[Pin].Info);   // the one typed for the pairing before is gone
        t.Page.Press(Pin + ".yes");
        Assert.Equal("""{"session":"s2","accept":true,"pin":""}""", Sent(pc.Road, "devpair.respond"));
    }

    [Fact]
    public void A_pin_to_type_on_the_device_is_shown_and_can_be_stopped()
    {
        var (pc, t, late) = Asking("{\"kind\":\"confirm\",\"session\":\"s1\",\"how\":\"displayPin\",\"pin\":\"" + Code + "\"}");
        using var _ = t;
        Assert.Equal(("Type this PIN on the device, then press Enter there", Code), (t[Pin].Label, t[Pin].Value.ToString()));
        Assert.False(t.Has(Pin + ".yes"));
        t.Page.Press(Pin + ".no");
        Assert.Equal("""{"session":"s1"}""", Sent(pc.Road, "devpair.cancel"));
        Assert.False(t.Has(Pin + ".no"));
        late.Reply("""{"ok":false,"error":"the pairing was stopped"}""");
        Clean(t);
    }

    [Fact]
    public void Consent_a_kind_mantle_cannot_do_and_a_timeout()
    {
        var (pc, t, late) = Asking("""{"kind":"confirm","session":"s1","how":"confirmOnly"}""");
        using var _ = t;
        Assert.Equal(("Pair with this device?", "Pair", "Cancel"), (t[Pin].Label, t[Pin + ".yes"].Text, t[Pin + ".no"].Text));
        pc.Road.Push("devpair", """{"kind":"confirm","session":"s1","how":"other","needsAnswer":false,"reason":"It wants a smart card"}""");
        Assert.Equal(("Windows asked for a kind of pairing Mantle cannot do", "It wants a smart card"), (t[Pin].Label, t[Pin].Info));
        Assert.False(t.Has(Pin + ".yes"));
        pc.Road.Push("devpair", """{"kind":"timeout","session":"s1"}""");
        Assert.False(t.Has(Pin));
        late.Reply("""{"ok":false,"error":"no answer in time"}""");
        pc.Scanning = false; pc.Road.Push("devpair", """{"kind":"stopped"}""");
        Assert.Equal("The device did not answer in time, so it was not paired", t[Search].Info);
        t.Page.Press(Search); t.Page.Press(Search);
        Assert.DoesNotContain("in time", t[Search].Info ?? "");
    }

    [Fact]
    public void Device_settings_are_read_and_written()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        const string pre = "devices.bluetooth.";
        Assert.Equal((true, "default", false), (t[pre + "swiftPair"].Value.On, t[pre + "discoveryMode"].Value.ToString(), t[pre + "meteredDownload"].Value.On));
        Assert.Equal((null, "no value stored, so Windows' default holds", false), (t[pre + "discoveryMode"].Reason, t[pre + "discoveryMode"].Info, t[pre + "discoveryMode"].Disabled));
        Assert.Equal(["Default", "Advanced"], t[pre + "discoveryMode"].Options.Select(o => o.Label));
        t.Page.Change(pre + "swiftPair", false);
        Assert.Equal("""{"key":"swiftPair","value":false}""", Sent(pc.Road, "devpair.setOption"));
        t.Page.Change(pre + "discoveryMode", "advanced");
        Assert.Equal("""{"key":"discoveryMode","value":"advanced"}""", Sent(pc.Road, "devpair.setOption"));
    }

    [Fact]
    public void Metered_downloads_ask_windows_once()
    {
        var pc = new Pc();
        pc.Road.Answer("devpair.setOption", """{"ok":false,"needsAdmin":true,"error":"needs administrator","elevate":{"action":"devpair.meteredDownload","args":{"on":true} } }""")
            .Answer("devpair.meteredDownload", _ => { pc.Metered = "true"; return """{"ok":true}"""; });
        using var t = Open(pc.Road);
        const string row = "devices.bluetooth.meteredDownload";
        Assert.True(t[row].Shield);
        t.Page.Change(row, true);
        Assert.Equal((1, """{"on":true}"""), (pc.Road.Count("devpair.meteredDownload"), Sent(pc.Road, "devpair.meteredDownload")));
        Assert.True(t[row].Value.On);

        var no = new Pc();
        no.Road.Answer("devpair.setOption", """{"ok":false,"needsAdmin":true,"elevate":{"action":"devpair.meteredDownload","args":{"on":true} } }""").Answer("devpair.meteredDownload", """{"ok":false,"cancelled":true}""");
        using var n = Open(no.Road);
        n.Page.Change(row, true);
        Assert.Equal((false, 1), (n[row].Value.On, no.Road.Count("devpair.meteredDownload")));
    }

    [Fact]
    public void Options_that_failed_say_so_on_their_own_row_or_once()
    {
        using var one = Open(new Pc().Road.Answer("devpair.options", """{"ok":false,"error":"one failed","options":[{"key":"swiftPair","label":"Swift","reason":"access denied"},{"key":"meteredDownload","label":"Metered","value":true}]}"""));
        Assert.Equal((true, "access denied"), (one["devices.bluetooth.swiftPair"].Disabled, one["devices.bluetooth.swiftPair"].Reason));
        Assert.True(one["devices.bluetooth.meteredDownload"].Value.On);
        Assert.False(one.Has("devices.bluetooth.discoveryMode"));
        using var all = Open(new Pc().Road.Answer("devpair.options", """{"ok":false,"error":"no answer"}"""));
        Assert.StartsWith("These settings could not be read: no answer", all["devices.bluetooth.swiftPair"].Reason);
        Assert.False(all.Has("devices.bluetooth.meteredDownload"));
    }

    [Fact]
    public void The_radio_waits_and_says_why_it_could_not_be_read()
    {
        var pc = new Pc();
        var late = pc.Road.Hold("qs.get");
        using var t = Open(pc.Road);
        Assert.Equal(("Reading the radio…", true), (t["bluetooth.radio"].Help, t["bluetooth.radio"].Waiting || t["bluetooth.radio"].Disabled));
        late.Reply("""{"ok":false,"error":"the helper is not answering"}""");
        Assert.True(t["bluetooth.radio"].Disabled);
        Assert.StartsWith("The radio could not be read: the helper is not answering", t["bluetooth.radio"].Reason);
        Assert.Equal(2, t[Paired].Items.Count);   // the paired devices were read all the same
    }

    [Fact]
    public void A_switched_radio_reads_the_paired_devices_again_a_moment_later_and_a_refused_one_does_not()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        t.Page.Change("bluetooth.radio", false);
        int before = pc.Road.Count("qs.bt.list");
        t.AdvanceMs(799);
        Assert.Equal(before, pc.Road.Count("qs.bt.list"));
        t.AdvanceMs(1);
        Assert.Equal(before + 1, pc.Road.Count("qs.bt.list"));

        var no = new Pc(); no.Road.Answer("bluetooth", """{"ok":false,"error":"the radio did not answer"}""");
        using var n = Open(no.Road);
        n.Page.Change("bluetooth.radio", false);
        before = no.Road.Count("qs.bt.list");
        n.AdvanceMs(2000);
        Assert.Equal(before, no.Road.Count("qs.bt.list"));
    }

    [Fact]
    public void The_paired_devices_wait_fail_or_are_none_in_words()
    {
        var pc = new Pc();
        var late = pc.Road.Hold("qs.bt.list");
        using var t = Open(pc.Road);
        Assert.Contains("Reading the paired devices…", Said(t[Paired]));
        late.Reply("""{"ok":false,"error":"the helper is not answering"}""");
        Assert.StartsWith("The paired devices could not be read: the helper is not answering", t[Paired].Reason);

        using var none = Open(new Pc().Road.Answer("qs.bt.list", """{"ok":true,"devices":[]}"""));
        Assert.Equal(("No paired devices", 0, null), (none[Paired].Empty, none[Paired].Items.Count, none[Paired].Reason));
    }

    [Fact]
    public void A_paired_device_without_a_name_kind_or_connection_is_still_told_apart()
    {
        using var t = Open(new Pc().Road.Answer("qs.bt.list", """
            {"ok":true,"devices":[{"id":"a","name":"","kind":"","connected":false,"battery":55,"canConnect":false,"connectWhy":""},
             {"id":"b","name":"Example keyboard","kind":"keyboard","connected":true,"canConnect":false}]}
            """));
        var (a, b) = (t[Paired].Items[0], t[Paired].Items[1]);
        Assert.Equal(("Unnamed device", "Device · Not connected"), (a.Item.Label, a.Item.Help));   // an old battery level says nothing while it is away
        Assert.Equal(("Connect", true, "Windows connects this device itself when it is used"), (a.Actions[0].Text, a.Actions[0].Disabled, a.Actions[0].Reason));
        Assert.Equal(("Keyboard · Connected", "Connected", true), (b.Item.Help, b.Actions[0].Text, b.Actions[0].Disabled));
    }

    [Fact]
    public void A_device_is_connected_through_its_own_button()
    {
        var on = false;
        var pc = new Pc();
        pc.Road.Answer("qs.bt.list", _ => "{\"ok\":true,\"devices\":[{\"id\":\"" + BudsId + "\",\"name\":\"Example buds\",\"kind\":\"headphones\",\"connected\":" + (on ? "true" : "false") + ",\"canConnect\":true}]}");
        var late = pc.Road.Hold("btdevices");
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "connect", Buds);
        Assert.Equal((true, true), (t.ItemOf(Paired, Buds).Busy, t.ItemOf(Paired, Buds).Actions[0].Disabled));   // not a second time while it runs
        on = true;
        late.Reply("""{"ok":true}""");
        Assert.Equal($$"""{"op":"connect","device":"{{BudsId}}"}""", Sent(pc.Road, "btdevices"));
        Assert.Equal(("Headphones · Connected", "Disconnect"), (t.ItemOf(Paired, Buds).Item.Help, t.ItemOf(Paired, Buds).Actions[0].Text));
    }

    [Fact]
    public void A_test_run_says_which_way_it_would_have_switched_a_device()
    {
        var pc = new Pc(); pc.Road.Test = true;
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "disconnect", Buds);
        Assert.Contains("Test run, nothing changed: Mantle would disconnect this device through its audio driver", t.ItemOf(Paired, Buds).Reason + "|" + t.ItemOf(Paired, Buds).Info);
        Assert.Equal(0, pc.Road.Count("btdevices"));
    }

    [Fact]
    public void The_question_before_a_removal_is_dropped_by_another_press_and_a_refusal_stands_on_the_device()
    {
        var pc = new Pc(); pc.Road.Answer("devpair.unpair", """{"ok":false,"error":"Windows is still using this device"}""");
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "remove", Buds);
        Assert.Contains("Remove this device? It has to be paired again to use it.", t.ItemOf(Paired, Buds).Reason);
        t.Page.Press(Paired, "disconnect", Buds);
        Assert.DoesNotContain("Remove this device?", t.ItemOf(Paired, Buds).Reason ?? "");
        Assert.Equal(0, pc.Road.Count("devpair.unpair"));
        t.Page.Press(Paired, "remove", Buds);   // asks again from the start
        Assert.Equal(0, pc.Road.Count("devpair.unpair"));
        t.Page.Press(Paired, "remove", Buds);
        Assert.Equal($$"""{"device":"{{BudsId}}"}""", Sent(pc.Road, "devpair.unpair"));
        Assert.Contains("Windows is still using this device", t.ItemOf(Paired, Buds).Reason);
        int lists = pc.Road.Count("qs.bt.list");
        t.AdvanceMs(1000);
        Assert.Equal(lists, pc.Road.Count("qs.bt.list"));
    }

    [Fact]
    public void A_removed_device_goes_and_the_list_is_read_again_a_moment_later()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        t.Page.Press(Paired, "remove", Buds); t.Page.Press(Paired, "remove", Buds);
        Assert.Equal(["Example pad"], t[Paired].Items.Select(i => i.Item.Label));
        int lists = pc.Road.Count("qs.bt.list");
        t.AdvanceMs(400);
        Assert.Equal(lists + 1, pc.Road.Count("qs.bt.list"));
    }

    [Theory]
    [InlineData("Bluetooth is off, so no device can be found: turn it on first")]
    [InlineData("this machine has no Bluetooth radio")]
    public void A_search_windows_refuses_stays_a_search_button_with_the_reason(string why)
    {
        var pc = new Pc(); pc.Road.Answer("devpair.scan", new JsonObject { ["ok"] = false, ["error"] = why }.ToJsonString());
        using var t = Open(pc.Road);
        t.Page.Press(Search);
        Assert.Equal("Search", t[Search].Text); Assert.Equal(why, t[Search].Reason, ignoreCase: true);
        Assert.Empty(t[Found].Items);
    }

    [Theory]
    [InlineData(0, "Nothing found. Press Search with the device in pairing mode.")]
    [InlineData(1, "Nothing found. Press Search with the device in pairing mode. (1 nameless device hidden, as Windows hides them)")]
    [InlineData(3, "Nothing found. Press Search with the device in pairing mode. (3 nameless devices hidden, as Windows hides them)")]
    public void A_search_without_a_result_says_so_and_why_it_ended(int nameless, string says)
    {
        var over = false;
        var pc = new Pc();
        pc.Road.Answer("devpair.list", _ => over ? "{\"ok\":true,\"scanning\":false,\"nameless\":" + nameless + ",\"reason\":\"the scan lapsed: nothing renewed it for 30 s\",\"devices\":[]}"
            : "{\"ok\":true,\"scanning\":" + (pc.Scanning ? "true" : "false") + ",\"nameless\":0,\"devices\":[]}");
        using var t = Open(pc.Road);
        Assert.Equal("Nothing found yet", t[Found].Info);
        t.Page.Press(Search);
        Assert.Equal(("Stop", "Searching for about 30 seconds", "Searching… (put the device in pairing mode)"), (t[Search].Text, t[Search].Info, t[Found].Info));
        over = true; pc.Road.Push("devpair", """{"kind":"stopped"}""");
        Assert.Equal(("Search", says), (t[Search].Text, t[Found].Info));
        Assert.Contains("the scan lapsed", t[Search].Info);
    }

    [Fact]
    public void Found_devices_that_could_not_be_read_say_why()
    {
        var pc = new Pc(); pc.Road.Answer("devpair.list", """{"ok":false,"error":"the search broke off"}""");
        using var t = Open(pc.Road);
        Assert.StartsWith("The devices found could not be read: the search broke off", t[Found].Reason);
        Assert.Empty(t[Found].Items);
    }

    [Fact]
    public void While_one_device_pairs_the_others_wait()
    {
        var pc = new Pc();
        pc.Road.Answer("devpair.list", _ => "{\"ok\":true,\"scanning\":" + (pc.Scanning ? "true" : "false") + ",\"devices\":[{\"device\":\"" + NewId + "\",\"name\":\"Example speaker\",\"signal\":-50,\"canPair\":true},{\"device\":\"second\",\"name\":\"Example lamp\",\"signal\":-60,\"canPair\":true}]}");
        var late = pc.Road.Hold("devpair.pair");
        using var t = Open(pc.Road);
        t.Page.Press(Search);
        var second = NetworkParts.Key("second");
        Assert.False(t.ItemOf(Found, second).Actions[0].Disabled);
        t.Page.Press(Found, "pair", New);
        Assert.Equal(("Pair", true), (t.ItemOf(Found, second).Actions[0].Text, t.ItemOf(Found, second).Actions[0].Disabled));
        t.Page.Press(Found, "pair", second);
        Assert.Equal(1, pc.Road.Count("devpair.pair"));
        late.Reply("""{"ok":true,"status":"NotReadyToPair","words":"the device is not ready to pair: put it in pairing mode and try again"}""");
        Assert.Equal(("Pair", false), (t.ItemOf(Found, second).Actions[0].Text, t.ItemOf(Found, second).Actions[0].Disabled));
        Assert.Contains("not ready to pair: put it in pairing mode and try again", t.ItemOf(Found, New).Reason);
        Assert.Null(t.ItemOf(Found, second).Reason);
    }

    [Theory]
    [InlineData("""{"ok":true,"status":"AlreadyPaired"}""", null)]
    [InlineData("""{"ok":false,"error":"the check failed (a wrong PIN, or the codes did not match)"}""", "the check failed (a wrong PIN, or the codes did not match)")]
    [InlineData("""{"ok":false,"error":"the device is paired with something else"}""", "the device is paired with something else")]
    [InlineData("""{"ok":false,"error":"the pairing was cancelled"}""", "the pairing was cancelled")]
    [InlineData("""{"ok":false,"error":"Windows is already pairing this device"}""", "Windows is already pairing this device")]
    [InlineData("""{"ok":true,"status":"ConnectionRejected"}""", "ConnectionRejected")]
    public void How_a_pairing_ended_is_said_on_that_device(string answer, string? says)
    {
        var pc = new Pc(); pc.Road.Answer("devpair.pair", answer);
        using var t = Open(pc.Road);
        t.Page.Press(Search);
        t.Page.Press(Found, "pair", New);
        if (says == null) { Assert.Equal(["Far away"], t[Found].Items.Select(i => i.Item.Label)); return; }
        Assert.Contains(says, t.ItemOf(Found, New).Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("Pair", false), (t.ItemOf(Found, New).Actions[0].Text, t.ItemOf(Found, New).Actions[0].Disabled));
        pc.Road.Push("devpair", """{"kind":"signal"}""");   // the list is read again; the reason stays with the device
        Assert.Contains(says, t.ItemOf(Found, New).Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_pin_question_names_its_two_answers_and_a_missing_pin_says_so()
    {
        var (pc, t, late) = Asking("""{"kind":"confirm","session":"s1","how":"confirmPinMatch"}""");
        using var _ = t;
        Assert.Equal(("Does this PIN match the one on the device?", "(no PIN came back)"), (t[Pin].Label, t[Pin].Value.ToString()));
        Assert.Equal(("It matches", "Yes, pair"), (t[Pin + ".yes"].Label, t[Pin + ".yes"].Text));
        Assert.Equal(("It does not match", "No"), (t[Pin + ".no"].Label, t[Pin + ".no"].Text));
        late.Reply("""{"ok":true,"status":"Paired"}""");
    }

    [Theory]
    [InlineData("displayPin", ".no", "devpair.cancel", """{"session":"s1"}""")]
    [InlineData("confirmOnly", ".yes", "devpair.respond", """{"session":"s1","accept":true}""")]
    [InlineData("confirmOnly", ".no", "devpair.respond", """{"session":"s1","accept":false}""")]
    public void An_answer_that_was_not_taken_leaves_the_question_with_the_reason(string how, string button, string verb, string sent)
    {
        var pc = new Pc(); pc.Road.Answer(verb, """{"ok":false,"error":"the pairing had just ended"}""");
        pc.Road.Hold("devpair.pair");
        using var t = Open(pc.Road);
        t.Page.Press(Search); t.Page.Press(Found, "pair", New);
        pc.Road.Push("devpair", new JsonObject { ["kind"] = "confirm", ["session"] = "s1", ["how"] = how }.ToJsonString());
        Assert.Equal("Stop pairing", t[Pin + ".no"].Label);
        if (how == "confirmOnly") Assert.Equal("Allow it", t[Pin + ".yes"].Label);
        t.Page.Press(Pin + button);
        Assert.Equal(sent, Sent(pc.Road, verb));
        Assert.True(t.Has(Pin));
        Assert.Contains("the pairing had just ended", t[Pin + button].Reason, StringComparison.OrdinalIgnoreCase);
        pc.Road.Answer(verb, """{"ok":true}""");
        t.Page.Press(Pin + button);
        Assert.False(t.Has(Pin));
    }

    [Fact]
    public void A_pin_that_is_not_typed_after_all_is_answered_with_a_no()
    {
        var (pc, t, late) = Asking("""{"kind":"confirm","session":"s1","how":"providePin"}""");
        using var _ = t;
        Assert.Equal(("Type the PIN the device shows (often 0000 or 1234)", "Send the PIN", "Stop pairing", "Cancel"), (t[Pin].Label, t[Pin + ".yes"].Label, t[Pin + ".no"].Label, t[Pin + ".no"].Text));
        t.Page.Press(Pin + ".no");
        Assert.Equal("""{"session":"s1","accept":false}""", Sent(pc.Road, "devpair.respond"));
        Assert.False(t.Has(Pin));
        late.Reply("""{"ok":false,"error":"the pairing was cancelled"}""");
        Assert.Contains("the pairing was cancelled", t.ItemOf(Found, New).Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_device_settings_take_windows_own_label_and_say_when_there_are_none()
    {
        const string swift = "devices.bluetooth.swiftPair", metered = "devices.bluetooth.meteredDownload";
        using var t = Open(new Pc().Road.Answer("devpair.options", """{"ok":true,"options":[{"key":"swiftPair","label":"Another label","help":"Another help","type":"toggle","reason":"the value could not be opened"}]}"""));
        Assert.Equal(("Another label", "Another help", true), (t[swift].Label, t[swift].Help, t[swift].Disabled)); Assert.Equal("the value could not be opened", t[swift].Reason, ignoreCase: true);
        Assert.False(t.Has(metered));
        using var none = Open(new Pc().Road.Answer("devpair.options", """{"ok":true,"options":[]}"""));
        Assert.Equal((true, "Windows offered no Bluetooth settings to read"), (none[swift].Disabled, none[swift].Info));
        Assert.False(none.Has(metered));
        using var all = Open(new Pc().Road);
        Assert.Equal((true, "change whether devices download their software over metered connections"), (all[metered].Shield, all[metered].Def.Write!.Admin));
    }

    [Fact]
    public void Coming_back_to_the_page_reads_the_radio_the_devices_and_the_settings_together()
    {
        var pc = new Pc();
        using var t = Open(pc.Road);
        var reads = new[] { "qs.get", "qs.bt.list", "devpair.options" };
        var before = reads.Select(pc.Road.Count).ToArray();
        t.Page.Hide(); t.Page.Show();
        Assert.All(reads.Zip(before), x => Assert.True(pc.Road.Count(x.First) > x.Second, x.First));
    }

    /// All a row says, wherever it says it.
    static string Said(RowView r) => string.Join("|", r.Help, r.Info, r.Reason, r.Empty, r.Value);
}
