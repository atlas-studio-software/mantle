// UnfoldVerbsTests.cs (lane n-unfold) - the sidecar half of the unfold as the native feature calls it: the verbs and
// their lane, what `unfold.state` tells, and the events a passive sidecar can be asked to push. Nothing here starts a
// watch, so no power or input signal of this PC is read.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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
      var field = Sidecar.GetType("Mantle.Program", true).GetField("_out", BindingFlags.NonPublic | BindingFlags.Static);
      Assert.IsNotNull(field, "Mantle.Program._out was not found");
      var was = field.GetValue(null);
      var mem = new MemoryStream();
      try {
        field.SetValue(null, new StreamWriter(mem, new UTF8Encoding(false)));
        object result;
        string err = InProcess.Run(cmd, req, out result);
        Assert.IsNull(err, err);
        answer = (IDictionary)result;
      } finally { field.SetValue(null, was); }
      return Encoding.UTF8.GetString(mem.ToArray()).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(l => (IDictionary)Mantle.Json.Parse(l)).Where(e => "unfold".Equals(e["ev"])).ToList();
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
  }
}
