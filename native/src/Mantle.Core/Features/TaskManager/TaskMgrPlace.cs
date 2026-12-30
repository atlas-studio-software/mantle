using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.TaskManager;

/// <summary>Where the task manager's window may stand, in pixels: a saved place is used only while its header can still be
/// taken hold of on a display that exists now; otherwise the window opens in the middle.</summary>
public static class TaskMgrPlace
{
    public readonly record struct Box(int X, int Y, int W, int H);

    /// Enough of its header is on one display to take hold of: 120 x 20 of the top 40.
    public static bool CanGrab(Box r, IReadOnlyList<Box> displays, double scale)
    {
        for (int i = 0; i < displays.Count; i++)
        {
            var b = displays[i];
            int w = Math.Min(r.X + r.W, b.X + b.W) - Math.Max(r.X, b.X), h = Math.Min(r.Y + (int)(40 * scale), b.Y + b.H) - Math.Max(r.Y, b.Y);
            if (w >= 120 * scale && h >= 20 * scale) return true;
        }
        return false;
    }

    /// The asked size in the middle of the work area, less where that is smaller (air: what stays free on every side).
    public static Box Centred(Box work, double wide, double high, double air, double scale)
    {
        int w = (int)Math.Round(Math.Min(wide * scale, work.W - 2 * air * scale)), h = (int)Math.Round(Math.Min(high * scale, work.H - 2 * air * scale));
        return new Box(work.X + (work.W - w) / 2, work.Y + (work.H - h) / 2, w, h);
    }

    /// The window grown to the work area stays "maximised" only while it is where that put it: dragged or resized by hand it is
    /// an ordinary window again, whose place is remembered and whose button says Maximise.
    public static bool StillGrown(bool grown, Box at, Box now) => grown && at == now;
}
