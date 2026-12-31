using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

public class DetachedStartTests
{
    [Fact]
    public async Task AProgramRunsWithTheFolderItWasGiven()
    {
        using var d = new TestDir("detached");
        string folder = Directory.CreateDirectory(d.File("a folder")).FullName, said = Path.Combine(folder, "said.txt");
        var log = new List<string>();
        // a cmd without a window, which writes down its current folder and ends
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.Null(DetachedStart.Start(cmd, "/d /c \"cd > half.txt & ren half.txt said.txt\"", folder, log.Add));
        for (int i = 0; i < 300 && !File.Exists(said); i++) await Task.Delay(100);
        Assert.Equal(folder, File.ReadAllText(said).Trim(), ignoreCase: true);
        Assert.DoesNotContain(log, l => l.Contains(folder, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AProgramThatDoesNotExistIsSaidInWordsWithoutItsPath()
    {
        using var d = new TestDir("detached-none");
        var log = new List<string>();
        string? why = DetachedStart.Start(d.File("nobody.exe"), "/S", d.Path, log.Add);
        Assert.False(string.IsNullOrWhiteSpace(why));
        Assert.DoesNotContain("nobody", why, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("error 2", Assert.Single(log));
        Assert.DoesNotContain("nobody", log[0], StringComparison.OrdinalIgnoreCase);
    }
}
