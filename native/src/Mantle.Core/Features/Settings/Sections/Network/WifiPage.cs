using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("internet")]
public static class WifiPage
{
    const string JoinSecret = "wifi.join.", HiddenSecret = "wifi.hidden";

    public static PageDef Page => new("wifi", "Wi-Fi")
    {
        Order = 20, Icon = "network", Help = "Networks in range, known networks, properties",
        Reads =
        [
            Read.Command("qs", "qs.get") with { Every = TimeSpan.FromSeconds(5), On = ["net"] },
            Read.Command("nets", "qs.wifi.list") with { Every = TimeSpan.FromSeconds(5) },
            Read.Verb("props", "netwifi.props", 10000) with { On = ["net"] },
            Read.Verb("known", "netwifi.known", 10000),
        ],
        Groups =
        [
            new(null, Radio),
            new("Connected network", [Connected, .. Props("network.wifi.props", r => r["props"].Yes("connected") ? r["props"] : null,
                ("ssid", "Network name (SSID)", p => p.Text("ssid") is { Length: > 0 } s ? s : "(not text)"),
                ("protocol", "Protocol", p => p.Text("protocol")),
                ("security", "Security type", p => Join(p.Text("security"), p.Text("cipher"))),
                ("band", "Network band", p => p.Text("band")),
                ("channel", "Network channel", p => p.Value("channel").ToString()),
                ("speed", "Link speed (receive / transmit)", p => $"{p.Value("rxMbps")} / {p.Value("txMbps")} Mbps"),
                ("signal", "Signal", p => p.Value("signal") + "%"))]),
            new("Available networks", Scan, Networks),
            new("Hidden network", HiddenName, HiddenSecurity, HiddenPassword, HiddenGo),
            new("Manage known networks", Known),
        ],
    };

    static readonly ToggleRow Radio = new("network.wifi", "Wi-Fi")
    {
        Icon = "network", Help = "Reading the radio…", From = "qs", ReadLead = "The Wi-Fi radio", Keywords = "wireless radio on off", Uris = ["ms-settings:network-wifi"],
        Show = r =>
        {
            var w = r["qs"].At("wifi");
            if (!r["qs"].Has("wifi")) return Look.Off("The Wi-Fi radio could not be read");
            if (w.No("present")) return new Look { Value = false, Disabled = true, Help = "", Reason = "This PC has no Wi-Fi adapter" };
            if (w.No("ok")) return new Look { Disabled = true, Reason = w.Text("reason") };
            return new Look { Value = w.Yes("on"), Help = !w.Yes("on") ? "Off" : w.Yes("connected") ? "Connected to " + (w.Text("ssid") is { Length: > 0 } s ? s : "a network") : "On, not connected" };
        },
        Write = NetworkParts.Radio("wifi", "Wi-Fi") with { AgainMs = [900] },
    };

    static readonly StatusRow Connected = new("network.wifi.props", "Connected network")
    {
        SearchLabel = "Wi-Fi properties", Keywords = "ssid band channel protocol link speed ip", From = "props", ReadLead = "The connected network",
        Show = r => r["props"].Yes("connected") ? new Look { Value = "Connected", Tone = Tone.Ok }
            : new Look { Value = "Not connected", Tone = Tone.Info, Info = r["props"].Text("reason") ?? "Wi-Fi is not connected" },
    };

    // ---- networks in range
    static readonly ButtonRow Scan = new("network.wifi.scan", "Look for networks")
    {
        Text = "Refresh", Write = Write.Command("qs.wifi.scan", _ => []) with { Reads = ["nets"] },
        Show = r => new Look { Disabled = r["nets"].Ok && !r["nets"].Yes("on") },
    };

    static string NetKey(Reading n) => "n" + Key(n.Text("hex") is { Length: > 0 } hex ? hex : n.Text("ssid"));
    static Reading? Net(Readings r, string key) => r["nets"].List("networks").FirstOrDefault(n => NetKey(n) == key);
    /// It joins by itself: saved, or without a password.
    static bool Straight(Reading n) => n.Yes("known") || n.Text("action") is "connect" or "open";

