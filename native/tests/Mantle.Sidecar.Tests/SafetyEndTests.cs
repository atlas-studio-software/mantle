// SafetyEndTests.cs - the ways the helper can die, and what an earlier Mantle left behind: a full pipe, a step that never comes back,
// two threads that fail together, a taskbar region and a cursor fence of a Mantle that died.
// What ends a process runs in a child process (Child, below). What runs the helper's own Main or its real restore, or sets a cursor
// fence, runs on the cloud runner only and is Inconclusive on a person's PC.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  /// The test project's own Main. The test runner loads the dll and never comes here; only Child.Start does.
  static class Child {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    internal static readonly Assembly Helper = typeof(Mantle.Json).Assembly;
    internal static readonly Type Prog = Helper.GetType("Mantle.Program", true);
    internal static int HardExitMs { get { return (int)Prog.GetField("HardExitMs", Hidden).GetRawConstantValue(); } }

    [STAThread]
    static int Main(string[] args) {
      string what = args.Length > 0 ? args[0] : "";
      if (what == "--child=hard-exit") {
        // Only the watchdog: this thread is stuck for good, as in a Windows call that never answers.
        Prog.GetMethod("ArmHardExit", Hidden).Invoke(null, new object[] { 7, HardExitMs });
        Console.Out.WriteLine("armed"); Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
      }
      if (what == "--child=wedged") {
        // The real end of the helper, whose restore meets a lock that is never given back.
        Prog.GetField("Passive", Hidden).SetValue(null, true);
        object gate = Helper.GetType("Mantle.ShellState", true).GetField("_lock", Hidden).GetValue(null);
        Helper.GetType("Mantle.ShellState", true).GetMethod("Configure", Hidden).Invoke(null, new object[] { args[1] });
        var held = new ManualResetEvent(false);
        new Thread(() => { Monitor.Enter(gate); held.Set(); Thread.Sleep(Timeout.Infinite); }).Start();
        held.WaitOne();
        Console.Out.WriteLine("armed"); Console.Out.Flush();
        Prog.GetMethod("RequestShutdown", Hidden).Invoke(null, new object[] { 7, "a test" });
      }
      if (what == "--child=helper") return (int)Prog.GetMethod("Main", Hidden).Invoke(null, new object[] { args.Skip(1).ToArray() });
      return 99;
    }

    /// This dll, started as a program of its own. No window: every pipe is the test's.
    internal static Process Start(params string[] args) {
      string shared = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd('\\', '/');   // <dotnet>\shared\Microsoft.NETCore.App\<version>
      string dotnet = Path.Combine(Path.GetFullPath(Path.Combine(shared, "..", "..", "..")), "dotnet.exe");
      var psi = new ProcessStartInfo(dotnet) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
        RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false) };
      foreach (string a in new[] { "exec", typeof(Child).Assembly.Location }.Concat(args)) psi.ArgumentList.Add(a);
      psi.Environment["DOTNET_DbgEnableMiniDump"] = "0";
      var p = System.Diagnostics.Process.Start(psi);
      p.ErrorDataReceived += delegate { };
      p.BeginErrorReadLine();
      return p;
    }
    internal static void End(Process p) { try { if (!p.HasExited) p.Kill(); } catch (Exception) { } p.Dispose(); }
  }

  [TestClass, DoNotParallelize]
  public class SafetyEndTests {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static readonly Type Prog = Child.Prog;
    static Type Of(string name) { return Child.Helper.GetType("Mantle." + name, true); }
    static object Call(Type t, string m, params object[] a) { return t.GetMethod(m, Hidden).Invoke(null, a); }
    static void CloudOnly(string why) {
      if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") Assert.Inconclusive("SKIPPED: " + why + ", so it runs on the cloud runner only");
    }

    string _dir;
    [TestInitialize]
    public void Open() {
      // GetFullPath writes a short %TEMP% (RUNNER~1) out in full, as the helper does when it asks whether a program lies in it.
      _dir = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "mantle-safety-end", Guid.NewGuid().ToString("N").Substring(0, 12));
      Directory.CreateDirectory(_dir);
    }
    [TestCleanup]
    public void Close() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    // ---- SC-063: the full pipe

    /// A pipe nobody reads: a write waits until the gate opens.
    sealed class FullPipe : MemoryStream {
      public readonly ManualResetEventSlim Stuck = new ManualResetEventSlim(), Gate = new ManualResetEventSlim();
      public override void Write(byte[] b, int o, int n) { Stuck.Set(); Gate.Wait(); base.Write(b, o, n); }
      public override void Write(ReadOnlySpan<byte> b) { Stuck.Set(); Gate.Wait(); base.Write(b); }
    }

    [TestMethod]
    public void With_a_full_pipe_nothing_new_is_written_at_the_end_and_the_last_words_wait_a_quarter_second_SC_063() {
      FieldInfo tape = Prog.GetField("_out", Hidden), quiet = Prog.GetField("_suppressEvents", Hidden);
      object was = tape.GetValue(null), wasQuiet = quiet.GetValue(null);
      var pipe = new FullPipe();
      tape.SetValue(null, new StreamWriter(pipe, new UTF8Encoding(false)));
      Task stuck = null;
      try {
        quiet.SetValue(null, false);
        stuck = Task.Run(() => Call(Prog, "EmitLog", "info", "the event that fills the pipe"));
        Assert.IsTrue(pipe.Stuck.Wait(5000), "nothing was written");
        quiet.SetValue(null, true);   // the first thing RequestShutdown does
        var event_ = Task.Run(() => Call(Prog, "EmitLog", "info", "an event during the restore"));
        Assert.IsTrue(event_.Wait(5000), "an event during the restore waits for the full pipe");
        var t = Stopwatch.StartNew();
        var last = Task.Run(() => Call(Prog, "WriteLine", Mantle.Json.Obj("ev", "restore"), 250));
        Assert.IsTrue(last.Wait(5000), "the last words wait for the full pipe");
        Assert.IsTrue(t.ElapsedMilliseconds >= 200, "the last words did not wait for the pipe at all: " + t.ElapsedMilliseconds + " ms");
        Assert.IsFalse(stuck.IsCompleted, "the pipe was not full any more");
        pipe.Gate.Set();
        Assert.IsTrue(stuck.Wait(5000));
        string said = Encoding.UTF8.GetString(pipe.ToArray());
        StringAssert.Contains(said, "fills the pipe");
        Assert.IsFalse(said.Contains("restore"), "something was written after all: " + said);
      } finally {
        pipe.Gate.Set();
        try { if (stuck != null) stuck.Wait(5000); } catch (Exception) { }
        quiet.SetValue(null, wasQuiet); tape.SetValue(null, was);
      }
    }

    [TestMethod]
    public void The_helper_ends_and_writes_its_restore_down_although_nobody_reads_its_pipe_SC_063() {
      CloudOnly("it runs the helper's real end");
      string state = Path.Combine(_dir, "state.json");
      var p = Child.Start("--child=helper", "--passive", "--state-file=" + state);
      try {
        ReadUntil(p, "\"ready\"");
        string big = new string('x', 100000);
        // Written from a thread of its own: once the helper is stuck it may stop reading too.
        var send = Task.Run(() => {
          for (int i = 1; i <= 20; i++) p.StandardInput.Write("{\"id\":" + i + ",\"cmd\":\"selftest\",\"op\":\"echo\",\"value\":\"" + big + "\"}\n");
          p.StandardInput.Close();
        });
        Assert.IsTrue(send.Wait(20000), "the helper stopped reading what it is asked");
        var t = Stopwatch.StartNew();
        Assert.IsTrue(p.WaitForExit(6000), "the helper still runs 6 s after its Mantle went away with the pipe full");
        StringAssert.Contains(File.ReadAllText(state).Replace(" ", ""), "\"restored\":true", "it ended after " + t.ElapsedMilliseconds + " ms without its restore");
        Assert.IsFalse(p.StandardOutput.ReadToEnd().Contains("\"id\":20,"), "the pipe was never full, so this proved nothing");
      } finally { Child.End(p); }
    }

    // ---- SC-064: the hard exit

    [TestMethod]
    public void A_helper_that_is_stuck_for_good_is_ended_after_two_seconds_SC_064() {
      Assert.AreEqual(2000, Child.HardExitMs);
      Ends_hard(Child.Start("--child=hard-exit"));
    }

    [TestMethod]
    public void A_restore_that_never_comes_back_is_ended_after_two_seconds_SC_064() {
      CloudOnly("it runs the helper's real restore");
      Ends_hard(Child.Start("--child=wedged", Path.Combine(_dir, "state.json")));
    }

    static void Ends_hard(Process p) {
      try {
        Assert.AreEqual("armed", p.StandardOutput.ReadLine());
        var t = Stopwatch.StartNew();
        Assert.IsTrue(p.WaitForExit(8000), "it is still there after 8 s");
        Assert.AreEqual(7, p.ExitCode, "it ended with another code than the one asked for");
        Assert.IsTrue(t.ElapsedMilliseconds > 1500, "it was ended after " + t.ElapsedMilliseconds + " ms, so it was not stuck");
      } finally { Child.End(p); }
    }

    // ---- SC-065: two crashes

    [TestMethod]
    public void Two_threads_that_fail_together_still_get_one_whole_restore_SC_065() {
      CloudOnly("it runs the helper's real end");
      string state = Path.Combine(_dir, "state.json");
      var p = Child.Start("--child=helper", "--passive", "--state-file=" + state);
      try {
        ReadUntil(p, "\"ready\"");
        p.StandardInput.Write("{\"id\":1,\"cmd\":\"selftest\",\"op\":\"throw\",\"count\":4}\n"); p.StandardInput.Flush();
        string rest = p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Assert.IsTrue(p.WaitForExit(5000));
        Assert.AreEqual(1, p.ExitCode, "the runtime ended it (0x" + p.ExitCode.ToString("X8") + ") before the restore did. It said: " + rest);
        var ends = rest.Split('\n').Where(l => l.Contains("\"ev\":\"restore\"")).ToList();
        Assert.AreEqual(1, ends.Count, rest);
        StringAssert.Contains(ends[0], "\"done\":true");
        StringAssert.Contains(File.ReadAllText(state).Replace(" ", ""), "\"restored\":true");
      } finally { Child.End(p); }
    }

    static void ReadUntil(Process p, string what) {
      var t = Task.Run(() => { string l; while ((l = p.StandardOutput.ReadLine()) != null) if (l.Contains(what)) return true; return false; });
      Assert.IsTrue(t.Wait(30000) && t.Result, "the helper never said " + what);
    }

    // ---- SC-072: the cursor fence

    static object Rect(int l, int t, int r, int b) {
      Type rt = Of("Win32").GetNestedType("RECT", BindingFlags.Public | BindingFlags.NonPublic);
      object o = Activator.CreateInstance(rt);
      foreach (var (f, v) in new[] { ("left", l), ("top", t), ("right", r), ("bottom", b) }) rt.GetField(f).SetValue(o, v);
      return o;
    }

    [TestMethod]
    public void Only_a_fence_of_Mantles_own_shape_is_taken_for_one_a_dead_Mantle_left_SC_072() {
      bool Ours(int l, int t, int r, int b) { return (bool)Call(Of("EdgeClip"), "IsMantleShaped", Rect(l, t, r, b), Rect(0, 0, 1920, 1080)); }
      Assert.IsTrue(Ours(0, 0, 1920, 1079));
      Assert.IsTrue(Ours(0, 0, 1920, 1072));
      Assert.IsFalse(Ours(0, 0, 1920, 1080), "no fence at all");
      Assert.IsFalse(Ours(0, 0, 1920, 1071), "too deep to be Mantle's");
      Assert.IsFalse(Ours(0, 0, 1920, 1081));
      Assert.IsFalse(Ours(1, 0, 1920, 1079), "a game's window");
      Assert.IsFalse(Ours(0, 1, 1920, 1079));
      Assert.IsFalse(Ours(0, 0, 1919, 1079));
      Assert.IsFalse(Ours(0, 0, 3840, 1079), "two screens wide: Windows' own, not Mantle's");
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern bool ClipCursor(ref RECT r);
    [DllImport("user32.dll")] static extern bool ClipCursor(IntPtr none);
    [DllImport("user32.dll")] static extern bool GetClipCursor(out RECT r);

    [TestMethod]
    public void A_fence_a_dead_Mantle_left_is_taken_away_once_and_said_SC_072() {
      CloudOnly("it fences the real pointer for a moment");
      object[] ask = { null, 0 };
      Assert.IsNull(Of("EdgeClip").GetMethod("PrimaryRect", Hidden).Invoke(null, ask));
      int Edge(string f) { return (int)ask[0].GetType().GetField(f).GetValue(ask[0]); }
      var fence = new RECT { left = Edge("left"), top = Edge("top"), right = Edge("right"), bottom = Edge("bottom") - 2 };
      try {
        Assert.IsTrue(ClipCursor(ref fence), "the runner took no fence");
        GetClipCursor(out RECT now);
        Assert.AreEqual(fence, now, "the runner did not keep the fence, so there was nothing to take away");
        string said = (string)Call(Of("EdgeClip"), "ClearStaleAtStartup");
        Assert.AreEqual("released a stale cursor clip (" + fence.left + "," + fence.top + "," + fence.right + "," + fence.bottom +
          ") left behind by an earlier Mantle that did not run its safety path", said);
        GetClipCursor(out now);
        Assert.AreEqual(Edge("bottom"), Math.Min(now.bottom, Edge("bottom")), "the pointer is still fenced");
        Assert.IsNull(Call(Of("EdgeClip"), "ClearStaleAtStartup"), "said a second time");
      } finally { ClipCursor(IntPtr.Zero); }
    }

    // ---- SC-073: the taskbar region

    [TestMethod]
    public void The_note_of_the_last_guard_is_said_once_SC_073() {
      string note = Path.Combine(_dir, "guard.txt");
      string Take() { return (string)Call(Of("TaskbarHide"), "TakeGuardNote", note); }
      Assert.IsNull(Take(), "there is none");
      File.WriteAllText(note, "first line\r\nsecond line\r\n");
      Assert.AreEqual("first line | second line", Take());
      Assert.IsFalse(File.Exists(note), "it would be said again at the next start");
      Assert.IsNull(Take());
      File.WriteAllText(note, " \r\n");
      Assert.IsNull(Take(), "an empty note is nothing to say");
      File.WriteAllText(note, "held");
      using (File.Open(note, FileMode.Open, FileAccess.Read, FileShare.None))
        StringAssert.StartsWith(Take(), "the taskbar guard's note could not be read (");
    }

    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);

    delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASS {
      public uint style; public IntPtr proc; public int clsExtra, wndExtra; public IntPtr inst, icon, cursor, brush; public string menu, name; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    static readonly WndProc Proc = DefWindowProcW;
    // Made by hand, not by WinForms: its NativeWindow finds only the classes Windows itself brings.
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    const uint WS_POPUP = 0x80000000;

    [TestMethod]
    public void A_taskbar_left_invisible_by_a_Mantle_that_died_is_shown_again_once_SC_073() {
      CloudOnly("it makes a window");
      const string Var = "MANTLE_TBHIDE_TEST_CLASS";
      string cls = "MantleTestStandIn" + Process.GetCurrentProcess().Id, was = Environment.GetEnvironmentVariable(Var);
      IntPtr h = IntPtr.Zero; Exception broke = null;
      var up = new ManualResetEventSlim();
      var pump = new Thread(() => {
        try {
          var wc = new WNDCLASS { proc = Marshal.GetFunctionPointerForDelegate(Proc), name = cls };
          if (RegisterClassW(ref wc) == 0) throw new InvalidOperationException("no window class of the test's own");
          // It stands for the taskbar, and is never shown.
          IntPtr w = CreateWindowExW(0, cls, null, WS_POPUP, 0, 0, 200, 40, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
          if (w == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
          h = w; up.Set();
          Application.Run();
          DestroyWindow(w);
        } catch (Exception ex) { broke = ex; up.Set(); }
      });
      pump.SetApartmentState(ApartmentState.STA); pump.IsBackground = true; pump.Start();
      try {
        Assert.IsTrue(up.Wait(5000)); Assert.IsNull(broke, "" + broke);
        Environment.SetEnvironmentVariable(Var, cls);
        CollectionAssert.AreEqual(new[] { h }, ((List<IntPtr>)Call(Of("TaskbarHide"), "TrayWindows")).ToArray(), "it looks at another window than the test's");
        Assert.IsNull(Call(Of("TaskbarHide"), "ClearStaleAtStartup"), "nothing is wrong with a taskbar that shows");
        Assert.AreNotEqual(0, SetWindowRgn(h, CreateRectRgn(0, 0, 0, 0), true));
        Assert.AreEqual(1, Call(Of("TaskbarHide"), "KindOf", h), "the stand-in is not invisible");
        StringAssert.StartsWith((string)Call(Of("TaskbarHide"), "ClearStaleAtStartup"),
          "cleared a stale empty window region on 1 taskbar window left by an earlier Mantle that died with its guard (1 cleared");
        Assert.AreNotEqual(1, Call(Of("TaskbarHide"), "KindOf", h), "the stand-in is still invisible");
        Assert.IsNull(Call(Of("TaskbarHide"), "ClearStaleAtStartup"), "said a second time");
      } finally {
        Environment.SetEnvironmentVariable(Var, was);
        if (h != IntPtr.Zero) PostThreadQuit(h);
        pump.Join(3000);
      }
    }
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint tid, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr none);
    static void PostThreadQuit(IntPtr h) { PostThreadMessageW(GetWindowThreadProcessId(h, IntPtr.Zero), 0x0012, IntPtr.Zero, IntPtr.Zero); }

    // ---- ONTOP-049: ontop.set on a real window
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    const string FixtureCs = @"using System; using System.Drawing; using System.Windows.Forms;
static class P { [STAThread] static void Main(string[] a) {   // an ordinary window, on the screen, that may come to the front
  var f = new Form(); f.Text = a[0]; f.StartPosition = FormStartPosition.Manual; f.Location = new Point(120, 120); f.Size = new Size(240, 160);
  f.Shown += delegate { Console.Out.WriteLine(f.Handle.ToInt64()); Console.Out.Flush(); };
  var t = new Timer(); t.Interval = 60000; t.Tick += delegate { Application.Exit(); }; t.Start();
  Application.Run(f); } }";

    [TestMethod]
    public void What_it_answers_when_a_window_is_kept_on_top_and_let_go_ONTOP_049() {
      CloudOnly("it opens a window");
      string src = Path.Combine(_dir, "f.cs"), exe = Path.Combine(_dir, "mantle-ontop-fixture.exe");
      File.WriteAllText(src, FixtureCs);
      string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
      using (var c = Process.Start(new ProcessStartInfo(csc, "/nologo /target:winexe /out:\"" + exe + "\" \"" + src + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) {
        string said = c.StandardOutput.ReadToEnd(); c.WaitForExit(); Assert.AreEqual(0, c.ExitCode, said);
      }
      Process Open(string title) {
        return Process.Start(new ProcessStartInfo(exe, "\"" + title + "\"") { UseShellExecute = false, RedirectStandardOutput = true });
      }
      string Ask(string cmd, string hwnd, Dictionary<string, object> more, out System.Collections.IDictionary r) {
        // Numbers go in as the wire brings them: Json.Parse gives every one as a double, and a plain int reads as "not given".
        var q = more.ToDictionary(x => x.Key, x => x.Value is int n ? (double)n : x.Value); q["hwnd"] = hwnd;
        string err = InProcess.Run(cmd, q, out object o); r = (System.Collections.IDictionary)o; return err;
      }
      Dictionary<string, object> With(params (string, object)[] kv) { return kv.ToDictionary(x => x.Item1, x => x.Item2); }
      void Fine(string said, string doing) { Assert.IsTrue(said == null, doing + " was refused: " + said); }

      Process mine = null, other = null;
      try {
        // The window kept on top opens last, once the other one is there, so it is the one in front, as a person's would be.
        other = Open("Another window"); string h2 = other.StandardOutput.ReadLine();
        mine = Open("Mantle ontop fixture"); string h = mine.StandardOutput.ReadLine();
        System.Collections.IDictionary r, seen = null;
        // A window gives its handle before it is on the screen for certain: at most 5 s for that.
        for (int i = 0; i < 50 && !(Ask("ontop.info", h, With(), out seen) == null && seen["refuse"] == null); i++) System.Threading.Thread.Sleep(100);
        string facts = seen == null ? "nothing is known of the window" : "the test's own window: " + seen["fixture"] + ", program " + Path.GetFileName("" + seen["exe"]) +
          ", in the test folder: " + ("" + seen["exe"]).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) +
          ", class " + seen["cls"] + ", showing: " + seen["visible"] + ", hung: " + seen["hung"] +
          ", in front: " + (GetForegroundWindow().ToInt64().ToString() == h);
        bool Top() { Fine(Ask("ontop.info", h, With(), out var i), "asking about the window"); Fine((string)i["refuse"], "keeping this window on top"); return (bool)i["topmost"]; }

        Assert.AreEqual("ontop.set needs on: true (keep on top) or false (stop)", Ask("ontop.set", h, With(), out r));
        Assert.AreEqual("that window has closed (its handle now belongs to another program)", Ask("ontop.set", h, With(("on", true), ("pid", 4)), out r));
        Assert.IsFalse(Top(), "a refused question changed the window");

        Fine(Ask("ontop.set", h, With(("on", true), ("dryRun", true)), out r), "a dry run (" + facts + ")");
        Assert.AreEqual("SetWindowPos HWND_TOPMOST", r["would"]);
        Assert.IsFalse(Top(), "a dry run changed the window");

        Fine(Ask("ontop.set", h, With(("on", true), ("pid", mine.Id)), out r), "keeping it on top (" + facts + ")");
        CollectionAssert.AreEquivalent(new[] { "hwnd", "pid", "name", "was", "topmost", "changed", "tries", "fixture", "ms" }, r.Keys.Cast<string>().ToArray());
        Assert.AreEqual(h, r["hwnd"]); Assert.AreEqual(mine.Id, r["pid"]); Assert.AreEqual(false, r["was"]); Assert.AreEqual(true, r["topmost"]); Assert.AreEqual(true, r["changed"]);
        Assert.IsTrue(Top(), "it says on top and the window is not");

        Fine(Ask("ontop.set", h, With(("on", true)), out r), "keeping it on top a second time");
        Assert.AreEqual(false, r["changed"], "it was on top already"); Assert.AreEqual(0, r["tries"]);

        Fine(Ask("ontop.set", h, With(("on", false)), out r), "letting it go");
        Assert.AreEqual(true, r["was"]); Assert.AreEqual(false, r["topmost"]);
        Assert.IsFalse(Top(), "it is still on top");

        // A test run changes only the test's own window, and says what it would have done.
        StringAssert.EndsWith(Ask("ontop.set", h2, With(("on", true)), out r), ": would have kept window " + h2 + " on top");

        mine.Kill(); mine.WaitForExit();
        Assert.AreEqual("that window has closed", Ask("ontop.set", h, With(("on", false)), out r));
      } finally { if (mine != null) Child.End(mine); if (other != null) Child.End(other); }
    }
  }
}
