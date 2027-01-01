// Grow.cs - does something the helper repeats all day grow? Each repeating piece is run many times in a row, and the
// process's memory is read before and after. Built by grow.ps1 together with the helper's own files (the same compiler and
// the same lines as the helper that ships), with this Main instead of the helper's. C# 5 only.
//
//   Grow.exe look <looks> <folder>   the 100 ms look for new notifications, against a MADE-UP database in <folder>.
//                                    Starts no helper and never opens Windows' own notification database.
//   Grow.exe live <out file> [part]  the whole helper (--passive), then the pieces that need Windows itself. Runner only.
//                                    [part]: only the pieces with this in their name.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace Mantle {
  static class Grow {
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static TextWriter _out = Console.Out;
    static string _only = "";

    static int Main(string[] a) {
      if (a.Length == 3 && a[0] == "look") return Look(int.Parse(a[1]), Path.GetFullPath(a[2]));
      if ((a.Length == 2 || a.Length == 3) && a[0] == "live") { _only = a.Length == 3 ? a[2] : ""; return Live(Path.GetFullPath(a[1])); }
      Console.WriteLine("usage: Grow look <looks> <folder> | Grow live <out file> [part]");
      return 2;
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool QueryProcessCycleTime(IntPtr p, out ulong cycles);
    static double _perMs;                                // processor cycles a millisecond, from a short spin

    /// Processor time this process has used, in ms. Counted in cycles: the ordinary counter moves in 15.6 ms steps and
    /// misses most of what runs for a moment ten times a second.
    static double CpuMs() {
      ulong c0, c1;
      if (_perMs == 0) {
        QueryProcessCycleTime(GetCurrentProcess(), out c0);
        var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < 300) { }
        QueryProcessCycleTime(GetCurrentProcess(), out c1);
        _perMs = (c1 - c0) / sw.Elapsed.TotalMilliseconds;
      }
      QueryProcessCycleTime(GetCurrentProcess(), out c0);
      return c0 / _perMs;
    }

    /// Runs `one` n times, then 2n times more, and says what each block cost: memory after a full collection, so what is
    /// left is held for good. Something taken ONCE is in the first block only; something that GROWS is in both, twice as
    /// much in the second. The last number is the second block's bytes a round.
    static void Measure(string name, int n, Action one) {
      for (int i = 0; i < 5; i++) one();                  // the first calls load code and open handles
      var p = Process.GetCurrentProcess();
      Settle(); p.Refresh();
      long a = p.PrivateMemorySize64, ma = GC.GetTotalMemory(false); int ha = p.HandleCount;
      double c0 = CpuMs();
      for (int i = 0; i < n; i++) one();
      double c1 = CpuMs();
      Settle(); p.Refresh();
      long b = p.PrivateMemorySize64, mb = GC.GetTotalMemory(false); int hb = p.HandleCount;
      for (int i = 0; i < 2 * n; i++) one();
      Settle(); p.Refresh();
      long c = p.PrivateMemorySize64, mc = GC.GetTotalMemory(false);
      _out.WriteLine("GROW " + name + ": " + n + " then " + 2 * n + " times, " + ((c1 - c0) / n).ToString("0.00000") + " ms each; private KB " +
        a / 1024 + " -> " + b / 1024 + " -> " + c / 1024 + "; managed KB " + ma / 1024 + " -> " + mb / 1024 + " -> " + mc / 1024 +
        "; handles " + ha + " -> " + hb + " -> " + p.HandleCount + "; " + ((c - b) / (2.0 * n)).ToString("0.0") + " bytes a round in the second block");
      _out.Flush();
    }

    static void Settle() { for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } }

    // ---------------------------------------------------------------- the look, on a made-up database

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, IntPtr err);

    static void Exec(IntPtr db, string sql) {
      int rc = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
      if (rc != 0) throw new InvalidOperationException("SQLite " + rc + ": " + sql);
    }

    static int Look(int looks, string folder) {
      Directory.CreateDirectory(folder);
      string file = Path.Combine(folder, "made-up-" + Guid.NewGuid().ToString("N") + ".db");
      IntPtr w, r;
      if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out w, 0x6, IntPtr.Zero) != 0) { Console.WriteLine("no database"); return 1; }
      Exec(w, "pragma journal_mode=wal");
      Exec(w, "create table Notification([Order] integer primary key, Id integer, Type text, Payload blob)");
      for (int i = 1; i <= 10; i++) Exec(w, "insert into Notification(Id, Type, Payload) values(" + i + ", 'toast', '<toast/>')");
      // the writer stays open, as Windows' own does: the -shm file is there
      if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out r, 0x1, IntPtr.Zero) != 0) { Console.WriteLine("no reader"); return 1; }
      Type t = typeof(Grow).Assembly.GetType("Mantle.NotifDb");
      object db = Activator.CreateInstance(t, true);
      t.GetField("_h", I).SetValue(db, r);
      t.GetMethod("MapShm", I).Invoke(db, new object[] { file + "-shm" });
      var sig = (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), db, t.GetMethod("Signature", I));
      string before = sig();
      Measure("look (quiet)", looks, delegate { sig(); });
      int id = 100;
      Measure("look (something was written each time)", Math.Min(looks / 100, 10000), delegate {
        Exec(w, "update Notification set Id = " + (++id) + " where [Order] = 1"); sig();
      });
      _out.WriteLine("looks are made by: " + t.GetProperty("Looks", I).GetValue(db, null) + "; signature " + before + " -> " + sig());
      return 0;
    }

    // ---------------------------------------------------------------- the pieces that need Windows

    static int Live(string outFile) {
      if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) {
        Console.WriteLine("refused: this reads Windows' notifications, so it runs on the throwaway cloud PC only"); return 2;
      }
      _out = new StreamWriter(outFile, false, new UTF8Encoding(false));
      var t = new Thread(Pieces); t.IsBackground = true; t.Start();
      return (int)typeof(Program).GetMethod("Main", S).Invoke(null, new object[] { new string[] { "--passive" } });
    }

    static void OnUi(Action a) {
      var done = new ManualResetEvent(false);
      Exception ex = null;
      Program.Post(delegate { try { a(); } catch (Exception e) { ex = e; } finally { done.Set(); } });
      done.WaitOne();
      if (ex != null) throw ex;
    }

    static void Piece(string name, Action a) {
      if (name.IndexOf(_only, StringComparison.OrdinalIgnoreCase) < 0) return;
      try { a(); } catch (Exception ex) { _out.WriteLine("GROW " + name + ": NOT MEASURED (" + (ex.InnerException ?? ex).GetType().Name + ")"); _out.Flush(); }
    }

    static void OnNew(ApartmentState how, Action a) {
      Exception ex = null;
      var t = new Thread(delegate () { try { a(); } catch (Exception e) { ex = e; } });
      t.SetApartmentState(how); t.Start(); t.Join();
      if (ex != null) throw ex;
    }

    static void Set(Type t, string field, object v) { t.GetField(field, S).SetValue(null, v); }

    /// What the helper uses while nothing is asked of it, for `seconds`, and with what on.
    static void Rest(string with, int seconds) {
      Thread.Sleep(2000);
      double c0 = CpuMs(); var sw = Stopwatch.StartNew();
      Thread.Sleep(seconds * 1000);
      double used = CpuMs() - c0;
      _out.WriteLine("GROW rest, " + with + ": " + (used / sw.Elapsed.TotalSeconds).ToString("0.000") + " ms of processor a second = " +
        (used / sw.Elapsed.TotalMilliseconds * 100).ToString("0.000") + " % of one core");
      _out.Flush();
    }

    // ---- the read of the tray's buttons, taken apart

    static CacheRequest NewRequest() {
      var cr = new CacheRequest();
      cr.Add(AutomationElement.NameProperty); cr.Add(AutomationElement.AutomationIdProperty); cr.Add(AutomationElement.ClassNameProperty);
      cr.Add(AutomationElement.BoundingRectangleProperty); cr.Add(AutomationElement.RuntimeIdProperty);
      cr.AutomationElementMode = AutomationElementMode.Full;
      return cr;
    }

    static void TrayParts() {
      IntPtr bridge = Win32.FindWindowExW(Win32.FindWindowW("Shell_TrayWnd", null), IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
      if (bridge == IntPtr.Zero) throw new InvalidOperationException("no island");
      Func<Condition> tiles = delegate {
        return new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"),
          new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"));
      };
      Func<Condition> sites = delegate { return new PropertyCondition(AutomationElement.ClassNameProperty, "Windows.UI.Input.InputSite.WindowClass"); };
      CacheRequest cr = NewRequest(); Condition tile = tiles(), isSite = sites();
      AutomationElement root, site;
      using (cr.Activate()) { root = AutomationElement.FromHandle(bridge); site = root.FindFirst(TreeScope.Children, isSite); }
      _out.WriteLine("GROW tray parts: site " + (site == null ? "none (the whole island is searched)" : "found"));
      AutomationElement from = site ?? root; TreeScope how = site == null ? TreeScope.Descendants : TreeScope.Children;
      const int N = 300;
      Measure("part: a request and the conditions made", N, delegate { NewRequest(); tiles(); sites(); });
      Measure("part: a request made and active", N, delegate { using (NewRequest().Activate()) { } });
      Measure("part: a kept request, the root from its window", N, delegate { using (cr.Activate()) AutomationElement.FromHandle(bridge); });
      Measure("part: a kept request and root, the site found", N, delegate { using (cr.Activate()) root.FindFirst(TreeScope.Children, isSite); });
      Measure("part: a kept request and site, the buttons found", N, delegate { using (cr.Activate()) from.FindAll(how, tile); });
      Measure("(b) request and conditions kept", N, delegate {
        using (cr.Activate()) {
          AutomationElement r = AutomationElement.FromHandle(bridge), t = r.FindFirst(TreeScope.Children, isSite);
          (t ?? r).FindAll(how, tile);
        }
      });
      Measure("(c) b + the root kept", N, delegate {
        using (cr.Activate()) { AutomationElement t = root.FindFirst(TreeScope.Children, isSite); (t ?? root).FindAll(how, tile); }
      });
      int seen = 0; string ids = "";
      Com.Open();
      Measure("(d) the COM client, one object kept", N, delegate { seen = Com.Read(bridge, out ids); });
      var mine = new List<string>();
      using (cr.Activate())
        foreach (AutomationElement el in from.FindAll(how, tile)) mine.Add(string.Join(".", Array.ConvertAll(el.GetRuntimeId(), delegate (int x) { return x.ToString(); })));
      _out.WriteLine("GROW (d) " + seen + " tiles by COM, " + mine.Count + " by the managed client; the same ids: " + (ids == string.Join(",", mine.ToArray())));
    }

    // ---- the reader that ships (ReadButtonsCom, native-edits.xml), beside the managed one

    static IList Buttons(string reader, IntPtr tray) {
      var a = new object[] { tray, null };
      var l = typeof(TrayUia).GetMethod(reader, S).Invoke(null, a) as IList;
      if (l == null) throw new InvalidOperationException("no list");
      return l;
    }

    static object Of(object button, string field) { return button.GetType().GetField(field, I).GetValue(button); }

    /// "same" or "different", and in what. Never a name.
    static string Compare(IList a, IList b) {
      if (a.Count != b.Count) return "different (count " + a.Count + " and " + b.Count + ")";
      string bad = "";
      for (int i = 0; i < a.Count; i++) {
        if (((string)Of(a[i], "Name") ?? "").Length != ((string)Of(b[i], "Name") ?? "").Length) bad += " name length";
        if (!Of(a[i], "Left").Equals(Of(b[i], "Left"))) bad += " left";
        if (!Of(a[i], "Right").Equals(Of(b[i], "Right"))) bad += " right";
        if (!Of(a[i], "RuntimeId").Equals(Of(b[i], "RuntimeId"))) bad += " runtime id";
      }
      return bad == "" ? "same" : "different:" + bad;
    }

    static void Shipped() {
      IntPtr tray = Win32.FindWindowW("Shell_TrayWnd", null);
      IList com = Buttons("ReadButtonsCom", tray);
      _out.WriteLine("GROW tray buttons, as shipped: " + com.Count + " icons; against the managed client: " + Compare(com, Buttons("ReadButtons", tray)));
      Measure("tray buttons (e) as shipped", 1000, delegate { Buttons("ReadButtonsCom", tray); });
      // a client that died (Explorer restarted): the next read makes a new one by itself
      FieldInfo client = typeof(TrayUia).GetField("_uia", S);
      Marshal.FinalReleaseComObject(client.GetValue(null));
      com = Buttons("ReadButtonsCom", tray);
      _out.WriteLine("GROW tray buttons, after the client died: " + Compare(com, Buttons("ReadButtons", tray)) +
        "; fell back to the managed client: " + typeof(TrayUia).GetField("_noClientSaid", S).GetValue(null));
      _out.Flush();
    }

    /// UI Automation's own COM client, as far as this read needs it. `void _n()` are the methods before the one that is called.
    static class Com {
      [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
      interface IUia {
        void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7();
        IElement ElementFromHandleBuildCache(IntPtr hwnd, IRequest cache);
        void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17();
        IRequest CreateCacheRequest();
        void _19(); void _20();
        ICondition CreatePropertyCondition(int id, [MarshalAs(UnmanagedType.Struct)] object value);
        void _22(); void _23(); void _24(); void _25();
        ICondition CreateOrCondition(ICondition a, ICondition b);
      }
      [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
      interface IElement {
        void _1(); void _2(); void _3(); void _4();
        IElement FindFirstBuildCache(int scope, ICondition c, IRequest cache);
        IArray FindAllBuildCache(int scope, ICondition c, IRequest cache);
        void _7(); void _8(); void _9();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCachedPropertyValue(int id);
      }
      [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
      interface IArray { int Length(); IElement GetElement(int i); }
      [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
      interface ICondition { }
      [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
      interface IRequest { void AddProperty(int id); }

      static IUia _uia; static IRequest _cr; static ICondition _tile, _site;

      public static void Open() {
        _uia = (IUia)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e")));
        _cr = _uia.CreateCacheRequest();
        foreach (int id in new int[] { 30000, 30001, 30005, 30011 }) _cr.AddProperty(id);   // runtime id, rectangle, name, automation id
        _tile = _uia.CreateOrCondition(_uia.CreatePropertyCondition(30011, "NotifyItemIcon"), _uia.CreatePropertyCondition(30011, "SystemTrayIcon"));
        _site = _uia.CreatePropertyCondition(30012, "Windows.UI.Input.InputSite.WindowClass");
      }

      static void Free(object o) { if (o != null) Marshal.ReleaseComObject(o); }

      public static int Read(IntPtr bridge, out string ids) {
        IElement root = null, site = null; IArray all = null;
        var l = new List<string>();
        try {
          root = _uia.ElementFromHandleBuildCache(bridge, _cr);
          site = root.FindFirstBuildCache(2, _site, _cr);
          all = site != null ? site.FindAllBuildCache(2, _tile, _cr) : root.FindAllBuildCache(4, _tile, _cr);
          int n = all == null ? 0 : all.Length();
          for (int i = 0; i < n; i++) {
            IElement el = all.GetElement(i);
            try {
              object name = el.GetCachedPropertyValue(30005), rect = el.GetCachedPropertyValue(30001), aid = el.GetCachedPropertyValue(30011);
              if (!(rect is double[]) || !(aid is string) || (name != null && !(name is string))) throw new InvalidOperationException("other types than expected");
              l.Add(string.Join(".", Array.ConvertAll((int[])el.GetCachedPropertyValue(30000), delegate (int x) { return x.ToString(); })));
            } finally { Free(el); }
          }
        } finally { Free(all); Free(site); Free(root); }
        ids = string.Join(",", l.ToArray());
        return l.Count;
      }
    }

    static void Pieces() {
      Thread.Sleep(8000);                                // the helper's own start is over
      Type n = typeof(Notifications), s = typeof(TopbarStats);
      CpuMs();
      Piece("rest", delegate {
        Rest("nothing on", 30);
        n.GetMethod("Watch", S).Invoke(null, new object[] { true });
        Rest("+ the notification watch", 30);
        typeof(NetState).GetMethod("Watch", S).Invoke(null, new object[] { true, false });
        Rest("+ the network watch", 30);
        OnUi(delegate { s.GetMethod("StatsCmd", S).Invoke(null, new object[] { new Dictionary<string, object>(), null }); });
        Rest("+ the top bar's numbers", 30);
        Set(s, "_locked", true);
        Rest("the same, and told the screen is locked", 30);
        Set(s, "_locked", false);
        OnUi(delegate { s.GetMethod("StatsCmd", S).Invoke(null, new object[] { new Dictionary<string, object> { { "on", false } }, null }); });
      });
      Piece("window list", delegate {
        var step = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), typeof(WindowList).GetMethod("Step", S));
        OnUi(delegate { Measure("window list (2 s)", 3000, delegate { step(true); }); });
      });
      Piece("notification list", delegate {
        var refresh = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), n.GetMethod("Refresh", S));
        var done = new ManualResetEvent(false);
        Exception ex = null;
        Func<IDictionary> work = delegate {
          try { Measure("notification list read again (60 s)", 2000, delegate { refresh(null); }); } catch (Exception e) { ex = e; }
          _out.WriteLine("GROW notification list: " + ((ICollection)n.GetField("_toasts", S).GetValue(null)).Count + " in it; access " +
            n.GetField("_access", S).GetValue(null) + "; " + (n.GetField("_snapReason", S).GetValue(null) ?? "no trouble"));
          done.Set();
          return null;
        };
        n.GetMethod("OnThread", S).Invoke(null, new object[] { "a measurement", work });   // answers after 3.5 s; the work goes on
        done.WaitOne();
        if (ex != null) throw ex;
      });
      Piece("tray icons", delegate {                     // asked by Mantle every 5 s (NotificationArea.PollMs)
        OnNew(ApartmentState.STA, delegate {
          _out.WriteLine("GROW tray icons: " + Tray.List().Count + " in the list");
          Measure("tray icons (5 s)", 300, delegate { Tray.List(); });
        });
      });
      Piece("tray buttons", delegate {                   // the managed client: what the listing used before, and Click still does
        OnNew(ApartmentState.STA, delegate {
          MethodInfo read = typeof(TrayUia).GetMethod("ReadButtons", S);
          IntPtr tray = Win32.FindWindowW("Shell_TrayWnd", null);
          var a = new object[] { tray, null };
          var first = read.Invoke(null, a) as ICollection;
          _out.WriteLine("GROW tray buttons: " + (first == null ? "none (" + a[1] + ")" : first.Count.ToString()));
          Measure("tray buttons (a) before: the managed client", 300, delegate { read.Invoke(null, new object[] { tray, null }); });
        });
      });
      Piece("tray buttons, as shipped", delegate { OnNew(ApartmentState.STA, Shipped); });
      Piece("tray buttons, which part", delegate { OnNew(ApartmentState.STA, TrayParts); });
      Piece("tray buttons, MTA", delegate {
        OnNew(ApartmentState.MTA, delegate {
          MethodInfo read = typeof(TrayUia).GetMethod("ReadButtons", S);
          IntPtr tray = Win32.FindWindowW("Shell_TrayWnd", null);
          Measure("tray buttons, as it is, on an MTA thread", 300, delegate { read.Invoke(null, new object[] { tray, null }); });
        });
      });
      Piece("game look", delegate {                      // asked by Mantle every 3 or 12 s (GameModeFeature)
        long seq = 1L << 40;
        MethodInfo read = typeof(GameMode).GetMethod("ReadOnce", S);
        OnNew(ApartmentState.STA, delegate { Measure("game look (3-12 s)", 300, delegate { read.Invoke(null, new object[] { ++seq }); }); });
      });
      Piece("network look", delegate {
        OnNew(ApartmentState.MTA, delegate {
          object nlm = typeof(NetState).GetMethod("NewNlm", S).Invoke(null, null);
          MethodInfo read = typeof(NetState).GetMethod("Read", S);
          Measure("network look", 500, delegate { read.Invoke(null, new object[] { nlm, "tick", -1 }); });
        });
      });
      Piece("top bar numbers", delegate {
        object q = s.GetMethod("Open", S).Invoke(null, null);
        MethodInfo sample = s.GetMethod("Sample", S);
        long at = 0;
        Measure("top bar numbers (1 s)", 1000, delegate { at += 1000; sample.Invoke(null, new object[] { q, at }); });
      });
      _out.WriteLine("GROW: done");
      _out.Flush();
      Environment.Exit(0);
    }
  }
}
