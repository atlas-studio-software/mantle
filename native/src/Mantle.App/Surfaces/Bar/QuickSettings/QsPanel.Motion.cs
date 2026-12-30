using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Mantle.Core.Features.QuickSettings;

namespace Mantle.App.Surfaces.Bar.QuickSettings;

/// <summary>
/// The tiles' motion (ui/bar/qs-tiles.js settle, qs-tiles.css): a switch that lands lifts its tile 1.5 % and lets it
/// spring back to rest on the bar's own spring (240 ms). A second change takes over from the first at any moment. Under reduced motion only the colour changes, and a press does not move the control.
/// </summary>
internal sealed partial class QsPanel
{
    const double LiftTo = 1.015, LiftMs = 240;

    bool Still => _room.Reduced?.Invoke() ?? false;

    /// Called by every paint of a tile: the first paint only remembers, a later one that finds the switch moved settles it.
    void Moved(Tile t, QsTileView v)
    {
        bool on = v.On && !v.Dead;
        bool moved = t.WasOn is bool was && was != on;
        // a tile still being read has no state to have moved from: its first reading is drawn, not settled
        t.WasOn = v.Reading || v.Sub is "Unknown" or "Checking…" ? null : on;
        if (moved && Open) Settle(t, v.Key);
    }

    const double ScanTurnMs = 960;
    const int ScanSteps = 8;
    Storyboard? _spin;

    /// The scan button's arrow turns in eight steps while Mantle scans (qs-more.css .qsx-spin) and stops with it. Reduced
    /// motion: the word "Scanning…" and the dimmed button say it alone.
    void SpinScan()
    {
        bool want = _wScanning && !Still;
        if (want == (_spin != null)) return;
        if (!want) { _spin!.Stop(); _spin = null; return; }
        var turn = new RotateTransform();
        var icon = (FrameworkElement)_vScan.Content;
        icon.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        icon.RenderTransform = turn;
        var a = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        for (int i = 0; i <= ScanSteps; i++)
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ScanTurnMs * i / ScanSteps)), Value = 360.0 * i / ScanSteps });
        Storyboard.SetTarget(a, turn);
        Storyboard.SetTargetProperty(a, "Angle");
        _spin = new Storyboard();
        _spin.Children.Add(a);
        _spin.Begin();
    }

    void Settle(Tile t, string key)
    {
        if (Still) { _log($"qs: the {key} tile changed colour only (reduced motion)"); return; }
        var x = Xf(t.B);
        t.Lift?.Stop();
        var spring = BarWindow.SpringCurve;
        var sb = new Storyboard();
        foreach (string prop in new[] { "ScaleX", "ScaleY" }) {
            var a = new DoubleAnimationUsingKeyFrames();
            for (int i = 0; i < spring.Length; i++)
                a.KeyFrames.Add(new LinearDoubleKeyFrame {
                    KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(LiftMs * i / (spring.Length - 1))),
                    Value = LiftTo + (1 - LiftTo) * spring[i],
                });
            Storyboard.SetTarget(a, x);
            Storyboard.SetTargetProperty(a, prop);
            sb.Children.Add(a);
        }
        sb.Completed += (_, _) => {
            if (!ReferenceEquals(t.Lift, sb)) return;   // a newer change took the tile over
            t.Lift = null;
            sb.Stop();
            x.ScaleX = x.ScaleY = 1;
            _log($"qs: the {key} tile lifted and settled");
        };
        t.Lift = sb;
        sb.Begin();
    }
}
