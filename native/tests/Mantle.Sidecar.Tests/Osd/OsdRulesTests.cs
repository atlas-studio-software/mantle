// OsdRulesTests.cs - the PURE half of sidecar/Osd.cs through the sidecar's own dispatcher: the arithmetic of one volume key
// (`osd.volume` with dry + from: no device is read or written), which window is Windows' brightness pop-up (`osd.bright`
// op 'match') and when hiding it is given up (op 'judge'). Made-up windows and times only: no watch is started, no level is
// read, no window is touched. The cases are sidecar/test-osd.js's. Parity rows: OSD-004, 005, 011, 062..066.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Osd {
  [TestClass]
  public class OsdRulesTests {
    static JsonElement Run(string cmd, JsonObject args, out string err) {
      var req = (Dictionary<string, object>)Mantle.Json.Parse(args.ToJsonString());
      object result;
      err = InProcess.Run(cmd, req, out result);
      if (err != null) return default;
      using var doc = JsonDocument.Parse(Mantle.Json.Write(result));
      return doc.RootElement.Clone();
    }
    static JsonElement Ok(string cmd, JsonObject args) { var r = Run(cmd, args, out string err); Assert.IsNull(err, err); return r; }

    // ------------------------------------------------------------ one volume key

    static JsonObject Key(string op, int level, bool muted = false, int? step = null) {
      var a = new JsonObject { ["op"] = op, ["dry"] = true, ["from"] = new JsonObject { ["level"] = level, ["muted"] = muted } };
      if (step != null) a["step"] = step;
      return a;
    }

    [DataTestMethod]
    [DataRow("up", 40, 0, 42)] [DataRow("down", 40, 0, 38)]
    [DataRow("up", 33, 0, 34)] [DataRow("down", 33, 0, 32)]        // an odd level goes to the even one first
    [DataRow("up", 100, 0, 100)] [DataRow("up", 99, 0, 100)]
    [DataRow("down", 0, 0, 0)] [DataRow("down", 1, 0, 0)]
    [DataRow("up", 33, 5, 35)] [DataRow("down", 33, 5, 30)] [DataRow("up", 95, 10, 100)] [DataRow("up", 40, 1, 41)]
    public void AVolumeKey_StepsByTwo_OnTheGrid_AndStaysWithin0To100(string op, int from, int step, int to) {
      var r = Ok("osd.volume", Key(op, from, false, step == 0 ? null : step));
      Assert.AreEqual(to, r.GetProperty("level").GetInt32());
      Assert.IsTrue(r.GetProperty("dry").GetBoolean());
    }

    [TestMethod]
    public void AStepOutside1To10_IsRefusedInWords() {
      foreach (int step in new[] { 0, 11, -2 }) {
        Run("osd.volume", Key("up", 40, false, step), out string err);
        StringAssert.Contains(err, "step must be 1-10 (got " + step + ")");
      }
      Run("osd.volume", Key("louder", 40), out string bad);
      StringAssert.Contains(bad, "'louder'");
    }

    [DataTestMethod]
    [DataRow("up", 42)] [DataRow("down", 38)]
    public void UpAndDown_AlsoUnmute_AndMuteKeepsTheLevel(string op, int to) {
      var r = Ok("osd.volume", Key(op, 40, muted: true));
      Assert.IsFalse(r.GetProperty("muted").GetBoolean());
      Assert.AreEqual(to, r.GetProperty("level").GetInt32());
      foreach (bool was in new[] { false, true }) {
        r = Ok("osd.volume", Key("mute", 41, was));
        Assert.AreEqual(!was, r.GetProperty("muted").GetBoolean());
        Assert.AreEqual(41, r.GetProperty("level").GetInt32());
      }
    }

    /// Passive is set by the harness before every call; both refusals come before any device is opened.
    [TestMethod]
    public void ARealStep_IsRefusedWhenPassive_AndAMadeUpLevelOnlyCountsInADryRun() {
      Run("osd.volume", new JsonObject { ["op"] = "up" }, out string err);
      StringAssert.Contains(err, "it would have stepped the volume up");
      Run("osd.volume", new JsonObject { ["op"] = "up", ["from"] = new JsonObject { ["level"] = 40, ["muted"] = false } }, out err);
      StringAssert.Contains(err, "`from` is for a dry run only");
    }

    // ------------------------------------------------------------ which window is Windows' brightness pop-up

    static JsonObject Flyout(string cls = "XamlExplorerHostIslandWindow", string proc = "explorer", int x = 827, int y = 1004, int w = 266, int h = 76) =>
      new() { ["cls"] = cls, ["proc"] = proc, ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h, ["scale"] = 1.25, ["monitor"] = new JsonArray(0, 0, 1920, 1080) };

    /// It showed at 1000 ms.
    static JsonElement Match(JsonObject window, int now, int[] brightAt, string also = null) {
      var a = new JsonObject { ["op"] = "match", ["window"] = window, ["showAt"] = 1000, ["now"] = now, ["brightAt"] = new JsonArray(brightAt.Select(b => (JsonNode)b).ToArray()) };
      if (also != null) a[also] = true;
      return Ok("osd.bright", a);
    }
    static string Verdict(JsonElement r) => r.GetProperty("verdict").GetString();
    static string Reason(JsonElement r) => r.GetProperty("reason").GetString();

    [DataTestMethod]
    [DataRow(1020, 1100, "hide")] [DataRow(700, 1100, "hide")]
    [DataRow(400, 1100, "hide")] [DataRow(399, 2000, "ignore")]     // 600 ms before, and no more
    [DataRow(1800, 1850, "hide")] [DataRow(1801, 1850, "ignore")]   // 800 ms after, and no more
    [DataRow(0, 1100, "wait")] [DataRow(0, 2000, "ignore")]         // 0: no change at all
    public void ItsShow_BelongsToAChange_From600MsBeforeTo800MsAfter(int brightAt, int now, string verdict) =>
      Assert.AreEqual(verdict, Verdict(Match(Flyout(), now, brightAt == 0 ? Array.Empty<int>() : new[] { brightAt })));

    /// Each row differs from the real pop-up in one thing, with a brightness change 20 ms after its show.
    [DataTestMethod]
    [DataRow("Shell_TrayWnd", "explorer", 827, 1004, 266, 76, "class")]
    [DataRow("TopLevelWindowForOverflowXamlIsland", "explorer", 827, 1004, 266, 76, "class")]
    [DataRow("XamlExplorerHostIslandWindow", "chrome", 827, 1004, 266, 76, "chrome")]
    [DataRow("XamlExplorerHostIslandWindow", "explorer", 0, 0, 1920, 1080, "size")]
    [DataRow("XamlExplorerHostIslandWindow", "explorer", 660, 900, 600, 100, "size")]       // 480 wide: 360 is the most
    [DataRow("XamlExplorerHostIslandWindow", "explorer", 827, 1000, 266, 45, "size")]       // 36 high: 40 is the least
    [DataRow("XamlExplorerHostIslandWindow", "explorer", 1100, 1004, 266, 76, "centred")]   // 14 % off the middle
    [DataRow("XamlExplorerHostIslandWindow", "explorer", 827, 200, 266, 76, "bottom part")]
    public void AnyOtherWindow_IsNeverTouched(string cls, string proc, int x, int y, int w, int h, string says) {
      var r = Match(Flyout(cls, proc, x, y, w, h), 1100, new[] { 1020 });
      Assert.AreEqual("ignore", Verdict(r));
      StringAssert.Contains(Reason(r), says);
      Assert.IsFalse(Match(Flyout(cls, proc, x, y, w, h), 1010, Array.Empty<int>()).GetProperty("parkAtShow").GetBoolean());
    }

    [TestMethod]
    public void TheNarrowPopup_OfAnotherScale_IsItToo() =>
      Assert.AreEqual("hide", Verdict(Match(Flyout(x: 854, w: 211), 1100, new[] { 1030 })));

    [TestMethod]
    public void ItIsMovedAsItAppears_OutsideEveryMonitor_AndDecidedWithin250Ms() {
      var r = Match(Flyout(), 1010, Array.Empty<int>());
      Assert.AreEqual("wait", Verdict(r));
      Assert.IsTrue(r.GetProperty("parkAtShow").GetBoolean());
      Assert.AreEqual(250, r.GetProperty("specMs").GetInt32());
      Assert.IsFalse(Match(Flyout(), 2000, Array.Empty<int>()).GetProperty("parkAtShow").GetBoolean());
      foreach (string also in new[] { "parked", "disabled", "dry" })
        Assert.IsFalse(Match(Flyout(), 1010, Array.Empty<int>(), also).GetProperty("parkAtShow").GetBoolean(), also);
    }

    // ------------------------------------------------------------ when hiding it is given up

    static JsonElement Judge(int now, int[] spans, double? spanMs = null, int? openSince = null, int answers = 1) {
      var a = new JsonObject { ["op"] = "judge", ["now"] = now, ["spans"] = new JsonArray(spans.Select(b => (JsonNode)b).ToArray()), ["answers"] = answers };
      if (spanMs != null) a["spanMs"] = spanMs;
      if (openSince != null) a["openSince"] = openSince;
      return Ok("osd.bright", a);
    }
    static bool GivesUp(JsonElement r) => r.GetProperty("giveUp").GetBoolean();

    [TestMethod]
    public void EveryReShowIsAnswered_WithNoCap_AsLongAsEachAnswerIsQuick() {
      var spans = Enumerable.Range(0, 20).SelectMany(i => new[] { 1000 + i * 100, 1006 + i * 100 }).ToArray();
      var r = Judge(2906, spans, 6, answers: 20);
      Assert.IsFalse(GivesUp(r), r.GetRawText());
      Assert.IsTrue(r.GetProperty("inWindowMs").GetDouble() <= 18.001, r.GetRawText());
    }

    [TestMethod]
    public void OneAnswerOver30Ms_GivesTheBurstUp_WithTheMeasurement() {
      Assert.IsFalse(GivesUp(Judge(1029, new[] { 1000, 1029 }, 29)));
      var r = Judge(1031, new[] { 1000, 1031 }, 31);
      Assert.IsTrue(GivesUp(r));
      StringAssert.Contains(Reason(r), "31 ms"); StringAssert.Contains(Reason(r), "limit is 30 ms");
      r = Judge(1035, Array.Empty<int>(), openSince: 1000, answers: 9);
      Assert.IsTrue(GivesUp(r));
      StringAssert.Contains(Reason(r), "straight back"); StringAssert.Contains(Reason(r), "9 times");
    }

    [TestMethod]
    public void Over50MsWithin250Ms_GivesTheBurstUp_AndTheSameSpreadOutDoesNot() {
      var r = Judge(1215, new[] { 1000, 1020, 1100, 1120, 1200, 1215 }, 15);
      Assert.IsTrue(GivesUp(r));
      StringAssert.Contains(Reason(r), "55 ms of the last 250 ms");
      Assert.IsFalse(GivesUp(Judge(1615, new[] { 1000, 1020, 1300, 1320, 1600, 1615 }, 15)));
    }
  }
}
