// AppPowerBurnerTests.cs - what App power really does to a program (the job, its limits, the priorities) and that all of it
// comes back, asked of Windows and not of the sidecar (sidecar/test-apppower.js). The program is the test's own: a copy of
// cmd.exe in a new folder under %TEMP% that waits for a line and starts waiting copies of itself, so it uses no CPU and opens
// no window. The sidecar code runs passive: it refuses every process that is not such a copy. Cloud runner only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class AppPowerBurnerTests {
    [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, Control, State; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessInformation(IntPtr h, int cls, ref Throttle info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr h, int cls, ref Throttle info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr h, int cls, ref uint info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessInformation(IntPtr h, int cls, ref uint info, int size);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenJobObjectW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr sa, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool inside);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int cls, byte[] info, int size, out int got);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int cls, byte[] info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    const int MemoryPriority = 0, PowerThrottling = 4, ProtectionLevel = 7;   // PROCESS_INFORMATION_CLASS
    const int UiRestrictions = 4, ExtendedLimit = 9, CpuRate = 15;             // JOBOBJECTINFOCLASS
    const uint JobMemory = 0x200, BreakawayOk = 0x800;

    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Power = typeof(Mantle.Json).Assembly.GetType("Mantle.AppPower", true);
    static object Field(string name) => Power.GetField(name, Any).GetValue(null);

    // ------------------------------------------------------------------------------------------------ the program

    sealed class Program : IDisposable {
      readonly string _dir;
      public readonly string Exe, Name;
      public readonly Process Root;
      readonly List<Process> _all = new List<Process>();

      public Program() {
        Name = "mpburn-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        Exe = Name + ".exe";
        _dir = Path.Combine(Path.GetTempPath(), Name);
        Directory.CreateDirectory(_dir);
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(_dir, Exe));
        File.WriteAllText(Path.Combine(_dir, "wait.cmd"), "@set /p x=<con\r\n");
        Root = Start();
        // Windows hands a new program the memory priority of the one that started it, and the cloud PC runs its tests at a low one.
        using (var me = Process.GetCurrentProcess()) Console.WriteLine("memory priority at the start: the program " + Memory(Root) + ", the tests " + Memory(me));
        uint normal = 5;
        Assert.IsTrue(SetProcessInformation(Root.Handle, MemoryPriority, ref normal, 4), "memory priority: " + Marshal.GetLastWin32Error());
      }

      /// Another copy, started by the test, as a person starts the program a second time.
      public Process Start() {
        var p = Process.Start(new ProcessStartInfo(Path.Combine(_dir, Exe), "/d /q /k") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _dir, RedirectStandardInput = true });
        _all.Add(p);
        return p;
      }

      /// A copy the program starts itself.
      public Process Child() {
        Root.StandardInput.WriteLine("start \"\" /b .\\" + Exe + " /d /q /c .\\wait.cmd");
        Root.StandardInput.Flush();
        for (int i = 0; i < 100; i++) {
          Thread.Sleep(50);
          var fresh = Process.GetProcessesByName(Name).FirstOrDefault(p => _all.All(a => a.Id != p.Id));
          if (fresh != null) { _all.Add(fresh); return fresh; }
        }
        throw new AssertFailedException("the program did not start its child");
      }

      public void Dispose() {
        InProcess.Run("apppower.rules", new Dictionary<string, object> { ["rules"] = new object[0] }, out _);
        foreach (var p in _all.Concat(Process.GetProcessesByName(Name))) { try { p.Kill(); p.WaitForExit(5000); } catch (Exception) { } p.Dispose(); }
        try { Directory.Delete(_dir, true); } catch (Exception) { }
      }
    }

    static void CloudOnly() {
      if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) Assert.Inconclusive("SKIPPED: it changes real (its own) processes, so it runs on the cloud runner only");
    }

    // ------------------------------------------------------------------------------------------------ the sidecar

    static IDictionary Call(string cmd, params object[] kv) {
      var req = (Dictionary<string, object>)Mantle.Json.Parse(Mantle.Json.Write(Mantle.Json.Obj(kv)));
      string err = InProcess.Run(cmd, req, out object result);
      Assert.IsNull(err, cmd + ": " + err);
      return (IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result));
    }

    /// The table of one rule. Answers its status line.
    static IDictionary Table(string key, Program app, params object[] set) =>
      ((IEnumerable)Call("apppower.rules", "rules", new object[] {
        Mantle.Json.Obj("key", key, "label", "burner", "match", Mantle.Json.Obj("exe", app.Exe), "set", Mantle.Json.Obj(set)),
      })["status"]).Cast<IDictionary>().Single();
    static void NoTable() => Call("apppower.rules", "rules", new object[0]);

    static void Applied(IDictionary status, int n, object shared) {
      string line = Mantle.Json.Write(status);
      Assert.AreEqual((double)n, status["applied"], line);
      Assert.AreEqual(0, ((IList)status["denied"]).Count, line);
      Assert.AreEqual(shared, status["shared"], line);
    }

    /// The sidecar ended and started again: nothing it knew is left and its handles are closed. The program runs on.
    static void Restart() {
      lock (Field("_gate")) {
        var jobs = (IDictionary)Field("_jobs");
        foreach (object j in jobs.Values) CloseHandle((IntPtr)j.GetType().GetField("H", Any).GetValue(j));
        jobs.Clear();
        ((IDictionary)Field("_touched")).Clear();
        ((IList)Field("_lastStatus")).Clear();
        var rules = Power.GetField("_rules", Any);
        rules.SetValue(null, Activator.CreateInstance(rules.FieldType));
        Power.GetField("_swept", Any).SetValue(null, false);
      }
    }

    // ------------------------------------------------------------------------------------------------ what Windows says

    /// "Local\Mantle.AppPower.<FNV-1a of the key, 8 hex digits>.<process id>"
    static string JobName(string key, int pid) {
      uint h = 2166136261;
      foreach (char c in key) h = unchecked((h ^ c) * 16777619);
      return "Local\\Mantle.AppPower." + h.ToString("x8") + "." + pid;
    }
    static bool Exists(string job) {
      IntPtr h = OpenJobObjectW(4 /* JOB_OBJECT_QUERY */, false, job);
      if (h == IntPtr.Zero) return false;
      CloseHandle(h);
      return true;
    }
    static byte[] Ask(IntPtr job, int cls, int size) {
      var b = new byte[size];
      Assert.IsTrue(QueryInformationJobObject(job, cls, b, size, out _), "Windows did not answer about the job: " + Marshal.GetLastWin32Error());
      return b;
    }
    /// The limits Windows holds for a job, and that exactly these processes are in it.
    static void Limits(string job, uint cpuFlags, uint cpuRate, uint flags, long memory, params Process[] inside) {
      IntPtr h = OpenJobObjectW(4, false, job);
      Assert.AreNotEqual(IntPtr.Zero, h, "the job " + job + " is not there: " + Marshal.GetLastWin32Error());
      try { Limits(h, cpuFlags, cpuRate, flags, memory, inside); } finally { CloseHandle(h); }
    }
    static void Limits(IntPtr h, uint cpuFlags, uint cpuRate, uint flags, long memory, params Process[] inside) {
      byte[] cpu = Ask(h, CpuRate, 8), ext = Ask(h, ExtendedLimit, 144);
      Assert.AreEqual(cpuFlags, BitConverter.ToUInt32(cpu, 0), "CPU rate flags");
      if (cpuFlags != 0) Assert.AreEqual(cpuRate, BitConverter.ToUInt32(cpu, 4), "CPU rate");
      Assert.AreEqual(flags, BitConverter.ToUInt32(ext, 16), "limit flags");   // the exact set: so never KILL_ON_JOB_CLOSE (0x2000)
      if (memory != 0) Assert.AreEqual(memory, BitConverter.ToInt64(ext, 120), "memory limit");
      Assert.AreEqual(0u, BitConverter.ToUInt32(Ask(h, UiRestrictions, 4), 0), "a limit on what the program may do on screen");
      foreach (var p in inside) {
        Assert.IsTrue(IsProcessInJob(p.Handle, h, out bool member), "IsProcessInJob: " + Marshal.GetLastWin32Error());
        Assert.IsTrue(member, "a process of the program is not in its job");
      }
    }
    static ProcessPriorityClass Priority(Process p) { p.Refresh(); return p.PriorityClass; }
    static uint Memory(Process p) {
      uint v = 0;
      Assert.IsTrue(GetProcessInformation(p.Handle, MemoryPriority, ref v, 4), "memory priority: " + Marshal.GetLastWin32Error());
      return v;
    }
    static (uint Control, uint State) Throttling(Process p) {
      var t = new Throttle { Version = 1 };
      Assert.IsTrue(GetProcessInformation(p.Handle, PowerThrottling, ref t, 12), "throttling: " + Marshal.GetLastWin32Error());
      return (t.Control & 1, t.State & 1);
    }

    // ------------------------------------------------------------------------------------------------ the limits

    [TestMethod]
    public void A_limit_is_one_job_for_the_whole_app_that_outlives_the_helper_and_is_lifted_again_APW_029_031_032_033_034_035_036_038() {
      CloudOnly();
      const long MB = 1048576;
      IntPtr strangers = IntPtr.Zero;
      using (var app = new Program())
      try {
        var child = app.Child();
        string job = JobName("burner", app.Root.Id);
        Applied(Table("burner", app, "cpuCap", 25), 2, true);
        Limits(job, 5, 2500, BreakawayOk, 0, app.Root, child);   // ENABLE | HARD_CAP, 25.00 % of the whole machine
        // a memory limit beside it, then alone: only the memory flag comes and goes
        Applied(Table("burner", app, "cpuCap", 25, "memCap", (double)(512 * MB)), 2, true);
        Limits(job, 5, 2500, BreakawayOk | JobMemory, 512 * MB, app.Root, child);
        var read = Call("apppower.read", "pid", child.Id);
        Assert.AreEqual(25.0, read["jobCpuRate"]);
        Assert.AreEqual((double)(512 * MB), read["jobMemLimit"]);
        Assert.AreEqual(false, read["jobExisted"]);
        Applied(Table("burner", app, "memCap", (double)(512 * MB)), 2, true);
        Limits(job, 0, 0, BreakawayOk | JobMemory, 512 * MB, app.Root, child);

        // the helper is gone, with every handle it had: the limit stays with its name, and a child started now is born in it
        Restart();
        var late = app.Child();
        Limits(job, 0, 0, BreakawayOk | JobMemory, 512 * MB, app.Root, child, late);

        // a new helper takes the same job over: raised, lowered and cleared, never a second one inside the first
        Applied(Table("burner", app, "cpuCap", 40), 3, true);
        Assert.AreEqual(true, Call("apppower.read", "pid", late.Id)["jobExisted"]);
        Limits(job, 5, 4000, BreakawayOk, 0, app.Root, child, late);
        Table("burner", app, "cpuCap", 10);
        Limits(job, 5, 1000, BreakawayOk, 0, app.Root, child, late);
        Applied(Table("burner", app, "memLow", true), 3, null);
        Limits(job, 0, 0, BreakawayOk, 0, app.Root, child, late);
        foreach (var p in new[] { child, late }) Assert.IsFalse(Exists(JobName("burner", p.Id)), "a job of its own inside the app's job");

        // no rule uses the job any more: its limits go and the helper lets go of it
        Table("burner", app, "cpuCap", 30);
        Limits(job, 5, 3000, BreakawayOk, 0, app.Root, child, late);
        NoTable();
        Limits(job, 0, 0, BreakawayOk, 0, app.Root, child, late);
        Assert.AreEqual(0, ((IDictionary)Field("_jobs")).Count, "the helper keeps a job nobody uses");

        // the helper ends with a limit on and its rule is gone when it is back: the first table lifts it. A job that is not a
        // test program's (here the test's own process names it) is left alone by a passive helper.
        Table("burner", app, "cpuCap", 30);
        string other = JobName("someone else", Process.GetCurrentProcess().Id);
        strangers = CreateJobObjectW(IntPtr.Zero, other);
        Assert.IsTrue(SetInformationJobObject(strangers, CpuRate, new byte[] { 5, 0, 0, 0, 0x88, 0x13, 0, 0 }, 8), "the other job got no limit");
        Restart();
        Limits(job, 5, 3000, BreakawayOk, 0, app.Root);
        NoTable();
        Limits(job, 0, 0, BreakawayOk, 0, app.Root, child, late);
        Limits(strangers, 5, 5000, 0, 0);
      } finally { if (strangers != IntPtr.Zero) CloseHandle(strangers); }
    }

    [TestMethod]
    public void A_child_already_in_a_job_of_its_own_gets_its_own_limit_and_the_status_says_so_APW_031() {
      CloudOnly();
      IntPtr sandbox = CreateJobObjectW(IntPtr.Zero, null);
      using (var app = new Program())
      try {
        var child = app.Child();
        Assert.IsTrue(AssignProcessToJobObject(sandbox, child.Handle), "the child did not go into the made-up sandbox: " + Marshal.GetLastWin32Error());
        Applied(Table("burner", app, "cpuCap", 20), 2, false);
        Limits(JobName("burner", app.Root.Id), 5, 2000, BreakawayOk, 0, app.Root);
        Limits(JobName("burner", child.Id), 5, 2000, BreakawayOk, 0, child);
        Assert.AreEqual(20.0, Call("apppower.read", "pid", child.Id)["jobCpuRate"]);
        NoTable();
        Limits(JobName("burner", child.Id), 0, 0, BreakawayOk, 0, child);
      } finally { CloseHandle(sandbox); }
    }

    // ------------------------------------------------------------------------------------------------ priorities

    [TestMethod]
    public void Everything_a_rule_sets_is_read_back_from_Windows_and_put_back_as_it_was_APW_025_028_037_040_068_070_074() {
      CloudOnly();
      using (var app = new Program()) {
        var child = app.Child();
        // what each had of its own before Mantle: not the defaults, so putting the defaults back would show
        app.Root.PriorityClass = ProcessPriorityClass.BelowNormal;
        child.PriorityClass = ProcessPriorityClass.AboveNormal;
        var never = new Throttle { Version = 1, Control = 1, State = 0 };   // "never slow me down"
        Assert.IsTrue(SetProcessInformation(app.Root.Handle, PowerThrottling, ref never, 12), "throttling: " + Marshal.GetLastWin32Error());
        var childHad = Throttling(child);
        Assert.AreEqual((1u, 0u), Throttling(app.Root));
        Assert.AreEqual(5u, Memory(app.Root));

        // graphics priority too: a program that never used the graphics card is not a failure
        Applied(Table("burner", app, "eco", true, "memLow", true, "gpuLow", true), 2, null);
        foreach (var p in new[] { app.Root, child }) {
          Assert.AreEqual(ProcessPriorityClass.Idle, Priority(p));
          Assert.AreEqual((1u, 1u), Throttling(p));
          Assert.AreEqual(2u, Memory(p));
        }
        var read = Call("apppower.read", "pid", app.Root.Id);
        app.Root.Refresh();
        Assert.AreEqual("low", read["priority"]);
        Assert.AreEqual(true, read["eco"]);
        Assert.AreEqual(2.0, read["memPriority"]);
        Assert.AreEqual((double)app.Root.SessionId, read["session"]);
        Assert.IsTrue((double)read["workingSet"] > 0);
        Assert.IsTrue(read["gpuPriority"] != null || read["gpuWhy"] != null, "nothing about the graphics priority, not even why");
        Assert.IsNull(read["jobCpuRate"]);
        Assert.IsNull(read["jobMemLimit"]);
        Assert.AreEqual("ok", read["access"]);
        var status = Call("apppower.status");
        Assert.AreEqual(1.0, status["rules"]);
        Applied(((IEnumerable)status["status"]).Cast<IDictionary>().Single(), 2, null);

        // the same table again changes nothing, and what was remembered is still what it was before Mantle
        Applied(Table("burner", app, "eco", true, "memLow", true, "gpuLow", true), 2, null);
        // another table replaces it whole: what the first rule set is gone, what the new one asks is there
        Applied(Table("another", app, "memLow", true), 2, null);
        Assert.AreEqual(ProcessPriorityClass.BelowNormal, Priority(app.Root));
        Assert.AreEqual(ProcessPriorityClass.AboveNormal, Priority(child));
        Assert.AreEqual((1u, 0u), Throttling(app.Root));
        Assert.AreEqual(childHad, Throttling(child));
        Assert.AreEqual(2u, Memory(app.Root));
        NoTable();
        Assert.AreEqual(5u, Memory(app.Root));
        Assert.AreEqual(5u, Memory(child));
        Assert.AreEqual(0.0, Call("apppower.status")["rules"]);

        // a program that changes its own priority afterwards keeps its choice
        Table("burner", app, "priority", "belownormal");
        Assert.AreEqual(ProcessPriorityClass.BelowNormal, Priority(child));
        child.PriorityClass = ProcessPriorityClass.High;
        NoTable();
        Assert.AreEqual(ProcessPriorityClass.High, Priority(child));

        // the helper ended with the rule on: what it finds then is its own work, so Windows' defaults come back, not "low"
        Table("burner", app, "eco", true, "memLow", true);
        Restart();
        Assert.AreEqual(ProcessPriorityClass.Idle, Priority(app.Root));
        Table("burner", app, "eco", true, "memLow", true);
        NoTable();
        foreach (var p in new[] { app.Root, child }) {
          Assert.AreEqual(ProcessPriorityClass.Normal, Priority(p));
          Assert.AreEqual(0u, Throttling(p).State);
          Assert.AreEqual(5u, Memory(p));
        }
      }
    }

    [TestMethod]
    public void A_copy_started_later_gets_the_rule_within_seconds_from_a_quiet_thread_that_sleeps_without_a_table_APW_069() {
      CloudOnly();
      using (var app = new Program()) {
        Applied(Table("burner", app, "eco", true), 1, null);
        var again = app.Start();
        var child = app.Child();
        double Count() => (double)((IEnumerable)Call("apppower.status")["status"]).Cast<IDictionary>().Single()["applied"];
        var sw = Stopwatch.StartNew();
        while (Count() != 3 && sw.ElapsedMilliseconds < 10000) Thread.Sleep(100);
        Assert.AreEqual(3.0, Count(), "the copies started later were not found");
        foreach (var p in new[] { again, child }) {
          Assert.AreEqual(ProcessPriorityClass.Idle, Priority(p));
          Assert.AreEqual((1u, 1u), Throttling(p));
        }
        var thread = (Thread)Field("_watcher");
        Assert.AreEqual("apppower-watch", thread.Name);
        Assert.AreEqual(ThreadPriority.BelowNormal, thread.Priority);
        Assert.IsTrue(thread.IsBackground);
        // every round makes a new answer, one each 2 s; without a table there is no round
        int Rounds(int ms) {
          int n = 0; object last = Field("_lastStatus");
          for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < ms; Thread.Sleep(20)) { object now = Field("_lastStatus"); if (!ReferenceEquals(now, last)) { n++; last = now; } }
          return n;
        }
        int rounds = Rounds(7000);
        Assert.IsTrue(rounds >= 2 && rounds <= 4, rounds + " rounds in 7 s");
        NoTable();
        Assert.AreEqual(0, Rounds(5000), "it looks at the processes with no table");
      }
    }

    // ------------------------------------------------------------------------------------------------ what may be touched

    [TestMethod]
    public void A_used_again_id_is_never_written_and_asking_whether_a_program_may_be_changed_leaves_nothing_behind_APW_018_071() {
      CloudOnly();
      using (var app = new Program()) {
        InProcess.Run("apppower.status", null, out _);   // passive, and who this is
        app.Root.PriorityClass = ProcessPriorityClass.Normal;
        long created = app.Root.StartTime.ToFileTimeUtc();
        object New(string type, params object[] kv) {
          var t = Power.GetNestedType(type, Any);
          object o = Activator.CreateInstance(t, true);
          for (int i = 0; i < kv.Length; i += 2) t.GetField((string)kv[i], Any).SetValue(o, kv[i + 1]);
          return o;
        }
        object rule = New("Rule", "Key", "burner", "Set", New("PSet", "Eco", true, "MemLow", true));
        string Apply(long run) => (string)Power.GetMethod("Apply", Any).Invoke(null, new[] { null, rule, New("Touch", "Pid", (uint)app.Root.Id, "Created", run, "Key", "burner") });
        Assert.AreEqual("gone", Apply(created - 10000000), "another run of the id was written to");
        Assert.AreEqual(ProcessPriorityClass.Normal, Priority(app.Root));
        Assert.AreEqual(5u, Memory(app.Root));
        Assert.IsNull(Apply(created));
        Assert.AreEqual(ProcessPriorityClass.Idle, Priority(app.Root), "the right run was not written to, so the check above proves nothing");
        app.Root.PriorityClass = ProcessPriorityClass.BelowNormal;

        object Classify() => Power.GetMethod("Classify", Any).Invoke(null, new object[] { (uint)app.Root.Id, app.Exe, Power.GetProperty("OwnSession", Any).GetValue(null) });
        Assert.AreEqual("ok", Classify());
        var me = Process.GetCurrentProcess();
        int before = me.HandleCount;
        for (int i = 0; i < 1000; i++) Classify();
        me.Refresh();
        Assert.IsTrue(me.HandleCount < before + 500, (me.HandleCount - before) + " handles left by 1000 looks");
        Assert.AreEqual(ProcessPriorityClass.BelowNormal, Priority(app.Root));
      }
    }

    /// Asked only, never changed: a process Windows itself protects, under a name the list of never-touched ones does not hold.
    [TestMethod]
    public void A_process_Windows_protects_is_protected_whatever_its_name_APW_016() {
      CloudOnly();
      InProcess.Run("apppower.status", null, out _);
      int seen = 0;
      foreach (string name in new[] { "csrss", "wininit", "services", "smss", "MsMpEng" })
        foreach (var p in Process.GetProcessesByName(name)) {
          IntPtr q = OpenProcess(0x1000 /* QUERY_LIMITED */, false, (uint)p.Id);
          if (q == IntPtr.Zero) continue;
          uint level = 0xFFFFFFFE;
          bool told = GetProcessInformation(q, ProtectionLevel, ref level, 4);
          CloseHandle(q);
          if (!told || level == 0xFFFFFFFE) continue;
          seen++;
          Assert.AreEqual("protected", Power.GetMethod("Classify", Any).Invoke(null, new object[] { (uint)p.Id, "made-up.exe", Power.GetProperty("OwnSession", Any).GetValue(null) }), name);
        }
      if (seen == 0) Assert.Inconclusive("SKIPPED: this Windows shows no protected process");
    }
  }
}
