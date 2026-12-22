using System.Text.RegularExpressions;

namespace Mantle.Core.Features.BarShell;

/// <summary>
/// ui/bar/bar.js PLAIN / plain() / said(): a reason written for the log is put in plain words before it reaches a chip, a
/// tooltip or a menu. The log keeps the original.
/// </summary>
public static class PlainWords
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, C = RegexOptions.CultureInvariant;

    static readonly (Regex Find, string Put)[] Table =
    [
        (new(@"\bthe sidecar\b", I), "Mantle's helper"), (new(@"\bsidecar\b", I), "Mantle's helper"),
        (new(@"\bthe bridge\b", I), "Mantle"), (new(@"\bbridge\b", I), "Mantle"), (new(@"\bwindow\.mantle\b", C), "Mantle"),
        (new(@"\bpreload\b", I), "Mantle"), (new(@"\brenderer\b", I), "bar"), (new(@"\bIPC\b", C), "Mantle"),
        (new(@"\bhwnds?\b", I), "window"), (new(@"\bAUMID\b", C), "app"), (new(@"\bdryRun\b", C), "test"),
        (new(@"\s*\((?:main\.js|lib\/|sidecar\/)[^)]*\)", C), ""),
        (new(@"\s*\(?\b(?:0x[0-9a-f]{8}|E(?:NOENT|ACCES|PERM|BUSY|TIMEDOUT|PIPE|CONNRESET))\b\)?", I), ""),
        (new(@"\b(?:bar|qs|sys|state|jumplist|media|net|tray|osd|notifs|corners|shell|launcher|volume|battery|spotify|downloads|gamemode|powermode|topbar)\.[a-z][a-z.]*\b", C), "Mantle"),
        (new(@"\bundefined\b|\bnull\b|\bNaN\b|\[object Object\]", C), "nothing"),
    ];
    static readonly Regex Twice = new(@"Mantle(?:'s helper)? Mantle\b", C), Spaces = new(@"\s{2,}", C);

    static readonly Regex Techy = new(
        @"\b(?:hook|exit code|code \d|legacy|explorer|exposes|pid|exe|win32|hresult|stack|timed? ?out|\d+ ?ms|build|api|dll|handle|registry|nothing)\b|\.exe\b|0x[0-9a-f]", I);

    /// bar.js plain(): the words that are only for the log are replaced or removed.
    public static string Plain(string? s)
    {
        string t = s ?? "";
        foreach (var (find, put) in Table) t = find.Replace(t, put);
        return Spaces.Replace(Twice.Replace(t, "Mantle"), " ").Trim();
    }

    /// bar.js said(): the reason when it reads plainly, else the bar's own sentence for that problem.
    public static string Said(string? raw, string fallback)
    {
        string p = string.IsNullOrEmpty(raw) ? "" : Plain(raw);
        return p.Length > 0 && !Techy.IsMatch(p) ? Cap(p) : fallback;
    }

    public static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
