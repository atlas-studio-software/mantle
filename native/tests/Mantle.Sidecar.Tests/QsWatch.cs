// QsWatch.cs - lane qs-watch-nodevice: the quick settings watch (sidecar/QuickSettings.cs WatchLoop) on a machine with
// no default playback device. The CI runner is one (every app log says "there is no playback device right now"), and
// so is a desktop with nothing plugged in or with audio turned off.
using System;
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
      var on = new Dictionary<string, object> { { "on", true }, { "leaseMs", 5000.0 } };
      string err = InProcess.Run("qswatch", on, out _);
      Assert.IsNull(err, "qswatch on failed: " + err);
      try {
        // nightlight and power are polled every 250 ms, so 1.5 s is several passes over every part
        Thread.Sleep(1500);
        // read the thread's own state: another qswatch call would start a NEW thread and clear the error
        var thread = (Thread)Field("_watchThread");
        var error = (string)Field("_watchError");
        int passes = (int)Field("_watchPasses");
        Assert.IsNull(error, "the watch stopped: " + error + " (volume read: " + vol + ")");
        Assert.IsTrue(thread != null && thread.IsAlive, "the watch thread is not running (passes " + passes + ")");
        Assert.IsTrue(passes > 1, "the watch made only " + passes + " pass(es) in 1.5 s");
      } finally {
        InProcess.Run("qswatch", new Dictionary<string, object> { { "on", false } }, out _);
      }
    }
  }
}
