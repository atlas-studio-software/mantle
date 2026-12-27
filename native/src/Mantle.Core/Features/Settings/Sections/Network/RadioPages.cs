using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("internet")]
public static class HotspotPage
{
    public static PageDef Page => new("hotspot", "Mobile hotspot")
    {
        Order = 50, Icon = "hotspot", Help = "Share this PC's internet",
        Groups =
        [
            new(null,
                new StatusRow("network.hotspot.state", "Mobile hotspot")
                {
                    Keywords = "hotspot tethering share internet", Uris = ["ms-settings:network-mobilehotspot"],
                    Show = _ => new Look
                    {
                        Value = "Not available in Mantle yet", Tone = Tone.Warn,
                        Reason = "Windows only offers the mobile hotspot through its tethering API (NetworkOperatorTetheringManager), which Mantle's helper is not built with yet; nothing here can change it",
                    },
                },
                new StatusRow("network.hotspot.props", "Network name, password and band")
                {
                    Show = _ => new Look { Value = "Read-only", Tone = Tone.Info, Reason = "Shown and changed through the same tethering API, which Mantle cannot reach yet" },
                }),
        ],
    };
}

[PageOf("internet")]
public static class AirplanePage
{
    public static PageDef Page => new("airplane", "Airplane mode")
    {
        Order = 60, Icon = "airplane", Help = "Turn every radio off at once",
        Reads = [Read.Verb("airplane", "netair.get") with { Every = TimeSpan.FromSeconds(5) }, Read.Command("qs", "qs.get") with { Every = TimeSpan.FromSeconds(5) }],
        Groups =
        [
            new(null, new ToggleRow("network.airplane", "Airplane mode")
            {
                Icon = "airplane", Help = "Stops all wireless communication: Wi-Fi, Bluetooth and mobile data", From = "airplane", ReadLead = "Airplane mode",
                Keywords = "flight mode radios off", Uris = ["ms-settings:network-airplanemode"],
                Show = r => new Look { Value = r["airplane"].Yes("airplane"), Disabled = !r["airplane"].Yes("canSet"), Reason = r["airplane"].Yes("canSet") ? null : r["airplane"].Text("reason") },
                Write = Write.Verb("netair.set", v => new() { ["on"] = v.On }, r => r.Value("now"), 8000) with { AgainMs = [800] },
            }),
            new("Wireless devices", One("wifi", "Wi-Fi", "Wi-Fi adapter", "wireless radio"), One("bluetooth", "Bluetooth", "Bluetooth radio", "radio")),
        ],
    };

    static ToggleRow One(string part, string label, string what, string words) => new("network.airplane." + part, label)
    {
        From = "qs", ReadLead = "The radio", SearchLabel = label + " (airplane mode)", Keywords = words, Write = Radio(part, label),
        Show = r => !r["qs"].Has(part) ? Look.Off("The radio could not be read")
            : r["qs"].No(part + ".present") ? new Look { Value = false, Disabled = true, Reason = "This PC has no " + what }
            : Look.Of(r["qs"].Yes(part + ".on")),
    };
}
