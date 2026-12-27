using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A reason in plain words (ui/settings/model.js, plain()). Mantle's own answers name its insides ("the sidecar did
/// not answer "x.y" within 10s"); the plain lead-in before that is kept and the rest becomes what it means for a person.
/// Words without jargon come back unchanged. The kit does this to every reason it draws; a page never calls it.</summary>
public static partial class PlainWords
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex("""sidecar|"[a-z][a-z0-9-]*\.[A-Za-z][\w.]*"|\b[a-z][a-z0-9-]*\.[A-Za-z]\w* (?:failed|threw)\b|\bdryRun\b|\bE(?:NOENT|ACCES|PERM|PIPE|CONNRESET)\b|\b0x[0-9a-f]{6,8}\b|\bHRESULT\b|\[object Object\]|\bundefined\b|\bnull\b|\bNaN\b|window\.mantle""", I)]
    private static partial Regex Inside();
    // case-sensitive on purpose: a Win32 name that failed ("GetSystemPowerStatus failed"), "Win32 error 5"; and .NET's exceptions
    [GeneratedRegex(@"\b[A-Z][a-z]+[A-Z]\w* failed\b|\bWin32 error \d+|\bfeature seam\b|\bfeature is not running\b|\b[A-Z]\w+Exception\b")]
    private static partial Regex Api();
    [GeneratedRegex(@"(^|: )[a-z][a-z0-9-]{2,}\.[a-z]\w*: ")] private static partial Regex CommandLead();
    [GeneratedRegex(@"\s*\(([^()]*)\)")] private static partial Regex Aside();
    [GeneratedRegex(@"^\s*refused\s*$", I)] private static partial Regex Refused();
    [GeneratedRegex("passive", I)] private static partial Regex Passive();
    [GeneratedRegex("feature is not running|failed to start", I)] private static partial Regex NotStarted();
    [GeneratedRegex(@"did not answer|timed? ?out|within \d", I)] private static partial Regex Late();
    [GeneratedRegex(@"not running|restarting|sidecar down|not finished starting|ready line|never said ready|exited|is not connected|window\.mantle", I)] private static partial Regex Down();
    [GeneratedRegex(@"no \S+ command|unknown command|not a command", I)] private static partial Regex Old();
    [GeneratedRegex(@"\d+(\.\d+)? ?MB")] private static partial Regex Big();
    [GeneratedRegex("E(?:ACCES|PERM)\\b|0x80070005|access (is )?denied", I)] private static partial Regex Denied();
    [GeneratedRegex("ENOENT")] private static partial Regex Gone();
    [GeneratedRegex(@"(?:failed|threw)\b|TypeError|ReferenceError|RangeError|Exception\b|\bundefined\b|\bnull\b|\bNaN\b|\[object", I)] private static partial Regex Broke();
    [GeneratedRegex("the sidecar('s)?", I)] private static partial Regex Sidecar();
    [GeneratedRegex("""\s*"[a-z][a-z0-9-]*\.[A-Za-z][\w.]*"\s*""", I)] private static partial Regex Quoted();
    [GeneratedRegex(@"\b0x[0-9a-f]{6,8}\b", I)] private static partial Regex Code();
    [GeneratedRegex(@"\bHRESULT\b", I)] private static partial Regex Hresult();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();

    /// What a throw is to a person.
    public const string Broken = "Something went wrong inside Mantle. Try again; if it keeps happening, restart Mantle";

    static bool Jargon(string t) => Inside().IsMatch(t) || Api().IsMatch(t);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(s))]
    public static string? Of(string? s)
    {
        if (s == null) return null;
        // a command's name in front of a reason ("settings.mantle: ...") says nothing to a person
        var t = CommandLead().Replace(s, "$1");
        // an aside in brackets goes, when the words around it stand on their own
        var u = Aside().Replace(t, m => Jargon(m.Groups[1].Value) ? "" : m.Value);
        if (!Jargon(u)) return u;
        var parts = t.Split(": ");
        int n = 0;
        while (n < parts.Length && !Jargon(parts[n])) n++;
        var rest = string.Join(": ", parts[n..]);
        var keep = System.Array.FindAll(parts[..n], k => !Refused().IsMatch(k));
        string say =
            Passive().IsMatch(rest) ? "this is a test run, so nothing was changed"
            : NotStarted().IsMatch(rest) ? "this part of Mantle did not start. Restart Mantle to try again"
            : Late().IsMatch(rest) ? "Windows took too long to answer. Try again in a moment"
            : Down().IsMatch(rest) ? "Mantle's connection to Windows is restarting. Try again in a moment"
            : Old().IsMatch(rest) ? "this needs a newer version of Mantle. Restart Mantle to finish updating it"
            : Big().IsMatch(rest) ? "Windows sent back more than Mantle can show at once"
            : Denied().IsMatch(rest) ? "Windows did not allow it: it needs administrator rights"
            : Gone().IsMatch(rest) ? "Windows could not find it any more. Refresh and try again"
            : Broke().IsMatch(rest) ? "something went wrong inside Mantle. Try again; if it keeps happening, restart Mantle"
            : Spaces().Replace(Hresult().Replace(Code().Replace(Quoted().Replace(Sidecar().Replace(rest, "Mantle's connection to Windows$1"), " "), ""), "error"), " ").Trim();
        if (keep.Length > 0) return string.Join(": ", keep) + ": " + say;
        return say.Length == 0 ? say : char.ToUpperInvariant(say[0]) + say[1..];
    }
}
