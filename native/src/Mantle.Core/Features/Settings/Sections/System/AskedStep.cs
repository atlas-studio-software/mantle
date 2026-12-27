using System;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>A change this user may or may not be allowed to make: it is tried first, and only when Windows refuses it for
/// want of administrator rights is the one named action asked for. The shield is drawn either way.</summary>
static class AskedStep
{
    public static Write Of(string verb, string action, string does, Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back = null)
        => new(async (p, v) =>
        {
            var r = await p.Road.ChangeAsync(verb, args(p, v), 20000).ConfigureAwait(true);
            if (!r.Ok && r.Yes("needsAdmin") && r.Text("elevate") == action)
                return await Write.Elevated(action, does, args, back).Run(p, v).ConfigureAwait(true);
            return Took(r, back);
        }) { Admin = does };

    /// What a sidecar answer is to a row, as Write.Verb takes it.
    public static Answer Took(Reading r, Func<Reading, Val>? back = null)
    {
        if (!r.Ok) return Answer.No(r.Reason ?? "it did not answer");
        if (r.Yes("dryRun")) return new Answer(true, r.Text("reason")) { DryRun = true };
        var now = back?.Invoke(r);
        return new Answer(true) { Value = now is { IsNone: false } ? now : null, Note = r.Text("note") };
    }
}
