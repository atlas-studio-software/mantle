using Mantle.Core.Features.Player;
using Xunit;

namespace Mantle.Core.Tests;

public class SilentRunTests
{
    [Fact]
    public void A_song_nobody_hears_keeps_time_pauses_seeks_and_ends()
    {
        long now = 5000;
        var r = new SilentRun(() => now, 100);
        now += 1000; Assert.Equal(0, r.At);                         // opened, paused
        r.Play(); now += 2000; Assert.Equal(2, r.At, 3);
        r.Play(); Assert.Equal(2, r.At, 3);                         // asked twice: no jump back
        r.Pause(); now += 9000; Assert.Equal(2, r.At, 3); Assert.False(r.Playing);
        r.Seek(50); Assert.Equal(50, r.At, 3);
        r.Play(); r.Speed(2); now += 3000; Assert.Equal(56, r.At, 3);
        r.Speed(0.5); now += 2000; Assert.Equal(57, r.At, 3);       // the speed counts from where it changed
        r.Seek(99); Assert.False(r.AtEnd); now += 60_000; Assert.True(r.AtEnd); Assert.Equal(100, r.At);
        r.Pause(); r.Seek(0); r.Play(); now += 2000; Assert.Equal(1, r.At, 3);
    }

    [Theory]
    [InlineData(double.NaN)] [InlineData(-1)] [InlineData(double.PositiveInfinity)]
    public void A_length_nobody_knows_is_no_length(double length)
    {
        var r = new SilentRun(() => 0, length);
        Assert.Equal(0, r.Length);
        r.Seek(double.NaN); r.Speed(0); Assert.Equal(0, r.At);
    }
}
