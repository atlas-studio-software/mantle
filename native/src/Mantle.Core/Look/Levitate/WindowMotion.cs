using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Look.Levitate;

/// <summary>
/// How one of Mantle's own windows comes and goes, pure: the WHOLE window fades as one picture, frame, shadow and island
/// together, so there is never a moment in which something under the island is on the screen without it. The times are
/// <see cref="Motion.LiftIn"/>'s and <see cref="Motion.SinkOut"/>'s. The WinUI side is Mantle.App/Shell/Windows/WindowFrame.cs.
/// <list type="bullet">
/// <item>Arriving: the window's opacity runs on LiftIn's; the island still lifts and grows into place inside it.</item>
/// <item>Leaving: the opacity runs on SinkOut's and the island stands still. If it sank and shrank it would uncover an edge of
/// what lies under it, and what Windows draws there is not the same on every PC.</item>
/// <item>Reduced motion: a <see cref="ReducedMs"/> fade only.</item>
/// </list>
/// </summary>
public static class WindowMotion
{
    /// The one fade of reduced motion, and how long a window that has faded stays before it is taken off the screen.
    public const double ReducedMs = 120, ReducedHoldMs = 50;

    static readonly Track In = Motion.LiftIn.First(t => t.Property == "opacity");
    static readonly Track Out = Motion.SinkOut.First(t => t.Property == "opacity");

    /// What the island itself plays on the way in: LiftIn without its opacity, which the window has.
    public static readonly Track[] Island = Motion.LiftIn.Where(t => t.Property != "opacity").ToArray();

    /// The window's own opacity on the way in or out.
    public static Track Fade(bool inward, bool reduced)
    {
        var t = inward ? In : Out;
        return reduced ? t with { DurMs = ReducedMs, DelayMs = 0, Curve = LevitateTokens.Ease } : t;
    }

    /// When the fade is over (ms from the start).
    public static double FadeMs(bool inward, bool reduced) => Motion.TotalMs(new[] { Fade(inward, reduced) }, false);

    /// When the whole motion is over: in, with the fade; out, when SinkOut would have been (the window has faded some time before
    /// it is hidden, so hiding it is never seen).
    public static double EndMs(bool inward, bool reduced) =>
        inward ? FadeMs(true, reduced) : reduced ? ReducedMs + ReducedHoldMs : Motion.TotalMs(Motion.SinkOut, false);

    /// How much of the window is there <paramref name="ms"/> after the start, begun when <paramref name="from"/> of it was (a
    /// window that is closed while it still fades in goes on from where it is).
    public static double At(bool inward, bool reduced, double from, double ms)
    {
        double y = Math.Clamp(Motion.At(Fade(inward, reduced), ms, false), 0, 1);   // ease-lift goes a hair above 1
        return inward ? from + (1 - from) * y : from * y;
    }

    /// 0..1 as the byte Windows takes.
    public static byte Alpha(double at) => (byte)Math.Round(Math.Clamp(double.IsNaN(at) ? 1 : at, 0, 1) * 255);
}

/// <summary>Which windows fade, how much of each is there, and whose turn it is: a fade that was overtaken by the next one, or whose
/// window went, writes nothing more. Any thread. <paramref name="write"/> gives a window its opacity; it is called under the lock,
/// so no older value can land on a newer one.</summary>
public sealed class WindowFades(Action<IntPtr, byte> write)
{
    readonly object _gate = new();
    readonly Dictionary<IntPtr, (int Turn, double At, bool Quiet)> _all = new();
    int _turn;

    /// A window that was just made: not there yet. <paramref name="quiet"/> = it never is (a test's), whatever is played on it.
    public void Add(IntPtr h, bool quiet)
    {
        lock (_gate) { _all[h] = (++_turn, 0, quiet); write(h, 0); }
    }

    /// The next motion of a window: its turn, and how much of the window is there now. 0 = not one of these windows.
    public int Begin(IntPtr h, out double at)
    {
        lock (_gate) {
            at = 0;
            if (!_all.TryGetValue(h, out var s)) return 0;
            at = s.At;
            _all[h] = s with { Turn = ++_turn };
            return _turn;
        }
    }

    /// False = overtaken, or the window went: nothing was written.
    public bool Put(IntPtr h, int turn, double at)
    {
        lock (_gate) {
            if (!_all.TryGetValue(h, out var s) || s.Turn != turn) return false;
            _all[h] = s with { At = at };
            if (!s.Quiet) write(h, WindowMotion.Alpha(at));
            return true;
        }
    }

    public bool Is(IntPtr h, int turn) { lock (_gate) return _all.TryGetValue(h, out var s) && s.Turn == turn; }

    public void Forget(IntPtr h) { lock (_gate) _all.Remove(h); }
}
