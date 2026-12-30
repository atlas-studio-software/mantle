using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Mantle.Core.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Startup;

/// <summary>
/// The start-up freeze (lane native-r8-startup): the UI thread is never held long in Mantle's first 10 s, so a user
/// who uses the bar or right-clicks the desktop while Mantle starts (the sidecar coming up, the surfaces' first
/// builds) meets an app that answers. The app's own stall meter (Shell/Diagnostics/StallMeter.cs, MANTLE_TEST_STALL=1)
/// queues one empty job on the UI thread every 50 ms from the bar's first frame and logs how late each one ran; this
/// test reads its lines. A stall counts without the time that was not Mantle's (Mantle.Core's StallLooks.NotMantlesMs): the thread
/// could run and the PC gave it no processor, or the whole PC stood still, which takes two witnesses: the meter's thread in Mantle and
/// one in this process, on one clock. One that is over the limit only because of that time is not judged (inconclusive). A blocked or
/// computing thread, a hold of Mantle's process alone, and time nothing explains are red. It never touches the app through UI Automation while the meter runs (a UIA read is served
/// on the UI thread too), and it does not read the bar's test-only 250 ms beat.
/// </summary>
[TestClass]
public class StartupStallTests
{
    /// The limit (ms) for the longest stall in the first 10 s. See native/docs/lanes/startup.md for the measured numbers.
    public const int LimitMs = 250;

    static readonly Regex Longest = new(@"stall meter: the longest UI-thread stall in the first 10 s was (\d+) ms", RegexOptions.CultureInvariant);

    static readonly Regex Held = new(@"stall meter: the UI thread was held (?<ms>\d+) ms \(\+(?<from>\d+) to \+\d+ ms after Main; its own CPU (?<cpu>\d+) ms: .*" +
        @"; queueing took (?<queue>\d+) ms; the runtime paused (?<paused>\d+) ms; .*; ready \[(?<ready>.*?)\]; meter still \[(?<still>.*?)\]", RegexOptions.CultureInvariant);

    static readonly Regex MainAt = new(@"stall meter: on .*; Main at (\d+) ticks", RegexOptions.CultureInvariant);

    static readonly Regex SpanAt = new(@"\+(\d+) to \+(\d+)", RegexOptions.CultureInvariant);

