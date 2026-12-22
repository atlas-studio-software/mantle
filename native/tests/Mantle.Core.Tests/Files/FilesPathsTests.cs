using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Mantle.Core.Features.Files;
using Xunit;
using static Mantle.Core.Features.Files.FilesPaths;

namespace Mantle.Core.Tests.Files;

// The pure path rules, ported from lib/features/files.test.js and files-open.test.js.
public sealed class FilesPathsTests
{
    [Theory]
    [InlineData(@"C:\Work", @"C:\Work")]
    [InlineData(@"c:/Work/", @"C:\Work")]
    [InlineData(@"C:", @"C:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\Work\..\Other\.\x", @"C:\Other\x")]
    [InlineData(@"C:\..\..\x", @"C:\x")]
    [InlineData(@"\\srv\share\a\", @"\\srv\share\a")]
    [InlineData("mantle:home", "mantle:home")]
    [InlineData("", null)]
    [InlineData("Work", null)]
    [InlineData(@"..\Work", null)]
    [InlineData(@"\\srv", null)]
    [InlineData("mantle:nothing", null)]
    [InlineData("C:\\a\0b", null)]
    [InlineData(@"\\?\C:\Work\a", @"C:\Work\a")]
    [InlineData(@"\\?\UNC\srv\share\a", @"\\srv\share\a")]
    [InlineData(@"\\.\C:\Work", null)]
    [InlineData(@"\\?\GLOBALROOT\Device\x", null)]
    [InlineData(@"C:\Work\a.txt:stream", null)]
    [InlineData(@"C:\Work\*.txt", null)]
    [InlineData(@"C:\Work\a?.txt", null)]
    public void A_path_is_absolute_and_clean_or_refused(string given, string? want) => Assert.Equal(want, Norm(given));

    [Fact]
    public void A_path_longer_than_Windows_can_hold_is_refused() => Assert.Null(Norm(@"C:\" + new string('a', PathMax)));

    [Fact]
    public void A_name_that_ends_in_a_dot_or_space_is_kept_as_it_is_and_known_to_slip()
    {
        // Win32 would quietly take "note." for "note", another file: the path keeps its dot, and the operations refuse it.
        Assert.Equal(@"C:\Work\note.", Norm(@"C:\Work\note."));
        Assert.True(Slips(@"C:\Work\note."));
        Assert.True(Slips(@"C:\Work\note "));
        Assert.True(Slips(@"C:\Work \note"));
        Assert.False(Slips(@"C:\Work\note.txt"));
        Assert.False(Slips(@"C:\Work\"));
    }

    [Fact]
    public void Inside_means_the_folder_itself_or_below_and_not_a_longer_name()
    {
        Assert.True(IsInside(@"C:\Work", @"C:\Work"));
        Assert.True(IsInside(@"C:\Work", @"c:\work\a\b"));
        Assert.False(IsInside(@"C:\Work", @"C:\Workshop"));
        Assert.False(IsInside(@"C:\Work", @"C:\Work\..\Other"));
        Assert.True(IsInside(@"C:\", @"C:\Work"));
    }

    [Fact]
    public void Parents_stop_at_the_drive_or_share()
    {
        Assert.Equal(@"C:\Work", Parent(@"C:\Work\a"));
        Assert.Equal(@"C:\", Parent(@"C:\Work"));
        Assert.True(IsRoot(@"C:\"));
        Assert.True(IsRoot(@"\\srv\share"));
        Assert.Equal(@"\\srv\share", Parent(@"\\srv\share\a"));
    }

    [Fact]
    public void The_start_folder_is_the_saved_one_the_nearest_that_exists_or_Home_with_a_note()
    {
        var disk = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase) { [@"C:\"] = Kind.Dir, [@"C:\Work"] = Kind.Dir, [@"C:\Work\a.txt"] = Kind.File };
        Kind K(string p) => disk.GetValueOrDefault(p, Kind.Gone);
        Assert.Equal(new Start(@"C:\Work"), StartFolder(@"C:\Work", K));
        Assert.Equal(new Start(@"C:\Work", "a.txt"), StartFolder(@"C:\Work\a.txt", K));
        Assert.Equal(new Start(@"C:\Work", null, "Your last folder is gone, so Mantle Files opened the folder it was in."), StartFolder(@"C:\Work\x\y", K));
        Assert.Equal(new Start(Home, null, "Your last folder is gone, so Mantle Files opened Home."), StartFolder(@"Q:\x", K));
        Assert.Equal(new Start(Home, null, "Your last folder could not be read back, so Mantle Files opened Home."), StartFolder("not a path", K));
        Assert.Equal(Home, StartFolder(null, K).Path);
    }

    [Fact]
    public void Only_a_folder_is_saved_as_the_last_folder()
    {
        Kind K(string p) => p switch { @"C:\Work" => Kind.Dir, @"C:\Work\a.txt" => Kind.File, _ => Kind.Gone };
        Assert.Equal(@"C:\Work", FolderToSave(@"C:\Work", K));
        Assert.Equal(@"C:\Work", FolderToSave(@"C:\Work\a.txt", K));
        Assert.Null(FolderToSave(@"C:\Work\gone", K));
        Assert.Equal(Home, FolderToSave(Home, K));
    }

    [Fact]
    public void Only_a_local_drive_is_asked_about_while_a_window_opens()
    {
        var drives = new[] { (@"D:\", "Fixed"), (@"Z:\", "Network") };
        Assert.False(StatMayBlock(@"C:\x", null, "C:"));
        Assert.True(StatMayBlock(@"D:\x", null, "C:"));
        Assert.False(StatMayBlock(@"D:\x", drives, "C:"));
        Assert.True(StatMayBlock(@"Z:\x", drives, "C:"));
        Assert.True(StatMayBlock(@"\\srv\share", drives, "C:"));
    }

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData(".gitignore", true)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData("CON", false)]
    [InlineData("com1.txt", false)]
    [InlineData("a.", false)]
    [InlineData("a ", false)]
    [InlineData("", false)]
    [InlineData("..", false)]
    public void A_name_Windows_cannot_hold_is_refused_with_words(string name, bool ok) => Assert.Equal(ok, BadName(name) == null);

    [Fact]
    public void A_test_run_writes_only_inside_its_sandbox_also_through_links()
    {
        var box = new Sandbox(@"C:\Temp\sandbox");
        string? Guard(params string[] p) => GuardWrite(true, box, p, x => x.StartsWith(@"C:\Temp\sandbox\out", StringComparison.OrdinalIgnoreCase) ? @"C:\Real" : x);
        Assert.Null(Guard(@"C:\Temp\sandbox\a", @"C:\Temp\sandbox\b\c"));
        Assert.NotNull(Guard(@"C:\Temp\sandbox\a", @"C:\Temp\other"));
        Assert.NotNull(Guard(@"C:\Temp\sandbox\..\other"));
        Assert.NotNull(Guard(@"C:\Temp\sandboxes\a"));
        Assert.NotNull(Guard(@"C:\Temp\sandbox\out\a"));
        Assert.NotNull(GuardWrite(true, new Sandbox(null), new[] { @"C:\Temp\sandbox\a" }, null));
        Assert.Null(GuardWrite(false, new Sandbox(null), new[] { @"C:\Anything" }, null));
    }

    [Fact]
    public void The_sandbox_is_a_folder_named_sandbox_below_temp_or_nothing()
    {
        Assert.Equal(@"C:\Temp\x\sandbox", SandboxRoot(@"C:\Temp\x\sandbox", @"C:\Temp", _ => true).Root);
        Assert.Null(SandboxRoot(null, @"C:\Temp", _ => true).Root);
        Assert.Null(SandboxRoot(@"C:\Temp", @"C:\Temp", _ => true).Root);
        Assert.Null(SandboxRoot(@"C:\Users\sandbox", @"C:\Temp", _ => true).Root);
        Assert.Null(SandboxRoot(@"C:\Temp\x", @"C:\Temp", _ => true).Root);
        Assert.Null(SandboxRoot(@"C:\Temp\sandbox", @"C:\Temp", _ => false).Root);
    }

    [Fact]
    public void A_failed_disk_call_is_told_in_words_without_its_path()
    {
        Assert.Equal(FilesWords.Denied, FilesWords.Of(new UnauthorizedAccessException(@"C:\Secret")));
        Assert.Equal(FilesWords.Busy, FilesWords.Of(new IOException(@"C:\Secret", unchecked((int)0x80070020))));
        Assert.Equal(FilesWords.Full, FilesWords.Of(new IOException("x", unchecked((int)0x80070070))));
        Assert.Equal(FilesWords.Gone, FilesWords.Of(new FileNotFoundException("x")));
        Assert.Equal(FilesWords.Gone, FilesWords.Of(new Win32Exception(2)));
        Assert.Equal(FilesWords.TooLong, FilesWords.Of(new PathTooLongException()));
        Assert.Equal(FilesWords.Unknown, FilesWords.Of(new InvalidOperationException(@"C:\Secret")));
    }
}
