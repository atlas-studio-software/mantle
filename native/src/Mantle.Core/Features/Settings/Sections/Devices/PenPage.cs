using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

using static DeviceParts;

[PageOf("devices")]
public static class PenPage
{
    public static PageDef Page => new("pen", "Pen & Windows Ink")
    {
        Order = 60, Icon = "apps", Help = "Pen and touch", Reads = [Input],
        Groups =
        [
            new(null,
                new StatusRow("devices.pen.present", "Pen")
                {
                    Keywords = "stylus windows ink handwriting", Uris = ["ms-settings:pen"],
                    Show = r =>
                    {
                        var d = r["input"];
                        if (d.IsWaiting) return new Look { Value = "…" };
                        if (!d.Ok) return new Look { Value = "Not read", Tone = Tone.Warn, Reason = "The pen could not be read: " + d.Reason };
                        // No pen is not a fault (Windows hides the page then), so it is a quiet line and not a warning.
                        return d.Yes("pen.present") ? new Look { Value = "Present", Tone = Tone.Ok, Reason = "Pen buttons and handwriting settings are not in Mantle yet" }
                            : new Look { Value = "None", Info = d.Text("pen.reason") ?? "Windows reports no pen" };
                    },
                },
                new StatusRow("devices.pen.touch", "Touch screen")
                {
                    Show = r => r["input"] is var d && d.IsWaiting ? new Look { Value = "…" } : !d.Ok ? Look.Hide
                        : !d.Yes("pen.touch") ? new Look { Value = "None" }
                        : new Look { Value = d.Num("pen.maxTouches") is { } n and not 0 ? n + "-point touch" : "Present", Tone = Tone.Ok },
                }),
        ],
    };
}
