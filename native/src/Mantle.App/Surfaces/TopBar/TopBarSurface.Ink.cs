using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.TopBar;

// Per-item ink on the bare top bar (look-sync CONTRACT "v2 Mantle (native): per-item ink on the bare top bar", topbar-ink
// 09fce99 on 9905d43; the CEO via the EM t_be24e4 / t_dbdf57). The pick and when it runs are Core's (TopBarInk, InkPlan:
// pure, tested).
//  - Each item (a menu title, a stat, a tool, the note, the "»") is keyed by its automation id and wears one side. Every
//    text and icon role on it (ink, ink-2, ink-3) draws in that side's FULL-strength ink, #EEF6F7 or #0F1E21 (no ink-2 on
//    the bare bar); a warn role draws in #E3C47E (light side) or #4C3300 (dark side). Hover and pressed fills keep their
//    LvBar* tokens for the side.
//  - Decided again only when the ground is: the glass layer's Relaid and a layout change (SayLayout), plus a stat or the
//    notes button turning warn or back. InkPlan then reads nothing unless the picture, Dim, the layout or the Brightness
//    check moved, so a theme change over the same picture and Dim decides nothing. Never per frame at rest.
//  - The Brightness check (look glass.<theme>.dimAuto, LevitateDim.Read) off: every item wears the light ink.
//  - A re-drawn item (the stats every second, any Render) reads its last side from the plan, so it never flashes. An item
//    never decided wears the light ink over a picture, and the theme's ink over the plain fill (no picture). An item's
//    FIRST decision always re-draws (InkRound.Changed): it may have been drawn on the plain fill before the picture was laid.
//  - NOTHING is painted behind an item to help it read: only Foreground / Stroke inks change here (TopBarIslandsSpecTests
//    checks this file). No contrast promise; the items under 4.5:1 are logged by InkBelowLog (ids only, at most once a
//    minute and on each change).
internal sealed partial class TopBarSurface
{
    readonly InkPlan _plan = new();
    readonly InkBelowLog _below = new();
    string _inkSaid = "";
    readonly Dictionary<(InkSide, bool), SolidColorBrush> _inkBrush = new();

    /// An item's side now: the one decided last, else the light ink over a picture, else (a plain fill) the theme's.
    InkSide SideOf(string id) => _plan.SideOf(id) ?? (_glass?.Laid is null ? TopBarInk.ThemeSide(_dark) : InkSide.Light);

    /// An item's brush for an Lg key. In the new look: every text and icon role is its side's full-strength ink, a warn
    /// role its side's warn ink (TopBarInk.InkOf), the hover / pressed fills their LvBar* token for the side. The electron
    /// face keeps the Lg key.
    Brush Ib(string id, string lg)
    {
        if (!_islands) return Br(lg);
        var side = SideOf(id);
        return lg switch
        {
            "LgInk" or "LgInk2" or "LgInk3" => InkBrush(side, false),
            "LgWarn" => InkBrush(side, true),
            _ => IslandsInk.Token(side == InkSide.Light, LvFor(lg), _ctx.Log.Line),
        };
    }

    /// One shared brush per (side, warn): the contract's four inks, opaque.
    SolidColorBrush InkBrush(InkSide side, bool warn)
    {
        if (_inkBrush.TryGetValue((side, warn), out var b)) return b;
        var c = TopBarInk.InkOf(side, warn);
        b = new SolidColorBrush(new global::Windows.UI.Color { A = 255, R = (byte)c.R, G = (byte)c.G, B = (byte)c.B });
        _inkBrush[(side, warn)] = b;
        return b;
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

    /// Does the item use a warn ink now: the note, a stat in its warn ink, the notes button after a failed save (its dot).
    bool IsWarn(string id) =>
        id == "topbar.note"
        || (id == "topbar.tool.notes" && TopBarModel.NotesButton(_notesView).Bad)
        || (id.StartsWith("topbar.stat.", StringComparison.Ordinal) && _cells.TryGetValue(id["topbar.stat.".Length..], out var cell) && cell.Ink == "LgWarn");

    /// The Brightness check switch for the theme in effect (look glass.&lt;theme&gt;.dimAuto; on unless saved off).
    bool BrightnessCheck() => LevitateDim.Read(Mantle.App.Shell.Glass.DesktopGlass.Look?.Values, _dark ? "dark" : "light").Auto;

    /// Decide every item's side from the ground as laid now (Core InkPlan); re-draw the strip only if a side changed.
    void Inks(string why)
    {
        if (!_islands || _ctx == null) return;
        var laid = _glass?.Laid;
        if (laid is not { } l)
        {
            // no picture: the plain fill is the theme's own face, so every item goes back to the theme's ink
            if (!_plan.Forget()) return;
            Say(why, "no picture under the bar: every item wears the theme's ink", new List<(string, double)>());
            Render();
            return;
        }
        if (!Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var wr)) return;
        double s = Math.Max(1, Mantle.App.Native.Win32.GetDpiForWindow(_hwnd)) / 96.0;
        var items = new List<InkItem>();
        foreach (var el in InkItems())
        {
            double w = el.ActualWidth;
            if (!(w > 0)) continue;
            string id = AutomationProperties.GetAutomationId(el);
            double x = el.TransformToVisual(_root).TransformPoint(default).X;
            int x0 = (int)Math.Floor(wr.Left + x * s) - l.MonLeft, x1 = (int)Math.Ceiling(wr.Left + (x + w) * s) - l.MonLeft;
            items.Add(new InkItem(id, x0, x1, IsWarn(id)));
        }
        bool check = BrightnessCheck();
        var r = _plan.Decide(l.Ground, l.Alpha, check, items);
        if (!r.Decided) return;   // the picture, Dim, the layout and the check are as last decided (a theme change, a move)
        Say(why, $"{r.Light} item(s) in the light ink, {r.Dark} in the dark ink (Dim {l.Alpha:0.00}{(check ? "" : "; the Brightness check is off, so the light ink")})", r.Below.ToList());
        if (r.Changed) Render();
    }

    void Say(string why, string what, List<(string, double)> below)
    {
        string sides = string.Join(", ", _plan.Sides.Select(k => k.Key + " " + (k.Value == InkSide.Light ? "light" : "dark")));
        string said = what + (sides.Length > 0 ? ": " + sides : "");
        if (said != _inkSaid) { _inkSaid = said; _ctx.Log.Line($"ink ({why}): {said}"); }
        if (_below.Next(below, Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency) is { } line) _ctx.Log.Line(line);
    }
}
