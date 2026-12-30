using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Docs;

/// Every test a row of docs/parity/*.md names is in the source, so a renamed or removed test takes its rows with it. Read as cited:
/// `Class`, `Class.cs`, `Class#Name`, `Class.Name`, `Class.cs#Name`, a part of a class (`StripTests.Menu`, its file's name), a further
/// `#Name` of the class before it, a name cut short with an ellipsis or *, and Electron's own `*.test.js`, with as much of its path as the row gives.
/// The checks of the installer's trial are cited by their names: `native/installer/ci-install-test.ps1#"a silent install starts nothing", #"the helper is installed"`.
public class LedgerCitesTests
{
    static readonly Regex Row = new(@"^\| *([A-Z0-9]+-\d+[a-z]?) *\|", RegexOptions.Compiled);
    static readonly Regex Native = new(@"(?<![\w-])([A-Z]\w*Tests)\b(?<!\bUiTests)(?:\.(?<part>[A-Z]\w*)(?=\.cs\b))?(?:\.cs\b)?(?:[#.]([A-Za-z_]\w*))?(\u2026|\.\.\.|\*)?|(?<=[\s(,])#([A-Z]\w*_\w*)(\u2026|\.\.\.|\*)?", RegexOptions.Compiled);
    static readonly Regex Electron = new(@"[\w./-]*[\w-]\.test\.(?:js|mjs|ps1)\b", RegexOptions.Compiled);
    static readonly Regex Class = new(@"\bclass\s+(\w+)", RegexOptions.Compiled);
    static readonly Regex Method = new(@"\b(?:void|Task|ValueTask)\s+(\w+)\s*\(", RegexOptions.Compiled);

    static readonly Regex Trial = new(@"native/installer/([\w.-]+\.ps1)(?=#"")|#""([^""]+)""", RegexOptions.Compiled);
    /// `Check 'name' (...)` in a script; one whose answer is a plain $false is only how a failure is said, so it proves nothing.
    static readonly Regex Checked = new(@"(?m)^(?!\s*#).*?\b(?:Check|Invoke-Step)\s+(?:'((?:[^']|'')*)'|""((?:[^""`]|`.)*)"")(?!\s+\$false\b)", RegexOptions.Compiled);
    static readonly Regex Filled = new(@"\$\((?:[^()]|\([^()]*\))*\)|\$\{\w+\}|\$\w+", RegexOptions.Compiled);

    /// The shared look module is a repository of its own; its tests are not in this one.
    const string Elsewhere = "look-sync/";

