using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Look;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.TopBar;

// Lane r19-topbar-stats: per-item ink on the bare top bar (look-sync CONTRACT DRAFT "v2 Mantle (native): per-item ink on
// the bare top bar", topbar-ink 9905d43; the CEO via the EM t_72eab1). The pick itself is Core's TopBarInk (pure, tested).
//  - Each item (a menu title, a stat, a tool, the note, the "»") is keyed by its automation id and wears one side: the
//    light ink (the dark theme's LvBar* set) or the dark ink (the light theme's), through Ib(id, lg). An item not decided
//    yet wears the theme's own side, so the electron face and a plain fill (no picture) look as before.
//  - Decided again only when the ground is: the glass layer's Relaid (the picture, its tint/Dim, the theme, a move, plain)
//    and a layout change (SayLayout), plus a stat turning warn or back (its inks change). Never per frame at rest.
//  - A re-drawn item (the stats every second, any Render) reads its last side from _side, so it never flashes.
//  - NOTHING is painted behind an item to help it read: only Foreground / Stroke inks change here (no Background, film,
//    separation, tint, scrim or shadow; TopBarIslandsSpecTests checks this file). No contrast promise; the items under
//    4.5:1 are logged by InkBelowLog (ids only, at most once a minute and on each change).
internal sealed partial class TopBarSurface
{
    readonly Dictionary<string, InkSide> _side = new();
    readonly InkBelowLog _below = new();
    string _inkSaid = "";

    /// An item's side now: the one decided last, else the theme's own.
    InkSide SideOf(string id) => _side.TryGetValue(id, out var s) ? s : TopBarInk.ThemeSide(_dark);

    /// An item's brush for an Lg key: in the new look its LvBar* token from the side it wears (light ink = the dark theme's
    /// set); the electron face keeps the Lg key.
    Brush Ib(string id, string lg) => _islands ? IslandsInk.Token(SideOf(id) == InkSide.Light, LvFor(lg), _ctx.Log.Line) : Br(lg);

    static Rgba Rgba8(global::Windows.UI.Color c) => new(c.R, c.G, c.B, c.A / 255.0);

    /// An item's inks on each side: ink and ink-2, and the warn pair for a warn word.
    InkSet InksFor(bool warn)
    {
        var keys = warn ? new[] { "LvBarInk", "LvBarInk2", "LvBarWarn" } : new[] { "LvBarInk", "LvBarInk2" };
        return new InkSet(keys.Select(k => Rgba8(IslandsInk.Color(true, k, _ctx.Log.Line))).ToArray(),
                          keys.Select(k => Rgba8(IslandsInk.Color(false, k, _ctx.Log.Line))).ToArray());
    }

    /// The items on the bar now, with their automation ids.
    IEnumerable<FrameworkElement> InkItems()
    {
        foreach (var p in new Panel[] { _left, _right, _tools })
        {
            if (p == null) continue;
            foreach (var c in p.Children)
                if (c is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) is { Length: > 0 }) yield return fe;
        }
    }

    bool IsWarn(string id) =>
        id == "topbar.note" || (id.StartsWith("topbar.stat.", StringComparison.Ordinal) && _cells.TryGetValue(id["topbar.stat.".Length..], out var cell) && cell.Ink == "LgWarn");

    /// Decide every item's side from the ground as laid now (TopBarInk.Pick); re-draw the strip only if a side changed.
    void Inks(string why)
    {
        if (!_islands || _ctx == null) return;
        var laid = _glass?.Laid;
        if (laid is not { } l)
        {
            // no picture: the plain fill is the theme's own face, so every item goes back to the theme's ink
            if (_side.Count == 0) return;
            _side.Clear();
            Say(why, "no picture under the bar: every item wears the theme's ink", new List<(string, double)>());
            Render();
            return;
        }
        if (!Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var wr)) return;
        double s = Math.Max(1, Mantle.App.Native.Win32.GetDpiForWindow(_hwnd)) / 96.0;
        bool changed = false;
        var below = new List<(string, double)>();
        int light = 0, dark = 0;
        var plain = InksFor(false); var warn = InksFor(true);
        foreach (var el in InkItems())
        {
            double w = el.ActualWidth;
            if (!(w > 0)) continue;
            string id = AutomationProperties.GetAutomationId(el);
            double x = el.TransformToVisual(_root).TransformPoint(default).X;
            int x0 = (int)Math.Floor(wr.Left + x * s) - l.MonLeft, x1 = (int)Math.Ceiling(wr.Left + (x + w) * s) - l.MonLeft;
            InkSide? prev = _side.TryGetValue(id, out var ps) ? ps : null;
            var pick = TopBarInk.Pick(l.Ground.Under(x0, x1, l.Alpha), IsWarn(id) ? warn : plain, prev, TopBarInk.ThemeSide(_dark));
            if (prev != pick.Side) { _side[id] = pick.Side; changed |= SideOfWas(prev) != pick.Side; }
            if (pick.Side == InkSide.Light) light++; else dark++;
            if (!pick.NoGround && pick.Worst < TopBarInk.Need) below.Add((id, pick.Worst));
        }
        Say(why, $"{light} item(s) in the light ink, {dark} in the dark ink (Dim {l.Alpha:0.00})", below);
        if (changed) Render();
    }

    /// What the item showed before this pick: its last side, else the theme's (so a first pick equal to the theme's own
    /// side re-draws nothing).
    InkSide SideOfWas(InkSide? prev) => prev ?? TopBarInk.ThemeSide(_dark);

    void Say(string why, string what, List<(string, double)> below)
    {
        string sides = string.Join(", ", _side.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + " " + (k.Value == InkSide.Light ? "light" : "dark")));
        string said = what + (sides.Length > 0 ? ": " + sides : "");
        if (said != _inkSaid) { _inkSaid = said; _ctx.Log.Line($"ink ({why}): {said}"); }
        if (_below.Next(below, Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency) is { } line) _ctx.Log.Line(line);
    }
}
