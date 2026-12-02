using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.HostTests;

/// <summary>
/// Lane quit-stowed (EM t_65616e): the crash capture proves itself before it is trusted with a real crash. A --test start
/// with MANTLE_TEST_CRASH_PROBE=stowed (Mantle.App Shell/CrashProbe) throws one managed error and then fail-fasts with a
/// stowed error, the way WinUI ended QuitExitTests' cycle 2 in run 46723713771. Here: the exit code is 0xC000027B, and the
/// app log holds the probe's line and ExitTrace's line for the managed error, with its stack and no path. The pid goes to
/// crash-probe-pid.txt in the UI out folder, and ci.ps1 (Stage-ui, crash-events.ps1) says whether Windows Error
/// Reporting wrote that pid's dump and event.
/// <para>Lane crash-capture (EM t_750085): run g_1ade1a's probe (pid 9684) left no dump, no event 1000 and no 1001, and
/// the whole test took 280 ms, so WER never held the process. Two more readings say why: MANTLE_TEST_CRASH_PROBE=av
/// (an unhandled 0xC0000005 on a native thread, Windows' own road, no fail-fast; pid in crash-probe-av-pid.txt), and
/// crash-probe-modes.txt, which holds this test host's own error mode and each probe's "crash probe: error mode ...;
/// job ...; debugger ..." line, for ci.ps1 to print (SEM_NOGPFAULTERRORBOX is inherited down the process chain).</para>
/// </summary>
[TestClass]
public class CrashProbeTests
{
    [DllImport("kernel32.dll")] static extern uint GetErrorMode();

    [TestMethod]
    public void A_stowed_error_fail_fast_ends_the_process_and_leaves_its_trace_in_the_log()
    {
        var (proc, log) = RunProbe("stowed", "crash-probe-pid.txt");
        try
        {
            Assert.AreEqual(unchecked((int)0xC000027B), proc.ExitCode, $"the probe did not end with STATUS_STOWED_EXCEPTION:\n{Tail(log)}");
            StringAssert.Contains(log, "crash probe: --test asked for a stowed-error fail-fast", "the probe never said it ran");
            StringAssert.Contains(log, "exit: tracing every error thrown from here on (the crash probe;", "ExitTrace was not armed");
            StringAssert.Contains(log, "System.InvalidOperationException (0x80131509): crash probe: the managed error before the fail-fast; at ", "ExitTrace did not write the managed error");
            StringAssert.Contains(log, "CrashProbe.RunIfAsked", "the traced error has no stack");
            Assert.IsFalse(log.Contains(":line ", StringComparison.Ordinal), "a traced line names a source file");
        }
        finally { Host.Kill(proc); }
    }

    [TestMethod]
    public void An_unhandled_access_violation_on_a_native_thread_ends_the_process_with_0xC0000005()
    {
        var (proc, log) = RunProbe("av", "crash-probe-av-pid.txt");
        try
        {
            Assert.AreEqual(unchecked((int)0xC0000005), proc.ExitCode, $"the av probe did not end with STATUS_ACCESS_VIOLATION:\n{Tail(log)}");
            StringAssert.Contains(log, "crash probe: --test asked for an unhandled 0xC0000005 on a native thread", "the av probe never said it ran");
        }
        finally { Host.Kill(proc); }
    }

    /// Starts the probe of this kind, writes its pid, waits for it to end, and notes the readings for ci.ps1.
    static (Process Proc, string Log) RunProbe(string kind, string pidFile)
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var ud = Path.Combine(Path.GetTempPath(), $"mantle-native-uitest-crashprobe-{kind}-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name=uitest-crashprobe-{kind}", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_CRASH_PROBE"] = kind;
        var sw = Stopwatch.StartNew();
        var proc = Host.Track(Process.Start(psi)!);
        try { File.WriteAllText(Path.Combine(Host.OutDir, pidFile), proc.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        catch (IOException) { }
        bool ended = proc.WaitForExit(30000);
        string log = ReadLog(ud);
        if (!ended) { Host.Kill(proc); Assert.Fail($"the {kind} probe's process was still running 30 s after its start:\n{Tail(log)}"); }
        string reading = log.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Contains("crash probe: error mode", StringComparison.Ordinal)) ?? "(no reading line in its log)";
        int at = reading.IndexOf("crash probe: ", StringComparison.Ordinal);
        if (at >= 0) reading = reading[(at + "crash probe: ".Length)..];
        Console.WriteLine($"crash probe {kind}: pid {proc.Id}, exit code 0x{proc.ExitCode:X8}, {sw.ElapsedMilliseconds} ms from start to exit; {reading}");
        Note($"{kind} probe pid {proc.Id}: exit 0x{proc.ExitCode:X8} in {sw.ElapsedMilliseconds} ms; {reading}");
        return (proc, log);
    }

    /// crash-probe-modes.txt: the test host's own error mode first, then one line per probe (ci.ps1 prints them).
    static void Note(string line)
    {
        try
        {
            string file = Path.Combine(Host.OutDir, "crash-probe-modes.txt");
            if (!File.Exists(file))
            {
                uint m = GetErrorMode();
                File.WriteAllText(file, $"testhost pid {Environment.ProcessId}: error mode 0x{m:X4} (NOGPFAULTERRORBOX {((m & 2) != 0 ? "set" : "clear")})\n");
            }
            File.AppendAllText(file, line + "\n");
        }
        catch (IOException) { }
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

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(30));
}
