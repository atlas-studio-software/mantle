// OnTopWindowTests.cs - what "keep on top" really does to a window, asked of Windows and not of the sidecar
// (sidecar/test-ontop.js). The windows are the test's own: a small program compiled into a new folder under %TEMP% that puts
// them far off the screen and never takes the keyboard. The sidecar code runs passive: every window that is not such a
// fixture is refused. Cloud runner only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class OnTopWindowTests {
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);

    static bool OnTop(long h) => (GetWindowLongPtrW(new IntPtr(h), -20).ToInt64() & 8) != 0;   // GWL_EXSTYLE, WS_EX_TOPMOST
    static string Place(long h) { GetWindowRect(new IntPtr(h), out RECT r); return r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom; }

    const string Source = @"
using System; using System.Drawing; using System.IO; using System.Runtime.InteropServices; using System.Threading; using System.Windows.Forms;
[assembly: System.Reflection.AssemblyTitle(""Fixture Notes"")]
class Form2 : Form {
  public bool Stubborn;
  protected override bool ShowWithoutActivation { get { return true; } }
  protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80; return cp; } }
  protected override void WndProc(ref Message m) {
    if (Stubborn && m.Msg == 0x46) {   // WM_WINDOWPOSCHANGING: an app that keeps its own place among the windows
      int at = IntPtr.Size * 2 + 16;
      Marshal.WriteInt32(m.LParam, at, Marshal.ReadInt32(m.LParam, at) | 4);
    }
    base.WndProc(ref m);
  }
}
static class P {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASS { public uint style; public IntPtr proc; public int a, b; public IntPtr inst, icon, cursor, back; public string menu, name; }
  [DllImport(""user32.dll"", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WNDCLASS c);
  [DllImport(""user32.dll"", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
  [DllImport(""user32.dll"", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport(""dwmapi.dll"")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
  delegate IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l);
  static readonly Proc Def = DefWindowProcW;
  static string Log;
  static void Say(string s) { try { File.AppendAllText(Log, s + ""\r\n""); } catch (Exception) { } }
  static Form2 Make(string key, bool top) {
    var f = new Form2();
    f.Text = ""Mantle ontop fixture "" + key; f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-6000, -6000); f.Size = new Size(240, 160); f.TopMost = top;
    f.Show();
    Say(""HWND "" + key + "" "" + f.Handle.ToInt64());
    return f;
  }
  [STAThread] static void Main(string[] a) {
    Log = a[0];
    var end = new System.Windows.Forms.Timer(); end.Interval = 120000; end.Tick += delegate { Application.ExitThread(); }; end.Start();
    Form2 main = Make(""main"", false);
    Make(""pre"", true);
    Make(""small"", true).WindowState = FormWindowState.Minimized;
    Make(""hidden"", true).Hide();
    int on = 1;
    Form2 cloaked = Make(""cloaked"", false); DwmSetWindowAttribute(cloaked.Handle, 13, ref on, 4);
    Make(""stubborn"", false).Stubborn = true;
    var c = new WNDCLASS(); c.proc = Marshal.GetFunctionPointerForDelegate(Def); c.name = ""ApplicationFrameWindow"";
    RegisterClassW(ref c);
    IntPtr frame = CreateWindowExW(0x08000080, c.name, ""Mantle ontop fixture frame"", 0x90000000, -6000, -6000, 240, 160, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    Say(""HWND frame "" + frame.ToInt64());
    string cmd = Log + "".cmd"";
    var poll = new System.Windows.Forms.Timer(); poll.Interval = 60;
    poll.Tick += delegate {
      string s = null;
      try { if (File.Exists(cmd)) { s = File.ReadAllText(cmd).Trim(); File.Delete(cmd); } } catch (Exception) { s = null; }
      if (s == ""CLOSE"") { main.Close(); Say(""CLOSED""); }
      else if (s == ""HANG"") { Say(""HANGING""); Thread.Sleep(14000); Say(""AWAKE""); }
    };
    poll.Start();
    Say(""READY"");
    Application.Run();
  }
}";

    sealed class Fixture : IDisposable {
      readonly string _dir = Path.Combine(Path.GetTempPath(), "mantle-ontop-" + Guid.NewGuid().ToString("N").Substring(0, 8));
      readonly string _log;
      public readonly Process Proc;
      readonly Dictionary<string, long> _hwnds = new Dictionary<string, long>();
      public long this[string key] => _hwnds[key];

      public Fixture() {
        Directory.CreateDirectory(_dir);
        string src = Path.Combine(_dir, "fixture.cs"), exe = Path.Combine(_dir, "mantle-ontop-fixture.exe");
        _log = Path.Combine(_dir, "log.txt");
        File.WriteAllText(src, Source);
        var csc = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
          "/nologo /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:\"" + exe + "\" \"" + src + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
        string said = csc.StandardOutput.ReadToEnd();
        csc.WaitForExit();
        Assert.AreEqual(0, csc.ExitCode, "the fixture did not compile: " + said);
        Proc = Process.Start(new ProcessStartInfo(exe, "\"" + _log + "\"") { UseShellExecute = false });
        Wait("READY", 15000);
        foreach (var l in Lines().Where(l => l.StartsWith("HWND ", StringComparison.Ordinal))) _hwnds[l.Split(' ')[1]] = long.Parse(l.Split(' ')[2]);
      }

      string[] Lines() {
        try { using (var r = new StreamReader(new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) return r.ReadToEnd().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries); }
        catch (IOException) { return new string[0]; }
      }
      public void Wait(string line, int ms) {
        var sw = Stopwatch.StartNew();
        while (!Lines().Contains(line)) { Assert.IsTrue(sw.ElapsedMilliseconds < ms, "the fixture never said " + line); Thread.Sleep(50); }
      }
      public void Tell(string cmd) => File.WriteAllText(_log + ".cmd", cmd);
      public void Dispose() {
        try { if (!Proc.HasExited) { Proc.Kill(); Proc.WaitForExit(5000); } } catch (InvalidOperationException) { }
        for (int i = 0; i < 20; i++) { try { Directory.Delete(_dir, true); return; } catch (IOException) { } catch (UnauthorizedAccessException) { } Thread.Sleep(100); }
      }
    }

    static Fixture Open() {
      if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")))
        Assert.Inconclusive("shows and changes windows of its own: runs on the cloud runner only");
      return new Fixture();
    }

    static string Call(string cmd, out IDictionary answer, params object[] args) {
      var q = new Dictionary<string, object> { ["cmd"] = cmd };
      for (int i = 0; i < args.Length; i += 2) q[(string)args[i]] = args[i + 1];
      string err = InProcess.Run(cmd, q, out object result);
      answer = result as IDictionary;
      return err;
    }
    static string Set(long h, bool on, out IDictionary answer, int pid = 0) => Call("ontop.set", out answer, "hwnd", h.ToString(), "on", on, "pid", (double)pid);   // a number off the wire is a double
    static IDictionary Info(long h) { Assert.IsNull(Call("ontop.info", out IDictionary a, "hwnd", h.ToString())); return a; }

    [TestMethod]
    public void A_window_really_goes_on_top_and_back_without_moving_or_taking_the_keyboard_ONTOP_024_046_049_050() {
      using (var f = Open()) {
        long h = f["main"];
        IntPtr front = GetForegroundWindow();
        string at = Place(h);
        Assert.IsFalse(OnTop(h));
        Assert.IsNull(Set(h, true, out IDictionary a, f.Proc.Id));
        Assert.IsTrue(OnTop(h), "Windows does not have the window on top");
        CollectionAssert.AreEquivalent(new[] { "hwnd", "pid", "name", "was", "topmost", "changed", "tries", "fixture", "ms" }, a.Keys.Cast<string>().ToArray());
        Assert.AreEqual(h.ToString(), a["hwnd"]);
        Assert.AreEqual(f.Proc.Id, a["pid"]);
        Assert.AreEqual("Fixture Notes", a["name"], "the name is not the program's own");
        Assert.AreEqual("False True True True", a["was"] + " " + a["topmost"] + " " + a["changed"] + " " + a["fixture"]);
        int tries = Convert.ToInt32(a["tries"]);
        Assert.IsTrue(tries >= 1 && tries <= 3, "tries " + tries);

        // already so: nothing is done and it says so
        Assert.IsNull(Set(h, true, out a));
        Assert.AreEqual("True True False 0", a["was"] + " " + a["topmost"] + " " + a["changed"] + " " + a["tries"]);

        Assert.IsNull(Set(h, false, out a));
        Assert.IsFalse(OnTop(h), "Windows still has the window on top");
        Assert.AreEqual("True False True", a["was"] + " " + a["topmost"] + " " + a["changed"]);
        Assert.AreEqual(at, Place(h), "the window moved or changed its size");
        Assert.AreEqual(front, GetForegroundWindow(), "another window came to the front");

        // stopping works on a window that was on top by itself, on a minimised one and on a hidden one
        foreach (string key in new[] { "pre", "small", "hidden" }) {
          Assert.IsTrue(OnTop(f[key]), key);
          Assert.IsNull(Set(f[key], false, out a), key);
          Assert.IsFalse(OnTop(f[key]), key + " is still on top");
        }

        // Mantle keeps none of its own windows on top this way
        using (var other = Process.GetCurrentProcess()) Assert.AreEqual("that is one of Mantle's own windows", OwnWindow(other));
      }
    }

    /// A window of this very process, which stands for Mantle's own.
    static string OwnWindow(Process me) {
      IntPtr h = CreateWindowExW(0x08000080, "STATIC", "Mantle ontop fixture of its own", 0x80000000, -6000, -6000, 10, 10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
      Assert.AreNotEqual(IntPtr.Zero, h);
      try { string why = Set(h.ToInt64(), true, out _, me.Id); Assert.IsFalse(OnTop(h.ToInt64())); return why; } finally { DestroyWindow(h); }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);

    [TestMethod]
    public void A_window_that_cannot_be_kept_is_refused_in_words_that_name_it_ONTOP_012_014_015_025() {
      using (var f = Open()) {
        Assert.AreEqual("Fixture Notes is not showing (hidden, or on another desktop)", Set(f["hidden"], true, out _));
        Assert.AreEqual("Fixture Notes is not showing (hidden, or on another desktop)", Set(f["cloaked"], true, out _));
        Assert.IsFalse(OnTop(f["cloaked"]));
        IDictionary info = Info(f["cloaked"]);
        Assert.AreEqual(false, info["visible"]);
        StringAssert.Contains((string)info["refuse"], "is not showing");

        // a frame Windows hosts apps in is named by its title: its program is only the host
        info = Info(f["frame"]);
        Assert.AreEqual("ApplicationFrameWindow", info["cls"]);
        Assert.AreEqual("Mantle ontop fixture frame", info["name"]);
        Assert.IsNull(info["refuse"]);

        // the desktop is Windows' own
        long desk = GetShellWindow().ToInt64();
        if (desk != 0) {
          Assert.AreEqual("that is part of Windows' desktop, taskbar or Start, which Mantle leaves where Windows puts it", Set(desk, true, out _));
          Assert.IsFalse(OnTop(desk));
        }

        // an app that puts its own order back: three tries, then the truth
        var sw = Stopwatch.StartNew();
        Assert.AreEqual("Windows accepted the change, but Fixture Notes is still not on top after 3 tries (the app may put its own z-order back)", Set(f["stubborn"], true, out _));
        Assert.IsTrue(sw.ElapsedMilliseconds < 2000, sw.ElapsedMilliseconds + " ms");

        // the handle of another program, and a window that went
        long h = f["main"];
        Assert.AreEqual("that window has closed (its handle now belongs to another program)", Set(h, true, out _, f.Proc.Id + 1));
        Assert.IsFalse(OnTop(h));
        f.Tell("CLOSE");
        f.Wait("CLOSED", 5000);
        Assert.AreEqual("that window has closed", Set(h, true, out _));
        Assert.AreEqual("that window has closed", Call("ontop.info", out _, "hwnd", h.ToString()));
      }
    }

    [TestMethod]
    public void A_window_that_does_not_answer_is_refused_at_once_and_a_slow_one_holds_no_question_up_ONTOP_016_026() {
      _ = Features.Table;   // the feature files name their lanes as they register
      string Lane(string cmd) => Lanes.For(cmd, new Dictionary<string, object> { ["cmd"] = cmd });
      Assert.AreEqual(Lanes.Slow, Lane("ontop.set"));
      foreach (string ask in new[] { "ontop.front", "ontop.info", "ontop.check" }) Assert.AreEqual(Lanes.Ui, Lane(ask), ask);

      using (var f = Open()) {
        long h = f["main"];
        f.Tell("HANG");
        f.Wait("HANGING", 5000);
        // it has just stopped answering, so Windows does not call it hung yet and the change waits on it: the questions do not
        string late = "never answered";
        var set = new Thread(() => late = Set(h, true, out _)) { IsBackground = true };
        set.Start();
        Thread.Sleep(200);
        var sw = Stopwatch.StartNew();
        Info(h);
        Assert.IsNull(Call("ontop.check", out IDictionary c, "hwnds", new List<object> { new Dictionary<string, object> { ["hwnd"] = h.ToString(), ["pid"] = f.Proc.Id } }));
        Assert.AreEqual(true, ((IDictionary)((IList)c["windows"])[0])["alive"]);
        Assert.IsTrue(sw.ElapsedMilliseconds < 1000, "the questions waited " + sw.ElapsedMilliseconds + " ms");

        sw.Restart();
        while (!IsHungAppWindow(new IntPtr(h))) { Assert.IsTrue(sw.ElapsedMilliseconds < 11000, "Windows never called the window hung"); Thread.Sleep(50); }
        sw.Restart();
        Assert.AreEqual("Fixture Notes is not responding, so Windows cannot move it right now", Set(f["pre"], false, out _));
        Assert.IsTrue(sw.ElapsedMilliseconds < 1000, "the refusal took " + sw.ElapsedMilliseconds + " ms");
        Assert.IsTrue(OnTop(f["pre"]));

        f.Wait("AWAKE", 16000);
        Assert.IsTrue(set.Join(5000), "the change never came back");
        Assert.AreNotEqual("never answered", late);
      }
    }
  }
}
