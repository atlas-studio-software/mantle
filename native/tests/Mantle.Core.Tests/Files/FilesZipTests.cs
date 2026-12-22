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

/// <summary>ZIP files on a real disk, in a folder the test made. After every bad case both sides are looked at: what was
/// there before is byte for byte the same, and nothing half made is left.</summary>
public class FilesZipTests
{
    static readonly CancellationToken Go = CancellationToken.None;

    /// An archive with these entries, as another program would have made it.
    static byte[] Made(params (string Name, string Text)[] entries)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true, Encoding.UTF8))
            foreach (var (name, text) in entries)
            {
                var e = z.CreateEntry(name, CompressionLevel.NoCompression);
                if (name.EndsWith('/')) continue;
                using var s = e.Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        return m.ToArray();
    }
    static string Zip(FilesBox b, string rel, params (string, string)[] entries) { b.Dir(b.Sandbox); return b.Bytes(b.P(rel), Made(entries)); }
    static byte[] Swap(byte[] all, string find, string with)
    {
        byte[] f = Encoding.ASCII.GetBytes(find), w = Encoding.ASCII.GetBytes(with);
        Assert.Equal(f.Length, w.Length);
        int n = 0;
        for (int i = 0; i + f.Length <= all.Length; i++) if (all.AsSpan(i, f.Length).SequenceEqual(f)) { w.CopyTo(all, i); n++; }
        Assert.True(n > 0);
        return all;
    }

    [Fact]
    public void A_folder_goes_in_and_comes_out_the_same()
    {
        using var b = new FilesBox();
        b.File_(b.P(@"in\a.txt"), "alpha");
        b.File_(b.P(@"in\sub\b.txt"), new string('b', 300_000));
        b.File_(b.P("in\\sub\\\u00e9t\u00e9 \u65e5.txt"), "names keep their letters");
        b.File_(b.P(@"in\none.txt"), "");
        b.Dir(b.P(@"in\empty"));
        var before = b.Tree(b.P("in"));
        var seen = new List<FilesZip.Progress>();
        var z = FilesZip.Zip(new[] { b.P("in") }, b.P("out.zip"), seen.Add, Go);
        Assert.Equal((4, 3, 0), (z.Files, z.Dirs, z.Links));
        Assert.NotEmpty(seen);
        Assert.Equal(seen[^1].Total, seen[^1].Done);
        var u = FilesZip.Unzip(b.P("out.zip"), b.P("back"), null, Go);
        Assert.Empty(u.Failed);
        Assert.Equal(4, u.Files);
        Assert.Equal(before, b.Tree(b.P(@"back\in")));
        Assert.Equal(before, b.Tree(b.P("in")));
    }

    [Fact]
    public void Two_items_of_one_name_are_both_in_the_archive()
    {
        using var b = new FilesBox();
        string one = b.File_(b.P(@"x\a.txt"), "one"), two = b.File_(b.P(@"y\a.txt"), "two");
        FilesZip.Zip(new[] { one, two }, b.P("out.zip"), null, Go);
        FilesZip.Unzip(b.P("out.zip"), b.P("back"), null, Go);
        Assert.Equal(("one", "two"), (b.Text(b.P(@"back\a.txt")), b.Text(b.P(@"back\a (2).txt"))));
    }

    [Fact]
    public void An_archive_never_takes_the_place_of_a_file()
    {
        using var b = new FilesBox();
        string a = b.File_(b.P("a.txt"), "new"), old = b.File_(b.P("out.zip"), "an older file");
        Assert.ThrowsAny<IOException>(() => FilesZip.Zip(new[] { a }, old, null, Go));
        Assert.Equal(("new", "an older file"), (b.Text(a), b.Text(old)));
    }

    [Fact]
    public void A_file_that_cannot_be_read_fails_the_archive_by_name_and_leaves_none()
    {
        using var b = new FilesBox();
        b.File_(b.P(@"in\a.txt"), "a");
        string held = b.File_(b.P(@"in\held.txt"), "held"), shut = b.File_(b.P(@"other\shut.txt"), "shut");
        using (b.Hold(held, FileShare.None))
            Assert.Contains("held.txt: " + FilesWords.Busy, Assert.Throws<FilesStopException>(() => FilesZip.Zip(new[] { b.P("in") }, b.P("out.zip"), null, Go)).Message);
        Assert.False(b.There(b.P("out.zip")));
        b.Deny(shut, FileSystemRights.ReadData);
        Assert.Contains("shut.txt: " + FilesWords.Denied, Assert.Throws<FilesStopException>(() => FilesZip.Zip(new[] { b.P("other") }, b.P("out.zip"), null, Go)).Message);
        Assert.False(b.There(b.P("out.zip")));
        Assert.Contains(FilesWords.Gone, Assert.Throws<FilesStopException>(() => FilesZip.Zip(new[] { b.P("in"), b.P("never.txt") }, b.P("out.zip"), null, Go)).Message);
        Assert.False(b.There(b.P("out.zip")));
        b.Allow(shut);
        Assert.Equal(("a", "held", "shut"), (b.Text(b.P(@"in\a.txt")), b.Text(held), b.Text(shut)));
    }

    [Fact]
    public void Stopping_an_archive_halfway_leaves_none_and_the_files_whole()
    {
        using var b = new FilesBox();
        b.Big(b.P(@"in\big.bin"), 4, 1);
        var before = b.Tree(b.P("in"));
        using var stop = new CancellationTokenSource();
        bool there = false;
        Assert.ThrowsAny<OperationCanceledException>(() => FilesZip.Zip(new[] { b.P("in") }, b.P("out.zip"), p => { there |= b.There(b.P("out.zip")); if (p.Done > 1 << 20) stop.Cancel(); }, stop.Token));
        Assert.True(there);                                      // it had begun
        Assert.False(b.There(b.P("out.zip")));
        Assert.Equal(before, b.Tree(b.P("in")));
    }

    [Fact]
    public void Links_are_left_out_counted_and_never_followed()
    {
        using var b = new FilesBox();
        b.File_(b.P(@"in\a.txt"), "a");
        b.File_(b.P(@"secret\s.txt"), "elsewhere");
        b.Junction(b.P(@"in\way"), b.P("secret"));
        var z = FilesZip.Zip(new[] { b.P("in") }, b.P("out.zip"), null, Go);
        Assert.Equal((1, 1), (z.Files, z.Links));
        FilesZip.Unzip(b.P("out.zip"), b.P("back"), null, Go);
        Assert.Equal(new[] { @"in", @"in\a.txt" }, b.Tree(b.P("back")).Keys);
        Assert.Equal(FilesZip.OnlyLinks, Assert.Throws<FilesStopException>(() => FilesZip.Zip(new[] { b.P(@"in\way") }, b.P("only.zip"), null, Go)).Message);
        Assert.False(b.There(b.P("only.zip")));
        Assert.Equal("elsewhere", b.Text(b.P(@"secret\s.txt")));
    }

    [Fact]
    public void Entries_that_point_out_of_the_folder_land_nowhere()
    {
        using var b = new FilesBox();
        b.File_(b.P("victim.txt"), "mine");
        Zip(b, "evil.zip", ("../victim.txt", "x"), (@"..\victim.txt", "x"), ("/victim.txt", "x"), ("C:/victim.txt", "x"), ("a/../../victim.txt", "x"), ("nul", "x"), ("com1.txt", "x"),
            ("a.txt:stream", "x"), ("dot.", "x"), ("good.txt", "good"));
        var before = b.Tree(b.Home);
        var u = FilesZip.Unzip(b.P("evil.zip"), b.P("back"), null, Go);
        Assert.Equal((1, 9), (u.Files, u.Failed.Count));
        Assert.All(u.Failed, f => Assert.Equal(FilesZip.BadEntryName, f.Why));
        var after = b.Tree(b.Home);
        Assert.Equal(new[] { @"sandbox\back", @"sandbox\back\good.txt" }, after.Keys.Except(before.Keys));
        Assert.All(before, x => Assert.Equal(x.Value, after[x.Key]));
    }

    [Theory]
    [InlineData("a/b.txt", @"C:\d\a\b.txt")] [InlineData(@"a\b.txt", @"C:\d\a\b.txt")] [InlineData("./a//b.txt", @"C:\d\a\b.txt")] [InlineData("a/", @"C:\d\a")]
    [InlineData("..", null)] [InlineData("a/..", null)] [InlineData("//server/share/x", null)] [InlineData("a/con.txt", null)] [InlineData("LPT\u00B9", null)]
    [InlineData("a. /b", null)] [InlineData("a|b", null)] [InlineData("", null)] [InlineData("/", null)] [InlineData("console.txt", @"C:\d\console.txt")]
    public void A_name_in_an_archive_goes_under_the_folder_or_nowhere(string name, string? to) => Assert.Equal(to, FilesZip.Target(@"C:\d", name));

    [Fact]
    public void A_damaged_entry_is_not_kept_and_the_rest_is()
    {
        using var b = new FilesBox();
        byte[] all = Made(("bad.txt", "BADBADBAD"), ("good.txt", "good"));
        b.Bytes(b.P("in.zip"), Swap(all, "BADBADBAD", "BADBAXBAD"));
        var u = FilesZip.Unzip(b.P("in.zip"), b.P("back"), null, Go);
        Assert.Equal(("bad.txt", FilesZip.Damaged), (Assert.Single(u.Failed).Name, u.Failed[0].Why));
        Assert.Equal(new[] { "good.txt" }, b.Tree(b.P("back")).Keys);
        Assert.Equal("good", b.Text(b.P(@"back\good.txt")));
    }

    [Fact]
    public void An_entry_that_comes_twice_is_kept_once_and_named()
    {
        using var b = new FilesBox();
        Zip(b, "in.zip", ("a.txt", "first"), ("A.TXT", "second"), ("a.txt/b.txt", "under a file"), ("d/", ""), ("d", "a file where a folder is"));
        var u = FilesZip.Unzip(b.P("in.zip"), b.P("back"), null, Go);
        Assert.Equal(new[] { "A.TXT", "a.txt/b.txt", "d" }, u.Failed.Select(f => f.Name));
        Assert.Equal(FilesZip.Twice, u.Failed[0].Why);
        Assert.Equal("first", b.Text(b.P(@"back\a.txt")));
        Assert.Equal(new[] { "a.txt", "d" }, b.Tree(b.P("back")).Keys);
    }

    [Fact]
    public void Nothing_is_extracted_into_a_place_that_is_taken()
    {
        using var b = new FilesBox();
        Zip(b, "in.zip", ("a.txt", "from the zip"));
        b.File_(b.P(@"taken\a.txt"), "mine");
        b.File_(b.P("file"), "a file");
        var before = b.Tree(b.Sandbox);
        Assert.Equal(FilesWords.Exists, Assert.Throws<FilesStopException>(() => FilesZip.Unzip(b.P("in.zip"), b.P("taken"), null, Go)).Message);
        Assert.Equal(FilesWords.Exists, Assert.Throws<FilesStopException>(() => FilesZip.Unzip(b.P("in.zip"), b.P("file"), null, Go)).Message);
        Assert.Equal(FilesWords.Gone, Assert.Throws<FilesStopException>(() => FilesZip.Unzip(b.P("in.zip"), b.P(@"nowhere\back"), null, Go)).Message);
        b.File_(b.P("not.zip"), "these are only words");
        Assert.Equal(FilesZip.NotZip, Assert.Throws<FilesStopException>(() => FilesZip.Unzip(b.P("not.zip"), b.P("back"), null, Go)).Message);
        b.Remove(b.P("not.zip"));
        Assert.Equal(before, b.Tree(b.Sandbox));
    }

    [Fact]
    public void Stopping_an_extraction_takes_away_only_what_it_made()
    {
        using var b = new FilesBox();
        Zip(b, "in.zip", ("d/a.txt", new string('a', 600_000)), ("d/b.txt", new string('b', 600_000)), ("e/c.txt", "c"));
        byte[] zip = b.BytesOf(b.P("in.zip"));
        using var stop = new CancellationTokenSource();
        // somebody saves a file of their own into the new folder while it runs
        Assert.ThrowsAny<OperationCanceledException>(() => FilesZip.Unzip(b.P("in.zip"), b.P("back"), p => { if (p.Item == "b.txt") { b.File_(b.P(@"back\d\mine.txt"), "mine"); stop.Cancel(); } }, stop.Token));
        Assert.Equal(new[] { "d", @"d\mine.txt" }, b.Tree(b.P("back")).Keys);
        Assert.Equal("mine", b.Text(b.P(@"back\d\mine.txt")));
        Assert.Equal(zip, b.BytesOf(b.P("in.zip")));
        using var again = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => FilesZip.Unzip(b.P("in.zip"), b.P("two"), p => again.Cancel(), again.Token));
        Assert.False(b.There(b.P("two")));
    }

    [Fact]
    public void What_comes_out_of_a_downloaded_archive_is_marked_as_downloaded()
    {
        using var b = new FilesBox();
        Zip(b, "in.zip", ("a.txt", "a"));
        byte[] mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
        b.Bytes(b.P("in.zip:Zone.Identifier"), mark);
        FilesZip.Unzip(b.P("in.zip"), b.P("back"), null, Go);
        Assert.Equal(mark, b.BytesOf(b.P(@"back\a.txt:Zone.Identifier")));
        Zip(b, "own.zip", ("a.txt", "a"));
        FilesZip.Unzip(b.P("own.zip"), b.P("mine"), null, Go);
        Assert.Null(b.BytesOf(b.P(@"mine\a.txt:Zone.Identifier")));
    }

    [Fact]
    public void An_archive_with_a_password_says_so_for_each_file()
    {
        using var b = new FilesBox();
        byte[] all = Made(("a.txt", "a"));
        for (int i = 0; i + 4 <= all.Length; i++)                 // the "encrypted" bit, in the entry and in the directory
        {
            if (all.AsSpan(i, 4).SequenceEqual(new byte[] { 0x50, 0x4B, 3, 4 })) all[i + 6] |= 1;
            if (all.AsSpan(i, 4).SequenceEqual(new byte[] { 0x50, 0x4B, 1, 2 })) all[i + 8] |= 1;
        }
        b.Bytes(b.P("in.zip"), all);
        var u = FilesZip.Unzip(b.P("in.zip"), b.P("back"), null, Go);
        Assert.Equal((0, FilesZip.Locked), (u.Files, Assert.Single(u.Failed).Why));
        Assert.Empty(b.Tree(b.P("back")));
    }

    [Fact]
    public void An_old_date_or_an_old_name_still_goes_through()
    {
        using var b = new FilesBox();
        string old = b.File_(b.P("old.txt"), "old");
        File.SetLastWriteTime(old, new DateTime(1970, 1, 1));
        FilesZip.Zip(new[] { old }, b.P("out.zip"), null, Go);
        FilesZip.Unzip(b.P("out.zip"), b.P("back"), null, Go);
        Assert.Equal((1980, "old"), (File.GetLastWriteTime(b.P(@"back\old.txt")).Year, b.Text(b.P(@"back\old.txt"))));
        Assert.Equal("\u00e9.txt", FilesZip.NameOf("\u00c3\u00a9.txt"));
        Assert.Equal("\u00e9.txt", FilesZip.NameOf("\u00e9.txt"));
    }

    [Theory]
    [InlineData("a.txt", false, "a (3).txt")] [InlineData("d.x", true, "d.x (2)")] [InlineData("free.txt", false, "free.txt")] [InlineData(".env", false, ".env (2)")]
    public void A_free_name_counts_up(string name, bool folder, string free) =>
        Assert.Equal(free, FilesZip.Free(name, n => n is "a.txt" or "a (2).txt" or "d.x" or ".env", folder));
}
