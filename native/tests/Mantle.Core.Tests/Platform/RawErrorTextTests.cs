using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Platform;

/// <summary>
/// An exception's own text (.NET's or Windows') may hold a path, a title or a name, so it is never shown and never logged:
/// PlatformWords.Why gives the words for the screen, PlatformWords.Kind the type and codes for the log. This reads the
/// source of the app and the core and fails on a new use of the raw text. Exceptions whose words Mantle wrote (ISaid) are free.
/// </summary>
public class RawErrorTextTests
{
    /// File, the most lines it may have, and why. A file that is clean again leaves the list (LATER = its own lane may
    /// clean it at any time, so a clean one does not fail; take it off then).
    static readonly (string File, int Most, string Why)[] Allowed = {
        ("Mantle.Core/Platform/PlatformWords.cs", 3, "the one place that decides: Mantle's own words, and Windows' text for a bare error code"),
        ("Mantle.Core/Features/Spotify/SpotifyLink.cs", 1, "a.Message is a field of our own answer record, not an exception"),
        ("Mantle.Core/Features/TopBar/PingTestHistory.cs", 1, "reads only the position out of the parser's text, for the same words Electron Mantle says"),
        ("Mantle.App/Features/Unfold/UnfoldWindows.cs", 4, Later + "the unfold lane"),
        ("Mantle.Core/Features/Unfold/ScreenCamera.cs", 1, Later + "the camera lane"),
        ("Mantle.Core/Features/Unfold/ScreenCover.cs", 2, Later + "the unfold lane"),
        ("Mantle.Core/Features/Unfold/UnfoldFeature.Cover.cs", 1, Later + "the unfold lane"),
        ("Mantle.Core/Features/Unfold/UnfoldFeature.cs", 2, Later + "the unfold lane"),
        ("Mantle.Core/Features/Unfold/UnfoldStage.cs", 2, Later + "the unfold lane"),
        ("Mantle.App/Program.cs", 2, Later + "the first-start lane"),
        ("Mantle.App/Surfaces/Files/FilesWindow.Data.cs", 2, Later + "the files lane"),
        ("Mantle.App/Surfaces/Files/FilesWindow.cs", 2, Later + "the files lane"),
        ("Mantle.Core/Features/Files/FilesFeature.Shell.cs", 2, "FilesStopException: the search's own words (the files lane may mark it ISaid; LATER)"),
        ("Mantle.Core/Features/KeepReady.cs", 2, Later + "the files lane"),
    };

    const string Later = "LATER, not cleaned yet, belongs to ";

    static readonly RegexOptions O = RegexOptions.CultureInvariant;
    static readonly Regex Said = new(@"\bclass\s+(\w+)[^{;]*?\bISaid\b", O);

    /// Every raw use in one file's text, as "line: code".
    static List<string> Raw(string text, IReadOnlySet<string> said)
    {
        var types = @"(?:\w*Exception|" + string.Join("|", said.DefaultIfEmpty("SaidException").Select(Regex.Escape)) + ")";
        var code = string.Join("\n", text.Replace("\r", "").Split('\n').Select(l => Regex.Replace(l, @"^\s*//.*$|\s//\s.*$", "")));
        // where a name becomes an exception: "Exception e", "is X e", "Exception is { } e"
        var named = Regex.Matches(code, $@"\b({types})\??\s+(\w+)\b|\b(?:\w*Exception(?:\(\))?)\s+is\s+\{{\s*\}}\s+(\w+)", O)
            .Select(m => (m.Index, Type: m.Groups[1].Value, Name: m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value))
            .Where(d => d.Name is not ("when" or "is" or "or" or "and" or "e2e")).ToList();
        bool Own(string name, int at) => named.LastOrDefault(d => d.Name == name && d.Index < at) is { Name: not null } d && said.Contains(d.Type);

        var found = new SortedDictionary<int, string>();
        void Add(int at)
        {
            int line = code.AsSpan(0, at).Count('\n');
            found[line] = $"{line + 1}: {code.Split('\n')[line].Trim()}";
        }
        // any .Message at all, whatever it is read from
        foreach (Match m in Regex.Matches(code, @"(?:\bas\s+(?<cast>\w+)\s*\)|\b(?<name>\w+)|[)\]}])\s*[?!]?\.Message\b", O)) {
            if (m.Groups["cast"].Success && said.Contains(m.Groups["cast"].Value)) continue;
            if (m.Groups["name"].Success && Own(m.Groups["name"].Value, m.Index)) continue;
            Add(m.Index);
        }
        // the whole exception as text: e.ToString(), {e}, "..." + e, e + "..."
        foreach (var name in named.Select(d => d.Name).Distinct().ToList()) {
            var n = Regex.Escape(name);
            foreach (Match m in Regex.Matches(code, $@"(?<!\w)\b{n}[?!]?\.ToString\(|(?<!\{{)\{{{n}(?:[:,][^{{}}""]*)?\}}|""\s*\+\s*{n}\b(?!\s*[.(?!\[\w])|(?<![.\w]){n}\s*\+\s*\$?""", O))
                if (Kept(code, name, m.Index)) Add(m.Index);
        }
        foreach (Match m in Regex.Matches(code, @"(?:Exception|GetBaseException\(\)|GetException\(\))[?!]?\.ToString\(|\{\w+\.(?:Inner)?Exception\}|""\s*\+\s*\w+\.(?:Inner)?Exception\b(?!\s*[.?!])", O)) Add(m.Index);
        return found.Values.ToList();

        // the name still means the exception here: the last thing that declared it was one, and no other type did since
        bool Kept(string all, string name, int at)
        {
            var last = named.LastOrDefault(d => d.Name == name && d.Index < at);
            if (last.Name == null || said.Contains(last.Type)) return false;
            return !Regex.IsMatch(all[(last.Index + 1)..at], $@"\b(?:var|int|uint|long|string|double|char|foreach\s*\(\w+)\??\s+{Regex.Escape(name)}\b|\b{Regex.Escape(name)}\s*=>|[(,]\s*{Regex.Escape(name)}\s*[,)][^=;]*=>", O);
        }
    }

