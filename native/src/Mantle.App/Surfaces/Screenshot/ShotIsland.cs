using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>
/// One floating island on the capture overlay (the mode bar, the hint, the size pill, the failed panel): the levitate layers, its
/// content over them, and the float shadow behind, which takes no part in layout. The shadow is made off the UI thread and kept
/// per size (the bar has one size, the hint about ten).
/// </summary>
internal sealed partial class ShotIsland : Grid
{
    // The float shadow's room round an island (the same as the clipboard panel's and the notes pad's).
    const double RoomX = 44, RoomTop = 12, RoomBottom = 88;
    const int KeptShadows = 24;
    static readonly Dictionary<string, WriteableBitmap> Shadows = new();

    readonly LevitatePanel _glass;
    readonly Image? _shadow;
    readonly double _radius;
    readonly AutomationControlType _type;
    string _shadowKey = "";

    public ShotIsland(string name, double radius, AutomationControlType type, UIElement content, Action<string> log, bool shadow = true)
    {
        _radius = radius;
        _type = type;
        _glass = new LevitatePanel(name, new CornerRadius(radius));
        if (shadow)
        {
            _shadow = new Image { IsHitTestVisible = false, Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill };
            var hold = new Canvas { IsHitTestVisible = false };                       // a canvas asks for no size, so the shadow never widens the island
            Canvas.SetLeft(_shadow, -RoomX); Canvas.SetTop(_shadow, -RoomTop);
            hold.Children.Add(_shadow);
            Children.Add(hold);
        }
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(default(global::Windows.UI.Color));   // its gaps are the island's, not the page's
        foreach (var l in _glass.Layers) Children.Add(l);
        Children.Add(content);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);     // over an island the pointer is an arrow, not the pick's cross
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new LauncherPeer(this, _type);

    /// The glass at the island's place on its monitor (DIP).
    public void Glass(double vw, double vh, double x, double y, double w, double h, bool dark) => _glass.Place(vw, vh, x, y, w, h, dark);

    /// After a layout pass: the glass and the shadow where the island is now.
    public void Settle(UIElement page, double vw, double vh, double scale, bool dark)
    {
        if (Visibility != Visibility.Visible || ActualWidth < 1 || ActualHeight < 1) return;
        var at = TransformToVisual(page).TransformPoint(default);
        _glass.Place(vw, vh, at.X, at.Y, ActualWidth, ActualHeight, dark);
        Shadow(ActualWidth, ActualHeight, scale);
    }

    void Shadow(double w, double h, double scale)
    {
        if (_shadow == null) return;
        int wp = (int)Math.Ceiling((w + 2 * RoomX) * scale), hp = (int)Math.Ceiling((h + RoomTop + RoomBottom) * scale);
        string key = FormattableString.Invariant($"{wp}x{hp}@{scale}r{_radius}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        _shadow.Width = wp / scale; _shadow.Height = hp / scale;
        if (Shadows.TryGetValue(key, out var have)) { _shadow.Source = have; return; }
        _shadow.Source = null;
        var boxes = new[] { new CssShadow.Box(RoomX, RoomTop, w, h, _radius) };
        var dq = DispatcherQueue.GetForCurrentThread();
        _ = Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, scale, boxes, LevitateShadow.Float);
            dq?.PostUi("a screenshot island's shadow", () =>
            {
                if (!Shadows.TryGetValue(key, out var bmp))
                {
                    if (Shadows.Count >= KeptShadows) Shadows.Clear();
                    Shadows[key] = bmp = CssShadow.FromPixels(px, wp, hp);
                }
                if (key == _shadowKey) _shadow.Source = bmp;
            });
        });
    }

    public void Theme(bool dark) => _glass.Theme(dark);

    /// The overlay was parked: the glass does no work until it is placed again.
    public void Down() => _glass.Down();

    public void Release() => _glass.Release();
}
