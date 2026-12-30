// EmojiRulesTests.cs (lane n-prove-snap) - which keys the emoji picker takes while it is open, and what sidecar/Emoji.cs says
// no to, through the sidecar's own dispatcher. `emoji.verdict` is a pure decision; every other case ends before any window is
// looked at or any key is sent. Parity rows: EMO-010, 011, 013, 020, 024, 042.
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.ClipEmoji {
  [TestClass]
  public class EmojiRulesTests {
    const long NoWindow = 0x7FFFFFF2;

    static string Run(string cmd, JsonObject args, out IDictionary answer) {
      object result;
      string err = InProcess.Run(cmd, (Dictionary<string, object>)Mantle.Json.Parse(args.ToJsonString()), out result);
      answer = result as IDictionary;
      return err;
    }

    static string Verdict(int vk, params string[] with) {
      var a = new JsonObject { ["vk"] = vk };
      foreach (string w in with) a[w.TrimStart('!')] = !w.StartsWith("!");
      IDictionary r;
      Assert.IsNull(Run("emoji.verdict", a, out r));
      return string.Join("+", new[] { "swallow", "report", "lost", "end" }.Where(k => (bool)r[k]));
    }

    [DataTestMethod]
    [DataRow(0x41, null)] [DataRow(0x5A, null)] [DataRow(0x30, null)] [DataRow(0x39, null)]            // A Z 0 9
    [DataRow(0xBE, null)] [DataRow(0xBA, null)] [DataRow(0xDE, null)] [DataRow(0xE2, null)]            // . ; ' and the key beside left Shift
    [DataRow(0x60, null)] [DataRow(0x69, null)] [DataRow(0x6B, null)] [DataRow(0x6F, null)] [DataRow(0x20, null)]   // number pad 0 9 + /, Space
    [DataRow(0x08, "Backspace")] [DataRow(0x2E, "Delete")] [DataRow(0x09, "Tab")] [DataRow(0x0D, "Enter")]
    [DataRow(0x25, "ArrowLeft")] [DataRow(0x26, "ArrowUp")] [DataRow(0x27, "ArrowRight")] [DataRow(0x28, "ArrowDown")]
    [DataRow(0x21, "PageUp")] [DataRow(0x22, "PageDown")] [DataRow(0x24, "Home")] [DataRow(0x23, "End")]
    public void A_key_the_picker_uses_is_taken_and_told_and_with_Ctrl_Alt_or_Win_it_is_the_apps(int vk, string name) {
      Assert.AreEqual("swallow+report", Verdict(vk));
      foreach (string held in new[] { "ctrl", "alt", "win" }) Assert.AreEqual("", Verdict(vk, held), "with " + held);
      IDictionary r;
      Run("emoji.verdict", new JsonObject { ["vk"] = vk }, out r);
      Assert.AreEqual(name, r["key"]);
    }

    [DataTestMethod]
    [DataRow(0x70)] [DataRow(0x74)] [DataRow(0x7B)]                                    // F1 F5 F12
    [DataRow(0x10)] [DataRow(0xA0)] [DataRow(0x11)] [DataRow(0x12)] [DataRow(0x5B)]    // Shift, Ctrl, Alt, Win
    [DataRow(0xAD)] [DataRow(0xAF)] [DataRow(0xB3)] [DataRow(0x14)] [DataRow(0x2C)]    // mute, louder, play, Caps Lock, Print Screen
    public void Every_other_key_goes_to_the_app(int vk) => Assert.AreEqual("", Verdict(vk));

    [TestMethod]
    public void The_first_key_after_another_window_came_to_the_front_is_that_windows_and_ends_the_watch() {
      Assert.AreEqual("lost+end", Verdict(0x41, "!fgOk"));
      Assert.AreEqual("lost+end", Verdict(0x1B, "!fgOk"));
      Assert.AreEqual("", Verdict(0x41, "fgIsPanel"));   // the panel reads its own keys
    }

    [TestMethod]
    public void Esc_is_taken_and_ends_the_watch_at_once_and_a_taken_key_is_let_go_as_a_whole() {
      Assert.AreEqual("swallow+report+end", Verdict(0x1B));
      Assert.AreEqual("swallow", Verdict(0x41, "!down", "held"));
      Assert.AreEqual("", Verdict(0x41, "!down"));       // pressed before the picker opened: the app gets its end
    }

    [TestMethod]
    public void What_cannot_be_typed_is_refused_in_words() {
      foreach (var (text, said) in new[] {
        ("", "nothing to type"),
        (new string('x', 65), "too long to type (65 characters, at most 64)"),
        ("a\u0007", "a control character cannot be typed"),
        ("a\u007F", "a control character cannot be typed"),
        (new string('x', 64), "the window to type into is gone"),
      }) {
        IDictionary r;
        Assert.AreEqual(said, Run("emoji.type", new JsonObject { ["hwnd"] = NoWindow, ["text"] = text, ["dryRun"] = true }, out r));
        Assert.IsNull(r);
      }
    }

    [TestMethod]
    public void A_test_helper_takes_no_keys_and_the_press_for_Windows_own_panel_is_four_steps() {
      IDictionary r;
      StringAssert.Contains(Run("emoji.watch", new JsonObject { ["on"] = true, ["hwnd"] = NoWindow }, out r), "a test sidecar never arms it");
      Assert.IsNull(r);
      Assert.IsNull(Run("emoji.windows", new JsonObject { ["dryRun"] = true }, out r));   // dry: counted, never pressed
      Assert.AreEqual((bool)r["winHeld"] ? 2 : 4, r["keys"]);                             // Win is not pressed again under a finger that holds it
    }
  }
}
