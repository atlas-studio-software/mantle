// MaxFoldDecideTests.cs (lane n-unfold) - when the maximize fold plays and what it says when it does not: every
// maxfold.decide case of sidecar/test-maxfold.js. Pure facts in, an answer out: no window, no hook, no overlay.
using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.MaxFold {
  [TestClass]
  public class MaxFoldDecideTests {
    const string TestRun = "a test run only animates its own test windows";

    static IDictionary Decide(params object[] over) {
      var f = new Dictionary<string, object> {
        { "armed", true }, { "passive", false }, { "harness", false }, { "mantle", false },
        { "w", 1200.0 }, { "h", 800.0 }, { "action", "maximize" }, { "winAnim", true },
      };
      for (int i = 0; i < over.Length; i += 2) f[(string)over[i]] = over[i + 1] is int n ? (double)n : over[i + 1];   // as the JSON parser gives numbers
      object result;
      string err = InProcess.Run("maxfold.decide", new Dictionary<string, object> { { "facts", f } }, out result);
      Assert.IsNull(err, err);
      return (IDictionary)result;
    }

    static void Skips(string reason, params object[] over) {
      var d = Decide(over);
      Assert.AreEqual(false, d["play"], reason);
      Assert.AreEqual(reason, d["reason"]);
    }

    static void Plays(string mode, params object[] over) {
      var d = Decide(over);
      Assert.AreEqual(true, d["play"], Convert.ToString(d["reason"]));
      Assert.AreEqual(mode, d["mode"]);
    }

    [TestMethod]
    public void It_plays_in_full_or_as_the_plain_fade_when_motion_is_reduced() {
      Plays("full");
      Plays("reduced", "reduced", true);
    }

    [TestMethod]
    public void Off_comes_first_and_a_test_run_only_animates_its_own_windows() {
      Skips("switched off", "armed", false, "tool", true);
      Skips(TestRun, "passive", true, "mantle", true);
      Skips(TestRun, "passive", true, "invisible", true);
      Plays("full", "passive", true, "harness", true, "invisible", true);
      Plays("full", "passive", true, "harness", true, "mantle", true);
    }

    [TestMethod]
    public void Mantles_own_invisible_and_full_screen_windows_are_left_alone() {
      Skips("one of Mantle's own windows", "mantle", true, "fullScreenApp", true);
      Skips("the window is invisible", "invisible", true, "fullScreenApp", true);
      Skips("a full-screen app or game is running", "fullScreenApp", true, "fullScreenWindow", true);
      Skips("the window is full screen", "fullScreenWindow", true, "tool", true);
    }

    [TestMethod]
    public void Tool_dragged_small_and_hidden_windows_are_left_alone() {
      Skips("a tool window", "tool", true, "w", 10);
      Skips("a tool window", "child", true);
      Skips("the window is being dragged", "dragging", true, "w", 10);
      Skips("too small to animate", "w", 239);
      Skips("too small to animate", "h", 159, "cloaked", true);
      Skips("the window is hidden or on another desktop", "cloaked", true, "affinity", 1);
    }

    [TestMethod]
    public void An_app_that_hides_from_capture_or_will_not_be_drawn_is_left_alone() {
      Skips("the app hides itself from screen capture", "affinity", 17);
      Skips("Windows would not let Mantle draw the window (0x80070057)", "thumbHr", -2147024809);
    }

    [TestMethod]
    public void A_restore_windows_animates_itself_is_never_doubled() {
      Skips("Windows animates this restore itself", "action", "restore", "thumbHr", -2147024809);
      Plays("full", "action", "restore", "flagged", true);
      Plays("full", "action", "restore", "winAnim", false);
    }

    [TestMethod]
    public void With_everything_wrong_the_reasons_come_in_one_fixed_order_MAXF_031() {
      var f = new Dictionary<string, object> {
        { "armed", false }, { "passive", true }, { "harness", false }, { "mantle", true }, { "invisible", true },
        { "fullScreenApp", true }, { "fullScreenWindow", true }, { "tool", true }, { "dragging", true }, { "w", 10 },
        { "cloaked", true }, { "affinity", 1 }, { "action", "restore" }, { "winAnim", true }, { "flagged", false }, { "thumbHr", -2147024809 },
      };
      // one reason, then the one fact that takes it away
      var steps = new (string Reason, string Fact, object Fine)[] {
        ("switched off", "armed", true), (TestRun, "passive", false), ("one of Mantle's own windows", "mantle", false),
        ("the window is invisible", "invisible", false), ("a full-screen app or game is running", "fullScreenApp", false),
        ("the window is full screen", "fullScreenWindow", false), ("a tool window", "tool", false),
        ("the window is being dragged", "dragging", false), ("too small to animate", "w", 1200),
        ("the window is hidden or on another desktop", "cloaked", false), ("the app hides itself from screen capture", "affinity", 0),
        ("Windows animates this restore itself", "flagged", true), ("Windows would not let Mantle draw the window (0x80070057)", "thumbHr", 0),
      };
      object[] Flat() { var l = new List<object>(); foreach (var kv in f) { l.Add(kv.Key); l.Add(kv.Value); } return l.ToArray(); }
      foreach (var s in steps) { Skips(s.Reason, Flat()); f[s.Fact] = s.Fine; }
      Plays("full", Flat());
    }

    [TestMethod]
    public void The_verbs_the_native_feature_calls_are_registered() {
      object result;
      Assert.IsNull(InProcess.Run("ping", null, out result));
      var have = (IList)((IDictionary)((IDictionary)result)["features"])["commands"];
      foreach (var v in new[] { "maxfold.config", "maxfold.state", "maxfold.decide" }) Assert.IsTrue(have.Contains(v), v + " is not registered");
    }
  }
}
