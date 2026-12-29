// FilesBadCaseTests.cs - stopped, pulled away, refused by the drive: deletes, the Recycle Bin, restores, moves on one drive
// and renames, against the real engine in a box, on the cloud runner only. Each test compares every file's content on both
// sides, and holds what the engine told against it. A question from Windows fails the test (Quiet).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Mantle.Sidecar.Tests.Files.FilesEngineTests;

namespace Mantle.Sidecar.Tests.Files {
  [TestClass, DoNotParallelize]
  public class FilesBadCaseTests {
    static void Say(string text) { Shape.Note("files-engine.txt", "  " + text); }
    static string[] Small(FilesBox b, string rel, int n) { return Enumerable.Range(0, n).Select(i => b.File_(b.P(rel + "\\" + i.ToString("0000") + ".txt"), "text " + i)).ToArray(); }
    static string Leaf(string p) { return p.Substring(p.LastIndexOf('\\') + 1); }
    /// Runs `what` once, when some items are done and some are not.
    static Action<string, IDictionary> Midway(Action<string> what, Func<bool> done) {
      return (job, m) => { if (!done() && Convert.ToInt64(m["items"]) > 0 && Convert.ToInt64(m["items"]) < Convert.ToInt64(m["itemsTotal"]) * 9 / 10) what(job); };
    }
    static FilesBox.End Go(FilesBox b, string op, string[] items, string to, Action<string, IDictionary> on) {
      if (op != "rename") return b.Op(op, items, to, to == null ? null : "skip", confirmed: true, onProgress: on);
      var a = new Dictionary<string, object> { { "op", op }, { "items", items.Select(s => (object)new Dictionary<string, object> { { "src", s }, { "name", "new-" + Leaf(s) } }).ToArray() } };
      return b.Run("files.op", a, on);
    }

    /// What was told of each item is what the disk holds, and what is told as not done is whole where it was. Returns how many were done.
    static int TrueToTheDisk(FilesBox b, string op, FilesBox.End e, Dictionary<string, string> was, string to) {
      int done = 0;
      foreach (var i in e.Items) {
        string text = was[i.Src], put = op == "move" ? to + "\\" + Leaf(i.Src) : op == "rename" ? Path.GetDirectoryName(i.Src) + "\\new-" + Leaf(i.Src) : null;
        if (i.Ok) {
          done++;
          Assert.IsFalse(b.There(i.Src), "told as done and still there: " + Leaf(i.Src));
          if (put != null) Assert.AreEqual(text, b.Text(put), "LOST: " + Leaf(i.Src));
          if (op == "recycle") Assert.IsNotNull(i.Key, "LOST: gone without a key");
        } else {
          Assert.AreEqual(text, b.Text(i.Src), "LOST, or told wrongly: " + Leaf(i.Src) + " (" + i.Why + ")");
          if (put != null) Assert.IsFalse(b.There(put), "told as not done, and there is one at the other side");
        }
      }
      if (op == "recycle" && done > 0) {
        var back = Quiet(() => b.Bin("restore", e.Items.Where(i => i.Ok).Select(i => i.Key).ToArray()), "back");
        Assert.IsTrue(back.Ok, "LOST: " + back.Reason);
        foreach (var kv in was) Assert.AreEqual(kv.Value, b.Text(kv.Key), "LOST in the Bin: " + Leaf(kv.Key));
      }
      return done;
    }

    // ---- stopped halfway ----

    [TestMethod]
    [DataRow("delete"), DataRow("recycle"), DataRow("move"), DataRow("rename")]
    public void Stopping_between_items_tells_the_truth_about_each(string op) {
      using (var b = FilesBox.ForEngine()) {
        string[] items = Small(b, "f", 1200);
        string to = op == "move" ? b.Dir(b.P("to")) : null;
        var was = items.ToDictionary(p => p, p => b.Text(p));
        bool told = false;
        var e = Quiet(() => Go(b, op, items, to, Midway(job => { told = true; FilesBox.Cancel(job); }, () => told)), op);
        int done = TrueToTheDisk(b, op, e, was, to);
        Say("stopped with " + done + " of " + items.Length + " done");
        if (!told) Assert.Inconclusive("SKIPPED: the work was over before it could be stopped");
        NotOk(e); Assert.IsTrue(e.Aborted, "not told as stopped"); Assert.IsTrue(done > 0 && done < items.Length, "it was not stopped halfway: " + done);
      }
    }