    [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
    [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
    [System.Runtime.InteropServices.DllImport("dbghelp.dll", SetLastError = true)] static extern bool MiniDumpWriteDump(IntPtr h, int pid, Microsoft.Win32.SafeHandles.SafeFileHandle file, int type, IntPtr ex, IntPtr user, IntPtr cb);

    static double N(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);

    /// <summary>A thread outside Mantle that should wake every 10 ms: each time it did not for 60 ms or longer, on the PC's one clock.</summary>
    sealed class Witness : IDisposable
    {
        const int StillMs = 60;
        readonly List<(long From, long To, double Paused)> _still = new();
        readonly Thread _thread;
        volatile bool _stop;

        public Witness()
        {
            _thread = new Thread(() => {
                long last = Stopwatch.GetTimestamp();
                double paused = GC.GetTotalPauseDuration().TotalMilliseconds;
                while (!_stop) {
                    Thread.Sleep(10);
                    long now = Stopwatch.GetTimestamp();
                    double p = GC.GetTotalPauseDuration().TotalMilliseconds;
                    if ((now - last) * 1000.0 / Stopwatch.Frequency >= StillMs) _still.Add((last, now, p - paused));
                    last = now; paused = p;
                }
            }) { IsBackground = true, Name = "stall witness", Priority = ThreadPriority.Highest };
            _thread.Start();
        }

        public void Dispose() { _stop = true; _thread.Join(); }

        /// In ms after Main, once it has ended. A collection in this process is no word about the PC: a time with 10 ms or more of one is left out.
        public List<(double From, double To, double Paused)> After(long main) =>
            _still.Select(s => ((s.From - main) * 1000.0 / Stopwatch.Frequency, (s.To - main) * 1000.0 / Stopwatch.Frequency, s.Paused)).ToList();
    }

    [TestCleanup]
    public void Cleanup() => Host.KillAll();

    [TestMethod]
    public void The_UI_thread_is_never_held_over_250_ms_in_the_first_10_s()
    {
        string dir = FrameProbe.NewDir("startup-stall");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_STALL"] = "1" };
        string DumpDir = Path.Combine(Path.GetTempPath(), "small42-dumps"); Directory.CreateDirectory(DumpDir);   // TEMPORARY (small42)
        int locks = Directory.GetFiles(DumpDir, "stall-lock-*.dmp").Length, files = Directory.GetFiles(DumpDir, "stall-file-*.dmp").Length;
        string kind = locks < 3 ? "lock" : files < 2 ? "file" : "";
        string ev = "Local\\mantle-stall-" + Guid.NewGuid().ToString("N");
        using var asked = new EventWaitHandle(false, EventResetMode.AutoReset, ev);
        env["MANTLE_TEST_STALL_EVENT"] = kind.Length > 0 ? ev : ""; env["MANTLE_TEST_STALL_WHY"] = kind == "lock" ? "37" : "0,7";
        using var app = BarApp.Launch("startup-stall", "light", wait: false, env: env, extra: new[] { "--bench-out=" + dir });
        var target = app.Proc;
        IntPtr proc = target.Handle;
        Console.WriteLine("dump target: " + target.Id);
        var dumper = new Thread(() => {
            if (!asked.WaitOne(20000)) return;
            NtSuspendProcess(proc);
            try {
                using var f = File.Create(Path.Combine(DumpDir, $"stall-{kind}-{target.Id}.dmp"));
                // private read-write memory, data segments, handles, unloaded modules, memory info, thread info
                bool ok = MiniDumpWriteDump(proc, target.Id, f.SafeFileHandle, 0x200 | 0x1 | 0x4 | 0x20 | 0x800 | 0x1000, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                Console.WriteLine($"dump: {ok} {System.Runtime.InteropServices.Marshal.GetLastPInvokeError():x} {f.Length / 1048576} MB");
            } finally { NtResumeProcess(proc); }
        }) { IsBackground = true, Priority = ThreadPriority.Highest };
        dumper.Start();
        string log = "";
        using var witness = new Witness();
        try {
            Host.LogContains(() => FrameProbe.Log(dir), "stall meter: on (MANTLE_TEST_STALL=1)", "the stall meter never started", 30000);
            Host.LogContains(() => log = FrameProbe.Log(dir), "stall meter: the longest UI-thread stall in the first 10 s was ", "the stall meter never said its longest stall", 30000);
        } finally {
            witness.Dispose();
            if (log.Length == 0) log = FrameProbe.Log(dir);
            try { File.WriteAllText(Path.Combine(Host.OutDir, "startup-stall-native-log.txt"), log); } catch (IOException) { }
        }
        var stalls = log.Split('\n').Where(l => l.Contains("stall meter: ", StringComparison.Ordinal) || l.Contains("ui slice: ", StringComparison.Ordinal)).Select(l => l.TrimEnd('\r')).ToList();
        var on = MainAt.Match(log);
        var stood = on.Success ? witness.After(long.Parse(on.Groups[1].Value, CultureInfo.InvariantCulture)) : new();
        stalls.Add("the witness outside Mantle stood still (ms after Main): " + (stood.Count == 0 ? "never" : string.Join(", ", stood.Select(s =>
            FormattableString.Invariant($"+{s.From:0} to +{s.To:0}") + (s.Paused >= 1 ? FormattableString.Invariant($" (its own runtime paused {s.Paused:0} ms)") : "")))));
        foreach (var l in stalls) Console.WriteLine(l);
        Assert.IsTrue(on.Success, "the stall meter did not say when Main was");
        Assert.IsFalse(log.Contains("stall meter: it failed", StringComparison.Ordinal), "the stall meter failed:\n" + string.Join("\n", stalls));
        var m = Longest.Match(log);
        Assert.IsTrue(m.Success, "no longest-stall line");
        int ms = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        if (ms < LimitMs) return;
        var held = Held.Matches(log).Select(h => {
            double from = N(h.Groups["from"]);
            StallSpan[] Spans(string g) => SpanAt.Matches(h.Groups[g].Value).Select(s => new StallSpan(N(s.Groups[1]) - from, N(s.Groups[2]) - from)).ToArray();
            var outside = stood.Where(s => s.Paused < 10).Select(s => new StallSpan(s.From - from, s.To - from)).ToArray();
            return (Ms: (int)N(h.Groups["ms"]), None: (int)StallLooks.NotMantlesMs(N(h.Groups["ms"]), N(h.Groups["cpu"]), N(h.Groups["paused"]), N(h.Groups["queue"]), Spans("ready"), Spans("still"), outside));
        }).ToList();
        Assert.IsTrue(held.Any(h => h.Ms == ms), $"the UI thread was held {ms} ms and no line says how:\n" + string.Join("\n", stalls));
        foreach (var h in held)
            Assert.AreNotEqual(StallVerdict.Held, StallLooks.Judge(h.Ms, h.None, LimitMs), $"the UI thread was held {h.Ms} ms in Mantle's first 10 s (limit {LimitMs} ms), {h.None} ms of them not by Mantle:\n" + string.Join("\n", stalls));
        var starved = held.Where(h => StallLooks.Judge(h.Ms, h.None, LimitMs) == StallVerdict.NotJudged).Select(h => $"{h.None} of {h.Ms} ms");
        Assert.Inconclusive($"the PC gave Mantle no processor time, or stood still as a whole, for {string.Join(", ", starved)}, so its start was not judged:\n" + string.Join("\n", stalls));
    }
}
