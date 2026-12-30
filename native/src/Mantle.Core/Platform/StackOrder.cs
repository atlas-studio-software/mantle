using System;

namespace Mantle.Core.Platform;

/// <summary>Which of two windows is above the other. Windows only lets the order be walked, one window at a time, and a walk
/// ends early when a window on the way goes or moves meanwhile. So "b was not found below a" proves nothing by itself: only the
/// opposite walk finding it does.</summary>
public static class StackOrder
{
    /// <summary>True: a is above b. False: b is above a. Null: neither walk found the other, <paramref name="reads"/> times.</summary>
    public static bool? Above(Func<bool> aOverB, Func<bool> bOverA, int reads = 3)
    {
        for (int i = 0; i < reads; i++)
        {
            if (aOverB()) return true;
            if (bOverA()) return false;
        }
        return null;
    }
}
