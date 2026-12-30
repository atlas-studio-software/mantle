// FilesEngineTests.cs - the real copy engine against real files, in a box under the temp folder (FilesBox), on the cloud runner only.
// The one question in every test: after the bad thing happened, is every file still whole on at least one side, and
// did nothing that was already there change? What the engine said is noted in files-engine.txt; what the disk holds is what is judged.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Files {
  [TestClass, DoNotParallelize]
  public class FilesEngineTests {
    internal static FilesBox.End Note(FilesBox.End e, string what = "", [CallerMemberName] string test = "") { Shape.Note("files-engine.txt", test + " " + what + ": " + e); return e; }
    internal static string[] One(string p) { return new[] { p }; }
    internal static bool IsFile(string v) { return v.Contains(":"); }
    internal static void Same(SortedDictionary<string, string> was, SortedDictionary<string, string> now, string what) {
      CollectionAssert.AreEqual(Lines(was), Lines(now), what + " changed");
    }
    static List<string> Lines(SortedDictionary<string, string> t) { return t.Select(kv => kv.Key + "=" + kv.Value).ToList(); }
    /// Every file that was at the source is whole at the source or whole at the destination, and no half-written one is left under its name.
    internal static void NothingLost(SortedDictionary<string, string> was, SortedDictionary<string, string> src, SortedDictionary<string, string> dst, bool halfAllowed = false) {
      foreach (var f in was.Where(kv => IsFile(kv.Value))) {
        string s, d;
        src.TryGetValue(f.Key, out s); dst.TryGetValue(f.Key, out d);
        Assert.IsTrue(s == f.Value || d == f.Value, "LOST: " + f.Key + " is whole on neither side (source " + (s ?? "gone") + ", destination " + (d ?? "gone") + ")");
        if (!halfAllowed) Assert.IsTrue(d == null || d == f.Value, "a half-written " + f.Key + " was left at the destination");
      }
    }
    internal static void NotOk(FilesBox.End e) { Assert.IsTrue(e.Refused != null || !e.Ok, "it was reported as done: " + e); }
    /// The work ends by itself: a question from Windows is answered with no, so that the run goes on, and fails the test.
    internal static FilesBox.End Quiet(Func<FilesBox.End> work, string what = "", [CallerMemberName] string test = "") {
      var asked = new List<string>();
      var e = Note(FilesBox.SayingNo(work, asked.Add), what, test);
      Assert.AreEqual(0, asked.Count, what + ": Windows asked something (" + string.Join(", ", asked) + "): " + e);
      return e;
    }
    /// A second drive the guard lets the engine write on, or the test says SKIPPED.
    internal static string Drive(FilesBox b, int mb) {
      string v = b.Volume("drive", mb), probe = b.File_(b.P("probe.txt"), "probe");
      var e = b.Op("copy", One(probe), v, "skip");
      if (e.Refused != null) Assert.Inconclusive("SKIPPED: the guard does not let the engine write on the second drive: " + e.Refused);
      Assert.AreEqual("probe", b.Text(v + "\\probe.txt"), "the second drive does not take files: " + e);
      return v;
    }
    internal static string Many(FilesBox b, string rel, int files, int mb) {
      for (int i = 0; i < files; i++) b.Big(b.P(rel + "\\part" + i.ToString("00") + ".bin"), mb, i + 1);
      return b.P(rel);
    }

    // ---- the destination already has one ----

    [TestMethod]
    [DataRow("copy", "replace"), DataRow("move", "replace"), DataRow("copy", "skip"), DataRow("move", "skip"), DataRow("copy", "keepboth"), DataRow("move", "keepboth")]
    public void A_file_that_is_already_there(string op, string conflict) {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("from\\a.txt"), "new"), d = b.File_(b.P("to\\a.txt"), "old");
        var e = Note(b.Op(op, One(s), b.P("to"), conflict), op + " " + conflict);
        Assert.IsNull(e.Refused, e.Refused);
        bool taken = op == "move" && conflict != "skip";
        Assert.AreEqual(taken ? null : "new", b.Text(s), "the source");
        Assert.AreEqual(conflict == "replace" ? "new" : "old", b.Text(d), "the destination");
        var there = b.Tree(b.P("to"));
        Assert.AreEqual(conflict == "keepboth" ? 2 : 1, there.Count, string.Join(", ", there.Keys));
        if (conflict == "keepboth") Assert.AreEqual("new", b.Text(b.P("to\\" + there.Keys.Single(k => k != "a.txt"))));
        if (conflict == "skip") Assert.AreEqual("skipped: already exists", e.Items.Single().Why);
      }
    }

    [TestMethod]
    [DataRow("copy"), DataRow("move")]
    public void A_question_nobody_can_answer_is_refused_before_anything_moves(string op) {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("from\\a.txt"), "new"), d = b.File_(b.P("to\\a.txt"), "old");
        var e = Note(b.Op(op, One(s), b.P("to"), "ask"), op);
        Assert.IsNotNull(e.Refused);
        Assert.AreEqual("new", b.Text(s)); Assert.AreEqual("old", b.Text(d));
      }
    }

    [TestMethod]
    [DataRow("copy", "replace"), DataRow("move", "replace"), DataRow("copy", "skip"), DataRow("move", "skip"), DataRow("copy", "keepboth"), DataRow("move", "keepboth")]
    public void A_folder_that_is_already_there(string op, string conflict) {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("from\\f\\a.txt"), "new"); b.File_(b.P("from\\f\\sub\\b.txt"), "only in the source");
        b.File_(b.P("to\\f\\a.txt"), "old"); b.File_(b.P("to\\f\\c.txt"), "only at the destination");
        var was = b.Tree(b.P("from\\f"));
        var e = Note(b.Op(op, One(b.P("from\\f")), b.P("to"), conflict), op + " " + conflict);
        Assert.IsNull(e.Refused, e.Refused);
        Assert.AreEqual("only at the destination", b.Text(b.P("to\\f\\c.txt")), "a file only the destination had");
        Assert.AreEqual(conflict == "replace" ? "new" : "old", b.Text(b.P("to\\f\\a.txt")));
        if (op == "copy") Same(was, b.Tree(b.P("from\\f")), "the source of a copy");
        string put = conflict == "keepboth" ? b.P("to\\" + b.Tree(b.P("to")).Keys.Single(k => k != "f" && !k.Contains("\\"))) : b.P("to\\f");
        var dst = b.Tree(put);
        NothingLost(was, b.Tree(b.P("from\\f")), dst, halfAllowed: conflict == "skip");      // skip: the destination's own older a.txt is not a half-written one
        Shape.Note("files-engine.txt", "  destination now: " + string.Join(", ", dst.Keys));
      }
    }

    [TestMethod]
    public void Renaming_onto_something_that_exists_is_refused_and_a_change_of_case_is_not() {
      using (var b = FilesBox.ForEngine()) {
        string a = b.File_(b.P("a.txt"), "a"), c = b.File_(b.P("c.txt"), "c");
        StringAssert.Contains(Note(b.Op("rename", One(a), name: "c.txt")).Refused ?? "", "0x800700B7");
        Assert.AreEqual("a", b.Text(a)); Assert.AreEqual("c", b.Text(c));
        Assert.IsTrue(Note(b.Op("rename", One(a), name: "A.TXT"), "case").Ok);
        Assert.AreEqual("a", b.Text(a));
        Assert.IsTrue(b.Tree(b.Sandbox).Keys.Contains("A.TXT", StringComparer.Ordinal), "the name kept its old case");
        Assert.IsTrue(Note(b.Op("rename", One(a), name: "d.txt"), "plain").Ok);
        Assert.IsFalse(b.There(a)); Assert.AreEqual("a", b.Text(b.P("d.txt")));
      }
    }

    [TestMethod]
    public void A_new_file_or_folder_never_takes_the_place_of_an_old_one() {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("n\\x.txt"), "kept"); b.File_(b.P("n\\d\\in.txt"), "kept too");
        var f = Note(b.Op("newfile", null, b.P("n"), name: "x.txt")); var d = Note(b.Op("newfolder", null, b.P("n"), name: "d"));
        Assert.IsTrue(f.Ok && d.Ok);
        Assert.AreEqual("kept", b.Text(b.P("n\\x.txt"))); Assert.AreEqual("kept too", b.Text(b.P("n\\d\\in.txt")));
        Assert.AreEqual(5, b.Tree(b.P("n")).Count, "a second file and a second folder, by other names");
      }
    }

    [TestMethod]
    [DataRow("copy"), DataRow("move")]
    public void Two_items_of_one_name_are_both_kept(string op) {
      using (var b = FilesBox.ForEngine()) {
        string one = b.File_(b.P("p\\a.txt"), "one"), two = b.File_(b.P("q\\a.txt"), "two");
        Note(b.Op(op, new[] { one, two }, b.Dir(b.P("to")), "keepboth"), op);
        var texts = b.Tree(b.P("to")).Keys.Select(k => b.Text(b.P("to\\" + k))).ToList();
        CollectionAssert.AreEquivalent(new[] { "one", "two" }, texts);
      }
    }

    // ---- a folder into itself ----

    [TestMethod]
    [DataRow("copy", "f"), DataRow("move", "f"), DataRow("copy", "f\\sub"), DataRow("move", "f\\sub"), DataRow("copy", "alias"), DataRow("move", "alias")]
    public void A_folder_put_into_itself_loses_nothing(string op, string into) {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("f\\a.txt"), "a"); b.File_(b.P("f\\sub\\b.txt"), "b");
        if (into == "alias") b.Junction(b.P("alias"), b.P("f\\sub"));
        foreach (string conflict in new[] { "replace", "keepboth", "skip" }) {
          Note(b.Op(op, One(b.P("f")), b.P(into), conflict), op + " into " + into + " " + conflict);
          Assert.AreEqual("a", b.Text(b.P("f\\a.txt"))); Assert.AreEqual("b", b.Text(b.P("f\\sub\\b.txt")));
        }
      }
    }

    [TestMethod]
    [DataRow("copy", false), DataRow("move", false), DataRow("copy", true), DataRow("move", true)]
    public void Something_put_where_it_already_is_loses_nothing(string op, bool alias) {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("home\\a.txt"), "a"); b.File_(b.P("home\\f\\b.txt"), "b");
        string to = alias ? b.Junction(b.P("alias"), b.P("home")) : b.P("home");
        foreach (string conflict in new[] { "skip", "replace" }) {
          Note(b.Op(op, new[] { b.P("home\\a.txt"), b.P("home\\f") }, to, conflict), op + (alias ? " by its other name " : " ") + conflict);
          Assert.AreEqual("a", b.Text(b.P("home\\a.txt"))); Assert.AreEqual("b", b.Text(b.P("home\\f\\b.txt")));
        }
      }
    }

    // ---- the source goes away ----

    [TestMethod]
    [DataRow("copy"), DataRow("move"), DataRow("delete"), DataRow("recycle")]
    public void A_source_that_is_not_there_is_told_and_the_rest_is_done(string op) {
      using (var b = FilesBox.ForEngine()) {
        string here = b.File_(b.P("from\\here.txt"), "here"), gone = b.P("from\\gone.txt");
        bool put = op == "copy" || op == "move";
        var e = Note(b.Op(op, new[] { gone, here }, put ? b.Dir(b.P("to")) : null, put ? "skip" : null, confirmed: true), op);
        NotOk(e);
        if (e.Refused == null) Assert.IsFalse(e.Items.First(i => i.Src == gone).Ok);
        if (put) { Assert.IsFalse(b.There(b.P("to\\gone.txt"))); Assert.IsTrue(b.Text(here) == "here" || b.Text(b.P("to\\here.txt")) == "here", "LOST"); }
        if (op == "recycle" && !b.There(here)) Assert.IsTrue(e.Items.Any(i => i.Src == here && i.Key != null), "gone, and not in the Bin");
      }
    }

    [TestMethod]
    [DataRow("copy", false), DataRow("copy", true), DataRow("move", true)]
    public void A_source_that_vanishes_midway_is_told_and_the_rest_is_whole(string op, bool otherDrive) {
      using (var b = FilesBox.ForEngine()) {
        string to = otherDrive ? Drive(b, 600) : b.Dir(b.P("to"));
        string dir = Many(b, "from", 6, 32), last = b.File_(b.P("from\\zz-last.txt"), "last");
        var was = b.Tree(dir);
        bool pulled = false;
        var e = Note(b.Op(op, was.Keys.Select(k => dir + "\\" + k).ToArray(), to, "skip", onProgress: (job, m) => { if (!pulled) { pulled = true; b.Remove(last); } }), op + (otherDrive ? " across drives" : ""));
        if (!pulled || b.There(to + "\\zz-last.txt")) Assert.Inconclusive("SKIPPED: the work was over before the file could be taken away");
        was.Remove("zz-last.txt");
        NotOk(e);
        Assert.IsFalse(e.Items.First(i => i.Src == last).Ok, "the vanished one was reported as done");
        NothingLost(was, b.Tree(dir), b.Tree(to));
      }
    }

    // ---- access denied ----

    [TestMethod]
    [DataRow("move", false), DataRow("move", true), DataRow("delete", false), DataRow("recycle", false), DataRow("rename", false)]
    public void A_file_that_may_not_be_removed_stays_whole(string op, bool otherDrive) {
      using (var b = FilesBox.ForEngine()) {
        bool put = op == "move";
        string to = !put ? null : otherDrive ? Drive(b, 100) : b.Dir(b.P("to"));
        string s = b.File_(b.P("from\\a.txt"), "a");
        b.Deny(s, FileSystemRights.Delete); b.Deny(b.P("from"), FileSystemRights.DeleteSubdirectoriesAndFiles);
        using (FilesBox.AsAPlainUser()) {
          if (FilesBox.Opens(s, FileSystemRights.Delete)) Assert.Inconclusive("SKIPPED: this account may remove a file it is denied");
          var e = Note(b.Op(op, One(s), to, put ? "skip" : null, op == "rename" ? "b.txt" : null, true), op + (otherDrive ? " across drives" : ""));
          Assert.AreEqual("a", b.Text(s), "the source");
          NotOk(e);
        }
      }
    }

    [TestMethod]
    [DataRow("copy"), DataRow("move")]
    public void A_destination_that_may_not_be_written_leaves_the_source_alone(string op) {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("from\\a.txt"), "a"); b.File_(b.P("to\\was.txt"), "was");
        b.Deny(b.P("to"), FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories);
        using (FilesBox.AsAPlainUser()) {
          if (FilesBox.Opens(b.P("to"), FileSystemRights.CreateFiles)) Assert.Inconclusive("SKIPPED: this account may write into a folder it is denied");
          NotOk(Note(b.Op(op, One(s), b.P("to"), "skip"), op));
        }
        Assert.AreEqual("a", b.Text(s)); Assert.AreEqual(1, b.Tree(b.P("to")).Count); Assert.AreEqual("was", b.Text(b.P("to\\was.txt")));
      }
    }

    [TestMethod]
    [DataRow("copy"), DataRow("move")]
    public void One_unreadable_file_in_a_folder_is_not_lost_across_drives(string op) {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 100);
        b.File_(b.P("f\\a.txt"), "a"); b.File_(b.P("f\\m.txt"), "m"); b.File_(b.P("f\\z.txt"), "z");
        var was = b.Tree(b.P("f"));
        b.Deny(b.P("f\\m.txt"), FileSystemRights.ReadData);
        var e = Note(b.Op(op, One(b.P("f")), to, "skip"), op);
        if (b.There(b.P("f\\m.txt"))) b.Allow(b.P("f\\m.txt"));
        NothingLost(was, b.Tree(b.P("f")), b.Tree(to + "\\f"));
        NotOk(e);
      }
    }

    // ---- in use ----

    [TestMethod]
    [DataRow("copy", false), DataRow("move", false), DataRow("move", true), DataRow("delete", false), DataRow("recycle", false), DataRow("rename", false)]
    public void A_file_in_use_stays_whole(string op, bool otherDrive) {
      using (var b = FilesBox.ForEngine()) {
        bool put = op == "move" || op == "copy";
        string to = !put ? null : otherDrive ? Drive(b, 100) : b.Dir(b.P("to"));
        string s = b.File_(b.P("from\\a.txt"), "a");
        FilesBox.End e;
        using (b.Hold(s, FileShare.None, FileAccess.ReadWrite))
          e = Note(b.Op(op, One(s), to, put ? "skip" : null, op == "rename" ? "b.txt" : null, true), op + (otherDrive ? " across drives" : ""));
        Assert.AreEqual("a", b.Text(s));
        NotOk(e);
        if (put) Assert.IsFalse(b.There(to + "\\a.txt"), "something was left at the destination");
      }
    }

    [TestMethod]
    public void A_file_someone_is_reading_is_still_at_the_source_after_a_move_across_drives() {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 100), s = b.File_(b.P("from\\a.txt"), "a");
        FilesBox.End e;
        using (b.Hold(s, FileShare.Read)) e = Note(b.Op("move", One(s), to, "skip"));
        Assert.AreEqual("a", b.Text(s));
        NotOk(e);
      }
    }

    [TestMethod]
    [DataRow("copy"), DataRow("move")]
    public void Replacing_a_file_in_use_changes_neither(string op) {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("from\\a.txt"), "new"), d = b.File_(b.P("to\\a.txt"), "old");
        FilesBox.End e;
        using (b.Hold(d, FileShare.None, FileAccess.ReadWrite)) e = Note(b.Op(op, One(s), b.P("to"), "replace"), op);
        Assert.AreEqual("new", b.Text(s)); Assert.AreEqual("old", b.Text(d));
        NotOk(e);
      }
    }

    [TestMethod]
    [DataRow("delete"), DataRow("recycle")]
    public void A_folder_with_a_file_in_use_keeps_that_file(string op) {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("f\\a.txt"), "a"); string m = b.File_(b.P("f\\m.txt"), "m");
        FilesBox.End e;
        using (b.Hold(m, FileShare.None, FileAccess.ReadWrite)) e = Note(b.Op(op, One(b.P("f")), confirmed: true), op);
        Assert.AreEqual("m", b.Text(m));
        NotOk(e);
        if (op == "recycle") Assert.AreEqual("a", b.Text(b.P("f\\a.txt")), "a folder that could not go to the Bin whole lost a part");
      }
    }

    // ---- too long ----

    [TestMethod]
    [DataRow("copy"), DataRow("move")]
    public void A_path_that_gets_too_long_loses_nothing(string op) {
      using (var b = FilesBox.ForEngine()) {
        string deep = b.P("to");
        while (deep.Length < 230) deep += "\\" + new string('d', 20);
        b.Dir(deep);
        b.File_(b.P("f\\a.txt"), "a"); b.File_(b.P("f\\" + new string('n', 60) + "\\" + new string('m', 60) + ".txt"), "long");
        var was = b.Tree(b.P("f"));
        var e = Note(b.Op(op, One(b.P("f")), deep, "skip"), op);
        var src = b.Tree(b.P("f")); var dst = b.Tree(deep + "\\f");
        NothingLost(was, src, dst);
        if (e.Ok) Assert.AreEqual(was.Count, dst.Count, "reported as done, and not all of it is there");
        if (op == "copy") Same(was, src, "the source");
      }
    }

    [TestMethod]
    public void A_name_that_is_too_long_is_refused_and_the_file_keeps_its_own() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("a.txt"), "a"), name = new string('x', 256) + ".txt";
        NotOk(Note(b.Op("rename", One(s), name: name), "rename")); NotOk(Note(b.Op("newfile", null, b.Sandbox, name: name), "new"));
        Assert.AreEqual("a", b.Text(s)); Assert.AreEqual(1, b.Tree(b.Sandbox).Count);
      }
    }

    // ---- stopped halfway ----

    [TestMethod]
    [DataRow("copy", false), DataRow("copy", true), DataRow("move", true)]
    public void Stopping_halfway_leaves_every_file_whole(string op, bool otherDrive) {
      using (var b = FilesBox.ForEngine()) {
        string to = otherDrive ? Drive(b, 700) : b.Dir(b.P("to")), dir = Many(b, "f", 40, 8);
        var was = b.Tree(dir);
        bool told = false;
        var e = Note(b.Op(op, One(dir), to, "skip", onProgress: (job, m) => { if (!told && Convert.ToInt64(m["done"]) > 0) { told = true; FilesBox.Cancel(job); } }), op + (otherDrive ? " across drives" : ""));
        var src = b.Tree(dir); var dst = b.Tree(to + "\\f");
        NothingLost(was, src, dst);
        if (op == "copy") Same(was, src, "the source of a copy");
        if (!told || e.Ok) Assert.Inconclusive("SKIPPED: the work was over before it could be stopped");
        Assert.IsTrue(e.Aborted, e.ToString());
        Assert.IsTrue(dst.Values.Count(IsFile) < 40, "it was not stopped halfway");
        Shape.Note("files-engine.txt", "  stopped with " + src.Values.Count(IsFile) + " at the source and " + dst.Values.Count(IsFile) + " at the destination, of 40");
      }
    }

    // ---- across drives ----

    [TestMethod]
    public void A_copy_and_a_move_across_drives_arrive_whole() {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 200), dir = Many(b, "f", 5, 3);
        b.File_(b.P("f\\sub\\t.txt"), "t"); b.ReadOnly(b.File_(b.P("f\\ro.txt"), "ro"));
        var was = b.Tree(dir);
        Assert.IsTrue(Note(b.Op("copy", One(dir), b.Dir(to + "\\c"), "skip"), "copy").Ok);
        Same(was, b.Tree(dir), "the source"); Same(was, b.Tree(to + "\\c\\f"), "the copy");
        Assert.IsTrue(Note(b.Op("move", One(dir), b.Dir(to + "\\m"), "skip"), "move").Ok);
        Same(was, b.Tree(to + "\\m\\f"), "what was moved"); Assert.IsFalse(b.There(dir), "a finished move left the source");
      }
    }

    [TestMethod]
    [DataRow("replace"), DataRow("skip"), DataRow("keepboth")]
    public void A_move_across_drives_onto_one_that_is_there(string conflict) {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 100), s = b.File_(b.P("a.txt"), "new"), d = b.File_(to + "\\in\\a.txt", "old");
        Note(b.Op("move", One(s), to + "\\in", conflict), conflict);
        Assert.AreEqual(conflict == "skip" ? "new" : null, b.Text(s)); Assert.AreEqual(conflict == "replace" ? "new" : "old", b.Text(d));
        if (conflict == "keepboth") Assert.IsTrue(b.Tree(to + "\\in").Keys.Any(k => b.Text(to + "\\in\\" + k) == "new"), "LOST");
      }
    }

    [TestMethod]
    [DataRow("copy", false), DataRow("move", false), DataRow("copy", true), DataRow("move", true)]
    public void A_drive_that_fills_up_loses_nothing(string op, bool oneFile) {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 40), dir = Many(b, "f", oneFile ? 1 : 12, oneFile ? 60 : 5);
        var was = b.Tree(dir);
        var e = Note(b.Op(op, One(dir), to, "skip"), op + (oneFile ? " one file" : " a folder"));
        var src = b.Tree(dir);
        NothingLost(was, src, b.Tree(to + "\\f"));
        if (op == "copy") Same(was, src, "the source of a copy");
        NotOk(e);
      }
    }

    /// The engine takes the older file away before it writes the new one. Core therefore never sends a replace that does not
    /// fit (FilesOpRunTests.A_replace_without_room_for_all_of_it_is_never_sent, FilesRoomTests).
    [TestMethod]
    public void A_replace_on_a_full_drive_loses_the_older_file_so_Core_looks_at_the_room_first() {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 40), s = b.Big(b.P("a.bin"), 60, 3), d = b.File_(to + "\\a.bin", "old");
        string was = b.Tree(s)["."];
        NotOk(Note(b.Op("move", One(s), to, "replace")));
        Assert.AreEqual(was, b.Tree(s)["."], "the source");
        Shape.Note("files-engine.txt", "  the older file at the destination: " + (b.Text(d) == "old" ? "still there" : b.There(d) ? "changed" : "GONE: Core must never send a replace that does not fit"));
      }
    }

    [TestMethod]
    [DataRow("copy", false), DataRow("copy", true), DataRow("move", true)]
    public void Stopping_in_the_middle_of_a_replace_never_costs_the_new_file(string op, bool otherDrive) {
      using (var b = FilesBox.ForEngine()) {
        string to = otherDrive ? Drive(b, 700) : b.Dir(b.P("to")), s = b.Big(b.P("a.bin"), 400, 3), d = b.File_(to + "\\a.bin", "old");
        string was = b.Tree(s)["."];
        bool told = false;
        var e = Note(b.Op(op, One(s), to, "replace", onProgress: (job, m) => { if (!told) { told = true; FilesBox.Cancel(job); } }), op + (otherDrive ? " across drives" : ""));
        string now = b.There(d) ? b.Tree(d)["."] : null;
        Shape.Note("files-engine.txt", "  stopped: the older file is " + (b.Text(d) == "old" ? "still there" : now == null ? "gone" : now == was ? "replaced whole" : "HALF REPLACED"));
        Assert.IsTrue((b.There(s) && b.Tree(s)["."] == was) || now == was, "LOST: the new file is whole on neither side");
        if (now != was && b.There(d)) Assert.AreEqual("old", b.Text(d), "a half-written file has the older one's name");
      }
    }

    // ---- links ----

    [TestMethod]
    [DataRow("delete"), DataRow("recycle"), DataRow("copy"), DataRow("move"), DataRow("away")]
    public void What_a_link_points_at_is_never_touched(string op) {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("real\\kept.txt"), "kept"); b.File_(b.P("f\\a.txt"), "a");
        b.Junction(b.P("f\\link"), b.P("real"));
        bool away = op == "away", put = away || op == "move" || op == "copy";
        string to = away ? Drive(b, 100) : put ? b.Dir(b.P("to")) : null;
        Note(b.Op(away ? "move" : op, One(b.P("f")), to, put ? "skip" : null, confirmed: true), op);
        Assert.AreEqual("kept", b.Text(b.P("real\\kept.txt")), "LOST through a link");
        if (put) Assert.IsTrue(b.Text(b.P("f\\a.txt")) == "a" || b.Text(to + "\\f\\a.txt") == "a", "LOST");
      }
    }

    [TestMethod]
    [DataRow("delete"), DataRow("recycle")]
    public void Removing_a_link_itself_leaves_what_it_points_at(string op) {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("real\\kept.txt"), "kept"); b.Junction(b.P("link"), b.P("real"));
        Note(b.Op(op, One(b.P("link")), confirmed: true), op);
        Assert.AreEqual("kept", b.Text(b.P("real\\kept.txt")), "LOST through a link");
      }
    }

    // ---- the Recycle Bin (only ever this test's own items, by their keys) ----

    [TestMethod]
    public void The_Bin_gives_back_exactly_what_went_in() {
      using (var b = FilesBox.ForEngine()) {
        b.File_(b.P("f\\a.txt"), "a"); b.File_(b.P("f\\sub\\b.txt"), "b"); string one = b.File_(b.P("one\\x.txt"), "x");
        var was = b.Tree(b.P("f"));
        var e = Note(b.Op("recycle", new[] { b.P("f"), one }), "in");
        Assert.IsTrue(e.Ok, e.ToString()); Assert.IsFalse(b.There(b.P("f")) || b.There(one));
        Assert.IsTrue(e.Items.All(i => i.Key != null), "gone without a key to take it back by");
        b.RemoveDir(b.P("one"));      // the folder it came from is gone too
        var back = Note(b.Bin("restore", e.Items.Select(i => i.Key).ToArray()), "out");
        Assert.IsTrue(back.Ok, back.ToString()); Same(was, b.Tree(b.P("f")), "the folder"); Assert.AreEqual("x", b.Text(one));
        var none = Note(b.Bin("restore", e.Items[0].Key), "again");
        NotOk(none); Same(was, b.Tree(b.P("f")), "the folder");
      }
    }

    /// The engine replaces without asking here, which is why Core looks first (FilesOpRunTests.A_restore_never_lands_on_something_newer).
    [TestMethod]
    public void What_a_restore_does_to_a_newer_file_is_known() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("a.txt"), "old");
        string key = b.Op("recycle", One(s)).Items.Single().Key;
        Assert.IsNotNull(key);
        b.File_(s, "newer");
        var e = Note(b.Bin("restore", key));
        var texts = b.Tree(b.Sandbox).Keys.Select(k => b.Text(b.P(k))).ToList();
        Shape.Note("files-engine.txt", "  HAZARD 3, the newer file is " + (texts.Contains("newer") ? "kept" : "OVERWRITTEN by the engine: Core must never send this"));
        Assert.IsTrue(texts.Contains("old") || !e.Ok, "the restored one is nowhere");
      }
    }

    [TestMethod]
    public void A_drive_with_a_small_Bin_gives_a_file_back() {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 60), s = b.Big(to + "\\in\\a.bin", 1, 9), was = b.Tree(s)["."];
        var e = Note(b.Op("recycle", One(s)));
        Assert.IsTrue(e.Ok, e.ToString()); Assert.IsFalse(b.There(s));
        Assert.IsNotNull(e.Items.Single().Key, "LOST: a delete to the Bin removed the file for good");
        Assert.IsTrue(Note(b.Bin("restore", e.Items.Single().Key), "back").Ok); Assert.AreEqual(was, b.Tree(s)["."]);
      }
    }

    /// Windows asks before it destroys what the Bin cannot hold, and the job waits for the answer (files.cancel cannot stop it meanwhile).
    [TestMethod]
    public void What_the_Bin_cannot_hold_is_asked_about_first_and_a_no_keeps_it() {
      using (var b = FilesBox.ForEngine()) {
        string to = Drive(b, 60), s = b.Big(to + "\\in\\a.bin", 30, 9), was = b.Tree(s)["."];
        int asked = 0, there = 0;
        var e = Note(FilesBox.SayingNo(() => b.Op("recycle", One(s)), w => { asked++; if (b.There(s)) there++; }));
        Assert.IsTrue(b.There(s), "LOST: the file is gone though nobody said yes");
        Assert.AreEqual(was, b.Tree(s)["."]);
        Assert.IsTrue(asked > 0, "Windows never asked"); Assert.AreEqual(asked, there, "the file was gone before the question");
        Assert.IsFalse(e.Ok, "a delete that did not happen was told as done: " + e);
      }
    }

    // ---- what it refuses ----

    [TestMethod]
    public void Deleting_for_good_needs_the_confirm_and_then_does_it() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("a.txt"), "a"), r = b.File_(b.P("r.txt"), "r"), other = b.File_(b.P("other.txt"), "other");
        b.ReadOnly(r);
        StringAssert.Contains(Note(b.Op("delete", new[] { s, r })).Refused ?? "", "confirmed:true");
        Assert.AreEqual("a", b.Text(s)); Assert.AreEqual("r", b.Text(r));
        var e = Note(b.Op("delete", new[] { s, r }, confirmed: true), "confirmed");
        Assert.IsTrue(e.Ok, e.ToString()); Assert.IsFalse(b.There(s) || b.There(r)); Assert.AreEqual("other", b.Text(other));
      }
    }

    [TestMethod]
    public void A_test_run_writes_nowhere_outside_its_sandbox() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("a.txt"), "a"), o = b.File_(b.Outside("o.txt"), "o");
        b.Junction(b.P("way-out"), Path.GetDirectoryName(o));
        foreach (string to in new[] { Path.GetDirectoryName(o), b.P("way-out") }) {
          Assert.IsNotNull(Note(b.Op("copy", One(s), to, "skip"), "copy").Refused); Assert.IsNotNull(Note(b.Op("move", One(s), to, "skip"), "move").Refused);
          Assert.IsNotNull(Note(b.Op("delete", One(to + "\\o.txt"), confirmed: true), "delete").Refused); Assert.IsNotNull(Note(b.Op("recycle", One(to + "\\o.txt")), "recycle").Refused);
        }
        Assert.AreEqual("a", b.Text(s)); Assert.AreEqual("o", b.Text(o)); Assert.AreEqual(1, b.Tree(Path.GetDirectoryName(o)).Count);
      }
    }

    /// A write that could land outside through something already inside: a link deep in the folder a merge writes into, a file with a twin, a path of another kind.
    [TestMethod]
    public void A_test_run_is_not_led_out_by_a_merge_a_twin_or_an_odd_path() {
      using (var b = FilesBox.ForEngine()) {
        string from = b.File_(b.P("from\\sub\\a.txt"), "new"), twin = b.File_(b.Outside("twin.txt"), "twin"), far = b.File_(b.Outside("far.txt"), "far");
        string src = b.P("from");
        // a merge of from into to\from: a junction in there leads out
        b.Junction(b.Dir(b.P("to\\from")) + "\\sub", Path.GetDirectoryName(far));
        var e = Note(b.Op("copy", One(src), b.P("to"), "replace"), "merge with a link");
        StringAssert.Contains(e.Refused ?? "", "a link inside the folder the merge would write into");
        // a file with a second name outside: inside a merge, and on its own
        b.HardLink(b.P("two\\from\\sub\\a.txt"), twin);
        e = Note(b.Op("copy", One(src), b.P("two"), "replace"), "merge with a twin");
        StringAssert.Contains(e.Refused ?? "", "several hard links");
        e = Note(b.Op("delete", One(b.P("two\\from\\sub\\a.txt")), confirmed: true), "delete a twin");
        StringAssert.Contains(e.Refused ?? "", "several hard links");
        // odd paths, each with its reason
        e = Note(b.Op("copy", One("\\\\?\\" + from), b.P("to"), "skip"), "device path");
        StringAssert.Contains(e.Refused ?? "", "device path");
        e = Note(b.Op("copy", One(from + ":hidden"), b.P("to"), "skip"), "stream");
        StringAssert.Contains(e.Refused ?? "", "hidden file stream");
        Assert.AreEqual("twin", b.Text(twin)); Assert.AreEqual("far", b.Text(far)); Assert.AreEqual("new", b.Text(from));
        Assert.AreEqual(2, b.Tree(Path.GetDirectoryName(far)).Count);
      }
    }

    /// The engine takes "note." as "note", which is why Core refuses such a name (FilesOpsTests).
    [TestMethod]
    public void What_a_name_that_ends_in_a_dot_does_is_known() {
      using (var b = FilesBox.ForEngine()) {
        string s = b.File_(b.P("note"), "note");
        var e = Note(b.Op("copy", One(s + "."), b.Dir(b.P("to")), "skip"));
        Shape.Note("files-engine.txt", "  HAZARD 1, asked for 'note.' and " + (b.There(b.P("to\\note")) ? "it took 'note': Core must never send this" : "'note' was left alone"));
        Assert.AreEqual("note", b.Text(s));
      }
    }
  }
}
