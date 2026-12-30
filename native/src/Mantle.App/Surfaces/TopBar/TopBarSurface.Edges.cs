using System;
using System.Collections.Generic;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App.Surfaces.TopBar;

// What the top bar's page has round its rows: the roles a screen reader hears (TOP-003), a dropdown's edges in the two
// themes (TOP-187/188), the open menu over a redraw (TOP-199), the name box's look (TOP-200), the re-fit when the right
// side changes width by itself (TOP-009) and the words for a bar without the desktop behind it (TOP-181).
// Closed, none of it costs anything: no element, no timer.
internal sealed partial class TopBarSurface
{
    // ------------------------------------------------------------------ roles
    static void MenuRole(Button b, string? opens = "Opens a menu")
    {
        AutomationProperties.SetAutomationControlType(b, AutomationControlType.MenuItem);
        if (opens != null) AutomationProperties.SetHelpText(b, opens);
    }

    // ------------------------------------------------------------------ a dropdown's edges
    /// The room --lg-shadow's farthest layer needs under its box: 26 down + 56 blur - 28 spread.
    const double ShadowAir = 56;
    const int EdgesSettleMs = 100;
    /// Made shadows by size, for the open menu only: a redraw per arrow key draws no picture again. null = being drawn, off
    /// the UI thread.
    readonly Dictionary<(int W, int H, double Scale), WriteableBitmap?> _shadows = new();
    int _shadowsOf;   // one more with each menu closed or repainted: a picture asked for before it is not kept
    DispatcherQueueTimer? _edgesT;
    Dd? _edgesOf;

    /// Light: --lg-shadow under the box. Dark: no shadow, the 1 px lip inside its top edge. Neither takes the pointer.
    void Edges(Dd dd)
    {
        if (_dark && dd.Lip == null)
        {
            dd.Lip = new Border
            {
                BorderBrush = Br("LgLip"), BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false,
                CornerRadius = new CornerRadius(Math.Max(0, dd.Box.CornerRadius.TopLeft - 1)), Opacity = dd.Box.Opacity,
            };
            _menus.Children.Insert(_menus.Children.IndexOf(dd.Box) + 1, dd.Lip);
        }
        else if (!_dark && dd.Shadow == null)
        {
            // the picture in a box of its own: the box shows, moves and fades with the dropdown, the picture has its own fade
            dd.Shadow = new Grid { IsHitTestVisible = false, Opacity = dd.Box.Opacity, Children = { new Image { Stretch = Stretch.Fill } } };
            _menus.Children.Insert(_menus.Children.IndexOf(dd.Box), dd.Shadow);
        }
        double w = dd.Box.ActualWidth, h = dd.Box.ActualHeight;
        if (w <= 0 || h <= 0) return;
        EdgesAt(dd, w, h);
        if (dd.Shadow is not Grid { Children: [Image img] }) return;
        double scale = _root.XamlRoot?.RasterizationScale is double s && s > 0 ? s : 1;
        int pw = (int)Math.Ceiling((w + 2 * ShadowAir) * scale), ph = (int)Math.Ceiling((h + 2 * ShadowAir) * scale);
        if (!_shadows.TryGetValue((pw, ph, scale), out var bmp))
        {
            var key = (pw, ph, scale);
            int of = _shadowsOf;
            _shadows[key] = null;
            CssShadow.Later(_win.DispatcherQueue, "a dropdown's shadow", pw, ph, scale, new[] { new CssShadow.Box(ShadowAir, ShadowAir, w, h, dd.Box.CornerRadius.TopLeft) }, CssShadow.LightLg, (made, why) =>
            {
                if (of != _shadowsOf) return;
                if (made == null) { _shadows.Remove(key); _ctx.Log.Line("a dropdown's shadow could not be drawn (" + why + ")"); return; }
                _shadows[key] = made;
                if (_test) _ctx.Log.Line(FormattableString.Invariant($"dropdown shadow drawn: {w:0} x {h:0} DIP"));
                _shadowLate = true;
                try { foreach (var open in _dds.ToArray()) if (open.Shadow != null) Edges(open); }   // whatever has that size by now
                finally { _shadowLate = false; }
            });
        }
        if (bmp == null || img.Source == bmp) return;   // until it is made: none yet, or the one before it, stretched
        bool first = img.Source == null;
        img.Source = bmp;
        if (first && _shadowLate) CssShadow.Arrive(img);
    }
    bool _shadowLate;   // the shadow comes after its dropdown is up: it fades in

    void EdgesAt(Dd dd, double w, double h)
    {
        double x = Canvas.GetLeft(dd.Box), y = Canvas.GetTop(dd.Box);
        if (dd.Lip is { } lip) { Canvas.SetLeft(lip, x + 1); Canvas.SetTop(lip, y + 1); lip.Width = Math.Max(0, w - 2); lip.Height = Math.Max(0, h - 2); }
        if (dd.Shadow is { } sh) { Canvas.SetLeft(sh, x - ShadowAir); Canvas.SetTop(sh, y - ShadowAir); sh.Width = w + 2 * ShadowAir; sh.Height = h + 2 * ShadowAir; }
    }

