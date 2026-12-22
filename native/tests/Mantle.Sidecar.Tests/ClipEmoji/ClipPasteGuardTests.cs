// ClipPasteGuardTests.cs - what a paste is never typed into (an administrator's window, a window that did not come to the
// front), what Win+V was pressed over, and that Mantle's own clipboard write is not a new copy. Run on the LINKED sidecar
// source (sidecar/ClipHistory.cs) in process. Nothing opens, reads or writes the real clipboard and no key is sent: the
// pastes are dry runs, and the private guards are called on their own.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.ClipEmoji {
  [TestClass]
  [DoNotParallelize]   // ClipHistory is one static history per process
  public class ClipPasteGuardTests {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static readonly Type History = typeof(Mantle.Json).Assembly.GetType("Mantle.ClipHistory", true);

    static IDictionary Ok(string cmd, params object[] kv) {
      object result;
      string err = InProcess.Run(cmd, Req(kv), out result);
      Assert.IsNull(err, cmd + " failed: " + err);
      return (IDictionary)result;
    }
    static string Err(string cmd, params object[] kv) {
      object result;
      return InProcess.Run(cmd, Req(kv), out result);
    }
    static Dictionary<string, object> Req(params object[] kv) {
      var d = new Dictionary<string, object>(StringComparer.Ordinal);
      for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
      return d;
    }
    static void Seed(params string[] texts) {
      Ok("clip.seed", "items", new List<object>(texts.Select(t => (object)Req("kind", "text", "text", t))), "reset", true);
    }
    static List<IDictionary> Items() { return ((IList)Ok("clip.list")["items"]).Cast<IDictionary>().ToList(); }
    static string[] Texts() { return Items().Select(i => (string)i["text"]).ToArray(); }

    [TestInitialize]
    public void Fresh() {
      string none = Path.Combine(Path.GetTempPath(), "mantle-native-tests", "clipguard-none-" + Guid.NewGuid().ToString("N").Substring(0, 10), "clipboard-pins.dat");
      Ok("clip.start", "pinsFile", none, "listen", false);
      Seed();
    }
    [TestCleanup]
    public void Back() { Seed(); }

    /// A hidden window of this process: something real to aim a dry paste at.
    static T WithWindow<T>(Func<IntPtr, T> f) {
      var w = new NativeWindow();
      w.CreateHandle(new CreateParams { Caption = "clip guard" });
      try { return f(w.Handle); } finally { w.DestroyHandle(); }
    }

    // CLIP-055: Mantle never types into an administrator's window; it says why and what to press instead
    [TestMethod]
    public void A_paste_over_an_administrators_window_is_never_typed_and_says_to_press_Ctrl_V() {
      Seed("guarded");
      FieldInfo known = History.GetField("_selfKnown", Hidden), self = History.GetField("_self", Hidden);
      bool elevated = (bool)History.GetMethod("SelfElevated", Hidden).Invoke(null, null);
      if (!elevated) Assert.Inconclusive("this run is not elevated, so it has no administrator's window to aim at");
      WithWindow(h => {
        string to = h.ToInt64().ToString();
        IDictionary same = Ok("clip.paste", "item", Items()[0]["id"], "hwnd", to, "dryRun", true);
        Assert.AreEqual(true, ((IDictionary)same["target"])["elevated"]);
        Assert.AreEqual("Ctrl+V", same["wouldSend"], "an elevated Mantle may type into it");
        try {
          self.SetValue(null, false);                                    // the same window, seen by a Mantle that is not elevated
          IDictionary r = Ok("clip.paste", "item", Items()[0]["id"], "hwnd", to, "dryRun", true);
          Assert.IsNull(r["wouldSend"], "it would have typed into an administrator's window");
          Assert.AreEqual("Windows does not let Mantle type into an administrator window. It is on the clipboard: press Ctrl+V", r["wouldSay"]);
        }
        finally { self.SetValue(null, elevated); known.SetValue(null, true); }
        return 0;
      });
    }

    // CLIP-053: the keys go only to the window that is really in front; a window that is gone gets nothing
    [TestMethod]
    public void A_window_that_does_not_come_to_the_front_or_is_gone_is_not_typed_into() {
      Seed("guarded");
      MethodInfo wait = History.GetMethod("WaitForeground", Hidden);
      IntPtr gone = WithWindow(h => {
        Assert.AreEqual("the window did not come back to the front within 60 ms", wait.Invoke(null, new object[] { h, 60 }));
        return h;
      });
      IDictionary r = Ok("clip.paste", "item", Items()[0]["id"], "hwnd", gone.ToInt64().ToString(), "dryRun", true);
      Assert.AreEqual(false, ((IDictionary)r["target"])["exists"]);
      Assert.AreEqual(false, r["wouldFocus"]);
      Assert.IsNull(r["wouldSend"]);
    }

    // CLIP-004: what Win+V was pressed over
    [TestMethod]
    public void Arm_records_the_window_the_pointer_and_who_is_elevated() {
      IDictionary a = Ok("clip.arm");
      long h;
      Assert.IsTrue(long.TryParse((string)a["hwnd"], out h), "the window is a number in text");
      Assert.IsInstanceOfType(a["elevated"], typeof(bool));
      Assert.IsInstanceOfType(a["selfElevated"], typeof(bool));
      Assert.IsTrue(a.Contains("caret") && a.Contains("cursor"));
    }

    // CLIP-027: the change that Mantle's own paste made is not a new copy
    [TestMethod]
    public void Mantles_own_clipboard_write_is_not_a_new_copy() {
      Type native = History.GetNestedType("Native", Hidden), listener = History.GetNestedType("Listener", Hidden), sim = History.GetNestedType("SimSource", Hidden);
      uint seq = (uint)native.GetMethod("GetClipboardSequenceNumber", Hidden).Invoke(null, null);
      if (seq == 0) Assert.Inconclusive("this session has no clipboard sequence number");
      FieldInfo own = listener.GetField("OwnSeq", Hidden);
      object was = own.GetValue(null);
      try {
        own.SetValue(null, seq);
        // the source is never asked for anything: null would throw
        Assert.AreEqual("own", History.GetMethod("Capture", Hidden).Invoke(null, new object[] { false, null, true }));
      }
      finally { own.SetValue(null, was); }
      Assert.AreEqual(0, Items().Count);
    }

    // CLIP-048: undo is in the sidecar (no panel control calls it)
    [TestMethod]
    public void Undo_puts_a_deleted_item_and_a_Clear_all_back_and_forget_ends_it() {
      Seed("one", "two", "three");
      string[] before = Texts();
      Ok("clip.delete", "item", Items()[1]["id"], "undo", true);
      Assert.AreEqual(2, Items().Count);
      Assert.AreEqual(1, Convert.ToInt32(Ok("clip.restore")["restored"]));
      CollectionAssert.AreEqual(before, Texts());
      Ok("clip.clear", "undo", true);
      Assert.AreEqual(0, Items().Count);
      Ok("clip.restore");
      CollectionAssert.AreEqual(before, Texts());
      Ok("clip.clear", "undo", true);
      Ok("clip.forget");
      Assert.AreEqual("there is nothing to undo", Err("clip.restore"));
    }
  }
}
