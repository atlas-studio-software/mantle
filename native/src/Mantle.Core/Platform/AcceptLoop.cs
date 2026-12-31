using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Platform;

/// <summary>
/// The accept loop of a loopback listener. On Windows an accept fails when a client drops its connection before it was taken: that is the
/// connection's end, not the listener's. So a failure never ends the loop; only <c>stop</c> does, or a listener that was itself stopped.
/// </summary>
static class AcceptLoop
{
    /// The wait before the next try after a failure that is not one connection's own.
    internal const int WaitMs = 250;
    /// A listener that says "dropped" this many times without one good connection waits as well, so nothing can spin here.
    const int DropsBeforeWait = 100;

    /// <param name="take">Gets every accepted connection; it must not throw or hold the loop up.</param>
    /// <param name="failed">Told the error code (never the exception's text), once for each run of failures.</param>
    internal static async Task Run<T>(Func<CancellationToken, ValueTask<T>> accept, Action<T> take, Action<string> failed, CancellationToken stop, int waitMs = WaitMs)
    {
        int run = 0;
        while (!stop.IsCancellationRequested)
        {
            T c;
            try { c = await accept(stop).ConfigureAwait(false); }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (InvalidOperationException) { return; }   // the listener was stopped or disposed
            catch (Exception e)
            {
                var code = (e as SocketException)?.SocketErrorCode;
                if (++run == 1) failed(code?.ToString() ?? PlatformWords.Kind(e));
                bool dropped = code is SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.NetworkReset;
                if (dropped && run % DropsBeforeWait != 0) continue;
                try { await Task.Delay(waitMs, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            run = 0;
            take(c);
        }
    }
}
