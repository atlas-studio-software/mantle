using System;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Toasts;

namespace Mantle.Core.Features.Screenshot;

/// <summary>
/// How far above its bare corner the screenshot card stands (lib/features/screenshot.js cardPlan, lib/bar-follow.js liftsOver):
/// <see cref="Margin"/> above the bar's pill while that is up, on the hidden pill while it is not, and <see cref="Margin"/> above a
/// pop-up of the bar that is open over the corner. Everything in DIP of the card's screen.
/// </summary>
public static class ShotCardPlace
{
    /// From the screen's edges, and above what it stands on.
    public const double Margin = 12;
    /// No bar lifts it further than this; a pop-up may.
    public const double BarReach = 96;

    /// <param name="work">The work area whose bottom right corner it stands in.</param>
    /// <param name="w">The card's width.</param>
    /// <param name="h">The card's height.</param>
    /// <param name="bar">The pill at rest with the gap under it; null: there is no bar.</param>
    /// <param name="pillHeight">The pill alone.</param>
    /// <param name="popup">The bar's pop-up that is open; null: none.</param>
    /// <returns>Reach: with the bar up. Hidden: with it hidden.</returns>
    public static (double Reach, double Hidden) Over(OsdRect work, double w, double h, OsdRect? bar, double pillHeight, OsdRect? popup = null)
    {
        if (bar == null || bar.Y + bar.Height / 2 < work.Y + work.Height / 2) return (0, 0);   // no bar, or one at the top: nothing of it stands in this corner
        double right = work.X + work.Width - Margin, bottom = work.Y + work.Height - Margin;
        bool Across(OsdRect r) => r.X < right && r.X + r.Width > right - w;
        double reach = 0, rest = 0;
        if (Across(bar))
        {
            double top = bar.Y - Margin;
            reach = Math.Clamp(bottom - top, 0, BarReach);
            rest = BannerGlide.Rest(bottom, top, pillHeight, reach);
        }
        // a pop-up that ends above the card leaves it where it is; one that is too tall to stand on: as high as there is room
        if (popup is { Width: > 0, Height: > 0 } && Across(popup) && popup.Y + popup.Height > bottom - reach - h && popup.Y < bottom - reach)
            reach = Math.Max(reach, Math.Min(bottom - popup.Y + Margin, bottom - h - work.Y));
        return (reach, rest);
    }
}
