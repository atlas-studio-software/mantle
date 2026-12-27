using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Snap;

/// <summary>
/// Where the snap panel is drawn (Mantle.App's Surfaces/Snap), as the feature sees it. Called on the host thread; nothing
/// here waits for a drawing. The window is made once and kept; it shows one face at a time (SNAP-098).
/// </summary>
public interface ISnapSeat
{
    /// Is there a window to draw on now?
    bool Alive { get; }
    /// Screen pixels to the DIP space the panel's boxes are in, and the DIP work area of the display a DIP box is on.
    SnapBox ToDip(SnapBox pixels);
    SnapBox? WorkOf(SnapBox dip);
    /// Draw a picker or Snap Assist over whatever face is up. False = there is no window for it.
    bool Show(SnapShow show);
    /// Take the panel with this number away (a later one stays).
    void Hide(int seq);
    /// Say a notice. False = there is no window for it.
    bool Notice(SnapNotice notice);
    /// Take everything away, notices too.
    void Clear(string why);
    /// Has the panel's window the keyboard?
    bool Focused { get; }
}

/// <summary>The windows a UI test made for the snap feature: the one a chord is about (a test run never touches the window
/// in front), and all of them. Nothing else can be offered, moved or given the keyboard (SNAP-109).</summary>
public sealed record SnapLab(string? Target, IReadOnlySet<string> Windows);
