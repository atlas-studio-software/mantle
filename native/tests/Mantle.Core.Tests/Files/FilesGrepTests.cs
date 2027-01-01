using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using Mantle.Core.Features.Files;
using Mantle.Sidecar.Tests.Files;
using Xunit;

namespace Mantle.Core.Tests.Files;

/// <summary>Search in names and contents, and what the preview pane reads, against real files in a folder the test made.</summary>
public class FilesGrepTests
{
    static (List<FilesGrep.Hit> Hits, FilesGrep.Stats End) Find(FilesBox b, string q, int max = FilesGrep.Max)
    {
        var all = new List<FilesGrep.Hit>();
        var s = FilesGrep.Search(b.P("in"), q, all.AddRange, CancellationToken.None, max);
        return (all, s);
    }
    static byte[] Doc(string part, string xml)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) using (var s = z.CreateEntry(part).Open()) s.Write(Encoding.UTF8.GetBytes(xml));
        return m.ToArray();
    }

    [Fact]
    public void Names_and_the_words_inside_are_found_in_every_kind_of_text()
    {
        using var b = new FilesBox();
        b.File_(b.P(@"in\Needle list.txt"), "nothing here");
        b.File_(b.P(@"in\sub\plain.txt"), "line one\r\nthe NEEDLE is here\r\nline three");
        b.Bytes(b.P(@"in\wide.txt"), Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("wide needle \u00e9")).ToArray());
        b.Bytes(b.P(@"in\big-end.txt"), Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("other needle")).ToArray());
        b.Bytes(b.P(@"in\letter.docx"), Doc("word/document.xml", "<w:p><w:r><w:t>a nee</w:t></w:r><w:r><w:t>dle</w:t></w:r></w:p><w:p>the needle &amp; thread</w:p>"));
        b.Bytes(b.P(@"in\sheet.xlsx"), Doc("xl/sharedStrings.xml", "<si><t>needle cell</t></si>"));
        b.Bytes(b.P(@"in\talk.pptx"), Doc("ppt/slides/slide1.xml", "<a:p><a:t>needle slide</a:t></a:p>"));
        b.Bytes(b.P(@"in\open.odt"), Doc("content.xml", "<text:p>needle open</text:p>"));
        b.Bytes(b.P(@"in\binary.xyz"), Encoding.ASCII.GetBytes("needle\0needle"));
        b.File_(b.P(@"in\picture.png"), "needle");
        b.Bytes(b.P(@"in\broken.docx"), Encoding.ASCII.GetBytes("needle, but not a document"));
        b.Dir(b.P(@"in\needle folder"));
        var (hits, end) = Find(b, " needle ");
        Assert.Equal(new[] { "big-end.txt", "letter.docx", "Needle list.txt", "needle folder", "open.odt", "plain.txt", "sheet.xlsx", "talk.pptx", "wide.txt" }.Order(StringComparer.Ordinal), hits.Select(h => h.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "Needle list.txt", "needle folder" }, hits.Where(h => !h.Content).Select(h => h.Name).Order(StringComparer.Ordinal));
        Assert.Contains("the NEEDLE is here", hits.Single(h => h.Name == "plain.txt").Snip);
        Assert.Contains("the needle & thread", hits.Single(h => h.Name == "letter.docx").Snip);
        Assert.Equal((9, false, 0), (end.Count, end.Capped, end.Denied));
        Assert.Equal(3, end.Skipped);                              // the binary one, the picture, the broken document
        Assert.Equal(b.P(@"in\sub\plain.txt"), hits.Single(h => h.Name == "plain.txt").Path);
    }

    [Fact]
    public void A_star_or_a_question_mark_searches_names_only()
    {
        using var b = new FilesBox();
        b.File_(b.P(@"in\a1.txt"), "x");
        b.File_(b.P(@"in\a22.txt"), "a?.txt");
        b.File_(b.P(@"in\b.log"), "*.txt");
        Assert.Equal(new[] { "a1.txt" }, Find(b, "a?.txt").Hits.Select(h => h.Name));
        Assert.Equal(new[] { "a1.txt", "a22.txt" }, Find(b, "*.TXT").Hits.Select(h => h.Name).Order());
    }

    [Theory]
    [InlineData("Report.txt", "port", true)] [InlineData("Report.txt", "port*", false)] [InlineData("Report.txt", "*port*", true)] [InlineData("Report.txt", "r?port.*", true)]
    [InlineData("a", "?", true)] [InlineData("ab", "?", false)] [InlineData("a[1].txt", "[1]", true)] [InlineData("abc", "a*b*c*", true)] [InlineData("abc", "*d", false)]
    public void Names_match_as_people_write_them(string name, string q, bool yes) => Assert.Equal(yes, FilesGrep.NameMatches(name, q));

    [Fact]
    public void Many_stars_answer_at_once()
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(FilesGrep.NameMatches(new string('a', 255), string.Concat(Enumerable.Repeat("*a", 120)) + "*b"));
        Assert.True(t.ElapsedMilliseconds < 1000, $"{t.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Links_are_not_followed_and_what_cannot_be_read_is_counted()
    {
        using var b = new FilesBox();
        b.File_(b.P(@"secret\needle.txt"), "needle");
        b.File_(b.P(@"in\held.txt"), "needle");
        string shut = b.Dir(b.P(@"in\shut"));
        b.File_(b.P(@"in\shut\s.txt"), "needle");
        b.Junction(b.P(@"in\way"), b.P("secret"));
        b.Deny(shut, FileSystemRights.ListDirectory);
        using (FilesBox.AsAPlainUser())                          // the runner is an administrator who may list what is denied
        using (b.Hold(b.P(@"in\held.txt"), FileShare.None))
        {
            var (hits, end) = Find(b, "needle");
            Assert.Empty(hits);
            Assert.Equal((0, 2), (end.Count, end.Denied));
        }
        b.Allow(shut);
        Assert.Equal(2, Find(b, "needle").End.Count);
    }

    [Fact]
    public void A_search_stops_at_its_limit_and_when_told()
    {
        using var b = new FilesBox();
        for (int i = 0; i < 30; i++) b.File_(b.P($@"in\n{i}.txt"), "x");
        var (hits, end) = Find(b, "n", max: 10);
        Assert.Equal((10, 10, true), (hits.Count, end.Count, end.Capped));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FilesGrep.Search(b.P("in"), "n", _ => { }, stop.Token));
        Assert.ThrowsAny<IOException>(() => FilesGrep.Search(b.P("nowhere"), "n", _ => { }, CancellationToken.None));
    }

    [Fact]
    public void A_file_over_the_limit_is_matched_by_name_only()
    {
        using var b = new FilesBox();
        b.Dir(b.P("in"));
        b.Bytes(b.P(@"in\big.txt"), Encoding.ASCII.GetBytes("needle" + new string(' ', FilesGrep.FileMax)));
        Assert.Equal((0, 1), (Find(b, "needle").End.Count, Find(b, "needle").End.Skipped));
        Assert.Equal(1, Find(b, "big").End.Count);
    }

    [Fact]
    public void A_snippet_is_one_line_around_the_match()
    {
        string s = FilesGrep.Snippet(new string('a', 200) + "\r\n  needle\t\t" + new string('b', 200), 204, 6);
        Assert.Contains("a needle b", s);
        Assert.True(s.Length <= FilesGrep.SnipLen + 2 && s[0] == '\u2026' && s[^1] == '\u2026', s);
        Assert.Equal("needle", FilesGrep.Snippet("needle", 0, 6));
    }

    // ---- the preview pane

    static string? Get(System.Text.Json.Nodes.JsonObject o, string k) => o[k]?.ToString();

    [Fact]
    public void A_preview_shows_text_and_says_why_not()
    {
        using var b = new FilesBox();
        var o = FilesPreview.Of(b.File_(b.P("a.txt"), "hello \u00e9"));
        Assert.Equal(("text", "hello \u00e9", "false", "8"), (Get(o, "kind"), Get(o, "text"), Get(o, "truncated"), Get(o, "size")));
        o = FilesPreview.Of(b.File_(b.P("empty.txt"), ""));
        Assert.Equal(("text", "", "empty"), (Get(o, "kind"), Get(o, "text"), Get(o, "encoding")));
        Assert.Equal(("text", "words"), (Get(FilesPreview.Of(b.File_(b.P("noext"), "words")), "kind"), Get(FilesPreview.Of(b.P("noext")), "text")));
        Assert.Equal(("none", FilesPreview.IsBinary), (Get(o = FilesPreview.Of(b.Bytes(b.P("x.dat"), new byte[] { 1, 0, 2, 0, 0, 7 })), "kind"), Get(o, "why")));
        o = FilesPreview.Of(b.File_(b.P("a b#1.png"), "not really a picture"));
        Assert.Equal("image", Get(o, "kind"));
        Assert.EndsWith("/a%20b%231.png", Get(o, "url"));
        Assert.Contains(".heic", Get(FilesPreview.Of(b.File_(b.P("p.heic"), "x")), "why"));
        o = FilesPreview.Of(b.Dir(b.P("folder")));
        Assert.Equal(("none", FilesPreview.IsFolder, "true"), (Get(o, "kind"), Get(o, "why"), Get(o, "folder")));
        Assert.Contains(FilesWords.Gone, Get(FilesPreview.Of(b.P("never.txt")), "why"));
        using (b.Hold(b.P("a.txt"), FileShare.None)) Assert.Contains(FilesWords.Busy, Get(FilesPreview.Of(b.P("a.txt")), "why"));
    }

    [Fact]
    public void A_preview_whose_file_goes_away_says_so_and_a_format_fault_keeps_its_own_words()
    {
        static IOException Io(int code) => new("made up", unchecked((int)0x80070000) | code);
        Assert.Equal("it cannot be read: " + FilesWords.Gone, FilesPreview.Lost(new FileNotFoundException()));
        Assert.Equal("it cannot be read: " + FilesWords.Gone, FilesPreview.Lost(new DirectoryNotFoundException()));
        Assert.Equal("it cannot be read: " + FilesWords.NoDrive, FilesPreview.Lost(Io(21)));
        Assert.Equal("it cannot be read: " + FilesWords.Unreachable, FilesPreview.Lost(Io(53)));
        Assert.Null(FilesPreview.Lost(new System.Runtime.InteropServices.COMException("made up", unchecked((int)0x88982F50))));   // a picture with no decoder
        Assert.Null(FilesPreview.Lost(new System.Runtime.InteropServices.COMException("made up", unchecked((int)0x8007052B))));   // a PDF with a password
        Assert.Null(FilesPreview.Lost(Io(32)));
    }

    [Fact]
    public void A_long_text_is_cut_without_a_broken_letter_at_the_end()
    {
        using var b = new FilesBox();
        string text = "a" + new string('\u00e9', FilesPreview.TextMax);          // two bytes each: the cut falls inside one
        var o = FilesPreview.Of(b.File_(b.P("long.txt"), text));
        string got = Get(o, "text")!;
        Assert.Equal(("text", "true"), (Get(o, "kind"), Get(o, "truncated")));
        Assert.Equal(text[..got.Length], got);
        Assert.Equal(FilesPreview.TextMax / 2, got.Length);
    }
}
