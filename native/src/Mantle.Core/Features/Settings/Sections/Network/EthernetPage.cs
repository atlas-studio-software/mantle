using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("internet")]
public static class EthernetPage
{
    public static PageDef Page => new("ethernet", "Ethernet")
    {
        Order = 30, Icon = "ethernet", Help = "Wired connection, IP and DNS",
        Reads = [Adapters with { On = ["net"] }],
        Groups =
        [
            new(null, new StatusRow("network.ethernet", "Ethernet")
            {
                From = "adapters", ReadLead = "The adapters", Keywords = "wired lan cable dns ip assignment", Uris = ["ms-settings:network-ethernet"],
                Show = r =>
                {
                    var eth = Wired(r).ToArray();
                    int up = eth.Count(a => a.Text("status") == "connected");
                    return eth.Length == 0 ? new Look { Value = "No Ethernet adapter", Tone = Tone.Info, Info = "This PC has no wired network adapter turned on or plugged in" }
                        : new Look { Value = $"{eth.Length} wired adapter{(eth.Length == 1 ? "" : "s")}, {up} connected", Tone = up > 0 ? Tone.Ok : Tone.Info };
                },
            }),
            GroupDef.Live("network.ethernet.each", "adapters", r => Wired(r).SelectMany(One), "The adapters"),
        ],
    };

    static IEnumerable<Reading> Wired(Readings r) => r["adapters"].List("adapters").Where(a => a.Text("kind") == "ethernet");

    static IEnumerable<GroupDef> One(Reading a)
    {
        var id = a.Text("adapter") ?? "";
        var pre = "network.ethernet." + Key(id);
        Reading? Now(Readings r) => Wired(r).FirstOrDefault(x => x.Text("adapter") == id);
        yield return new GroupDef(a.Text("name"),
        [
            new StatusRow(pre + ".status", a.Text("description") is { Length: > 0 } d ? d : "Ethernet")
            {
                Show = r => Now(r) is not { } x ? Look.Hide : x.Text("status") == "connected" ? new Look { Value = Join("Connected", Speed(x.Num("speedBps"))), Tone = Tone.Ok }
                    : x.Text("status") == "disabled" ? new Look { Value = "Turned off", Tone = Tone.Warn, Info = "Turn it back on under Advanced network settings" }
                    : new Look { Value = "Not connected (unplugged)", Tone = Tone.Warn },
            },
            new StatusRow(pre + ".metered", "Metered connection")
            {
                Show = _ => new Look { Value = "Read-only", Tone = Tone.Info, Reason = "Mantle cannot mark a wired network as metered: Windows keeps that setting inside its Data Usage service, which has no public way to change it" },
            },
            new StatusRow(pre + ".ipassign", "IP assignment")
            {
                Show = r => Now(r) is not { } x ? Look.Hide : new Look { Value = x.No("addressing.dhcp") ? "Manual" : "Automatic (DHCP)", Tone = Tone.Info, Reason = "Mantle cannot change the IP assignment yet; it shows what Windows uses" },
            },
            .. Dns(pre, id, Now),
        ]);
        yield return new GroupDef("Properties", Props(pre + ".props", Now, ("speed", "Link speed", x => Speed(x.Num("speedBps")))));
    }
}
