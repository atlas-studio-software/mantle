using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Nearby sharing (system.js renderNearby).</summary>
[PageOf("system")]
public static class NearbyPage
{
    public static PageDef Page => new("nearby", "Nearby sharing")
    {
        Order = 70, Icon = "bluetooth", Help = "Discoverability, received files location",
        Reads = [SystemRows.Multi],
        Groups =
        [
            new("Nearby sharing",
                SystemRows.Choice("system.nearby.sharing", "nearbySharing", "Nearby sharing", ChoiceStyle.Segmented,
                    new(0, "Off"), new(1, "My devices only"), new(2, "Everyone nearby")) with
                    { Help = "Share files and links with nearby PCs over Bluetooth and Wi-Fi", Keywords = "share files near share", Uris = ["ms-settings:crossdevice"] }),
        ],
    };
}
