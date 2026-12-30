using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Mantle.Core.Tests.Features.Wallpapers;

namespace Mantle.Core.Tests.Features.Settings;

/// A section of Electron's Settings (ui/settings/sections) as text, with what its helpers put together at run time written out:
/// Accessibility names its rows by R('page', 'row') and builds them with B, and Privacy draws its 25 permission pages from one table.
static class ElectronSource
{
    const string One = @"'(?:[^'\\]|\\.)*'", Text = "(?:" + One + @"|""(?:[^""\\]|\\.)*"")";

    public static string Read(string section)
    {
        string js = File.ReadAllText(Path.Combine(WallKit.RepoRoot(), "ui", "settings", "sections", section + ".js")).Replace("\r\n", "\n");
        // words written once at the top: "admin: PAUSE_DOES", "SECURITY_APP + '.'"
        foreach (Match m in Regex.Matches(js, $@"^  const ([A-Z_]+) = ({One});", RegexOptions.Multiline))
        {
            string name = m.Groups[1].Value, words = m.Groups[2].Value;
            js = Regex.Replace(js, $@"\b(admin|help|label): {name}\b", x => x.Groups[1].Value + ": " + words);
            js = Regex.Replace(js, $@"\b{name} \+ '", _ => words[..^1]);
        }
        return section switch { "accessibility" => Accessibility(js), "privacy" => Privacy(js), _ => js };
    }

    static string Accessibility(string js)
    {
        js = Regex.Replace(js, @"\bR\('([\w-]+)', '([\w-]+)'\)", "'accessibility.$1.$2'");
        return Regex.Replace(js, $@"\bB\.(\w+)\('\w+', ({One}), ({One})(?:, ({One}))?(?:,\s+(\d+), (\d+))?", m =>
            $"kit.{(m.Groups[1].Value == "tool" ? "button" : m.Groups[1].Value)}({{ row: {m.Groups[2].Value}, label: {m.Groups[3].Value}"
            + (m.Groups[4].Success ? ", help: " + m.Groups[4].Value : "") + (m.Groups[5].Success ? $", min: {m.Groups[5].Value}, max: {m.Groups[6].Value}" : "")
            + (m.Groups[1].Value == "tool" ? ", text: 'Start'" : "") + " }");
    }

    static string Bare(string quoted) => quoted[1..^1].Replace("\\'", "'").Replace("\\\"", "\"");
    static string Inner(string s) => s.Replace("'", "\\'");
    static string Q(string s) => "'" + Inner(s) + "'";

    static string Privacy(string js)
    {
        var rows = new StringBuilder();
        // the switches: [key, row, label, help] in a list each, and search(flat(LIST), uri) makes the search entries of one
        foreach (Match m in Regex.Matches(js, @"^  const ([A-Z]+) = \[\[?.*?\];\n", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var list = Regex.Matches(m.Value, $@"\['\w+', '(privacy\.[\w.-]+)',\s+({Text}),\s+({Text})\]").Select(x => (Row: x.Groups[1].Value, Label: Bare(x.Groups[2].Value), Help: Bare(x.Groups[3].Value))).ToList();
            foreach (var r in list) rows.Append($"kit.toggle({{ row: '{r.Row}', label: {Q(r.Label)}, help: {Q(r.Help)} }});\n");
            js = Regex.Replace(js, $@"\bsearch\(flat\({m.Groups[1].Value}\)(?:, ({One}))?\)", x => "[" + string.Join(", ", list.Select((r, i) =>
                $"{{ row: '{r.Row}', label: {Q(r.Label)}, keywords: {Q(r.Help.ToLowerInvariant())}" + (i == 0 && x.Groups[1].Success ? ", uri: " + x.Groups[1].Value : "") + " }")) + "]");
        }
        // the permission pages: the rows of capPage and the loop over CAPS, once for each
        string page = Between(js, "      const device = kit.toggle(", "      const S = {") + Between(js, "        dnote.replaceChildren(", "\n");
        string loop = Between(js, "  CAPS.forEach(", "\n  });\n");
        var also = Regex.Matches(loop, @"if \(pid === '([\w-]+)'\) \{\n(.*?)\n    \}", RegexOptions.Singleline).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        string desktop = Regex.Match(loop, @"\.concat\(\[([^\]]*)\]\.indexOf\(pid\)").Groups[1].Value;
        var pages = new StringBuilder();
        foreach (Match m in Regex.Matches(js, $@"^    \[({Text}), {Text}, ({Text}), ({Text}), ([^,]+), ({Text}), ({Text})\],$", RegexOptions.Multiline))
        {
            string id = Bare(m.Groups[1].Value), title = Bare(m.Groups[2].Value), noun = Bare(m.Groups[3].Value), uri = m.Groups[5].Value, words = Bare(m.Groups[6].Value);
            string Row(string name, string label, string more, string? link = null) => $"{{ row: 'privacy.{id}.{name}', label: {Q(label)}, keywords: {Q(words + more)}" + (link is null ? "" : ", uri: " + link) + " }";
            pages.Append($"    pages.push({{ id: '{id}', title: {Q(title)}, icon: {m.Groups[4].Value}, help: {Q("Which apps can access " + noun)},\n      search: ["
                + Row("user", "Let apps access " + noun, " " + title.ToLowerInvariant() + " permission", uri) + ", " + Row("device", title + " access", " everyone this pc") + ", " + Row("apps", title + ": app permissions", " apps allow deny")
                + (desktop.Contains($"'{id}'") ? ", " + Row("desktop", "Let desktop apps access " + noun, " desktop apps") : "") + "] });\n");
            if (also.TryGetValue(id, out string? next)) pages.Append(next + "\n");
            rows.Append(Regex.Replace(page, @"\bR\('([\w-]+)'\)", $"'privacy.{id}.$1'").Replace("title + ' access'", Q(title + " access")).Replace("' + noun + '", Inner(noun)).Replace("' + noun", Inner(noun) + "'"));
        }
        return rows + js.Replace(loop, pages.ToString());
    }

    static string Between(string js, string from, string to)
    {
        int at = js.IndexOf(from, StringComparison.Ordinal), end = at < 0 ? -1 : js.IndexOf(to, at, StringComparison.Ordinal);
        return end < 0 ? throw new InvalidOperationException("Electron's source has no longer \"" + from.Trim() + "\"") : js[at..end];
    }
}
