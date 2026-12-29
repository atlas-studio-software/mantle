// AppPowerLiveTests.cs - APW-080 (sidecar/test-apppower.js, lib/apppower.e2e.test.js): a real limit on a real process. The
// processes are the test's own: copies of cmd.exe in a new folder under %TEMP% that only count, ended with the test. The
// sidecar code runs passive, so it refuses every process that is not such a copy. Cloud runner only: it burns the CPU.
// One copy is started and starts the second itself, as a real program does: a program and everything it starts share ONE
// limit. (A program started twice gets the limit once per copy, as in old Mantle, so two separate copies prove nothing.)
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
        // the program and the child it starts each keep one core busy
        File.WriteAllText(Path.Combine(dir, "spin.cmd"), "@for /l %%i in (0,0,1) do @rem\r\n");
        File.WriteAllText(Path.Combine(dir, "both.cmd"), "@start \"\" /b .\\" + exe + " /d /q /c .\\spin.cmd\r\n@for /l %%i in (0,0,1) do @rem\r\n");
        var root = Process.Start(new ProcessStartInfo(Path.Combine(dir, exe), "/d /q /c .\\both.cmd") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
        burners.Add(root);
        for (int i = 0; i < 50 && burners.Count < 2; i++) {
          Thread.Sleep(100);
          burners.AddRange(Process.GetProcessesByName(name).Where(p => p.Id != root.Id));
        }
        Assert.AreEqual(2, burners.Count, "the program and the one child it starts");
        var all = burners.ToArray();
        // what each one has before the first rule: a runner's processes can start below normal, and this is what must come back
        var had = all.Select(b => { b.Refresh(); return b.PriorityClass; }).ToArray();
        Shape.Note("inproc.txt", "apppower: the burners start as " + string.Join(", ", had));
        foreach (var p in had) Assert.AreNotEqual(ProcessPriorityClass.Idle, p, "a burner starts idle already, so efficiency mode and its end would prove nothing");
        // well below ONE core, so neither one busy core nor a limit for each of the two would pass for it
        int cap = Math.Clamp((int)(100.0 / Environment.ProcessorCount / 2.5), 1, 10);
        Thread.Sleep(1000);
        double free = Share(all, 3000);
        Assert.IsTrue(free > 2.5 * cap, "the burners use only " + free.ToString("0.0") + " % without a cap, so a cap of " + cap + " % proves nothing");

        Rule(exe, all, "cpuCap", cap);
        Thread.Sleep(500);
        double capped = Share(all, 6000);
        Shape.Note("inproc.txt", "apppower: " + free.ToString("0.0") + " % without a cap, " + capped.ToString("0.0") + " % under " + cap + " %");
        Assert.IsTrue(capped <= cap * 1.15 + 0.5, "a " + cap + " % cap let " + capped.ToString("0.0") + " % through (" + free.ToString("0.0") + " % without it)");
        Assert.IsTrue(capped > cap * 0.3, "the burners stopped: " + capped.ToString("0.0") + " % under a cap of " + cap + " %");
        foreach (var b in all) Assert.AreEqual((double)cap, Convert.ToDouble(Call("apppower.read", "pid", b.Id)["jobCpuRate"]));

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
        for (int i = 0; i < all.Length; i++) {
          var b = all[i];
          b.Refresh();
          Assert.AreEqual(had[i], b.PriorityClass, "not the priority the process had before the first rule");
          Assert.AreEqual(0u, Of(b).Control & ExecutionSpeed, "the throttling was left behind");
        }
        double after = Share(all, 3000);
        Assert.IsTrue(after > 2.5 * cap, "the cap was left behind: " + after.ToString("0.0") + " %");
      }
      finally {
        InProcess.Run("apppower.rules", new Dictionary<string, object> { ["rules"] = new object[0] }, out _);
        burners.AddRange(Process.GetProcessesByName(name).Where(p => burners.All(b => b.Id != p.Id)).ToArray());
        foreach (var b in burners) { try { b.Kill(); b.WaitForExit(5000); } catch (Exception) { } b.Dispose(); }
        try { Directory.Delete(dir, true); } catch (Exception) { }
      }
    }
  }
}
