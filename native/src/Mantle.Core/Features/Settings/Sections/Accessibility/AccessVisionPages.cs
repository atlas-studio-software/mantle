using System;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Accessibility > Text size: the sample grows under the slider; letting go writes.</summary>
[PageOf("accessibility")]
public static class AccessTextSizePage
{
    const string P = "accessibility.text-size.";
    public static PageDef Page => new("text-size", "Text size")
    {
        Order = 10, Icon = "text", Help = "Make text bigger across Windows and apps", Reads = Access.Reads,
        Groups =
        [
            new(null,
                new TextPreviewRow(P + "preview", "Text size preview")
                {
                    Sample = "Drag the slider until this text is easy to read", Follows = P + "size",
                    SearchLabel = "Accessibility: text size preview", Keywords = "ease of access accessibility", Uris = ["ms-settings:easeofaccess"],
                },
                Access.Slider("textSize", P + "size", "Text size", "Makes text bigger across Windows and apps; letting go of the slider applies it", 100, 225,
                    "bigger text font size make text bigger larger scale", "easeofaccess-display") with { Unit = "%" }),
        ],
    };
}

/// <summary>Accessibility > Visual effects.</summary>
[PageOf("accessibility")]
public static class AccessVisualEffectsPage
{
    const string P = "accessibility.visual-effects.";
    static readonly Option[] Durations = new[] { 5, 7, 15, 30, 60, 300 }.Select(s => new Option(s, s < 60 ? s + " seconds" : s == 60 ? "1 minute" : s / 60 + " minutes")).ToArray();

    public static PageDef Page => new("visual-effects", "Visual effects")
    {
        Order = 20, Icon = "sparkle", Help = "Scrollbars, transparency, animations, notification time", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Toggle("scrollbars", P + "scrollbars", "Always show scrollbars", "Off: scrollbars shrink out of the way until you point at them", "scroll bar hide auto hide", "easeofaccess-visualeffects"),
                Access.Toggle("transparency", P + "transparency", "Transparency effects", "Some windows and surfaces are slightly see-through", "transparent see through glass blur"),
                Access.Toggle("animations", P + "animations", "Animation effects", "Windows and apps animate as they open, close and change", "animations motion reduce motion"),
                Access.Choice("notifyDuration", P + "notify-duration", "Dismiss notifications after this amount of time", "How long a notification stays on screen", Durations, "notification toast duration how long seconds")),
        ],
    };
}

/// <summary>Accessibility > Mouse pointer and touch.</summary>
[PageOf("accessibility")]
public static class AccessMousePointerPage
{
    const string P = "accessibility.mouse-pointer.";

    static string? Style(double? v) => v switch { 0 => "White", 1 => "Black", 2 => "Inverted", 6 => "Custom", _ => null };
    /// Windows keeps the colour as blue, green, red.
    static string Hex(int bgr) => FormattableString.Invariant($"#{bgr & 255:X2}{(bgr >> 8) & 255:X2}{(bgr >> 16) & 255:X2}");

    public static PageDef Page => new("mouse-pointer", "Mouse pointer and touch")
    {
        Order = 30, Icon = "pointer", Help = "Pointer style, size and the touch indicator", Reads = Access.Reads,
        Groups =
        [
            new("Mouse pointer",
                Access.Status("pointerStyle", P + "style", "Mouse pointer style", "White, black, inverted or a colour of your choice",
                    (v, _) => Style(v.Num("value")) ?? "Style " + v.Value("value"), "cursor black white inverted colour color"),
                Access.Status("pointerColor", P + "color", "Pointer colour", "Used by the custom style",
                    (v, r) => r["access"].Num("values.pointerStyle.value") is var style && style == 6 ? v.Num("value") is { } c ? Hex((int)c) : "Not reported"
                        : "Not in use (" + (Style(style) ?? "another style") + " style)", "cursor color colour custom", search: "Mouse pointer colour"),
                Access.Slider("pointerSize", P + "size", "Size", "How big the mouse pointer is, from 1 (normal) to 15", 1, 15, "cursor pointer size bigger large", "easeofaccess-mousepointer", "Mouse pointer size")),
            new("Touch indicator",
                Access.Choice("touchIndicator", P + "touch-indicator", "Touch indicator", "Show a circle on the screen where you touch it",
                    [new(0, "Off"), new(1, "On"), new(2, "On, darker and larger")], "touch circle feedback finger")),
        ],
    };
}

/// <summary>Accessibility > Text cursor.</summary>
[PageOf("accessibility")]
public static class AccessTextCursorPage
{
    const string P = "accessibility.text-cursor.";
    public static PageDef Page => new("text-cursor", "Text cursor")
    {
        Order = 40, Icon = "caret", Help = "Text cursor indicator and thickness", Reads = Access.Reads,
        Groups =
        [
            new("Text cursor indicator",
                Access.Status("cursorIndicator", P + "indicator", "Text cursor indicator", "A coloured marker on the text cursor so you can find it", (v, _) => Access.OnOff(v), "caret indicator colour find cursor")),
            new("Text cursor thickness",
                Access.Slider("caretWidth", P + "thickness", "Text cursor thickness", "The width of the blinking text cursor, in pixels", 1, 20, "caret cursor thickness width blinking", "easeofaccess-cursor") with { Unit = " px" }),
        ],
    };
}

