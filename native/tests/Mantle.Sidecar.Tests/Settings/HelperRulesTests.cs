// HelperRulesTests.cs (lane n-prove-setw) - the sidecar's own rules behind the System, Network and Devices pages: what it
// refuses before it writes anything, and how it says so. Only its pure functions (and one dry run that reads nothing) on
// made-up values: no setting, adapter or device of the PC is read or changed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Devices.Enumeration;

namespace Mantle.Sidecar.Tests.Settings {
  [TestClass]
  public class HelperRulesTests {
    static string Call(string type, string method, params object[] args) {
      var m = typeof(Mantle.Json).Assembly.GetType("Mantle." + type, true).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
      Assert.IsNotNull(m, type + "." + method + " is not there");
      return (string)m.Invoke(null, args);
    }
    static Dictionary<string, object> O(params object[] kv) {
      var d = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
      return d;
    }

    // ---- power ---------------------------------------------------------------------------------------------------------------
    [DataTestMethod]
    [DataRow("choice", 2L, null, null, null)]
    [DataRow("choice", 7L, null, null, "that is not one of the choices Windows offers for this setting")]
    [DataRow("seconds", -1L, null, null, "the value cannot be negative")]
    [DataRow("seconds", 59L, 60L, 600L, "the lowest value Windows allows is 60")]
    [DataRow("seconds", 60L, 60L, 600L, null)]
    [DataRow("seconds", 600L, 60L, 600L, null)]
    [DataRow("seconds", 601L, 60L, 600L, "the highest value Windows allows is 600")]
    [DataRow("percent", 100L, null, null, null)]
    [DataRow("percent", 101L, null, null, "a percentage goes up to 100")]
    public void A_power_value_Windows_would_not_take_is_refused_in_words(string kind, long value, long? min, long? max, string says) {
      Assert.AreEqual(says, Mantle.SysPower.Check(kind, value, min, max, new List<object> { 0, 1, 2 }));
    }

    [TestMethod]
    public void A_power_setting_nobody_knows_is_answered_with_the_ones_there_are() {
      object result;
      string err = InProcess.Run("syspower.set", O("setting", "no-such-setting", "value", 1.0, "dryRun", true), out result);
      StringAssert.StartsWith(err, "syspower.set needs setting: one of ");
      Assert.IsTrue(err.Split(',').Length > 5, err);
    }

    // ---- this PC -------------------------------------------------------------------------------------------------------------
    [DataTestMethod]
    [DataRow("", "a PC name cannot be empty")]
    [DataRow("ABCDEFGHIJKLMNOP", "a PC name can be at most 15 characters (this one has 16)")]
    [DataRow("MY PC", "a PC name cannot contain spaces")]
    [DataRow("MY_PC", "a PC name can only use letters (A-Z), numbers and hyphens, not \"_\"")]
    [DataRow("12345", "a PC name cannot be only numbers")]
    [DataRow("-PC", "a PC name cannot start or end with a hyphen")]
    [DataRow("PC-", "a PC name cannot start or end with a hyphen")]
    [DataRow("ABCDEFGHIJKLMN2", null)]
    public void A_pc_name_follows_Windows_rules(string name, string says) { Assert.AreEqual(says, Call("ElevatePcName", "NameProblem", name)); }

    [TestMethod]
    public void The_boot_menu_restart_asks_Windows_for_just_that() {
      object result;
      Assert.IsNull(InProcess.Run("sysabout.advancedStartup", O("dryRun", true), out result));
      string said = Mantle.Json.Write(result);
      StringAssert.Contains(said, "InitiateShutdown");
      StringAssert.Contains(said, "SHUTDOWN_RESTART | SHUTDOWN_RESTART_BOOTOPTIONS | SHUTDOWN_FORCE_OTHERS");
      StringAssert.Contains(said, "\"grace\":0"); StringAssert.Contains(said, "SHTDN_REASON_FLAG_PLANNED");
    }

