using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("devices")]
public static class CamerasPage
{
    public static PageDef Page => new("cameras", "Cameras")
    {
        Order = 70, Icon = "display", Help = "Connected cameras, enable or disable", Reads = [Read.Verb("cameras", "devcam.list", 10000)],
        Groups =
        [
            new("Connected cameras", new ListRow("devices.cameras.list", "Connected cameras")
            {
                From = "cameras", ReadLead = "The cameras", Empty = "No cameras", Keywords = "webcam camera disable enable", SearchLabel = "Cameras", Uris = ["ms-settings:camera"],
                Show = r => new Look
                {
                    Info = r["cameras"].List("cameras").Count == 0 ? r["cameras"].Text("reason") : null,
                    Items = r["cameras"].List("cameras").Select(c => new ListItem(KeyOf(c), c.Text("name") ?? "")
                    {
                        Icon = "display", Reason = c.Text("reason"),
                        Help = Join(c.Yes("enabled") ? "Enabled" : "Disabled", c.Text("where") is { Length: > 0 } w ? DeviceParts.Capital(w) : null),
                        Actions = c.Text("device") is not { Length: > 0 } ? [] : [c.Yes("enabled") ? new("disable", "Disable") { Admin = Does } : new("enable", "Enable") { Admin = Does }],
                    }).ToArray(),
                },
                Act = (item, action) => new Write(async (p, _) => p.Readings["cameras"].List("cameras").FirstOrDefault(c => KeyOf(c) == item.Key)?.Text("device") is not { } device
                    ? Answer.No("that camera is not connected any more")
                    : WriteMore.Take(await p.Road.ElevateAsync("camera.setEnabled", new() { ["device"] = device, ["on"] = action == "enable" }, p.Section).ConfigureAwait(true))) { Admin = Does },
            }),
            new(null, new StatusRow("devices.cameras.default", "Default camera")
            {
                Show = r => !r["cameras"].Ok && !r["cameras"].IsWaiting ? Look.Hide : new Look { Value = "None in Windows", Info = r["cameras"].Text("defaultReason") },
            }),
        ],
    };

    const string Does = "switch this camera on or off";
    static string KeyOf(Reading c) => Key(c.Text("device") is { Length: > 0 } d ? d : c.Text("name"));
}
