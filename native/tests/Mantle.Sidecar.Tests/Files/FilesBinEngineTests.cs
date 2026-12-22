// FilesBinEngineTests.cs - Core's rule for the Recycle Bin (Mantle.Core FilesBin, compiled in here) held against the real
// Bin, on a small drive of the box's own, on the cloud runner only. The property: whatever Core allows ends by itself,
// with no question from Windows, and comes back whole. What Core refuses is also given to the engine alone, to see why.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Mantle.Core.Features.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using static Mantle.Sidecar.Tests.Files.FilesEngineTests;

namespace Mantle.Sidecar.Tests.Files {
  [TestClass, DoNotParallelize]
  public class FilesBinEngineTests {
    const long Mb = 1 << 20;
    static FilesBin.Verdict Core(params string[] items) { return FilesBin.Check(items, FilesBin.Of, default); }
    static void Say(string text) { Shape.Note("files-engine.txt", "  " + text); }
    static string File_(FilesBox b, string p, long size, int seed) { var x = new byte[size]; new Random(seed).NextBytes(x); return b.Bytes(p, x); }
    static long Round(long n) { return n / 4096 * 4096; }

    /// Core allows it, so: into the Bin and back, whole, with nothing asked on the way.
    static void ThereAndBack(FilesBox b, string what, string[] items, [CallerMemberName] string test = "") {
      Assert.AreEqual(FilesBin.Why.Fits, Core(items).Why, what + ": Core does not allow it, so nothing was shown");
      var was = items.Select(b.Tree).ToArray();
      var e = Quiet(() => b.Op("recycle", items), what + ", in", test);
      Assert.IsTrue(e.Ok, what + ": " + e);
      Assert.IsFalse(items.Any(b.There), what + ": still there");
      Assert.IsTrue(e.Items.Count == items.Length && e.Items.All(i => i.Key != null), "LOST: " + what + " is gone without a key to take it back by");
      var back = Quiet(() => b.Bin("restore", e.Items.Select(i => i.Key).ToArray()), what + ", out", test);
      Assert.IsTrue(back.Ok, "LOST: " + what + " does not come back: " + back);
      for (int i = 0; i < items.Length; i++) Same(was[i], b.Tree(items[i]), what);
    }

    /// What Windows does when it is given this without Core; a question is answered with no. Returns how often it asked.
    static int Alone(FilesBox b, string what, string[] items, [CallerMemberName] string test = "") {
      int asked = 0;
      var e = Note(FilesBox.SayingNo(() => b.Op("recycle", items), w => asked++), what + ", without Core", test);
      var inBin = new List<string>();
      foreach (var i in e.Items.Where(i => i.Key != null)) if (b.Bin("restore", i.Key).Ok) inBin.Add(Path.GetFileName(i.Src));
      Say("Windows asked " + asked + " times; came back out of the Bin: " + (inBin.Count == 0 ? "none" : string.Join(", ", inBin)) +
          "; there now: " + items.Count(b.There) + " of " + items.Length);
      return asked;
    }
    static string Settings(string volume) {
      using (var k = Registry.CurrentUser.OpenSubKey(FilesBin.SettingsKey(FilesBin.Of(volume).Id)))
        return k == null ? "no key" : string.Join(", ", k.GetValueNames().OrderBy(n => n).Select(n => n + "=" + k.GetValue(n)));
    }

    // ---- how much ----

