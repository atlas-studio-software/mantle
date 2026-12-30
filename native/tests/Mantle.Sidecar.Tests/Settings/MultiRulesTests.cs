// MultiRulesTests.cs (lane n-prove-snap) - which of Windows' own settings each switch on the Multitasking page changes, and
// which way round, through the sidecar's own dispatcher with `dryRun`: it answers what it WOULD write and writes nothing.
// Parity rows: SNAP-112 to 117.
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Settings {
  [TestClass]
  public class MultiRulesTests {
    static IDictionary Write(string key, string value) {
      object result;
      string err = InProcess.Run("sysmulti.set", (Dictionary<string, object>)Mantle.Json.Parse(
        "{\"key\":\"" + key + "\",\"value\":" + value + ",\"dryRun\":true}"), out result);
      Assert.IsNull(err, key + ": " + err);
      var answer = (IDictionary)result;
      Assert.AreEqual(true, answer["dryRun"], key + " was not a dry run");
      return (IDictionary)((IList)answer["writes"])[0];
    }

    [DataTestMethod]
    [DataRow("snapAssist", "SnapAssist")] [DataRow("snapFlyout", "EnableSnapAssistFlyout")] [DataRow("snapBar", "EnableSnapBar")]
    [DataRow("snapGroups", "EnableTaskGroups")] [DataRow("snapFill", "SnapFill")] [DataRow("jointResize", "JointResize")]
    public void A_snap_switch_changes_the_setting_of_its_name(string key, string name) {
      foreach (bool on in new[] { true, false }) {
        IDictionary w = Write(key, on ? "true" : "false");
        Assert.AreEqual("HKCU", w["hive"]);
        Assert.AreEqual(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", w["key"]);
        Assert.AreEqual(name, w["name"]);
        Assert.AreEqual(on ? 1L : 0L, System.Convert.ToInt64(w["value"]), key + (on ? " on" : " off"));
      }
    }

    [TestMethod]
    public void Shake_is_the_other_way_round_because_Windows_keeps_that_it_is_forbidden() {
      Assert.AreEqual("DisallowShaking", Write("shake", "true")["name"]);
      Assert.AreEqual(0L, System.Convert.ToInt64(Write("shake", "true")["value"]));
      Assert.AreEqual(1L, System.Convert.ToInt64(Write("shake", "false")["value"]));
    }

    [TestMethod]
    public void Windows_own_snapping_is_asked_of_Windows_not_written_behind_its_back() {
      IDictionary w = Write("snap", "false");
      Assert.AreEqual("SPI_SETWINARRANGING", w["action"]);
      Assert.AreEqual(0L, System.Convert.ToInt64(w["value"]));
    }

    [DataTestMethod]
    [DataRow("altTabTabs", "MultiTaskingAltTabFilter", 3)] [DataRow("desktopsTaskbar", "VirtualDesktopTaskbarFilter", 1)]
    [DataRow("desktopsAltTab", "VirtualDesktopAltTabFilter", 1)]
    public void A_dropdown_writes_Windows_number_and_none_that_Windows_does_not_have(string key, string name, int last) {
      Assert.AreEqual(name, Write(key, last.ToString())["name"]);
      Assert.AreEqual((long)last, System.Convert.ToInt64(Write(key, last.ToString())["value"]));
      object result;
      string err = InProcess.Run("sysmulti.set", (Dictionary<string, object>)Mantle.Json.Parse(
        "{\"key\":\"" + key + "\",\"value\":" + (last + 1) + ",\"dryRun\":true}"), out result);
      StringAssert.StartsWith(err, "sysmulti.set " + key + " takes one of ");
    }
  }
}
