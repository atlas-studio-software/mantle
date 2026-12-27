using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Projecting to this PC (system.js renderProjecting): what Windows has, and why it cannot be set here.</summary>
[PageOf("system")]
public static class ProjectingPage
{
    public static PageDef Page => new("projecting", "Projecting to this PC")
    {
        Order = 80, Icon = "display", Help = "Permissions, pairing PIN, discoverability",
        Reads = [SystemRows.Multi],
        Groups =
        [
            new("Projecting to this PC",
                SystemRows.Tells("system.projecting.available", "Projecting to this PC", "multi", "Projecting", m => m.Yes("projecting.available")
                    ? new Look { Value = "Available", Tone = Tone.Ok, Info = m.Text("projecting.why") }
                    : new Look { Value = "Not available", Tone = Tone.Warn, Reason = m.Text("projecting.why") ?? SystemRows.NoWhy }) with
                    { Keywords = "miracast wireless display cast", Uris = ["ms-settings:project"] }),
        ],
    };
}
