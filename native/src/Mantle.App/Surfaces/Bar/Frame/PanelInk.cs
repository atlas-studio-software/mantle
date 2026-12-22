// PanelInk.cs - the inks of the bar's pop-ups in the islands look (apps-r3/mantle-bar look.css, light.css).
// The panels' code names the Electron look's --lg-* tokens. In the islands look every pop-up is a levitated panel
// (PopupKind.Levitate: the host paints the frost, the dim, the film and the edge), and each of those names is drawn with
// its LvBar* twin (QuickSettings/QsLook.cs, the first panel that moved) and the islands accent. The Electron look
// (MANTLE_TEST_GLASS=electron, the parity pairs) keeps the --lg-* tokens.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.QuickSettings;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.Frame;

internal static class PanelInk
{
    /// The islands look is on, so the bar's pop-ups are levitated.
    public static bool Islands => BarGeometry.Islands;

    /// Names quick settings does not map: a refusal, a small button's fill.
    static readonly Dictionary<string, string> More = new(StringComparer.Ordinal) {
        ["LgDanger"] = "LvBarDown", ["LgBtn"] = "LvBarFillHover",
    };

    /// The islands brush for a --lg-* name, or null when the caller must use its own token (the Electron look, or a name
    /// that is not a colour of the panel). A new brush or the theme's own: never recolour it, make one (OwnedInk) for that.
    public static Brush? Of(bool dark, string lg, Action<string>? log)
    {
        if (!Islands) return null;
        if (lg == "LgWarnSoft") { var w = IslandsInk.Color(dark, "LvBarWarn", log); w.A = (byte)(dark ? 36 : 26); return new SolidColorBrush(w); }
        if (More.TryGetValue(lg, out var lv)) return IslandsInk.Token(dark, lv, log);
        return QsLook.Ink(dark, lg, log);
    }

    static readonly Regex Ref = new(@"\{ThemeResource (Lg[A-Za-z0-9]+)\}", RegexOptions.CultureInvariant);

    /// XAML text with its --lg-* colours turned into the islands ones: an LvBar* {ThemeResource} (it follows the theme of
    /// the element's tree), and the accent as its colour now, because the islands accent is worked out in code and is no
    /// token: build that part again when the theme changes. Names that are not colours (LgFont, LgRCtlCorner) stay.
    public static string Xaml(bool dark, string xaml, Action<string>? log)
    {
        if (!Islands) return xaml;
        return Ref.Replace(xaml, m => {
            string lg = m.Groups[1].Value;
            if (lg is "LgAcc" or "LgAccLine" or "LgAccOn" or "LgAccSoft")
                return Of(dark, lg, log) is SolidColorBrush b ? $"#{b.Color.A:X2}{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : m.Value;
            string? lv = lg == "LgWarnSoft" ? "LvBarFillOn" : More.TryGetValue(lg, out var x) ? x : QsLook.TwinOf(lg);
            return lv != null ? "{ThemeResource " + lv + "}" : m.Value;
        });
    }
}
