using System;

namespace Mantle.Core.Features.BarShell;

/// <summary>The ways to get Windows to keep a window among its always-on-top ones, from the plainest to the last.</summary>
public enum TopStep
{
    /// No way gave it.
    None,
    /// It was one already: the plain call only puts it first among them.
    Had,
    /// The plain call (SetWindowPos, HWND_TOPMOST).
    Plain,
    /// Put right behind a window that is one.
    Behind,
    /// The plain call while this thread shares the input of the window in front.
    Attached,
    /// The plain call after one empty mouse input, which moves and presses nothing.
    Input,
}

/// <summary>Windows can answer "done" to HWND_TOPMOST and leave the window an ordinary one, so the mark is read back after
/// each way and the next is tried only while it is missing. The last two touch more than the window itself: never in a quiet
/// run, and never while a game or anything full screen is in front (what cannot be read counts as one).</summary>
public static class TopLadder
{
    /// <summary><paramref name="ask"/> does one step on the window; <paramref name="front"/> is read only when it matters.</summary>
    public static TopStep Climb(Func<bool> onTop, Action<TopStep> ask, bool quiet, Func<FrontWindow> front)
    {
        bool had = onTop();
        ask(TopStep.Plain);
        if (onTop()) return had ? TopStep.Had : TopStep.Plain;
        ask(TopStep.Behind);
        if (onTop()) return TopStep.Behind;
        if (quiet || !BarCover.MayDisturb(front())) return TopStep.None;
        ask(TopStep.Attached);
        if (onTop()) return TopStep.Attached;
        ask(TopStep.Input);
        return onTop() ? TopStep.Input : TopStep.None;
    }
}
