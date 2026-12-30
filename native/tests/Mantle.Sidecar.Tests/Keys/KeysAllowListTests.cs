// KeysAllowListTests.cs (lane n-helper) - the `keys` command of native's helper: six names (native-edits.xml adds win+v and
// win+p to sidecar/Keys.cs), nothing else, and never in a passive run. PKG-048.
//
// Nothing here presses a key: the list is looked up, Program.Run runs passive, and the hook's machine gets made-up lines.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.KeyNames {
  [TestClass]
  public class KeysAllowListTests {
    static readonly string[] Names = { "win+a", "win+n", "win+d", "win+k", "win+v", "win+p" };

    static string Ask(string combo) {
      object result;
      var req = new Dictionary<string, object>();
      if (combo != null) req["combo"] = combo;
      return InProcess.Run("keys", req, out result);
    }

    [TestMethod]
    public void SixNames_AndNoOther() {
      foreach (string n in Names) Assert.IsTrue(Mantle.Keys.IsAllowed(n), n);
      // every other single key with Win, and what could hurt
      var no = Enumerable.Range('a', 26).Concat(Enumerable.Range('0', 10)).Select(c => "win+" + (char)c).Except(Names)
        .Concat(new[] { "alt+f4", "win", "win+", "win+tab", "win+enter", "win+shift+v", "win+ctrl+v", "win+v+l", "win+pause", "v", "p", "0x56", "86", "80", "win+0x56", "win+86", "", " " }).ToList();
      Assert.IsTrue(no.Contains("win+l") && no.Contains("win+r") && no.Contains("win+x"));
      foreach (string n in no) Assert.IsFalse(Mantle.Keys.IsAllowed(n), "\"" + n + "\" is allowed");
      Assert.IsFalse(Mantle.Keys.IsAllowed(null), "null is allowed");
    }

    [TestMethod]
    public void APassiveRun_RefusesTheSix_AndNamesTheOthersFirst() {
      foreach (string n in Names) StringAssert.Contains(Ask(n) ?? "(it was pressed)", "keys would type " + n + " into the live desktop");
      foreach (string n in new[] { "win+l", "win+r", "win+x", "alt+f4", "86" }) Assert.AreEqual("combo not allowed", Ask(n), n);
      foreach (string n in new[] { "", null }) StringAssert.StartsWith(Ask(n), "keys needs a combo");
    }

    // The machine the hook asks, for a person's press: handed back is passed on whole, taken is not. The press Mantle sends
    // is not even shown to it (Hotkey.HookProc skips injected keys).
    [TestMethod]
    public void HandedBack_TheChordGoesToWindows() {
      foreach (var (vk, chord) in new[] { (0x56, "Win+V"), (0x50, "Win+P") }) {
        Assert.AreEqual("P, S " + chord + ", S, D", Steps(vk, "Win+S", chord), chord + " taken");
        Assert.AreEqual("P, P, P, P", Steps(vk, "Win+S", "Win+E"), chord + " handed back");
        Assert.AreEqual("P, P, P, P", Steps(vk), chord + " with no chords");
      }
    }

    static string Steps(int vk, params string[] chords) {
      Dictionary<string, object> K(int k, bool down, bool win) => new Dictionary<string, object> { ["vk"] = (double)k, ["down"] = down, ["win"] = win };
      object result;
      string err = InProcess.Run("hotkey", new Dictionary<string, object> {
        ["op"] = "simulate", ["chords"] = chords,
        ["events"] = new List<object> { K(0x5B, true, false), K(vk, true, true), K(vk, false, true), K(0x5B, false, false) } }, out result);
      Assert.IsNull(err, err);
      var steps = (IList)((IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result)))["steps"];
      return string.Join(", ", steps.Cast<IDictionary>().Select(s =>
        (true.Equals(s["swallow"]) ? "S" : true.Equals(s["dummy"]) ? "D" : "P") + (s.Contains("chord") && s["chord"] != null ? " " + s["chord"] : "")));
    }
  }
}
