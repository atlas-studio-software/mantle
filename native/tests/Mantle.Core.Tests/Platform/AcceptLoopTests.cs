using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

/// <summary>The accept loop of Mantle's two loopback listeners, with a made-up listener: which failures it goes on from, how, and what ends it.
/// The real listeners are in AutoPauseSocketTests and GcalAuthTests.</summary>
public class AcceptLoopTests
{
    static readonly TimeSpan Long = TimeSpan.FromSeconds(15);
    static SocketException Fault(SocketError e) => new((int)e);

    /// Clients that connect and are gone again with a reset, <paramref name="n"/> of them at once: some are dropped before they were accepted.
    internal static Task Burst(int port, int n = 64) => Task.WhenAll(Enumerable.Range(0, n).Select(_ => Task.Run(() =>
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { LingerState = new LingerOption(true, 0) };
        try { s.Connect(IPAddress.Loopback, port); } catch (SocketException) { /* the queue was full */ }
    })));

    [Fact]
    public async Task A_dropped_connection_is_skipped_at_once_and_the_next_one_is_taken()
    {
        using var stop = new CancellationTokenSource();
        var next = new Queue<object>(new object[] { Fault(SocketError.ConnectionReset), Fault(SocketError.ConnectionAborted), Fault(SocketError.ConnectionReset), 1, 2, Fault(SocketError.ConnectionReset), 3 });
        var got = new List<int>(); var said = new List<string>();
        await AcceptLoop.Run(_ => next.Dequeue() is Exception e ? ValueTask.FromException<int>(e) : ValueTask.FromResult(3 - next.Count(o => o is int)),
            c => { got.Add(c); if (c == 3) stop.Cancel(); }, said.Add, stop.Token).WaitAsync(Long);
        Assert.Equal(new[] { 1, 2, 3 }, got);
        Assert.Equal(new[] { "ConnectionReset", "ConnectionReset" }, said);                 // once for each run of failures
    }

    [Theory]
    [InlineData(SocketError.TooManyOpenSockets)]
    [InlineData(SocketError.ConnectionReset)]                                               // even one that is said to be a connection's own
    public async Task A_failure_that_comes_every_time_is_tried_again_said_once_and_does_not_spin(SocketError code)
    {
        using var stop = new CancellationTokenSource();
        int tries = 0; var said = new List<string>();
        var loop = AcceptLoop.Run<int>(_ => { Interlocked.Increment(ref tries); return ValueTask.FromException<int>(Fault(code)); }, _ => { }, said.Add, stop.Token);
        await Task.Delay(AcceptLoop.WaitMs * 5);
        Assert.False(loop.IsCompleted, "it stopped accepting");
        Assert.InRange(Volatile.Read(ref tries), 2, 1000);                                  // a spinning loop makes hundreds of thousands
        stop.Cancel();
        await loop.WaitAsync(Long);
        Assert.Equal(new[] { code.ToString() }, said);
    }

    [Fact]
    public async Task A_listener_that_works_again_after_a_wait_is_used_again()
    {
        using var stop = new CancellationTokenSource();
        int tries = 0, got = 0; var said = new List<string>();
        await AcceptLoop.Run(_ => ++tries < 3 ? ValueTask.FromException<int>(Fault(SocketError.NoBufferSpaceAvailable)) : ValueTask.FromResult(7),
            c => { got = c; stop.Cancel(); }, said.Add, stop.Token).WaitAsync(Long);
        Assert.Equal((3, 7), (tries, got));
        Assert.Equal(new[] { "NoBufferSpaceAvailable" }, said);
    }

    [Fact]
    public async Task Stop_during_the_wait_ends_it_at_once()
    {
        using var stop = new CancellationTokenSource();
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int tries = 0;
        var loop = AcceptLoop.Run<int>(_ => { tries++; return ValueTask.FromException<int>(Fault(SocketError.TooManyOpenSockets)); }, _ => { }, _ => failed.TrySetResult(), stop.Token, waitMs: 60_000);
        await failed.Task.WaitAsync(Long);
        await Task.Delay(100);
        Assert.False(loop.IsCompleted, "it stopped accepting");
        var took = Stopwatch.StartNew();
        stop.Cancel();
        await loop.WaitAsync(Long);                                                         // the wait itself is a minute
        Assert.InRange(took.ElapsedMilliseconds, 0, 10_000);
        Assert.Equal(1, tries);
    }

    [Fact]
    public async Task A_listener_that_was_stopped_ends_it_without_a_word()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start(); l.Stop();
        var said = new List<string>();
        await AcceptLoop.Run(l.AcceptTcpClientAsync, c => c.Dispose(), said.Add, CancellationToken.None).WaitAsync(Long);
        Assert.Empty(said);
    }
}
