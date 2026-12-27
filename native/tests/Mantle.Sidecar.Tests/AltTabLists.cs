// AltTabLists.cs - the open Alt+Tab list's merge rules, the dead-hook verdict and the switch thread, asked the way
// sidecar/test-alttab-live.js, test-sidecar.js and test-alttab-thread.js ask them. The native app runs the same linked
// sidecar code, so these are the native rows' tests.
//
// Passive: no hook, no key, no real window. The switch lab is given a window that is already closed, so nothing is switched.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class AltTabLists {
    static IDictionary Call(string cmd, Dictionary<string, object> req) {
      object result;
      string err = InProcess.Run(cmd, req, out result);
      Assert.IsNull(err, cmd + ": " + err);
      return (IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result));
    }
    static double Num(object o) => Convert.ToDouble(o, CultureInfo.InvariantCulture);
    static List<object> L(params int[] v) => v.Select(x => (object)(double)x).ToList();

    // ---- the merge (SWI-104) ---------------------------------------------------------------------
    static IDictionary Merge(string name, int[] old, int[] fresh, int sel, int[] want, int wantSel, int pin = 0, int renamed = 0, int min = 0) {
      var req = new Dictionary<string, object> { ["op"] = "merge", ["old"] = L(old), ["fresh"] = L(fresh), ["sel"] = (double)sel };
      if (pin != 0) req["pin"] = (double)pin;
      if (renamed != 0) req["titles"] = new Dictionary<string, object> { [renamed.ToString(CultureInfo.InvariantCulture)] = "renamed" };
      if (min != 0) req["min"] = L(min);
      var r = Call("switcher.rehearse", req);
      CollectionAssert.AreEqual(want.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray(),
        ((IList)r["list"]).Cast<object>().Select(o => o.ToString()).ToArray(), name + ": list");
      Assert.AreEqual((double)wantSel, Num(r["sel"]), name + ": selection");
      return r;
    }
    static void Counts(IDictionary r, bool changed, int added, int removed) {
      Assert.AreEqual(changed, (bool)r["changed"], "changed");
      Assert.AreEqual((double)added, Num(r["added"]), "added");
      Assert.AreEqual((double)removed, Num(r["removed"]), "removed");
    }

    [TestMethod]
    public void Merge_PlacesAreKept_AndAReshuffleAloneIsNoUpdate() {
      Counts(Merge("nothing changed", new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, 1, new[] { 1, 2, 3 }, 1), false, 0, 0);
      Counts(Merge("most-recent order alone", new[] { 1, 2, 3 }, new[] { 2, 3, 1 }, 1, new[] { 1, 2, 3 }, 1), false, 0, 0);
      Counts(Merge("a new title", new[] { 1, 2 }, new[] { 1, 2 }, 0, new[] { 1, 2 }, 0, renamed: 2), true, 0, 0);
      Counts(Merge("a minimise", new[] { 1, 2 }, new[] { 1, 2 }, 1, new[] { 1, 2 }, 1, min: 2), true, 0, 0);
    }

    [TestMethod]
    public void Merge_TheSelectionStaysOnItsWindow_OrGoesToTheNeighbour() {
      Counts(Merge("another one closes", new[] { 1, 2, 3, 4 }, new[] { 1, 3, 4 }, 2, new[] { 1, 3, 4 }, 1), true, 0, 1);
      Merge("the selected one closes", new[] { 1, 2, 3, 4 }, new[] { 1, 3, 4 }, 1, new[] { 1, 3, 4 }, 1);
      Merge("the selected last one closes", new[] { 1, 2, 3 }, new[] { 1, 2 }, 2, new[] { 1, 2 }, 1);
      Merge("the selected and the next close", new[] { 1, 2, 3, 4 }, new[] { 1, 4 }, 1, new[] { 1, 4 }, 1);
      Counts(Merge("all close", new[] { 1, 2 }, new int[0], 1, new int[0], -1), true, 0, 2);
      Counts(Merge("from nothing", new int[0], new[] { 7 }, -1, new[] { 7 }, 0), true, 1, 0);
      Merge("one closes and one opens", new[] { 1, 2, 3 }, new[] { 1, 3, 9 }, 2, new[] { 1, 3, 9 }, 1);
    }

    [TestMethod]
    public void Merge_ANewWindowGoesAfterItsNeighbour_NeverBeforeTheOneAltTabCameFrom() {
      Counts(Merge("a new one in front", new[] { 1, 2, 3 }, new[] { 9, 1, 2, 3 }, 1, new[] { 1, 9, 2, 3 }, 2, pin: 1), true, 1, 0);
      Merge("no window to come back to", new[] { 1, 2, 3 }, new[] { 9, 1, 2, 3 }, 0, new[] { 9, 1, 2, 3 }, 1);
      Merge("in the middle", new[] { 1, 2, 3 }, new[] { 1, 2, 9, 3 }, 2, new[] { 1, 2, 9, 3 }, 3);
      Merge("at the end", new[] { 1, 2 }, new[] { 1, 2, 9 }, 1, new[] { 1, 2, 9 }, 1);
    }

    // ---- a hook Windows dropped (SWI-029, the verdict) ---------------------------------------------
    static string Verdict(int raw, int quiet, int heal) => (string)Call("hotkey", new Dictionary<string, object> {
      ["op"] = "hookhealth", ["raw"] = (double)raw, ["sinceHookMs"] = (double)quiet, ["sinceHealMs"] = (double)heal })["verdict"];

    [TestMethod]
    public void HookHealth_FourMissedKeysAndAQuietSecondAndAHalf_AtMostOnceIn15Seconds() {
      Assert.AreEqual("dead", Verdict(4, 1500, -1));
      Assert.AreEqual("alive", Verdict(3, 60000, -1), "three key events are not enough");
      Assert.AreEqual("alive", Verdict(50, 1499, -1), "the hook was called less than 1500 ms ago");
      Assert.AreEqual("wait", Verdict(4, 1500, 14999), "re-installed less than 15 s ago");
      Assert.AreEqual("dead", Verdict(4, 1500, 15000));
    }

    // ---- the switch is never on the hook's thread (SWI-041) -----------------------------------------
    static IDictionary Commit(int delay, int then = -1) => Call("switcher.lab", new Dictionary<string, object> {
      ["op"] = "commit", ["hwnd"] = "closed", ["delayMs"] = (double)delay, ["thenDelayMs"] = (double)then });

    static void NeverHeld(IDictionary r) {
      string all = Mantle.Json.Write(r);
      Assert.IsTrue((bool)r["finished"], "it answered: " + all);
      Assert.IsTrue(Num(r["commitMs"]) < 20, "the hook's thread was kept under 20 ms: " + all);
      Assert.AreEqual(0.0, Num(r["unanswered"]), "every ping was answered: " + all);
      Assert.IsTrue(Num(r["pingMaxMs"]) < 50, "every ping came back in 50 ms: " + all);
      Assert.AreEqual("closed", (string)((IDictionary)r["activated"])["cause"], all);
    }

    [TestMethod]
    public void ASwitchThatTakes900Ms_NeverHoldsTheHooksThread() {
      var r = Commit(900);
      NeverHeld(r);
      Assert.IsTrue(Num(((IDictionary)r["activated"])["ms"]) >= 900, "the switch really was that slow");
    }

    [TestMethod]
    public void TwoOverlappingSwitches_DoNotWaitForEachOther() {
      var r = Commit(900, 0);
      NeverHeld(r);
      Assert.AreEqual(2.0, Num(r["commits"]));
      Assert.IsTrue(Num(((IDictionary)r["then"])["ms"]) < 500, "the second one did not wait for the first: " + Mantle.Json.Write(r));
    }
  }
}