/// <summary>Accessibility > Magnifier.</summary>
[PageOf("accessibility")]
public static class AccessMagnifierPage
{
    const string P = "accessibility.magnifier.";
    public static PageDef Page => new("magnifier", "Magnifier")
    {
        Order = 50, Icon = "magnifier", Help = "Zoom in on parts of the screen", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Tool("magnifier", P + "start", "Magnifier", "Zoom in on parts of the screen. Windows logo key + Plus starts it, Windows logo key + Esc closes it",
                    "Magnifier is running: Windows logo key + Esc closes it", "zoom magnify magnifying glass", "easeofaccess-magnifier"),
                Access.Toggle("magSignIn", P + "sign-in", "Start Magnifier after sign-in", "Every time you sign in to Windows", "magnifier startup sign in")),
            new("Zoom",
                Access.Number("magZoom", P + "zoom", "Zoom level", "How far Magnifier zooms in when it starts (100% to 1600%)", 100, 1600, "zoom level percent magnifier", "Magnifier zoom level") with { Step = 25, Unit = "%" },
                Access.Choice("magIncrement", P + "increment", "Zoom increment", "How much each zoom in or out step changes it", Access.Percents(25, 50, 100, 150, 200, 400), "zoom step increment magnifier", search: "Magnifier zoom increment")),
            new("Appearance",
                Access.Toggle("magSmooth", P + "smooth", "Smooth edges of images and text", "Softens the jagged edges of zoomed pixels", "smoothing magnifier edges", search: "Magnifier: smooth edges"),
                Access.Toggle("magInvert", P + "invert", "Invert colours", "Magnifier shows the screen with its colours reversed", "invert colors magnifier", search: "Magnifier: invert colours")),
            new(null, new NoteRow(P + "note", "Magnifier reads its settings when it starts; while it is running, its own toolbar changes them.") { Tone = Tone.Info }),
        ],
    };
}

/// <summary>Accessibility > Color filters.</summary>
[PageOf("accessibility")]
public static class AccessColorFiltersPage
{
    const string P = "accessibility.color-filters.";
    static readonly Option[] Filters =
    [
        new(0, "Greyscale"), new(1, "Inverted"), new(2, "Greyscale inverted"),
        new(3, "Red-green (green weak, deuteranopia)"), new(4, "Red-green (red weak, protanopia)"), new(5, "Blue-yellow (tritanopia)"),
    ];

    public static PageDef Page => new("color-filters", "Color filters")
    {
        Order = 60, Icon = "filter", Help = "Greyscale, inverted and colour-blindness filters", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Status("colorFilters", P + "on", "Colour filters", "Change the colours on the screen to make photos and colours easier to see", (v, _) => Access.OnOff(v),
                    "color filters colorblind colour blind grayscale greyscale", "easeofaccess-colorfilter"),
                Access.Choice("colorFilter", P + "filter", "Filter", "The filter Windows uses when colour filters are on", Filters, "deuteranopia protanopia tritanopia inverted greyscale filter", search: "Colour filter"),
                Access.Toggle("colorFilterShortcut", P + "shortcut", "Keyboard shortcut for colour filters", "Windows logo key + Ctrl + C turns them on or off", "win ctrl c colour filter shortcut")),
        ],
    };
}

/// <summary>Accessibility > Contrast themes: the themes Windows has, and the one in use when it is somebody's own.</summary>
[PageOf("accessibility")]
public static class AccessContrastPage
{
    const string P = "accessibility.contrast-themes.";
    public static PageDef Page => new("contrast-themes", "Contrast themes")
    {
        Order = 70, Icon = "contrast", Help = "Aquatic, Desert, Dusk, Night sky", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Choice("contrastTheme", P + "theme", "Contrast themes", "Colours with more contrast make text and apps easier to see", [new("none", "None")],
                    "high contrast aquatic desert dusk night sky", "easeofaccess-highcontrast", more: (v, look) =>
                    {
                        var list = v.List("themes").Select(t => new Option(t.Value("value"), t.Text("label") + (t.Yes("present") ? "" : " (not on this PC)"))).ToList();
                        if (v.Text("value") == "custom") list.Add(new("custom", "Custom (" + (v.Text("scheme") is { Length: > 0 } s ? s : "another theme") + ")"));
                        return list.Count > 0 ? look with { Options = list } : look;
                    }),
                Access.Toggle("contrastShortcut", P + "shortcut", "Keyboard shortcut for contrast themes", "Left Alt + left Shift + Print Screen turns them on or off", "high contrast shortcut alt shift print screen")),
        ],
    };
}

/// <summary>Accessibility > Narrator.</summary>
[PageOf("accessibility")]
public static class AccessNarratorPage
{
    const string P = "accessibility.narrator.";
    public static PageDef Page => new("narrator", "Narrator")
    {
        Order = 80, Icon = "narrator", Help = "The screen reader", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Tool("narrator", P + "start", "Narrator", "A screen reader that describes what is on the screen. Windows logo key + Ctrl + Enter starts or stops it",
                    "Narrator is running: Windows logo key + Ctrl + Enter stops it", "screen reader read aloud blind", "easeofaccess-narrator"),
                Access.Toggle("narratorShortcut", P + "shortcut", "Keyboard shortcut for Narrator", "Windows logo key + Ctrl + Enter starts and stops Narrator", "narrator win ctrl enter shortcut"),
                Access.Toggle("narratorSignIn", P + "sign-in", "Start Narrator after sign-in", "Every time you sign in to Windows", "narrator startup sign in")),
        ],
    };
}
