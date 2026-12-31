using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

public class FactReaderTests
{
    const string Secret = @"C:\made up\someone";

    sealed class Rig
    {
        public readonly ManualTime Time = new();
        public readonly List<string> Log = new();
        public readonly FactReader Reader;
        public Rig() => Reader = new(l => { lock (Log) Log.Add(l); }, Time);
    }

    [Fact]
    public async Task WhatCanBeReadIsHandedOn()
    {
        var r = new Rig();
        int here = Environment.CurrentManagedThreadId;
        Assert.Equal(here, r.Reader.Here<int?>("a", () => Environment.CurrentManagedThreadId));
        Assert.Equal(7, await r.Reader.HereAsync<int?>("b", async () => { await Task.Yield(); return 7; }));
        Assert.Equal(8, await r.Reader.Aside<int?>("c", () => 8));
        Assert.Equal(9.5, await r.Reader.Aside<double?>("d", () => Task.FromResult<double?>(9.5)));
        Assert.True(await r.Reader.Aside<bool?>("e", () => Thread.CurrentThread.IsThreadPoolThread));
        Assert.Empty(r.Log);
    }

    [Fact]
    public async Task AFaultIsNotKnownAndOneLinePerFactWithoutItsOwnText()
    {
        var r = new Rig();
        for (int i = 0; i < 3; i++)
        {
            Assert.Null(r.Reader.Here<bool?>("the camera", () => throw new IOException(Secret)));
            Assert.Null(await r.Reader.HereAsync<bool?>("full screen", () => throw new IOException(Secret)));
            Assert.Null(await r.Reader.Aside<int?>("the battery", new Func<int?>(() => throw new IOException(Secret))));
            Assert.Null(await r.Reader.Aside<double?>("a controller", async () => { await Task.Yield(); throw new IOException(Secret); }));
        }
        Assert.Equal(4, r.Log.Count);
        foreach (var what in new[] { "the camera", "full screen", "the battery", "a controller" }) Assert.Single(r.Log, l => l.Contains(what, StringComparison.Ordinal));
        Assert.All(r.Log, l => { Assert.Contains(nameof(IOException), l); Assert.DoesNotContain("someone", l); });
    }

    [Fact]
    public async Task AReadThatHangsIsLeftAfterItsTimeAndNotAskedTwiceMeanwhile()
    {
        var r = new Rig();
        using var go = new ManualResetEventSlim();
        using var began = new ManualResetEventSlim();
        int asked = 0;
        Func<bool?> slow = () => { Interlocked.Increment(ref asked); began.Set(); go.Wait(TimeSpan.FromSeconds(60)); return true; };
        var first = r.Reader.Aside("a metered connection", slow);
        Assert.True(began.Wait(TimeSpan.FromSeconds(30)));
        r.Time.Advance(FactReader.Limit - TimeSpan.FromMilliseconds(1));
        Assert.False(first.IsCompleted);
        r.Time.AdvanceMs(1);
        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Single(r.Log);

        Assert.Null(await r.Reader.Aside("a metered connection", slow));   // it still hangs: not asked again
        Assert.Equal(1, asked);
        Assert.Equal(4, await r.Reader.Aside<int?>("something else", () => 4));   // and holds up no other fact

        go.Set();
        for (int i = 0; i < 300 && await r.Reader.Aside("a metered connection", slow) != true; i++) await Task.Delay(20);
        Assert.Equal(2, asked);   // the hung one ended, so it was asked again
        Assert.Single(r.Log);
    }
}
