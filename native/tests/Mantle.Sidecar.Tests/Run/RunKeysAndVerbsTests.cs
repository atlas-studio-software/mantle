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
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.RunLine {
  [TestClass, DoNotParallelize]   // one test swaps this process's view of the user's registry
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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegLoadAppKeyW(string file, out IntPtr key, int access, int options, int reserved);
    [DllImport("advapi32.dll")] static extern int RegOverridePredefKey(IntPtr predefined, IntPtr key);
    [DllImport("advapi32.dll")] static extern int RegCloseKey(IntPtr key);
    static readonly IntPtr HKCU = new IntPtr(unchecked((int)0x80000001));

    /// LAU-257: the user's half of the registry is a made-up hive in a temporary file, for this process only, so the lines
    /// are known and the real Run history is neither read nor written.
    [TestMethod]
    public void RunMru_IsWindowsOrderWithoutItsEnding_AndAppPathsFindsAProgramThatIsOnNoPath() {
      string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mantle-runreg-" + Guid.NewGuid().ToString("N"));
      System.IO.Directory.CreateDirectory(dir);
      string exe = System.IO.Path.Combine(dir, "synthpad-9.exe");
      System.IO.File.WriteAllBytes(exe, new byte[0]);
      IntPtr hive = IntPtr.Zero;
      try {
        Assert.AreEqual(0, RegLoadAppKeyW(System.IO.Path.Combine(dir, "user.dat"), out hive, 0xF003F, 1, 0), "a private hive");
        using (var root = Microsoft.Win32.RegistryKey.FromHandle(new Microsoft.Win32.SafeHandles.SafeRegistryHandle(hive, false))) {
          using (var k = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU")) {
            k.SetValue("a", "synthpad\\1"); k.SetValue("b", @"C:\Synth\Drafts\1"); k.SetValue("c", "synthtool /a\\1"); k.SetValue("d", " \\1");
            k.SetValue("MRUList", "cdbza");      // d is blank, z has no value: neither is a line
          }
          using (var k = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\synthpad9.exe")) k.SetValue(null, "\"" + exe + "\"");
          using (var k = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\synthgone9.exe")) k.SetValue(null, exe + ".gone");
        }
        Assert.AreEqual(0, RegOverridePredefKey(HKCU, hive), "the private hive in place of the user's");
        string err;
        var mru = Ask("run.mru", null, out err);
        Assert.IsNull(err, err);
        CollectionAssert.AreEqual(new[] { "synthtool /a", @"C:\Synth\Drafts", "synthpad" }, ((IList)mru["items"]).Cast<object>().ToArray());
        foreach (string name in new[] { "synthpad9", "synthpad9.exe" }) {
          var r = Ask("run.resolve", Args("file", name), out err);
          Assert.IsNull(err, err);
          Assert.AreEqual(exe, (string)r["found"], true, name);
          Assert.AreEqual("apppaths", r["via"], name);
        }
        Assert.IsNull(Ask("run.resolve", Args("file", "synthgone9"), out err)["found"], "an entry whose program is gone is not found");
      } finally {
        RegOverridePredefKey(HKCU, IntPtr.Zero);
        if (hive != IntPtr.Zero) RegCloseKey(hive);
        try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
      }
    }
  }
}
