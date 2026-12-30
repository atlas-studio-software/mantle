using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Mantle.Core.Features.Files.Model;
using Xunit;
using M = Mantle.Core.Features.Files.Model.FilesModel;

namespace Mantle.Core.Tests.Files.Model;

/// <summary>Port of ui/files/model.test.js, case for case. Dropped: the JS-only checks of a shared error table and a page bug's
/// log line, and the duplicate group name, which .NET allows. .NET names its own reason for a bad pattern.</summary>
public sealed class FilesModelTests
{
    internal static FileItem It(string n, bool d = false, long s = 0, long m = 0, int a = 32) => new() { N = n, D = d, S = s, M = m, A = a };
    static string[] Names(IEnumerable<FileItem> x) => x.Select(i => i.N).ToArray();
    static long At(int y, int mo, int d, int h = 12, int min = 0) => new DateTimeOffset(new DateTime(y, mo, d, h, min, 0, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    static readonly TypedContext Ctx = new(@"C:\Users\kim\Documents", @"C:\Users\kim", new Dictionary<string, string> { ["downloads"] = @"C:\Users\kim\Downloads" });

    [Fact]
    public void Emptying_the_Bin_names_a_number_only_when_the_whole_list_is_in()
    {
        const string end = " will be deleted for good, from every drive. This cannot be undone.";
        Assert.Equal("All 12 items (" + FilesModel.FmtSize(3072) + ")" + end, FilesModel.EmptyWords(12, 3072, whole: true));
        Assert.Equal("All 1 item" + end, FilesModel.EmptyWords(1, 0, whole: true));
        Assert.Equal("Everything in it" + end, FilesModel.EmptyWords(300, 3072, whole: false));     // still reading, or broke off
        Assert.Equal("Everything in it" + end, FilesModel.EmptyWords(0, null, whole: true));        // asked from another folder
    }

    [Theory]
    [InlineData("c:", @"C:\")]
    [InlineData("c:/Users//x/", @"C:\Users\x")]
    [InlineData(@"C:\a\b\..\.\c", @"C:\a\c")]
    [InlineData(@"C:\..\..", @"C:\")]
    [InlineData(@"\\srv\share\", @"\\srv\share")]
    [InlineData(@"\\srv", null)]
    [InlineData(@"foo\bar", null)]
    [InlineData("mantle:home", "mantle:home")]
    public void A_path_is_brought_to_one_form(string from, string? to) => Assert.Equal(to, M.NormPath(from));

    [Theory]
    [InlineData(@"C:\a\b", @"C:\a")]
    [InlineData(@"C:\a", @"C:\")]
    [InlineData(@"C:\", null)]
    [InlineData(@"\\srv\share", null)]
    [InlineData("mantle:thispc", null)]
    public void The_folder_above(string of, string? is_) => Assert.Equal(is_, M.ParentOf(of));

    [Theory]
    [InlineData(@"C:\A\Work", "Work", @"C:\A\Work", "Work")]
    [InlineData(@"C:\A\Work", "Work", @"C:\a\work\2026\May", @"Work\2026\May")]
    [InlineData(@"C:\A\Work", "Work", @"C:\A\Workshop", @"C:\A\Workshop")]
    [InlineData(@"D:\", @"Data (D:)", @"D:\Old", @"Data (D:)\Old")]
    [InlineData(@"D:\", @"Data (D:)", @"D:\", @"Data (D:)")]
    [InlineData(@"C:\A", "A", null, "")]
    public void A_results_place_is_told_from_the_folder_searched(string root, string title, string? loc, string says) => Assert.Equal(says, M.PlaceIn(root, title, loc));

    [Fact]
    public void Joining_and_the_last_part()
    {
        Assert.Equal(@"C:\x", M.JoinPath(@"C:\", "x"));
        Assert.Equal(@"C:\a\x", M.JoinPath(@"C:\a", "x"));
        Assert.Equal("b.txt", M.BaseName(@"C:\a\b.txt"));
    }

    [Fact]
    public void The_path_bar_names_every_folder_on_the_way()
    {
        Assert.Equal(new Crumb[] { new("This PC", M.ThisPc), new("Local Disk (C:)", @"C:\"), new("Users", @"C:\Users"), new("kim", @"C:\Users\kim") },
            M.Crumbs(@"C:\Users\kim", new Dictionary<string, string> { [@"c:\"] = "Local Disk (C:)" }));
        Assert.Equal(new[] { M.Network, @"\\nas\team", @"\\nas\team\q1" }, M.Crumbs(@"\\nas\team\q1").Select(c => c.Path));
        Assert.Equal(new Crumb[] { new("Home", M.Home) }, M.Crumbs(M.Home));
    }

    [Theory]
    [InlineData("d:/Photos/", @"D:\Photos")]
    [InlineData("e:", @"E:\")]
    [InlineData("c:temp", @"C:\temp")]
    [InlineData(@"Budget\2026", @"C:\Users\kim\Documents\Budget\2026")]
    [InlineData("..", @"C:\Users\kim")]
    [InlineData("\"C:\\Program Files\"", @"C:\Program Files")]
    [InlineData(@"%USERPROFILE%\Music", @"C:\Users\kim\Music")]
    [InlineData("%appdata%", @"C:\Users\kim\AppData\Roaming")]
    [InlineData(@"%LOCALAPPDATA%\Temp", @"C:\Users\kim\AppData\Local\Temp")]
    [InlineData(@"%windir%\System32", @"C:\Windows\System32")]
    [InlineData(@"~\Desktop", @"C:\Users\kim\Desktop")]
    [InlineData("Downloads", @"C:\Users\kim\Downloads")]
    [InlineData("shell:downloads", @"C:\Users\kim\Downloads")]
    [InlineData("This PC", "mantle:thispc")]
    [InlineData("recycle bin", "mantle:recycle")]
    [InlineData(@"\\nas\team", @"\\nas\team")]
    [InlineData(@"%NOPE%\x", null)]
    [InlineData(@"\\nas", null)]
    [InlineData("  ", null)]
    public void A_typed_path_is_understood_or_refused_with_a_reason(string typed, string? path)
    {
        var r = M.ResolveTyped(typed, Ctx);
        Assert.Equal(path, r.Path);
        if (path == null) Assert.False(string.IsNullOrWhiteSpace(r.Reason));
    }

    [Fact]
    public void A_typed_path_uses_the_given_variables_and_needs_a_real_folder_to_be_relative_to()
    {
        Assert.Equal(@"D:\work\src", M.ResolveTyped(@"%PROJ%\src", Ctx with { Env = new Dictionary<string, string> { ["PROJ"] = @"D:\work" } }).Path);
        Assert.False(M.ResolveTyped("foo", new TypedContext("mantle:home")).Ok);
    }

    [Fact]
    public void Extensions_stems_and_shown_names()
    {
        Assert.Equal(new[] { ".png", "", ".gitignore", "" }, new[] { M.ExtOf("a.b.PNG"), M.ExtOf("Makefile"), M.ExtOf(".gitignore"), M.ExtOf("a.b", true) });
        Assert.Equal(new[] { 12, 4, 4 }, new[] { M.StemLength("report.final.docx"), M.StemLength(".env"), M.StemLength("v1.2", true) });
        Assert.Equal("a", M.DisplayName("a.txt", false, false));
        Assert.Equal(".env", M.DisplayName(".env", false, false));
        Assert.Null(M.ValidName("Notes 2.txt"));
        foreach (string bad in new[] { "a:b", "abc.", "con.txt", "   " }) Assert.False(string.IsNullOrEmpty(M.ValidName(bad)), bad);
        Assert.Equal("File folder", M.TypeOf(It("x", true), new Dictionary<string, string> { ["folder"] = "File folder" }));
        Assert.Equal("PNG File", M.TypeOf(It("x.png"), new Dictionary<string, string> { [".png"] = "PNG File" }));
        Assert.Equal("QQQ File", M.TypeOf(It("x.qqq")));
        Assert.Equal("File", M.TypeOf(It("README")));
        Assert.Equal(@"c:\a.png|5|6|96", M.ThumbKey(@"C:\A.png", 5, 6, 96));
    }

    [Fact]
    public void Names_sort_the_way_people_count()
    {
        Assert.Equal(new[] { "_x", "1 a", "A", "b", "file1.txt", "File2.txt", "file10.txt" },
            Names(M.SortItems(new[] { It("file10.txt"), It("File2.txt"), It("file1.txt"), It("b"), It("A"), It("_x"), It("1 a") })));
        Assert.Equal(new[] { "a0009", "a9", "a010" }, Names(M.SortItems(new[] { It("a010"), It("a9"), It("a0009") })));
        Assert.Equal(new[] { "v99", "v12345678901234567890" }, Names(M.SortItems(new[] { It("v12345678901234567890"), It("v99") })));
    }

    [Fact]
    public void Folders_stay_first_and_every_column_sorts()
    {
        var mix = new[] { It("a.txt"), It("b.txt"), It("zeta", true), It("beta", true) };
        Assert.Equal(new[] { "beta", "zeta", "a.txt", "b.txt" }, Names(M.SortItems(mix)));
        Assert.Equal(new[] { "zeta", "beta", "b.txt", "a.txt" }, Names(M.SortItems(mix, "name", true)));
        Assert.Equal(new[] { "a.txt", "b.txt", "zeta", "beta" }, Names(mix));      // the given rows are not reordered
        var sizes = new[] { It("a", s: 5), It("b", s: 1), It("c", s: 3) };
        Assert.Equal(new[] { "b", "c", "a" }, Names(M.SortItems(sizes, "size")));
        Assert.Equal(new[] { "a", "c", "b" }, Names(M.SortItems(sizes, "size", true)));
        Assert.Equal(new[] { "c", "a", "b" }, Names(M.SortItems(new[] { It("b", m: 1), It("a", m: 1), It("c") }, "date")));
        Assert.Equal(new[] { "b.png", "a.txt", "c.doc" }, Names(M.SortItems(new[] { It("a.txt"), It("b.png"), It("c.doc") }, "type", false,
            new Dictionary<string, string> { [".txt"] = "Text Document", [".png"] = "PNG File", [".doc"] = "Word" })));
        var a = It("a"); a.Loc = @"D:\z";
        var b = It("b"); b.Loc = @"C:\y";
        Assert.Equal(new[] { "b", "a" }, Names(M.SortItems(new[] { a, b }, "location")));
    }

    [Fact]
    public void Ten_thousand_rows_sort_in_under_a_quarter_second_per_column()
    {
        string[] ext = { "txt", "png", "docx", "zip" };
        foreach (string k in new[] { "name", "date", "type", "size" })
        {
            // The best of three: another program can hold this PC for a moment, and that says nothing about the sort.
            long best = long.MaxValue;
            for (int go = 0; go < 3; go++)
            {
                var big = Enumerable.Range(0, 10000).Select(i => It($"Item {i * 7919L % 10000} part {i % 13}.{ext[i % 4]}", i % 20 == 0, i * 104729L % 9999991, 1700000000000 + i * 7 % 1000 * 3600000L)).ToList();
                var t = Stopwatch.StartNew();
                M.SortItems(big, k);
                best = Math.Min(best, t.ElapsedMilliseconds);
            }
            Assert.True(best < 250, $"{k}: {best} ms");
        }
    }

    [Fact]
    public void Hidden_items_are_left_out_until_asked_for()
    {
        var x = new[] { It("a"), It("b", a: 2), It("c", a: 6) };
        Assert.Equal(new[] { "a" }, Names(M.Arrange(x, new ArrangeSpec()).Shown));
        Assert.Equal(3, M.Arrange(x, new ArrangeSpec(ShowHidden: true)).Shown.Count);
    }

    [Fact]
    public void Dates_fall_into_the_named_bands()
    {
        var bands = M.DateBands(At(2026, 9, 30, 15));      // a Wednesday
        string G(long t) => bands[M.DateGroup(t, bands)].Label;
        Assert.Equal("Today", G(At(2026, 9, 30, 1)));
        Assert.Equal("Yesterday", G(At(2026, 9, 29)));
        Assert.Equal("Earlier this week", G(At(2026, 9, 27)));
        Assert.Equal("Last week", G(At(2026, 9, 22)));
        Assert.Equal("Earlier this month", G(At(2026, 9, 5)));
        Assert.Equal("Last month", G(At(2026, 8, 5)));
        Assert.Equal("Earlier this year", G(At(2026, 2, 5)));
        Assert.Equal("A long time ago", G(At(2019, 2, 5)));
        Assert.Equal("In the future", G(At(2026, 10, 3)));
        Assert.Equal("A long time ago", G(0));
    }

    [Fact]
    public void Groups_by_date_size_letter_and_type()
    {
        var g = M.Arrange(new[] { It("b.txt", m: At(2026, 9, 30)), It("a.txt", m: At(2019, 1, 1)), It("c.txt", m: At(2026, 9, 29)) }, new ArrangeSpec(Group: "date", Now: At(2026, 9, 30, 15)));
        Assert.Equal(new FileGroup[] { new("Today", 0, 1), new("Yesterday", 1, 1), new("A long time ago", 2, 1) }, g.Groups);
        Assert.Equal(new[] { "b.txt", "c.txt", "a.txt" }, Names(g.Shown));
        Assert.Equal(new[] { "Empty", "Tiny (under 16 KB)", "Medium (1 to 128 MB)", "Gigantic (over 4 GB)" }, new[] { 0L, 100, 2000000, 5000000000 }.Select(s => M.SizeGroup(It("x", s: s)).Label));
        Assert.Equal("Folders", M.SizeGroup(It("x", true)).Label);
        var l = M.Arrange(new[] { It("beta"), It("9 lives"), It("alpha"), It("#tag"), It("Apple") }, new ArrangeSpec(Group: "letter"));
        Assert.Equal(new[] { "#", "0–9", "A", "B" }, l.Groups!.Select(x => x.Label));
        Assert.Equal(new[] { "#tag", "9 lives", "alpha", "Apple", "beta" }, Names(l.Shown));
        var t = M.Arrange(new[] { It("a.txt"), It("f", true), It("b.png") }, new ArrangeSpec(Group: "type", Types: new Dictionary<string, string> { [".txt"] = "Text Document", [".png"] = "PNG File", ["folder"] = "File folder" }));
        Assert.Equal(new[] { "File folder", "PNG File", "Text Document" }, t.Groups!.Select(x => x.Label));
        Assert.Null(M.Arrange(new[] { It("b"), It("a") }, new ArrangeSpec()).Groups);
        var r = It("r1"); r.Grp = "Recent"; r.GrpRank = 1;
        var p = It("p1", true); p.Grp = "Pinned";
        Assert.Equal(new[] { "Pinned", "Recent" }, M.Arrange(new[] { r, p }, new ArrangeSpec()).Groups!.Select(x => x.Label));
    }

    [Fact]
    public void Sizes_dates_and_counts_in_words()
    {
        const double mb = 1048576;
        Assert.Equal(new[] { "0 bytes", "1 byte", "1.5 KB", "1 KB", "12.3 MB", "345 MB", "1.3 GB", "1 MB", "" },
            new double?[] { 0, 1, 1536, 1024, 12.34 * mb, 345 * mb, 1.25 * 1024 * mb, 1000 * 1024, null }.Select(M.FmtSize));
        Assert.Equal("1,234,567", M.FmtCount(1234567));
        Assert.Equal("9/28/2026 2:05 PM", M.FmtDate(At(2026, 9, 28, 14, 5)));
        Assert.Equal("1/2/2026 12:07 AM", M.FmtDate(At(2026, 1, 2, 0, 7)));
        Assert.Equal("", M.FmtDate(0));
        Assert.Equal(new[] { "1 item", "3 items" }, new[] { M.Plural(1, "item"), M.Plural(3, "item") });
    }

    [Fact]
    public void Columns_are_read_back_clamped_and_known()
    {
        Assert.Equal(new[] { "name", "date", "type", "size" }, M.ParseCols(null, "folder").Select(c => c.Id));
        Assert.Equal(new FileCol[] { new("name", 333), new("date", 200), new("size", 96) }, M.ParseCols(new[] { "date:200", "name:333", "bogus", "size" }, "folder"));
        Assert.Equal(120, M.ParseCols(new[] { "name:5" }, "folder")[0].Width);
        Assert.Equal(1200, M.ParseCols(new[] { "name:99999" }, "folder")[0].Width);
        Assert.Equal(new[] { "name:250" }, M.EncodeCols(new FileCol[] { new("name", 250.4) }));
        Assert.Equal("Original location", M.ColLabel("location", "recycle"));
    }

    [Fact]
    public void Typing_finds_the_next_name_and_wraps()
    {
        var x = new[] { It("alpha"), It("beta"), It("bravo"), It("charlie") };
        Assert.Equal(new[] { 1, 2, 0, -1 }, new[] { M.FindTypeAhead(x, "b", 0), M.FindTypeAhead(x, "b", 2), M.FindTypeAhead(x, "a", 1), M.FindTypeAhead(x, "zz", 0) });
        Assert.Equal((3, 2, 1, 15L), M.Summarize(new[] { It("a", s: 10), It("b", true), It("c", s: 5) }));
    }

    [Fact]
    public void Filters_by_kind_date_and_size()
    {
        long now = At(2026, 9, 29, 15), day = 86400000;
        var x = new[] { It("Photos", true, 0, now - 2 * day, 16), It("a.jpg", s: 2000000, m: now - 60000), It("b.PNG", m: now - 3 * day), It("c.mp4", s: 2000000000, m: now - 400 * day),
            It("d.docx", s: 20000, m: now - 20 * day), It("e.xyz", s: 5, m: now - 100 * day), It("f.ts", s: 300, m: now), It("g", s: 1, m: now) };
        string[] F(string[]? kind = null, string? date = null, string? size = null) => Names(M.FilterItems(x, new FilesFilter(kind, date, size), now));
        Assert.Equal(new[] { "folder", "picture", "picture", "video", "document", "other", "code", "other" }, x.Select(M.KindOf));
        Assert.Equal(8, M.FilterItems(x, null, now).Count());
        Assert.Equal(new[] { "a.jpg", "b.PNG" }, F(new[] { "picture" }));
        Assert.Equal(new[] { "Photos", "e.xyz", "g" }, F(new[] { "folder", "other" }));
        Assert.Equal(new[] { "a.jpg", "f.ts", "g" }, F(date: "today"));
        Assert.Equal(new[] { "Photos", "a.jpg", "b.PNG", "f.ts", "g" }, F(date: "week"));
        Assert.Equal(new[] { "c.mp4" }, F(date: "older"));
        Assert.Equal(new[] { "b.PNG" }, F(size: "empty"));
        Assert.Equal(new[] { "c.mp4" }, F(size: "huge"));
        Assert.Equal(new[] { "e.xyz", "f.ts", "g" }, F(size: "tiny"));
        Assert.Equal(new[] { "d.docx" }, F(new[] { "picture", "document" }, "month", "small"));
        Assert.Equal("Pictures, Videos · Last 7 days · Large", M.FilterWords(new FilesFilter(new[] { "picture", "video" }, "week", "large")));
        Assert.Equal("", M.FilterWords(new FilesFilter(Array.Empty<string>())));
        Assert.Equal(new[] { "f.ts" }, Names(M.Arrange(x, new ArrangeSpec(Filter: new FilesFilter(new[] { "code" }), Now: now)).Shown));
    }

    [Fact]
    public void Cloud_status_of_a_file()
    {
        Assert.Equal("pinned", M.Sync(It("x", a: 0x80000 | 32))!.Value.Key);
        Assert.Equal("cloud", M.Sync(It("x", a: 0x400000 | 32))!.Value.Key);
        Assert.Null(M.Sync(It("x")));
        var c = It("c"); c.Cloud = true;
        Assert.Equal("On this device", M.Sync(c)!.Value.Label);
        Assert.Equal(new[] { "b", "c", "a" }, Names(M.SortItems(new[] { It("a", a: 0x400000), It("b", a: 0x80000), c }, "status")));
    }

    static readonly FileItem[] Many = { It("IMG_001.JPG"), It("IMG_002.JPG"), It("notes", true) };
    static readonly string[] Taken = { "IMG_001.JPG", "IMG_002.JPG", "notes", "Trip (2).JPG", "other.txt" };

    [Fact]
    public void Renaming_many_names_every_clash_first()
    {
        var n = M.PlanRename(Many, new RenameSpec("number", "Trip"), Taken);
        Assert.Equal(new[] { "Trip (1).JPG", "Trip (2).JPG", "Trip (3)" }, n.Rows.Select(r => r.To));
        Assert.Equal(new[] { null, "another item already has this name", null }, n.Rows.Select(r => r.Why));
        Assert.Equal((false, "1 name cannot be used"), (n.Ok, n.Why));
        n = M.PlanRename(Many, new RenameSpec("number", "Trip", 5, Ext: "lower"), Taken);
        Assert.Equal(new[] { "Trip (5).jpg", "Trip (6).jpg", "Trip (7)" }, n.Rows.Select(r => r.To));
        Assert.Equal((true, 3), (n.Ok, n.Changed));
        n = M.PlanRename(Many, new RenameSpec("replace", Find: "img_", Replace: "Holiday "), Taken);
        Assert.Equal(new[] { "Holiday 001.JPG", "Holiday 002.JPG", "notes" }, n.Rows.Select(r => r.To));
        Assert.Equal((true, 2), (n.Ok, n.Changed));
        n = M.PlanRename(Many, new RenameSpec("replace", Find: "img_", Replace: "x", MatchCase: true), Taken);
        Assert.Equal((false, "nothing would change"), (n.Ok, n.Why));
        n = M.PlanRename(Many, new RenameSpec("replace", Find: @"^IMG_0*(\d+)", Replace: "Shot $1", Regex: true), Taken);
        Assert.Equal(new[] { "Shot 1.JPG", "Shot 2.JPG", "notes" }, n.Rows.Select(r => r.To));
        n = M.PlanRename(Many, new RenameSpec("replace", Find: "0", Replace: ":"), Taken);
        Assert.Equal("a name cannot contain \\ / : * ? \" < > |", n.Rows[0].Why);
        n = M.PlanRename(Many, new RenameSpec("replace", Find: @"00\d", Replace: "x", Regex: true), Taken);
        Assert.Equal(new[] { null, "two items would get this name", null }, n.Rows.Select(r => r.Why));
        n = M.PlanRename(new[] { It("a.txt"), It("b.txt") }, new RenameSpec("replace", Find: "a", Replace: "b"), new[] { "a.txt", "b.txt" });
        Assert.Equal("another selected item has this name now", n.Rows[0].Why);
    }

    [Theory]
    [InlineData("(", "a \"(\" is never closed")]
    [InlineData("a)", "a \")\" has no \"(\" before it")]
    [InlineData("[abc", "a \"[\" is never closed")]
    [InlineData("*x", "nothing before it to repeat")]
    [InlineData("a{3,1}", "first number is bigger")]
    [InlineData("x\\", "ends with a lone \\")]
    [InlineData("[z-a]", "runs backwards")]
    [InlineData("(?<1x>a)", "not a valid name")]
    public void A_bad_pattern_is_explained_in_plain_words(string pattern, string words)
    {
        var p = M.PlanRename(Many, new RenameSpec("replace", Find: pattern, Regex: true), Taken);
        Assert.False(p.Ok);
        Assert.StartsWith("that pattern is not valid: ", p.Why);
        Assert.Contains(words, p.Why);
        Assert.StartsWith("Invalid regular expression: ", p.Detail);
        Assert.DoesNotContain("/" + pattern + "/", p.Detail);
    }

    const string NoAnswer = "Mantle did not answer. Try again; if it keeps happening, restart Mantle.", InUse = "It is open in another app. Close it there, then try again.",
        Denied = "Windows did not allow this. It may need administrator rights, or the item is protected.";

    [Theory]
    [InlineData("Access is denied. (0x80070005)", Denied)]
    [InlineData("EACCES: permission denied", Denied)]
    [InlineData("The process cannot access the file because it is being used by another process. (0x80070020)", InUse)]
    [InlineData("hr -2147024864", InUse)]
    [InlineData("", NoAnswer)]
    [InlineData("the sidecar is not running", NoAnswer)]
    [InlineData(NoAnswer, NoAnswer)]
    [InlineData("The media is sealed by policy X (0x80071234)", "The media is sealed by policy X (Windows reported an unexpected error).")]
    [InlineData("they are already in this folder", "They are already in this folder.")]
    public void A_failure_reads_as_one_plain_sentence(string raw, string words) => Assert.Equal(words, M.PlainReason(raw));

    [Theory]
    [InlineData("ENOENT: no such file or directory, open 'x'", "not there any more")]
    [InlineData("The device is not ready. (0x80070015)", "drive is not ready")]
    [InlineData("The cloud file provider is not running. (0x8007016A)", "Start OneDrive")]
    [InlineData("There is not enough space on the disk. (0x80070070)", "not enough free space")]
    [InlineData("The network path was not found. (0x80070035)", "network location cannot be reached")]
    [InlineData("(0x80004005)", ".")]
    [InlineData("x (0x80070002)", ".")]
    [InlineData("EBUSY: resource busy", ".")]
    [InlineData("Windows error 0x80070570", ".")]
    [InlineData("job fo12 failed (0x80004005)", ".")]
    [InlineData("dry run: nothing", ".")]
    [InlineData("COMException (0x8024402C)", ".")]
    public void No_failure_shows_a_code_or_jargon(string raw, string part)
    {
        string p = M.PlainReason(raw);
        Assert.Contains(part, p);
        Assert.True(p.Length > 9, p);
        Assert.DoesNotMatch(@"(?i)0x[0-9a-f]{4,}|Windows error|sidecar|dry ?run|undefined|\bnull\b|NaN", p);
        Assert.DoesNotMatch(@"\bE[A-Z]{3,}\b", p);
    }

    [Fact]
    public void Fifty_failed_items_are_named_and_the_rest_are_counted()
    {
        List<(string, string)> Bad(int n) => Enumerable.Range(1, n).Select(i => ($"f{i}.txt", "It is in use.")).ToList();
        Assert.Equal("f1.txt: It is in use.\nf2.txt: It is in use.\nf3.txt: It is in use.\nf4.txt: It is in use.", M.FailWords(Bad(4)));
        string all = M.FailWords(Bad(50)), over = M.FailWords(Bad(1250), "2 links were left out");
        Assert.Equal(50, all.Split('\n').Length); Assert.EndsWith("f50.txt: It is in use.", all);
        Assert.StartsWith("2 links were left out\nf1.txt: ", over); Assert.EndsWith("f50.txt: It is in use.\nand 1,200 more", over);
    }

    [Fact]
    public void Failed_items_are_named_with_their_reason()
    {
        Assert.Equal(new[] { ("x.txt", InUse), ("z", Denied) },
            M.FailLines(new OpResult[] { new(@"C:\a\x.txt", null, false, "in use"), new(@"C:\a\y", null, true), new(@"C:\a\z", null, false, null, -2147024891) }));
        Assert.Equal(InUse, M.FailLines(new OpResult[] { new(@"C:\a\x.txt", null, false, null, -2147024864) })[0].Why);
    }

    [Fact]
    public void Time_left_and_the_age_of_a_saved_view()
    {
        Assert.Equal(new[] { "", "About 3 minutes left", "About 20 seconds left", "" }, new[] { M.TimeLeft(10, 100, 500), M.TimeLeft(25, 100, 60000), M.TimeLeft(50, 100, 20000), M.TimeLeft(100, 100, 60000) });
        const long t = 1800000000000;
        Assert.Equal("Saved view from a few seconds ago · refreshing…", M.CacheNote(t - 3000, t));
        Assert.Equal("Saved view from 30 seconds ago · refreshing…", M.CacheNote(t - 34000, t));
        Assert.Equal("Saved view from 1 minute ago · refreshing…", M.CacheNote(t - 61000, t));
        Assert.Equal("Saved view from 2 hours ago · refreshing…", M.CacheNote(t - 7200000, t));
        Assert.Equal("Saved view from 3 days ago · refreshing…", M.CacheNote(t - 3 * 86400000L, t));
        Assert.Equal("Saved view · refreshing…", M.CacheNote(0, t));
        Assert.Equal("Saved view · refreshing…", M.CacheNote(t + 5000, t));
    }

    [Fact]
    public void The_conflict_answer_becomes_operations()
    {
        var i = Enumerable.Range(1, 4).Select(n => $@"C:\a\{n}.txt").ToArray();
        var c = i.Take(3).ToArray();
        static string W(List<(string Conflict, List<string> Items)> g) => string.Join("; ", g.Select(x => x.Conflict + ":" + string.Join(",", x.Items.Select(p => p[5]))));
        Dictionary<string, string> Each(string a, string b, string d) => new() { [i[0]] = a, [i[1]] = b, [i[2]] = d };
        Assert.Equal("replace:1,2,3,4", W(M.ConflictGroups(i, c, "replace")));
        Assert.Equal("keepboth:4,3; replace:1", W(M.ConflictGroups(i, c, null, Each("replace", "skip", "keepboth"))));
        Assert.Equal("skip:4", W(M.ConflictGroups(i, c, null, Each("skip", "skip", "skip"))));
        Assert.Equal("", W(M.ConflictGroups(i[..1], c[..1], null, Each("skip", "skip", "skip"))));
        Assert.Equal("", W(M.ConflictGroups(i, c, null)));
        Assert.Equal("", W(M.ConflictGroups(c, c, "skip")));
        Assert.Equal("skip:4", W(M.ConflictGroups(i, c, "skip")));
    }
}
