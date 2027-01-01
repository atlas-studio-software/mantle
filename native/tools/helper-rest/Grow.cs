// Grow.cs - does something the helper repeats all day grow? Each repeating piece is run many times in a row, and the
// process's memory is read before and after. Built by grow.ps1 together with the helper's own files (the same compiler and
// the same lines as the helper that ships), with this Main instead of the helper's. C# 5 only.
//
//   Grow.exe look <looks> <folder>   the 100 ms look for new notifications, against a MADE-UP database in <folder>.
//                                    Starts no helper and never opens Windows' own notification database.
//   Grow.exe live <out file>         the whole helper (--passive), then the pieces that need Windows itself. Runner only.
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Mantle {
  static class Grow {
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static TextWriter _out = Console.Out;

    static int Main(string[] a) {
      if (a.Length == 3 && a[0] == "look") return Look(int.Parse(a[1]), Path.GetFullPath(a[2]));
      if (a.Length == 2 && a[0] == "live") return Live(Path.GetFullPath(a[1]));
      Console.WriteLine("usage: Grow look <looks> <folder> | Grow live <out file>");
      return 2;
    }

    /// Runs `one` n times and says what it cost: memory before, after, and after a full collection (what is left then is held
    /// for good; what a collection gives back only waited for one), and processor time for each.
    static void Measure(string name, int n, Action one) {
      for (int i = 0; i < 5; i++) one();                  // the first calls load code and open handles
      Settle();
      var p = Process.GetCurrentProcess();
      p.Refresh();
      long priv0 = p.PrivateMemorySize64, man0 = GC.GetTotalMemory(false); int h0 = p.HandleCount, g0 = GC.CollectionCount(0);
      TimeSpan c0 = p.TotalProcessorTime;
      for (int i = 0; i < n; i++) one();
      p.Refresh();
      TimeSpan c1 = p.TotalProcessorTime;
      long priv1 = p.PrivateMemorySize64, man1 = GC.GetTotalMemory(false); int h1 = p.HandleCount, g1 = GC.CollectionCount(0);
      Settle();
      p.Refresh();
      long priv2 = p.PrivateMemorySize64, man2 = GC.GetTotalMemory(false);
      _out.WriteLine("GROW " + name + ": " + n + " times, " + ((c1 - c0).TotalMilliseconds / n).ToString("0.00000") + " ms each; private KB " +
        priv0 / 1024 + " -> " + priv1 / 1024 + " -> " + priv2 / 1024 + " after a collection (" + ((priv2 - priv0) / (double)n).ToString("0.0") +
        " bytes each held); managed KB " + man0 / 1024 + " -> " + man1 / 1024 + " -> " + man2 / 1024 + "; collections " + (g1 - g0) +
        "; handles " + h0 + " -> " + h1 + " -> " + p.HandleCount);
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
      try { a(); } catch (Exception ex) { _out.WriteLine("GROW " + name + ": NOT MEASURED (" + (ex.InnerException ?? ex).GetType().Name + ")"); _out.Flush(); }
    }

    static void Pieces() {
      Thread.Sleep(8000);                                // the helper's own start is over
      Piece("window list", delegate {
        var step = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), typeof(WindowList).GetMethod("Step", S));
        OnUi(delegate { Measure("window list (2 s)", 3000, delegate { step(true); }); });
      });
      Piece("notification list", delegate {
        Type n = typeof(Notifications);
        var refresh = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), n.GetMethod("Refresh", S));
        var done = new ManualResetEvent(false);
        Exception ex = null;
        Func<IDictionary> work = delegate {
          try { Measure("notification list read again (60 s)", 2000, delegate { refresh(null); }); } catch (Exception e) { ex = e; }
          done.Set();
          return null;
        };
        n.GetMethod("OnThread", S).Invoke(null, new object[] { "a measurement", work });   // answers after 3.5 s; the work goes on
        done.WaitOne();
        if (ex != null) throw ex;
      });
      Piece("top bar numbers", delegate {
        Type s = typeof(TopbarStats);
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
