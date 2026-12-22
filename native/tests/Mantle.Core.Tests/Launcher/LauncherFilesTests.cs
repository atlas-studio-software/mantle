using Mantle.Core.Features.Launcher;
using Xunit;

namespace Mantle.Core.Tests.Launcher;

public class LauncherFilesTests
{
    [Theory]
    [InlineData("a", false)]
    [InlineData(" a ", false)]
    [InlineData("ab", true)]
    [InlineData("2*17", false)]
    [InlineData("report 2", true)]
    public void Files_are_asked_for_from_two_letters_and_never_for_a_sum(string typed, bool wants) => Assert.Equal(wants, LauncherFiles.Wants(typed));

    [Theory]
    [InlineData("Quarterly report.docx", "rep", true)]
    [InlineData("Quarterly report.docx", "quarterly r", true)]
    [InlineData("Quarterly report.docx", "rep qu", true)]
    [InlineData("Quarterly report.docx", "port", false)]
    [InlineData("Quarterly report.docx", "--", false)]
    [InlineData(null, "x", false)]
    public void The_last_answers_rows_stay_while_every_typed_word_still_starts_one_of_theirs(string? name, string q, bool stays) =>
        Assert.Equal(stays, LauncherFiles.StillMatches(name, q));

    [Fact]
    public void A_sum_is_a_calculator_row_and_a_sum_with_no_answer_says_why()
    {
        var ok = LauncherFiles.CalcRow("2*17", out bool bad)!;
        Assert.False(bad);
        Assert.Equal(("calc", "= 34", "2*17"), (ok.Item.Kind, ok.Item.Name, ok.Item.Subtitle));
        var no = LauncherFiles.CalcRow("1/0", out bad)!;
        Assert.True(bad);
        Assert.EndsWith(" · no answer", no.Item.Subtitle);
        Assert.False(no.Item.Name.StartsWith("= "));
        Assert.Null(LauncherFiles.CalcRow("zephyr", out bad));
        Assert.False(bad);
        Assert.EndsWith("(angles in radians)", LauncherFiles.CalcRow("sin(0)", out _)!.Item.Subtitle);
    }
}