    /// App power's box unfolds: its edges stretch with it, and the shadow is drawn once at the size it stops at.
    void EdgesFollow(Dd dd)
    {
        if (!_dds.Contains(dd)) return;
        EdgesAt(dd, dd.Box.ActualWidth, dd.Box.ActualHeight);
        if (dd.Shadow == null) return;
        _edgesOf = dd;
        if (_edgesT == null)
        {
            _edgesT = _win.DispatcherQueue.CreateTimer();
            _edgesT.Interval = TimeSpan.FromMilliseconds(EdgesSettleMs); _edgesT.IsRepeating = false;
            _edgesT.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                if (_edgesOf is { } d && _dds.Contains(d)) Edges(d);
            };
        }
        _edgesT.Stop(); _edgesT.Start();
    }

    void EdgesDown() { _edgesT?.Stop(); _edgesOf = null; _shadows.Clear(); _shadowsOf++; }

    // ------------------------------------------------------------------ a row's face
    /// Light and dark: the wash under the chosen row. Dark also marks the row whose submenu is open, or that is held down:
    /// the deeper wash and a 1 px line inside it (the padding gives the line its room, so no word moves).
    void RowFace(Button b, bool sel, bool held)
    {
        bool deep = _dark && held;
        b.Background = deep ? Br("LgPress") : sel ? Br("LgHover") : ClearBrush();
        b.BorderThickness = new Thickness(deep ? 1 : 0);
        if (deep) b.BorderBrush = Br("LgEdgeOut");
        if (_dark) b.Padding = deep ? new Thickness(9, 4, 9, 4) : new Thickness(10, 5, 10, 5);
    }

    /// The name box typed in a menu: a quiet field with the accent's line, the same under the pointer and while typing.
    void NameBoxLook(TextBox box)
    {
        box.Height = box.MinHeight = TopBarIslands.NameBoxH(_dark);
        box.Padding = new Thickness(TopBarIslands.NameBoxPadX(_dark), 0, TopBarIslands.NameBoxPadX(_dark), 0);
        box.CornerRadius = new CornerRadius(TopBarIslands.NameBoxRadius(_dark));
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.BorderThickness = new Thickness(1);
        Brush face = Br(_dark ? "LgField" : "LgFillStrong"), line = Br(_dark ? "LgAccLine" : "LgAcc");
        box.Background = face; box.BorderBrush = line;
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" }) box.Resources[k] = face;
        foreach (var k in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" }) box.Resources[k] = line;
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
    }

    // ------------------------------------------------------------------ the open menu over a redraw
    /// The titles were laid anew under an open menu: it closes only when what it hangs from is no longer there.
    void OpenFollows(int was)
    {
        if (_open is not { } o || _fitShown == was || o.Tool != null || o.Stat != null) return;
        if (o.IsMore || o.Ti >= _fitShown) CloseAll(true, "the titles no longer fit as they did");
    }

    /// TOP-199: the theme changed with a menu open: it is laid out again where its title now stands, in the new theme's
    /// sizes; the window is asked for the new height, and Reveal waits for it as for any menu.
    void RepaintOpen()
    {
        if (_open is not { } o) return;
        _shadows.Clear(); _shadowsOf++;
        _root.UpdateLayout();
        if (o.Tool == null && o.Stat == null) o.Stack[0].X = TitleX(o.Ti);
        PaintTitles();
        RenderMenus();
        _ctx.Log.Line("the open menu is drawn again in the new theme");
    }

    // ------------------------------------------------------------------ the right side's own width
    /// The room the titles were last fitted to (DIP).
    double _fitRoom = double.NaN;
    bool _refitAsked;

    /// TOP-009: the stats or the tools changed width by themselves (a longer figure, a font arriving late): the titles are
    /// fitted again, once per change, and only when their room really is another one. Electron looks once a second.
    void RefitSoon()
    {
        if (_refitAsked || !_shown || double.IsNaN(_fitRoom)) return;
        _refitAsked = _win.DispatcherQueue.TryEnqueue(() =>
        {
            _refitAsked = false;
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _openKey != null || _statsHost == null || _toolsHost == null) return;
            double now = TopBarIslands.LeftRoom(_root.ActualWidth, _statsHost.DesiredSize.Width, _toolsHost.DesiredSize.Width) + TopBarIslands.LeftGap;
            if (TopBarIslands.RefitFor(_fitRoom, now)) Fit();
        });
    }

    // ------------------------------------------------------------------ no desktop behind the bar
    string? _glassWhy;

    /// TOP-181: said first in the Mantle menu for as long as it lasts, and once on the strip when it begins.
    void GlassSaid()
    {
        string? why = TopBarModel.GlassWhy(_glass?.State);
        if (why == _glassWhy) return;
        _glassWhy = why;
        RefreshTitles();
        if (why != null) SetNote(TopBarModel.GlassNote(why));
    }
}
