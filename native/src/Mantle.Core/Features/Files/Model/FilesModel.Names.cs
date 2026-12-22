using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Files.Model;

public sealed record RenameSpec(string Mode, string? Base = null, double Start = 1, string? Find = null, string? Replace = null, bool Regex = false, bool MatchCase = false, string Ext = "keep");
public sealed class RenameRow { public required string From, To; public string? Why; }
public sealed record RenamePlan(IReadOnlyList<RenameRow> Rows, bool Ok, int Changed, string? Why, string? Detail = null);

public static partial class FilesModel
{
    /// <summary>".png" (lower case) for a file, "" for a folder or a name with no extension. ".gitignore" is its own, as in Windows.</summary>
    public static string ExtOf(string name, bool isDir = false)
    {
        if (isDir) return "";
        int i = name.LastIndexOf('.');
        return i >= 0 && i < name.Length - 1 ? name[i..].ToLowerInvariant() : "";
    }
    /// <summary>How long the part before the extension is (F2 selects only that, like Explorer).</summary>
    public static int StemLength(string name, bool isDir = false)
    {
        if (isDir) return name.Length;
        int i = name.LastIndexOf('.');
        return i > 0 ? i : name.Length;
    }
    public static string DisplayName(string name, bool isDir, bool showExt) => showExt || isDir ? name : name[..StemLength(name)];

