using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// Made-up states and answers only: nothing of this PC is read.
public class MomentFactsTests
{
    static JsonElement? El(string? json) => json is null ? null : JsonDocument.Parse(json).RootElement;

    [Theory]
    [InlineData("{\"kind\":\"timer\",\"paused\":false,\"endAt\":91000}", 90.0)]
    [InlineData("{\"kind\":\"timer\",\"endAt\":500}", 0.0)]
    [InlineData("{\"kind\":\"timer\",\"paused\":true,\"endAt\":91000}", double.PositiveInfinity)]
    [InlineData("{\"kind\":\"stopwatch\"}", double.PositiveInfinity)]
    [InlineData("{\"kind\":\"none\"}", double.PositiveInfinity)]
    [InlineData("{\"kind\":\"timer\"}", null)]
    [InlineData("{\"kind\":\"timer\",\"endAt\":\"soon\"}", null)]
    [InlineData("{}", null)]
    [InlineData("[]", null)]
    [InlineData(null, null)]
    public void ATimer(string? state, double? seconds) => Assert.Equal(seconds, MomentFacts.TimerSeconds(El(state), 1000));

    [Theory]
    [InlineData("{\"phase\":\"checking\"}", true)]
    [InlineData("{\"phase\":\"starting\"}", true)]
    [InlineData("{\"phase\":\"recording\"}", true)]
    [InlineData("{\"phase\":\"stopping\"}", true)]
    [InlineData("{\"phase\":\"idle\"}", false)]
    [InlineData("{\"phase\":1}", null)]
    [InlineData("{}", null)]
    [InlineData(null, null)]
    public void AScreenRecording(string? view, bool? on) => Assert.Equal(on, MomentFacts.ScreenRecording(El(view)));

    [Theory]
    [InlineData("{\"sessions\":[{\"playing\":false},{\"playing\":true}]}", true)]
    [InlineData("{\"sessions\":[{\"playing\":false},{\"playing\":\"yes\"},{},7]}", false)]
    [InlineData("{\"sessions\":[]}", false)]
    [InlineData("{\"sessions\":null}", null)]
    [InlineData("{}", null)]
    [InlineData(null, null)]
    public void Sound(string? media, bool? on) => Assert.Equal(on, MomentFacts.Sound(media is null ? null : JsonNode.Parse(media) as JsonObject));

    [Theory]
    [InlineData("{\"quns\":2}", true)]
    [InlineData("{\"quns\":3}", true)]
    [InlineData("{\"quns\":4}", true)]
    [InlineData("{\"quns\":1}", false)]
    [InlineData("{\"quns\":5}", false)]
    [InlineData("{\"quns\":6}", false)]
    [InlineData("{\"quns\":\"2\"}", null)]
    [InlineData("{}", null)]
    [InlineData("null", null)]
    public void SomethingFullScreen(string answer, bool? on) => Assert.Equal(on, MomentFacts.FullScreen(PlatformReply.Success(El(answer)!.Value)));

    [Fact]
    public void ARefusedFullScreenQuestionIsNotKnown() => Assert.Null(MomentFacts.FullScreen(PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer")));

    [Theory]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(null, false, null, true)]
    [InlineData(null, true, true, null)]
    [InlineData(false, true, null, null)]
    [InlineData(null, null, null, null)]
    public void Away(bool? locked, bool? inFront, bool? screenOn, bool? away) => Assert.Equal(away, MomentFacts.Away(locked, inFront, screenOn));

    [Theory]
    [InlineData(0, 0, 55, true, 55)]
    [InlineData(1, 8, 100, false, 100)]
    [InlineData(0, 0, 255, true, null)]
    [InlineData(1, 128, 255, false, null)]
    [InlineData(255, 255, 255, null, null)]
    public void ABattery(int line, int flag, int percent, bool? on, int? left)
        => Assert.Equal((on, left), MomentFacts.Battery((byte)line, (byte)flag, (byte)percent));
}
