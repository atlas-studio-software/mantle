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
public static class MousePage
{
    const string Lines = "mouse.scrollLines";

    public static PageDef Page => new("mouse", "Mouse")
    {
        Order = 30, Icon = "apps", Help = "Buttons, pointer speed, scrolling", Reads = [Input],
        Groups =
        [
            new(null, Present),
            new("Mouse",
                new ChoiceRow("devices.mouse.primary", "Primary mouse button")
                {
                    Options = [new("left", "Left"), new("right", "Right")], Keywords = "left right swap buttons", Uris = ["ms-settings:mousetouchpad"],
                    Show = r => Row(r, "mouse.primary"), Write = Set("mouse.primary"),
                },
                new SliderRow("devices.mouse.speed", "Mouse pointer speed") { Min = 1, Max = 20, Keywords = "sensitivity cursor speed dpi", Show = r => Row(r, "mouse.speed"), Write = Set("mouse.speed") },
                Toggle("precision", "mouse.enhancePrecision", "Enhance pointer precision") with { Help = "Moves the pointer further when the mouse moves faster", Keywords = "acceleration" }),
            new("Scrolling",
                new ChoiceRow("devices.mouse.scrollMode", "Roll the mouse wheel to scroll")
                {
                    Style = ChoiceStyle.Dropdown, Options = [new("lines", "Multiple lines at a time"), new("page", "One screen at a time")],
                    Show = r => Row(r, Lines, v => Look.Of(Mode(v))), Write = Set(Lines, v => v.Text == "page" ? "page" : 3, Mode),
                },
                new SliderRow("devices.mouse.scrollLines", "Lines to scroll at a time")
                {
                    Min = 1, Max = 100, Keywords = "wheel scroll", Write = Set(Lines),
                    Show = r => Row(r, Lines, v => v.Text == "page" ? new Look { Value = 3, Disabled = true, Info = "The wheel scrolls one screen at a time" } : Look.Of(v.Number ?? 3)),
                },
                Toggle("scrollInactive", "mouse.scrollInactive", "Scroll inactive windows when hovering over them") with { SearchLabel = "Scroll inactive windows", Keywords = "hover wheel" },
                new SliderRow("devices.mouse.scrollChars", "Characters to scroll sideways")
                {
                    Help = "When the wheel tilts left or right", Min = 1, Max = 100, Show = r => Row(r, "mouse.scrollChars"), Write = Set("mouse.scrollChars"),
                }),
            new("More mouse settings",
                new SliderRow("devices.mouse.doubleClick", "Double-click speed")
                {
                    Help = "The most time between two clicks of a double-click", Min = 200, Max = 900, Step = 10, Unit = " ms", Keywords = "double click",
                    Show = r => Row(r, "mouse.doubleClickMs"), Write = Set("mouse.doubleClickMs"),
                },
                Toggle("clickLock", "mouse.clickLock", "ClickLock") with { Help = "Hold the button briefly to lock it down, click again to let go", Keywords = "click lock drag" },
                new SliderRow("devices.mouse.trails", "Pointer trails")
                {
                    // Windows has no trail of 1, and the sidecar refuses it: both 0 and 1 are "Off".
                    Help = "0 is off", Min = 0, Max = 7, Format = v => v < 2 ? "Off" : v.ToString("0"), Keywords = "trail",
                    Show = r => Row(r, "mouse.trails", v => Look.Of(Trail(v))), Write = Set("mouse.trails", Trail, Trail),
                },
                Toggle("vanish", "mouse.vanish", "Hide the pointer while typing"),
                Toggle("sonar", "mouse.sonar", "Show where the pointer is when I press Ctrl"),
                Toggle("snap", "mouse.snapToDefault", "Move the pointer to the default button of a dialog")),
        ],
    };

    static Val Mode(Val v) => v.IsNone ? default : v.Text == "page" ? "page" : "lines";
    static Val Trail(Val v) => v.Number is { } n ? n < 2 ? 0 : n : default(Val);
    static ToggleRow Toggle(string id, string key, string label) => new("devices.mouse." + id, label) { Show = r => Row(r, key), Write = Set(key) };

    static readonly StatusRow Present = new("devices.mouse.present", "Mouse")
    {
        Show = r =>
        {
            var d = r["input"];
            if (d.IsWaiting) return new Look { Value = "…" };
            if (!d.Ok) return new Look { Value = "Not read", Tone = Tone.Warn, Reason = "The mouse settings could not be read: " + d.Reason };
            if (!d.Yes("mouse.present")) return new Look { Value = "No mouse found", Tone = Tone.Warn };
            return new Look { Value = (d.Num("mouse.buttons") is { } n and not 0 ? n.ToString("0") : "?") + " buttons" + (d.Yes("mouse.wheel") ? ", wheel" : ""), Tone = Tone.Ok };
        },
    };
}
