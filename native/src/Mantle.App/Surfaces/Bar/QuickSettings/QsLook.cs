using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.QuickSettings;

/// <summary>
/// Lane r15-quick-settings: quick settings in the islands look (apps-r3/mantle-bar panels/quick.css), read in code.
/// The numbers are Theme/LvQuick.xaml's (pinned by Mantle.Core.Tests Look/QuickSpecTests), each with the same value as
/// its fallback here so a missing key never breaks the panel (it is said once). The inks: the panel's code still names
/// the Electron look's Lg* tokens; in the islands look each name is turned into its LvBar* twin (Theme/Levitate.xaml,
/// both themes, through Shell/Levitate/IslandsInk) and the accent is IslandsInk.Accent. The Electron look
/// (MANTLE_TEST_GLASS=electron, the parity pairs) keeps the Lg* tokens and the full layout.
/// </summary>
internal static class QsLook
{
    /// The islands look is on (not the Electron pairs' face): Surfaces.Bar.Frame.BarGeometry.Islands.
    public static bool Islands => global::Mantle.App.Surfaces.Bar.Frame.BarGeometry.Islands;

    static readonly HashSet<string> Said = new();

    static object? Top(string key)
    {
        foreach (var d in Application.Current.Resources.MergedDictionaries)
            if (Find(d, key, 0) is { } v) return v;
        return null;
    }
    static object? Find(ResourceDictionary d, string key, int depth)
    {
        if (d is Microsoft.UI.Xaml.Controls.XamlControlsResources) return null;
        if (d.TryGetValue(key, out var v)) return v;
        if (depth >= 4) return null;
        foreach (var m in d.MergedDictionaries) if (Find(m, key, depth + 1) is { } x) return x;
        return null;
    }

    static void Missing(string key, Action<string>? log)
    {
        if (Said.Add(key)) log?.Invoke($"qs: Theme/LvQuick.xaml has no {key}, so the prototype's number is used");
    }

    /// An x:Double of LvQuick.xaml.
    public static double N(string key, double fallback, Action<string>? log = null)
    {
        if (Top(key) is double d) return d;
        Missing(key, log);
        return fallback;
    }

    /// A Thickness of LvQuick.xaml.
    public static Thickness T(string key, Thickness fallback, Action<string>? log = null)
    {
        if (Top(key) is Thickness t) return t;
        Missing(key, log);
        return fallback;
    }

    /// The Lg* name the panel's code uses, as the islands token that stands in for it (LIGHT.md section 4 names).
    /// LgInk3 is a sub line or a value: readable text is never text-3 in the islands look, so it is text-2.
    static readonly Dictionary<string, string> Twin = new(StringComparer.Ordinal) {
        ["LgInk"] = "LvBarInk", ["LgInk2"] = "LvBarInk2", ["LgInk3"] = "LvBarInk2",
        ["LgTile"] = "LvBarFillHover", ["LgCard"] = "LvBarFillHover", ["LgField"] = "LvBarFillHover", ["LgHover"] = "LvBarFillHover",
        ["LgPress"] = "LvBarFillOn", ["LgSunk"] = "LvBarSunk",
        ["LgEdgeOut"] = "LvBarHair", ["LgEdgeIn"] = "LvBarHair", ["LgEdgeStrong"] = "LvBarHair", ["LgDivider"] = "LvBarHair",
        ["LgWarn"] = "LvBarWarn",
        // LgAcc / LgAccLine / LgAccOn / LgAccSoft have no twin: the islands accent is not a token (Ink below, lane r16-qs-accent)
    };

    /// The LvBar* name that stands in for an Lg* one (null: none).
    public static string? TwinOf(string lg) => Twin.TryGetValue(lg, out var lv) ? lv : null;

    /// A tick box in Mantle's accent, its words level with the box (WinUI's own is Windows' blue, and top-aligned). The
    /// brushes are the box's own resources and are recoloured in place, so a theme change shows on the open panel.
    public static void Tick(CheckBox box, Func<string, Brush> ink)
    {
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.VerticalAlignment = VerticalAlignment.Center;
        foreach (string state in new[] { "", "PointerOver", "Pressed" }) {
            Set("CheckBoxCheckBackgroundFillChecked" + state, "LgAcc");
            Set("CheckBoxCheckBackgroundStrokeChecked" + state, "LgAcc");
            Set("CheckBoxCheckGlyphForegroundChecked" + state, "LgAccOn");
        }
        void Set(string key, string token)
        {
            var c = ink(token) is SolidColorBrush b ? b.Color : default;
            if (box.Resources.TryGetValue(key, out var had) && had is SolidColorBrush own) own.Color = c;
            else box.Resources[key] = new SolidColorBrush(c);
        }
    }

    /// The islands brush for an Lg* name, or null when the name has no twin (the caller keeps its Lg* token). The accent
    /// names are IslandsInk.Accent (Mantle.Core Accent's "islands" profile, both themes, as the bar's islands use it); a
    /// twin or LvBar* / LvQs* name the token files lack is IslandsInk.Token's clear brush, said once. Never hand a twin to
    /// a {ThemeResource} string: XamlReader throws on a missing name (QsPanel.Fill sets the brush in code).
    public static Brush? Ink(bool dark, string lg, Action<string>? log)
    {
        if (lg == "LgFill0") return new SolidColorBrush();
        if (lg is "LgAcc" or "LgAccLine") return global::Mantle.App.Shell.Levitate.IslandsInk.AccentBrush(dark, log);
        if (lg == "LgAccOn") return global::Mantle.App.Shell.Levitate.IslandsInk.AccentInkBrush(dark, log);
        if (lg == "LgAccSoft") { var a = global::Mantle.App.Shell.Levitate.IslandsInk.Accent(dark, log).Acc; a.A = (byte)(dark ? 41 : 31); return new SolidColorBrush(a); }   // look.css 23 / light.css 23: .16 / .12
        if (lg.StartsWith("LvQs", StringComparison.Ordinal) || lg.StartsWith("LvBar", StringComparison.Ordinal)) return global::Mantle.App.Shell.Levitate.IslandsInk.Token(dark, lg, log);
        return Twin.TryGetValue(lg, out var lv) ? global::Mantle.App.Shell.Levitate.IslandsInk.Token(dark, lv, log) : null;
    }
}