    /// The size Core takes for a new drive's Bin is the one Windows then writes down, and Windows asks at no size Core allows.
    [TestMethod]
    public void A_new_drives_Bin_is_as_big_as_Core_says() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100);
        var bin = FilesBin.Of(v);
        Assert.AreEqual(FilesBin.Why.Fits, bin.Why);
        Say("Core says " + bin.Room / Mb + " MB; settings before: " + Settings(v));
        ThereAndBack(b, "the first one", One(b.File_(v + "\\first.txt", "first")));
        Say("settings after: " + Settings(v));
        Assert.AreEqual(bin.Room, FilesBin.Of(v).Room, "Windows wrote down another size than Core took");
        for (long mb = bin.Room / Mb - 3; mb <= bin.Room / Mb + 3; mb++) {
          string s = File_(b, v + "\\size.bin", mb * Mb, (int)mb), was = b.Tree(s)["."];
          bool allowed = Core(s).Fits;
          int asked = 0;
          var e = Note(FilesBox.SayingNo(() => b.Op("recycle", One(s)), w => asked++), mb + " MB");
          Say(mb + " MB: Core " + (allowed ? "allows it" : "refuses it") + ", Windows " + (asked > 0 ? "asked" : "did not ask"));
          if (allowed) { Assert.AreEqual(0, asked, "Windows asked at " + mb + " MB, which Core allows"); Assert.IsNotNull(e.Items.Single().Key, "LOST"); }
          if (asked > 0) Assert.AreEqual(was, b.Tree(s)["."], "LOST: nobody said yes");
          if (e.Items.Any(i => i.Key != null)) { Assert.IsTrue(b.Bin("restore", e.Items.Single().Key).Ok, "LOST"); Assert.AreEqual(was, b.Tree(s)["."]); }
          if (b.There(s)) b.Remove(s);
        }
      }
    }

    [TestMethod]
    [DataRow("a file"), DataRow("a folder"), DataRow("several"), DataRow("many small ones")]
    public void What_just_fits_goes_in_and_comes_back(string what) {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), at = v + "\\in";
        long free = FilesBin.Of(v).Room - Mb;
        string[] items;
        if (what == "a file") items = One(File_(b, at + "\\a.bin", Round(free - 1024), 1));
        else if (what == "a folder") {
          File_(b, at + "\\f\\a.bin", Round(free / 2 - 4096), 1); b.ReadOnly(File_(b, at + "\\f\\sub\\b.bin", Round(free / 2 - 4096), 2)); b.Dir(at + "\\f\\empty");
          items = One(at + "\\f");
        } else if (what == "several") items = Enumerable.Range(1, 4).Select(i => File_(b, at + "\\" + i + ".bin", Round(free / 4 - 4096), i)).ToArray();
        else {
          for (int i = 0; i < free / 5120 - 8; i++) b.File_(at + "\\f\\" + i % 9 + "\\" + i + ".txt", "small " + i);
          items = One(at + "\\f");
        }
        ThereAndBack(b, what, items);
      }
    }

    [TestMethod]
    public void A_Bin_that_is_nearly_full_still_takes_what_Core_allows() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100);
        long size = Round((FilesBin.Of(v).Room - Mb) * 8 / 10);
        string old = File_(b, v + "\\old.bin", size, 1);
        var first = Quiet(() => b.Op("recycle", One(old)), "the older one");
        Assert.IsTrue(first.Ok);
        ThereAndBack(b, "the newer one", One(File_(b, v + "\\new.bin", size, 2)));
        ThereAndBack(b, "two more", new[] { File_(b, v + "\\x.bin", size / 2 - 4096, 3), File_(b, v + "\\y.bin", size / 2 - 4096, 4) });
        var e = Quiet(() => b.Bin("restore", first.Items.Single().Key), "the older one back");
        Say("an older one that the newer ones needed the room of: " + (e.Refused == null && e.Ok ? "still came back" : "pushed out by Windows for good, as in Explorer"));
      }
    }

    [TestMethod]
    [DataRow("a file"), DataRow("a folder"), DataRow("several")]
    public void What_is_too_big_is_refused_and_Core_moves_nothing(string what) {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), at = v + "\\in", small = b.File_(at + "\\small.txt", "small");
        long room = FilesBin.Of(v).Room;
        string[] items;
        if (what == "a file") items = new[] { small, File_(b, at + "\\a.bin", room * 2, 1) };
        else if (what == "a folder") { for (int i = 0; i < 4; i++) File_(b, at + "\\f\\" + i + ".bin", room / 2, i); items = new[] { small, at + "\\f" }; }
        else items = Enumerable.Range(1, 4).Select(i => File_(b, at + "\\" + i + ".bin", room * 6 / 10, i)).ToArray();
        var was = b.Tree(at);
        var no = Core(items);
        Assert.AreEqual(what == "several" ? FilesBin.Why.TooBigTogether : FilesBin.Why.TooBig, no.Why);
        Assert.AreEqual(items[1], no.Item); Same(was, b.Tree(at), "what was only looked at");
        int asked = Alone(b, what, items);
        if (what != "several") { Assert.IsTrue(asked > 0, "Windows did not ask, so Core need not refuse"); Same(was, b.Tree(at), "what nobody said yes to"); }
      }
    }

    // ---- the Bin's own settings ----

    [TestMethod]
    public void A_Bin_that_is_turned_off_or_made_smaller_is_seen() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), key = FilesBin.SettingsKey(FilesBin.Of(v).Id);
        try {
          using (var k = Registry.CurrentUser.CreateSubKey(key)) { k.SetValue("MaxCapacity", 4, RegistryValueKind.DWord); k.SetValue("NukeOnDelete", 0, RegistryValueKind.DWord); }
          Assert.AreEqual(4 * Mb, FilesBin.Of(v).Room);
          string big = File_(b, v + "\\big.bin", 6 * Mb, 1);
          Assert.AreEqual(FilesBin.Why.TooBig, Core(big).Why);
          ThereAndBack(b, "just under a smaller Bin", One(File_(b, v + "\\fits.bin", 3 * Mb - 4096, 2)));
          Alone(b, "over a smaller Bin", One(big));
        } finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
      }
    }

    [TestMethod]
    public void A_Bin_that_is_turned_off_is_never_used() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), key = FilesBin.SettingsKey(FilesBin.Of(v).Id), s = b.File_(v + "\\a.txt", "a");
        try {
          using (var k = Registry.CurrentUser.CreateSubKey(key)) { k.SetValue("MaxCapacity", 10, RegistryValueKind.DWord); k.SetValue("NukeOnDelete", 1, RegistryValueKind.DWord); }
          Assert.AreEqual(FilesBin.Why.Off, Core(s).Why);
          Alone(b, "the Bin turned off", One(s));
        } finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
      }
    }

    /// The policy an administrator sets. Only looked at: nothing is deleted while it is on.
    [TestMethod]
    public void A_Bin_that_a_policy_turns_off_is_seen() {
      using (var b = FilesBox.ForEngine()) {
        const string Policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        using (var k = Registry.CurrentUser.CreateSubKey(Policy)) {
          if (k.GetValue("NoRecycleFiles") != null) Assert.Inconclusive("SKIPPED: this machine has the policy already");
          Assert.AreEqual(FilesBin.Why.Fits, FilesBin.Of(b.Sandbox).Why);
          try { k.SetValue("NoRecycleFiles", 1, RegistryValueKind.DWord); Assert.AreEqual(FilesBin.Why.Off, FilesBin.Of(b.Sandbox).Why); }
          finally { k.DeleteValue("NoRecycleFiles", false); }
        }
      }
    }

    [TestMethod]
    public void A_Bin_that_is_broken_is_not_trusted() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), bin = v + "\\$Recycle.Bin", s = b.File_(v + "\\a.txt", "a");
        if (b.There(bin)) Assert.Inconclusive("SKIPPED: Windows had made the Bin already");
        b.File_(bin, "not a folder");
        Assert.AreEqual(FilesBin.Why.Unknown, Core(s).Why);
        Alone(b, "a broken Bin", One(s));
      }
    }

    // ---- long paths ----

    static string Deep(FilesBox b, string at, int length) {
      string p = at;
      while (length - p.Length > 110) p += "\\" + new string('d', 50);
      return b.File_(p + "\\" + new string('n', length - p.Length - 5) + ".txt", "deep");
    }

    /// Inside the Bin these paths are longer still, well over 260.
    [TestMethod]
    [DataRow(true), DataRow(false)]
    public void The_longest_path_Core_allows_comes_back(bool inAFolder) {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), s = Deep(b, v + "\\f", FilesBin.LongestPath);
        Assert.AreEqual(FilesBin.LongestPath, s.Length);
        ThereAndBack(b, inAFolder ? "a folder with a long path in it" : "a file with a long path", One(inAFolder ? v + "\\f" : s));
      }
    }

    [TestMethod]
    [DataRow(FilesBin.LongestPath + 1), DataRow(262), DataRow(300), DataRow(400)]
    public void A_longer_path_is_refused(int length) {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), s = Deep(b, v + "\\f", length);
        var was = b.Tree(v + "\\f");
        Assert.AreEqual(FilesBin.Why.TooLong, Core(s).Why); Assert.AreEqual(FilesBin.Why.TooLong, Core(v + "\\f").Why);
        Same(was, b.Tree(v + "\\f"), "what was only looked at");
        Alone(b, "a folder with a path of " + length, One(v + "\\f"));
      }
    }

    // ---- which drive ----

    [TestMethod]
    public void A_link_in_a_folder_goes_as_a_link_however_big_its_target_is() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), real = b.Big(b.P("real\\kept.bin"), 30, 1), was = b.Tree(real)["."];
        b.File_(v + "\\f\\a.txt", "a"); b.Junction(v + "\\f\\link", b.P("real"));
        ThereAndBack(b, "a folder with a link in it", One(v + "\\f"));
        Assert.AreEqual(was, b.Tree(real)["."], "LOST through a link");
      }
    }

    /// Only looked at: nothing here is given to the engine.
    [TestMethod]
    public void A_place_whose_Bin_is_not_sure_is_refused() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100);
        b.File_(v + "\\in\\a.txt", "a"); b.Junction(b.P("jump"), v + "\\in");
        Assert.AreEqual(FilesBin.Why.Unknown, Core(b.P("jump") + "\\a.txt").Why, "through a link to another drive");
        Assert.AreEqual(FilesBin.Why.Unknown, Core(v).Why, "the folder a drive is mounted on");
        Assert.AreEqual(FilesBin.Why.Unknown, Core(b.Sandbox).Why, "a folder with a drive mounted inside it");
        char free = "QRSTUVWXY".First(c => !Directory.Exists(c + ":\\"));
        b.File_(b.P("plain\\a.txt"), "a");
        Subst(free + ": \"" + b.P("plain") + "\"");
        try {
          Assert.IsTrue(File.Exists(free + ":\\a.txt"), "the letter was not made");
          Assert.AreEqual(FilesBin.Why.Unknown, Core(free + ":\\a.txt").Why, "a letter that stands for a folder");
        } finally { Subst(free + ": /D"); }
      }
    }
    static void Subst(string args) { using (var p = Process.Start(new ProcessStartInfo("subst.exe", args) { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(15000); }

    [TestMethod]
    public void A_network_folder_has_no_Bin() {
      using (var b = FilesBox.ForEngine()) {
        string share = @"\\localhost\" + Environment.SystemDirectory[0] + @"$\Windows";
        if (!Directory.Exists(share)) Assert.Inconclusive("SKIPPED: this machine does not share its drive with itself");
        Assert.AreEqual(FilesBin.Why.NoBin, FilesBin.Of(share).Why);
      }
    }
  }
}
