using System.Diagnostics;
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
/// </summary>
[TestClass]
public class CrashProbeTests
{
    [TestMethod]
    public void A_stowed_error_fail_fast_ends_the_process_and_leaves_its_trace_in_the_log()
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-crashprobe-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", "--profile-name=uitest-crashprobe", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_CRASH_PROBE"] = "stowed";
        var proc = Host.Track(Process.Start(psi)!);
        try
        {
            try { File.WriteAllText(Path.Combine(Host.OutDir, "crash-probe-pid.txt"), proc.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            catch (IOException) { }
            Assert.IsTrue(proc.WaitForExit(30000), "the crash probe's process was still running 30 s after its start");
            string log = ReadLog(ud);
            Console.WriteLine($"crash probe: pid {proc.Id}, exit code 0x{proc.ExitCode:X8}");
            Assert.AreEqual(unchecked((int)0xC000027B), proc.ExitCode, $"the probe did not end with STATUS_STOWED_EXCEPTION:\n{Tail(log)}");
            StringAssert.Contains(log, "crash probe: --test asked for a stowed-error fail-fast", "the probe never said it ran");
            StringAssert.Contains(log, "exit: tracing every error thrown from here on (the crash probe;", "ExitTrace was not armed");
            StringAssert.Contains(log, "System.InvalidOperationException (0x80131509): crash probe: the managed error before the fail-fast; at ", "ExitTrace did not write the managed error");
            StringAssert.Contains(log, "CrashProbe.RunIfAsked", "the traced error has no stack");
            Assert.IsFalse(log.Contains(":line ", StringComparison.Ordinal), "a traced line names a source file");
        }
        finally { Host.Kill(proc); }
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
