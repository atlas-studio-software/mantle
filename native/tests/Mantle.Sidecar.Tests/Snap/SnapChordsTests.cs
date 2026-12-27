// SnapChordsTests.cs - the five snap chords in the sidecar's own key machine (sidecar/AltTab.cs, linked unchanged): which
// presses are Mantle's and which stay Windows' (SNAP-001, 003, 004). `hotkey {op:'simulate'}` feeds it a script: nothing here
// presses a key or installs a hook.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class SnapChordsTests {
    const int LWIN = 0x5B, LALT = 0xA4, LSHIFT = 0xA0, LCTRL = 0xA2, Z = 0x5A;
    static readonly string[] All = { "Win+Left", "Win+Up", "Win+Right", "Win+Down", "Win+Z" };
    static readonly int[] Keys = { 0x25, 0x26, 0x27, 0x28, Z };

    static Dictionary<string, object> K(int vk, bool down, string held = "") {
      var e = new Dictionary<string, object> { ["vk"] = (double)vk, ["down"] = down };
      foreach (string h in held.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) e[h] = true;
      return e;
    }
    static readonly Dictionary<string, object> WinDown = K(LWIN, true), WinUp = K(LWIN, false);

    static void Sim(string name, string[] chords, Dictionary<string, object>[] events, string want) {
      object result;
      string err = InProcess.Run("hotkey", new Dictionary<string, object> {
        ["op"] = "simulate", ["events"] = events.Cast<object>().ToList(), ["chords"] = chords }, out result);
      Assert.IsNull(err, name + ": " + err);
      var r = (IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result));
      var got = ((IList)r["steps"]).Cast<IDictionary>().Select(st => {
        string head = true.Equals(st["swallow"]) ? "S" : true.Equals(st["dummy"]) ? "D" : "P";
        string ev = st["event"] as string;
        return ev == null || ev == "none" ? head : head + " " + ev + ":" + (st.Contains("chord") ? st["chord"] : "");
      });
      Assert.AreEqual(want, string.Join(", ", got), name);
    }

    [TestMethod]
    public void A_held_chord_is_one_snap_and_a_second_press_is_another() {
      for (int i = 0; i < All.Length; i++) {
        var down = K(Keys[i], true, "win"); var up = K(Keys[i], false, "win");
        Sim(All[i] + " held", All, new[] { WinDown, down, down, down, up, down, up, WinUp },
          "P, S chord:" + All[i] + ", S, S, S, S chord:" + All[i] + ", S, D");
      }
    }

    [TestMethod]
    public void With_Shift_Ctrl_or_Alt_held_it_is_Windows_own() {
      for (int i = 0; i < All.Length; i++)
        foreach (var m in new[] { (LSHIFT, "shift"), (LCTRL, "ctrl"), (LALT, "alt") })
          Sim(All[i] + " with " + m.Item2, All, new[] { WinDown, K(m.Item1, true, "win"), K(Keys[i], true, "win " + m.Item2),
            K(Keys[i], false, "win " + m.Item2), K(m.Item1, false, "win"), WinUp }, "P, P, P, P, P, P");
    }

    [TestMethod]
    public void Win_Z_given_back_is_Windows_own_while_the_arrows_stay_Mantles() {
      var arrows = All.Take(4).ToArray();
      Sim("Win+Z not listed", arrows, new[] { WinDown, K(Z, true, "win"), K(Z, false, "win"), WinUp }, "P, P, P, P");
      Sim("Win+Left listed", arrows, new[] { WinDown, K(0x25, true, "win"), K(0x25, false, "win"), WinUp }, "P, S chord:Win+Left, S, D");
    }
  }
}
