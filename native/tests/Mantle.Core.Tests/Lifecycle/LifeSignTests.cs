using System;
using System.Collections.Generic;
using System.Threading;
using Mantle.Core.Lifecycle;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// A pretend clock and pretend words: no taskbar, bar or link of this PC is asked.
public class LifeSignTests
{
    sealed class Rig
    {
        public readonly ManualTime Time = new();
        public readonly List<string> Log = new();
        public bool Ending;
        public readonly LifeSign Life;
        public Rig(bool takesOver = true)
        {
            SynchronizationContext.SetSynchronizationContext(null);   // so that a wait goes on inside Advance
            Life = new(Time, takesOver, () => Ending, Log.Add);
        }
        public bool Up => Life.Up.IsCompletedSuccessfully;
        public void Go(double seconds) => Time.Advance(TimeSpan.FromSeconds(seconds));
        public Rig All() { Life.BarDrawn(); Life.LinkReady(); Life.Taskbar(true); return this; }
    }

    [Fact]
    public void UpTenSecondsAfterTheLastOfThem()
    {
        var r = new Rig();
        r.Life.BarDrawn(); r.Go(5);
        r.Life.LinkReady(); r.Go(5);
        r.Life.Taskbar(true);
        r.Go(9.9);
        Assert.False(r.Up);
        r.Go(0.1);
        Assert.True(r.Up);
        r.Go(120);
        Assert.Empty(r.Log);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void WithoutTheBarOrTheLinkItIsNeverUp(bool bar, bool link)
    {
        var r = new Rig();
        if (bar) r.Life.BarDrawn();
        if (link) r.Life.LinkReady();
        r.Life.Taskbar(true);
        r.Go(3600);
        Assert.False(r.Up);
        Assert.Empty(r.Log);
    }

    [Fact]
    public void ATaskbarThatNeverGoesHoldsItBackForAMinuteAtMost()
    {
        var r = new Rig();
        r.Life.BarDrawn();
        r.Go(200);   // counted from the bar and the link together
        r.Life.LinkReady();
        r.Life.Taskbar(false);
        r.Go(59.9);
        Assert.False(r.Up);
        r.Go(0.1);
        Assert.True(r.Up);
        Assert.Contains("60 s", Assert.Single(r.Log));
        r.Life.Taskbar(true); r.Go(120);
        Assert.Single(r.Log);
    }

    [Fact]
    public void ATaskbarThatKeepsComingBackHoldsItBackForAMinuteAtMost()
    {
        var r = new Rig().All();
        for (int i = 0; i < 11; i++) { r.Go(5); r.Life.Taskbar(i % 2 == 1); }
        Assert.False(r.Up);
        r.Go(5);
        Assert.True(r.Up);
        Assert.Single(r.Log);
    }

    [Fact]
    public void ATaskbarThatComesBackBeginsTheTenSecondsAgain()
    {
        var r = new Rig().All();
        r.Go(6);
        r.Life.Taskbar(false);
        r.Go(6);
        Assert.False(r.Up);
        r.Life.Taskbar(true);
        r.Go(9.9);
        Assert.False(r.Up);
        r.Go(0.1);
        Assert.True(r.Up);
        Assert.Empty(r.Log);
    }

    [Fact]
    public void ATaskbarBackForAMomentWithinTheTenSecondsIsNotForgotten()
    {
        var r = new Rig().All();
        r.Go(6);
        r.Life.Taskbar(false); r.Life.Taskbar(true);
        r.Go(4);
        Assert.False(r.Up);
        r.Go(10);
        Assert.True(r.Up);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMantleOnItsWayOutIsNotUp(bool taskbar)
    {
        var r = new Rig();
        r.Life.BarDrawn(); r.Life.LinkReady(); r.Life.Taskbar(taskbar);
        r.Go(5);
        r.Ending = true;
        r.Go(3600);
        Assert.False(r.Up);
        Assert.Empty(r.Log);
    }

    [Fact]
    public void ATestRunLeavesTheTaskbarAloneAndDoesNotWaitForIt()
    {
        var r = new Rig(takesOver: false);
        r.Life.BarDrawn(); r.Life.LinkReady(); r.Life.Taskbar(false);
        r.Go(10);
        Assert.True(r.Up);
        r.Go(120);
        Assert.Empty(r.Log);
    }
}
