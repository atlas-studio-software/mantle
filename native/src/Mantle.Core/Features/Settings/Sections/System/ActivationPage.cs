using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Activation (system.js renderActivation).</summary>
[PageOf("system")]
public static class ActivationPage
{
    public static PageDef Page => new("activation", "Activation")
    {
        Order = 120, Icon = "shield", Help = "Activation state, subscriptions, product key",
        Reads = [Read.Verb("activation", "sysabout.activation", 20000)],
        Groups =
        [
            new("Activation",
                SystemRows.Tells("system.activation.state", "Activation state", "activation", "Activation",
                    a => new Look { Value = SystemRows.OrDash(a.Text("state")), Tone = a.Yes("activated") ? Tone.Ok : Tone.Warn }) with
                    {
                        Start = "Reading… (Windows' licensing service takes a moment)",
                        SearchLabel = "Activation", Keywords = "activate licence license product key genuine", Uris = ["ms-settings:activation"],
                    },
                SystemRows.Tells("system.activation.channel", "Licence", "activation", "Activation",
                    a => Look.Of(SystemRows.OrDash(string.Join(" · ", new[] { a.Text("channel"), a.Text("description") }.Where(s => !string.IsNullOrWhiteSpace(s)))))),
                new TextRow("system.activation.key", "Change product key")   // no From: a key can be given while the state cannot be read
                {
                    Secret = true, Placeholder = "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX", Keywords = "product key licence",
                    Write = Write.Elevated("system.productKey", "change the Windows product key", v => new JsonObject { ["key"] = (v.Text ?? "").Trim() }) with { Reads = ["activation"] },
                },
                SystemRows.Tells("system.activation.account", "Microsoft account and digital licence", "activation", "Activation",
                    a => new Look { Value = "Windows only", Info = a.Text("digitalLicenceWhy") })),
        ],
    };
}
