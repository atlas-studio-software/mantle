using System;
using Mantle.App.Native;

namespace Mantle.App.Surfaces.Bar.Frame;

/// <summary>
/// What the bar's window says to the surfaces that stand near its pill: where the pill rests (px), and when it starts to come
/// or go. Up is said before the pill moves, down after it has begun, so a follower that leads up and trails down never crosses
/// it. UI thread only. Nothing runs here between two of the bar's own moves.
/// </summary>
internal static class BarMotion
{
    internal sealed record Pose(BarGeometry Geometry, bool Up);

    internal static Pose? Now { get; private set; }

    /// (up, how long the bar takes in ms; 0 = the bar is simply there)
    internal static event Action<bool, int>? Moving;
    /// The bar was measured again: another screen, another size, another scale.
    internal static event Action? Placed;
    /// A pop-up of the bar opened, changed its place or closed (<see cref="Popup"/>).
    internal static event Action? Popped;
    /// Where the bar's open pop-up stands (px); null: none is open.
    internal static Win32.RECT? Popup { get; private set; }

    internal static void Pop(Win32.RECT? r)
    {
        if (r is { } a ? Popup is { } b && a.Equals(b) : Popup == null) return;
        Popup = r;
        Say(Popped, f => ((Action)f)());
    }

    internal static void Place(BarGeometry g, bool up)
    {
        bool same = Now is { } n && n.Geometry.SameAs(g);
        Now = new(g, Now?.Up ?? up);
        if (!same) Say(Placed, f => ((Action)f)());
    }

    internal static void Go(bool up, int ms)
    {
        if (Now is not { } n || n.Up == up) return;
        Now = n with { Up = up };
        Say(Moving, f => ((Action<bool, int>)f)(up, ms));
    }

    /// The bar's window closed.
    internal static void Gone()
    {
        if (Now == null) return;
        Now = null; Popup = null;
        Say(Placed, f => ((Action)f)());
    }

    /// A follower that fails never stops the bar, nor the next follower.
    static void Say(Delegate? to, Action<Delegate> tell)
    {
        foreach (var f in to?.GetInvocationList() ?? Array.Empty<Delegate>())
            try { tell(f); } catch (Exception e) { Host.Log.Line("bar motion: a surface that follows the bar failed (" + e.GetType().Name + ")"); }
    }
}
