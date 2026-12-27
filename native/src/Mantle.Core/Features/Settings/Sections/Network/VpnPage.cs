using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

/// <summary>VPN and Dial-up: one list of Windows' phone book each (internet.js entriesPage).</summary>
[PageOf("internet")]
public static class VpnPage
{
    const string Policy = "Mantle cannot change this yet: Windows keeps it with its own Settings' VPN policy, which has no public way to change it";

    public static PageDef Page => new("vpn", "VPN")
    {
        Order = 40, Icon = "vpn", Help = "Connect and disconnect VPNs", Reads = [Entries],
        Groups =
        [
            Connections("vpn", "VPN connections", "Add a VPN connection", "No VPN connections are set up on this PC", "vpn connect disconnect", "new vpn", "ms-settings:network-vpn", k => k == "vpn"),
            new("Advanced settings for all VPN connections",
                new StatusRow("network.vpn.metered", "Allow VPN over metered networks") { Keywords = "vpn metered", Show = _ => new Look { Value = "Read-only", Tone = Tone.Info, Reason = Policy } },
                new StatusRow("network.vpn.roaming", "Allow VPN while roaming") { Keywords = "vpn roaming", Show = _ => new Look { Value = "Read-only", Tone = Tone.Info, Reason = Policy } }),
        ],
    };

    internal static Read Entries => Read.Verb("vpn", "netvpn.list") with { Every = TimeSpan.FromSeconds(6) };

    internal static GroupDef Connections(string what, string title, string add, string empty, string words, string? addWords, string uri, Func<string?, bool> mine) => new(title,
        new ListRow($"network.{what}.list", title)
        {
            From = "vpn", ReadLead = "The connections", Empty = empty, Keywords = words, Uris = [uri],
            Show = r => new Look
            {
                Items = r["vpn"].List("entries").Where(e => mine(e.Text("kind"))).Select(e => new ListItem(Key(e.Text("entry")), e.Text("entry") ?? "")
                {
                    Icon = what, Reason = r["vpn"].Text("reason"),
                    Help = Join(e.Yes("connected") ? "Connected" : "Not connected", e.Text("type"), e.Text("server"), e.Yes("allUsers") ? "For everyone" : null),
                    Actions = [e.Yes("connected") ? new("disconnect", "Disconnect") : new("connect", "Connect") { Tone = Tone.Info }],
                }).ToArray(),
            },
            // Windows dials with the sign-in it saved itself: no password passes through here
            Act = (item, action) => Write.Verb("netvpn.connect", (_, _) => new() { ["entry"] = item.Label, ["on"] = action == "connect" }, null, 70000) with { AgainMs = [500] },
        },
        new ButtonRow($"network.{what}.add", add)
        {
            Text = "Add", Keywords = addWords,
            Show = _ => new Look { Disabled = true, Reason = "Adding a connection is not built into Mantle yet; connections added in Windows are listed and dialled here" },
        });
}

[PageOf("internet")]
public static class DialUpPage
{
    public static PageDef Page => new("dialup", "Dial-up")
    {
        Order = 80, Icon = "dialup", Help = "Dial-up and broadband connections", Reads = [VpnPage.Entries],
        Groups =
        [
            VpnPage.Connections("dialup", "Dial-up connections", "Set up a new connection", "No dial-up connections are set up on this PC", "dial up modem pppoe broadband", null,
                "ms-settings:network-dialup", k => k is "dialup" or "broadband" or "other"),
        ],
    };
}
