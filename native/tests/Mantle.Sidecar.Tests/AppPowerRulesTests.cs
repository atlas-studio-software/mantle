// AppPowerRulesTests.cs - which processes App power may touch, decided over a made-up process list. Nothing real is opened or
// changed: the made-up ids carry their answer in the per-run cache before the rules look, and the two calls that go through the
// dispatcher are a dry run or a table that sets nothing. The graphics preference is written under Software\Mantle-test only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class AppPowerRulesTests {
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Power = typeof(Mantle.Json).Assembly.GetType("Mantle.AppPower", true);
    static readonly Type Prog = typeof(Mantle.Json).Assembly.GetType("Mantle.Program", true);
    const uint Base = 4000000001;   // no real process has such an id (Windows hands out multiples of 4)

    static object Get(object o, string field) => o.GetType().GetField(field, Any).GetValue(o);
    static object Static(string method, params object[] args) => Power.GetMethod(method, Any).Invoke(null, args);
    static uint Id(int n) => Base + (uint)n * 4;
    static uint OwnSession => (uint)Power.GetProperty("OwnSession", Any).GetValue(null);

    static object Info(uint pid, uint ppid, string name, long created = 100, uint? session = null) {
      var t = Power.GetNestedType("PInfo", Any);
      object p = Activator.CreateInstance(t, true);
      t.GetField("Pid").SetValue(p, pid); t.GetField("Ppid").SetValue(p, ppid); t.GetField("Name").SetValue(p, name);
      t.GetField("Created").SetValue(p, created); t.GetField("Session").SetValue(p, session ?? OwnSession);
      return p;
    }

    /// The answers of one run of a process, as if they had been looked up already.
    static object Known(object p, string access, string path = null) {
      object k = Static("KnownOf", Get(p, "Pid"), Get(p, "Created"), Get(p, "Name"));
      k.GetType().GetField("Access").SetValue(k, access);
      k.GetType().GetField("Path").SetValue(k, path);
      k.GetType().GetField("PathDone").SetValue(k, true);
      return k;
    }

    static List<object> Resolve(IEnumerable<object> all, bool forWrite, string exe, string path = null, uint[] pids = null) {
      var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(Power.GetNestedType("PInfo", Any)));
      foreach (object p in all) list.Add(p);
      var match = new Dictionary<string, object> { ["exe"] = exe };
      if (path != null) match["path"] = path;
      if (pids != null) match["pids"] = pids.Select(x => (object)(double)x).ToList();
      var args = new object[] { match, null };
      Assert.IsNull(Power.GetMethod("ParseMatch", Any).Invoke(null, args));
      return ((IEnumerable)Static("Resolve", args[1], Static("MakeTree", list), forWrite)).Cast<object>().ToList();
    }
    static string Pids(IEnumerable<object> hits) => string.Join(",", hits.Select(h => ((uint)Get(Get(h, "P"), "Pid") - Base) / 4));

    /// Program.OwnPid and ParentPid for the length of one test.
    static IDisposable Ids(int own, int parent) {
      FieldInfo o = Prog.GetField("OwnPid", Any), p = Prog.GetField("ParentPid", Any);
      _ = OwnSession;   // read once and kept, from the real id
      object wasO = o.GetValue(null), wasP = p.GetValue(null);
      o.SetValue(null, own); p.SetValue(null, parent);
      return new Undo(() => { o.SetValue(null, wasO); p.SetValue(null, wasP); });
    }
    sealed class Undo : IDisposable { readonly Action _a; public Undo(Action a) { _a = a; } public void Dispose() => _a(); }

    [TestInitialize]
    public void OwnIdFirst() { InProcess.Run("ping", null, out _); }   // sets Passive and the real own id

    [TestMethod]
    public void Windows_own_parts_Mantle_and_other_sessions_are_refused_without_being_opened_APW_013_015() {
      string Classify(uint pid, string name, uint session) => (string)Static("Classify", pid, name, session);
      foreach (string n in new[] { "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost",
        "dwm", "fontdrvhost", "audiodg", "MsMpEng", "NisSrv", "MpDefenderCoreService", "SecurityHealthService", "SgrmBroker",
        "Memory Compression", "Secure System", "explorer", "sihost", "ctfmon", "LogonUI", "Mantle.Sidecar" }) {
        Assert.AreEqual("protected", Classify(Id(1), n + ".exe", OwnSession), n);
        Assert.AreEqual("protected", Classify(Id(1), n.ToUpperInvariant(), OwnSession), n);
      }
      Assert.AreEqual("protected", Classify(4, "madeup.exe", OwnSession));
      using (Ids(700001, 700002)) {
        Assert.AreEqual("protected", Classify(700001, "madeup.exe", OwnSession));
        Assert.AreEqual("protected", Classify(700002, "madeup.exe", OwnSession));
      }
      Assert.AreEqual("system", Classify(Id(1), "madeup.exe", OwnSession + 1));
      // nobody has this id: an ordinary name in the own session gets as far as asking Windows, which says it is gone
      Assert.AreEqual("gone", Classify(Id(1), "madeup.exe", OwnSession));
    }

    [TestMethod]
    public void The_whole_tree_of_an_app_is_found_and_nothing_that_only_looks_like_it_APW_014_021_068_071() {
      object root = Info(Id(1), 0, "madeup.exe", 100), child = Info(Id(2), Id(1), "helper.exe", 200), deep = Info(Id(3), Id(2), "other.exe", 300);
      object host = Info(Id(4), Id(1), "conhost.exe", 200), under = Info(Id(5), Id(4), "shell.exe", 250);
      // names the app as its parent, but was there before it: the id was used again
      object older = Info(Id(6), Id(1), "older.exe", 50);
      object second = Info(Id(7), 0, "MadeUp.exe", 150), stranger = Info(Id(8), 0, "stranger.exe", 100);
      var all = new[] { deep, under, stranger, older, host, second, child, root };
      foreach (object p in all) Known(p, "ok");
      Known(root, "ok", @"C:\Made Up\madeup.exe"); Known(second, "ok", @"D:\Else\madeup.exe");

      var hits = Resolve(all, false, "madeup.exe");
      Assert.AreEqual("1,7,2,3", Pids(hits), "roots first, then by start");
      Assert.IsTrue(hits.All(h => Get(h, "Deny") == null));
      CollectionAssert.AreEqual(new[] { Id(1), Id(7), Id(1), Id(1) }, hits.Select(h => (uint)Get(h, "Root")).ToArray());
      Assert.AreEqual("1,2,3", Pids(Resolve(all, false, "madeup", @"c:\made up\MADEUP.exe")), "a path narrows it");
      Assert.AreEqual("7", Pids(Resolve(all, false, "madeup", null, new[] { Id(7), Id(8) })), "ids narrow it, and only within the name");

      // Mantle or its helper on the way up: that part of the tree is refused, the rest is not
      object app = Info(Id(11), 0, "madeup2.exe", 100), mantle = Info(700010, Id(11), "mantle-like.exe", 200), below = Info(Id(13), 700010, "tool.exe", 300), beside = Info(Id(14), Id(11), "tool.exe", 300);
      foreach (object p in new[] { app, mantle, below, beside }) Known(p, "ok");
      foreach (var (own, parent) in new[] { (700010, 0), (700011, 700010) })
        using (Ids(own, parent)) {
          var by = Resolve(new[] { app, mantle, below, beside }, false, "madeup2").ToDictionary(h => (uint)Get(Get(h, "P"), "Pid"), h => (string)Get(h, "Deny"));
          Assert.AreEqual("protected", by[700010]);
          Assert.AreEqual("protected", by[Id(13)]);
          Assert.IsNull(by[Id(11)]);
          Assert.IsNull(by[Id(14)]);
        }
    }

    [TestMethod]
    public void The_answer_is_kept_for_one_run_and_a_used_again_id_is_another_run_APW_018_071() {
      object p = Info(Id(21), 0, "madeup.exe", 100);
      Known(p, "ok");
      Assert.AreEqual("ok", Static("AccessOf", Id(21), 100L, "madeup.exe", OwnSession));
      Assert.AreEqual("gone", Static("AccessOf", Id(21), 101L, "madeup.exe", OwnSession), "a later run must be asked about again");
      // the last guard, on the test's own process and read only: another start time is another run
      var self = System.Diagnostics.Process.GetCurrentProcess();
      long born = self.StartTime.ToUniversalTime().ToFileTimeUtc();
      Assert.AreEqual(true, Static("SameRun", self.Handle, born));
      Assert.AreEqual(false, Static("SameRun", self.Handle, born + 1));
    }

    static object Self() {
      var args = new object[] { null };
      foreach (object p in (IEnumerable)Power.GetMethod("Snap", Any).Invoke(null, args)) if ((uint)Get(p, "Pid") == (uint)Environment.ProcessId) return p;
      Assert.Fail("the test's own process is not in the list: " + args[0]);
      return null;
    }
    static string RulesCall(bool dry, out object result, params string[] keys) {
      string exe = (string)Get(Self(), "Name");
      var rules = keys.Select(k => (object)Mantle.Json.Obj("key", k, "label", "made up", "match", Mantle.Json.Obj("exe", exe, "pids", new object[] { (double)Environment.ProcessId }), "set", Mantle.Json.Obj())).ToArray();
      var req = (Dictionary<string, object>)Mantle.Json.Parse(Mantle.Json.Write(Mantle.Json.Obj("rules", rules, "dryRun", dry)));
      string err = InProcess.Run("apppower.rules", req, out result);
      result = err == null ? Mantle.Json.Parse(Mantle.Json.Write(result)) : null;
      return err;
    }

    [TestMethod]
    public void An_unreadable_process_counts_as_an_error_and_the_first_rule_keeps_it_APW_019_072() {
      object k = Known(Self(), "unknown");
      try {
        Assert.IsNull(RulesCall(true, out object r, "first", "second"));
        Assert.AreEqual(true, ((IDictionary)r)["dryRun"]);
        var st = ((IEnumerable)((IDictionary)r)["status"]).Cast<IDictionary>().ToArray();
        Assert.AreEqual("first,second", string.Join(",", st.Select(s => s["key"])));
        var said = ((IEnumerable)st[0]["denied"]).Cast<IDictionary>().Single(d => (string)d["access"] == "error");
        Assert.AreEqual(1.0, Convert.ToDouble(said["n"]));
        Assert.AreEqual(0, ((IList)st[1]["denied"]).Count, "a process of an earlier rule was counted again");
        Assert.AreEqual(0.0, Convert.ToDouble(st[1]["applied"]));
      } finally { k.GetType().GetField("Access").SetValue(k, null); }
    }

    [TestMethod]
    public void A_test_helper_writes_to_nothing_but_the_test_burner_APW_076() {
      bool Burner(string path) { object p = Info(Id(31), 0, "madeup.exe"); Known(p, "ok", path); return (bool)Static("IsTestTarget", p); }
      string temp = Path.GetTempPath();
      Assert.IsTrue(Burner(Path.Combine(temp, "x", "mpburn-1.exe")));
      Assert.IsFalse(Burner(Path.Combine(temp, "x", "madeup.exe")));
      Assert.IsFalse(Burner(@"C:\Made Up\mpburn-1.exe"));
      Assert.IsFalse(Burner(null));
      string was = Environment.GetEnvironmentVariable("MANTLE_APPPOWER_TEST_EXE");
      try {
        Environment.SetEnvironmentVariable("MANTLE_APPPOWER_TEST_EXE", "madeup.exe");
        Assert.IsTrue(Burner(Path.Combine(temp, "x", "MadeUp.exe")));
        Assert.IsFalse(Burner(@"C:\Made Up\madeup.exe"));
      } finally { Environment.SetEnvironmentVariable("MANTLE_APPPOWER_TEST_EXE", was); }

      // a table that would reach the test's own process, which is no burner. It sets nothing, so even a broken guard writes nothing.
      object k = Known(Self(), "ok");
      try {
        using (Ids(700001, 0)) {
          Dictionary<string, object> Req(bool dry) => (Dictionary<string, object>)Mantle.Json.Parse(Mantle.Json.Write(Mantle.Json.Obj("dryRun", dry, "rules",
            new object[] { Mantle.Json.Obj("key", "k", "match", Mantle.Json.Obj("exe", (string)Get(Self(), "Name"), "pids", new object[] { (double)Environment.ProcessId }), "set", Mantle.Json.Obj()) })));
          string Go(bool dry) { var a = new object[] { Req(dry), null }; return (string)Power.GetMethod("RulesCmd", Any).Invoke(null, a); }
          StringAssert.Contains(Go(false), "not the test burner");
          Assert.IsNull(Go(true), "a dry run answers");
        }
      } finally { k.GetType().GetField("Access").SetValue(k, null); }
    }

    [TestMethod]
    public void The_graphics_choice_keeps_what_else_Windows_wrote_there_and_a_test_stays_under_its_own_key_APW_043_077() {
      const string app = @"C:\Made Up\madeup.exe", Var = "MANTLE_APPPOWER_TEST_REGROOT";
      string sub = @"Software\Mantle-test\gpu-" + Guid.NewGuid().ToString("N"), was = Environment.GetEnvironmentVariable(Var);
      string Go(string pref, out string before) {
        string err = InProcess.Run("apppower.gpupref", new Dictionary<string, object> { ["path"] = app, ["pref"] = pref }, out object r);
        before = err == null ? (string)((IDictionary)Mantle.Json.Parse(Mantle.Json.Write(r)))["before"] : null;
        return err;
      }
      object Now() { using (var k = Registry.CurrentUser.OpenSubKey(sub)) return k.GetValue(app); }
      try {
        // no test key: refused. "default" of an app nobody has would change nothing even if it were not
        Environment.SetEnvironmentVariable(Var, null);
        Assert.IsNotNull(Go("default", out _));
        foreach (string bad in new[] { @"HKCU\Software\Microsoft\Mantle-test", @"HKCU\Software\Mantle-test", @"HKCU\Software\Mantle-test\..\x" }) {
          Environment.SetEnvironmentVariable(Var, bad);
          StringAssert.Contains(Go("default", out _), "must be a key under", bad);
        }
        Environment.SetEnvironmentVariable(Var, @"HKCU\" + sub);
        string before;
        Assert.IsNull(Go("saving", out before)); Assert.AreEqual("default", before); Assert.AreEqual("GpuPreference=1;", Now());
        Assert.IsNull(Go("performance", out before)); Assert.AreEqual("saving", before); Assert.AreEqual("GpuPreference=2;", Now());
        Assert.IsNull(Go("default", out before)); Assert.AreEqual("performance", before); Assert.IsNull(Now(), "nothing else was in it, so the value goes");
        using (var k = Registry.CurrentUser.OpenSubKey(sub, true)) k.SetValue(app, "SwapEffectUpgradeEnable=1;GpuPreference=2;");
        Assert.IsNull(Go("saving", out _)); Assert.AreEqual("SwapEffectUpgradeEnable=1;GpuPreference=1;", Now());
        Assert.IsNull(Go("default", out _)); Assert.AreEqual("SwapEffectUpgradeEnable=1;", Now());
      } finally {
        Environment.SetEnvironmentVariable(Var, was);
        Registry.CurrentUser.DeleteSubKeyTree(sub, false);
      }
    }
  }
}
