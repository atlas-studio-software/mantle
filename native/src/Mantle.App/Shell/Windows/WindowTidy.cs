using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Windowing;

/// <summary>
/// Gives back what closed windows held. A window's controls, pictures and drawing surfaces are Windows' own objects, held by
/// small managed ones; the runtime clears those only when it has made many more of them, which a resting shell never does, so
/// what the last window held would stay for hours. Windows tells when a window of Mantle's comes or goes; a moment after the
/// last one (<see cref="TidyPlan"/>), and never while a listed game is in front, the unused objects are cleared once, beside the UI thread, and the empty memory goes back.
/// </summary>
internal static partial class WindowTidy
{
    const uint Show = 0x8002, Hide = 0x8003, Cloaked = 0x8017, Uncloaked = 0x8018;

    static readonly TidyPlan Plan = new();
    static DispatcherQueue? _ui;
    static DispatcherQueueTimer? _wait;
    static Win32.WinEventProc? _on;   // kept: Windows holds only the pointer
    static IntPtr _shown, _cloaked;
    static bool _busy;

    /// Any thread. Windows calls a hook on the thread that asked for it, so the UI thread asks: it reads its messages, a start thread does not.
    public static void Start(DispatcherQueue ui) => ui.PostUi("following Mantle's own windows", () => { if (!UiExitGate.App.Closed) Follow(ui); });

    static void Follow(DispatcherQueue ui)
    {
        if (_on != null) return;
        _ui = ui;
        _wait = ui.CreateTimer();
        _wait.IsRepeating = false;
        _wait.Tick += (_, _) => {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (Plan.Due(Environment.TickCount64) is not { } more) return;   // a game is in front: Game sets the next wait
            if (more > 0) Set(more); else _ = TidyAsync();
        };
        _on = (_, ev, h, what, child, _, _) => {
            if (what != 0 || child != 0 || UiExitGate.App.Closed) return;   // a window itself, not a part of one
            if (Plan.Moved(Environment.TickCount64) is { } wait) Set(wait);
        };
        uint me = (uint)Environment.ProcessId;
        _shown = Win32.SetWinEventHook(Show, Hide, IntPtr.Zero, _on, me, 0, Win32.WINEVENT_OUTOFCONTEXT);
        _cloaked = Win32.SetWinEventHook(Cloaked, Uncloaked, IntPtr.Zero, _on, me, 0, Win32.WINEVENT_OUTOFCONTEXT);
        if (_shown == IntPtr.Zero || _cloaked == IntPtr.Zero) Host.Log.Line("tidy: Windows does not tell when a window of Mantle's closes; what it held is given back later, when the runtime clears up by itself");
    }

    /// Any thread: a listed game came to the front, or it is there no more.
    public static void Game(bool front) => _ui.PostUi("a game and the tidy", () => { if (!UiExitGate.App.Closed && Plan.Game(front, Environment.TickCount64) is { } wait) Set(wait); });

    static void Set(int ms) { _wait!.Interval = TimeSpan.FromMilliseconds(Math.Max(ms, 50)); _wait.Start(); }

    static async Task TidyAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            double before = Private();
            await Task.Run(Clear).ConfigureAwait(false);
            await Settled().ConfigureAwait(false);         // what the UI thread itself has to let go
            await Task.Run(() => { Clear(); Compact(); }).ConfigureAwait(false);
            Host.Log.Line(string.Create(CultureInfo.InvariantCulture, $"tidy: Mantle's windows are quiet: private {before:0} -> {Private():0} MB in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms"));
        }
        catch (Exception e) { Host.Log.Line("tidy: not finished (" + Mantle.Core.Platform.PlatformWords.Kind(e) + "); what is left goes with the next closed window"); }
        finally { _busy = false; }
    }

    static void Clear()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }

    /// The UI thread has come round to its least urgent work.
    static Task Settled()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.PostUi("a tidy step", DispatcherQueuePriority.Low, () => done.TrySetResult())) done.TrySetResult();
        return Task.WhenAny(done.Task, Task.Delay(5000));
    }

    /// Windows' heaps give their empty pages back.
    static void Compact()
    {
        var o = new HeapOptimize { Version = 1 };
        HeapSetInformation(0, 3 /* HeapOptimizeResources */, in o, (nuint)Marshal.SizeOf<HeapOptimize>());
        var heaps = new nint[256];
        uint n = GetProcessHeaps((uint)heaps.Length, heaps);
        for (int i = 0; i < Math.Min(n, heaps.Length); i++) HeapCompact(heaps[i], 0);
    }

    static double Private() { using var p = Process.GetCurrentProcess(); return p.PrivateMemorySize64 / 1048576.0; }

    struct HeapOptimize { public uint Version, Flags; }

    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool HeapSetInformation(nint heap, int what, in HeapOptimize info, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial uint GetProcessHeaps(uint count, [Out] nint[] heaps);
    [LibraryImport("kernel32.dll")] private static partial nuint HeapCompact(nint heap, uint flags);
}
