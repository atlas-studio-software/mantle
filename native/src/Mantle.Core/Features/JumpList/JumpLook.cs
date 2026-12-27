namespace Mantle.Core.Features.JumpList;

/// <summary>
/// How the app menu's rows look in each theme (BAR-329; ui/bar/jumplist.css). Light is the bar's own menu
/// (.pop.jl .jl-i: min 28 high, padding 4 8, hover surface, a 1.5 accent ring on keyboard focus); dark is Helm's menu
/// (HELM-SPEC rows 3-24: padding 4, rows min 30 at 5 / 10 with a 10 gap in ink, icons in ink-2, hover and keyboard focus = the press
/// surface with no accent, keyboard focus adds a 1 px hairline; dividers in the divider colour, 6 in from the sides). Colours are theme
/// token names, never literals. Rows change state at once in both themes: there is no row transition, so reduced
/// motion has nothing to drop. Islands (apps-r3/mantle-bar panels/jumplist.css) is one look for both themes: rows 36 high
/// at 0 / 12 with a 12 gap, a 20 icon box, radius 8, padding 8, a 2 px accent ring and an accent tick on keyboard focus;
/// the app draws the token names with their islands twins (Frame/PanelInk.cs).
/// </summary>
public sealed record JumpLook(
    double PadX, double PadY, double MinH, double Gap, string Ink, string Hover, string FocusFill, string FocusRing, double RingW,
    double BodyPad, string Divider, double SepX, string IconInk)
{
    public static readonly JumpLook Light = new(8, 4, 28, 9, "LgInk2", "LgHover", "LgHover", "LgAcc", 1.5, 6, "LgEdgeOut", 8, "LgInk3");
    public static readonly JumpLook Dark = new(10, 5, 30, 10, "LgInk", "LgPress", "LgPress", "LgEdgeOut", 1, 4, "LgDivider", 6, "LgInk2");

    public static readonly JumpLook Islands = new(12, 0, 36, 12, "LgInk", "LgHover", "LgFill0", "LgAcc", 2, 8, "LgDivider", 12, "LgInk2") {
        IconBox = 20, GlyphSize = 16, Radius = 8, SubMinH = 32, Tick = true,
    };

    /// The icon's column, a glyph's size, the row's corner radius.
    public double IconBox { get; init; } = 16;
    public double GlyphSize { get; init; } = 12;
    public double Radius { get; init; } = 6;
    /// The height of an item's own actions; the rows' own when not set.
    public double SubMinH { get => _subMinH > 0 ? _subMinH : MinH; init => _subMinH = value; }
    readonly double _subMinH;
    /// Keyboard focus also shows the accent tick at the row's left.
    public bool Tick { get; init; }

    public static JumpLook For(bool dark, bool islands = false) => islands ? Islands : dark ? Dark : Light;

    /// A row's ink: the plain rows take the theme's (ink-2 in light, ink in dark); a row with its own ink keeps it.
    public string RowInk(string ink) => ink == Light.Ink ? Ink : ink;

    /// What a --test run logs when a menu is built, so a test can tell which look it got.
    public string Describe(bool dark) => Tick
        ? System.FormattableString.Invariant($"{(dark ? "dark" : "light")} (islands): rows min {MinH:0} at {PadY:0} / {PadX:0}, gap {Gap:0}, hover {Hover}, keyboard focus a {RingW:0.#} px {FocusRing} ring and a tick")
        : System.FormattableString.Invariant(
        $"{(dark ? "dark (Helm's menu)" : "light")}: rows min {MinH:0} at {PadY:0} / {PadX:0}, gap {Gap:0}, hover {Hover}, keyboard focus {FocusFill} with a {RingW:0.#} px {FocusRing} ring");
}
