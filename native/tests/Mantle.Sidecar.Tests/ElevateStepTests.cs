// ElevateStepTests.cs - the administrator step (Elevate.RunElevated): which request it runs and every one it refuses. In test mode
// the only actions there are are echoes and the request folder is a scratch one; the step is called in this process, so no
// administrator prompt can appear. Test mode does not exist in an elevated process (a cloud runner), so these skip themselves there.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class ElevateStepTests {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    const int Ran = 0, Refused = 1, BadPath = 2;
    string _home, _dir;

    [TestInitialize]
    public void Open() {
      object _; InProcess.Run("ping", null, out _);
      if (Elevate.IsElevatedProcess()) Assert.Inconclusive("SKIPPED: this process is elevated, where test mode is off by design and a real folder would be used");
      _home = Path.Combine(Path.GetTempPath(), "mantle-elevate-tests", Guid.NewGuid().ToString("N").Substring(0, 12));
      Directory.CreateDirectory(_home);
      _dir = Path.Combine(_home, "requests");
      Directory.CreateDirectory(_dir); OnlyMine(_dir);
      Environment.SetEnvironmentVariable("MANTLE_ELEVATE_TEST", "1");
      Environment.SetEnvironmentVariable("MANTLE_ELEVATE_DIR", _dir);
      Forget();
      Assert.IsTrue(Elevate.TestMode);
      Assert.AreEqual(_dir, Elevate.ElevateDir(), "never the real request folder");
    }

    [TestCleanup]
    public void Close() {
      Environment.SetEnvironmentVariable("MANTLE_ELEVATE_TEST", null);
      Environment.SetEnvironmentVariable("MANTLE_ELEVATE_DIR", null);
      Forget();   // no other test may see the echo actions
      if (_home != null) try { Directory.Delete(_home, true); } catch (Exception) { }
    }

    static void Forget() { typeof(Elevate).GetField("_actions", Hidden).SetValue(null, null); }

    static void OnlyMine(string dir) {
      var sec = new DirectorySecurity();
      sec.SetAccessRuleProtection(true, false);
      sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl,
        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
      new DirectoryInfo(dir).SetAccessControl(sec);
    }
    static readonly SecurityIdentifier Users = new SecurityIdentifier("S-1-5-32-545");

    // ---- one request

    static string Nonce() { return Guid.NewGuid().ToString("N"); }
    static long Now() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }
    string At(string nonce) { return Path.Combine(_dir, nonce + ".req.json"); }
    static string Sha(string file) { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant(); }

    string Write(string nonce, string action = "test.echo", object args = null, long? created = null, string says = null) {
      string f = At(nonce);
      File.WriteAllText(f, Mantle.Json.Write(Mantle.Json.Obj("v", 1, "action", action, "args", args ?? Mantle.Json.Obj("text", "hello"),
        "nonce", says ?? nonce, "createdAt", created ?? Now(), "by", 1)));
      return f;
    }
    static int Step(string path, string sha) { return Elevate.RunElevated(new[] { "--elevated", path, "--sha256", sha }); }
    int Step(string nonce) { return Step(At(nonce), Sha(At(nonce))); }
    Dictionary<string, object> Answer(string nonce) {
      string f = Path.Combine(_dir, nonce + ".res.json");
      return File.Exists(f) ? (Dictionary<string, object>)Mantle.Json.Parse(File.ReadAllText(f)) : null;
    }
    void Refuses(string nonce, string sha, string why) {
      Assert.AreEqual(Refused, Step(At(nonce), sha), why);
      var a = Answer(nonce);
      Assert.AreEqual(false, a["ok"]); Assert.AreEqual(nonce, a["nonce"]);
      StringAssert.Contains((string)a["reason"], why);
      Assert.IsFalse(a.ContainsKey("result"), "nothing may have run: " + why);
      Assert.IsFalse(File.Exists(At(nonce)), "a refused request is used up too: " + why);
    }
    void Refuses(string nonce, string why) { Refuses(nonce, Sha(At(nonce)), why); }

    // ---- SC-143

    [TestMethod]
    public void A_good_request_runs_once() {
      string n = Nonce(); Write(n);
      byte[] same = File.ReadAllBytes(At(n));
      Assert.AreEqual(Ran, Step(n));
      var a = Answer(n);
      Assert.AreEqual(true, a["ok"]); Assert.AreEqual(n, a["nonce"]);
      StringAssert.Contains(Mantle.Json.Write(a["result"]), "hello");
      Assert.IsFalse(File.Exists(At(n)), "the request goes once it is read");
      GoneNow(n);
      File.WriteAllBytes(At(n), same);
      Refuses(n, "already used once");
    }
    void GoneNow(string n) {
      Assert.AreEqual(Refused, Step(At(n), new string('0', 64)));
      StringAssert.Contains((string)Answer(n)["reason"], "the request is gone");
    }

    [TestMethod]
    public void A_request_that_is_old_or_from_the_future_is_refused() {
      string n = Nonce(); Write(n, created: Now() - 61000); Refuses(n, "s old (the limit is 60 s)");
      // the time written in it is the asker's word; the file's own time is Windows'
      n = Nonce(); Write(n); File.SetLastWriteTimeUtc(At(n), DateTime.UtcNow.AddSeconds(-70)); Refuses(n, "s old (the limit is 60 s)");
      n = Nonce(); Write(n, created: Now() + 60000); Refuses(n, "dated in the future");
      n = Nonce(); Write(n, created: Now() - 30000); Assert.AreEqual(Ran, Step(n), "half a minute at the prompt is fine");
    }

    [TestMethod]
    public void A_request_that_is_not_the_one_Windows_asked_about_is_refused() {
      string n = Nonce(); Write(n); string asked = Sha(At(n));
      Write(n, args: Mantle.Json.Obj("text", "something else")); Refuses(n, asked, "changed after Windows asked");
      n = Nonce(); Write(n); Refuses(n, "", "not bound to the request");
      n = Nonce(); Write(n, says: Nonce()); Refuses(n, "nonce does not match");
      n = Nonce(); Write(n, args: Mantle.Json.Obj("text", new string('x', 70000))); Refuses(n, "too big");
      n = Nonce(); Write(n, action: "power.off"); Refuses(n, "not an administrator action");
      n = Nonce(); Write(n, args: Mantle.Json.Obj("text", "hello", "more", 1));
      Assert.AreEqual(Refused, Step(n), "the arguments are checked again on this side");
    }

    [TestMethod]
    public void A_file_or_folder_someone_else_can_change_is_refused() {
      string n = Nonce(); Write(n);
      var f = new FileInfo(At(n)); var fs = f.GetAccessControl();
      fs.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Write, AccessControlType.Allow)); f.SetAccessControl(fs);
      Refuses(n, "the request file can be changed by");
      var d = new DirectoryInfo(_dir); var ds = d.GetAccessControl();
      ds.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.CreateFiles, AccessControlType.Allow)); d.SetAccessControl(ds);
      n = Nonce(); Write(n);
      Assert.AreEqual(Refused, Step(n));
      StringAssert.Contains((string)Answer(n)["reason"], "the request folder can be changed by");
      OnlyMine(_dir);
      n = Nonce(); Write(n); Assert.AreEqual(Ran, Step(n), "made private again, it runs");
    }

    [TestMethod]
    public void A_path_outside_the_request_folder_is_not_even_read() {
      string n = Nonce(); Write(n); string sha = Sha(At(n));
      string outside = Path.Combine(_home, n + ".req.json"); File.Copy(At(n), outside);
      string odd = Path.Combine(_dir, "notes.req.json"); File.Copy(At(n), odd);
      foreach (string p in new[] { outside, odd, Path.Combine(_dir, "..", n + ".req.json"), "", At(n) + ".txt", At(n) + ":x" })
        Assert.AreEqual(BadPath, Step(p, sha), "case " + p.Substring(Math.Min(p.Length, _home.Length)));
      Assert.IsTrue(File.Exists(outside) && File.Exists(odd) && File.Exists(At(n)));
      Assert.IsNull(Answer(n), "no answer is written for a path that was never read");
      Assert.IsFalse(File.Exists(Path.Combine(_home, n + ".res.json")));
    }

    [TestMethod]
    public void Links_planted_in_the_folder_change_nothing_behind_them() {
      string canary = Path.Combine(_home, "canary.txt"); File.WriteAllText(canary, "untouched");
      using (var b = new Links()) {
        // the answer's two names, taken first: a good request still runs, and only the names go
        string n = Nonce(); Write(n);
        b.Hard(Path.Combine(_dir, n + ".res.json"), canary); b.Hard(Path.Combine(_dir, n + ".res.json.tmp"), canary);
        Assert.AreEqual(Ran, Step(n)); Assert.AreEqual(true, Answer(n)["ok"]);
        Assert.AreEqual("untouched", File.ReadAllText(canary));
        // the request itself
        n = Nonce(); string twin = Path.Combine(_home, "twin.txt"); Write(n); File.Move(At(n), twin); b.Hard(At(n), twin);
        Refuses(n, "a hard link"); Assert.IsTrue(File.Exists(twin));
        // the list of used requests
        File.Delete(Path.Combine(_dir, "used-nonces.txt")); b.Hard(Path.Combine(_dir, "used-nonces.txt"), canary);
        n = Nonce(); Write(n); Refuses(n, "a hard link");
        Assert.AreEqual("untouched", File.ReadAllText(canary));
        // the folder as a junction: nothing is written on the other side
        string real = Path.Combine(_home, "real"), way = Path.Combine(_home, "way");
        Directory.CreateDirectory(real); OnlyMine(real); b.Junction(way, real);
        Environment.SetEnvironmentVariable("MANTLE_ELEVATE_DIR", way);
        n = Nonce(); File.WriteAllText(Path.Combine(way, n + ".req.json"), "{}");
        Assert.AreEqual(BadPath, Step(Path.Combine(way, n + ".req.json"), new string('0', 64)));
        CollectionAssert.AreEqual(new[] { n + ".req.json" }, Directory.GetFiles(real).Select(Path.GetFileName).ToArray());
      }
    }

    [TestMethod]
    public void The_folder_stays_where_it_is_while_the_step_runs() {
      string n = Nonce(); Write(n, args: Mantle.Json.Obj("text", "slow", "sleepMs", 1500)); string sha = Sha(At(n));
      var step = Task.Run(() => Step(At(n), sha));
      string ledger = Path.Combine(_dir, "used-nonces.txt");
      Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => File.Exists(ledger) || step.IsCompleted, 5000), "the step never got as far as its list");
      Assert.IsFalse(step.IsCompleted, "the echo should still be asleep");
      Assert.ThrowsException<IOException>(() => Directory.Move(_dir, _dir + "-moved"));
      Assert.AreEqual(Ran, step.Result);
      Directory.Move(_dir, _dir + "-moved");   // and it is let go afterwards
    }

    [TestMethod]
    public void The_list_of_used_requests_keeps_ten_minutes() {
      string old = Nonce(), young = Nonce(), n = Nonce(), ledger = Path.Combine(_dir, "used-nonces.txt");
      File.WriteAllText(ledger, old + " " + (Now() - 11 * 60000) + "\n" + young + " " + (Now() - 9 * 60000) + "\nnot a line\n");
      Write(n); Assert.AreEqual(Ran, Step(n));
      CollectionAssert.AreEqual(new[] { young, n }, File.ReadAllLines(ledger).Select(l => l.Split(' ')[0]).ToArray());
      Write(young); Refuses(young, "already used once");
    }

    /// Links made by Windows' own mklink, all inside this test's folder; the junction is unhooked before the folder goes.
    sealed class Links : IDisposable {
      readonly List<string> _junctions = new List<string>();
      static void Make(string kind, string at, string to) {
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink " + kind + " \"" + at + "\" \"" + to + "\"") {
          CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })) {
          Assert.IsTrue(p.WaitForExit(10000)); Assert.AreEqual(0, p.ExitCode, "the link was not made");
        }
      }
      public void Hard(string at, string to) { Make("/H", at, to); }
      public void Junction(string at, string to) { Make("/J", at, to); _junctions.Add(at); }
      public void Dispose() { foreach (string j in _junctions) Directory.Delete(j, false); }
    }
  }
}
