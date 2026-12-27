using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Toasts;

/// <summary>One card as the stack's rules see it. The list of them is newest first.</summary>
public readonly record struct StackCard(long N, bool Own, bool Shown, bool Leaving, double At);

/// <summary>Which cards stand, how many wait behind "+N more", and which are too old to come up any more.</summary>
public sealed record StackPick(IReadOnlyList<long> On, int More, IReadOnlyList<long> Stale);

/// <summary>The stack's rules and times (ui/toasts/toasts.js), so they are tested without a window.</summary>
public static class BannerStack
{
    public const int Max = 3, LifeMs = 6000, ResumeMs = 1500, StaleMs = 20000, OutMs = 200, InMs = 320, SlideMs = 240, SlidePadMs = 20, FadeMs = 120;

    /// Mantle's own cards first (never behind "+N more" while an app's stands), then the newest apps', at most Max. An app's
    /// card that never got its turn and is older than StaleMs is dropped: it is in the list.
    public static StackPick Pick(IReadOnlyList<StackCard> newestFirst, double now)
    {
        var live = newestFirst.Where(c => !c.Leaving).ToList();
        IReadOnlyList<long> First(List<StackCard> l) => l.Where(c => c.Own).Concat(l.Where(c => !c.Own)).Take(Max).Select(c => c.N).ToList();
        var on = First(live);
        var stale = live.Where(c => !c.Own && !c.Shown && !on.Contains(c.N) && live.IndexOf(c) >= Max && now - c.At > StaleMs).Select(c => c.N).ToList();
        live.RemoveAll(c => stale.Contains(c.N));
        return new StackPick(on, live.Count - on.Count, stale);
    }

    /// The time a card has left when the pointer comes onto the stack, and what it gets when the pointer goes.
    public static double Hold(double due, double now) => Math.Max(0, due - now);
    public static double Resume(double left) => Math.Max(left, ResumeMs);

    /// How long the window keeps its old height: a shorter stack waits for the slide, a taller one never does.
    public static int ShrinkAfter(double old, double next, bool reduced) => next < old && !reduced ? SlideMs + SlidePadMs : 0;
}
