using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace Mantle.Core.Features.Usage;

/// <summary>
/// The feature's ONE queue: one item at a time, in order, on the thread pool (no thread of its own is held while nothing waits).
/// An <c>await</c> in its work comes back to it, as on Node's one thread, so the state behind it needs no lock.
/// </summary>
public sealed class UsageQueue(Action<Exception> onError) : SynchronizationContext
{
    readonly Queue<(SendOrPostCallback Work, object? State)> _items = new();
    bool _running;
    long _busy;

    /// <summary>How long its items ran, in microseconds: what the measuring costs Mantle itself (never less than the processor time).</summary>
    public double BusyUs => Interlocked.Read(ref _busy) * 1e6 / Stopwatch.Frequency;

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_items)
        {
            _items.Enqueue((d, state));
            if (_running) return;
            _running = true;
        }
        ThreadPool.UnsafeQueueUserWorkItem(static q => q.Drain(), this, preferLocal: false);
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("nothing waits for the usage queue");
    public override SynchronizationContext CreateCopy() => this;

    void Drain()
    {
        var before = Current;
        SetSynchronizationContext(this);
        try
        {
            while (true)
            {
                (SendOrPostCallback Work, object? State) next;
                lock (_items) if (!_items.TryDequeue(out next)) { _running = false; return; }
                long t = Stopwatch.GetTimestamp();
                try { next.Work(next.State); }
                catch (Exception e) { onError(e); }
                Interlocked.Add(ref _busy, Stopwatch.GetTimestamp() - t);
            }
        }
        finally { SetSynchronizationContext(before); }
    }
}
