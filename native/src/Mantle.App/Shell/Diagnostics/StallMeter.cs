using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Mantle.Core.Logging;
using Microsoft.UI.Dispatching;
using Mantle.Core.Platform;

namespace Mantle.App.Shell.Diagnostics;

/// <summary>
/// The start-up stall meter (lane native-r8-startup): how long the UI thread is held in Mantle's first 10 s, the
/// freeze a user meets who right-clicks the desktop or uses the bar while Mantle starts. Off unless asked: a --test run
/// with MANTLE_TEST_STALL=1 (the start-up UI test). Nothing runs at rest in any run: the meter's own
/// thread ends after its 10 s window.
///
/// How: its own thread queues one empty job on the UI thread at Normal priority (behind whatever is queued, as a click's
/// work would be), waits for it to run, rests <see cref="RestMs"/> and queues the next. A job that runs
/// <see cref="SayMs"/> or more late is a stall; it is logged with the UI thread's own CPU time over it (computing, or
/// waiting on something), the named work (<see cref="UiSlice"/>) the UI thread was in while it was held, and, for a
/// wait, the thread's wait chain (what it waits on: a lock, a COM call, a message to another window). From SayMs on, every look
/// also asks the scheduler whether the thread is blocked or could run, so the line says how long it could run and got no
/// processor (<see cref="StallLooks"/>): that part is the PC's, not Mantle's. The meter's own thread can be what stood still, so
/// it runs at the highest priority of a thread and every line also says how long queueing the job took, how long this thread went
/// without waking, and the runtime's pause. The test keeps the same watch from its own process and lays the two over each other: the
/// "on" line gives Main's time in the PC's own clock for that, and says how the runtime clears up (Interactive: full collections run
/// beside the app; Batch: never). At the end it logs the collections (<see cref="Collections"/>) and the memory, and then
/// "stall meter: the longest UI-thread stall in the first 10 s was N ms ...", which the UI test reads.
/// </summary>
internal static class StallMeter
{
    public const string TestEnv = "MANTLE_TEST_STALL";
    public const int WindowMs = 10000, RestMs = 50, SayMs = 100;

    /// This thread should wake every 20 ms; a time without waking this long or longer is written down with its start and end.
    public const int StillMs = 60;

    static long _main;
    static double SinceMs(long t) => (t - _main) * 1000.0 / Stopwatch.Frequency;
    static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
    static string F(double ms) => ms.ToString("0", CultureInfo.InvariantCulture);

    /// Asked for in this run: a --test run with MANTLE_TEST_STALL=1.
    public static bool Asked => Host.Args.Test && Host.Env(TestEnv) == "1";

    /// Called first thing in OnLaunched, on the UI thread; <paramref name="mainTicks"/> is Main's Stopwatch timestamp.
    public static void Start(DispatcherQueue q, Action<string> log, long mainTicks)
    {
        if (!Asked) return;
        _main = mainTicks;
        uint tid = GetCurrentThreadId();
        IntPtr th = OpenThread(ThreadQueryLimited, false, tid);
        UiSlice.Begin(log);
        // the awaits on the UI thread (a command's answer, a delay) are named too: their continuations come through here
        if (SynchronizationContext.Current is { } inner && inner is not TimedContext)
            SynchronizationContext.SetSynchronizationContext(new TimedContext(inner));
        log($"stall meter: on ({TestEnv}=1): the UI thread is timed for {WindowMs / 1000} s from +{F(SinceMs(Stopwatch.GetTimestamp()))} ms after Main; a stall is {SayMs} ms or more; Main at {mainTicks.ToString(CultureInfo.InvariantCulture)} ticks; the runtime clears up in {GCSettings.LatencyMode} mode");
        var t = new Thread(() => Loop(q, log, tid, th)) { IsBackground = true, Name = "stall meter", Priority = ThreadPriority.Highest };
        t.Start();
    }

