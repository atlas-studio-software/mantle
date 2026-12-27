using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Recovery (system.js renderRecovery).</summary>
[PageOf("system")]
public static class RecoveryPage
{
    public static PageDef Page => new("recovery", "Recovery")
    {
        Order = 140, Icon = "refresh", Help = "Reset, advanced start-up, go back",
        Reads = [Read.Verb("recovery", "sysabout.recovery")],
        Groups =
        [
            new("Recovery options",
                SystemRows.Tells("system.recovery.re", "Windows Recovery Environment", "recovery", "Recovery", r => new Look
                {
                    Value = r.Text("windowsRE") switch { "on" => "On", "off" => "Off", _ => "Unknown" },
                    Tone = r.Text("windowsRE") == "on" ? Tone.Ok : Tone.Warn, Reason = r.Text("windowsREWhy"),
                }),
                new ButtonRow("system.recovery.advanced", "Advanced start-up")
                {
                    From = "recovery", ReadLead = "Recovery", Text = "Restart now",
                    Help = "Restart now into the boot options menu (start from a USB drive, change firmware settings, start-up settings, System Restore)",
                    Show = r => r["recovery"].Yes("advancedStartup.writable") ? new Look { Info = r["recovery"].Text("advancedStartup.why") } : Look.Off(r["recovery"].Text("advancedStartup.why") ?? SystemRows.NoWhy),
                    Confirm = new("Yes, restart", "Restart the PC now into the boot options menu? Save your work first: open apps are closed. Press again to confirm."),
                    Write = Write.Verb("sysabout.advancedStartup", _ => new JsonObject()),
                    Keywords = "boot options uefi bios safe mode restart", Uris = ["ms-settings:recovery"],
                },
                Only("reset", "Reset this PC", r => "Windows only", "reset.why") with { Keywords = "factory reset reinstall" },
                Only("goBack", "Go back", r => r.Yes("goBack.available") ? "Available (Windows only)" : "Not available", "goBack.why") with { Keywords = "previous version rollback" },
                Only("fix", "Fix problems using Windows Update", r => "Windows only", "fixWithUpdate.why")),
        ],
    };

    static StatusRow Only(string key, string label, Func<Reading, string> value, string why)
        => SystemRows.Tells("system.recovery." + key, label, "recovery", "Recovery", r => new Look { Value = value(r), Info = r.Text(why) });
}
