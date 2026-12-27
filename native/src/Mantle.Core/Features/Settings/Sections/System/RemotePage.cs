using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Remote Desktop (system.js renderRemote). One administrator prompt per change.</summary>
[PageOf("system")]
public static class RemotePage
{
    public static PageDef Page => new("remote", "Remote Desktop")
    {
        Order = 90, Icon = "network", Help = "Remote Desktop users, connection permissions",
        Reads = [SystemRows.Multi],
        Groups =
        [
            new("Remote Desktop",
                new ToggleRow("system.remote.desktop", "Remote Desktop")
                {
                    From = "multi", ReadLead = "Remote Desktop", Help = "Connect to and use this PC from another device",
                    Show = r =>
                    {
                        var d = r["multi"].At("remoteDesktop");
                        if (!d.Has("on")) return Look.Off("Remote Desktop could not be read: Windows did not report it");
                        return d.No("writable") ? Look.Off(d.Text("why") ?? SystemRows.NoWhy) with { Value = d.Yes("on") } : Look.Of(d.Yes("on"));
                    },
                    Write = Write.Elevated("system.remoteDesktop", "turn Remote Desktop on or off", v => new JsonObject { ["on"] = v.On }, a => a.Value("on")),
                    Keywords = "rdp remote access", Uris = ["ms-settings:remotedesktop"],
                }),
        ],
    };
}
