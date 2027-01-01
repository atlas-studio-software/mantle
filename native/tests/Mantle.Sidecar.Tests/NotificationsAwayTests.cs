// NotificationsAwayTests.cs - while the PC is locked or dark the helper looks for new notifications every 2 s instead of every
// 100 ms (native-edits.xml). What arrives meanwhile must be in the list at the unlock, and in use the look stays quick.
//
// The lock is made up: the helper's own hidden window gets the message Windows sends at a lock. The PC is never locked. The
// other half, a screen that is off, cannot be made up this way (its message carries a pointer into the helper's own memory).
// It posts ten or so made-up notifications, so it runs on the throwaway cloud PC only.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class NotificationsAwayTests {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    const uint SessionChange = 0x02B1;
    const int Lock = 7, Unlock = 8;
    const string From = @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe";

    static IntPtr WatchWindow(int pid) {
      IntPtr found = IntPtr.Zero;
      var until = Stopwatch.StartNew();
      while (found == IntPtr.Zero && until.ElapsedMilliseconds < 5000) {
        EnumWindows(delegate (IntPtr h, IntPtr l) {
          GetWindowThreadProcessId(h, out uint p);
          var s = new StringBuilder(80);
          if (p == pid && GetWindowTextW(h, s, 80) > 0 && s.ToString() == "Mantle topbar stats watch") found = h;
          return found == IntPtr.Zero;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) Thread.Sleep(50);
      }
      return found;
    }

    static void Toast(ToastNotifier n, string name) {
      var x = new XmlDocument();
      x.LoadXml("<toast><visual><binding template='ToastGeneric'><text>" + name + "</text></binding></visual></toast>");
      n.Show(new ToastNotification(x) { Tag = name, SuppressPopup = true });
    }

    static bool IsChange(string l) => l.Contains("\"ev\":\"notifications\"");

    /// A notification is posted; how long until the helper says its list changed (-1: not within 8 s).
    static long Seen(RoleProc h, ToastNotifier n, string name, Action then = null) {
      while (h.Until(IsChange, 20) != null) { }
      var sw = Stopwatch.StartNew();
      Toast(n, name);
      then?.Invoke();
      return h.Until(IsChange, 8000) == null ? -1 : sw.ElapsedMilliseconds;
    }

    [TestMethod]
    public void A_toast_while_locked_is_in_the_list_at_the_unlock_and_in_use_the_look_stays_quick() {
      if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) Assert.Inconclusive("SKIPPED: it posts notifications, so it runs on the cloud runner only");
      string exe = Environment.GetEnvironmentVariable("MANTLE_SIDECAR_NET_EXE");
      if (string.IsNullOrEmpty(exe)) Assert.Inconclusive("MANTLE_SIDECAR_NET_EXE is not set (check.ps1 sets it)");
      var notifier = ToastNotificationManager.CreateToastNotifier(From);
      var h = new RoleProc(exe, "--passive --parent-pid=" + Environment.ProcessId);
      try {
        Assert.IsNotNull(h.Until(l => l.Contains("\"ev\":\"ready\""), 20000), "the helper never said ready");
        h.Say("{\"id\":1,\"cmd\":\"notifications\",\"op\":\"watch\",\"on\":true}");
        string watch = h.Until(l => l.Contains("\"id\":1,"), 20000);
        Assert.IsNotNull(watch, "the watch was not answered");
        using var doc = JsonDocument.Parse(watch);
        Assert.IsTrue(doc.RootElement.GetProperty("ok").GetBoolean(), watch);
        var r = doc.RootElement.GetProperty("result");
        if (!r.GetProperty("ok").GetBoolean() || r.GetProperty("pollMs").GetInt32() != 100)
          Assert.Inconclusive("this Windows does not let the helper read notifications the quick way: " + watch);
        bool told = r.GetProperty("changes").GetString() == "event";   // Windows tells it: then the look's pace decides nothing
        IntPtr w = WatchWindow(h.P.Id);
        Assert.AreNotEqual(IntPtr.Zero, w, "the window that hears of a lock is not there");

        Seen(h, notifier, "made-up-first");                            // the first one loads code
        // Each is posted right after a look, so its wait is one whole pace.
        long use1 = Seen(h, notifier, "made-up-use-1"), use2 = Seen(h, notifier, "made-up-use-2"), use3 = Seen(h, notifier, "made-up-use-3");
        PostMessageW(w, SessionChange, (IntPtr)Lock, IntPtr.Zero);
        Seen(h, notifier, "made-up-locked-1");
        long locked = Seen(h, notifier, "made-up-locked-2");
        long atUnlock = Seen(h, notifier, "made-up-locked-3", delegate { Thread.Sleep(300); PostMessageW(w, SessionChange, (IntPtr)Unlock, IntPtr.Zero); });
        h.Say("{\"id\":2,\"cmd\":\"notifications\"}");
        string list = h.Until(l => l.Contains("\"id\":2,"), 20000);
        long back1 = Seen(h, notifier, "made-up-back-1"), back2 = Seen(h, notifier, "made-up-back-2");
        string line = "notifications seen after, ms: in use " + use1 + ", " + use2 + ", " + use3 + "; locked " + locked + "; locked, then unlocked 300 ms later " +
          atUnlock + "; in use again " + back1 + ", " + back2 + (told ? " (Windows tells of changes here)" : " (looks only)");
        Shape.Note("notifications-away.txt", line);
        Console.WriteLine(line);

        foreach (long ms in new[] { use1, use2, use3, back1, back2 }) Assert.IsTrue(ms >= 0 && ms < 1500, line);
        if (!told) Assert.IsTrue(locked > 1000 && locked < 5000, "the lock did not slow the look, so this proves nothing: " + line);
        Assert.IsTrue(atUnlock >= 0 && atUnlock < 1500, line);
        Assert.IsNotNull(list, "the list was not answered");
        foreach (string name in new[] { "made-up-locked-1", "made-up-locked-2", "made-up-locked-3" }) StringAssert.Contains(list, name);
      } finally {
        h.Say("{\"id\":3,\"cmd\":\"quit\"}");
        h.End(8000);
        try { ToastNotificationManager.History.Clear(From); } catch (Exception) { /* the cloud PC is thrown away */ }
      }
    }
  }
}