    static string Src([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src"));

    static List<(string Rel, string Text)> Files() => new[] { "Mantle.App", "Mantle.Core" }
        .SelectMany(p => Directory.EnumerateFiles(Path.Combine(Src(), p), "*.cs", SearchOption.AllDirectories))
        .Select(f => (Path.GetRelativePath(Src(), f).Replace('\\', '/'), f))
        .Where(f => !f.Item1.Contains("/obj/") && !f.Item1.Contains("/bin/"))
        .OrderBy(f => f.Item1, StringComparer.Ordinal).Select(f => (f.Item1, File.ReadAllText(f.f))).ToList();

    [Fact]
    public void No_exceptions_own_text_is_shown_or_logged()
    {
        var files = Files();
        Assert.True(files.Count > 500, $"only {files.Count} source files were found");
        var said = files.SelectMany(f => Said.Matches(f.Text)).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Contains("SaidException", said);
        var bad = new List<string>();
        foreach (var (rel, text) in files) {
            var raw = Raw(text, said);
            int most = Allowed.FirstOrDefault(a => a.File == rel).Most;
            if (raw.Count > most) bad.AddRange(raw.Select(r => rel + ":" + r));
        }
        Assert.True(bad.Count == 0, "raw exception text: use PlatformWords.Why for the screen and PlatformWords.Kind for the log\n" + string.Join("\n", bad));
    }

    [Fact]
    public void Every_allowed_file_exists_and_still_needs_its_place()
    {
        var files = Files().ToDictionary(f => f.Rel, f => f.Text);
        var said = files.Values.SelectMany(t => Said.Matches(t)).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (var (file, _, why) in Allowed) {
            Assert.NotEmpty(why);
            Assert.True(files.ContainsKey(file), file + " is not there: take it off the list");
            Assert.True(why.Contains("LATER", StringComparison.Ordinal) || Raw(files[file], said).Count > 0, file + " is clean: take it off the list");
        }
    }

    static readonly HashSet<string> Ours = new() { "SaidException", "GcalError" };

    [Theory]
    [InlineData("catch (Exception e) { _log($\"it failed: {e.Message}\"); }")]
    [InlineData("catch (Exception e) { _log(\"it failed: \" + e.Message); }")]
    [InlineData("catch (IOException bad) { return bad.Message; }")]
    [InlineData("void Say(Exception? e) => _log(e?.Message ?? \"\");")]
    [InlineData("catch (Exception e) { _log($\"it failed: {e}\"); }")]
    [InlineData("catch (Exception e) { _log(\"it failed: \" + e); }")]
    [InlineData("catch (Exception e) { _log(e + \" stopped it\"); }")]
    [InlineData("catch (Exception e) { _log(e.ToString()); }")]
    [InlineData("_log(t.Exception?.GetBaseException().Message);")]
    [InlineData("_log($\"it failed: {t.Exception}\");")]
    [InlineData("_log(\"it failed: \" + t.Exception);")]
    [InlineData("w.Error += (_, e) => _log(e.GetException().Message);")]
    [InlineData("app.UnhandledException += (_, e) => _log(e.Message);")]
    [InlineData("return new Win32Exception(code).Message;")]
    [InlineData("if (x.InnerException is { } inner) _log(inner.Message);")]
    [InlineData("catch (GcalError e) { A(e.Message); } catch (Exception e) { B(e.Message); }")]
    public void A_raw_use_is_caught(string code) => Assert.Single(Raw(code, Ours));

    [Theory]
    [InlineData("catch (JsonException) { return null; }")]
    [InlineData("catch (JsonException e) { return PlatformWords.JsonAt(e); }")]
    [InlineData("catch (JsonException e) { at = e.LineNumber; }")]
    [InlineData("catch (Exception e) { _log($\"it failed: {PlatformWords.Kind(e)}\"); return PlatformWords.Why(e); }")]
    [InlineData("catch (Exception e) { _log(\"it failed: \" + e.GetType().Name + \", 0x\" + e.HResult); }")]
    [InlineData("catch (GcalError e) { return e.Message; }")]
    [InlineData("string? own = (e as SaidException)?.Message;")]
    [InlineData("// never log e.Message here")]
    [InlineData("int n = 1;   // not e.Message")]
    [InlineData("catch (Exception e) { Fail(e); }\nvoid F() { foreach (var e in all) s += \"x\" + e; }")]
    [InlineData("catch (Exception e) { Fail(e); }\nvoid F() => all.Select(e => $\"{e}\");")]
    public void Handling_one_without_its_text_is_free(string code) => Assert.Empty(Raw(code, Ours));
}