    static void Loop(DispatcherQueue q, Action<string> log, uint tid, IntPtr th)
    {
        try {
            using var ran = new ManualResetEventSlim(false);
            long ranAt = 0;
            double longest = 0, longestAt = 0, longestCpu = 0; string longestWhat = "", longestLooks = "";
            int stalls = 0, jobs = 0;
            var collections = new Collections();
            bool first = true;
            long end = Stopwatch.GetTimestamp() + (long)(WindowMs * (double)Stopwatch.Frequency / 1000);
            while (Stopwatch.GetTimestamp() < end) {
                ran.Reset();
                double cpu0 = Cpu(th), paused0 = GC.GetTotalPauseDuration().TotalMilliseconds;
                long t0 = Stopwatch.GetTimestamp();
                if (!q.TryEnqueue(DispatcherQueuePriority.Normal, () => { Interlocked.Exchange(ref ranAt, Stopwatch.GetTimestamp()); ran.Set(); })) { log("stall meter: the UI thread's queue is gone; stopped"); return; }
                long queued = Stopwatch.GetTimestamp();
                if (first) {                                                       // the first call of all may be slow in itself: said, and timed only from its end on
                    first = false;
                    log($"stall meter: queueing the first job took {F(Ms(t0, queued))} ms");
                    t0 = queued;
                }
                var still = new List<(long From, long To)>();                       // this thread did not wake
                long woke = t0;
                void Woke() { long t = Stopwatch.GetTimestamp(); still.Add((woke, t)); woke = t; }
                Woke();
                var seen = new List<string>();
                var chains = new List<string>();
                var looks = new List<StallLook>();
                double nextChain = 300;
                while (!ran.Wait(20)) {
                    Woke();
                    double late = Ms(t0, woke);
                    if (late < SayMs) continue;
                    looks.Add(Look(th, late));
                    collections.Look();
                    string now = UiSlice.Now ?? (UiSlice.Last is { } last ? "unnamed work after " + last : "");
                    if (now.Length > 0 && !seen.Contains(now)) seen.Add(now);
                    if (late >= nextChain && chains.Count < 4) {
                        nextChain = late + 700;
                        double cpuSoFar = Cpu(th) - cpu0;
                        if (cpuSoFar < late * 0.5) { string c = WaitChain(tid); if (c.Length > 0 && !chains.Contains(c)) chains.Add(c); }
                    }
                    if (late > 60000) { log("stall meter: the UI thread has been held 60 s; stopped"); return; }
                }
                Woke();
                long r = Interlocked.Read(ref ranAt);
                double ms = Ms(t0, r);
                jobs++;
                double cpu = Cpu(th) - cpu0;
                string what = seen.Count == 0 ? "no named work (layout, a XAML event, a timer or an unnamed job)" : string.Join(" > ", seen);
                string looked = "";
                if (ms >= SayMs) {
                    stalls++;
                    double paused = GC.GetTotalPauseDuration().TotalMilliseconds - paused0;
                    // spans in ms after Main, cut at the job's own run
                    string Span(double from, double to) => $"+{F(SinceMs(t0) + from)} to +{F(SinceMs(t0) + Math.Min(to, ms))}";
                    var slept = still.Select(s => (From: Ms(t0, s.From), To: Math.Min(Ms(t0, s.To), ms))).Where(s => s.To > s.From).ToList();
                    looked = $"; {StallLooks.Words(looks)}, no processor: {F(StallLooks.NoProcessorMs(ms, cpu, paused, looks))} ms" +
                        $"; queueing took {F(Ms(t0, queued))} ms; the runtime paused {F(paused)} ms; the meter went at most {F(slept.Max(s => s.To - s.From))} ms without waking" +
                        $"; ready [{string.Join(", ", StallLooks.Ready(ms, looks).Select(s => Span(s.From, s.To)))}]" +
                        $"; meter still [{string.Join(", ", slept.Where(s => s.To - s.From >= StillMs).Select(s => Span(s.From, s.To)))}]";
                    string kind = cpu >= ms * 0.5 ? "computing" : "mostly waiting";
                    log($"stall meter: the UI thread was held {F(ms)} ms (+{F(SinceMs(t0))} to +{F(SinceMs(r))} ms after Main; its own CPU {F(cpu)} ms: {kind}); in: {what}{looked}" +
                        (chains.Count == 0 ? "" : "; wait chain: " + string.Join(" | ", chains)));
                }
                if (ms > longest) { longest = ms; longestAt = SinceMs(t0); longestCpu = cpu; longestWhat = what; longestLooks = looked; }
                collections.Look();
                Thread.Sleep(RestMs);
            }
            collections.Look();
            log("stall meter: " + collections.Words());
            log($"stall meter: the longest UI-thread stall in the first {WindowMs / 1000} s was {F(longest)} ms (from +{F(longestAt)} ms after Main; its own CPU {F(longestCpu)} ms" +
                (longest >= SayMs ? "; in: " + longestWhat + longestLooks : "") + $"); {stalls} stall(s) of {SayMs} ms or more in {jobs} queued job(s)");
        } catch (Exception e) {
            log("stall meter: it failed (" + PlatformWords.Kind(e) + "); stopped");
        } finally {
            UiSlice.End();
            if (th != IntPtr.Zero) CloseHandle(th);
        }
    }

