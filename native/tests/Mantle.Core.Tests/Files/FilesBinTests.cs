using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Mantle.Core.Features.Files;
using Mantle.Sidecar.Tests.Files;
using Xunit;
using static Mantle.Core.Features.Files.FilesBin;

namespace Mantle.Core.Tests.Files;

/// <summary>What may go to the Recycle Bin, on real files in a folder the test made; the Bins are made up. What the real Bin
/// does with what is allowed here is FilesBinEngineTests.</summary>
public class FilesBinTests
{
    const long MB = 1 << 20;
    static Verdict Ask(Func<string, Bin> bin, params string[] items) => Check(items, bin, default);
    static Func<string, Bin> Room(long mb) => _ => new Bin(Why.Fits, "V", mb * MB);

    [Fact]
    public void A_file_and_a_folder_fit_or_are_too_big()
    {
        using var b = new FilesBox();
        string f = b.Big(b.P("a.bin"), 4, 1), dir = b.Dir(b.P("d"));
        b.Big(b.P("d\\x\\1.bin"), 2, 1); b.Big(b.P("d\\y\\2.bin"), 2, 2);
        foreach (string p in new[] { f, dir })
        {
            Assert.Equal(new Verdict(Why.Fits), Ask(Room(6), p));
            Assert.Equal(new Verdict(Why.TooBig, p), Ask(Room(5), p));       // the spare MB is not used up
            Assert.Equal(new Verdict(Why.TooBig, p), Ask(Room(0), p));
        }
    }

    [Fact]
    public void Many_small_files_count_for_what_they_take_on_the_drive()
    {
        using var b = new FilesBox();
        for (int i = 0; i < 300; i++) b.File_(b.P("d\\" + i + ".txt"), "x");       // 300 bytes, and well over 1 MB of the drive
        Assert.Equal(Why.TooBig, Ask(Room(2), b.P("d")).Why);
        Assert.True(Ask(Room(4), b.P("d")).Fits);
    }

    [Fact]
    public void Several_that_fit_alone_and_not_together_are_refused_as_a_whole_and_each_drive_counts_for_itself()
    {
        using var b = new FilesBox();
        string one = b.Big(b.P("one\\a.bin"), 3, 1), two = b.Big(b.P("two\\b.bin"), 3, 2);
        Assert.Equal(new Verdict(Why.TooBigTogether, two), Ask(Room(6), one, two));
        Assert.True(Ask(Room(8), one, two).Fits);
        Assert.True(Ask(folder => new Bin(Why.Fits, folder, 6 * MB), one, two).Fits);
    }

    [Theory]
    [InlineData(Why.NoBin), InlineData(Why.Off), InlineData(Why.Unknown)]
    public void One_item_without_a_Bin_refuses_the_whole_selection(Why why)
    {
        using var b = new FilesBox();
        string ok = b.File_(b.P("ok\\a.txt"), "a"), bad = b.File_(b.P("bad\\b.txt"), "b");
        Assert.Equal(new Verdict(why, bad), Ask(folder => folder == b.P("bad") ? new Bin(why) : new Bin(Why.Fits, "V", 100 * MB), ok, bad));
        Assert.True(b.There(ok) && b.There(bad));
    }

    [Fact]
    public void A_path_that_is_too_long_deep_inside_a_folder_is_found()
    {
        using var b = new FilesBox();
        string deep = b.P("d");
        while (deep.Length < LongestPath - 60) deep += "\\" + new string('n', 20);
        b.File_(deep + "\\" + new string('a', LongestPath - deep.Length - 1), "a");
        Assert.True(Ask(Room(9), b.P("d")).Fits);
        b.File_(deep + "\\" + new string('b', LongestPath - deep.Length), "b");
        Assert.Equal(new Verdict(Why.TooLong, b.P("d")), Ask(Room(9), b.P("d")));
        string itself = deep + "\\" + new string('b', LongestPath - deep.Length);
        Assert.Equal(new Verdict(Why.TooLong, itself), Ask(_ => new Bin(Why.Unknown), itself));      // said before the drive is asked for
    }

    [Fact]
    public void Only_the_link_goes_so_what_it_points_at_does_not_count()
    {
        using var b = new FilesBox();
        b.Big(b.P("real\\big.bin"), 8, 1); b.File_(b.P("d\\a.txt"), "a"); b.Junction(b.P("d\\link"), b.P("real"));
        Assert.True(Ask(Room(3), b.P("d")).Fits);
        Assert.True(Ask(Room(3), b.P("d\\link")).Fits);
        Assert.False(Ask(Room(3), b.P("real")).Fits);
    }

    [Fact]
    public void What_is_only_online_is_refused()
    {
        using var b = new FilesBox();
        string f = b.File_(b.P("d\\a.txt"), "a");
        File.SetAttributes(f, FileAttributes.Offline);
        Assert.Equal(Why.Online, Ask(Room(9), b.P("d")).Why);
        File.SetAttributes(f, FileAttributes.Normal);
        Assert.True(Ask(Room(9), b.P("d")).Fits);
    }

    [Fact]
    public void What_cannot_be_looked_at_is_a_no_and_what_is_gone_is_left_to_the_engine()
    {
        using var b = new FilesBox();
        string f = b.File_(b.P("a.txt"), "a");
        Assert.True(Ask(_ => throw new InvalidOperationException("never asked"), b.P("gone.txt")).Fits);
        Assert.Equal(new Verdict(Why.Unknown, f), Ask(_ => throw new UnauthorizedAccessException(), f));
        Assert.Equal(new Verdict(Why.Unknown, f), Check(new[] { f }, Room(9), new CancellationToken(true)));
    }

    [Fact]
    public void A_Bin_nobody_changed_is_a_tenth_and_then_a_twentieth_of_the_drive()
    {
        Assert.Equal(5 * MB, Usual(57 * MB));
        Assert.Equal(4096 * MB, Usual(40L * 1024 * MB));
        Assert.Equal((4096 + 3072) * MB, Usual(100L * 1024 * MB));
    }

    [Fact]
    public void Every_no_says_that_nothing_was_deleted_and_names_the_item()
    {
        foreach (Why w in Enum.GetValues<Why>().Where(w => w != Why.Fits))
        {
            string s = Words(new(w, @"C:\Work\a.txt"))!;
            Assert.StartsWith("nothing was deleted: ", s); Assert.Contains("permanently", s);
            if (w != Why.TooBigTogether) Assert.Contains("\"a.txt\"", s);
        }
        Assert.Null(Words(new(Why.Fits)));
        Assert.Contains("one of the items", Words(new(Why.Unknown)));
    }
}