    /// How many files are under the folder: 0 when it is gone, -1 when it changed while it was read.
    static int CountIn(string dir) {
      if (!Directory.Exists(dir)) return 0;
      try { return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length; }
      catch (IOException) { return -1; }
      catch (UnauthorizedAccessException) { return -1; }   // a folder that is just going
    }
    /// A delete stopped inside a folder is told as over while Windows' engine still has a file in flight: one that is listed can
    /// be gone when it is read. Wait until the number of files has held still, and say how many still went.
    static void HoldsStill(string dir) {
      const int stillMs = 500, limitMs = 10000;
      int first = CountIn(dir), last = first;
      Stopwatch all = Stopwatch.StartNew(), still = Stopwatch.StartNew();
      while (last < 0 || still.ElapsedMilliseconds < stillMs) {
        if (all.ElapsedMilliseconds > limitMs) Assert.Fail("files still went " + limitMs / 1000 + " s after the delete was told as over: " + first + " then, " + last + " now (-1: it changed while it was read)");
        Thread.Sleep(50);
        int now = CountIn(dir);
        if (now != last) { last = now; still.Restart(); }
      }
      if (last != first) Say("after it was told as over the files went from " + first + " to " + last);
    }

    /// One folder with much in it. On one drive the Bin and a move take it whole or not at all; a permanent delete stops where it is.
    [TestMethod]
    [DataRow("delete"), DataRow("recycle"), DataRow("move")]
    public void Stopping_inside_a_folder_leaves_what_is_left_whole(string op) {
      using (var b = FilesBox.ForEngine()) {
        for (int i = 0; i < 8; i++) Small(b, "f\\" + i, op == "delete" ? 750 : 250);
        string f = b.P("f"), to = op == "move" ? b.Dir(b.P("to")) : null;
        var was = b.Tree(f);
        // a delete is stopped only once files are gone: the first report comes while it still counts them
        Func<bool> begun = () => {
          if (op != "delete") return true;
          try { return Directory.GetFiles(f, "*", SearchOption.AllDirectories).Length < 6000; } catch (IOException) { return true; }
        };
        bool told = false;
        var e = Quiet(() => Go(b, op, One(f), to, (job, m) => { if (!told && begun()) { told = true; FilesBox.Cancel(job); } }), op);
        if (op == "delete") HoldsStill(f);
        var src = b.Tree(f);
        foreach (var kv in src) Assert.AreEqual(was[kv.Key], kv.Value, "changed: " + kv.Key);
        Say("stopped with " + src.Count + " of " + was.Count + " still there");
        if (e.Ok) Assert.IsFalse(b.There(f), "told as done and still there"); else Assert.IsTrue(b.There(f), "told as not done, and gone");
        if (op == "move") { if (e.Ok) Same(was, b.Tree(to + "\\f"), "what was moved"); else Same(was, src, "a move that did not happen"); }
        if (op == "recycle") {
          if (e.Items.Single().Key != null) Assert.IsTrue(Quiet(() => b.Bin("restore", e.Items.Single().Key), "back").Ok, "LOST");
          Same(was, b.Tree(f), "the folder");
        }
        if (!told || e.Ok) Assert.Inconclusive("SKIPPED: the work was over before it could be stopped; nothing was lost");
        if (op == "delete") {
          int files = Directory.GetFiles(f, "*", SearchOption.AllDirectories).Length;
          Assert.IsTrue(files > 0 && files < 6000, "it was not stopped halfway: " + files);
          Assert.IsTrue(Quiet(() => b.Op("delete", One(f), confirmed: true), "the rest").Ok, "the rest cannot be deleted");
          Assert.IsFalse(b.There(f));
        }
      }
    }

    [TestMethod]
    public void Stopping_a_restore_leaves_the_rest_in_the_Bin() {
      using (var b = FilesBox.ForEngine()) {
        string[] items = Small(b, "f", 800);
        var was = b.Tree(b.P("f"));
        var e = Quiet(() => b.Op("recycle", items), "in");
        Assert.IsTrue(e.Ok, e.Reason);
        bool told = false;
        var back = Quiet(() => b.Bin("restore", e.Items.Select(i => i.Key).ToArray(), Midway(job => { told = true; FilesBox.Cancel(job); }, () => told)), "stopped");
        var src = b.Tree(b.P("f"));
        foreach (var kv in src) Assert.AreEqual(was[kv.Key], kv.Value, "not whole: " + kv.Key);
        Assert.AreEqual(src.Count, back.Items.Count(i => i.Ok), "what was told is not what is there");
        Say("stopped with " + src.Count + " of " + items.Length + " back");
        if (back.Items.Any(i => !i.Ok)) Assert.IsTrue(Quiet(() => b.Bin("restore", back.Items.Where(i => !i.Ok).Select(i => i.Src).ToArray()), "the rest").Ok, "LOST");
        Same(was, b.Tree(b.P("f")), "the files");
        if (!told) Assert.Inconclusive("SKIPPED: the work was over before it could be stopped");
        Assert.IsTrue(back.Aborted && src.Count > 0 && src.Count < items.Length, "it was not stopped halfway");
      }
    }

