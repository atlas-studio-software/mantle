using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Mantle.Core.Features.Desktop;

/// <summary>
/// Is this PC short of memory? <see cref="Now"/> answers once; <see cref="When"/> waits for Windows' own "memory is low" signal,
/// so nothing is asked again and again while a window is kept ready. Read only; never throws.
/// </summary>
public static partial class LowMemory
{
    /// Less than this free, or less than a twentieth of the memory: nothing is made ahead.
    public const ulong Least = 512UL << 20;

    public static bool Now() => Short(SysStats.MemoryNow());

    /// (0, 0) = Windows did not say: not a reason to do without.
    public static bool Short((ulong Free, ulong Total) m) => m.Total > 0 && (m.Free < Least || m.Free < m.Total / 20);

    /// <summary>Runs <paramref name="low"/> once, on a pool thread, when Windows says memory is low. Null when Windows gives no
    /// signal. Disposing it ends the wait.</summary>
    public static IDisposable? When(Action low)
    {
        nint h = CreateMemoryResourceNotification(0);                       // 0 = LowMemoryResourceNotification
        return h == 0 ? null : new Wait(h, low);
    }

    sealed class Wait : IDisposable
    {
        readonly EventWaitHandle _signal = new(false, EventResetMode.ManualReset);
        readonly RegisteredWaitHandle _wait;

        public Wait(nint h, Action low)
        {
            var own = _signal.SafeWaitHandle;
            _signal.SafeWaitHandle = new SafeWaitHandle(h, ownsHandle: true);
            own.Dispose();
            _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => low(), null, Timeout.Infinite, executeOnlyOnce: true);
        }

        public void Dispose() { _wait.Unregister(null); _signal.Dispose(); }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateMemoryResourceNotification(int type);
}
