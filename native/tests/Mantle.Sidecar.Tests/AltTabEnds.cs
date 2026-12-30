// AltTabEnds.cs (lane n-prove-switch) - how an open Alt+Tab ends without a switch, and what is then said, asked of the
// Switcher's own thread messages (sidecar/AltTab.cs). Rows: SWI-012, SWI-019, SWI-022, SWI-024.
//
// No hook, no key, no window: the session's windows are made-up handles, and every end tested here is one that switches to nothing.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]   // the Switcher and the sidecar's output are one per process
  public class AltTabEnds {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static readonly FieldInfo Out = typeof(Mantle.Json).Assembly.GetType("Mantle.Program", true).GetField("_out", Hidden);
    static readonly FieldInfo Items = typeof(Switcher).GetField("_items", Hidden), SeqField = typeof(Switcher).GetField("_seq", Hidden), SelField = typeof(Switcher).GetField("_sel", Hidden);
    object _was; bool _altTab;
    Tape _said;

    /// What the sidecar writes, kept in memory (its writer thread writes while the test reads).
    sealed class Tape : MemoryStream {
      readonly StringBuilder _text = new StringBuilder();
      public override void Write(byte[] b, int at, int n) { lock (_text) _text.Append(Encoding.UTF8.GetString(b, at, n)); }
      public override void Write(ReadOnlySpan<byte> b) { lock (_text) _text.Append(Encoding.UTF8.GetString(b)); }
      public bool Has(string s) { lock (_text) return _text.ToString().Contains(s); }
      public string Take() { lock (_text) { string all = _text.ToString(); _text.Clear(); return all; } }
    }

    [TestInitialize]
    public void Quiet() {
      object _;
      InProcess.Run("ping", null, out _);
      Assert.IsNotNull(Out, "Mantle.Program._out is gone"); Assert.IsNotNull(Items, "Switcher._items is gone");
      _was = Out.GetValue(null); _altTab = Hotkey.Machine.AltTab;
      _said = new Tape();
      Out.SetValue(null, new StreamWriter(_said, new UTF8Encoding(false)) { AutoFlush = true });
    }
    [TestCleanup]
    public void Back() {
      Items.SetValue(null, null); Hotkey.Machine.EndSession(); Hotkey.Machine.AltTab = _altTab;
      Out.SetValue(null, _was);
    }

    /// An Alt+Tab open on three made-up windows, the second one chosen.
    static void Open(int seq) {
      Items.SetValue(null, new List<Switcher.Item> { new Switcher.Item { Title = "One" }, new Switcher.Item { Title = "Two" }, new Switcher.Item { Title = "Three" } });
      SeqField.SetValue(null, seq); SelField.SetValue(null, 1);
      Hotkey.Machine.AltTab = true; Hotkey.Machine.Active = true;
    }
    static bool IsOpen { get { return Items.GetValue(null) != null; } }
    static void Tell(uint msg, int wp, int lp) { Switcher.OnThreadMessage(msg, new IntPtr(wp), new IntPtr(lp)); }

    /// Everything the Switcher said since the last call. The lines go out in order on a thread of their own, so a marker ends them.
    List<IDictionary> Said() {
      string mark = "mark-" + Guid.NewGuid().ToString("N");
      KeyEvents.Log("info", mark);
      Assert.IsTrue(SpinWait.SpinUntil(() => _said.Has(mark), 10000), "the Switcher's lines never came out");
      return _said.Take().Split('\n').Where(l => l.Length > 0 && !l.Contains(mark)).Select(l => (IDictionary)Mantle.Json.Parse(l))
        .Where(d => (d["ev"] as string) == "switcher").ToList();
    }
    static void One(List<IDictionary> said, string op, int seq, string key, string words) {
      Assert.AreEqual(1, said.Count, "lines said");
      Assert.AreEqual(op, said[0]["op"]); Assert.AreEqual(seq, Convert.ToInt32(said[0]["seq"])); Assert.AreEqual(words, said[0][key]);
    }

    [TestMethod]
    public void Esc_and_an_Alt_up_that_was_never_seen_end_it_with_their_reason_and_switch_to_nothing() {
      foreach (var (ev, why) in new[] {
          (KeyMachine.EvCancel, "Esc"),
          (KeyMachine.EvStale, "Alt came up where Mantle could not see it (an elevated window takes keys away from Mantle's hook), so nothing was switched") }) {
        Open(501);
        Tell(Hotkey.MSG_KEYEVENT, ev, 0);
        Assert.IsFalse(IsOpen, why);
        One(Said(), "cancel", 501, "why", why);
        Tell(Hotkey.MSG_KEYEVENT, ev, 0);
        Assert.AreEqual(0, Said().Count, "with nothing open there is nothing to end");
      }
    }

    [TestMethod]
    public void A_click_on_a_tile_that_is_not_there_or_after_the_end_is_refused_with_its_reason() {
      Open(502);
      foreach (int index in new[] { 3, -1 }) {
        Tell(Hotkey.MSG_PICK, 502, index);
        One(Said(), "refused", 502, "reason", "tile " + index + " is not in this Alt+Tab (it has 3)");
        Assert.IsTrue(IsOpen && Hotkey.Machine.Active, "a refused click leaves the Alt+Tab open");
      }
      Tell(Hotkey.MSG_PICK, 501, 1);
      One(Said(), "refused", 501, "reason", "that Alt+Tab had already ended when the click arrived");
      Assert.IsTrue(IsOpen, "a click meant for the last Alt+Tab leaves this one open");
      Tell(Hotkey.MSG_KEYEVENT, KeyMachine.EvCancel, 0);
      Said();
      Tell(Hotkey.MSG_PICK, 502, 1);
      One(Said(), "refused", 502, "reason", "that Alt+Tab had already ended when the click arrived");
    }

    [TestMethod]
    public void Turning_Alt_Tab_off_ends_the_open_one_and_any_other_change_leaves_it() {
      Open(503);
      Tell(Hotkey.MSG_CONFIG, 0, 0);
      Assert.AreEqual(0, Said().Count); Assert.IsTrue(IsOpen, "another setting changed: the Alt+Tab stays");
      Hotkey.Machine.AltTab = false;
      Tell(Hotkey.MSG_CONFIG, 0, 0);
      Assert.IsFalse(IsOpen || Hotkey.Machine.Active);
      One(Said(), "cancel", 503, "why", "Mantle's Alt+Tab was turned off while it was open");
      Tell(Hotkey.MSG_CONFIG, 0, 0);
      Assert.AreEqual(0, Said().Count, "it is said once");
    }
  }
}