    [GeneratedRegex(@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Reserved();

    /// <summary>null when Windows would take the name, else why not (checked before anything is asked of Core).</summary>
    public static string? ValidName(string? name)
    {
        string s = name ?? "";
        if (string.IsNullOrWhiteSpace(s)) return "a name cannot be empty";
        if (s.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0) return "a name cannot contain \\ / : * ? \" < > |";
        if (s.Any(ch => ch < 0x20)) return "a name cannot contain control characters";
        if (s[^1] is '.' or ' ') return "a name cannot end with a dot or a space";
        if (Reserved().IsMatch(s.Split('.')[0].Trim())) return "Windows keeps that name for itself";
        return s.Length > 255 ? "that name is longer than Windows allows (255)" : null;
    }

    public static string TypeOf(FileItem item, IReadOnlyDictionary<string, string>? types = null)
    {
        if (item.D) return types != null && types.TryGetValue("folder", out var f) && f.Length > 0 ? f : "File folder";
        string e = ExtOf(item.N);
        if (e.Length == 0) return "File";
        return types != null && types.TryGetValue(e, out var t) && t.Length > 0 ? t : e[1..].ToUpperInvariant() + " File";
    }

    /// <summary>Words for a Find pattern .NET refuses: what is wrong, never the engine's jargon. Detail is for the log only.</summary>
    static (string Words, string Detail) PatternProblem(ArgumentException e)
    {
        string kind = e is RegexParseException p ? p.Error.ToString() : "Unknown";
        string words = (e as RegexParseException)?.Error switch
        {
            RegexParseError.InsufficientClosingParentheses => "a \"(\" is never closed",
            RegexParseError.InsufficientOpeningParentheses => "a \")\" has no \"(\" before it",
            RegexParseError.UnterminatedBracket => "a \"[\" is never closed",
            RegexParseError.QuantifierAfterNothing or RegexParseError.NestedQuantifiersNotParenthesized
                => "a *, + or ? (or a {n}) has nothing before it to repeat; put a \\ in front to find the character itself",
            RegexParseError.ReversedQuantifierRange => "in a {n,m} the first number is bigger than the second",
            RegexParseError.UnescapedEndingBackslash => "it ends with a lone \\; use \\\\ to find a backslash",
            RegexParseError.ReversedCharacterRange => "a range in [ ] runs backwards, like [z-a]",
            RegexParseError.UndefinedNamedReference or RegexParseError.UndefinedNumberedReference or RegexParseError.MalformedNamedReference
                => "it refers to a group name that is not in the pattern",
            RegexParseError.CaptureGroupNameInvalid => "a group name in (?<name>...) is not a valid name",
            RegexParseError.InvalidGroupingConstruct => "a \"(?\" is not followed by a kind of group Mantle knows",
            RegexParseError.UnrecognizedEscape or RegexParseError.InsufficientOrInvalidHexDigits or RegexParseError.MalformedUnicodePropertyEscape
                or RegexParseError.InvalidUnicodePropertyEscape or RegexParseError.MissingControlCharacter or RegexParseError.UnrecognizedControlCharacter
                => "a \\ is followed by something that is not a valid escape",
            _ => "Mantle cannot read it as a pattern; check the brackets and the \\ escapes",
        };
        return (words, "Invalid regular expression: " + kind);
    }

    /// <summary>
    /// Rename many: "Base (1)", "Base (2)"... or find and replace, with every clash named before anything is asked of Core.
    /// Port of model.js renamePlan. A pattern gets half a second per name, so a runaway one is refused, not waited for.
    /// </summary>
    public static RenamePlan PlanRename(IReadOnlyList<FileItem> items, RenameSpec sp, IEnumerable<string>? taken = null)
    {
        Regex? re = null;
        if (sp.Mode == "replace")
        {
            if (string.IsNullOrEmpty(sp.Find)) return new(items.Select(i => new RenameRow { From = i.N, To = i.N }).ToList(), false, 0, "type what to find");
            try
            {
                re = new Regex(sp.Regex ? sp.Find : System.Text.RegularExpressions.Regex.Escape(sp.Find),
                    RegexOptions.CultureInvariant | (sp.MatchCase ? 0 : RegexOptions.IgnoreCase), TimeSpan.FromMilliseconds(500));
            }
            catch (ArgumentException e) { var (w, d) = PatternProblem(e); return new(Array.Empty<RenameRow>(), false, 0, "that pattern is not valid: " + w, d); }
        }
        // The replacement text is literal unless patterns are on: "$1" typed by hand is a name, not a group.
        string repl = sp.Regex ? sp.Replace ?? "" : (sp.Replace ?? "").Replace("$", "$$");
        long start = double.IsFinite(sp.Start) ? Math.Max(0, (long)Math.Floor(sp.Start)) : 1;
        var rows = new List<RenameRow>();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                string ext = !it.D && ExtOf(it.N).Length > 0 ? it.N[StemLength(it.N)..] : "";
                string stem = it.N[..(it.N.Length - ext.Length)];
                string to;
                if (sp.Mode == "number") { string b = (sp.Base ?? "").Trim(); to = $"{(b.Length > 0 ? b : stem)} ({start + i}){ext}"; }
                else to = sp.Regex ? re!.Replace(it.N, repl) : re!.Replace(stem, repl) + ext;
                if (!it.D && sp.Ext is "lower" or "upper" && ext.Length > 0 && to.EndsWith(ext, StringComparison.Ordinal))
                    to = to[..^ext.Length] + (sp.Ext == "lower" ? ext.ToLowerInvariant() : ext.ToUpperInvariant());
                rows.Add(new RenameRow { From = it.N, To = to });
            }
        }
        catch (RegexMatchTimeoutException) { return new(Array.Empty<RenameRow>(), false, 0, "that pattern takes too long to match; make it simpler", "pattern timeout"); }
        var mine = new HashSet<string>(items.Select(i => i.N.ToLowerInvariant()));
        var others = new HashSet<string>((taken ?? Enumerable.Empty<string>()).Select(n => n.ToLowerInvariant()).Where(n => !mine.Contains(n)));
        var seen = new HashSet<string>();
        foreach (var r in rows)
        {
            if (r.To == r.From) continue;
            string k = r.To.ToLowerInvariant();
            r.Why = ValidName(r.To);
            if (r.Why == null && others.Contains(k)) r.Why = "another item already has this name";
            if (r.Why == null && mine.Contains(k) && k != r.From.ToLowerInvariant()) r.Why = "another selected item has this name now";
            if (r.Why == null && seen.Contains(k)) r.Why = "two items would get this name";
            seen.Add(k);
        }
        int changed = rows.Count(r => r.To != r.From), wrong = rows.Count(r => r.Why != null);
        return new(rows, changed > 0 && wrong == 0, changed, wrong > 0 ? Plural(wrong, "name") + " cannot be used" : changed > 0 ? null : "nothing would change");
    }

    /// <summary>What a thumbnail is kept under: a changed file (time or size) is a new picture.</summary>
    public static string ThumbKey(string path, long m, long s, int px) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{path.ToLowerInvariant()}|{m}|{s}|{px}");
}
