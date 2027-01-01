// LeftNoteTests.cs - what a starting helper takes from the note the helper before it left (ShellState.ReadLeftNote, a part of
// ../../src/Mantle.Sidecar/native-edits.xml). The rule only: no test here reads or changes this PC's taskbar.
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class LeftNoteTests {
    const int Visible = 2, Hidden = 3, HiddenOnly = 1;   // ABS_ALWAYSONTOP, both bits, ABS_AUTOHIDE

    static string Note(string abm = "2", string autohide = "true", string restored = "false", string area = "[0,0,1920,1032]") {
      return "{\"writtenAt\":\"2026-01-01T00:00:00.000Z\",\"pid\":1,\"units\":\"physical\",\"original\":{\"abmState\":" + abm +
             ",\"workarea\":" + area + "},\"changed\":{\"autohide\":" + autohide +
             ",\"appbars\":[],\"taskbarRegion\":false},\"restored\":" + restored + "}\n";
    }

    static ShellState.LeftNote Read(string text, int now = Hidden, bool passive = false) {
      return ShellState.ReadLeftNote(text, now, passive);
    }

    static void AsBefore(ShellState.LeftNote r, bool said, string what) {
      Assert.IsFalse(r.Adopt, what + ": adopted");
      Assert.IsFalse(r.HasWorkArea, what + ": took the work area");
      Assert.AreEqual(said, r.Line != null, what + ": the log line");
      if (said) {
        Assert.AreEqual("warn", r.Level, what);
        StringAssert.Contains(r.Line, "the helper before this one", what);
      }
    }

    [TestMethod]
    public void Auto_hide_that_Mantle_set_keeps_the_original_of_the_helper_before() {
      foreach (int now in new[] { Hidden, HiddenOnly }) {
        ShellState.LeftNote r = Read(Note(), now);
        Assert.IsTrue(r.Adopt);
        Assert.AreEqual(Visible, r.AbmState);
        Assert.AreEqual("info", r.Level);
        StringAssert.Contains(r.Line, "the helper before this one");
        Assert.IsTrue(r.HasWorkArea);
        Assert.AreEqual("0,0,1920,1032", r.WorkArea.left + "," + r.WorkArea.top + "," + r.WorkArea.right + "," + r.WorkArea.bottom);
      }
      ShellState.LeftNote zero = Read(Note(abm: "0"));
      Assert.IsTrue(zero.Adopt, "0 is a visible taskbar too");
      Assert.AreEqual(0, zero.AbmState);
    }

    [TestMethod]
    public void No_note_says_nothing_and_changes_nothing() {
      AsBefore(Read(null), false, "no note");
    }

    [TestMethod]
    public void A_note_that_cannot_be_read_changes_nothing_and_is_said_once() {
      foreach (string text in new[] { "", "{\"original\":{\"abmSt", "not json", "[]", "7", "null" }) AsBefore(Read(text), true, "'" + text + "'");
      foreach (string text in new[] { "{}", Note(autohide: "1"), Note(autohide: "null"), Note(restored: "\"false\""),
                                      "{\"changed\":{\"autohide\":true},\"restored\":false}", "{\"original\":3,\"changed\":[],\"restored\":false}" })
        AsBefore(Read(text), true, text);
    }

    [TestMethod]
    public void A_taskbar_its_owner_keeps_on_auto_hide_is_never_taken_for_Mantles() {
      AsBefore(Read(Note(abm: "3", autohide: "false")), false, "changed.autohide false");
      AsBefore(Read(Note(abm: "2", autohide: "false")), false, "turned on by the owner while Mantle ran");
      AsBefore(Read(Note(restored: "true")), false, "given back already");
      AsBefore(Read(Note(abm: "3")), true, "the original was on auto-hide");
      AsBefore(Read(Note(abm: "1")), true, "the original was on auto-hide, without the other bit");
    }

    [TestMethod]
    public void A_taskbar_that_is_visible_now_is_read_as_it_is() {
      AsBefore(Read(Note(), Visible), false, "visible now");
      AsBefore(Read(Note(), 0), false, "visible now, no bit at all");
    }

    [TestMethod]
    public void An_original_that_no_taskbar_has_is_not_taken() {
      foreach (string abm in new[] { "-1", "4", "2.5", "1e300", "\"2\"", "true", "null", "[2]" }) AsBefore(Read(Note(abm: abm)), true, "abmState " + abm);
    }

    [TestMethod]
    public void An_odd_work_area_is_left_out_and_the_taskbar_is_still_taken() {
      foreach (string area in new[] { "[]", "[0,0,1920]", "[0,0,0,1032]", "[0,1032,1920,0]", "[0,0,1920.5,1032]", "[0,0,1e300,1032]", "[0,0,\"1920\",1032]", "null", "7" }) {
        ShellState.LeftNote r = Read(Note(area: area));
        Assert.IsTrue(r.Adopt, area);
        Assert.IsFalse(r.HasWorkArea, area);
      }
      Assert.IsTrue(Read(Note(area: "[-1920,-40,0,1000]")).HasWorkArea, "a screen left of the first one");
    }

    [TestMethod]
    public void A_passive_helper_takes_nothing() {
      AsBefore(Read(Note(), Hidden, true), false, "passive");
      AsBefore(Read("not json", Hidden, true), false, "passive, a broken note");
    }
  }
}
