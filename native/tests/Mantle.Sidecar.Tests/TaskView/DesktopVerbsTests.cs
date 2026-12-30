// DesktopVerbsTests.cs (lane n-prove-switch) - desktops.* and taskview.activate of sidecar/Desktops.cs, in-process through the
// sidecar's own dispatcher, over made-up desktops: explorer's desktop interface is stood in for by the classes at the end.
// Rows: TV-059, TV-098, TV-101, TV-107, TV-108, TV-115, TV-116, TV-130, TV-131, TV-132.
//
// Nothing here changes a desktop or a window: every call is passive, and every write that is let through is a dry run.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.TaskView {
  [TestClass]
  public class DesktopVerbsTests {
    const string A = "AAAAAAAA-0000-4000-8000-000000000001", B = "BBBBBBBB-0000-4000-8000-000000000002", C = "CCCCCCCC-0000-4000-8000-000000000003";
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    /// A handle that is a window for as long as Windows runs. Only ever asked about.
    static string Window { get { return GetDesktopWindow().ToInt64().ToString(); } }

    static void Set(string field, object value) {
      var f = typeof(VdCom).GetField(field, Hidden);
      Assert.IsNotNull(f, "VdCom." + field + " is gone");
      f.SetValue(null, value);
    }
    static T Hid<T>(string method, params object[] args) {
      var m = typeof(VdCom).GetMethod(method, Hidden);
      Assert.IsNotNull(m, "VdCom." + method + " is gone");
      return (T)m.Invoke(null, args);
    }

    /// The first request registers every command, which warms the desktop objects on another thread; let that end first.
    [TestInitialize]
    public void Quiet() {
      object _;
      InProcess.Run("ping", null, out _);
      Assert.IsTrue(SpinWait.SpinUntil(() => VdCom.Run(() => null, 5000) == null, 10000), "the desktop objects never came free");
      Forget();
    }
    [TestCleanup]
    public void Forget() { VdCom.Drop(null); Set("_test", null); Set("_faulted", false); VdCom.Build = -1; }

    static Made Desks(params string[] ids) {
      var m = new Made();
      foreach (string id in ids.Length == 0 ? new[] { A, B, C } : ids) m.List.Add(new Desk { Id = new Guid(id) });
      m.Current = m.List[0];
      Set("_mgr", m); Set("_views", m.Views);
      return m;
    }
    static Dictionary<string, object> Args(params object[] kv) {
      var d = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
      return d;
    }
    static IDictionary Ask(string cmd, params object[] kv) {
      object result;
      string err = InProcess.Run(cmd, Args(kv), out result);
      Assert.IsNull(err, cmd + ": " + err);
      return (IDictionary)Mantle.Json.Parse(Mantle.Json.Write(result));
    }
    static string Refused(string cmd, params object[] kv) {
      object result;
      string err = InProcess.Run(cmd, Args(kv), out result);
      Assert.IsNotNull(err, cmd + " was not refused");
      return err;
    }

    [TestMethod]
    public void The_desktops_come_in_Windows_order_with_their_names_and_the_one_in_use() {
      var m = Desks();
      m.List[1].Name = "Plans";
      m.Current = m.List[2];
      var d = Ask("desktops.list");
      Assert.AreEqual("com", d["source"]);
      Assert.AreEqual(true, d["canWrite"]);
      Assert.AreEqual(C, d["current"]);
      CollectionAssert.AreEqual(new[] { A + "|Desktop 1|False", B + "|Plans|True", C + "|Desktop 3|False" },
        ((IList)d["list"]).Cast<IDictionary>().Select(x => x["id"] + "|" + x["name"] + "|" + x["named"]).ToArray());
    }

    [TestMethod]
    public void Removing_a_desktop_sends_its_windows_left_the_first_ones_right_and_the_last_one_stays() {
      var m = Desks();
      Assert.AreEqual(B, Ask("desktops.remove", "desktop", C, "dry", true)["windowsGoTo"]);
      Assert.AreEqual(A, Ask("desktops.remove", "desktop", B, "dry", true)["windowsGoTo"]);
      Assert.AreEqual(B, Ask("desktops.remove", "desktop", A, "dry", true)["windowsGoTo"]);
      Desks(A);
      Assert.AreEqual("Windows always keeps one desktop, so the last one cannot be removed", Refused("desktops.remove", "desktop", A, "dry", true));
      Assert.AreEqual(0, m.Writes);
    }

    [TestMethod]
    public void A_name_is_trimmed_loses_its_control_characters_and_stops_at_100() {
      Desks();
      Assert.AreEqual("Trip plans", Ask("desktops.rename", "desktop", B, "name", " \t Trip\r\n plans\u0007 ", "dry", true)["name"]);
      Assert.AreEqual("", Ask("desktops.rename", "desktop", B, "name", " \n ", "dry", true)["name"]);
      Assert.AreEqual(100, ((string)Ask("desktops.rename", "desktop", B, "name", new string('n', 100) + "\n", "dry", true)["name"]).Length);
      Assert.AreEqual("a desktop name can be at most 100 characters", Refused("desktops.rename", "desktop", B, "name", new string('n', 101), "dry", true));
    }

    [TestMethod]
    public void Going_to_the_desktop_in_use_and_moving_a_window_to_its_own_are_already_done() {
      var m = Desks();
      Assert.AreEqual(true, Ask("desktops.switch", "desktop", A, "dry", true)["already"]);
      var away = Ask("desktops.switch", "desktop", B, "dry", true);
      Assert.IsFalse(away.Contains("already"));
      Assert.AreEqual(A + ">" + B, away["from"] + ">" + away["to"]);
      m.List[1].Holds = true;
      Assert.AreEqual(true, Ask("desktops.move", "desktop", B, "hwnd", Window, "dry", true)["already"]);
      Assert.AreEqual(false, Ask("desktops.move", "desktop", C, "hwnd", Window, "dry", true)["already"]);
      Assert.AreEqual(0, m.Writes);
    }

    [TestMethod]
    public void A_window_that_cannot_be_moved_or_has_closed_is_refused_in_words() {
      const string cannot = "Windows doesn't let Mantle move this window to another desktop";
      var m = Desks();
      Assert.AreEqual("that window has closed", Refused("desktops.move", "desktop", B, "hwnd", "1", "dry", true));
      Assert.AreEqual("that window closed before Mantle could switch to it", Refused("taskview.activate", "hwnd", "1", "dry", true));
      m.Movable = false;
      Assert.AreEqual(cannot, Refused("desktops.move", "desktop", B, "hwnd", Window, "dry", true));
      m.Movable = true; m.Views.Hr = unchecked((int)0x8002802B);
      Assert.AreEqual(cannot, Refused("desktops.move", "desktop", B, "hwnd", Window, "dry", true));
      Set("_views", null);
      Assert.AreEqual(cannot, Refused("desktops.move", "desktop", B, "hwnd", Window, "dry", true));
    }

    [TestMethod]
    public void A_passive_run_refuses_every_real_change_and_a_dry_one_changes_nothing() {
      var m = Desks();
      var writes = new[] { "desktops.switch", "desktops.create", "desktops.remove", "desktops.rename", "desktops.move", "taskview.activate" };
      foreach (string verb in writes) {
        StringAssert.StartsWith(Refused(verb, "desktop", B, "hwnd", Window, "name", "Trip"), FeatureTable.PassiveRefusal + ": it would have ", verb);
        Assert.AreEqual(true, Ask(verb, "desktop", B, "hwnd", Window, "name", "Trip", "dry", true)["dry"], verb);
      }
      Assert.AreEqual(0, m.Writes);
    }

    /// The two keys of the gate: a measured build number, or both files at exactly the measured versions.
    [TestMethod]
    public void Desktops_can_only_be_changed_on_a_Windows_that_was_measured() {
      Assert.IsTrue(VdCom.KnownBuild(26200) && VdCom.KnownBuild(26300));
      Assert.IsFalse(VdCom.KnownBuild(26100) || VdCom.KnownBuild(26201) || VdCom.KnownBuild(0));
      const string right = "twinui:26100.9549|10.0.26100.9278;actxprxy:26100.9549|10.0.26100.9549";
      foreach (var (seam, opens, unreadable) in new[] {
        (right, true, false), (right.Replace("9278", "9279"), false, false), (right.Replace("actxprxy:26100.9549", "actxprxy:26100.9550"), false, false),
        ("twinui:unreadable;actxprxy:26100.9549|10.0.26100.9549", false, true) }) {
        Set("_test", seam);
        var args = new object[] { false };
        Assert.AreEqual(opens, Hid<string>("FilesDiffer", args) == null, seam);
        Assert.AreEqual(unreadable, args[0], seam);
      }

      Set("_test", "build:19045;twinui:1.1;actxprxy:1.1");
      var d = Ask("desktops.list");
      Assert.AreNotEqual("com", d["source"]);
      Assert.AreEqual(false, d["canWrite"]);
      const string why = "Mantle can't change desktops on this version of Windows yet: Windows' desktop code has changed since Mantle was checked against it";
      Assert.AreEqual(why, d["writeReason"]);
      foreach (string verb in new[] { "desktops.switch", "desktops.create", "desktops.remove", "desktops.rename", "desktops.move" })
        Assert.AreEqual("desktops can only be viewed here: " + why, Refused(verb, "desktop", B, "hwnd", Window, "name", "x", "dry", true), verb);
      var saved = VdCom.ReadRegistry();                      // Windows' own saved list, where this PC keeps one
      Assert.AreEqual(saved.Ids == null ? "none" : "registry", d["source"]);
      if (saved.Ids != null)
        CollectionAssert.AreEqual(saved.Ids.Select((id, i) => VdCom.IdText(id) + (saved.Names.ContainsKey(id) ? " named" : " Desktop " + (i + 1))).ToArray(),
          ((IList)d["list"]).Cast<IDictionary>().Select(x => x["id"] + ((bool)x["named"] ? " named" : " " + x["name"])).ToArray());
    }

    /// The read-only check on what explorer answers: it has to agree with itself and with Windows' saved list.
    [TestMethod]
    public void Desktop_controls_that_disagree_with_themselves_or_with_the_saved_list_are_not_used() {
      var saved = VdCom.ReadRegistry();
      var ids = saved.Ids != null ? saved.Ids.Select(VdCom.IdText).ToArray() : new[] { A };
      var m = Desks(ids);
      if (saved.Current != Guid.Empty) m.Current = m.List.First(d => d.Id == saved.Current);
      Assert.IsNull(Hid<string>("SelfCheck", m));
      m.Count = ids.Length + 1;
      Assert.IsNotNull(Hid<string>("SelfCheck", m), "a count that does not fit the list");
      m.Count = null; m.Finds = new Desk { Id = new Guid(B) };
      Assert.IsNotNull(Hid<string>("SelfCheck", m), "another desktop than the one asked for");
      m.Finds = null;
      if (saved.Ids != null) {
        m.List.Add(new Desk { Id = new Guid(C) });
        Assert.IsNotNull(Hid<string>("SelfCheck", m), "a desktop Windows' saved list does not have");
      }
    }

    [TestMethod]
    public void What_goes_wrong_inside_Windows_is_said_in_plain_words() {
      var m = Desks();
      foreach (var (thrown, words) in new (Exception, string)[] {
        (new COMException("E_FAIL", unchecked((int)0x80004005)), "Windows refused that desktop change"),
        (new COMException("gone", unchecked((int)0x800706BA)), "Windows' desktop service restarted in the middle of that; try again"),
        (new InvalidCastException("IVirtualDesktop"), "Windows' desktop controls changed while Mantle was using them; try again"),
        (new NullReferenceException(), "That desktop request failed unexpectedly; try again") }) {
        Set("_mgr", m);
        m.Throws = thrown;
        Assert.AreEqual(words, Refused("desktops.create", "dry", true));
      }
      m.Throws = null;
      VdCom.Drop(null);
      Set("_test", "nocom");
      Assert.AreEqual("desktops can only be viewed here: Windows didn't give Mantle its desktop controls", Refused("desktops.create", "dry", true));
      Assert.AreEqual("Windows didn't give Mantle its desktop controls", Ask("desktops.list")["writeReason"]);
      Desks();                                               // the desktops can be read, only not what is on each
      Assert.AreEqual("Windows didn't say which desktop each window is on, so the window counts may be off",
        ((IDictionary)Ask("taskview.list")["desktops"])["windowsReason"]);
    }

    [TestMethod]
    public void The_desktop_objects_are_made_at_the_start_and_used_off_the_window_threads() {
      Set("_test", "nocom");                                 // nothing of explorer's is touched: the reasons show that both were asked for
      Assert.IsNull(VdCom.DocReason);
      Desktops.Register(new FeatureTable());
      Assert.IsFalse(SpinWait.SpinUntil(() => VdCom.DocReason != null || VdCom.MgrReason != null, 300), "asked for before the helper said it is ready");
      Desktops.Warm();                                       // Program does this right after its ready line
      Assert.IsTrue(SpinWait.SpinUntil(() => VdCom.DocReason != null && VdCom.MgrReason != null, 5000), "nothing asked for them after the ready line");
      Assert.IsTrue(SpinWait.SpinUntil(() => VdCom.Run(() => null, 5000) == null, 5000));
      var where = ApartmentState.Unknown;
      Assert.IsNull(VdCom.Run(() => { where = Thread.CurrentThread.GetApartmentState(); return null; }, 5000));
      Assert.AreEqual(ApartmentState.MTA, where);
    }

    /* ---- made-up desktops ---- */

    internal sealed class Desk : VdNative.IVirtualDesktop {
      public Guid Id; public string Name = ""; public bool Holds;
      public bool IsViewVisible(VdNative.IApplicationView view) { return Holds; }
      public Guid GetId() { return Id; }
      public string GetName() { return Name; }
      public string GetWallpaperPath() { return ""; }
    }
    sealed class View : VdNative.IApplicationView { }
    internal sealed class ViewList : VdNative.IApplicationViewCollection {
      public int Hr;
      public int GetViews(out VdNative.IObjectArray a) { a = null; return -1; }
      public int GetViewsByZOrder(out VdNative.IObjectArray a) { a = null; return -1; }
      public int GetViewsByAppUserModelId(string id, out VdNative.IObjectArray a) { a = null; return -1; }
      public int GetViewForHwnd(IntPtr hwnd, out VdNative.IApplicationView view) { view = Hr == 0 ? new View() : null; return Hr; }
    }
    sealed class Arr : VdNative.IObjectArray {
      public List<Desk> Of;
      public void GetCount(out int count) { count = Of.Count; }
      public void GetAt(int index, ref Guid iid, out object obj) { obj = Of[index]; }
    }
    internal sealed class Made : VdNative.IVirtualDesktopManagerInternal {
      public readonly List<Desk> List = new List<Desk>();
      public readonly ViewList Views = new ViewList();
      public Desk Current, Finds; public int? Count; public bool Movable = true; public int Writes; public Exception Throws;
      public int GetCount() { if (Throws != null) throw Throws; return Count ?? List.Count; }
      public bool CanViewMoveDesktops(VdNative.IApplicationView view) { return Movable; }
      public VdNative.IVirtualDesktop GetCurrentDesktop() { return Current; }
      public void GetDesktops(out VdNative.IObjectArray desktops) { desktops = new Arr { Of = List }; }
      public int GetAdjacentDesktop(VdNative.IVirtualDesktop from, int direction, out VdNative.IVirtualDesktop desktop) {
        int i = List.IndexOf((Desk)from) + (direction == VdNative.AdjacentLeft ? -1 : 1);
        desktop = i >= 0 && i < List.Count ? List[i] : null;
        return desktop == null ? VdNative.TYPE_E_OUTOFBOUNDS : 0;
      }
      public VdNative.IVirtualDesktop FindDesktop(ref Guid id) {
        if (Finds != null) return Finds;
        Guid want = id;
        return List.FirstOrDefault(d => d.Id == want) ?? throw new COMException("not found", VdNative.TYPE_E_ELEMENTNOTFOUND);
      }
      public void GetDesktopSwitchIncludeExcludeViews(VdNative.IVirtualDesktop desktop, out VdNative.IObjectArray a, out VdNative.IObjectArray b) { a = b = null; }
      public void MoveViewToDesktop(VdNative.IApplicationView view, VdNative.IVirtualDesktop desktop) { Writes++; }
      public void SwitchDesktop(VdNative.IVirtualDesktop desktop) { Writes++; }
      public void SwitchDesktopAndMoveForegroundView(VdNative.IVirtualDesktop desktop) { Writes++; }
      public VdNative.IVirtualDesktop CreateDesktop() { Writes++; return null; }
      public void MoveDesktop(VdNative.IVirtualDesktop desktop, int index) { Writes++; }
      public void RemoveDesktop(VdNative.IVirtualDesktop desktop, VdNative.IVirtualDesktop fallback) { Writes++; }
      public void SetDesktopName(VdNative.IVirtualDesktop desktop, string name) { Writes++; }
    }
  }
}
