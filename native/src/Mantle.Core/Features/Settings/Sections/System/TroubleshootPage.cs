using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Troubleshoot (system.js renderTroubleshoot).</summary>
[PageOf("system")]
public static class TroubleshootPage
{
    public static PageDef Page => new("troubleshoot", "Troubleshoot")
    {
        Order = 130, Icon = "warn", Help = "Troubleshooters, network reset",
        Reads = [Read.Verb("recovery", "sysabout.recovery")],
        Groups =
        [
            new("Troubleshoot",
                SystemRows.Tells("system.troubleshoot.others", "Troubleshooters", "recovery", "Troubleshooters",
                    r => new Look { Value = "Windows only", Info = r.Text("troubleshooters.why") }) with { Keywords = "fix problems", Uris = ["ms-settings:troubleshoot"] },
                new ButtonRow("system.troubleshoot.networkReset", "Network reset")
                {
                    Help = "Removes and reinstalls every network adapter and sets networking back to Windows' defaults. VPN adapters are removed too. The PC must restart after",
                    Text = "Reset now", Keywords = "reset network adapters",
                    Confirm = new("Yes, reset", "Reset every network adapter? VPN and virtual adapters are removed, and the PC must restart after. Press again to confirm."),
                    Write = Write.Elevated("system.networkReset", "reset every network adapter", _ => new JsonObject()),
                }),
        ],
    };
}
