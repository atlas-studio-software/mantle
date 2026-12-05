using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// <summary>
/// lane desk-literal: the scripts a cloud run reaches call every other script by a literal path built from
/// $PSScriptRoot (`&amp; (Join-Path $PSScriptRoot '..\x.ps1')` or `&amp; "$PSScriptRoot\x.ps1"`), never through a variable
/// (`$x = Join-Path $root 'x.ps1'; &amp; $x`, or `-File $x`). The go-live guard that reads a cloud command's scripts can
/// follow the literal forms; a variable built from a run-time root it cannot follow, so the card asks for a reason
/// nobody can read. Read as TEXT only: no PowerShell runs here.
/// Scanned: native/tools/ci.ps1, native/tools/desk/*.ps1, native/tools/parity/**/*.ps1.
/// Left out by design: switch-to-native.ps1, switch-back.ps1 and install-autostart.ps1 (they run from the installed
/// zip's tools folder next to the exe, not from a checkout) and trial/prove-switch.ps1 (it runs those scripts next to
/// the exe it switches to, which is the layout it proves).
/// </summary>
public class ToolScriptCallTests
{
    static readonly string[] LeftOut = { "switch-to-native.ps1", "switch-back.ps1", "install-autostart.ps1", "trial/prove-switch.ps1" };

    // $name = <anything ending in a quoted .ps1 literal, maybe closed by one ')'>
    static readonly Regex Assign = new(@"^\s*\$(\w+)\s*=\s*.*['""][^'""]*\.ps1['""]\s*\)?\s*$", RegexOptions.Compiled);
    // a call through a variable: "& $name" (not the &1 of 2>&1) or "-File $name" / "'-File', $name"
    static readonly Regex Call = new(@"(?<![>\w])&\s+\$(\w+)\b|-File'?\s*,?\s+\$(\w+)\b", RegexOptions.Compiled);

    static string? ToolsDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
            string c = Path.Combine(d.FullName, "native", "tools");
            if (File.Exists(Path.Combine(c, "ci.ps1")) && Directory.Exists(Path.Combine(c, "parity"))) return c;
        }
        return null;
    }

    [Fact]
    public void No_script_in_the_ci_and_parity_tools_is_called_through_a_variable()
    {
        string? tools = ToolsDir();
        Assert.True(tools != null, "native/tools (with ci.ps1 and parity/) was not found above the tests");
        string repo = Path.GetFullPath(Path.Combine(tools!, "..", ".."));
        var files = new List<string> { Path.Combine(tools!, "ci.ps1") };
        string desk = Path.Combine(tools!, "desk");
        if (Directory.Exists(desk)) files.AddRange(Directory.GetFiles(desk, "*.ps1", SearchOption.TopDirectoryOnly));
        files.AddRange(Directory.GetFiles(Path.Combine(tools!, "parity"), "*.ps1", SearchOption.AllDirectories));
        files.Sort(StringComparer.OrdinalIgnoreCase);

        var hits = new List<string>();
        foreach (string f in files) {
            string[] lines = File.ReadAllLines(f);
            var assigned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++) {
                var a = Assign.Match(lines[i]);
                if (a.Success && !assigned.ContainsKey(a.Groups[1].Value)) assigned[a.Groups[1].Value] = i + 1;
            }
            if (assigned.Count == 0) continue;
            string rel = Path.GetRelativePath(repo, f).Replace('\\', '/');
            for (int i = 0; i < lines.Length; i++) {
                if (lines[i].TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                foreach (Match m in Call.Matches(lines[i])) {
                    bool amp = m.Groups[1].Success;
                    string name = amp ? m.Groups[1].Value : m.Groups[2].Value;
                    if (!assigned.TryGetValue(name, out int at)) continue;
                    hits.Add($"{rel}:{i + 1}: {(amp ? "&" : "-File")} ${name} calls a script through a variable (assigned at :{at} from a .ps1 path); call it by a literal path from $PSScriptRoot");
                }
            }
        }
        Assert.True(hits.Count == 0, $"{hits.Count} script call(s) through a variable in {files.Count} scanned file(s) (left out by design: {string.Join(", ", LeftOut)}):\n" + string.Join("\n", hits));
    }
}
