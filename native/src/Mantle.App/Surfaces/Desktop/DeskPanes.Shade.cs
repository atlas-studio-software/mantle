using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mantle.App.Surfaces.Osd;

namespace Mantle.App.Surfaces.Desktop;

// THE SOFT SHADOW UNDER EACH PANE (DESK-054/055; desktop.css .pane: --lg-shadow in light, --lg-drop-dn in dark). One
// picture per pane on a canvas behind them all: the pane's own border clips what is inside it, and a shadow may not take
// part in the layout. It is drawn again only for a new size, theme or scale, moves with its pane and fades with it.
internal sealed partial class DeskPanes
{
    /// Room round a pane for the whole shadow: 26 + 56 - 28 DIP is the furthest a layer reaches.
    const double ShadeAir = 56;

    /// Behind the panes, over the wallpaper.
    public readonly Canvas Shade = new() { IsHitTestVisible = false };
    readonly Dictionary<string, (Image Img, string Key)> _shade = new();
    readonly Action<string> _log;
    bool _shadeEnd;

    void ShadeStart()
    {
        Cluster.SizeChanged += (_, _) => ShadeSync();
        foreach (var p in Panes) {
            var img = new Image { Stretch = Stretch.Fill, Opacity = p.Opacity };
            _shade[(string)p.Tag] = (img, "");
            Shade.Children.Add(img);
            p.SizeChanged += (_, _) => ShadeSync();
        }
    }

    /// Every shadow under its pane, drawn anew when the pane has another size, theme or scale.
    void ShadeSync()
    {
        if (_shadeEnd || Cluster.XamlRoot is not { } root) return;
        double scale = root.RasterizationScale, x = Cluster.Margin.Left, y = Cluster.Margin.Top;
        foreach (var p in Panes) {
            string pane = (string)p.Tag;
            var (img, was) = _shade[pane];
            bool on = p.Visibility == Visibility.Visible && p.ActualWidth > 0 && p.ActualHeight > 0;
            Shown(img, on);
            if (!on) continue;
            double w = p.ActualWidth, h = p.ActualHeight;
            Canvas.SetLeft(img, x - ShadeAir); Canvas.SetTop(img, y - ShadeAir);
            y += h + Cluster.Spacing;
            string key = FormattableString.Invariant($"{w}x{h}@{scale}:{_dark}");
            if (key == was) continue;
            _shade[pane] = (img, key);
            img.Width = w + 2 * ShadeAir; img.Height = h + 2 * ShadeAir;
            bool dark = _dark;
            CssShadow.Later(DispatcherQueue.GetForCurrentThread(), "a desktop widget's shadow", (int)Math.Ceiling(img.Width * scale), (int)Math.Ceiling(img.Height * scale), scale,
                new[] { new CssShadow.Box(ShadeAir, ShadeAir, w, h, p.CornerRadius.TopLeft) }, dark ? CssShadow.DarkDropDn : CssShadow.LightLg, (bmp, why) => {
                    if (_shadeEnd || _shade[pane].Key != key) return;   // a newer size or theme is on its way
                    if (bmp == null) { _shade[pane] = (img, ""); img.Source = null; _log($"the {pane} widget's shadow could not be drawn ({why})"); return; }
                    img.Source = bmp;
                });
        }
    }

    /// The shadow goes and comes with its pane: the same fade, or none.
    void ShadeWith(Border p)
    {
        if (!_shade.TryGetValue((string)p.Tag, out var s)) return;
        s.Img.OpacityTransition = p.OpacityTransition is { } t ? new ScalarTransition { Duration = t.Duration } : null;
        s.Img.Opacity = p.Opacity;
    }
}
