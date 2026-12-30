using System;
using System.IO;
using System.Linq;
using Mantle.Core.Features.Files;
using Xunit;
using static Mantle.Core.Tests.Files.FilesRig;

namespace Mantle.Core.Tests.Files;

/// <summary>DATA-024: the picture cache of the last folder is kept small, and only its own pictures are ever deleted.</summary>
[Collection("files feature")]      // the feature has one current copy per process
public class FilesThumbPruneTests
{
    [Fact]
    public void Only_the_newest_pictures_are_kept_and_nothing_is_touched_below_the_limit()
    {
        using var dir = new TestDir("files-prune");
        Play(async k =>
        {
            var d = Directory.CreateDirectory(Path.Combine(dir.Path, "files-thumbs")).FullName;
            var day = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            // the names run against the ages, so a prune by name would keep the wrong ones
            for (int i = 0; i < 9; i++) { var f = Path.Combine(d, $"{9 - i}.png"); File.WriteAllText(f, "x"); File.SetLastWriteTimeUtc(f, day.AddHours(i)); }
            File.WriteAllText(Path.Combine(d, "notes.txt"), "not a picture of ours");
            File.SetLastWriteTimeUtc(Path.Combine(d, "notes.txt"), day.AddYears(-1));
            string[] Left() => Directory.GetFiles(d).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();

            await k.F.PruneThumbsAsync(at: 10, keep: 4);
            Assert.Equal(10, Left().Length);

            // the oldest one is open in another program: it stays, the others still go
            using (new FileStream(Path.Combine(d, "9.png"), FileMode.Open, FileAccess.Read, FileShare.None))
                await k.F.PruneThumbsAsync(at: 9, keep: 4);
            Assert.Equal(new[] { "1.png", "2.png", "3.png", "4.png", "9.png", "notes.txt" }, Left());

            await k.F.PruneThumbsAsync(at: 5, keep: 4);
            Assert.Equal(new[] { "1.png", "2.png", "3.png", "4.png", "notes.txt" }, Left());
        }, data: dir.Path);
    }
}
