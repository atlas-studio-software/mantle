#nullable disable
#pragma warning disable CA1416   // Windows only, like the product
// FilesBox.cs - the only way these tests touch a disk. A box is one folder made under the temp folder
// (temp\mantle-files-tests\<random>), with a `sandbox` in it that the engine may write in and an `outside`
// it may not. Every path goes through Check first: not in the box, a `..`, or behind a link, and the test stops there.
// Two test projects share this file: Mantle.Sidecar.Tests (with FilesBox.Engine.cs) and, linked, Mantle.Core.Tests (zip, search).
// The engine tests run on the cloud runner only (GITHUB_ACTIONS); on a person's own PC they are Inconclusive.
// Nothing here empties the Recycle Bin: a test takes back or purges its own items by their keys.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Mantle.Sidecar.Tests.Files {
  internal sealed partial class FilesBox : IDisposable {
    const string Family = "mantle-files-tests";
    public readonly string Home, Sandbox;
    readonly List<string> _mounts = new List<string>(), _vhds = new List<string>(), _denied = new List<string>();

    public FilesBox() {
      Home = Path.Combine(Path.GetFullPath(Path.GetTempPath()), Family, Guid.NewGuid().ToString("N").Substring(0, 12));
      Directory.CreateDirectory(Home);
      Sandbox = Path.Combine(Home, "sandbox");
      Directory.CreateDirectory(Sandbox);
      Directory.CreateDirectory(Path.Combine(Home, "outside"));
      Opened();
    }

    // what the engine's half (FilesBox.Engine.cs) adds; nothing where only this file is compiled in (Mantle.Core.Tests)
    partial void Opened(); partial void Closing(); partial void NotCleaned(Exception why); partial void Closed();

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
    /// The bytes as they are; p may end in a stream's name (":Zone.Identifier").
    public string Bytes(string p, byte[] b) { Dir(Path.GetDirectoryName(p)); File.WriteAllBytes(Guarded(p), b); return p; }
    public byte[] BytesOf(string p) { string g = Guarded(p); return File.Exists(g) ? File.ReadAllBytes(g) : null; }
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
      if (!IsLink(at)) throw new InvalidOperationException("the junction was not made");
      return at;
    }

    // ---- a person's own rights: the runner is an administrator whose rights pass every "denied", which is not what is being tested

    /// Until disposed, this process may not pass a "denied" as a backup program may.
    public static IDisposable AsAPlainUser() { return new Plain(); }
    /// Whether this process can open the path for this, now.
    public static bool Opens(string path, System.Security.AccessControl.FileSystemRights rights) {
      using (var h = CreateFileW(path, (uint)rights, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero)) return !h.IsInvalid;
    }

    sealed class Plain : IDisposable {
      static readonly string[] Names = { "SeBackupPrivilege", "SeRestorePrivilege", "SeTakeOwnershipPrivilege", "SeSecurityPrivilege", "SeDebugPrivilege" };
      readonly List<string> _on = new List<string>();
      public Plain() { foreach (string n in Names) if (Set(n, false)) _on.Add(n); }
      public void Dispose() { foreach (string n in _on) Set(n, true); }
      /// True when that changed anything.
      static bool Set(string name, bool on) {
        IntPtr token;
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return false;
        try {
          Priv p = new Priv { Count = 1, Attr = on ? 2u : 0u }, was; int n;
          return LookupPrivilegeValueW(null, name, out p.Luid) && AdjustTokenPrivileges(token, false, ref p, Marshal.SizeOf<Priv>(), out was, out n) && was.Count == 1;
        } finally { CloseHandle(token); }
      }
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Priv { public int Count; public long Luid; public uint Attr; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool none, ref Priv now, int size, out Priv was, out int n);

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
        Closing();
        foreach (string v in _vhds) DiskPart("select vdisk file=\"" + v + "\"", "detach vdisk");
        _mounts.Clear();
        for (int i = 0; ; i++) {
          try { Sweep(Guarded(Home)); break; }
          catch (Exception) when (i < 5) { Thread.Sleep(300); }
          catch (Exception ex) { NotCleaned(ex); break; }
        }
      } finally { Closed(); }
    }
  }
}
