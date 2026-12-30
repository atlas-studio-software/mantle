using System;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features;
using Mantle.Core.Features.BarShell;

namespace Mantle.App;

/// <summary>
/// After a live start the bar is placed again three times, whether or not it looks needed (BAR-151, CORE-017). The times
/// and the stops are Mantle.Core's BarSettle; here is the move, and a look whether Windows took it. Not for --dock, whose
/// place Explorer gives (BarWindow.Frame.cs DockBar), as in Electron.
/// </summary>
public sealed partial class BarWindow
{
    BarSettle? _settle;

    /// From any thread, at each live start. <paramref name="ended"/>: Mantle is ending or Windows was put back.
    internal void SettleAfterStart(Func<bool> ended) => DispatcherQueue.PostUi("bar settle", () => {
        if (FrameMode == "dock" || _stopPoll) return;
        if (_settle == null) {
            _settle = new BarSettle(new HostClock(), PlaceAgain, () => Mantle.Core.Lifecycle.UiExitGate.App.Closed || _stopPoll || ended());
            Closed += (_, _) => _settle.Stop();
        }
        _settle.Start();
    });

    void PlaceAgain(string why)
    {
        Replace(why);   // the geometry read again, and said
        Move();         // moved even when it reads the same, hidden or shown (no show flag: a hidden bar stays hidden)
        if (FrameNative.GetWindowRect(_hwnd, out var r) && (r.Left != _winPx.X || r.Top != _winPx.Y))
            Host.Log.Line($"bar placed ({why}): Windows left the bar at {r.Left},{r.Top}, asked for {_winPx.X},{_winPx.Y}");
    }
}
