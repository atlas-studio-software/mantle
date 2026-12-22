// RunKeysAndVerbsTests.cs (lane n-launcher) - Win+R at the key machine, and run.resolve / run.exec / run.mru, in-process
// through the sidecar's own dispatcher, as sidecar/test-keysrun-chord.js drives them. The native app runs the same
// sidecar/Hotkey.cs and sidecar/Run.cs, so these are the native rows' tests: LAU-233 (the keys half), LAU-234, LAU-257.
//
// Nothing here presses a key, installs a hook or starts a program: Program.Run runs passive, and every line is made up.
// Step words: S = swallowed, D = the partner key goes before it, P = passed on.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.RunLine {
  [TestClass]
  public class RunKeysAndVerbsTests {
    const int LWIN = 0x5B, LALT = 0xA4, LSHIFT = 0xA0, LCTRL = 0xA2, E = 0x45, R = 0x52, X = 0x58;
    static readonly string[] All = { "Win+S", "Win+V", "Win+Tab", "Win+Alt+T", "Win+Ctrl+T", "Win+Alt+N", "Win+I", "Win+E", "Win+R", "Win+X" };

    static Dictionary<string, object> K(int vk, bool down, string held = "") {
      var e = new Dictionary<string, object> { ["vk"] = (double)vk, ["down"] = down };
      foreach (string h in held.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) e[h] = true;
      return e;
    }
    static readonly Dictionary<string, object> WinDown = K(LWIN, true), WinUp = K(LWIN, false);

    static IDictionary Ask(string cmd, Dictionary<string, object> req, out string err) {
      object result;
      err = InProcess.Run(cmd, req, out result);
      return err == null ? (IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result)) : null;
    }
    static Dictionary<string, object> Args(params object[] kv) {
      var d = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
      return d;
    }

    static void Sim(string name, string[] chords, Dictionary<string, object>[] events, string want) {
      string err;
      var r = Ask("hotkey", Args("op", "simulate", "events", events.Cast<object>().ToList(), "chords", chords), out err);
      Assert.IsNull(err, name + ": " + err);
      var got = ((IList)r["steps"]).Cast<IDictionary>().Select(st => {
        string head = true.Equals(st["swallow"]) ? "S" : true.Equals(st["dummy"]) ? "D" : "P";
        string ev = st["event"] as string;
        return ev == null || ev == "none" ? head : head + " " + ev + ":" + (st.Contains("chord") ? st["chord"] : "");
      });
      Assert.AreEqual(want, string.Join(", ", got), name);
    }

    [TestMethod]
    public void WinR_IsTakenOnce_AndTheWinUpGetsThePartnerKeySoStartStaysShut() {
      foreach (var chords in new[] { new[] { "Win+R" }, All })
        Sim("taken with " + chords.Length + " chord(s) on", chords, new[] { WinDown, K(R, true, "win"), K(R, false, "win"), WinUp }, "P, S chord:Win+R, S, D");
      Sim("held", new[] { "Win+R" }, new[] { WinDown, K(R, true, "win"), K(R, true, "win"), K(R, true, "win"), K(R, false, "win"), WinUp }, "P, S chord:Win+R, S, S, S, D");
      Sim("Shift held", All, new[] { WinDown, K(LSHIFT, true, "win"), K(R, true, "win shift"), K(R, false, "win shift"), K(LSHIFT, false, "win"), WinUp }, "P, P, P, P, P, P");
      Sim("Ctrl held", All, new[] { K(LCTRL, true), WinDown, K(R, true, "win ctrl"), K(R, false, "win ctrl"), WinUp, K(LCTRL, false) }, "P, P, P, P, P, P");
      Sim("Alt held", All, new[] { WinDown, K(LALT, true, "win"), K(R, true, "win alt"), K(R, false, "win alt"), K(LALT, false, "win"), WinUp }, "P, P, P, P, P, P");
    }

    [TestMethod]
    public void WinR_IsWindowsOwn_WhenMantleDoesNotListIt_AndItsNeighboursAreUntouched() {
      var press = new[] { WinDown, K(R, true, "win"), K(R, false, "win"), WinUp };
      Sim("not listed: off, unhealthy or resting", new[] { "Win+S", "Win+E" }, press, "P, P, P, P");
      Sim("no chords at all: main gone, or never configured", new string[0], press, "P, P, P, P");
      Sim("a plain R", All, new[] { K(R, true), K(R, false) }, "P, P");
      Sim("R held before Win", new[] { "Win+R" }, new[] { K(R, true), WinDown, K(R, false, "win"), WinUp }, "P, P, P, P");
      Sim("Win+R then Win+X, Win held", new[] { "Win+R", "Win+X" },
        new[] { WinDown, K(R, true, "win"), K(R, false, "win"), K(X, true, "win"), K(X, false, "win"), WinUp }, "P, S chord:Win+R, S, S chord:Win+X, S, D");
      Sim("Win+E beside it", All, new[] { WinDown, K(E, true, "win"), K(E, false, "win"), WinUp }, "P, S chord:Win+E, S, D");
    }

    [TestMethod]
    public void RunResolve_FindsANameAsWindowsWould_AndRefusesALineBreak() {
      string err;
      foreach (var (name, end) in new[] { ("cmd.exe", "\\cmd.exe"), ("cmd", "\\cmd.exe"), ("devmgmt.msc", "\\devmgmt.msc") }) {
        var r = Ask("run.resolve", Args("file", name), out err);
        Assert.IsNull(err, name + ": " + err);
        StringAssert.EndsWith(((string)r["found"] ?? "").ToLowerInvariant(), end, name);
      }
      var folder = Ask("run.resolve", Args("file", Environment.GetFolderPath(Environment.SpecialFolder.Windows)), out err);
      Assert.IsNull(err, err);
      Assert.IsNotNull(folder["found"]);
      Assert.AreEqual(true, folder["dir"]);
      var none = Ask("run.resolve", Args("file", "notarealprogram12345"), out err);
      Assert.IsNull(err, err);
      Assert.IsNull(none["found"]);
      Ask("run.resolve", Args("file", "cmd\r\nnotepad"), out err);
      StringAssert.Contains(err, "line break");
    }

    [TestMethod]
    public void RunExec_StartsNothingInPassive_KeepsTheArgumentsApart_AndRefusesWhatItMust() {
      string err;
      Ask("run.exec", Args("file", "notepad.exe", "params", "", "verb", "open"), out err);
      StringAssert.Contains(err, "passive");
      var dry = Ask("run.exec", Args("file", "perfmon", "params", "/report  \"a b\" & | x", "verb", "runas", "dryRun", true), out err);
      Assert.IsNull(err, err);
      Assert.AreEqual(true, dry["dryRun"]);
      Assert.AreEqual("perfmon", dry["file"]);
      Assert.AreEqual("/report  \"a b\" & | x", dry["params"]);
      Assert.AreEqual("runas", dry["verb"]);
      StringAssert.EndsWith(((string)((IDictionary)dry["found"])["found"]).ToLowerInvariant(), "\\perfmon.exe");
      Ask("run.exec", Args("file", "calc", "params", "a\nb", "verb", "open", "dryRun", true), out err);
      StringAssert.Contains(err, "line break");
      Ask("run.exec", Args("file", "calc", "verb", "edit", "dryRun", true), out err);
      StringAssert.Contains(err, "only opens or runs as administrator");
      Ask("run.exec", Args("file", "  ", "verb", "open"), out err);
      StringAssert.Contains(err, "nothing to run");
    }

    [TestMethod]
    public void RunMru_IsAListOfLines_WithoutWindowsOwnEnding() {
      string err;
      var r = Ask("run.mru", null, out err);
      Assert.IsNull(err, err);
      foreach (object line in (IList)r["items"]) {
        Assert.IsInstanceOfType(line, typeof(string));
        Assert.IsFalse(((string)line).EndsWith("\\1", StringComparison.Ordinal), "a line still ends in Windows' own mark");
      }
    }
  }
}
