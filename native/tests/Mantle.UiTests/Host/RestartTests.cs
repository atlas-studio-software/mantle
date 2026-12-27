using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.HostTests;

/// <summary>
/// CORE-030: "Restart Mantle" from the tray of a --test Mantle ends that one cleanly and brings exactly one back, on the
/// same profile, with the same arguments; a press right after the first changes nothing; --quit then ends it for good.
/// </summary>
[TestClass]
public class RestartTests
{
    [TestMethod]
    public void Restart_ends_this_Mantle_and_exactly_one_new_one_comes_back()
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-restart-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        string Log()
        {
            try
            {
                using var fs = new FileStream(Path.Combine(ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new StreamReader(fs, Encoding.UTF8).ReadToEnd();
            }
            catch (IOException) { return ""; }
        }
        string Tail() => string.Join("\n", Log().Split('\n').TakeLast(60));
        Process Start(string? extra = null)
        {
            var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
            foreach (var a in new[] { "--test", "--profile-name=uitest-restart", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
            if (extra != null) psi.ArgumentList.Add(extra);
            psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
            return Host.Track(Process.Start(psi)!);
        }
        bool Up(int pid) => Win32.WindowsOf(pid, BarApp.WindowTitle).Count > 0;

        var old = Start();
        Process? next = null;
        try
        {
            Assert.IsTrue(Host.Until(() => Up(old.Id), 30000), "the bar never came up:\n" + Tail());
            Assert.IsTrue(Host.Until(() => Log().Contains("mantle: crash recovery", StringComparison.Ordinal), 10000), "the host never started:\n" + Tail());
            Start("--test-tray=restart").WaitForExit(15000);
            Start("--test-tray=restart").WaitForExit(15000);   // the second press: refused, or already too late to be heard

            Match m = Match.Empty;
            Assert.IsTrue(Host.Until(() => (m = Regex.Match(Log(), @"restart: the next Mantle \(pid (\d+)\) is waiting")).Success, 20000), "no next Mantle was arranged:\n" + Tail());
            next = Host.Track(Process.GetProcessById(int.Parse(m.Groups[1].Value)));
            Assert.IsTrue(old.WaitForExit(20000), "the old Mantle did not end:\n" + Tail());
            Assert.AreEqual(0, old.ExitCode, "the old Mantle's exit code");
            Assert.IsTrue(Host.Until(() => Up(next.Id), 30000), "the next Mantle's bar never came up:\n" + Tail());

            Thread.Sleep(3000);   // a second one would be here by now (the crash supervisor, a second press)
            string log = Log();
            Assert.AreEqual(1, Regex.Matches(log, @"restart: the next Mantle \(pid \d+\) is waiting").Count, "restarts arranged");
            int[] claimed = Regex.Matches(log, "single instance: claimed ").Select(x => x.Index).ToArray();
            Assert.AreEqual(2, claimed.Length, "one claim by the old Mantle and one by the next:\n" + Tail());
            StringAssert.Contains(log, "restart: the Mantle before this one ended, so this one goes on");
            Assert.IsFalse(log.Contains("--after-exit", StringComparison.Ordinal), "the wait flag was handed on");

            Start("--quit").WaitForExit(15000);
            Assert.IsTrue(next.WaitForExit(20000), "the next Mantle did not quit:\n" + Tail());
            Thread.Sleep(3000);
            Assert.AreEqual(2, Regex.Matches(Log(), "single instance: claimed ").Count, "a Mantle came back after Quit:\n" + Tail());
        }
        finally { Host.Kill(old); Host.Kill(next); }
    }
}
