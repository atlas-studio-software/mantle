// AppPowerLiveTests.cs - APW-080 (sidecar/test-apppower.js, lib/apppower.e2e.test.js): a real limit on a real process. The
// processes are the test's own: copies of cmd.exe in a new folder under %TEMP% that only count, ended with the test. The
// sidecar code runs passive, so it refuses every process that is not such a copy. Cloud runner only: it burns the CPU.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class AppPowerLiveTests {
    [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, Control, State; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessInformation(IntPtr h, int cls, ref Throttle info, int size);
    const int PowerThrottling = 4;
    const uint ExecutionSpeed = 1;

    static IDictionary Call(string cmd, params object[] kv) {
      var req = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) req[(string)kv[i]] = kv[i + 1];
      string err = InProcess.Run(cmd, (Dictionary<string, object>)Mantle.Json.Parse(Mantle.Json.Write(req)), out object result);
      Assert.IsNull(err, cmd + ": " + err);
      return (IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result));
    }

    static void Rule(string exe, Process[] burners, params object[] set) {
      var r = Call("apppower.rules", "rules", new object[] {
        Mantle.Json.Obj("key", "burner", "label", "burner", "match", Mantle.Json.Obj("exe", exe, "pids", burners.Select(b => (object)(double)b.Id).ToArray()), "set", Mantle.Json.Obj(set)),
      });
      var st = ((IEnumerable)r["status"]).Cast<IDictionary>().Single();
      Assert.AreEqual((double)burners.Length, Convert.ToDouble(st["applied"]), Mantle.Json.Write(r));
    }

    /// Percent of the whole machine the burners use together over some time.
    static double Share(Process[] burners, int ms) {
      double Cpu() { double t = 0; foreach (var b in burners) { b.Refresh(); t += b.TotalProcessorTime.TotalMilliseconds; } return t; }
      double a = Cpu(); var sw = Stopwatch.StartNew();
      Thread.Sleep(ms);
      return (Cpu() - a) / sw.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
    }

    static Throttle Of(Process p) {
      var t = new Throttle { Version = 1 };
      Assert.IsTrue(GetProcessInformation(p.Handle, PowerThrottling, ref t, Marshal.SizeOf<Throttle>()), "Windows did not say the throttling: " + Marshal.GetLastWin32Error());
      return t;
    }

    [TestMethod]
    public void A_real_process_stays_under_a_real_cap_and_efficiency_mode_reads_back_from_Windows() {
      if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) Assert.Inconclusive("SKIPPED: it burns the CPU, so it runs on the cloud runner only");
      string name = "mpburn-" + Guid.NewGuid().ToString("N").Substring(0, 8), dir = Path.Combine(Path.GetTempPath(), name), exe = name + ".exe";
      Directory.CreateDirectory(dir);
      File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(dir, exe));
      var burners = new List<Process>();
      try {
        // each keeps one core busy: together at least half the machine, well over the cap
        for (int i = 0; i < Math.Max(2, Environment.ProcessorCount / 2); i++)
          burners.Add(Process.Start(new ProcessStartInfo(Path.Combine(dir, exe), "/d /q /c \"for /l %i in (0,0,1) do @rem\"") { UseShellExecute = false, CreateNoWindow = true }));
        var all = burners.ToArray();
        Thread.Sleep(1000);
        double free = Share(all, 3000);
        Assert.IsTrue(free > 35, "the burners use only " + free.ToString("0.0") + " % without a cap, so a cap of 25 % proves nothing");

        Rule(exe, all, "cpuCap", 25);
        Thread.Sleep(500);
        double capped = Share(all, 6000);
        Shape.Note("inproc.txt", "apppower: " + free.ToString("0.0") + " % without a cap, " + capped.ToString("0.0") + " % under 25 %");
        Assert.IsTrue(capped <= 26.5, "a 25 % cap let " + capped.ToString("0.0") + " % through");
        Assert.IsTrue(capped > 5, "the burners stopped: " + capped.ToString("0.0") + " %");
        Assert.AreEqual(25.0, Convert.ToDouble(Call("apppower.read", "pid", all[0].Id)["jobCpuRate"]));

        Rule(exe, all, "eco", true);
        foreach (var b in all) {
          b.Refresh();
          Assert.AreEqual(ProcessPriorityClass.Idle, b.PriorityClass);
          var t = Of(b);
          Assert.AreEqual(ExecutionSpeed, t.Control & ExecutionSpeed, "Windows does not say the throttling was set");
          Assert.AreEqual(ExecutionSpeed, t.State & ExecutionSpeed, "Windows says the throttling is off");
        }
        var read = Call("apppower.read", "pid", all[0].Id);
        Assert.AreEqual(true, read["eco"]);
        Assert.AreEqual("low", read["priority"]);

        // taking the rule away gives everything back
        Call("apppower.rules", "rules", new object[0]);
        foreach (var b in all) {
          b.Refresh();
          Assert.AreEqual(ProcessPriorityClass.Normal, b.PriorityClass);
          Assert.AreEqual(0u, Of(b).Control & ExecutionSpeed, "the throttling was left behind");
        }
        double after = Share(all, 3000);
        Assert.IsTrue(after > 35, "the cap was left behind: " + after.ToString("0.0") + " %");
      }
      finally {
        InProcess.Run("apppower.rules", new Dictionary<string, object> { ["rules"] = new object[0] }, out _);
        foreach (var b in burners) { try { b.Kill(); b.WaitForExit(5000); } catch (Exception) { } b.Dispose(); }
        try { Directory.Delete(dir, true); } catch (Exception) { }
      }
    }
  }
}
