using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.TopBar;

// Lane daily-driver (docs/lanes/daily-driver-cut.md): the notes button follows notes.state (TOP-173), ui/topbar/topbar.js
// on Electron master 6f5735bb (:836 the listener, :168-169 the button; model.js:322-329 notesButton = Core's
// TopBarModel.NotesButton): the tooltip counts the notes, the button is pressed while the pad is open, and a failed
// save turns it amber with a dot (topbar.css:309-310). The pad itself is the notes feature's (NotesFeature).
internal sealed partial class TopBarSurface
{
    /// The last notes.state (NotesFeature.State); null until the feature answers (then the plain button).
    JsonObject? _notesView;

    /// From InstallMenus: notes.state is replayed (NotesFeature.cs:125), so the current state arrives at once.
    void InstallNotes()
    {
        NotesAnchor = NotesAnchorNow;   // round 3b: the notes pad sits under this bar's notes button
        _subs.Add(_ctx.On<JsonElement>("notes.state", st =>
        {
            bool wasBad = TopBarModel.NotesButton(_notesView).Bad;
            _notesView = st.ValueKind == JsonValueKind.Object ? JsJson.FromElement(st) as JsonObject : null;
            RenderRight(); Fit();   // topbar.js:836 renderStats
            // its warn dot came or went: the item's inks changed, so its side is decided again (TopBarSurface.Ink.cs)
            if (TopBarModel.NotesButton(_notesView).Bad != wasBad) Inks("the notes button's warn ink changed");
        }));
    }

    /// The notes button as drawn now (RenderRight makes it again on every redraw of the right side).
    Button? _notesBtn;

    /// TOP-174 (topbar.js:216-227 toolClick): any open menu closes first (no refocus); then notes.toggle with the button's
    /// right edge on the screen (DIP, window.screenX + rect.right), the focused app to give the keyboard back to, the
    /// way it came, and whether the pad was open BEFORE this click (the click's own focus change may have closed it
    /// already; NotesFeature.Toggle then leaves it closed). A refusal shows "Quick notes: <reason>" on the strip ONCE
    /// per run (NotesRefusal); every later refusal is one log line only.
    async void OnNotesPress()
    {
        bool wasOpen = TopBarModel.NotesButton(_notesView).Open;
        if (_open != null) CloseAll(false, "the notes button");
        var args = new JsonObject { ["x"] = NotesX(), ["app"] = _focus?["hwnd"]?.DeepClone(), ["via"] = "the top bar", ["wasOpen"] = wasOpen };
        var r = await _ctx.CallAsync("notes.toggle", args);
        bool ok = r.Ok && !(r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var k) && k.ValueKind == JsonValueKind.False);
        string? why = r.Ok ? (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("reason", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString() : null) : r.Error;
        string? note = ok ? null : NotesRefusal.Next(why);
        _ctx.Log.Line("tool pressed: notes" + (ok ? (wasOpen ? " (was open)" : "") : " (refused: " + (why == null ? "no reason" : TopBarMenu.LogNote(why, _test)) + (note == null ? "; " + NotesRefusalNote.AlreadySaid : "") + ")"));
        if (note != null) SetNote(note);
    }

    /// The refused-notes note shows once per app process, not per surface: a top bar destroyed and made again in the same
    /// run (SurfaceHost.Slot.Create after Destroy) must not show it twice, so this is static.
    static readonly NotesRefusalNote NotesRefusal = new();

    /// The notes button's right edge in screen DIP (the window's physical left over its scale, plus the button's right
    /// in the window); null when either cannot be read.
    double? NotesX()
    {
        if (_notesBtn is not { } b || !(b.ActualWidth > 0)) return null;
        if (!Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var wr)) return null;
        double s = Math.Max(1, Mantle.App.Native.Win32.GetDpiForWindow(_hwnd)) / 96.0;
        return Math.Round(wr.Left / s + b.TransformToVisual(_root).TransformPoint(default).X + b.ActualWidth);
    }

    /// <summary>Round 3b: the live top bar's notes button for the notes pad's place (NotesPadPlace): its right edge and the
    /// bar's bottom, both in screen DIP; null while the bar is hidden or the button is not laid out. Read on the shell UI
    /// thread (every shell surface's); from any other thread it answers null.</summary>
    internal static Func<(double Right, double Bottom)?>? NotesAnchor;

    (double Right, double Bottom)? NotesAnchorNow()
    {
        if (!_shown || !_ctx.Dispatcher.HasThreadAccess || NotesX() is not double x) return null;
        if (!Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var wr)) return null;
        double s = Math.Max(1, Mantle.App.Native.Win32.GetDpiForWindow(_hwnd)) / 96.0;
        return (x, Math.Round(wr.Top / s) + TopBarRules.BarDip);
    }

    /// From Destroy: a destroyed bar is no anchor.
    void NotesGone() { if (NotesAnchor == (Func<(double Right, double Bottom)?>)NotesAnchorNow) NotesAnchor = null; }   // same method, same bar: equal

    /// topbar.css:310 .t.tool.bad::after: a 5 DIP warn dot 3 DIP right of the glyph.
    StackPanel NotesBadFace(UIElement glyph)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        row.Children.Add(glyph);
        row.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = Ib("topbar.tool.notes", "LgWarn"), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
