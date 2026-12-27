using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperFilesTests
{
    [Theory]
    [InlineData("../out.html")]
    [InlineData("a/../../out.html")]
    [InlineData("..\\out.html")]
    [InlineData("/out.html")]
    [InlineData("C:/out.html")]
    [InlineData("page.html:hidden")]
    [InlineData("CON")]
    [InlineData("a/nul.txt")]
    [InlineData("a/com1.js")]
    [InlineData("a./x.js")]
    [InlineData("x.js ")]
    [InlineData("a?.js")]
    public void A_zip_with_a_name_that_could_leave_its_folder_unpacks_nothing(string name)
    {
        using var k = new WallKit();
        string zip = k.Zip("in.zip", ("index.html", "ok"), (name, "bad"));
        string to = k.Dir.File(@"library\x");
        string? why = k.Files.Unzip(zip, to);
        Assert.Equal("a file in it has a name that does not stay inside the wallpaper's own folder", why);
        Assert.False(Directory.Exists(to));
        Assert.Equal(new[] { zip }, WallKit.Tree(k.Dir.Path));
    }

    [Theory]
    [InlineData(unchecked((int)0xA1FF0000))]   // a unix link
    [InlineData(0x400)]                        // a Windows reparse point
    public void A_zip_with_a_link_unpacks_nothing(int attributes)
    {
        using var k = new WallKit();
        string zip = k.ZipWith("in.zip", z => {
            using (var s = z.CreateEntry("index.html").Open()) s.WriteByte(1);
            var e = z.CreateEntry("data");
            e.ExternalAttributes = attributes;
            using var t = e.Open();
            t.Write(Encoding.UTF8.GetBytes(@"C:\somewhere"));
        });
        Assert.Equal("it holds a link to another place on the disk", k.Files.Unzip(zip, k.Dir.File("out")));
        Assert.False(Directory.Exists(k.Dir.File("out")));
    }

    [Fact]
    public void A_zip_over_a_limit_is_refused_and_one_at_the_limit_is_not()
    {
        using var k = new WallKit();
        string zip = k.Zip("in.zip", ("a.txt", "12345"), ("b.txt", "12345"));
        Assert.Equal("it holds 2 files, and 1 is the most Mantle unpacks", k.Files.Unzip(zip, k.Dir.File("o1"), new ZipLimits(1)));
        Assert.Contains("which is the most Mantle unpacks", k.Files.Unzip(zip, k.Dir.File("o2"), new ZipLimits(2, 9)));
        Assert.Null(k.Files.Unzip(zip, k.Dir.File("o3"), new ZipLimits(2, 10)));
        Assert.False(Directory.Exists(k.Dir.File("o1")));
        Assert.False(Directory.Exists(k.Dir.File("o2")));
        Assert.Equal("12345", File.ReadAllText(k.Dir.File(@"o3\b.txt")));
        Assert.Equal(new ZipLimits(20_000, 4L << 30), new ZipLimits());
    }

    [Fact]
    public void A_zip_that_lies_about_its_size_never_unpacks_more_than_the_limit()
    {
        using var k = new WallKit();
        string zip = k.ZipWith("in.zip", z => { using var s = z.CreateEntry("big.bin").Open(); s.Write(new byte[300_000]); });
        byte[] b = File.ReadAllBytes(zip);
        byte[] real = BitConverter.GetBytes(300_000), small = BitConverter.GetBytes(10);
        int changed = 0;
        for (int i = 0; i + 4 <= b.Length; i++) if (b.AsSpan(i, 4).SequenceEqual(real)) { small.CopyTo(b, i); changed++; }
        Assert.True(changed > 0);
        File.WriteAllBytes(zip, b);
        k.Files.Unzip(zip, k.Dir.File("out"), new ZipLimits(10, 1000));
        Assert.True(WallKit.Tree(k.Dir.File("out")).Sum(f => new FileInfo(f).Length) <= 1000);
    }

    [Fact]
    public void A_zip_with_the_same_file_twice_a_damaged_one_and_a_taken_folder_are_refused()
    {
        using var k = new WallKit();
        Assert.Equal("it holds the same file twice", k.Files.Unzip(k.Zip("twice.zip", ("a.txt", "1"), ("A.TXT", "2")), k.Dir.File("o1")));
        Assert.Equal("it is not a .zip file, or it is damaged", k.Files.Unzip(k.Dir.Write("bad.zip", "not a zip"), k.Dir.File("o2")));
        k.Put(@"o3\mine.txt");
        Assert.NotNull(k.Files.Unzip(k.Zip("good.zip", ("a.txt", "1")), k.Dir.File("o3")));
        Assert.Equal(new[] { k.Dir.File(@"o3\mine.txt") }, WallKit.Tree(k.Dir.File("o3")));
    }

    [Fact]
    public void A_stopped_unzip_and_a_stopped_copy_leave_nothing()
    {
        using var k = new WallKit();
        string zip = k.Zip("in.zip", ("a.txt", "1"), ("b.txt", "2"), ("c.txt", "3"));
        int asked = 0;
        Assert.Equal("it was stopped", k.Files.Unzip(zip, k.Dir.File("out"), null, () => ++asked > 1));
        Assert.False(Directory.Exists(k.Dir.File("out")));
        k.Put(@"src\a.bin"); k.Put(@"src\b.bin");
        Assert.NotNull(k.Files.CopyFolder(k.Dir.File("src"), k.Dir.File("copy"), out _, () => true));
        Assert.DoesNotContain(WallKit.Tree(k.Dir.File("copy")), File.Exists);
    }

    [Fact]
    public void A_closed_gate_writes_nothing_at_all()
    {
        using var k = new WallKit(WriteGate.Never("a test says no"));
        string file = k.Put(@"src\a.jpg"), zip = k.Zip("in.zip", ("a.txt", "1"));
        string[] before = WallKit.Tree(k.Dir.Path);
        Assert.NotNull(k.Files.CopyFile(file, k.Dir.File(@"library\x\a.jpg")));
        Assert.NotNull(k.Files.CopyFolder(k.Dir.File("src"), k.Dir.File(@"library\x"), out _));
        Assert.NotNull(k.Files.Unzip(zip, k.Dir.File(@"library\y")));
        Assert.NotNull(k.Files.MoveFolder(k.Dir.File("src"), k.Dir.File("moved")));
        Assert.NotNull(k.Files.RemoveFolder(k.Dir.File("src")));
        k.Lib.Load();
        Assert.NotNull(k.Lib.Save());
        Assert.Contains("this change was not saved", k.Lib.SaveError);
        var r = Assert.Single(new WallpaperAdder(k.Lib).Add(new[] { file }));
        Assert.False(r.Ok);
        Assert.Contains("a test says no", r.Reason);
        Assert.Equal(before, WallKit.Tree(k.Dir.Path));
    }

    [Fact]
    public void Links_are_counted_and_never_followed()
    {
        using var k = new WallKit();
        k.Put(@"src\page.html"); k.Put(@"elsewhere\private.txt");
        WallKit.Junction(k.Dir.File(@"src\link"), k.Dir.File("elsewhere"));
        Assert.Null(k.Files.CopyFolder(k.Dir.File("src"), k.Dir.File("copy"), out int links));
        Assert.Equal(1, links);
        Assert.Equal(new[] { k.Dir.File(@"copy\page.html") }, WallKit.Tree(k.Dir.File("copy")));
        // Deleting a folder with a link in it deletes the link, not what it points to.
        Assert.Null(k.Files.RemoveFolder(k.Dir.File("src")));
        Assert.True(File.Exists(k.Dir.File(@"elsewhere\private.txt")));
    }

    [Fact]
    public void A_folder_Windows_holds_is_tried_again_and_then_given_up_with_its_code()
    {
        using var k = new WallKit();
        int slept = 0;
        var files = new WallpaperFiles(k.Safe, _ => slept++);
        string held = k.Put(@"src\a.bin");
        using (File.Open(held, FileMode.Open, FileAccess.Read, FileShare.None)) {
            Assert.Equal("EPERM", files.MoveFolder(k.Dir.File("src"), k.Dir.File("moved"), 3, 1));
            Assert.Equal(2, slept);
            Assert.True(File.Exists(held));
        }
        Assert.Null(files.MoveFolder(k.Dir.File("src"), k.Dir.File("moved"), 3, 1));
        Assert.True(File.Exists(k.Dir.File(@"moved\a.bin")));
    }

    /// The one place that may write is WallpaperFiles, which asks the write gate; the rest goes through it or SafeFile.
    [Fact]
    public void No_other_file_in_the_folder_writes_to_the_disk()
    {
        string src = Path.Combine(WallKit.RepoRoot(), "native", "src", "Mantle.Core", "Features", "Wallpapers");
        var write = new System.Text.RegularExpressions.Regex(@"(?<!Safe\.)(?<!Files\.)\b(File\.(Write|Append|Create|Copy|Move|Delete|Replace|SetA|Open|OpenWrite)|Directory\.(Create|Delete|Move)|StreamWriter|FileMode\.(Create|Append|Truncate|OpenOrCreate)|FileAccess\.(ReadWrite|Write)|\.Extract|\.MoveTo\(|\.CopyTo\(|Registry|SystemParametersInfo|Process\.Start)");
        var files = Directory.GetFiles(src, "*.cs");
        Assert.True(files.Length >= 10);
        foreach (var f in files.Where(f => Path.GetFileName(f) != "WallpaperFiles.cs"))
            Assert.DoesNotContain(File.ReadLines(f), l => write.IsMatch(l) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal));
        Assert.Contains("Refusal(", File.ReadAllText(Path.Combine(src, "WallpaperFiles.cs")));
    }
}
