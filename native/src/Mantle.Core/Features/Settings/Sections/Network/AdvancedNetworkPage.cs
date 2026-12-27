using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("internet")]
public static class AdvancedNetworkPage
{
    const string Toggle = "turn this network adapter on or off";

    public static PageDef Page => new("advanced", "Advanced network settings")
    {
        Order = 90, Icon = "advanced", Help = "Adapters, DNS, network reset",
        Reads = [Adapters],
        Groups =
        [
            new("Network adapters", new ListRow("network.advanced.adapters", "Network adapters")
            {
                From = "adapters", ReadLead = "The adapters", Empty = "No network adapters", Uris = ["ms-settings:network-advancedsettings"],
                Keywords = "adapter disable enable driver hardware properties dns server",
                Show = r => new Look { Items = r["adapters"].List("adapters").Select(One).ToArray() },
                Act = (item, action) => Write.Elevated("network.setAdapterEnabled", Toggle, (p, _) => new JsonObject
                {
                    ["adapter"] = p.Readings["adapters"].List("adapters").FirstOrDefault(a => Key(a.Text("adapter")) == item.Key)?.Text("adapter"), ["on"] = action == "enable",
                }) with { AgainMs = [1200] },
            }),
            new("More settings", new ButtonRow("network.advanced.reset", "Network reset")
            {
                Help = "Removes and reinstalls every network adapter and sets networking back to how Windows ships it; the PC must restart afterwards",
                Text = "Reset now", Tone = Tone.Bad, Keywords = "reset reinstall adapters",
                Confirm = new("Yes, reset", "Every saved Wi-Fi password, VPN and adapter setting is removed. Press again to confirm."),
                Write = Write.Elevated("system.networkReset", "reset every network adapter", _ => []),
            }),
        ],
    };

    static ListItem One(Reading a)
    {
        var id = a.Text("adapter") ?? "";
        var on = a.Yes("enabled");
        const string pre = "network.advanced.adapter";
        Reading? Now(Readings r) => r["adapters"].List("adapters").FirstOrDefault(x => x.Text("adapter") == id);
        return new(Key(id), a.Text("name") ?? "")
        {
            Icon = "network",
            Help = Join(a.Text("description"), a.Text("status") switch { "connected" => "Connected", "disabled" => "Turned off", _ => "Not connected" }, Speed(a.Num("speedBps"))),
            Actions = [new("details", "Details") { Opens = true }, a.Yes("canToggle")
                ? new(on ? "disable" : "enable", on ? "Disable" : "Enable") { Admin = Toggle }
                : new("enable", on ? "Disable" : "Enable") { Disabled = true, Reason = a.Text("toggleWhy") }],
            Rows = _ => [.. Props(pre + ".props", Now, ("desc", "Description", x => x.Text("description")), ("kind", "Type", x => Kind(x.Text("kind")) ?? "Adapter"),
                ("speed", "Link speed", x => Speed(x.Num("speedBps")))), .. Dns(pre, id, Now)],
        };
    }
}
