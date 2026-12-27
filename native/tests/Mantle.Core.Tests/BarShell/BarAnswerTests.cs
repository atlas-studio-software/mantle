using System.Text.Json;
using Mantle.Core.Commands;
using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

public class BarAnswerTests
{
    static CommandResult Said(string json) { using var d = JsonDocument.Parse(json); return CommandResult.Success(d.RootElement.Clone()); }

    [Theory]
    [InlineData("{\"ok\":true}", null)]
    [InlineData("{\"shown\":true}", null)]
    [InlineData("true", null)]
    [InlineData("{\"ok\":false,\"reason\":\"the key was refused\"}", "the key was refused")]
    [InlineData("{\"ok\":false,\"reason\":\" \"}", "Mantle did not say why")]
    [InlineData("{\"ok\":false}", "Mantle did not say why")]
    public void An_answer_of_ok_false_is_a_refusal_with_its_reason(string json, string? want) => Assert.Equal(want, BarAnswer.Failure(Said(json)));

    [Fact]
    public void A_command_that_fails_or_answers_nothing_is_told_apart()
    {
        Assert.Equal("it threw", BarAnswer.Failure(CommandResult.Fail("it threw")));
        Assert.Equal("no words", BarAnswer.Failure(new CommandResult(false, default, ""), "no words"));
        Assert.Null(BarAnswer.Failure(new CommandResult(true, default, null)));
    }

    [Fact]
    public void A_wake_says_how_long_the_pc_slept_or_that_it_is_not_known()
    {
        Assert.Equal("the PC woke up; the bar is put back in 1.5 s", BarWake.Say(null));
        Assert.Equal("the PC woke up (Windows sent its sleep notice only now, so how long it slept is not known); the bar is put back in 1.5 s", BarWake.Say(14999));
        Assert.Equal("the PC woke up after 42 min asleep; the bar is put back in 1.5 s", BarWake.Say(42 * 60000 + 100));
        Assert.Equal(1500, BarWake.PutBackMs);
    }
}
