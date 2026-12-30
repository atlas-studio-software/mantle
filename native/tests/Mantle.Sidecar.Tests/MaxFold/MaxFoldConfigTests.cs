// MaxFoldConfigTests.cs (lane n-prove-capture) - what maxfold.config makes of its numbers: the values it takes when none are
// sent and the limits it holds them to. Only the reading: maxfold.config itself starts the real window hook, so it is never sent.
using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.MaxFold {
  [TestClass]
  public class MaxFoldConfigTests {
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Fold = typeof(Mantle.Json).Assembly.GetType("Mantle.MaxFold", true);

    static object Read(params object[] sent) {
      var req = new Dictionary<string, object>();
      for (int i = 0; i < sent.Length; i += 2) req[(string)sent[i]] = sent[i + 1] is int n ? (double)n : sent[i + 1];   // as the JSON parser gives numbers
      return Fold.GetMethod("ParseCfg", Any).Invoke(null, new object[] { req });
    }

    static object Get(object cfg, string field) => cfg.GetType().GetField(field, Any).GetValue(cfg);

    static void Holds(string sent, string field, object none, object low, object least, object high, object most) {
      Assert.AreEqual(none, Get(Read(), field), sent + " when it is not sent");
      Assert.AreEqual(least, Get(Read(sent, low), field), sent + " below its least");
      Assert.AreEqual(most, Get(Read(sent, high), field), sent + " above its most");
      Assert.AreEqual(least, Get(Read(sent, least), field), sent + " at its least");
      Assert.AreEqual(most, Get(Read(sent, most), field), sent + " at its most");
    }

    [TestMethod]
    public void Every_number_has_a_value_of_its_own_and_two_limits_MAXF_038() {
      Holds("ms", "Ms", 240, 59, 60, 2001, 2000);
      Holds("blurFrac", "BlurFrac", 0.012, -0.001, 0.0, 0.028, 0.027);
      Holds("darkCap", "DarkCap", 0.32, -0.1, 0.0, 1.1, 1.0);
      Holds("baseMix", "BaseMix", 0.0, -0.1, 0.0, 1.1, 1.0);
      Holds("innerDark", "InnerDark", 0.0, -0.1, 0.0, 1.1, 1.0);
      Holds("strips", "Strips", 24, 0, 1, 33, 32);
      Holds("holdMs", "HoldMs", 300, -1, 0, 1501, 1500);
    }

    [TestMethod]
    public void The_cover_is_left_unless_it_says_right_and_a_curve_that_is_no_curve_is_not_used_MAXF_038() {
      Assert.AreEqual(true, Get(Read(), "CoverLeft"));
      Assert.AreEqual(true, Get(Read("cover", "up"), "CoverLeft"));
      Assert.AreEqual(false, Get(Read("cover", "Right"), "CoverLeft"));
      Assert.AreEqual(false, Get(Read(), "Invisible"));
      Assert.AreEqual(true, Get(Read("invisible", true), "Invisible"));

      Assert.IsNull(Get(Read("curve", new List<object> { 1.0 }), "Curve"), "one point");
      Assert.IsNull(Get(Read("curve", new List<object> { 0.0, "x", 1.0 }), "Curve"), "a word in it");
      CollectionAssert.AreEqual(new[] { 0.0, 0.4, 1.0 }, (double[])Get(Read("curve", new List<object> { 0.0, 0.4, 1.0 }), "Curve"));
      Assert.AreEqual(255, Get(Read("tint", new Dictionary<string, object> { { "r", 300.0 }, { "g", 1.0 }, { "b", -5.0 } }), "TintR"));
    }
  }
}
