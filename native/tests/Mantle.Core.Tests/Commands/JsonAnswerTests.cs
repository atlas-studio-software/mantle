using System.Text.Json;
using Mantle.Core.Commands;
using Xunit;

namespace Mantle.Core.Tests.Commands;

/// A yes with nothing in it is an ordinary answer: reading one must never throw.
public class JsonAnswerTests
{
    static JsonElement El(string json)
    {
        using var d = JsonDocument.Parse(json);
        return d.RootElement.Clone();
    }

    [Fact]
    public void A_yes_with_nothing_in_it_can_be_kept_and_asked()
    {
        var empty = CommandResult.Success().Result;
        Assert.Equal(JsonValueKind.Undefined, empty.ValueKind);
        Assert.Equal(JsonValueKind.Undefined, empty.Copied().ValueKind);
        Assert.False(empty.Has("x", out var x));
        Assert.Equal(JsonValueKind.Undefined, x.ValueKind);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("\"x\"")]
    [InlineData("{\"y\":1}")]
    public void An_answer_without_the_member_says_so(string json) => Assert.False(El(json).Has("x", out _));

    [Fact]
    public void A_full_answer_outlives_the_text_it_was_read_from()
    {
        JsonElement kept;
        using (var d = JsonDocument.Parse("{\"x\":10}")) kept = d.RootElement.Copied();
        Assert.True(kept.Has("x", out var x));
        Assert.Equal(10, x.GetInt32());
    }
}
