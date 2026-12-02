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
    const int Cycles = 3;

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
        if (failures.Count > 0) Assert.Fail($"{failures.Count} of {Cycles} cycle(s) did not quit cleanly:\n\n" + string.Join("\n\n", failures));
    }

    /// One start, three windows, one --quit. Null when it ended cleanly, else what went wrong.
    static string? Cycle(int n)
    {
        var ud = Path.Combine(Path.GetTempPath(), $"mantle-native-uitest-{Profile}{n}-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        var psi = Start(ud);
        var proc = Host.Track(Process.Start(psi)!);
        string Log() => ReadLog(ud);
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
            var q = Second(ud, "--quit");
            if (q != null) return $"cycle {n}: {q}";
            bool gone = proc.WaitForExit(WithinMs);
            long ms = sw.ElapsedMilliseconds;
            string log = Log();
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
            Host.Kill(proc);
        }
    }

    static ProcessStartInfo Start(string ud, string? extra = null)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={Profile}", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        if (extra != null) psi.ArgumentList.Add(extra);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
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
