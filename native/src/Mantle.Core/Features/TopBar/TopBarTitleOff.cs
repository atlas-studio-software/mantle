namespace Mantle.Core.Features.TopBar;

/// <summary>What sliding onto a title does while a title's menu is open: nothing, open it, or close the open menu.</summary>
public enum TitleSlide { None, Open, Close }

/// <summary>
/// A DISABLED top-bar title (TOP-021), native v2's own treatment (the Product Designer's spec, t_907855 via the EM round 2
/// E; NOT Electron's dim). At rest nothing changes: the same per-item ink, weight and face as an enabled title, nothing
/// hidden, so a title's contrast never depends on its state. It stays hoverable and focusable (IsEnabled stays true;
/// WinUI drops hover, focus and tooltips from a disabled control) and in the arrow-key order. The cue is what is missing:
/// no hover or press fill, and its tooltip says "‹Title› isn't available right now". A press opens nothing: it shows
/// that tooltip at once (hidden on pointer leave or after 4 s) and logs one line. With a title's menu open, sliding onto
/// it closes that menu. UIA ItemStatus "unavailable". Only bar titles: menu and pop-up items keep their dim. PURE.
/// </summary>
public static class TopBarTitleOff
{
    public const string ItemStatus = "unavailable";
    /// A press shows the tooltip at once and hides it after this long (or on pointer leave).
    public const int PressTipMs = 4000;

    /// The tooltip of a disabled title.
    public static string Tip(string label) => label + " isn't available right now";

    /// A title's tooltip: the glyph keeps "Mantle"; a disabled title the words above (replacing any normal one); an
    /// enabled one none (the bar's titles have none).
    public static string? TipFor(TopBarTitle t) => t.Glyph ? "Mantle" : !t.Enabled ? Tip(t.Label) : null;

    /// The UIA ItemStatus a title wears ("" while it is available).
    public static string StatusFor(TopBarTitle t) => t.Enabled || t.Glyph ? "" : ItemStatus;

    /// Hover gets the hover fill only while the title is available and not the open one.
    public static bool HoverFill(bool enabled, bool open) => enabled && !open;

    /// A press: true = open its menu as usual; false = nothing opens (the tooltip shows, <see cref="PressLine"/> logged).
    public static bool PressOpens(TopBarTitle t) => t.Enabled || t.Glyph;

    /// The log line for a press on a disabled title.
    public static string PressLine(string key) => $"title pressed: {key} (disabled; nothing opened)";

    /// <summary>Sliding onto a title (hover, or an arrow key stepping to it) while <paramref name="titleMenuOpen"/> (a
    /// title's or "»"'s menu, not a stat or tool dropdown): onto the open one nothing; onto a disabled title the open menu
    /// closes; onto any other (or "»": <paramref name="targetEnabled"/> null) it opens as usual.</summary>
    public static TitleSlide Slide(bool titleMenuOpen, bool sameTitle, bool? targetEnabled) =>
        !titleMenuOpen || sameTitle ? TitleSlide.None : targetEnabled == false ? TitleSlide.Close : TitleSlide.Open;
}
