// UnfoldVerbsTests.cs (lane n-unfold) - the sidecar half of the unfold as the native feature calls it: the verbs and
// their lane, what `unfold.state` tells, and the events a passive sidecar can be asked to push. Nothing here starts a
// watch, so no power or input signal of this PC is read.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Unfold {
  [TestClass]
  public class UnfoldVerbsTests {
    static readonly Assembly Sidecar = typeof(Mantle.Json).Assembly;

    static Dictionary<string, object> Req(params object[] pairs) {
      var r = new Dictionary<string, object>();
      for (int i = 0; i < pairs.Length; i += 2) r[(string)pairs[i]] = pairs[i + 1];
      return r;
    }

    /// Runs one command and gives back what it pushed: the lines the sidecar would have written.
    static List<IDictionary> Pushed(string cmd, Dictionary<string, object> req, out IDictionary answer) {
      IDictionary got = null;
      var events = During(() => {
        object result;
        string err = InProcess.Run(cmd, req, out result);
        Assert.IsNull(err, err);
        got = (IDictionary)result;
      });
      answer = got;
      return events;
    }

    /// The unfold events the sidecar would have written while this ran.
    static List<IDictionary> During(Action run) {
      return Lines(run).Where(e => "unfold".Equals(e["ev"])).ToList();
    }

    static List<IDictionary> Lines(Action run) {
      var field = Sidecar.GetType("Mantle.Program", true).GetField("_out", BindingFlags.NonPublic | BindingFlags.Static);
      Assert.IsNotNull(field, "Mantle.Program._out was not found");
      var was = field.GetValue(null);
      var mem = new MemoryStream();
      try {
        field.SetValue(null, new StreamWriter(mem, new UTF8Encoding(false)));
        run();
      } finally { field.SetValue(null, was); }
      return Encoding.UTF8.GetString(mem.ToArray()).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(l => (IDictionary)Mantle.Json.Parse(l)).ToList();
    }

    static IDictionary Simulated(string what, params object[] more) {
      var req = Req(more);
      req["what"] = what;
      IDictionary answer;
      var events = Pushed("unfold.simulate", req, out answer);
      Assert.AreEqual(what, answer["simulated"]);
      Assert.AreEqual(1, events.Count, what + ": one event");
      Assert.AreEqual(what, events[0]["what"]);
      Assert.AreEqual(true, events[0]["simulated"]);
      return events[0];
    }

    static IDictionary State() {
      object result;
      Assert.IsNull(InProcess.Run("unfold.state", null, out result));
      return (IDictionary)result;
    }

    static void Refused(string words, string cmd, params object[] req) {
      object result;
      Assert.AreEqual(words, InProcess.Run(cmd, Req(req), out result));
    }

    [TestMethod] // UNF-111
    public void The_verbs_are_registered_and_all_run_on_the_ui_lane() {
      object result;
      Assert.IsNull(InProcess.Run("ping", null, out result));
      var have = (IList)((IDictionary)((IDictionary)result)["features"])["commands"];
      var lane = Sidecar.GetType("Mantle.Lanes", true).GetMethod("For", BindingFlags.Public | BindingFlags.Static, null,
        new[] { typeof(string), typeof(Dictionary<string, object>) }, null);
      foreach (var v in new[] { "unfold.watch", "unfold.input", "unfold.state", "unfold.simulate" }) {
        Assert.IsTrue(have.Contains(v), v + " is not registered");
        Assert.AreEqual("ui", lane.Invoke(null, new object[] { v, new Dictionary<string, object>() }), v);
      }
    }

    [TestMethod] // UNF-109
    public void The_state_names_the_watch_the_display_the_lid_and_the_input_watch() {
      Simulated("display", "state", "off");
      Simulated("lid", "open", false);
      var s = State();
      CollectionAssert.AreEquivalent(new[] { "watching", "display", "lid", "registered", "reason", "input" }, s.Keys.Cast<string>().ToArray());
      Assert.AreEqual(false, s["watching"]);
      Assert.AreEqual("off", s["display"]);
      Assert.AreEqual("closed", s["lid"]);
      Assert.AreEqual(0, ((ICollection)s["registered"]).Count);
      var input = (IDictionary)s["input"];
      Assert.AreEqual(false, input["on"]);
      Assert.IsNull(input["token"]);
      Assert.IsNull(input["sinceMs"]);
      Simulated("lid", "open", true);
      Assert.AreEqual("open", State()["lid"]);
    }

    [TestMethod] // UNF-110
    public void Simulate_pushes_what_the_native_feature_listens_to() {
      foreach (var st in new[] { "off", "dim", "on" }) {
        var e = Simulated("display", "state", st);
        Assert.AreEqual(st, e["state"]);
        Assert.AreEqual(false, e["initial"]);
      }
      Assert.AreEqual(false, Simulated("lid", "open", false)["open"]);
      Assert.AreEqual(true, Simulated("lid", "open", true)["open"]);
      Simulated("suspend");
      Simulated("resume");
      var input = Simulated("input", "token", 7.0);   // as the JSON parser gives numbers
      Assert.AreEqual(7, Convert.ToInt32(input["token"]));
      Assert.AreEqual(0, Convert.ToInt32(input["afterMs"]));
    }

    [TestMethod] // UNF-110
    public void What_it_cannot_do_is_said_in_plain_words() {
      Refused("unfold.simulate needs what: display, lid, input, suspend or resume", "unfold.simulate", "what", "nothing");
      Refused("unfold.simulate display needs state: on, off or dim", "unfold.simulate", "what", "display", "state", "blue");
      Refused("unfold.simulate lid needs open: true or false", "unfold.simulate", "what", "lid");
      Refused("unfold.simulate input needs a token (no input watch is running)", "unfold.simulate", "what", "input");
      Refused("unfold.watch needs on: true or false", "unfold.watch");
      Refused("unfold.input needs on: true or false", "unfold.input");
    }

    // ------------------------------------------------------- what Windows' messages turn into
    // The window's own handler is called with made-up messages. The watch window is an object without a handle, so
    // nothing is registered with Windows, and no lid, screen or key of this PC is read.

    static readonly Type Watcher = Sidecar.GetType("Mantle.Unfold", true);
    static readonly Guid DisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47"), LidState = new Guid("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");
    const long Suspend = 0x0004, ResumeByAPerson = 0x0007, ResumeAutomatic = 0x0012, PowerSetting = 0x8013;

    static FieldInfo Field(string name) {
      var f = Watcher.GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
      Assert.IsNotNull(f, "Mantle.Unfold." + name + " was not found");
      return f;
    }

    static object Call(string name, params object[] args) {
      var m = Watcher.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
      Assert.IsNotNull(m, "Mantle.Unfold." + name + " was not found");
      return m.Invoke(null, args);
    }

    static void Forget() {
      foreach (var n in new[] { "_display", "_lid", "_lastPower", "_reason", "_win" }) Field(n).SetValue(null, null);
      Field("_displaySeen").SetValue(null, false);
      Field("_lidSeen").SetValue(null, false);
      ((IList)Field("_registered").GetValue(null)).Clear();
      ((IList)Field("_regs").GetValue(null)).Clear();
    }

    /// As if the watch had just begun, on a window that was never made.
    static void Watching(Action body) {
      Forget();
      var win = RuntimeHelpers.GetUninitializedObject(Watcher.GetNestedType("WatchWindow", BindingFlags.NonPublic));
      GC.SuppressFinalize(win);
      try {
        Field("_win").SetValue(null, win);
        body();
      } finally { Forget(); }
    }

    static List<IDictionary> Told(long what) { return During(() => Call("OnBroadcast", what, IntPtr.Zero)); }

    /// One POWERBROADCAST_SETTING: which setting, how long its data is, the data.
    static List<IDictionary> Told(Guid setting, int value) {
      var block = Marshal.AllocHGlobal(24);
      try {
        Marshal.Copy(setting.ToByteArray(), 0, block, 16);
        Marshal.WriteInt32(block, 16, 4);
        Marshal.WriteInt32(block, 20, value);
        return During(() => Call("OnBroadcast", PowerSetting, block));
      } finally { Marshal.FreeHGlobal(block); }
    }

    static IDictionary One(List<IDictionary> events) {
      Assert.AreEqual(1, events.Count);
      // Never more than this: no name, no title, no key.
      foreach (string key in events[0].Keys)
        CollectionAssert.Contains(new[] { "ev", "what", "state", "open", "initial", "token", "afterMs", "why" }, key);
      return events[0];
    }

    [TestMethod] // UNF-105
    public void The_first_word_about_the_screen_is_the_state_it_was_in_and_only_a_change_is_told_after_it() {
      Watching(() => {
        var e = One(Told(DisplayState, 1));
        Assert.AreEqual("display", e["what"]);
        Assert.AreEqual("on", e["state"]);
        Assert.AreEqual(true, e["initial"]);
        Assert.AreEqual(0, Told(DisplayState, 1).Count, "the same state again");
        foreach (var next in new[] { new KeyValuePair<int, string>(2, "dim"), new KeyValuePair<int, string>(0, "off"), new KeyValuePair<int, string>(1, "on") }) {
          e = One(Told(DisplayState, next.Key));
          Assert.AreEqual(next.Value, e["state"]);
          Assert.AreEqual(false, e["initial"]);
        }
        Assert.AreEqual(0, Told(DisplayState, 7).Count, "a state nobody knows");
        Assert.AreEqual("on", State()["display"]);
        Assert.AreEqual(0, Told(Guid.NewGuid(), 0).Count, "some other setting");
      });
      Assert.AreEqual(0, Told(DisplayState, 0).Count, "nothing watches any more");
    }

    [TestMethod] // UNF-105, UNF-106
    public void The_lid_is_told_when_it_moves_and_the_two_resumes_of_one_waking_are_one() {
      Watching(() => {
        var e = One(Told(LidState, 1));
        Assert.AreEqual("lid", e["what"]);
        Assert.AreEqual(true, e["open"]);
        Assert.AreEqual(true, e["initial"]);
        Assert.AreEqual(0, Told(LidState, 1).Count);
        e = One(Told(LidState, 0));
        Assert.AreEqual(false, e["open"]);
        Assert.AreEqual(false, e["initial"]);
        Assert.AreEqual("closed", State()["lid"]);

        for (int night = 0; night < 2; night++) {
          Assert.AreEqual("suspend", One(Told(Suspend))["what"]);
          Assert.AreEqual("resume", One(Told(ResumeAutomatic))["what"]);
          Assert.AreEqual(0, Told(ResumeByAPerson).Count, "the second word about the same waking");
        }
        Assert.AreEqual("suspend", One(Told(Suspend))["what"]);
        Assert.AreEqual("resume", One(Told(ResumeByAPerson))["what"], "either of the two will do");
      });
    }

    /// One tick of an input watch that began this long ago; the last input is, or is not, the one it began with.
    static List<IDictionary> Tick(int token, int agoMs, int maxMs, bool newInput, bool replaced, out bool still) {
      var type = Watcher.GetNestedType("InputWatch", BindingFlags.NonPublic);
      var w = Activator.CreateInstance(type, true);
      Action<string, object> set = (n, v) => type.GetField(n).SetValue(w, v);
      var last = new object[] { 0u, 0 };
      Assert.AreEqual(true, Call("LastInput", last));
      set("Token", token); set("StartTick", unchecked(Environment.TickCount - agoMs)); set("MaxMs", maxMs); set("PollMs", 16);
      set("Baseline", newInput ? unchecked((uint)last[0] - 1000u) : (uint)last[0]);
      set("Timer", new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite));
      try {
        Field("_in").SetValue(null, replaced ? Activator.CreateInstance(type, true) : w);
        var events = During(() => { Call("InputTick", w); Call("InputTick", w); });
        still = ReferenceEquals(Field("_in").GetValue(null), w);
        return events;
      } finally { Field("_in").SetValue(null, null); }
    }

    [TestMethod] // UNF-108, UNF-111
    public void The_input_watch_says_one_thing_once_and_a_replaced_one_nothing() {
      bool still;
      var e = One(Tick(4, 300, 60000, true, false, out still));
      Assert.AreEqual("input", e["what"]);
      Assert.AreEqual(4, Convert.ToInt32(e["token"]));
      Assert.IsTrue(Convert.ToInt32(e["afterMs"]) >= 0);
      Assert.IsFalse(still, "it ended itself");
      Assert.AreEqual(0, Tick(5, 300, 60000, true, true, out still).Count, "another watch took its place");
      // Nothing pressed for as long as it may take: it ends and says so. A key at this very moment is another try.
      for (int tries = 0; tries < 20; tries++) {
        e = One(Tick(6, 400, 300, false, false, out still));
        if ("inputEnd".Equals(e["what"])) break;
        Thread.Sleep(20);
      }
      Assert.AreEqual("inputEnd", e["what"]);
      Assert.AreEqual("timeout", e["why"]);
      Assert.AreEqual(6, Convert.ToInt32(e["token"]));
      Assert.IsFalse(still);
    }

    [TestMethod] // UNF-108
    public void Too_quick_and_too_short_an_input_watch_is_held_to_its_limits_and_off_ends_it() {
      IDictionary answer;
      try {
        // A long watch at the slowest pace: what is judged is the answer, not this PC's keys.
        Pushed("unfold.input", Req("on", true, "token", 9.0, "pollMs", 100000.0, "maxMs", 1e8), out answer);
        Assert.AreEqual(250, Convert.ToInt32(answer["pollMs"]));
        Assert.AreEqual(1800000, Convert.ToInt32(answer["maxMs"]));
        Pushed("unfold.input", Req("on", true, "token", 10.0), out answer);
        Assert.AreEqual(16, Convert.ToInt32(answer["pollMs"]), "not said how often");
        Assert.AreEqual(5000, Convert.ToInt32(answer["maxMs"]), "not said how long");
      } finally { Pushed("unfold.input", Req("on", false), out answer); }
      Assert.AreEqual(false, answer["watching"]);
      Assert.AreEqual(8, Call("Clamp", 1, 8, 250));
      Assert.AreEqual(50, Call("Clamp", 1, 50, 1800000));
      Assert.AreEqual(false, ((IDictionary)State()["input"])["on"]);
    }
  }
}