    static readonly ListRow Networks = new("network.networks", "Available networks")
    {
        From = "nets", ReadLead = "The networks in range", Keywords = "connect join scan wifi list", Empty = "No networks in range. Press Refresh to look again.",
        Show = r =>
        {
            Secrets.Drop(r, JoinSecret, r.OpenIn("network.networks") is { } open ? JoinSecret + open : null);   // closed, or another one opened
            if (!r["nets"].Yes("on")) return new Look { Items = [], Reason = "Wi-Fi is off, so no networks are listed. Turn it on above." };
            return new Look
            {
                Items = r["nets"].List("networks").Select(n => new ListItem(NetKey(n), n.Yes("hidden") ? "Hidden network" : n.Text("ssid") ?? "")
                {
                    Icon = "network",
                    Help = Join(n.Yes("connected") ? "Connected" : n.Yes("known") ? "Saved" : null, n.Text("security") is { Length: > 0 } s ? s : n.Yes("secure") ? "Secured" : "Open",
                        n.Num("signal") is { } dbm ? "Signal " + dbm + "%" : null),
                    Actions = [n.Yes("connected") ? new("disconnect", "Disconnect")
                        : n.Text("action") is "connect" or "open" or "password" ? new("connect", "Connect") { Tone = Tone.Info, Opens = !Straight(n) }
                        : new("connect", "Connect") { Disabled = true, Reason = n.Text("why") is { Length: > 0 } why ? why : "Mantle cannot join this kind of network (enterprise sign-in)" }],
                    Rows = n.Yes("connected") || Straight(n) || n.Text("action") != "password" ? null : _ => JoinRows(n),
                }).ToArray(),
            };
        },
        Act = (item, action) => new Write((p, _) => action == "disconnect" ? WifiJoin.LeaveAsync(p.Road)
            : Net(p.Readings, item.Key) is not { } n ? Task.FromResult(Answer.No("which network? (its name)"))
            : WifiJoin.SendAsync(p.Road, new(n.Text("ssid"), n.Text("hex")), null)) with { AgainMs = [500] },
    };

    static IEnumerable<RowDef> JoinRows(Reading n)
    {
        var secret = JoinSecret + NetKey(n);
        return
        [
            new StatusRow("network.wifi.join", "Join " + (n.Text("ssid") is { Length: > 0 } s ? s : "this network")) { Show = _ => new Look { Value = n.Text("security") ?? "", Tone = Tone.Info } },
            new TextRow("network.wifi.join.password", "Network password") { Secret = true, From = "nets", Show = r => Secrets.Box(r, secret, "Connect"), Write = Secrets.Hold(secret) },
            new ToggleRow("network.wifi.join.auto", "Connect automatically") { Start = true, Write = Write.Keep() },
            new ButtonRow("network.wifi.join.go", "Join the network")
            {
                Text = "Connect", Tone = Tone.Info, From = "nets",
                Write = new Write((p, _) => WifiJoin.SendAsync(p.Road, new(n.Text("ssid"), n.Text("hex")) { Auto = p.Readings.ValueOf("network.wifi.join.auto") is not { Raw: false } },
                    Secrets.Take(p.Readings, secret))) with { Reads = ["qs", "props", "known"], AgainMs = [500] },
            },
        ];
    }

    // ---- a network that does not say its name
    static readonly TextRow HiddenName = new("network.wifi.hidden.name", "Network name (SSID)") { Placeholder = "Exactly as the router has it", Write = Write.Keep() };
    static readonly ChoiceRow HiddenSecurity = new("network.wifi.hidden.security", "Security")
    {
        Style = ChoiceStyle.Dropdown, Start = "wpa2", Write = Write.Keep(),
        Options = [new("open", "Open"), new("wpa2", "WPA2-Personal"), new("wpa3", "WPA3-Personal"), new("wpa", "WPA-Personal")],
    };
    static readonly TextRow HiddenPassword = new("network.wifi.hidden.password", "Password")
    {
        Secret = true, From = "nets", Show = r => Secrets.Box(r, HiddenSecret, "Connect"), Write = Secrets.Hold(HiddenSecret),
    };
    static readonly ButtonRow HiddenGo = new("network.wifi.hidden", "Connect to a hidden network")
    {
        Help = "For a network that does not broadcast its name", Text = "Connect", Tone = Tone.Info, Keywords = "hidden ssid not broadcasting",
        Write = new Write((p, _) =>
        {
            var password = Secrets.Take(p.Readings, HiddenSecret);
            var security = p.Readings.ValueOf("network.wifi.hidden.security").Text ?? "wpa2";
            return WifiJoin.SendAsync(p.Road, new(p.Readings.ValueOf("network.wifi.hidden.name").Text, null) { Hidden = true, Security = security }, security == "open" ? null : password);
        }) with { Reads = ["nets"], AgainMs = [500] },
    };