    [TestMethod]
    [DataRow("copy", false, 30), DataRow("copy", false, 80), DataRow("copy", true, 30), DataRow("copy", true, 80), DataRow("move", true, 30), DataRow("move", true, 80)]
    public void Stopping_a_replace_further_on_never_costs_the_new_file(string op, bool otherDrive, int percent) {
      using (var b = FilesBox.ForEngine()) {
        string to = otherDrive ? Drive(b, 700) : b.Dir(b.P("to")), s = b.Big(b.P("a.bin"), 400, 3), d = b.File_(to + "\\a.bin", "old");
        string was = b.Tree(s)["."];
        long at = -1;
        var e = Quiet(() => b.Op(op, One(s), to, "replace", onProgress: (job, m) => {
          long total = Convert.ToInt64(m["total"]), now100 = total == 0 ? 0 : Convert.ToInt64(m["done"]) * 100 / total;
          if (at < 0 && now100 >= percent && now100 < 100) { at = now100; FilesBox.Cancel(job); }
        }), op + (otherDrive ? " across drives" : "") + " " + percent + "%");
        string now = b.There(d) ? b.Tree(d)["."] : null;
        Say("stopped at " + at + "%: the older file is " + (b.Text(d) == "old" ? "still there" : now == null ? "gone" : now == was ? "replaced whole" : "HALF REPLACED"));
        Assert.IsTrue((b.There(s) && b.Tree(s)["."] == was) || now == was, "LOST: the new file is whole on neither side");
        if (now != was && b.There(d)) Assert.AreEqual("old", b.Text(d), "a half-written file has the older one's name");
        if (e.Ok) Assert.AreEqual(was, now, "told as done");
        if (at < 0) Assert.Inconclusive("SKIPPED: no report came between " + percent + "% and the end");
      }
    }

    // ---- gone midway ----

    [TestMethod]
    [DataRow("delete"), DataRow("recycle"), DataRow("move"), DataRow("rename")]
    public void One_that_vanishes_midway_is_told_and_the_rest_is_done(string op) {
      using (var b = FilesBox.ForEngine()) {
        string[] items = Small(b, "f", 1200);
        string last = items.Last(), to = op == "move" ? b.Dir(b.P("to")) : null;
        var was = items.ToDictionary(p => p, p => b.Text(p));
        bool pulled = false;
        var e = Quiet(() => Go(b, op, items, to, Midway(job => { if (b.There(last)) { pulled = true; b.Remove(last); } }, () => pulled)), op);
        if (!pulled) Assert.Inconclusive("SKIPPED: the work was over before the file could be taken away");
        var it = e.Items.Single(i => i.Src == last);
        Say("the vanished one: " + (it.Ok ? "ok" : it.Why));
        Assert.IsFalse(it.Ok, "the vanished one was reported as done"); NotOk(e);
        Assert.IsFalse(b.There(last)); if (to != null) Assert.IsFalse(b.There(to + "\\" + Leaf(last)));
        e.Items.Remove(it); was.Remove(last);
        int done = TrueToTheDisk(b, op, e, was, to);
        Say(done + " of the other " + was.Count + " were done");
      }
    }

    // ---- a restore that meets something bad: what does not come back is still in the Bin, and comes back once it can ----

    static string Recycled(FilesBox b, string s) {
      var e = Quiet(() => b.Op("recycle", One(s)), "in");
      Assert.IsTrue(e.Ok && e.Items.Single().Key != null && !b.There(s), e.ToString());
      return e.Items.Single().Key;
    }
    static void BackLater(FilesBox b, FilesBox.End e, string key, string s, string was) {
      if (e.Refused != null || !e.Ok) { Assert.IsFalse(b.There(s), "told as not done, and there"); Assert.IsTrue(Quiet(() => b.Bin("restore", key), "later").Ok, "LOST: it does not come back once it can"); }
      Assert.AreEqual(was, b.Tree(s)["."]);
    }

