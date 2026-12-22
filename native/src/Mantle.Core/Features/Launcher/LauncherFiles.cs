using System;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Search;

namespace Mantle.Core.Features.Launcher;

/// <summary>When the launcher asks for files, which of the last answer's rows still stand, and the calculator's row
/// (ui/launcher/launcher.js wantsFiles / stillMatches, groups.js calcRow).</summary>
public static partial class LauncherFiles
{
    public const int DebounceMs = 150;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex Splits();

    /// Two letters or more, and not a sum (the calculator answers those).
    public static bool Wants(string? typed)
    {
        var q = (typed ?? "").Trim();
        return q.Length >= LauncherGroups.FileMin && LauncherCalc.Evaluate(q) == null;
    }

    /// While the next answer is on its way the last one's rows stay if their names still match what is typed now
    /// (typing "repo" after "rep" narrows the list; it does not blank it).
    public static bool StillMatches(string? name, string q)
    {
        var n = (name ?? "").ToLowerInvariant();
        q = q.ToLowerInvariant();
        if (n.StartsWith(q, StringComparison.Ordinal)) return true;
        var words = Splits().Split(n);
        var terms = Splits().Split(q).Where(t => t.Length > 0).ToArray();
        return terms.Length > 0 && terms.All(t => words.Any(w => w.StartsWith(t, StringComparison.Ordinal)));
    }

    /// The calculator's row for what is typed, or null when it is not a sum. A sum with no answer says why as its name.
    public static LauncherRow? CalcRow(string? typed, out bool bad)
    {
        var c = LauncherCalc.Evaluate(typed);
        bad = c is { Error: not null };
        if (c == null) return null;
        return new LauncherRow(new LauncherItem
        {
            Id = "calc:" + c.Expr, Kind = "calc", Glyph = "calc", Path = c.Expr,
            Name = c.Error ?? "= " + c.Text,
            Subtitle = c.Error != null ? c.Expr + " · no answer" : c.Expr + (c.Trig ? "  (angles in radians)" : ""),
        }, null);
    }
}
