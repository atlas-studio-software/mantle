// FilesBox.Engine.cs - the half of FilesBox that runs the helper's real copy engine in this process and makes a second
// drive, and FilesBox's own tests. FilesBox.cs (the folder and its guard) says what may be touched.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Files {
  internal sealed partial class FilesBox {
    const string EnvVar = "MANTLE_FILES_SANDBOX";
    string _envWas;
    readonly List<string> _bin = new List<string>();

    partial void Opened() { _envWas = Environment.GetEnvironmentVariable(EnvVar); Environment.SetEnvironmentVariable(EnvVar, Sandbox); }
    partial void Closing() { if (_bin.Count > 0) try { Bin("purge", _bin.Distinct().ToArray()); } catch (AssertFailedException) { } }
    partial void NotCleaned(Exception why) { Shape.Note("files-engine.txt", "a box was not cleaned up: " + why.GetType().Name); }
    partial void Closed() { Environment.SetEnvironmentVariable(EnvVar, _envWas); }

    /// A box for the engine tests: the cloud runner only.
    public static FilesBox ForEngine() {
      if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        Assert.Inconclusive("the real copy engine is only run on the cloud runner, never on a person's own PC");
      return new FilesBox();
    }

    /// A second name for the same file, both inside the box.
    public string HardLink(string at, string to) {
      Guarded(to); Dir(Path.GetDirectoryName(Guarded(at)));
      Sh("cmd.exe", "/c mklink /H \"" + at + "\" \"" + to + "\"");
      if (!File.Exists(at)) throw new InvalidOperationException("the hard link was not made");
      return at;
    }

    /// A second drive: a small virtual disk kept in the box and mounted on a folder of the sandbox. Inconclusive when it cannot be made.
    public string Volume(string name, int mb) {
      string at = Dir(P(name)), vhd = Path.Combine(Home, name + ".vhdx");
      _vhds.Add(vhd);
      string said = DiskPart("create vdisk file=\"" + vhd + "\" maximum=" + mb + " type=expandable", "select vdisk file=\"" + vhd + "\"", "attach vdisk",
        "create partition primary", "format fs=ntfs label=MANTLETEST quick", "remove all noerr", "assign mount=\"" + at + "\"");
      if (!IsLink(at)) Assert.Inconclusive("SKIPPED: the second drive could not be made: " + said.Replace("\r\n", " / "));
      _mounts.Add(at);
      return at;
    }

    // ---- the engine
    public sealed class Item { public string Src, Dst, Why, Key; public bool Ok; }
    public sealed class End {
      public string Refused;            // the command's own no: nothing was started
      public bool Ok, Aborted; public string Reason; public List<Item> Items = new List<Item>(); public string Raw = "";
      public override string ToString() { return Refused != null ? "refused: " + Refused : "ok=" + Ok + " aborted=" + Aborted + " reason=" + Reason + " | " +
        string.Join("; ", Items.Select(i => Leaf(i.Src) + ">" + Leaf(i.Dst) + " " + (i.Ok ? "ok" : i.Why))); }
      static string Leaf(string p) { return p == null ? "-" : p.Substring(p.LastIndexOf('\\') + 1); }
    }

    /// Run a files.* command; when it starts a job, wait for its end. onProgress runs on the engine's own thread, between two steps of the work.
    public End Run(string cmd, Dictionary<string, object> args, Action<string, IDictionary> onProgress = null, int waitMs = 90000) {
      string job = "t" + Guid.NewGuid().ToString("N").Substring(0, 10);
      args["job"] = job;
      using (var tap = new EventTap()) {
        var done = new ManualResetEventSlim();
        IDictionary end = null;
        string raw = "";
        tap.On = line => {
          var m = Mantle.Json.Parse(line) as IDictionary;
          if (m == null || !job.Equals(m["job"])) return;
          if ("files.opdone".Equals(m["ev"])) { end = m; raw = line; done.Set(); }
          else if (onProgress != null && "files.progress".Equals(m["ev"])) onProgress(job, m);
        };
        object result;
        string err = InProcess.Run(cmd, (Dictionary<string, object>)Mantle.Json.Parse(Mantle.Json.Write(args)), out result);
        if (err != null) return new End { Refused = err };
        if (!done.Wait(waitMs)) {
          Cancel(job);
          Assert.Fail(cmd + " did not end in " + waitMs / 1000 + " s (it may be waiting on a dialog nobody can see)" + (done.Wait(15000) ? "; it stopped when told to" : "; it did not stop when told to either"));
        }
        if (tap.Fault != null) throw new InvalidOperationException("the test's own progress step failed", tap.Fault);
        var e = new End { Ok = true.Equals(end["ok"]), Aborted = true.Equals(end["aborted"]), Reason = end["reason"] as string, Raw = raw };
        foreach (IDictionary r in (IList)end["results"])
          e.Items.Add(new Item { Src = r["src"] as string, Dst = r["dst"] as string, Why = r["why"] as string, Key = r.Contains("key") ? r["key"] as string : null, Ok = true.Equals(r["ok"]) });
        foreach (var i in e.Items) if (i.Key != null) _bin.Add(i.Key);
        return e;
      }
    }
    // ---- a question Windows asks
    delegate bool EachWindow(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

    static List<KeyValuePair<IntPtr, string>> Shown() {
      var all = new List<KeyValuePair<IntPtr, string>>();
      uint me = (uint)Process.GetCurrentProcess().Id;
      EnumWindows((h, l) => {
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid != me || !IsWindowVisible(h)) return true;
        var c = new StringBuilder(200); var t = new StringBuilder(200);
        GetClassNameW(h, c, 200); GetWindowTextW(h, t, 200);
        all.Add(new KeyValuePair<IntPtr, string>(h, c + " '" + t + "'"));
        return true;
      }, IntPtr.Zero);
      return all;
    }

    /// Run `work`, and answer every dialog this process shows meanwhile with no: closed first, then Cancel, then No. Never yes.
    /// `asked` runs once per dialog, before it is answered.
    public static End SayingNo(Func<End> work, Action<string> asked) {
      var before = new HashSet<IntPtr>(Shown().Select(w => w.Key));
      var tries = new Dictionary<IntPtr, int>();
      Exception fault = null;
      using (var stop = new ManualResetEventSlim()) {
        var t = new Thread(() => {
          try {
            while (!stop.Wait(500))
              foreach (var w in Shown().Where(w => !before.Contains(w.Key))) {
                int n; tries.TryGetValue(w.Key, out n); tries[w.Key] = n + 1;
                if (n == 0) Shape.Note("files-engine.txt", "  a window came up: " + w.Value);
                if (!w.Value.StartsWith("#32770 ", StringComparison.Ordinal)) continue;
                if (n == 0) { asked(w.Value); PostMessageW(w.Key, 0x10, IntPtr.Zero, IntPtr.Zero); }        // WM_CLOSE
                else if (n % 4 == 2) PostMessageW(w.Key, 0x111, (IntPtr)2, IntPtr.Zero);                    // WM_COMMAND, IDCANCEL
                else if (n % 4 == 0) PostMessageW(w.Key, 0x111, (IntPtr)7, IntPtr.Zero);                    // WM_COMMAND, IDNO
              }
          } catch (Exception e) { fault = e; }
        }) { IsBackground = true };
        t.Start();
        try { return work(); }
        finally { stop.Set(); t.Join(5000); if (fault != null) Shape.Note("files-engine.txt", "  the watch for dialogs failed: " + fault.Message); }
      }
    }

    public static void Cancel(string job) { object _; InProcess.Run("files.cancel", new Dictionary<string, object> { { "job", job } }, out _); }

    public End Op(string op, string[] items, string dest = null, string conflict = null, string name = null, bool confirmed = false, Action<string, IDictionary> onProgress = null) {
      var a = new Dictionary<string, object> { { "op", op }, { "confirmed", confirmed } };
      if (items != null) a["items"] = items.Cast<object>().ToArray();
      if (dest != null) a["dest"] = dest;
      if (name != null) a["name"] = name;
      if (conflict != null) a["conflict"] = conflict;
      return Run("files.op", a, onProgress);
    }
    public End Bin(string op, params string[] keys) { return Bin(op, keys, null); }
    public End Bin(string op, string[] keys, Action<string, IDictionary> onProgress) {
      return Run("files.recycle." + op, new Dictionary<string, object> { { "keys", keys.Cast<object>().ToArray() }, { "confirmed", op == "purge" } }, onProgress);
    }
  }

  /// The sidecar's event lines, taken while a command runs in this process: they go to Program's own output
  /// stream (null until Main, which never runs here). Lines arrive on the thread that wrote them.
  internal sealed class EventTap : Stream {
    static readonly FieldInfo Out = typeof(Mantle.Json).Assembly.GetType("Mantle.Program", true).GetField("_out", BindingFlags.NonPublic | BindingFlags.Static);
    readonly object _was;
    readonly List<byte> _line = new List<byte>();
    public Action<string> On;
    public Exception Fault;
    public EventTap() {
      Assert.IsNotNull(Out, "the sidecar's output stream was not found");
      _was = Out.GetValue(null);
      Out.SetValue(null, new StreamWriter(this, new UTF8Encoding(false)));
    }
    public override void Write(byte[] b, int off, int n) {
      for (int i = off; i < off + n; i++) {
        if (b[i] != (byte)'\n') { _line.Add(b[i]); continue; }
        string l = Encoding.UTF8.GetString(_line.ToArray());
        _line.Clear();
        try { if (On != null) On(l); } catch (Exception ex) { Fault = ex; }
      }
    }
    protected override void Dispose(bool d) { if (Out.GetValue(null) is StreamWriter w && w.BaseStream == this) Out.SetValue(null, _was); base.Dispose(d); }
    public override void Flush() { }
    public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => 0; public override long Position { get => 0; set { } }
    public override int Read(byte[] b, int o, int n) => 0; public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
  }

  [TestClass]
  public class FilesBoxTests {
    [TestMethod]
    public void The_helper_refuses_every_path_outside_its_own_folder() {
      using (var b = new FilesBox()) {
        Assert.IsNull(FilesBox.Check(b.Home, b.P("a.txt")));
        Assert.IsNull(FilesBox.Check(b.Home, @"\\?\" + b.P("a.")));
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
        foreach (string bad in new[] { null, "", "a.txt", @"C:a", @"C:\", @"C:\Windows\a", temp, temp + @"\a", Path.GetDirectoryName(b.Home), b.Home + "x", b.Home + @"x\a",
          b.P(@"..\..\a"), b.P(@"a\..\b"), b.P("../../a"), @"\\?\" + b.P(@"..\a"), @"\\server\share\a", @"\\.\PhysicalDrive0" })
          Assert.IsNotNull(FilesBox.Check(b.Home, bad), "allowed: " + bad);
        // a home that is not a box is refused, whatever it holds
        foreach (string home in new[] { @"C:\", @"C:\Windows", temp, Path.GetDirectoryName(b.Home), b.Sandbox }) Assert.IsNotNull(FilesBox.Check(home, home + @"\a\b"), "a home allowed: " + home);
        Assert.ThrowsException<InvalidOperationException>(() => b.File_(temp + @"\not-a-box.txt", "x"));
        Assert.ThrowsException<InvalidOperationException>(() => b.Remove(b.P(@"..\..\x")));
        Assert.IsFalse(File.Exists(temp + @"\not-a-box.txt"));
      }
    }

    [TestMethod]
    public void The_helper_never_goes_through_a_junction_and_cleaning_up_leaves_its_target() {
      using (var other = new FilesBox()) {
        string kept = other.File_(other.P(@"kept\a.txt"), "kept");
        string home;
        using (var b = new FilesBox()) {
          home = b.Home;
          string link = b.Junction(b.P("link"), b.Dir(b.P("target")));
          b.File_(b.P(@"target\a.txt"), "in the target");
          Assert.AreEqual("behind a link", FilesBox.Check(b.Home, link + @"\a.txt"));
          Assert.ThrowsException<InvalidOperationException>(() => b.Text(link + @"\a.txt"));
          Assert.ThrowsException<InvalidOperationException>(() => b.Remove(link + @"\a.txt"));
          Assert.ThrowsException<InvalidOperationException>(() => b.Junction(b.P("out"), other.P("kept")));   // not even a link out of the box
          Assert.AreEqual("link", b.Tree(b.Sandbox)["link"]);
          Assert.IsFalse(b.Tree(b.Sandbox).ContainsKey(@"link\a.txt"));
          // one made behind the helper's back
          var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + b.P("out") + "\" \"" + other.P("kept") + "\"") { UseShellExecute = false, CreateNoWindow = true });
          p.WaitForExit();
          Assert.AreEqual("behind a link", FilesBox.Check(b.Home, b.P(@"out\a.txt")));
        }
        Assert.IsFalse(Directory.Exists(home), "the box is gone");
        Assert.AreEqual("kept", other.Text(kept));
      }
    }
  }
}
