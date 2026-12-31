using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// A pretend controller and clock: the PC's own controller is never read here.
public class ControllerUseTests
{
    static readonly PadReading Still = default, Pressed = new(0x1000, 0, 0, 0, 0, 0, 0);

    sealed class Clock : TimeProvider
    {
        long _ms;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ms;
        public void Go(double seconds) => _ms += (long)(seconds * 1000);
    }

    sealed class Rig
    {
        public readonly Clock Time = new();
        public Func<int, IReadOnlyList<PadReading>?> Pads = _ => new[] { Still };
        public int Count;
        public readonly ControllerUse Use;
        public Rig() => Use = new(() => Pads(Count++), Time, t => { Time.Go(t.TotalSeconds); return Task.CompletedTask; });
        public Task<double?> Look() { Count = 0; return Use.SinceAsync(); }
    }

    [Fact]
    public async Task NoneConnectedIsNeverUsedAndIsAskedOnce()
    {
        var r = new Rig { Pads = _ => Array.Empty<PadReading>() };
        Assert.Equal(double.PositiveInfinity, await r.Look());
        Assert.Equal(1, r.Count);
    }

    [Fact]
    public async Task TheFirstLookThatFindsOneCountsAsUseAndThenTheTimeRuns()
    {
        var r = new Rig();
        Assert.Equal(0, await r.Look());
        r.Time.Go(60);
        Assert.Equal(60.9, (await r.Look())!.Value, 3);   // ten reads, nine waits of 100 ms
        Assert.Equal(ControllerUse.Reads, r.Count);
        r.Time.Go(300);
        Assert.True(await r.Look() > 300);
    }

    [Fact]
    public async Task APressInAnyReadOfAnyControllerStartsAgain()
    {
        var r = new Rig();
        await r.Look();
        r.Time.Go(400);
        r.Pads = n => new[] { Still, n == ControllerUse.Reads - 1 ? Pressed : Still };
        Assert.Equal(0, await r.Look());
        r.Pads = _ => new[] { Still, Still };
        r.Time.Go(30);
        Assert.Equal(30.9, (await r.Look())!.Value, 3);
    }

    [Fact]
    public async Task OneThatWasAwayCountsAsNewWhenItIsBack()
    {
        var r = new Rig();
        await r.Look();
        r.Time.Go(400);
        r.Pads = _ => Array.Empty<PadReading>();
        Assert.Equal(double.PositiveInfinity, await r.Look());
        r.Pads = _ => new[] { Still };
        Assert.Equal(0, await r.Look());
    }

    [Fact]
    public async Task WhatCannotBeReadIsNotKnownAndForgetsNothing()
    {
        var r = new Rig();
        await r.Look();
        r.Pads = _ => null;
        Assert.Null(await r.Look());
        r.Pads = _ => new[] { Still };
        r.Time.Go(100);
        Assert.Equal(100.9, (await r.Look())!.Value, 3);
    }

    [Fact]
    public void RestingSticksAndTriggersAreNoUse()
    {
        Assert.False(new PadReading(0, 30, 30, 7849, 0, 0, -8689).Used);
        Assert.True(new PadReading(0, 31, 0, 0, 0, 0, 0).Used);
        Assert.True(new PadReading(0, 0, 31, 0, 0, 0, 0).Used);
        Assert.True(new PadReading(0, 0, 0, 7850, 0, 0, 0).Used);
        Assert.True(new PadReading(0, 0, 0, 0, 0, 0, -8690).Used);
        Assert.True(new PadReading(0, 0, 0, short.MinValue, short.MinValue, 0, 0).Used);
    }
}
