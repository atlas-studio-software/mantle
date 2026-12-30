// QsWatch.cs - lane qs-watch-nodevice: the quick settings watch (sidecar/QuickSettings.cs WatchLoop) on a machine with
// no default playback device. The CI runner is one (every app log says "there is no playback device right now"), and
// so is a desktop with nothing plugged in or with audio turned off.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class QsWatch {
    static readonly Type Qs = typeof(Mantle.Json).Assembly.GetType("Mantle.QuickSettings", true);
    static object Field(string name) => Qs.GetField(name, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

    /// Run 20261202-131228-ebab98 (qs-dark): "quick settings: the watch stopped (InvalidOperationException: no default
    /// playback device ...)". The volume part's read throws, nothing catches it per part, and the whole watch thread
    /// ends, so Wi-Fi, Bluetooth and brightness (polled after volume) are never watched while the panel is open. One
    /// part that cannot be read must not stop the others: the watch keeps running and the volume part says why.
    [TestMethod]
    public void The_watch_keeps_running_when_there_is_no_playback_device() {
      string vol = InProcess.Run("volume", null, out _);
      if (vol == null)
        Assert.Inconclusive("this machine has a default playback device, so the no-device case cannot be set up here (the CI runner has none)");
      var on = new Dictionary<string, object> { { "on", true }, { "leaseMs", 60000.0 } };
      int before = (int)Field("_watchPasses");   // counted for the whole process, never reset
      string err = InProcess.Run("qswatch", on, out _);
      Assert.IsNull(err, "qswatch on failed: " + err);
      try {
        // Read the thread's own state: another qswatch call would start a NEW thread and clear the error. A third pass
        // has begun only when two passes over every part, volume included, have ended. That is under a second on an
        // idle PC; a busy one gets up to 15 s (the lease is longer, so only a fault can end the watch before that).
        var took = System.Diagnostics.Stopwatch.StartNew();
        Thread thread; string error; int passes;
        for (;;) {
          thread = (Thread)Field("_watchThread");
          error = (string)Field("_watchError");
          passes = (int)Field("_watchPasses") - before;
          if (passes > 2 || error != null || thread == null || !thread.IsAlive || took.ElapsedMilliseconds >= 15000) break;
          Thread.Sleep(25);
        }
        Assert.IsNull(error, "the watch stopped: " + error + " (volume read: " + vol + ")");
        Assert.IsTrue(thread != null && thread.IsAlive, "the watch thread is not running (passes " + passes + ")");
        Assert.IsTrue(passes > 2, "the watch began only " + passes + " pass(es) in " + took.ElapsedMilliseconds + " ms");
      } finally {
        InProcess.Run("qswatch", new Dictionary<string, object> { { "on", false } }, out _);
      }
    }

    static string Sig(string part, IDictionary v) =>
      (string)Qs.GetMethod("Signature", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { part, v });

    static void Poll(string part) {
      try { Qs.GetMethod("Poll", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { part }); }
      catch (TargetInvocationException tie) { throw tie.InnerException; }
    }

    /// Lane qs-volume-reason: Poll pushes (and logs) a part only when its Signature changes, and volume's Signature
    /// keyed only ok/level/muted. Two failed volume reads with different reasons signed the same
    /// ("ok=False|level=|muted=|"), so the second reason was never pushed or logged and the panel kept saying the
    /// first one. Every other part already keys "reason".
    [TestMethod]
    public void A_new_volume_failure_reason_signs_differently() {
      var a = Mantle.Json.Obj("ok", false, "reason", "the volume could not be read (InvalidOperationException: no default playback device)");
      var b = Mantle.Json.Obj("ok", false, "reason", "the volume could not be read (COMException: the audio service is not running)");
      string sa = Sig("volume", a), sb = Sig("volume", b);
      Assert.AreNotEqual(sa, sb, "a new volume failure reason has the same signature, so it is neither pushed nor logged: " + sa);
      Assert.AreEqual(sa, Sig("volume", Mantle.Json.Obj("ok", false, "reason", a["reason"])), "the same reason must sign the same (it is pushed once)");
    }

    /// The same through Poll itself, on a machine with no default playback device (the CI runner): a volume read
    /// that fails with reason A, then with reason B, is pushed twice. The warn log line sits on the same path, right
    /// before the push count, so two pushes are two log lines. The earlier read is stood in for by its signature,
    /// since the real read's reason cannot be chosen here.
    [TestMethod]
    public void A_volume_read_whose_failure_reason_changes_is_pushed_twice() {
      string vol = InProcess.Run("volume", null, out _);
      if (vol == null)
        Assert.Inconclusive("this machine has a default playback device, so a failing volume read cannot be set up here (the CI runner has none)");
      // no watch thread may poll alongside: the test above turns it off, and it leaves within one wait (<= 250 ms),
      // or later on a runner that is slow to give it a turn
      var took = System.Diagnostics.Stopwatch.StartNew();
      while (Field("_watchThread") != null && took.ElapsedMilliseconds < 15000) Thread.Sleep(25);
      Assert.IsNull(Field("_watchThread"), "a quick settings watch thread is still running after " + took.ElapsedMilliseconds + " ms, so the push count would race");
      var sig = (Dictionary<string, string>)Field("_sig");
      lock (sig) sig["volume"] = Sig("volume", Mantle.Json.Obj("ok", false, "reason", "the volume could not be read (an earlier reason)"));
      int before = (int)Field("_watchPushes");
      Poll("volume");                     // reason changes: earlier reason -> this machine's real one
      int afterFirst = (int)Field("_watchPushes");
      lock (sig) sig["volume"] = Sig("volume", Mantle.Json.Obj("ok", false, "reason", "the volume could not be read (another earlier reason)"));
      Poll("volume");                     // and changes again
      int afterSecond = (int)Field("_watchPushes");
      Poll("volume");                     // the same reason again: no push
      int afterThird = (int)Field("_watchPushes");
      Assert.AreEqual(2, afterSecond - before, "two changed failure reasons gave " + (afterSecond - before) + " push(es) (first poll: " +
                      (afterFirst - before) + "); the volume read said: " + vol);
      Assert.AreEqual(afterSecond, afterThird, "the same failure reason was pushed again");
    }
  }
}
