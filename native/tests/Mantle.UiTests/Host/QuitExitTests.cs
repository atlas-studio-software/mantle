using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.HostTests;

/// <summary>
/// --quit really ends the process (lane quit-exit, the Engineering Manager's t_768282). Two live quits on the owner's PC
/// (11-26 pid 17288, 11-30 pid 18472) logged "shut down (...); exit code 0", put Windows back, and then the process
/// stayed alive until it was ended by hand: the app loop never returned, so "exit: the app loop ended" never came. In CI
/// run 46540066986 the uitest-surfaces run also ended without that line. Three cycles here, each the way the owner had
/// it: the bar up, Mantle's task manager, Settings and the notes pad opened by second starts, then --quit. Per cycle:
/// <list type="bullet">
/// <item>the process is gone within <see cref="WithinMs"/> of the --quit, with exit code 0;</item>
/// <item>its log says "shut down (" and then "exit: the app loop ended": the loop ended by itself;</item>
/// <item>the exit guard never had to end it ("exit: the app loop did not end" / "exit: Main did not finish" absent):
/// the guard is the user's safety net, not a pass.</item>
/// </list>
/// 20 s = the road's own 12 s hard stop (Shutdown.HardStop) + the guard's two 3 s waits (ExitWatch.Grace) + 2 s for a
/// slow runner; a clean quit takes about 1.5 s here (the road ~1.2 s, then the loop 0.2-0.4 s). On a failure the test
/// prints every top-level window the process still has (title, class, shown or not) and the log's last 40 lines.
/// </summary>
[TestClass]
public class QuitExitTests
{
    const string Profile = "uitest-quitexit";
    const int WithinMs = 20000;
    /// 3, or MANTLE_QUIT_CYCLES (1-60; ci.ps1 -QuitCycles) to measure how often a quit fails (lane quit-stowed, EM t_65616e)
    static readonly int Cycles = int.TryParse(Environment.GetEnvironmentVariable("MANTLE_QUIT_CYCLES"), out int n) && n >= 1 && n <= 60 ? n : 3;

    static readonly (string Target, string Shown)[] Opens =
    {
        ("taskmgr", "taskmgr: shown ("),
        ("settings", "settings: shown"),
        ("notes", "notes: shown ("),
    };

