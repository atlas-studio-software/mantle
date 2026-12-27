using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("internet")]
public static class NetworkStatusPage
{
    static readonly TimeSpan Pace = TimeSpan.FromSeconds(8);

    public static PageDef Page => new("network", "Status")
    {
        Order = 10, Icon = "network", Help = "Connection, properties and data usage", Replaces = ["network"],
        Reads = [Read.Command("net", "net.get") with { Every = Pace, On = ["net"] }, Adapters with { Every = Pace, On = ["net"] }],
        Groups =
        [
            new("Status", new StatusRow("network.status", "Connection")
            {
                From = "net", ReadLead = "The connection", Show = r => Status(r["net"]),
                SearchLabel = "Network status", Keywords = "connection internet connected", Uris = ["ms-settings:network-status"],
            }),
            new("Properties", [new StatusRow("network.status.props", "Adapter")
            {
                From = "adapters", ReadLead = "The adapters", SearchLabel = "Network properties", Keywords = "ip address gateway dns mac", Uris = ["ms-settings:network"],
                Show = r => Up(r) is { } a ? new Look { Value = $"{a.Text("name")} ({(a.Text("description") is { Length: > 0 } d ? d : Kind(a.Text("kind")))})", Tone = Tone.Info }
                    : new Look { Value = "Not connected", Tone = Tone.Info, Reason = "No adapter is connected, so there are no connection properties" },
            }, .. Props("network.status.props", Up, ("speed", "Link speed", a => Speed(a.Num("speedBps"))))]),
            new("Data usage",
                new ListRow("network.status.usage", "Data usage")
                {
                    From = "adapters", ReadLead = "The adapters", Empty = "No network adapters", Keywords = "traffic bytes sent received", Uris = ["ms-settings:datausage"],
                    Show = r => new Look
                    {
                        Items = r["adapters"].List("adapters").Select(a => new ListItem(Key(a.Text("adapter")), a.Text("name") ?? "")
                        {
                            Icon = "network",
                            Help = (Kind(a.Text("kind")) ?? "Adapter") + " · " + (!a.Yes("enabled") ? "turned off" : a.Num("addressing.bytesIn") is { } n
                                ? $"{Bytes(n)} received · {Bytes(a.Num("addressing.bytesOut"))} sent" : "no traffic counted"),
                        }).ToArray(),
                    },
                },
                new StatusRow("network.status.apps", "Data usage per app (last 30 days)")
                {
                    SearchLabel = "Data usage per app", Keywords = "app usage 30 days",
                    Show = _ => new Look
                    {
                        Value = "Read-only", Tone = Tone.Warn,
                        Reason = "Windows keeps the 30-day data usage per network and per app in its System Resource Usage Monitor, which only Windows itself may read; the traffic above is what each adapter has moved since it was last turned on",
                    },
                }),
        ],
    };

    /// The adapter that carries the connection: one of its kind first.
    static Reading? Up(Readings r)
    {
        var up = r["adapters"].List("adapters").Where(a => a.Text("status") == "connected").ToArray();
        return up.FirstOrDefault(a => r["net"].Text("kind") is not { Length: > 0 } kind || a.Text("kind") == kind) ?? up.FirstOrDefault();
    }

    static Look Status(Reading n)
    {
        var kind = n.Text("kind");
        var via = kind switch
        {
            "wifi" => "Wi-Fi" + (n.Text("wifi.ssid") is { Length: > 0 } s ? " · " + s : ""),
            "ethernet" => "Ethernet",
            "none" => "Not connected",
            _ => $"Connected ({(n.Text("adapter") is { Length: > 0 } a ? a : "another adapter")})",
        };
        var on = kind == "none" ? "" : n.Yes("internet") ? " · Internet" : n.No("internet") ? " · No internet" : "";
        return new Look
        {
            Value = via + on, Tone = n.No("internet") || kind == "none" ? Tone.Warn : Tone.Ok,
            Reason = n.No("internet") ? "Connected, but Windows' own check found no internet through it" : null,
        };
    }
}
