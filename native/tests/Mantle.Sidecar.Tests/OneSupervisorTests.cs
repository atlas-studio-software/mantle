// OneSupervisorTests.cs - one supervisor per Mantle folder: who gets the lock, who leaves, who waits. The real one is asked with a
// scratch folder of the test's own, so its lock, its files and its log are all in there and no running Mantle can be met.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class OneSupervisorTests {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    const int Held = 0, Duplicate = 1, MainGone = 2, Main = 424242;
    static readonly Type Sup = typeof(Mantle.Json).Assembly.GetType("Mantle.Supervisor", true);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateEventW(IntPtr sec, bool manual, bool set, string name);
    [DllImport("kernel32.dll")] static extern bool SetEvent(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    string _dir; IntPtr _main; object[] _was;
    static readonly string[] Kept = { "_dir", "_mainLog", "_me", "_mutex", "_haveMutex", "_lock" };

    static void Set(string f, object v) { Sup.GetField(f, Hidden).SetValue(null, v); }
    static object Get(string f) { return Sup.GetField(f, Hidden).GetValue(null); }
    static object Ask(string m, params object[] a) { return Sup.GetMethod(m, Hidden).Invoke(null, a); }

    [TestInitialize]
    public void Open() {
      _was = Kept.Select(Get).ToArray();
      _dir = Path.Combine(Path.GetTempPath(), "mantle-one-supervisor", Guid.NewGuid().ToString("N").Substring(0, 12));
      Directory.CreateDirectory(_dir);
      Set("_dir", _dir); Set("_mainLog", null); Set("_me", 1); Set("_mutex", null); Set("_haveMutex", false); Set("_lock", null);
      _main = CreateEventW(IntPtr.Zero, true, false, null);   // stands for Mantle's process: signalled = it has ended
    }

    [TestCleanup]
    public void Close() {
      LetGo();
      for (int i = 0; i < Kept.Length; i++) Set(Kept[i], _was[i]);
      CloseHandle(_main);
      try { Directory.Delete(_dir, true); } catch (Exception) { }
    }
    static void LetGo() {
      ((IDisposable)Get("_lock"))?.Dispose(); Set("_lock", null);
      var m = (Mutex)Get("_mutex");
      if (m != null) { if ((bool)Get("_haveMutex")) try { m.ReleaseMutex(); } catch (ApplicationException) { } m.Dispose(); }
      Set("_mutex", null); Set("_haveMutex", false);
    }

    /// The folder's lock in another supervisor's hands, until it is told to finish.
    sealed class Another : IDisposable {
      readonly ManualResetEventSlim _go = new ManualResetEventSlim(), _has = new ManualResetEventSlim(); readonly Thread _t;
      public Another(string name) {
        _t = new Thread(() => { using (var m = new Mutex(false, name)) { m.WaitOne(); _has.Set(); _go.Wait(); m.ReleaseMutex(); } }) { IsBackground = true };
        _t.Start(); Assert.IsTrue(_has.Wait(5000));
      }
      public void Dispose() { _go.Set(); _t.Join(5000); }
    }
    static string Name() { return (string)Ask("MutexName"); }
    int Take() { return (int)Ask("TakeMutex", Main, _main); }
    void Says(int supervisorPid, int watching) {
      File.WriteAllText(Path.Combine(_dir, "supervisor-state.json"), Mantle.Json.Write(Mantle.Json.Obj("v", 1, "supervisorPid", supervisorPid,
        "watching", watching, "at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));
    }

    /// SC-102
    [TestMethod]
    public void However_the_folder_is_spelt_it_has_one_lock_and_another_folder_has_its_own() {
      string name = Name();
      StringAssert.Matches(name, new System.Text.RegularExpressions.Regex(@"^Local\\Mantle\.Supervisor\.[0-9a-f]{24}$"));
      foreach (string spelt in new[] { _dir + "\\", _dir.ToUpperInvariant(), _dir.Replace('\\', '/'), _dir + "\\x\\..", _dir + "\\.\\" }) {
        Set("_dir", spelt); Assert.AreEqual(name, Name());
      }
      Set("_dir", _dir + "2"); Assert.AreNotEqual(name, Name());
      Set("_dir", _dir);
    }

    /// SC-102
    [TestMethod]
    public void The_first_holds_the_lock_and_its_file_for_as_long_as_it_lives() {
      Assert.AreEqual(Held, Take());
      string f = Path.Combine(_dir, "supervisor.lock");
      Assert.ThrowsException<IOException>(() => { using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { } }, "Mantle's own look finds it held");
      bool free = true;
      var t = new Thread(() => { using (var m = new Mutex(false, Name())) if (free = m.WaitOne(0)) m.ReleaseMutex(); }); t.Start(); t.Join();
      Assert.IsFalse(free);
      LetGo();
      using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
    }

    /// SC-102
    [TestMethod]
    public void A_second_one_for_the_same_Mantle_leaves_at_once_and_says_who_watches() {
      using (new Another(Name())) {
        Says(Environment.ProcessId, Main);
        Assert.AreEqual(Environment.ProcessId, Ask("HolderFor", Main)); Assert.AreEqual(0, Ask("HolderFor", Main + 1));
        Assert.AreEqual(Duplicate, Take());
        Assert.IsFalse((bool)Get("_haveMutex"));
        StringAssert.Contains(File.ReadAllText(Path.Combine(_dir, "supervisor.log")), "supervisor pid " + Environment.ProcessId + " already watches Mantle's main process " + Main);
      }
      Assert.AreEqual(0, Ask("HolderFor", Main), "a state file left behind by one that is gone is nobody");
    }

    /// SC-102
    [TestMethod]
    public void One_that_finishes_for_an_older_Mantle_is_waited_for() {
      var older = new Another(Name());
      Says(Environment.ProcessId, Main - 1);
      using (var done = new ManualResetEventSlim()) {
        // the lock belongs to the thread that takes it, so the waiting is done here and the finishing from the side
        string log = Path.Combine(_dir, "supervisor.log");
        bool waited = false;
        var side = Task.Run(() => {
          waited = SpinWait.SpinUntil(() => File.Exists(log) && !done.IsSet, 5000);
          older.Dispose();
        });
        int got = Take(); done.Set(); side.Wait();
        Assert.IsTrue(waited, "it did not wait"); Assert.AreEqual(Held, got);
        StringAssert.Contains(File.ReadAllText(log), "it waits for that one to finish before it watches main " + Main);
      }
    }

    /// SC-102
    [TestMethod]
    public void A_Mantle_that_ends_during_the_wait_is_still_seen_to() {
      using (new Another(Name())) {
        Says(Environment.ProcessId, Main - 1);
        SetEvent(_main);
        var clock = Stopwatch.StartNew();
        Assert.AreEqual(MainGone, Take());
        Assert.IsTrue(clock.ElapsedMilliseconds < 3000);
      }
      Assert.IsTrue((bool)Ask("TryMutexNow"), "the lock is taken later, once it is free");
    }
  }
}