    [TestMethod]
    public void Quit_ends_the_process_by_itself_within_20_s_three_times_with_the_R3_windows_open()
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var failures = new List<string>();
        for (int c = 1; c <= Cycles; c++)
        {
            string? f = Cycle(c);
            if (f != null) failures.Add(f);
        }
        Console.WriteLine($"QUIT-RATE: {failures.Count} of {Cycles} cycle(s) with the R3 windows open did not quit cleanly");
        if (failures.Count > 0) Assert.Fail($"{failures.Count} of {Cycles} cycle(s) did not quit cleanly:\n\n" + string.Join("\n\n", failures));
    }

    /// <summary>
    /// Lane quit-exit (c), t_449fe5: CI run 46596771043's cycle 2 died 0xC000027B 560 ms after --quit because look.json was
    /// written 22 ms after "exit: asked the app loop to end" and the data watcher queued the bar's handler onto the closed bar.
    /// Here the cycle runs against a scratch look-sync folder (LOOK_SYNC_DIR) and another app's writes (temp file + rename,
    /// the way look-sync writes) keep coming every <see cref="StormEveryMs"/> ms from just before --quit until the process
    /// is gone, so changes land before, during and after the app leaves its loop. The same clean-quit checks hold.
    /// </summary>
    [TestMethod]
    public void Quit_ends_the_process_by_itself_while_look_json_keeps_changing_through_the_exit()
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var failures = new List<string>();
        for (int c = 1; c <= Cycles; c++)
        {
            string? f = Cycle(c, storm: true);
            if (f != null) failures.Add(f);
        }
        if (failures.Count > 0) Assert.Fail($"{failures.Count} of {Cycles} look.json-storm cycle(s) did not quit cleanly:\n\n" + string.Join("\n\n", failures));
    }

    const int StormEveryMs = 15;

    /// look.json as another app writes it; the light Dim alternates so every write is a real change of the look.
    static void WriteLook(string lookDir, int rev)
    {
        string dim = rev % 2 == 0 ? "0.2" : "0.3";
        string doc = "{\"schema\":1,\"rev\":" + rev + ",\"writer\":{\"app\":\"quartz\",\"pid\":1,\"at\":\"2026-11-15T00:00:00.000Z\"},\"look\":{" +
            "\"theme\":{\"v\":\"dark\",\"rev\":" + rev + ",\"by\":\"quartz\"}," +
            "\"glass\":{\"v\":{\"dark\":{\"blurPx\":0,\"dim\":0.2,\"panel\":0},\"light\":{\"blurPx\":0,\"dim\":" + dim + ",\"panel\":0},\"render\":\"picture\"},\"rev\":" + rev + ",\"by\":\"quartz\"}}}";
        string tmp = Path.Combine(lookDir, "look.json." + rev + ".tmp");
        try { File.WriteAllText(tmp, doc); File.Move(tmp, Path.Combine(lookDir, "look.json"), overwrite: true); }
        catch (IOException) { try { File.Delete(tmp); } catch (IOException) { } }   // the app was reading it: the next write lands
        catch (UnauthorizedAccessException) { }
    }

    /// One start, three windows, one --quit. Null when it ended cleanly, else what went wrong. storm: look.json keeps
    /// changing from just before the --quit until the process is gone.
    static string? Cycle(int n, bool storm = false)
    {
        var ud = Path.Combine(Path.GetTempPath(), $"mantle-native-uitest-{Profile}{(storm ? "storm" : "")}{n}-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        string? lookDir = null;
        if (storm)
        {
            lookDir = Path.Combine(ud, "look-sync-scratch");
            Directory.CreateDirectory(lookDir);
            WriteLook(lookDir, 1);   // there before the start, so the data files watch this folder from the first second
        }
        _lookDir = lookDir;
        var psi = Start(ud);
        var proc = Host.Track(Process.Start(psi)!);
        string Log() => ReadLog(ud);
        int writes = 0, afterQuit = 0;
        var stop = new ManualResetEventSlim(false);
        Thread? writer = null;
        try
        {
            if (!Host.Until(() => proc.HasExited || Win32.WindowsOf(proc.Id, BarApp.WindowTitle).Count > 0, 30000) || proc.HasExited)
                return $"cycle {n}: the bar never came up (exited: {proc.HasExited}):\n" + Tail(Log());
            foreach (var (target, shown) in Opens)
            {
                var o = Second(ud, "--test-surface=show:" + target);
                if (o != null) return $"cycle {n}: {o}";
                if (!Host.Until(() => Log().Contains(shown), 10000)) return $"cycle {n}: the {target} window never said it was shown:\n" + Tail(Log());
            }
            Thread.Sleep(500);

            var sw = Stopwatch.StartNew();
            if (lookDir != null)
            {
                // past the data files' first look at the folder (2 s after start), then the writes start just before --quit
                Thread.Sleep(2500);
                var quitAt = new long[] { long.MaxValue };
                string dir = lookDir;
                writer = new Thread(() =>
                {
                    int rev = 2;
                    while (!stop.Wait(StormEveryMs) && rev < 2000)
                    {
                        WriteLook(dir, rev++);
                        Interlocked.Increment(ref writes);
                        if (Stopwatch.GetTimestamp() > Interlocked.Read(ref quitAt[0])) Interlocked.Increment(ref afterQuit);
                    }
                }) { IsBackground = true, Name = "look.json storm" };
                writer.Start();
                Thread.Sleep(200);
                Interlocked.Exchange(ref quitAt[0], Stopwatch.GetTimestamp());
                sw.Restart();
            }
            var q = Second(ud, "--quit");
            if (q != null) return $"cycle {n}: {q}";
            bool gone = proc.WaitForExit(WithinMs);
            long ms = sw.ElapsedMilliseconds;
            stop.Set();
            writer?.Join(5000);
            string log = Log();
            if (lookDir != null)
            {
                Console.WriteLine($"cycle {n} (look.json storm): {writes} write(s), {afterQuit} after --quit; gate closed: {log.Contains("exit: the UI gate is closed (", StringComparison.Ordinal)}; " +
                    $"dropped a data change: {log.Contains("exit: dropped a data change (", StringComparison.Ordinal)}; data changes logged after \"asked the app loop to end\": {ChangesAfterExit(log)}");
                if (afterQuit == 0) return $"cycle {n}: the look.json storm wrote nothing after --quit, so it proved nothing\nlog tail:\n" + Tail(log);
            }
            if (!gone)
            {
                string left = Windows(proc.Id);
                return $"cycle {n}: the process was still running {WithinMs / 1000} s after --quit.\nits windows: {left}\nlog tail:\n" + Tail(log);
            }
            int code = proc.ExitCode;
            int sd = log.LastIndexOf("mantle-native: shut down (", StringComparison.Ordinal);
            int ended = log.LastIndexOf("exit: the app loop ended", StringComparison.Ordinal);
            var bad = new List<string>();
            if (code != 0) bad.Add($"exit code 0x{code:X8}");
            if (sd < 0) bad.Add("no \"mantle-native: shut down (\" line");
            if (ended < 0 || ended < sd) bad.Add("no \"exit: the app loop ended\" after the shutdown (the loop did not end by itself)");
            if (log.Contains("exit: the app loop did not end", StringComparison.Ordinal)) bad.Add("the exit guard had to end the loop");
            if (log.Contains("exit: Main did not finish", StringComparison.Ordinal)) bad.Add("the exit guard had to end Main");
            if (log.Contains("UNHANDLED", StringComparison.Ordinal)) bad.Add("an UNHANDLED error in the run");
            Console.WriteLine($"cycle {n}: gone {ms} ms after --quit, exit code {code}; {(bad.Count == 0 ? "the loop ended by itself" : string.Join("; ", bad))}");
            if (bad.Count > 0) return $"cycle {n}: gone in {ms} ms but not cleanly: {string.Join("; ", bad)}\nlog tail:\n" + Tail(log);
            return null;
        }
        finally
        {
            stop.Set();
            writer?.Join(5000);
            Host.Kill(proc);
            _lookDir = null;
        }
    }

    /// How many "data changed:" / "data: look-sync" lines the app logged after it asked its loop to end (the crash's window).
    static int ChangesAfterExit(string log)
    {
        int asked = log.LastIndexOf("exit: asked the app loop to end", StringComparison.Ordinal);
        if (asked < 0) return 0;
        return log[asked..].Split('\n').Count(l => l.Contains("data changed:", StringComparison.Ordinal) || l.Contains("data: look-sync", StringComparison.Ordinal));
    }

    [ThreadStatic] static string? _lookDir;   // the storm cycle's scratch look-sync folder (LOOK_SYNC_DIR), for every start of it

    static ProcessStartInfo Start(string ud, string? extra = null)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={Profile}", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        if (extra != null) psi.ArgumentList.Add(extra);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        if (_lookDir != null) psi.Environment["LOOK_SYNC_DIR"] = _lookDir;
        return psi;
    }

    /// A second start in the same profile: null when it handed its ask over and exited 0 within 15 s.
    static string? Second(string ud, string arg)
    {
        using var p = Process.Start(Start(ud, arg))!;
        if (!p.WaitForExit(15000)) { Host.Kill(p); return $"the second start ({arg}) did not exit in 15 s"; }
        return p.ExitCode == 0 ? null : $"the second start ({arg}) exited with {p.ExitCode}";
    }

    static string ReadLog(string ud)
    {
        try
        {
            using var fs = new FileStream(Path.Combine(ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(fs, Encoding.UTF8).ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(40));

    /// Every top-level window of the process, shown or not: "title [class] shown|hidden" (a hang's diagnosis).
    static string Windows(int pid)
    {
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint p);
            if (p != (uint)pid) return true;
            var cls = new StringBuilder(256);
            GetClassNameW(h, cls, cls.Capacity);
            list.Add($"'{Win32.Title(h)}' [{cls}] {(IsWindowVisible(h) ? "shown" : "hidden")}");
            return true;
        }, IntPtr.Zero);
        return list.Count == 0 ? "none" : $"{list.Count}: " + string.Join("; ", list);
    }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
}
