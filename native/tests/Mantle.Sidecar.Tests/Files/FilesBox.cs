// FilesBox.cs - the only way these tests touch a disk. A box is one folder made under the temp folder
// (temp\mantle-files-tests\<random>), with a `sandbox` in it that the engine may write in and an `outside`
// it may not. Every path goes through Check first: not in the box, a `..`, or behind a link, and the test stops there.
// The engine tests run on the cloud runner only (GITHUB_ACTIONS); on a person's own PC they are Inconclusive.
// Nothing here empties the Recycle Bin: a test takes back or purges its own items by their keys.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Files {
  internal sealed class FilesBox : IDisposable {
    const string Family = "mantle-files-tests";
    const string EnvVar = "MANTLE_FILES_SANDBOX";
    public readonly string Home, Sandbox;
    readonly string _envWas;
    readonly List<string> _mounts = new List<string>(), _vhds = new List<string>(), _denied = new List<string>(), _bin = new List<string>();

    public FilesBox() {
      Home = Path.Combine(Path.GetFullPath(Path.GetTempPath()), Family, Guid.NewGuid().ToString("N").Substring(0, 12));
      Directory.CreateDirectory(Home);
      Sandbox = Path.Combine(Home, "sandbox");
      Directory.CreateDirectory(Sandbox);
      Directory.CreateDirectory(Path.Combine(Home, "outside"));
      _envWas = Environment.GetEnvironmentVariable(EnvVar);
      Environment.SetEnvironmentVariable(EnvVar, Sandbox);
    }

    /// A box for the engine tests: the cloud runner only.
    public static FilesBox ForEngine() {
      if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        Assert.Inconclusive("the real copy engine is only run on the cloud runner, never on a person's own PC");
      return new FilesBox();
    }

    /// Why this path may not be touched, or null. `home` is a box's own folder; `mounts` are volumes the box itself mounted.
    public static string Check(string home, string path, ICollection<string> mounts = null) {
      if (string.IsNullOrEmpty(path)) return "no path";
      string plain = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
      if (plain.Split('\\', '/').Any(s => s == ".." || s == ".")) return "a path with . or .. in it";
      if (!Path.IsPathFullyQualified(plain) || plain.StartsWith(@"\\", StringComparison.Ordinal)) return "not a full path on a drive";
      string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'), family = Path.Combine(temp, Family);
      if (!Under(family, home) || Path.GetDirectoryName(home).Length != family.Length) return "the box is not under the temp folder";
      if (!Under(home, plain) && !string.Equals(home, plain, StringComparison.OrdinalIgnoreCase)) return "outside the box";
      // every folder on the way, from the family folder down; the last name itself may be a link (it is made, looked at or removed, never followed)
      string at = temp;
      string[] names = plain.Substring(temp.Length + 1).Split('\\');
      for (int i = 0; i < names.Length - 1; i++) {
        at = at + "\\" + names[i];
        if (IsLink(at) && (mounts == null || !mounts.Contains(at, StringComparer.OrdinalIgnoreCase))) return "behind a link";
      }
      return null;
    }

    static bool Under(string root, string p) { return p.Length > root.Length + 1 && p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase); }
    static string Ext(string p) { return p.StartsWith(@"\\?\", StringComparison.Ordinal) ? p : @"\\?\" + p; }
    static bool IsLink(string p) {
      try { return (File.GetAttributes(Ext(p)) & FileAttributes.ReparsePoint) != 0; }
      catch (FileNotFoundException) { return false; }
      catch (DirectoryNotFoundException) { return false; }
    }

    string Guarded(string full) {
      string why = Check(Home, full, _mounts);
      if (why != null) throw new InvalidOperationException("the test tried to touch a path it may not: " + why);
      return Ext(full);
    }

    /// A path in the sandbox, as the engine is given it. Naming it touches nothing.
    public string P(string rel) { return Sandbox + "\\" + rel; }
    public string Outside(string rel) { return Path.Combine(Home, "outside") + "\\" + rel; }

    // ---- what the tests do to the disk themselves (full paths)
    public string Dir(string p) { Directory.CreateDirectory(Guarded(p)); return p; }
    public string File_(string p, string text) {
      Dir(Path.GetDirectoryName(p));
      File.WriteAllText(Guarded(p), text);
      return p;
    }
    public string Big(string p, int mb, int seed) {
      Dir(Path.GetDirectoryName(p));
      var b = new byte[1 << 20];
      new Random(seed).NextBytes(b);
      using (var f = File.Create(Guarded(p))) for (int i = 0; i < mb; i++) { b[0] = (byte)i; f.Write(b, 0, b.Length); }
      return p;
    }
    public void Remove(string p) { File.Delete(Guarded(p)); }
    public void RemoveDir(string p) { Directory.Delete(Guarded(p), false); }
    public void ReadOnly(string p) { File.SetAttributes(Guarded(p), FileAttributes.ReadOnly); }
    public FileStream Hold(string p, FileShare share, FileAccess access = FileAccess.Read) { return new FileStream(Guarded(p), FileMode.Open, access, share); }
    public string Text(string p) { string g = Guarded(p); return File.Exists(g) ? File.ReadAllText(g) : null; }
    public bool There(string p) { string g = Guarded(p); return File.Exists(g) || Directory.Exists(g); }

    /// Every file and folder under p by its relative name: a file by size and content hash, a folder as "dir", a link as "link" (never followed).
    public SortedDictionary<string, string> Tree(string p) {
      var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      Walk(Guarded(p), "", all);
      return all;
    }
    static void Walk(string dir, string rel, SortedDictionary<string, string> all) {
      if (File.Exists(dir)) { all["."] = Hash(dir); return; }
      if (!Directory.Exists(dir)) return;
      foreach (string e in Directory.GetFileSystemEntries(dir)) {
        string name = rel + e.Substring(e.LastIndexOf('\\') + 1);
        var at = File.GetAttributes(e);
        if ((at & FileAttributes.ReparsePoint) != 0) all[name] = "link";
        else if ((at & FileAttributes.Directory) != 0) { all[name] = "dir"; Walk(e, name + "\\", all); }
        else all[name] = Hash(e);
      }
    }
    static string Hash(string f) {
      using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
      using (var h = SHA256.Create()) return s.Length + ":" + Convert.ToHexString(h.ComputeHash(s)).Substring(0, 16);
    }

    /// A junction inside the box to a folder inside the box.
    public string Junction(string at, string to) {
      Guarded(at); Guarded(to);
      Sh("cmd.exe", "/c mklink /J \"" + at + "\" \"" + to + "\"");
      Assert.IsTrue(IsLink(at), "the junction was not made");
      return at;
    }

    static readonly SecurityIdentifier Everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
    /// Refuse everyone these rights on a file or folder; taken away again at the end.
    public void Deny(string p, FileSystemRights rights) {
      Acl(Guarded(p), s => s.AddAccessRule(new FileSystemAccessRule(Everyone, rights, AccessControlType.Deny)));
      _denied.Add(p);
    }
    public void Allow(string p) {
      Acl(Guarded(p), s => {
        foreach (FileSystemAccessRule r in s.GetAccessRules(true, false, typeof(SecurityIdentifier)))
          if (r.AccessControlType == AccessControlType.Deny) s.RemoveAccessRuleSpecific(r);
      });
    }
    static void Acl(string g, Action<FileSystemSecurity> change) {
      if (Directory.Exists(g)) { var d = new DirectoryInfo(g); var s = d.GetAccessControl(AccessControlSections.Access); change(s); d.SetAccessControl(s); }
      else { var f = new FileInfo(g); var s = f.GetAccessControl(AccessControlSections.Access); change(s); f.SetAccessControl(s); }
    }

    static string Sh(string exe, string args) {
      var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
      using (var p = Process.Start(psi)) {
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return o;
      }
    }
    string DiskPart(params string[] lines) {
      string script = Path.Combine(Home, "dp-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
      File.WriteAllLines(Guarded(script), lines);
      return Sh("diskpart.exe", "/s \"" + script + "\"");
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
    public static void Cancel(string job) { object _; InProcess.Run("files.cancel", new Dictionary<string, object> { { "job", job } }, out _); }

    public End Op(string op, string[] items, string dest = null, string conflict = null, string name = null, bool confirmed = false, Action<string, IDictionary> onProgress = null) {
      var a = new Dictionary<string, object> { { "op", op }, { "confirmed", confirmed } };
      if (items != null) a["items"] = items.Cast<object>().ToArray();
      if (dest != null) a["dest"] = dest;
      if (name != null) a["name"] = name;
      if (conflict != null) a["conflict"] = conflict;
      return Run("files.op", a, onProgress);
    }
    public End Bin(string op, params string[] keys) { return Run("files.recycle." + op, new Dictionary<string, object> { { "keys", keys.Cast<object>().ToArray() } }); }

    /// The folder and everything in it. Links are removed, never followed.
    static void Sweep(string dir) {
      foreach (string e in Directory.GetFileSystemEntries(dir)) {
        var at = File.GetAttributes(e);
        bool d = (at & FileAttributes.Directory) != 0;
        if (d && (at & FileAttributes.ReparsePoint) == 0) { Sweep(e); continue; }
        if (d) Directory.Delete(e, false);
        else { if ((at & FileAttributes.ReadOnly) != 0) File.SetAttributes(e, FileAttributes.Normal); File.Delete(e); }
      }
      Directory.Delete(dir, false);
    }

    public void Dispose() {
      try {
        foreach (string p in _denied) if (There(p)) Allow(p);
        if (_bin.Count > 0) try { Bin("purge", _bin.Distinct().ToArray()); } catch (AssertFailedException) { }
        foreach (string v in _vhds) DiskPart("select vdisk file=\"" + v + "\"", "detach vdisk");
        _mounts.Clear();
        for (int i = 0; ; i++) {
          try { Sweep(Guarded(Home)); break; }
          catch (Exception) when (i < 5) { Thread.Sleep(300); }
          catch (Exception ex) { Shape.Note("files-engine.txt", "a box was not cleaned up: " + ex.GetType().Name); break; }
        }
      } finally { Environment.SetEnvironmentVariable(EnvVar, _envWas); }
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
