// StorageGuardTests.cs (lane n-prove-setw) - what a cleanup may delete: the sidecar's real walker, guard and delete, on files
// this test makes in the temporary folder (sidecar/test-sysstorage.js runs the same command over the pipe).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Settings {
  [TestClass]
  public class StorageGuardTests {
    string _root, _box, _outside;

    [TestInitialize]
    public void Make() {
      _root = Path.Combine(Path.GetTempPath().TrimEnd('\\'), "mantle-guard-" + Guid.NewGuid().ToString("N"));
      _box = Path.Combine(_root, "lanes", "storage", "sandbox");
      _outside = Path.Combine(_root, "lanes", "storage", "outside");
      Directory.CreateDirectory(Path.Combine(_box, "sub", "deep"));
      Directory.CreateDirectory(_outside);
      File.WriteAllText(Path.Combine(_box, "a.txt"), "one");
      File.WriteAllText(Path.Combine(_box, "sub", "b.txt"), "two");
      File.WriteAllText(Path.Combine(_box, "sub", "deep", "c.bin"), "three");
      File.WriteAllText(Path.Combine(_outside, "keep.txt"), "must survive");
      var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + Link + "\" \"" + _outside + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
      p.WaitForExit();
      Assert.AreEqual(0, p.ExitCode, "the link was not made");
    }

    [TestCleanup]
    public void Clean() {
      if (Directory.Exists(Link)) Directory.Delete(Link);   // the link first, so nothing goes through it
      Directory.Delete(_root, true);
    }

    string Link { get { return Path.Combine(_box, "link"); } }

    IDictionary Ask(bool dry, bool stale, params string[] extra) {
      object result;
      string err = InProcess.Run("sysstorage.sandboxTest", new Dictionary<string, object> {
        { "sandbox", _box }, { "dryRun", dry }, { "stale", stale }, { "extra", extra.Cast<object>().ToList() } }, out result);
      Assert.IsNull(err, err);
      return (IDictionary)result;
    }

    [TestMethod]
    public void Only_plain_paths_under_the_folder_are_allowed_and_a_link_is_never_entered() {
      var r = Ask(true, false, Path.Combine(_outside, "keep.txt"), _box + @"\..\outside\keep.txt", Path.Combine(Link, "keep.txt"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "win.ini"), Path.Combine(_box, "a.txt") + ":x", @"relative\a.txt");
      Assert.AreEqual(3, Convert.ToInt32(r["inSandbox"]), "the walker counts the three files and not the one behind the link");
      Assert.AreEqual(1, Convert.ToInt32(r["links"]));
      var why = ((IEnumerable)r["verdicts"]).Cast<IDictionary>().Select(v => { Assert.AreEqual(false, v["allowed"]); return (string)v["why"]; }).ToArray();
      string[] says = { "outside the folders", "climbs", "link or junction", "outside the folders", "character Windows does not allow", "not a full local path" };
      Assert.AreEqual(says.Length, why.Length);
      for (int i = 0; i < says.Length; i++) StringAssert.Contains(why[i], says[i]);
      var would = (IDictionary)r["would"];
      Assert.AreEqual(3, Convert.ToInt32(would["files"])); Assert.AreEqual(6, Convert.ToInt32(would["refused"]));
      Assert.IsTrue(File.Exists(Path.Combine(_box, "a.txt")), "a dry run deletes nothing");
    }

    [TestMethod]
    public void A_file_that_changed_since_the_review_and_one_outside_stay() {
      var r = Ask(false, true, Path.Combine(_outside, "keep.txt"), Path.Combine(Link, "keep.txt"));
      var d = (IDictionary)r["deleted"];
      Assert.AreEqual(2, Convert.ToInt32(d["removed"])); Assert.AreEqual(1, Convert.ToInt32(d["changed"])); Assert.AreEqual(2, Convert.ToInt32(d["refused"]));
      Directory.Delete(Link);
      var left = Directory.GetFiles(_box, "*", SearchOption.AllDirectories);
      Assert.AreEqual(1, left.Length); Assert.AreEqual(r["stale"], Path.GetFileName(left[0]));
      Assert.AreEqual("must survive", File.ReadAllText(Path.Combine(_outside, "keep.txt")));
    }

    [TestMethod]
    public void A_file_in_use_is_skipped_and_counted_never_forced() {
      using (File.Open(Path.Combine(_box, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.Read)) {
        var d = (IDictionary)Ask(false, false)["deleted"];
        Assert.AreEqual(2, Convert.ToInt32(d["removed"]));
        Assert.AreEqual(1, Convert.ToInt32(d["skipped"]));
      }
      Assert.AreEqual("one", File.ReadAllText(Path.Combine(_box, "a.txt")));
    }
  }
}
