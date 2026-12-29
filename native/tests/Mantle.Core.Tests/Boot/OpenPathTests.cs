using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// <summary>
/// PKG-043: what may not happen between the trigger of an open and the window being shown. The App project is not
/// referenced here, so its files are read as TEXT: the code between a surface's `_timing.Start(` and `_timing.Shown()`,
/// and the methods of the same surface it reaches in two steps.
/// What this does NOT see, said where it belongs (ship.md PKG-043): the wait of the clipboard panel for its list, which
/// is in Core before the panel is told to show; the place Settings asks Core for before its first open (counted in its
/// time); code in other classes, such as the picture of the screen behind the light launcher.
/// </summary>
public class OpenPathTests
{
    /// Surface, its folder under Surfaces, the name its files start with.
    public static TheoryData<string, string, string> Surfaces => new()
    {
        { "settings", "Settings", "SettingsSurface" },
        { "taskmgr", "TaskManagerWindow", "TaskMgrSurface" },
        { "notes", "QuickNotes", "NotesSurface" },
        { "clipboard", "Clipboard", "ClipboardSurface" },
        { "clips", "Clips", "ClipsGallery" },
        { "launcher", "Launcher", "LauncherSurface" },
    };

    /// The list: calls that block the UI thread for an unknown time (a process, WMI, the network, a scan, a wait).
    static readonly Regex Slow = new(
        @"\bProcess\.Start|powershell|\bSystem\.Management|\bManagementObject|\bDirectory\.|\bFile\.(?!Exists)|\bGetFiles\(|\bEnumerateF\w+\(|"
        + @"\bHttpClient\b|\bWebRequest\b|\bThread\.Sleep|\.GetResult\(|\.Wait\(|\.WaitOne\(|\.WaitForExit\(|\bOpenSubKey\(|\bBackdrop\.Grab\(",
        RegexOptions.IgnoreCase);
    /// And in the open itself nothing is asked of Core or the sidecar and waited for.
    static readonly Regex Asks = new(@"\bawait\b|\bCallAsync\(");
    /// Reached in the source, never in a real run: the launcher's made-up answers are read from a file in a test run only.
    static readonly string[] TestOnly = { "launcher.Faked" };

    static string SurfacesDir([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "Mantle.App", "Surfaces"));

    static string Read(string folder, string prefix)
    {
        string[] files = Directory.GetFiles(Path.Combine(SurfacesDir(), folder), prefix + "*.cs").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(files);
        return string.Join('\n', files.Select(f => Bare(File.ReadAllText(f))));
    }

    /// The code without its comments.
    static string Bare(string text) =>
        Regex.Replace(Regex.Replace(text.Replace("\r", ""), @"/\*.*?\*/", "", RegexOptions.Singleline), @"(?<!:)//[^\n]*", "");

    static readonly Regex Start = new(@"_timing\??\.Start\("), Shown = new(@"_timing\??\.Shown\(\)");
    static readonly Regex Method = new(
        @"^    (?:(?:public|internal|private|protected|static|async|override|unsafe) )*[\w<>?\[\],.() ]+? (\w+)\([^\n]*?\)\s*(\{|=>)", RegexOptions.Multiline);

    /// The first stretch from the start of the clock to the window being shown.
    static string Opening(string code)
    {
        var a = Start.Match(code);
        Assert.True(a.Success, "no _timing.Start( here");
        var z = Shown.Match(code, a.Index);
        Assert.True(z.Success, "no _timing.Shown() after _timing.Start(");
        return code[a.Index..z.Index];
    }

    static Dictionary<string, string> Methods(string code)
    {
        var d = new Dictionary<string, string>();
        foreach (Match m in Method.Matches(code))
        {
            int from = m.Groups[2].Index, to;
            if (m.Groups[2].Value == "{")
            {
                int deep = 0;
                for (to = from; to < code.Length; to++)
                {
                    if (code[to] == '{') deep++;
                    else if (code[to] == '}' && --deep == 0) break;
                }
            }
            else to = code.IndexOf(";\n", from, StringComparison.Ordinal) is var e and >= 0 ? e : code.Length;
            string name = m.Groups[1].Value;
            d[name] = (d.TryGetValue(name, out var had) ? had + "\n" : "") + code[from..to];   // overloads together
        }
        return d;
    }

    /// Every slow call in the opening and in what it calls, two steps deep: "surface.Method: the line".
    static List<string> Hits(string surface, string code, out int reached)
    {
        var all = Methods(code);
        var seen = new HashSet<string>();
        var hits = new List<string>();
        var todo = new Queue<(string Name, string Body, int Deep)>();
        todo.Enqueue(("the opening", Opening(code), 0));
        while (todo.Count > 0)
        {
            var (name, body, deep) = todo.Dequeue();
            if (!TestOnly.Contains(surface + "." + name))
                hits.AddRange(body.Split('\n').Where(l => Slow.IsMatch(l)).Select(l => $"{surface}.{name}: {l.Trim()}"));
            if (deep == 2) continue;
            foreach (Match c in Regex.Matches(body, @"(?<![.\w])(\w+)\("))
                if (all.TryGetValue(c.Groups[1].Value, out var next) && seen.Add(c.Groups[1].Value))
                    todo.Enqueue((c.Groups[1].Value, next, deep + 1));
        }
        reached = seen.Count;
        return hits;
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void PKG043_an_open_waits_for_nothing_before_its_window_is_shown(string surface, string folder, string prefix)
    {
        string open = Opening(Read(folder, prefix));
        Assert.True(!Asks.IsMatch(open), $"{surface} asks and waits between the trigger and the window: put it after _timing.Shown()");
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void PKG043_no_process_scan_network_or_wait_is_on_the_way_to_the_window(string surface, string folder, string prefix)
    {
        var hits = Hits(surface, Read(folder, prefix), out int reached);
        Assert.True(reached > 3, $"{surface}: only {reached} methods were followed, so this test no longer reads the open");
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void PKG047_every_surface_says_shown_drawn_and_gone(string surface, string folder, string prefix)
    {
        string code = Read(folder, prefix);
        foreach (string word in new[] { "Shown", "Rows", "Gone" })
            Assert.True(Regex.IsMatch(code, $@"_timing\??\.{word}\(\)"), $"{surface} never says {word}()");
    }

    [Fact]
    public void PKG043_the_reader_sees_a_slow_call_two_steps_away_and_not_a_comment()
    {
        var code = new StringBuilder();
        code.Append("class X\n{\n    void Open()\n    {\n        _timing?.Start(at);\n        Make();\n        _timing?.Shown();\n        File.ReadAllText(p);\n    }\n");
        code.Append("    void Make() { Fill(); } // File.ReadAllText\n    static int Fill()\n    {\n        return Directory.GetFiles(p).Length;\n    }\n}\n");
        var hits = Hits("x", Bare(code.ToString()), out int reached);
        Assert.Equal(2, reached);
        Assert.Equal("x.Fill: return Directory.GetFiles(p).Length;", Assert.Single(hits));
    }
}
