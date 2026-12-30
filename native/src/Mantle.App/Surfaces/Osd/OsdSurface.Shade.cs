using System;
using Mantle.App.Native;
using Mantle.Core.Look.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Screenshot;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Osd;

// The window ends at the pane (WindowKinds.ClipToShape), so a click beside it goes to the app under it; the light shadow round
// the pane is a picture in a window of its own that no click ever meets, the screenshot card's way (ClickThroughPicture).
internal sealed partial class OsdSurface
{
    ClickThroughPicture? _shade;
    (int X, int Y, int W, int H, int R) _shape;
    bool _shadeDrawn, _shadeSaid, _shadeFades;
    double _shadeOutAt;
    int _shadeOutMs, _shadeW, _shadeH;
    double _scale = 1;   // of the display it was placed on
    /// The curve the pane goes out with (IOsdHudView.Out).
    static readonly Bezier FadeEase = new(.22, .68, .30, 1);

    void MakeShade()
    {
        _shape = default; _shadeSaid = false;
        if (!Host.Quiet) _shade = new ClickThroughPicture("Mantle shadow (volume)");
    }

    void DropShade()
    {
        StopShadeFade();
        _shade?.Dispose(); _shade = null; _shadeDrawn = false;
    }

    /// The window's shape for the size it has: the pane and one pixel round it, so the half-covered pixels of its round corners
    /// are not cut off.
    void Shape()
    {
        if (_win == null || !GetWindowRect(_hwnd, out var r)) return;
        double s = _scale;
        int m = (int)Math.Floor(M * s) - 1, w = r.Right - r.Left - 2 * m, h = r.Bottom - r.Top - 2 * m;
        var to = (m, m, w, h, (int)Math.Round(_pane.CornerRadius.TopLeft * s) + 1);
        if (w <= 0 || h <= 0 || to == _shape) return;
        if (WindowKinds.ClipToShape(_hwnd, m, m, w, h, to.Item5)) _shape = to;
        else ShadeFailed("Windows did not take its shape: a click on its shadow stays with it");
    }

    /// Right under the pop-up, where that is at this moment, and as strong as it is.
    void PutShade()
    {
        if (_shade == null) return;
        if (!_shown || !_shadeDrawn || _dark || !Win32.IsWindowVisible(_hwnd) || !GetWindowRect(_hwnd, out var r)) { _shade.Hide(); return; }
        // drawn for another size (the panel has just opened): not shown until its own is there
        if (Math.Abs(r.Right - r.Left - _shadeW) > 2 || Math.Abs(r.Bottom - r.Top - _shadeH) > 2) { _shade.Hide(); return; }
        double alpha = _shadeFades ? 1 - FadeEase.Y((BarFollow.Now - _shadeOutAt) / _shadeOutMs) : _pane.Opacity;
        if (!_shade.Put(r.Left, r.Top, alpha, _hwnd)) { _shade.Hide(); ShadeFailed("the light shadow was not drawn by Windows"); }
    }

    /// The pane goes out over this long: its shadow with it, a frame at a time.
    void FadeShade(int ms)
    {
        StopShadeFade();
        if (_shade is not { Visible: true }) return;
        (_shadeOutAt, _shadeOutMs, _shadeFades) = (BarFollow.Now, Math.Max(1, ms), true);
        CompositionTarget.Rendering += ShadeFrame;
    }

    void ShadeFrame(object? sender, object e)
    {
        if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed) PutShade();
    }

    void StopShadeFade()
    {
        if (!_shadeFades) return;
        _shadeFades = false;
        CompositionTarget.Rendering -= ShadeFrame;
    }

    void ShadeFailed(string why)
    {
        if (_shadeSaid) return;
        _shadeSaid = true;
        _ctx.Log.Line(why);
    }
}
