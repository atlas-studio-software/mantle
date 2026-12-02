using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// The ping test's Save / Rename click (pt-commit) reads the name box itself before it commits, as the Enter key does
/// (TopBarSurface.PingTest.cs PingKey). The panel's copy of the name is filled by TextBox.TextChanged, which WinUI raises
/// after the new text is rendered, so a press handled before it sent an empty name ("a name needs 1 to 60 characters";
/// the UI test TopBarPingTestTests.cs:93 "the saved name never reached ping-tests.json"). Read as source (no WinUI here).
/// </summary>
public class PingNameCommitPinTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string Pt => File.ReadAllText(Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "..", "src", "Mantle.App", "Surfaces", "TopBar", "TopBarSurface.PingTest.cs")));

    [Fact]
    public void The_commit_click_reads_the_name_box_before_it_acts()
    {
        string code = Regex.Replace(Pt, @"//[^\r\n]*", "");
        string click = Regex.Match(code, @"b\.Click \+= \(_, _\) => \{[^\r\n]*\};").Value;
        Assert.False(string.IsNullOrEmpty(click), "no Click handler in PtButton (TopBarSurface.PingTest.cs)");
        int read = click.IndexOf("_pt!.Typed(_ptBox.Text, _ptBox.SelectionStart, _ptBox.SelectionStart + _ptBox.SelectionLength)", StringComparison.Ordinal);
        int act = click.IndexOf("_pt!.Act(act)", StringComparison.Ordinal);
        Assert.True(read >= 0, "the Save / Rename click commits without reading the name box: " + click);
        Assert.True(act > read, "the Save / Rename click acts before it reads the name box: " + click);
        Assert.Contains("act == \"pt-commit\"", click);
    }
}
