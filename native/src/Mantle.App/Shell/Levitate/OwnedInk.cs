// OwnedInk.cs - brushes a surface OWNS, painted from the islands' LvBar* tokens and repainted IN PLACE on a theme change
// (r3-all fix, the Engineering Manager's t_c24578 on the CEO's word t_bf1e84).
//
// Why: r3-all run 46519094348 lost Mantle's task manager at its first open. ListTheme wrote a Button's Resources keys on a
// window that already had its content, re-writing a key it had set a moment before, with the theme dictionary's own
// shared brush instances (IslandsInk.Token hands those out): COMException 0x800F0902 from IMap.Insert, the window never
// opened. The rule from here on, for the R3 windows (task manager, Settings, the notes pad):
//   * a control's Resources keys are written ONCE, when the control is made, before it is in a live tree (Dress);
//   * every brush put there is a NEW SolidColorBrush the surface owns, never a theme dictionary's instance;
//   * a theme change sets each owned brush's Color (Theme). Every reference stays live; nothing is inserted into or
//     replaced in any ResourceDictionary.
// A control remade on a theme change (rows, tabs, state boxes) takes Loose brushes: owned, painted once, not kept here,
// so this list does not grow with every remake.
using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Shell.Levitate;

internal sealed class OwnedInk
{
    /// The islands accent and the ink on it (IslandsInk.Accent), as keys of their own.
    public const string AccentKey = "@accent", AccentOnKey = "@accent-on";

    readonly List<(SolidColorBrush Brush, string Key)> _kept = new();
    readonly Action<string>? _log;
    bool _dark;

    public OwnedInk(bool dark, Action<string>? log) { _dark = dark; _log = log; }

    public bool Dark => _dark;

    /// How many brushes this surface repaints on a theme change.
    public int Count => _kept.Count;

    /// A new brush in the token's colour (its Opacity <paramref name="opacity"/>), repainted by <see cref="Theme"/>.
    /// An empty key is a clear brush, never repainted.
    public SolidColorBrush Of(string key, double opacity = 1)
    {
        var b = Loose(key, opacity);
        if (key.Length > 0) _kept.Add((b, key));
        return b;
    }

    /// A new brush in the token's colour now, NOT repainted: for a control that is made again on a theme change.
    public SolidColorBrush Loose(string key, double opacity = 1) => new(ColorOf(_dark, key)) { Opacity = opacity };

    /// The theme changed: every kept brush takes its token's colour in it (Opacity is the brush's own and stays).
    public void Theme(bool dark)
    {
        _dark = dark;
        foreach (var (b, k) in _kept) b.Color = ColorOf(dark, k);
    }

    /// The colour of a kept brush for <paramref name="key"/> now (the first one), for the --test theme line; null if none.
    public global::Windows.UI.Color? Now(string key)
    {
        foreach (var (b, k) in _kept) if (k == key) return b.Color;
        return null;
    }

    global::Windows.UI.Color ColorOf(bool dark, string key) => key switch
    {
        "" => default,
        AccentKey => IslandsInk.Accent(dark, _log).Acc,
        AccentOnKey => IslandsInk.Accent(dark, _log).On,
        _ => IslandsInk.Color(dark, key, _log),
    };

    /// <summary>A Button's lightweight-styling keys, written ONCE while the button is not yet in a live tree: its rest fill
    /// (<paramref name="fill"/>, "" = clear), the hover and pressed fills, a clear border, and its ink (its hover ink
    /// <paramref name="hoverInk"/> and pressed ink <paramref name="pressedInk"/> when given). <paramref name="keep"/>: the brushes are repainted on a theme change
    /// (a control that lives as long as its window); else Loose (a control made again on a theme change). <paramref name="disabled"/>:
    /// the disabled keys too, clear with the rest ink unless <paramref name="disabledFill"/> / <paramref name="disabledInk"/> say
    /// otherwise (say them here, never by writing the key again afterwards). A button
    /// already in a live tree is left as it is and said, never written.</summary>
    public bool Dress(Button b, string fill, string ink, bool keep, string hover = "LvBarFillHover", string pressed = "LvBarFillPressed",
        string? hoverInk = null, string? pressedInk = null, double fillOpacity = 1, bool disabled = false,
        string? disabledFill = null, string? disabledInk = null)
    {
        if (b.XamlRoot != null)
        {
            _log?.Invoke("ink: a button already in its window was not dressed again (" + (Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(b) is { Length: > 0 } id ? id : "no id") + "); its resources are never re-written");
            return false;
        }
        SolidColorBrush mk(string k, double o) => keep ? Of(k, o) : Loose(k, o);
        var rest = mk(fill, fill.Length == 0 ? 1 : fillOpacity);
        var r = b.Resources;
        r["ButtonBackground"] = rest;
        r["ButtonBackgroundPointerOver"] = mk(hover, 1);
        r["ButtonBackgroundPressed"] = mk(pressed, 1);
        var clear = new SolidColorBrush(default);
        foreach (var k in new[] { "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) r[k] = clear;
        r["ButtonForeground"] = mk(ink, 1);
        r["ButtonForegroundPointerOver"] = mk(hoverInk ?? ink, 1);
        r["ButtonForegroundPressed"] = mk(pressedInk ?? ink, 1);
        if (disabled)
        {
            r["ButtonBackgroundDisabled"] = disabledFill == null ? clear : mk(disabledFill, 1);
            r["ButtonBorderBrushDisabled"] = clear;
            r["ButtonForegroundDisabled"] = mk(disabledInk ?? ink, 1);
        }
        b.Background = rest;
        if (b.Content is TextBlock t) t.ClearValue(TextBlock.ForegroundProperty);   // the button's own foreground drives the text
        return true;
    }

    /// "#AARRGGBB" of a colour, for --test lines (no colour is written in code: this only prints one).
    public static string Hex(global::Windows.UI.Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}
