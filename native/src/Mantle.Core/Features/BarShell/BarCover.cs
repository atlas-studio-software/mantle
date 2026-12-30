using System;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.BarShell;

/// <summary>Something lies over the bar: is it worth raising the bar? Windows' taskbar is an always-on-top window like the
/// bar, and of two such windows the one raised last is above. The taskbar comes up when it is given the front (a click on it, or an
/// app that hands the front back to it) and whenever Explorer raises it, and then stays there: the bar would be covered and take
/// no click for as long as it is up. A raise is a place in the order of windows and nothing more; it never takes the front.</summary>
public static class BarCover
{
    /// <summary>Hover: the bar was asked for a moment ago, so it goes over anything. Up for good (up, dock): only over Windows'
    /// taskbar, whose place it has, and not while a game or anything full screen is in front (what cannot be read counts as
    /// one): there nothing on the screen changes order. <paramref name="front"/> is read only when it matters.
    /// <paramref name="onTop"/> false: Windows does not keep the bar among its always-on-top windows, so any app can lie over it,
    /// and each is worth a raise like the taskbar. <paramref name="coverOnTop"/> false: the window over the bar is an ordinary one.
    /// It can't lie over an always-on-top bar unless Windows set the mark and did not move the bar, so that too is worth a raise. An
    /// always-on-top app (a video in a small window) stays where its user put it, and so does a window whose kind can't be read.</summary>
    public static bool Raise(string mode, string coverClass, Func<FrontWindow> front, bool onTop = true, bool coverOnTop = true)
    {
        if (mode == "hover") return true;
        if (onTop && (coverOnTop || coverClass.Length == 0) && coverClass is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return false;
        return MayDisturb(front());
    }

    /// <summary>Nothing in front that has to be left alone: not a game, nothing full screen, and nothing that can't be read.</summary>
    public static bool MayDisturb(FrontWindow f)
    {
        if (f.Self || f is { Pid: 0, Error: null }) return true;
        return f.Error == null && !f.Fullscreen && GameModePlan.DetectGame(new GameFg(f.Pid, f.Exe, f.Title), null).How != "known";
    }
}
