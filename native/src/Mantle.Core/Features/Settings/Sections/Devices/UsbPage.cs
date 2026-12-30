using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("devices")]
public static class UsbPage
{
    public static PageDef Page => new("usb", "USB")
    {
        Order = 90, Icon = "apps", Help = "Connection notifications, battery saver", Reads = [Read.Verb("usb", "usb.get")],
        Groups =
        [
            new(null,
                Row("notifyErrors", "Connection notifications: show one if there are issues connecting to USB devices", lead: true) with
                {
                    SearchLabel = "USB connection notifications", Keywords = "usb error notification", Uris = ["ms-settings:usb"],
                },
                Row("notifyWeakCharger", "Show a notification if this PC is charging slowly over USB"),
                Row("batterySaver", "USB battery saver: stop USB devices from draining the battery when the screen is off") with
                {
                    SearchLabel = "USB battery saver", Keywords = "usb battery drain",
                    Write = Write.Elevated("usb.setBatterySaver", "change USB battery saver for every user of this PC", v => new() { ["on"] = v.On }, r => r.Value("now")) with { Reads = ["usb"] },
                }),
        ],
    };

    /// The three switches Windows has. The sidecar's own label wins; one it does not name is not drawn.
    static ToggleRow Row(string key, string label, bool lead = false) => new("devices.usb." + key, label)
    {
        Show = r =>
        {
            var u = r["usb"];
            if (u.IsWaiting) return new Look { Disabled = true };
            if (!u.Ok) return lead ? Look.Off("The USB settings could not be read: " + u.Reason) : Look.Hide;
            return u.List("settings").FirstOrDefault(s => s.Text("key") == key) is { } s ? new Look { Label = s.Text("label"), Value = s.Yes("on"), Reason = s.Text("reason") } : Look.Hide;
        },
        Write = Write.Verb("usb.set", v => new() { ["key"] = key, ["value"] = v.On }, r => r.Value("now"), 8000) with { Reads = ["usb"] },
    };
}