    /// <summary>The runtime's collections since the process started. How many of each generation there were is the runtime's own count. It
    /// keeps the pauses of only the last one of each kind, so the longest is of those seen: one overtaken by another of its kind between two looks is
    /// missed, and the line gives both numbers. A pause is a time every thread is stopped; what a background collection holds WinUI for is not in it.</summary>
    sealed class Collections
    {
        static readonly GCKind[] Kinds = { GCKind.Ephemeral, GCKind.FullBlocking, GCKind.Background };
        readonly long[] _last = new long[3];                    // per kind
        readonly int[] _seen = new int[4];                      // gen0, gen1, full blocking, background
        readonly double[] _longest = new double[4];

        public void Look()
        {
            for (int k = 0; k < Kinds.Length; k++) {
                var one = GC.GetGCMemoryInfo(Kinds[k]);
                int i = k == 0 ? Math.Min(one.Generation, 1) : k + 1;
                double pause = 0;
                foreach (var p in one.PauseDurations) pause = Math.Max(pause, p.TotalMilliseconds);
                if (pause <= 0) continue;                       // the runtime also shows a background one that never ran, or has not stopped anything yet
                _longest[i] = Math.Max(_longest[i], pause);     // the same one again too: a background one's second pause comes later
                if (one.Index == _last[k]) continue;
                _last[k] = one.Index;
                _seen[i]++;
            }
        }

        public string Words()
        {
            static string M(double bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            string Seen(int i) => _seen[i] == 0 ? "0 seen" : $"{_seen[i]} seen, longest pause {_longest[i].ToString("0.0", CultureInfo.InvariantCulture)} ms";
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            using var p = Process.GetCurrentProcess();
            return $"collections since the start: gen0 {g0 - g1} ({Seen(0)}); gen1 {g1 - g2} ({Seen(1)}); gen2 {g2} (full blocking: {Seen(2)}; background: {Seen(3)})" +
                $"; all pauses {F(GC.GetTotalPauseDuration().TotalMilliseconds)} ms; managed heap {M(GC.GetTotalMemory(false))}, committed {M(GC.GetGCMemoryInfo().TotalCommittedBytes)}; private memory {M(p.PrivateMemorySize64)}";
        }
    }

    /// The UI thread's own CPU time so far (ms; kernel + user, in the scheduler's ticks).
    static double Cpu(IntPtr th)
    {
        if (th == IntPtr.Zero || !GetThreadTimes(th, out _, out _, out long k, out long u)) return 0;
        return (k + u) / 10000.0;
    }

    /// How the scheduler has the UI thread now. Not the wait chain's word for it: that one says "running" for a thread that waits
    /// for a file or waits in short turns too, and takes 20 to 30 ms to say it.
    static unsafe StallLook Look(IntPtr th, double late)
    {
        const int SystemThreadInformation = 40, Size = 80, State = 68, WaitReason = 72;      // THREADINFOCLASS; SYSTEM_THREAD_INFORMATION on 64-bit
        byte* b = stackalloc byte[Size];
        if (th == IntPtr.Zero || IntPtr.Size != 8 || NtQueryInformationThread(th, SystemThreadInformation, b, Size, out _) != 0) return new(late, StallThread.Unknown);
        return new(late, StallLooks.Of(*(int*)(b + State)), *(int*)(b + WaitReason));
    }

    // ------------------------------------------------------------------ the wait chain (Wait Chain Traversal)

    static bool _comCallback;

