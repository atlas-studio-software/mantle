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
public static class KeyboardPage
{
    const string Blink = "keyboard.caretBlinkMs";
    static readonly string[] Delays = ["Short (0.25 s)", "0.5 s", "0.75 s", "Long (1 s)"];

    public static PageDef Page => new("keyboard", "Keyboard")
    {
        Order = 50, Icon = "apps", Help = "Repeat delay and rate, cursor blink", Reads = [Input],
        Groups =
        [
            new("Typing",
                new SliderRow("devices.keyboard.repeatDelay", "Repeat delay")
                {
                    Help = "How long a key is held before it repeats", Min = 0, Max = 3, Format = v => v is >= 0 and <= 3 ? Delays[(int)v] : v.ToString("0"), Keywords = "key repeat",
                    Show = r => Row(r, "keyboard.repeatDelay", lead: "The keyboard settings"), Write = Set("keyboard.repeatDelay"),
                },
                new SliderRow("devices.keyboard.repeatRate", "Repeat rate")
                {
                    Help = "How fast a held key repeats", Min = 0, Max = 31, Format = v => v == 0 ? "Slow" : v == 31 ? "Fast" : v.ToString("0"), Keywords = "key repeat speed",
                    Show = r => Row(r, "keyboard.repeatRate", lead: "The keyboard settings"), Write = Set("keyboard.repeatRate"),
                }),
            new("Text cursor",
                new ToggleRow("devices.keyboard.caretBlink", "Blink the text cursor")
                {
                    Show = r => Row(r, Blink, v => Look.Of(v.Text != "off")), Write = Set(Blink, v => v.On ? 530 : "off", v => v.IsNone ? default(Val) : v.Text != "off"),
                },
                new SliderRow("devices.keyboard.caretBlinkMs", "Cursor blink rate")
                {
                    Min = 200, Max = 1200, Step = 10, Unit = " ms", Keywords = "caret blink", Write = Set(Blink),
                    Show = r => Row(r, Blink, v => new Look { Value = v.Number ?? 530, Disabled = v.Text == "off" }),
                }),
        ],
    };
}