    [Fact]
    public void Every_test_a_row_names_is_in_the_source()
    {
        DirectoryInfo? d = new(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "docs", "parity"))) d = d.Parent;
        Assert.NotNull(d);
        var native = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string f in Files(Path.Combine(d.FullName, "tests"), "*.cs")) Read(native, Path.GetFileNameWithoutExtension(f), File.ReadAllText(f));
        string repo = d.Parent!.FullName;
        string[] electron = Files(repo, "*.test.*").Select(f => "/" + Path.GetRelativePath(repo, f).Replace('\\', '/')).ToArray();
        string[] docs = Directory.GetFiles(Path.Combine(d.FullName, "docs", "parity"), "*.md");
        Assert.True(docs.Length > 5 && native.Count > 300 && electron.Length > 100, $"{docs.Length} ledger files, {native.Count} test classes and {electron.Length} Electron tests were found: too few to judge by");

        var scripts = Directory.GetFiles(Path.Combine(d.FullName, "installer"), "*.ps1").ToDictionary(f => Path.GetFileName(f)!, File.ReadAllText, StringComparer.Ordinal);
        int checks = scripts.Values.Sum(s => Names(s).Count());
        Assert.True(scripts.Count > 3 && checks > 80, $"{scripts.Count} installer scripts with {checks} checks were found: too few to judge by");

        var missing = new List<string>();
        foreach (string f in docs.Order(StringComparer.Ordinal))
            missing.AddRange(Missing(File.ReadAllLines(f), native, electron, scripts).Select(m => Path.GetFileName(f) + " " + m));
        Assert.True(missing.Count == 0, $"{missing.Count} tests are cited and not in the source:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Each_way_to_cite_a_test_is_read_and_every_miss_is_listed()
    {
        var native = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        Read(native, "LampTests", "public partial class LampTests { [Fact] public void It_lights() { } }");
        Read(native, "LampTests.Dim", "public partial class LampTests { [Fact] public async Task It_dims_slowly() { } }");
        string[] electron = { "/lib/lamp.test.js", "/ui/lamp/page.test.js" };
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ci-lamp.ps1"] = "function Look([string]$why) {\n  Check \"${why}: the lamp is dark\" (Is-Dark)\n  Check \"$why`: no bulb is hot ($($bulbs.Count))\" $cold\n}\n" +
                "Look 'after the switch'\nCheck 'the lamp''s switch works' (Try-It)\nif ($no) { Check 'the lamp is not broken' $false $said }\n  # Check 'the lamp hums' (Hear-It)\nInvoke-Step 'plug' {\n}\n",
            ["other.ps1"] = "",
        };
        string[] There(string cell) => Missing(new[] { "| LMP-001 | Lamp | " + cell + " |" }, native, electron, scripts).ToArray();

        foreach (string ok in new[]
        {
            "tested:LampTests", "tested:Mantle.Core.Tests/Lamp/LampTests.cs", "LampTests#It_lights", "LampTests.It_lights, #It_dims_slowly", "LampTests.cs#It_dims_slowly.",
            "LampTests.Dim", "Mantle.UiTests/Lamp/LampTests.Dim.cs#It_dims_slowly", "LampTests#It_dims_\u2026", "LampTests#It_dims...", "UiTests LampTests (dims)", "LampTests.Dim.cs",
            "tested:native/installer/ci-lamp.ps1#\"after the switch: the lamp is dark\", #\"the lamp's switch works\" (with LampTests#It_lights)", "native/installer/ci-lamp.ps1#\"<when>: no bulb is hot (<n>)\"",
            "native/installer/ci-lamp.ps1#\"plug\"", "installer/ci-gone.ps1, native/installer/ci-gone.ps1",
            "lib/lamp.test.js", "lamp/page.test.js", "page.test.js (dim)", "look-sync/test/wash.test.js, every wash.test.js case", "sidecar/PingTest.cs, #paintLamp",
        })
            Assert.True(There(ok).Length == 0, ok + " was not read as there: " + string.Join("; ", There(ok)));

        Assert.Equal(new[] { "line 1 LMP-001: FanTests", "line 1 LMP-001: LampTests#It_hums", "line 1 LMP-001: LampTests#It_glows_\u2026", "line 1 LMP-001: LampTests#It_flickers", "line 1 LMP-001: LampTests.Dim#It_lights", "line 1 LMP-001: ui/fan/page.test.js" },
            There("FanTests#It_turns; LampTests.cs#It_hums, LampTests#It_glows_\u2026, #It_flickers; LampTests.Dim.cs#It_lights; ui/fan/page.test.js"));
        // a made-up check, a made-up moment of a real one, one that only says a failure, one in a comment, another script's, no script at all
        Assert.Equal(new[] { "the lamp sings", "after lunch: the lamp is dark", "the lamp is not broken", "the lamp hums" }.Select(n => "line 1 LMP-001: ci-lamp.ps1#\"" + n + "\"")
                .Concat(new[] { "line 1 LMP-001: other.ps1#\"plug\"", "line 1 LMP-001: ci-gone.ps1#\"plug\"" }),
            There("native/installer/ci-lamp.ps1#\"the lamp sings\", #\"after lunch: the lamp is dark\", #\"the lamp is not broken\", #\"the lamp hums\", #\"plug\"; native/installer/other.ps1#\"plug\"; native/installer/ci-gone.ps1#\"plug\""));
        Assert.Equal(new[] { "line 1 LMP-001: #\"plug\"" }, There("the trial #\"plug\""));
        Assert.Empty(Missing(new[] { "FanTests in the words above a table" }, native, electron, scripts));
    }

    static IEnumerable<string> Missing(string[] lines, Dictionary<string, HashSet<string>> native, string[] electron, Dictionary<string, string> scripts)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            Match row = Row.Match(lines[i]);
            if (!row.Success) continue;
            string at = $"line {i + 1} {row.Groups[1].Value}: ";
            string? last = null;
            foreach (Match m in Native.Matches(lines[i]))
            {
                bool more = m.Groups[4].Success;
                if (more && last == null) continue;                        // Electron's own #function
                string cls = more ? last! : m.Groups[1].Value, name = m.Groups[more ? 4 : 2].Value;
                bool cut = m.Groups[more ? 5 : 3].Success;
                if (m.Groups["part"].Success) cls += "." + m.Groups["part"].Value;
                if (!native.TryGetValue(cls, out var names)) { last = null; yield return at + cls; continue; }
                last = cls;
                if (name.Length == 0 || names.Contains(name) || native.ContainsKey(cls + "." + name) || cut && names.Any(n => n.StartsWith(name, StringComparison.Ordinal))) continue;
                yield return at + cls + "#" + name + (cut ? "\u2026" : "");
            }
            var cites = Electron.Matches(lines[i]).Select(m => m.Value).ToArray();
            var others = cites.Where(c => c.StartsWith(Elsewhere, StringComparison.Ordinal)).Select(c => c[(c.LastIndexOf('/') + 1)..]).ToHashSet(StringComparer.Ordinal);
            foreach (string c in cites)
                if (!others.Contains(c[(c.LastIndexOf('/') + 1)..]) && !electron.Any(e => e.EndsWith("/" + c.TrimStart('/'), StringComparison.Ordinal))) yield return at + c;
            string script = "";
            foreach (Match m in Trial.Matches(lines[i]))
            {
                if (m.Groups[1].Success) { script = m.Groups[1].Value; continue; }
                string name = m.Groups[2].Value;
                if (!scripts.TryGetValue(script, out string? text) || !Names(text).Any(n => Says(n, name, text))) yield return at + script + "#\"" + name + "\"";
            }
        }
    }

    /// The names a script's checks have: the plain ones, and as written the ones it fills in.
    static IEnumerable<(string Name, bool Fills)> Names(string script) =>
        Checked.Matches(script).Select(m => m.Groups[1].Success ? (m.Groups[1].Value.Replace("''", "'"), false) : (m.Groups[2].Value, true));

    /// Whether a cited name is this check's. What the script fills in is cited as `<word>`, or as a value that stands in the script in quotes.
    static bool Says((string Name, bool Fills) check, string cited, string script)
    {
        if (!check.Fills) return check.Name == cited;
        static string Plain(string s) => Regex.Escape(Regex.Replace(s, "`(.)", "$1"));
        var pattern = new System.Text.StringBuilder("^");
        int from = 0;
        foreach (Match f in Filled.Matches(check.Name)) { pattern.Append(Plain(check.Name[from..f.Index])).Append("(.+?)"); from = f.Index + f.Length; }
        Match m = Regex.Match(cited, pattern.Append(Plain(check.Name[from..])).Append('$').ToString());
        return m.Success && m.Groups.Cast<Group>().Skip(1).All(g => Regex.IsMatch(g.Value, "^<[^<>]+>$") || script.Contains("'" + g.Value + "'", StringComparison.Ordinal) || script.Contains("\"" + g.Value + "\"", StringComparison.Ordinal));
    }

    /// A file's test names go to every class in it and to the file's own name, so a class in parts has them all.
    static void Read(Dictionary<string, HashSet<string>> native, string file, string source)
    {
        var names = Method.Matches(source).Select(m => m.Groups[1].Value).ToArray();
        foreach (string c in Class.Matches(source).Select(m => m.Groups[1].Value).Append(file).Distinct())
        {
            if (!native.TryGetValue(c, out var all)) native[c] = all = new(StringComparer.Ordinal);
            all.UnionWith(names);
        }
    }

    static IEnumerable<string> Files(string dir, string pattern)
    {
        foreach (string f in Directory.EnumerateFiles(dir, pattern)) yield return f;
        foreach (string sub in Directory.EnumerateDirectories(dir))
            if (Path.GetFileName(sub) is not ("node_modules" or ".git" or "bin" or "obj" or "out") && !new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint))
                foreach (string f in Files(sub, pattern)) yield return f;
    }
}
