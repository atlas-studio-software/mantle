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
public static class TouchpadPage
{
    public static PageDef Page => new("touchpad", "Touchpad")
    {
        Order = 40, Icon = "apps", Help = "Taps, gestures, scrolling", Reads = [Input],
        Groups =
        [
            new(null, Present),
            new("Touchpad",
                Toggle("enabled", "Touchpad") with { Keywords = "trackpad on off", Uris = ["ms-settings:devices-touchpad"] },
                Toggle("whenMouse", "Leave the touchpad on when a mouse is connected"),
                new SliderRow("devices.touchpad.speed", "Cursor speed") { Min = 1, Max = 20, Show = r => Pad(r, "speed"), Write = Set("touchpad.speed") }),
            new("Taps",
                new ChoiceRow("devices.touchpad.sensitivity", "Touchpad sensitivity")
                {
                    Style = ChoiceStyle.Dropdown, Keywords = "palm", Show = r => Pad(r, "sensitivity"), Write = Set("touchpad.sensitivity"),
                    Options = [new(0, "Most sensitive"), new(1, "High sensitivity"), new(2, "Medium sensitivity"), new(3, "Low sensitivity"), new(4, "Least sensitive")],
                },
                Toggle("tap", "Tap with a single finger to single-click") with { SearchLabel = "Tap to click", Keywords = "tap click" },
                Toggle("twoFingerTap", "Tap with two fingers to right-click"),
                Toggle("tapDrag", "Tap twice and drag to multi-select"),
                Toggle("rightClickZone", "Press the lower right corner of the touchpad to right-click")),
            new("Scroll & zoom",
                Toggle("pan", "Drag two fingers to scroll"),
                new ChoiceRow("devices.touchpad.scrollDirection", "Scrolling direction")
                {
                    Style = ChoiceStyle.Dropdown, Options = [new(false, "Down motion scrolls up"), new(true, "Down motion scrolls down")], Keywords = "natural reverse scroll",
                    Show = r => Pad(r, "scrollReversed"), Write = Set("touchpad.scrollReversed"),
                },
                Toggle("zoom", "Pinch to zoom")),
        ],
    };

    static Look Pad(Readings r, string key) => Row(r, "touchpad." + key, touchpad: true);
    static ToggleRow Toggle(string key, string label) => new("devices.touchpad." + key, label) { Show = r => Pad(r, key), Write = Set("touchpad." + key) };

    static readonly StatusRow Present = new("devices.touchpad.present", "Precision touchpad")
    {
        Show = r =>
        {
            var d = r["input"];
            if (d.IsWaiting) return new Look { Value = "…" };
            if (!d.Ok) return new Look { Value = "Not read", Tone = Tone.Warn, Reason = "The touchpad could not be read: " + d.Reason };
            var t = d.At("touchpad");
            if (!t.Yes("present")) return new Look { Value = "None", Tone = Tone.Warn, Reason = t.Text("reason") ?? "Windows reports no precision touchpad" };
            return new Look { Value = Join(t.Yes("active") ? "In use" : "Present", t.Num("maxContacts") is { } n and not 0 ? n + " fingers" : null), Tone = Tone.Ok };
        },
    };
}
