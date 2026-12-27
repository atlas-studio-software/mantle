using System.Linq;
using Mantle.Core.Features.Files.Model;
using Xunit;

namespace Mantle.Core.Tests.Files.Model;

/// <summary>The words of the Preview and Properties panes (FILES-253..259).</summary>
public class FilesPaneTests
{
    static string Say(System.Collections.Generic.IEnumerable<PaneRow> rows) => string.Join("|", rows.Select(r => $"{r.Label}={r.Value}"));

    [Fact]
    public void Attributes_are_named_in_order() => Assert.Equal("Read-only, Hidden, Link or junction, Offline", FilesPane.AttrWords(1 | 2 | 16 | 0x400 | 0x1000));

    [Fact]
    public void A_file_with_no_attributes_says_none_quietly()
    {
        var rows = FilesPane.One("Text Document", @"C:\made\up", false, 2048, 0, 0, 0, 128, null);
        Assert.Equal(@"Type=Text Document|Location=C:\made\up|Size=" + FilesModel.FmtSize(2048) + " (2,048 bytes)|Attributes=None", Say(rows));
        Assert.True(rows[^1].Quiet);
    }

    [Fact]
    public void A_small_file_says_its_bytes_once() => Assert.Equal("9 bytes", FilesPane.SizeWords(9));

    [Fact]
    public void A_folder_counts_and_says_what_it_could_not_read()
    {
        Assert.Contains("Size=Counting\u2026|Contains=Counting\u2026", Say(FilesPane.One("File folder", null, true, 0, 0, 0, 0, 16, null)));
        Assert.EndsWith(" so far", FilesPane.FolderSize(5000, false));
        Assert.DoesNotContain("so far", FilesPane.FolderSize(5000, true));
        Assert.Equal("1 file, 2 folders", FilesPane.Contains(1, 2, 0, null));
        Assert.Equal("1,200 files, 1 folder \u00B7 3 folders could not be read", FilesPane.Contains(1200, 1, 3, null));
        Assert.StartsWith("1 file, 0 folders \u00B7 stopped. ", FilesPane.Contains(1, 0, 0, "the disk was removed"));
    }

    [Fact]
    public void Several_items_add_up_their_files_only()
    {
        var (kind, rows) = FilesPane.Several(new[] { new FileItem { N = "a", D = true }, new FileItem { N = "b.txt", S = 10 }, new FileItem { N = "c.txt", S = 20 } });
        Assert.Equal("Files and folders", kind);
        Assert.Equal($"Files=2|Folders=1|Size={FilesModel.FmtSize(30)} (files only; folders are not counted)", Say(rows));
        Assert.Equal("Folders", FilesPane.Several(new[] { new FileItem { N = "a", D = true } }).Kind);
    }

    [Fact]
    public void A_drive_says_its_room_or_its_problem()
    {
        Assert.Equal($"Path=Q:\\|File system=NTFS|Used={FilesPane.SizeWords(3000)}|Free={FilesPane.SizeWords(2000)}|Capacity={FilesModel.FmtSize(5000)}",
            Say(FilesPane.Drive(@"Q:\", "NTFS", 2000, 5000, true, null)));
        Assert.StartsWith(@"Path=Q:\|Problem=", Say(FilesPane.Drive(@"Q:\", null, null, null, false, null)));
    }
}
