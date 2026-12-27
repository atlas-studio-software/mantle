using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Screenshot;

/// <summary>What to do with the overlay's windows so there is one on every screen. <paramref name="Window"/>: for each screen the
/// window that serves it, or -1 for a new one. <paramref name="Close"/>: windows no screen needs, highest first.
/// <paramref name="Move"/>: screens whose window is somewhere else now.</summary>
public sealed record ShotFit(IReadOnlyList<int> Window, IReadOnlyList<int> Close, IReadOnlyList<int> Move)
{
    public bool Nothing => Close.Count == 0 && Move.Count == 0 && !Window.Contains(-1);
}

/// <summary>Which overlay window belongs to which screen, and when a frame fits its screen (SHOT-315, 323, 325, 332).</summary>
public static class ShotScreens
{
    /// <summary>The screens' windows, by place and never by order: a window already exactly on a screen stays there, then the
    /// largest overlap, then any window left over moves. A window serves one screen; a screen Windows names twice gets one.</summary>
    public static ShotFit Fit(IReadOnlyList<PxRect> windows, IReadOnlyList<PxRect> screens)
    {
        var res = Enumerable.Repeat(-1, screens.Count).ToArray();
        var free = Enumerable.Range(0, windows.Count).ToList();
        for (int s = 0; s < screens.Count; s++)
        {
            int at = free.FindIndex(w => windows[w] == screens[s]);
            if (at < 0) continue;
            res[s] = free[at];
            free.RemoveAt(at);
        }
        var rest = Enumerable.Range(0, screens.Count).Where(s => res[s] < 0).ToList();
        var by = RegionGeometry.MatchDisplays(rest.Select(s => screens[s]).ToList(), free.Select(w => windows[w]).ToList());
        var taken = new List<int>();
        for (int i = 0; i < rest.Count; i++) if (by[i] >= 0) { res[rest[i]] = free[by[i]]; taken.Add(free[by[i]]); }
        free.RemoveAll(taken.Contains);
        foreach (int s in rest)
        {
            if (res[s] >= 0 || free.Count == 0) continue;
            res[s] = free[0];
            free.RemoveAt(0);
        }
        return new ShotFit(res, free.OrderByDescending(w => w).ToList(),
            Enumerable.Range(0, screens.Count).Where(s => res[s] >= 0 && windows[res[s]] != screens[s]).ToList());
    }

    /// <summary>Each place once: two screens that show the same thing are one place to pick on.</summary>
    public static IReadOnlyList<PxRect> Places(IReadOnlyList<PxRect> screens) => screens.Where(r => r is { W: > 0, H: > 0 }).Distinct().ToList();

    /// <summary>Why a picture of w x h is not this screen's, or null.</summary>
    public static string? SizeProblem(int w, int h, PxRect screen)
    {
        if (w <= 0 || h <= 0) return "Windows did not say how big the picture of this screen is";
        return w == screen.W && h == screen.H ? null : $"the picture is {w} x {h}, the screen is {screen.W} x {screen.H}";
    }

    /// <summary>Why a frame file of this length does not hold w x h pixels after its header, or null. A longer one is wrong too:
    /// its rows would not be this screen's.</summary>
    public static string? FileProblem(long bytes, int offset, int w, int h)
    {
        if (w <= 0 || h <= 0 || w > 32767 || h > 32767) return $"a picture of {w} x {h} cannot be shown";
        long want = offset + (long)w * h * 4;
        if (offset < 0) return "the picture file does not say where the picture starts";
        return bytes == want ? null : bytes < want ? "the picture file is not complete" : "the picture file is bigger than the screen";
    }
}

/// <summary>The screens changed: the windows follow once it has been quiet for <see cref="QuietMs"/>, and never under an open
/// capture, whose frame is of the old screens; then they follow after it (SHOT-332).</summary>
public sealed class ShotRefit
{
    public const int QuietMs = 600;

    /// <summary>A change came that the windows do not follow yet.</summary>
    public bool Waiting { get; private set; }

    /// <summary>A screen came, went or changed. Start the quiet time (again).</summary>
    public void Changed() => Waiting = true;

    /// <summary>The quiet time is over. True: fit the windows now.</summary>
    public bool Due(bool captureOpen)
    {
        if (!Waiting || captureOpen) return false;
        Waiting = false;
        return true;
    }

    /// <summary>A capture closed. True: a change waited for it, start the quiet time.</summary>
    public bool Closed() => Waiting;
}
