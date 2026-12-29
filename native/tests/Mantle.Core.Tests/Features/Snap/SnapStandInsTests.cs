using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Snap;
using Mantle.Core.Tests.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Snap;

/// The windows a UI test of snapping has Mantle start: only a visible test run may, and only the test's own two programs.
/// No program is started here: every ask is refused before that.
public class SnapStandInsTests
{
    const string Exe = SnapStandIns.Folder + @"\run\Mantle.UiFixture.exe";

    static string? Refused(TestDir d, string? exe, bool testRun = true) => SnapStandIns.Refused(testRun, exe, d.Path, out _);

    [Fact]
    public void A_live_run_starts_nothing_even_the_tests_own_program()
    {
        using var d = new TestDir("snapkit");
        string exe = d.Write(Exe, "x");
        Assert.Equal("only a visible test run starts a stand-in window", SnapStandIns.Refused(false, exe, d.Path, out string full));
        Assert.Equal("", full);
        Assert.Null(SnapStandIns.Refused(true, exe, d.Path, out full));
        Assert.Equal(Path.GetFullPath(exe), full);
    }

    [Fact]
    public async Task An_ask_in_a_live_run_is_answered_with_the_reason_and_no_process()
    {
        var log = new ListLog();
        var ask = new JsonObject { ["exe"] = Path.Combine(Path.GetTempPath(), Exe), ["title"] = "Quarterly plan", ["x"] = 1, ["y"] = 2 };
        var got = await SnapStandIns.StartAsync(false, ask, log.Line);
        Assert.Equal(new SnapStandIn(0, 0, "only a visible test run starts a stand-in window"), got);
        Assert.Equal("snap: no stand-in window: only a visible test run starts a stand-in window", log.All);   // no path, no title
    }

    [Fact]
    public void Only_a_program_inside_the_tests_own_folder_may_start()
    {
        using var d = new TestDir("snapkit");
        const string Folder = "a stand-in starts only from the test's own folder";
        d.Write(Exe, "x");
        Assert.Equal(Folder, Refused(d, d.Write("Mantle.UiFixture.exe", "x")));
        Assert.Equal(Folder, Refused(d, d.Write(SnapStandIns.Folder + @"-2\Mantle.UiFixture.exe", "x")));          // same first letters
        Assert.Equal(Folder, Refused(d, d.File(SnapStandIns.Folder + @"\..\Mantle.UiFixture.exe")));               // out again with ..
        Assert.Equal(Folder, Refused(d, Path.Combine(Environment.SystemDirectory, "notepad.exe")));
        Assert.Null(Refused(d, d.File(Exe).ToUpperInvariant()));                                                  // Windows does not tell case apart
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mantle.UiFixture.exe")]
    [InlineData(@"C:Mantle.UiFixture.exe")]
    [InlineData(@"\\server\share\mantle-snap-fixture\Mantle.UiFixture.exe")]
    [InlineData(@"\\?\C:\mantle-snap-fixture\Mantle.UiFixture.exe")]
    [InlineData(@"C:\mantle-snap-fixture\notes.txt:Mantle.UiFixture.exe")]
    public void A_name_that_is_not_a_full_path_on_this_PC_is_refused(string? exe)
    {
        using var d = new TestDir("snapkit");
        Assert.Equal("a stand-in is named by its full path on this PC", Refused(d, exe));
    }

    [Fact]
    public void Another_program_a_missing_one_and_one_behind_a_link_are_refused()
    {
        using var d = new TestDir("snapkit");
        Assert.Equal("that program is not one of the test's stand-ins", Refused(d, d.Write(SnapStandIns.Folder + @"\other.exe", "x")));
        Assert.Equal("the stand-in is not there", Refused(d, d.File(Exe)));

        d.Write(@"elsewhere\Mantle.UiFixtureB.exe", "x");
        string link = d.File(SnapStandIns.Folder + @"\link");
        WallKit.Junction(link, d.File("elsewhere"));
        try { Assert.Equal("a stand-in is not started through a link", Refused(d, Path.Combine(link, "Mantle.UiFixtureB.exe"))); }
        finally { Directory.Delete(link); }
    }

    [Theory]
    [InlineData("HWND 1234", 1234)]
    [InlineData("HWND -5", 0)]
    [InlineData("HWND x", 0)]
    [InlineData("KEY 65", 0)]
    [InlineData(null, 0)]
    public void Only_the_line_with_the_window_is_read(string? line, long hwnd) => Assert.Equal(hwnd, SnapStandIns.HwndOf(line));
}
