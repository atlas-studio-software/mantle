using System;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>For a change made of several calls (light mode for Windows, then for the apps): what one call's answer means,
/// the same way <see cref="Write"/> reads a single one.</summary>
public static class Steps
{
    /// Saved but not in force yet (<c>applied:false</c>) took, and its <c>why</c> is said under the row.
    public static Answer Take(Reading r, Func<Reading, Val>? back = null)
    {
        if (r.Yes("cancelled")) return new Answer(false) { Cancelled = true };
        if (!r.Ok) return Answer.No(r.Reason ?? Words.NoReason);
        if (r.Yes("dryRun")) return new Answer(true, r.Text("reason")) { DryRun = true };
        var now = back?.Invoke(r);
        return new Answer(true) { Value = now is { IsNone: false } ? now : null, Note = r.Text("note") ?? (r.No("applied") ? r.Text("why") : null) };
    }

    /// Whether the next call may still be made: this one took, and not as a dry run.
    public static bool Took(Answer a) => a is { Ok: true, DryRun: false, Cancelled: false };
}
