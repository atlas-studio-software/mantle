// DisplayDecideTests.cs (lane n-prove-setw) - where screens may stand and what the night light's stored bytes become: the
// sysdisplay.decide cases of sidecar/test-sysdisplay.js. Made-up facts in, an answer out: no screen and no setting is touched.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Settings {
  [TestClass]
  public class DisplayDecideTests {
    static Dictionary<string, object> O(params object[] kv) {
      var d = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1] is int n ? (double)n : kv[i + 1];   // as the JSON parser gives numbers
      return d;
    }
    static IDictionary Decide(params object[] kv) {
      object result;
      string err = InProcess.Run("sysdisplay.decide", O(kv), out result);
      Assert.IsNull(err, err);
      return (IDictionary)result;
    }
    static object At(object o, params object[] path) {
      foreach (var p in path) o = p is int i ? ((IEnumerable)o).Cast<object>().ElementAt(i) : ((IDictionary)o)[p];
      return o;
    }
    static int Num(object o, params object[] path) { return Convert.ToInt32(At(o, path), CultureInfo.InvariantCulture); }

    // ---- where the screens stand -----------------------------------------------------------------------------------------
    static IDictionary Arrange(params object[] positions) {
      return Decide("what", "arrange", "positions", new List<object>(positions), "displays", new List<object> {
        O("display", "A", "device", @"\\.\DISPLAY1", "x", 0, "y", 0, "width", 1920, "height", 1080, "primary", true),
        O("display", "B", "device", @"\\.\DISPLAY2", "x", 1920, "y", 0, "width", 1280, "height", 1024) });
    }
    static object P(string display, int x, int y) { return O("display", display, "x", x, "y", y); }

    [TestMethod]
    public void A_screen_beside_another_is_saved_for_each_and_applied_once_with_the_old_places_to_go_back_to() {
      var r = Arrange(P("B", -1280, 56));
      Assert.AreEqual(true, r["ok"], Convert.ToString(r["reason"])); Assert.AreEqual(true, r["changed"]);
      Assert.AreEqual(-1280, Num(r, "layout", 1, "x")); Assert.AreEqual(56, Num(r, "layout", 1, "y"));
      Assert.AreEqual(3, ((IEnumerable)r["writes"]).Cast<object>().Count());
      for (int i = 0; i < 2; i++) { var flags = Flags(At(r, "writes", i, "flags")); StringAssert.Contains(flags, "CDS_UPDATEREGISTRY"); StringAssert.Contains(flags, "CDS_NORESET"); }
      Assert.AreEqual("cds.apply", At(r, "writes", 2, "step"));
      Assert.AreEqual(1920, Num(r, "revert", 1, "x")); Assert.AreEqual(0, Num(r, "revert", 1, "y"));
    }
    static string Flags(object f) { return f is string s ? s : string.Join(" ", ((IEnumerable)f).Cast<object>()); }

    [TestMethod]
    public void A_gap_a_corner_an_overlap_and_a_screen_named_twice_are_refused_in_words() {
      Refused("touch another along an edge", P("B", 1920, 1080));
      Refused("touch another along an edge", P("B", 1950, 0));
      Refused("overlap", P("B", 1000, 0));
      Refused("named twice", P("B", -1280, 0), P("B", 1920, 0));
    }
    static void Refused(string why, params object[] positions) {
      var r = Arrange(positions);
      Assert.AreNotEqual(true, r["ok"], why); StringAssert.Contains(Convert.ToString(r["reason"]), why);
    }

    [TestMethod]
    public void The_main_screen_goes_back_to_the_corner_and_the_rest_with_it() {
      var r = Arrange(P("A", 100, 100), P("B", 2020, 100));
      Assert.AreEqual(true, r["ok"], Convert.ToString(r["reason"])); Assert.AreEqual(false, r["changed"]);
      Assert.AreEqual(0, Num(r, "layout", 0, "x")); Assert.AreEqual(0, Num(r, "layout", 0, "y")); Assert.AreEqual(1920, Num(r, "layout", 1, "x"));
    }

    // ---- the night light's stored bytes ----------------------------------------------------------------------------------
    const string Measured = "434201000a0201002a06d9e5ebcf062a2b0e15" + "43420100ca140e1500ca1e0e0700ca3200ca3c0000000000";
    const int Now = 1790000000;
    static string Varint(long n) {
      string s = "";
      for (; n >= 0x80; n >>= 7) s += ((n & 0x7f) | 0x80).ToString("x2");
      return s + n.ToString("x2");
    }
    static string Blob(long secs, string inner) {
      inner = "43420100" + inner;
      return "434201000a0201002a06" + Varint(secs) + "2a2b0e" + Varint(inner.Length / 2) + inner + "000000";
    }
    static IDictionary Night(int now, params object[] set) { return Decide("what", "night", "bytes", Measured, "now", now, "set", O(set)); }

    [TestMethod]
    public void The_measured_night_light_reads_as_its_hours_with_no_schedule() {
      var r = Decide("what", "night", "bytes", Measured);
      Assert.AreEqual(true, r["ok"]); Assert.AreEqual("measured", r["layout"]); Assert.AreEqual(true, r["roundTrip"]);
      Assert.AreEqual("21:00", At(r, "from", "text")); Assert.AreEqual("07:00", At(r, "to", "text")); Assert.AreEqual("off", At(r, "schedule", "value"));
      Assert.IsNull(At(r, "strength", "percent"));
    }

    [TestMethod]
    public void New_hours_are_the_same_bytes_as_built_here_and_the_same_hours_change_nothing() {
      var r = Night(Now, "from", "20:00", "to", "06:00");
      Assert.IsNull(r["refuse"]); Assert.AreEqual(Blob(Now, "ca140e1400ca1e0e0600ca3200ca3c0000"), r["next"]);
      Assert.AreEqual("20:00", At(r, "nextParsed", "from", "text")); Assert.AreEqual("06:00", At(r, "nextParsed", "to", "text"));
      Assert.AreEqual(Blob(1778053850, "ca140e1400ca1e0e0700ca3200ca3c0000"), Night(1000000000, "from", "20:00")["next"], "a clock that is behind still moves the stamp on");
      r = Night(1000000000, "from", "21:00");
      Assert.AreEqual(false, r["changed"]); Assert.IsNull(r["next"]); Assert.IsNull(r["refuse"]);
    }

    [TestMethod]
    public void What_was_never_measured_is_refused_with_its_reason_and_nothing_is_written() {
      foreach (var (set, why) in new[] { (O("strength", 40), "strength is not stored"), (O("schedule", "sunset"), "not measured here"), (O("to", "00:00"), "midnight") }) {
        var r = Decide("what", "night", "bytes", Measured, "now", Now, "set", set);
        StringAssert.Contains(Convert.ToString(r["refuse"]), why); Assert.IsNull(r["next"], why);
      }
      var f = Decide("what", "night", "now", Now, "set", O("to", "08:00"), "bytes",
        Blob(1778053849, "0201" + "ca140e152e1e00" + "ca1e0e0700" + "cf28" + Varint(6000) + "ca3200ca3c0000"));
      Assert.AreEqual("unmeasured", f["layout"]); Assert.AreEqual("hours", At(f, "schedule", "value")); Assert.AreEqual("21:30", At(f, "from", "text"));
      Assert.AreEqual(3000, Num(f, "strength", "kelvin")); Assert.AreEqual(66, Num(f, "strength", "percent"));
      Assert.IsInstanceOfType(f["refuse"], typeof(string)); Assert.IsNull(f["next"]);
      foreach (string bytes in new[] { Measured.Substring(0, 40) + "ff" + Measured.Substring(42), "434201" }) {
        var r = Decide("what", "night", "bytes", bytes);
        Assert.AreEqual(false, r["ok"]); Assert.IsFalse(string.IsNullOrEmpty(Convert.ToString(r["reason"])));
      }
    }
  }
}