    [TestMethod]
    public void A_restore_into_a_folder_that_may_not_be_written_keeps_it_in_the_Bin() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("f\\a.txt"), "a"), was = b.Tree(s)["."], key = Recycled(b, s);
        b.Deny(b.P("f"), FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories);
        FilesBox.End e;
        using (FilesBox.AsAPlainUser()) {
          if (FilesBox.Opens(b.P("f"), FileSystemRights.CreateFiles)) Assert.Inconclusive("SKIPPED: this account may write into a folder it is denied");
          e = Quiet(() => b.Bin("restore", key), "denied");
        }
        NotOk(e); b.Allow(b.P("f")); BackLater(b, e, key, s, was);
      }
    }

    [TestMethod]
    public void A_restore_of_something_in_use_keeps_it_in_the_Bin() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 100), s = b.File_(v + "\\f\\a.txt", "a"), was = b.Tree(s)["."], key = Recycled(b, s);
        if (!key.StartsWith(v + "\\", StringComparison.OrdinalIgnoreCase)) Assert.Inconclusive("SKIPPED: the Bin's own file is not inside the box");
        FilesBox.End e;
        using (b.Hold(key, FileShare.None, FileAccess.ReadWrite)) e = Quiet(() => b.Bin("restore", key), "in use");
        NotOk(e); BackLater(b, e, key, s, was);
      }
    }

    [TestMethod]
    public void A_restore_on_a_full_drive_loses_nothing() {
      using (var b = FilesBox.ForEngine()) {
        string v = Drive(b, 60), s = b.Big(v + "\\f\\a.bin", 2, 5), was = b.Tree(s)["."], key = Recycled(b, s);
        b.RemoveDir(v + "\\f");
        int n = 0;
        for (int size = 1 << 20; size >= 512; ) { try { b.Bytes(v + "\\fill\\" + n++ + ".bin", new byte[size]); } catch (IOException) { size /= 2; } }
        var e = Quiet(() => b.Bin("restore", key), "full");
        Say("on a full drive: " + (e.Ok ? "it came back" : "it stayed in the Bin"));
        if (!e.Ok) foreach (string k in b.Tree(v + "\\fill").Keys) b.Remove(v + "\\fill\\" + k);
        BackLater(b, e, key, s, was);
      }
    }

    [TestMethod]
    public void A_restore_whose_folder_is_a_file_now_changes_neither() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("f\\a.txt"), "a"), was = b.Tree(s)["."], key = Recycled(b, s);
        b.RemoveDir(b.P("f")); b.File_(b.P("f"), "a file now");
        var e = Quiet(() => b.Bin("restore", key), "a file in the way");
        Assert.AreEqual("a file now", b.Text(b.P("f")), "LOST: what is there now"); NotOk(e);
        b.Remove(b.P("f")); BackLater(b, e, key, s, was);
      }
    }

    /// Core lets nothing longer than this into the Bin, and a restore goes to the very same path, so this is the longest there is.
    [TestMethod]
    public void A_restore_to_the_longest_path_makes_its_folders_again() {
      using (var b = FilesBox.ForEngine()) {
        string dir = b.P("f");
        while (dir.Length < 200) dir += "\\" + new string('d', 20);
        string s = b.File_(dir + "\\" + new string('n', 255 - dir.Length - 5) + ".txt", "deep"), was = b.Tree(s)["."], key = Recycled(b, s);
        for (string d = dir; d.Length > b.Sandbox.Length; d = Path.GetDirectoryName(d)) b.RemoveDir(d);
        var e = Quiet(() => b.Bin("restore", key), "longest");
        BackLater(b, e, key, s, was);
        Assert.IsTrue(e.Ok, e.ToString());
      }
    }

    // ---- too long for a permanent delete ----

    [TestMethod]
    [DataRow(262, true), DataRow(262, false), DataRow(400, true), DataRow(400, false)]
    public void Deleting_a_path_that_is_too_long_is_done_or_told(int length, bool wholeFolder) {
      using (var b = FilesBox.ForEngine()) {
        string dir = b.P("f");
        b.File_(dir + "\\a.txt", "a");
        while (length - dir.Length > 110) dir += "\\" + new string('d', 50);
        string s = b.File_(dir + "\\" + new string('n', length - dir.Length - 5) + ".txt", "deep");
        var was = b.Tree(b.P("f"));
        string gone = wholeFolder ? b.P("f") : s;
        var e = Quiet(() => b.Op("delete", One(gone), confirmed: true), length + (wholeFolder ? " in a folder" : " itself"));
        var now = b.Tree(b.P("f"));
        foreach (var kv in now) Assert.AreEqual(was[kv.Key], kv.Value, "changed: " + kv.Key);
        bool told = e.Refused == null && e.Ok;
        Say(told ? "deleted" : "not deleted; " + now.Count + " of " + was.Count + " are still there");
        Assert.AreEqual(told, !b.There(gone), "what was told is not what is there: " + e);
        if (!wholeFolder) Assert.AreEqual("a", b.Text(b.P("f\\a.txt")), "LOST: another file");
      }
    }
  }
}