    // ---- network -------------------------------------------------------------------------------------------------------------
    const string Adapter = "{11111111-2222-3333-4444-555555555555}";
    static string Dns(params object[] servers) { return Call("NetAdapters", "CheckDns", O("adapter", Adapter, "servers", servers.ToList())); }

    [TestMethod]
    public void Dns_servers_are_checked_one_by_one_and_refused_in_words() {
      Assert.IsNull(Dns()); Assert.IsNull(Dns("192.0.2.1", "2001:db8::1"));
      foreach (string bad in new[] { "1.1.1", "300.1.1.1", "name.example", "fe80::1%4" })
        Assert.AreEqual("\"" + bad + "\" is not an IP address (like 1.1.1.1 or 2606:4700:4700::1111)", Dns("192.0.2.1", bad));
      Assert.AreEqual("at most 4 IPv4 DNS servers", Dns("192.0.2.1", "192.0.2.2", "192.0.2.3", "192.0.2.4", "192.0.2.5"));
      Assert.AreEqual("at most 4 IPv6 DNS servers", Dns("2001:db8::1", "2001:db8::2", "2001:db8::3", "2001:db8::4", "2001:db8::5"));
      Assert.AreEqual("at most 8 DNS servers", Dns(Enumerable.Range(1, 9).Select(n => (object)("192.0.2." + n)).ToArray()));
      Assert.AreEqual("which adapter? (adapter: its {GUID})", Call("NetAdapters", "CheckDns", O("servers", new List<object>())));
      Assert.AreEqual("adapter must be the adapter's {GUID}", Call("NetAdapters", "CheckDns", O("adapter", "Ethernet", "servers", new List<object>())));
    }

    // ---- devices -------------------------------------------------------------------------------------------------------------
    [TestMethod]
    public void Every_way_a_pairing_ends_has_its_own_words() {
      var words = Enum.GetValues(typeof(DevicePairingResultStatus)).Cast<DevicePairingResultStatus>().ToDictionary(s => s, s => Call("DevPair", "StatusWords", s));
      foreach (var w in words) Assert.IsFalse(w.Value.StartsWith("Windows answered"), w.Key + " has no words of its own");
      Assert.AreEqual(words.Count, words.Values.Distinct().Count());
      Assert.AreEqual("the device is not ready to pair: put it in pairing mode and try again", words[DevicePairingResultStatus.NotReadyToPair]);
      Assert.AreEqual("the check failed (a wrong PIN, or the codes did not match)", words[DevicePairingResultStatus.AuthenticationFailure]);
      Assert.AreEqual("the device is paired with something else", words[DevicePairingResultStatus.RemoteDeviceHasAssociation]);
      Assert.AreEqual("the pairing was cancelled", words[DevicePairingResultStatus.PairingCanceled]);
      Assert.AreEqual("Windows is already pairing this device", words[DevicePairingResultStatus.OperationAlreadyInProgress]);
    }

    // ---- storage -------------------------------------------------------------------------------------------------------------
    [TestMethod]
    public void A_file_that_is_only_in_the_cloud_takes_no_room() {
      string box = Path.Combine(Path.GetTempPath(), "mantle-cloud-" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(Path.Combine(box, "sub"));
      try {
        File.WriteAllText(Path.Combine(box, "here.txt"), "seven b");
        string cloud = Path.Combine(box, "sub", "cloud.txt");
        File.WriteAllText(cloud, "a longer text that is not on this disk");
        File.SetAttributes(cloud, FileAttributes.Offline);
        var w = new Mantle.StorageWalk();
        Mantle.StorageFiles.Walk(box, w, true, null);
        Assert.AreEqual(7L, w.Bytes); Assert.AreEqual(2L, Convert.ToInt64(w.Files)); Assert.AreEqual(1L, Convert.ToInt64(w.CloudOnly));
      } finally { Directory.Delete(box, true); }
    }
  }
}
