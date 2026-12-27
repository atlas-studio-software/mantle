using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>What was typed into a password box, held until the button beside it takes it. <see cref="Write.Keep"/> would leave the
/// words in the row's value, where the view, a test or a dump can read them; here the box is empty again as soon as it was left, and
/// only the button's own write can get at the words, once. They live as long as the page's session, and never longer than the taking.</summary>
public static class Secrets
{
    static readonly ConditionalWeakTable<Readings, Dictionary<string, string>> Held = new();

    /// The write of a <see cref="TextRow"/> with <see cref="TextRow.Secret"/>. Emptying the box forgets what was held.
    public static Write Hold(string name) => new((p, v) =>
    {
        var all = Held.GetOrCreateValue(p.Readings);
        if (v.Text is { Length: > 0 } s) all[name] = s; else all.Remove(name);
        return Task.FromResult(Answer.Done);
    });

    /// The words, which are gone from here afterwards. Null = nothing was typed.
    public static string? Take(Readings r, string name) => Held.TryGetValue(r, out var all) && all.Remove(name, out var s) ? s : null;
    public static bool Has(Readings r, string name) => Held.TryGetValue(r, out var all) && all.ContainsKey(name);
    /// Forgets every one whose name starts with <paramref name="prefix"/>, but not <paramref name="keep"/>.
    public static void Drop(Readings r, string prefix, string? keep = null)
    {
        if (!Held.TryGetValue(r, out var all)) return;
        foreach (var k in all.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k != keep).ToArray()) all.Remove(k);
    }

    /// How the box looks: always empty, with a line that says something is waiting for the button.
    public static Look Box(Readings r, string name, string button) => new()
    {
        Value = "", Info = Has(r, name) ? $"Typed in and not shown. Press {button} to use it; it is forgotten once it was sent" : null,
    };
}