    // ---- saved networks
    static readonly ListRow Known = new("network.wifi.known", "Manage known networks")
    {
        From = "known", ReadLead = "The saved networks", Empty = "No saved networks",
        Keywords = "saved forget auto connect metered random hardware address mac", Uris = ["ms-settings:network-wifisettings"],
        Show = r => r["known"].No("present") ? new Look { Items = [], Reason = r["known"].Text("reason") ?? "This PC has no Wi-Fi adapter" } : new Look
        {
            Items = r["known"].List("profiles").OrderByDescending(k => k.Yes("connected")).ThenBy(Name, StringComparer.CurrentCultureIgnoreCase).Select(k => new ListItem(Key(k.Text("profile")), Name(k))
            {
                Icon = "network",
                Help = Join(k.Yes("connected") ? "Connected" : null, k.Text("security"), k.Yes("autoConnect") ? "Connects automatically" : "Connects when you choose",
                    k.Yes("hidden") ? "Hidden" : null, k.Yes("allUsers") ? null : "Only you"),
                Reason = k.No("canEdit") ? k.Text("editWhy") : k.Text("reason"),
                Actions = [new("edit", "Properties") { Opens = true }],
                Rows = now => EditRows(k, now["known"].Text("iface")),
            }).ToArray(),
        },
    };
    static string Name(Reading k) => k.Text("ssid") is { Length: > 0 } s ? s : k.Text("profile") ?? "";

    static IEnumerable<RowDef> EditRows(Reading k, string? iface)
    {
        const string pre = "network.wifi.known.";
        JsonObject Of() => new() { ["profile"] = k.Text("profile"), ["iface"] = iface };
        Look Lock(Look look) => k.No("canEdit") ? look with { Disabled = true, Reason = k.Text("editWhy") } : look;
        Write Set(string key) => Write.Verb("netwifi.set", v => { var a = Of(); a[key] = v.Node; return a; }, r => r.Value("now." + key), 15000);
        return
        [
            new StatusRow(pre + "security", "Security type") { Show = _ => new Look { Value = k.Text("security") is { Length: > 0 } s ? s : None, Tone = Tone.Info, Info = k.Yes("keySaved") ? "A password is saved for it" : null } },
            new ToggleRow(pre + "auto", "Connect automatically when in range") { From = "known", Show = _ => Lock(Look.Of(k.Yes("autoConnect"))), Write = Set("autoConnect") },
            new ToggleRow(pre + "hidden", "Connect even if the network is not broadcasting its name") { From = "known", Show = _ => Lock(Look.Of(k.Yes("hidden"))), Write = Set("hidden") },
            new ChoiceRow(pre + "random", "Random hardware addresses")
            {
                From = "known", Style = ChoiceStyle.Dropdown, Options = [new("off", "Off"), new("on", "On"), new("daily", "Change daily")], Write = Set("randomMac"),
                Show = _ => Lock(new Look { Value = k.Text("randomMac") ?? "off", Info = k.Has("randomMac") ? null : k.Text("randomMacWhy") }),
            },
            new ChoiceRow(pre + "metered", "Metered connection")
            {
                From = "known", Options = [new("on", "Metered"), new("off", "Not metered")],
                Show = _ => Lock(new Look { Info = "Windows does not tell other apps what a saved network's metered setting is, so neither is shown as chosen; pick one to set it" }),
                Write = Write.Verb("netwifi.set", v => { var a = Of(); a["metered"] = v.Text == "on"; return a; }, null, 15000),
            },
            new ButtonRow(pre + "forget", "Forget this network")
            {
                Help = "Deletes its saved password; it will not connect by itself any more", Text = "Forget", Tone = Tone.Bad, From = "known", Show = _ => Lock(new Look()),
                Confirm = new("Yes, forget it", $"Forget {Name(k)}? Press again to confirm."),
                Write = Write.Verb("netwifi.forget", _ => Of(), null, 10000) with { Reads = ["qs", "nets", "props"] },
            },
        ];
    }
}