    /// What the UI thread waits on now, in words ("" when it cannot be read).
    static unsafe string WaitChain(uint tid)
    {
        IntPtr s = IntPtr.Zero;
        try {
            if (!_comCallback) {
                _comCallback = true;
                IntPtr ole = LoadLibraryW("ole32.dll");
                if (ole != IntPtr.Zero) {
                    IntPtr call = GetProcAddress(ole, "CoGetCallState"), act = GetProcAddress(ole, "CoGetActivationState");
                    if (call != IntPtr.Zero && act != IntPtr.Zero) RegisterWaitChainCOMCallback(call, act);
                }
            }
            s = OpenThreadWaitChainSession(0, IntPtr.Zero);
            if (s == IntPtr.Zero) return "";
            const int Max = 16, Size = 280;
            byte* buf = stackalloc byte[Max * Size];
            uint count = Max;
            if (!GetThreadWaitChain(s, IntPtr.Zero, 7, tid, ref count, buf, out int cycle)) return "(the wait chain could not be read: error " + Marshal.GetLastPInvokeError() + ")";
            var sb = new StringBuilder();
            for (int i = 0; i < count && i < Max; i++) {
                byte* n = buf + i * Size;
                int type = *(int*)n, status = *(int*)(n + 4);
                if (sb.Length > 0) sb.Append(" -> ");
                if (type == 8) {
                    uint pid = *(uint*)(n + 8), t = *(uint*)(n + 12), wait = *(uint*)(n + 16);
                    sb.Append("thread ").Append(t).Append(pid == (uint)Environment.ProcessId ? "" : " of " + ProcName(pid)).Append(" (").Append(Status(status)).Append(", waiting ").Append(wait).Append(" ms)");
                } else {
                    string name = new string((char*)(n + 8)).Trim();
                    sb.Append(Type(type)).Append(" (").Append(Status(status)).Append(name.Length > 0 ? ": " + name : "").Append(')');
                }
            }
            if (cycle != 0) sb.Append(" (a deadlock cycle)");
            return sb.ToString();
        } catch (Exception e) {
            return "(the wait chain could not be read: " + PlatformWords.Why(e) + ")";
        } finally {
            if (s != IntPtr.Zero) CloseThreadWaitChainSession(s);
        }
    }

    static string ProcName(uint pid) { try { using var p = Process.GetProcessById((int)pid); return p.ProcessName + " (pid " + pid + ")"; } catch (Exception) { return "pid " + pid; } }

    static string Type(int t) => t switch {
        1 => "a critical section", 2 => "a SendMessage", 3 => "a mutex", 4 => "an ALPC call", 5 => "a COM call", 6 => "a thread wait",
        7 => "a process wait", 9 => "a COM activation", 10 => "an unknown wait", 11 => "socket I/O", 12 => "SMB I/O", _ => "type " + t,
    };

    static string Status(int s) => s switch {
        1 => "no access", 2 => "running", 3 => "blocked", 4 => "pid only", 5 => "pid only (rpcss)", 6 => "owned", 7 => "not owned",
        8 => "abandoned", 9 => "unknown", 10 => "error", _ => "status " + s,
    };

    const uint ThreadQueryLimited = 0x0800;
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr h, out long create, out long exit, out long kernel, out long user);
    [DllImport("ntdll.dll")] static extern unsafe int NtQueryInformationThread(IntPtr h, int what, byte* to, int size, out int got);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, BestFitMapping = false)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [DllImport("advapi32.dll", SetLastError = true)] static extern IntPtr OpenThreadWaitChainSession(uint flags, IntPtr callback);
    [DllImport("advapi32.dll")] static extern void CloseThreadWaitChainSession(IntPtr s);
    [DllImport("advapi32.dll", SetLastError = true)] static extern unsafe bool GetThreadWaitChain(IntPtr s, IntPtr context, uint flags, uint tid, ref uint count, byte* nodes, out int isCycle);
    [DllImport("advapi32.dll")] static extern void RegisterWaitChainCOMCallback(IntPtr callState, IntPtr activationState);

    /// The UI thread's synchronization context with every posted continuation run as a named slice (only while the meter
    /// is on; after it, a plain pass-through).
    sealed class TimedContext : SynchronizationContext
    {
        readonly SynchronizationContext _inner;
        public TimedContext(SynchronizationContext inner) { _inner = inner; }
        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!UiSlice.On) { _inner.Post(d, state); return; }
            string who = Who(d, state);
            _inner.Post(_ => UiSlice.Run("an await's continuation", who, () => d(state)), null);
        }
        public override void Send(SendOrPostCallback d, object? state) => _inner.Send(d, state);
        public override SynchronizationContext CreateCopy() => this;

        static string Who(SendOrPostCallback d, object? state)
        {
            try {
                object? target = state is Delegate sd ? sd.Target : d.Target;
                return target?.GetType().ToString() ?? "a static method";
            } catch (Exception) { return "?"; }
        }
    }
}
