// GlassTint.cs - the tint one GlassLayer lays over its sharp still (lane r18-topbar-islands, look-sync v2 "The ground has
// no raise"): a ground layer (Mantle's top bar strip behind its islands, the only one today) is the picture x (1 - Dim) and
// nothing else, black at exactly Dim in both themes, never raised; every other layer (pop-ups, menus, OSD, toasts, the
// desktop panes) keeps today's tint: the shared wash raised by the native guard over its own rows (NativeGuard.ForWindow),
// in the wash colours (dark rgb(9, 10, 11), light white).
//
// Pure C# (no WinUI): Mantle.Core.Tests compiles this file in as a link (GlassTintTests), so the scoping is unit-tested
// without a window. GlassLayer.Tinted is its only caller in the app.
using System;
using Mantle.Core.Look;

namespace Mantle.App.Shell.Glass;

internal static class GlassTint
{
    /// The words a ground layer's tint line ends with ("tint dark 0.30 (the ground: Dim only, no raise)").
    public const string GroundWords = "the ground: Dim only, no raise";

    /// The ground's colour: black, so the picture under it is the picture x (1 - Dim), as every app's frame and the islands'
    /// own dim layer (LevitatePanel.Dim).
    public static readonly (byte R, byte G, byte B) GroundRgb = (0, 0, 0);

    /// The tint for one layer. <paramref name="ground"/>: exactly the shared Dim, not raised (the guard is not asked);
    /// else <paramref name="raise"/>'s answer (the guard over the layer's rows), or the shared answer when there is none.
    public static WashResult For(WashResult shared, bool ground, Func<WashResult>? raise)
    {
        if (ground)
            return new WashResult(shared.Dim, shared.Mode, false, false,
                "the ground is the picture x (1 - Dim): readability raises are for islands only", shared.Dim, null, GroundWords);
        return raise != null ? raise() : shared;
    }

    /// The tint's colour: black for the ground, else the wash colours of the theme (<paramref name="darkWash"/> /
    /// <paramref name="lightWash"/>, LookHost.DarkBar and LookHost.LightFill).
    public static (byte R, byte G, byte B) Rgb(bool ground, bool dark, int[] darkWash, int[] lightWash)
    {
        if (ground) return GroundRgb;
        var c = dark ? darkWash : lightWash;
        return ((byte)c[0], (byte)c[1], (byte)c[2]);
    }
}
