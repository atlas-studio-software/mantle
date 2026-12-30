using System;

namespace Mantle.Core.Features.BarShell;

/// <summary>The ways to get Windows to keep a window among its always-on-top ones, the plainest first.</summary>
public enum TopStep
{
    /// No way gave it.
    None,
    /// It was one already: the plain call only puts it first among them.
    Had,
    /// The plain call (SetWindowPos, HWND_TOPMOST).
    Plain,
    /// The plain call while this thread shares the input of the window in front.
    Attached,
}

/// <summary>Windows can answer "done" to HWND_TOPMOST and leave the window an ordinary one, so the mark is read back and the
/// second way is tried only while it is missing. That one touches another program's window thread for a moment: never in a quiet
/// run, and never while a game or anything full screen is in front (what cannot be read counts as one). Measured 2026-12-30, 12
/// passes on a cloud PC: refused at 8 first starts, all with the desktop in front, and the second way ended all 8. Putting the
/// window behind one that has the mark ended none.</summary>
public static class TopLadder
{
    /// <summary><paramref name="ask"/> does one step on the window; <paramref name="front"/> is read only when it matters.</summary>
    public static TopStep Climb(Func<bool> onTop, Action<TopStep> ask, bool quiet, Func<FrontWindow> front)
    {
        bool had = onTop();
        ask(TopStep.Plain);
        if (onTop()) return had ? TopStep.Had : TopStep.Plain;
        if (quiet || !BarCover.MayDisturb(front())) return TopStep.None;
        ask(TopStep.Attached);
        return onTop() ? TopStep.Attached : TopStep.None;
    }
}
