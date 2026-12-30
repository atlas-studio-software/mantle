using System;
using System.Collections.Generic;
using Mantle.Core.Features.Switcher;

namespace Mantle.Core.Features.TaskView;

/// <summary>What losing the keyboard means for an open Task View (taskview.js onBlur).</summary>
public enum TaskViewBlur
{
    /// It is back already, or the session is over: nothing.
    Ignore,
    /// Another window of Mantle's has it: close.
    EndMantle,
    /// A window on another screen has it (the user clicked there): close.
    EndOtherScreen,
    /// The window a switch was asked for is in front after all: over, and the keyboard stays there.
    EndSwitched,
    /// A window opened by itself on this screen: take the keyboard back, once.
    TakeBack,
    /// It happened again: stay open without the keyboard and say so.
    StayWithout,
}

/// <summary>The window in front, as Windows gives it (physical pixels; null rectangle: it could not be read).</summary>
public readonly record struct TaskViewFront(long Hwnd, bool Mine, PhysRect? Rect);

/// <summary>
/// The decisions of the Task View window that need no window: which display it opens on, what a lost keyboard means,
/// the order the pictures are registered in, and the words. Ported from lib/features/taskview.js. PURE.
/// </summary>
public static class TaskViewRules
{
    public const string TypingLost = "Windows kept the keyboard on another window, so typing won't reach Task View. Click a window to switch to it, or click an empty spot to close.";
    public const string TypingTaken = "Another window took the keyboard, so typing won't reach Task View. Click a window to switch to it, or click an empty spot to close.";
    public const string EndMantleWhy = "another Mantle window took the keyboard", EndOtherScreenWhy = "a window on another screen took the keyboard";
    public const string EndSwitchedWhy = "switched to a window (it came to the front after all)";

    static (long X, long Y) Centre(PhysRect r) => (r.X + r.W / 2L, r.Y + r.H / 2L);
    static bool Holds(PhysRect r, long x, long y) => x >= r.X && x < (long)r.X + r.W && y >= r.Y && y < (long)r.Y + r.H;

    /// <summary>The display Task View opens on: the one holding the middle of the monitor the sidecar named, else the
    /// one the mouse is on; when the point is on none, the nearest. -1 with no displays.</summary>
    public static int DisplayFor(PhysRect? monitor, int cursorX, int cursorY, IReadOnlyList<PhysRect> displays)
    {
        var (x, y) = monitor is { } m ? Centre(m) : (cursorX, cursorY);
        int best = -1;
        double bestD = double.PositiveInfinity;
        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            if (Holds(d, x, y)) return i;
            double dx = Math.Max(Math.Max(d.X - (double)x, x - ((double)d.X + d.W - 1)), 0), dy = Math.Max(Math.Max(d.Y - (double)y, y - ((double)d.Y + d.H - 1)), 0);
            double far = dx * dx + dy * dy;
            if (far < bestD) { bestD = far; best = i; }
        }
        return best;
    }

    /// <summary>onBlur(), after its 120 ms grace. A window whose place cannot be read counts as on this screen.</summary>
    /// <param name="asked">The window in front is the one the last switch was for: Windows refused, then did it late.</param>
    public static TaskViewBlur Blur(bool haveKeyboard, TaskViewFront? front, long self, PhysRect screen, bool retook, bool switching = false, bool asked = false)
    {
        // while a switch it asked for is under way the front is meant to leave: taking it back would make the switch fail
        if (haveKeyboard || switching) return TaskViewBlur.Ignore;
        if (asked) return TaskViewBlur.EndSwitched;
        if (front is { Hwnd: not 0 } f)
        {
            if (f.Hwnd == self) return TaskViewBlur.Ignore;
            if (f.Mine) return TaskViewBlur.EndMantle;
            if (f.Rect is { } r) { var (x, y) = Centre(r); if (!Holds(screen, x, y)) return TaskViewBlur.EndOtherScreen; }
        }
        return retook ? TaskViewBlur.StayWithout : TaskViewBlur.TakeBack;
    }

    /// <summary>The cached list stays up because the fresh one failed: how old it is, and why (never a silent fallback).</summary>
    public static string OldListWords(long ageMs, string why) =>
        $"These are the windows from {(Math.Max(0, ageMs) + 500) / 1000} s ago: the current list could not be read ({why}). Some may have closed.";

    /// <summary>The "opened" line of the log (TV-023): counts and ms, never a title.</summary>
    public static string OpenedLine(TaskViewSession s)
    {
        static string Ms(double? v) => v is { } n ? n.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms" : "not measured";
        return $"#{s.Seq}: opened ({(s.Cold ? "cold" : "warm")}) via {s.Via}: painted {Ms(s.PaintedMs)}, shown {Ms(s.ShownMs)}, "
            + (s.KeyboardWhy is { } w ? $"no keyboard ({w})" : $"keyboard {Ms(s.KeyboardMs)}") + $"; list {s.ListFrom}, {s.N} windows";
    }

    /// <summary>A window that is still there 1.6 s after its close was asked for.</summary>
    public static string StillOpenWords(string title) =>
        $"\"{(string.IsNullOrEmpty(title) ? "That window" : title)}\" is still open. It may be asking you something, like whether to save. Switch to it to answer.";
}
