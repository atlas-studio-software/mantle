// FilesGuardTests.cs - which paths a test run of the Files engine may write to: the guard asked directly, so nothing is copied,
// moved or deleted and it runs anywhere. The folders, junctions and hard links are the box's own, under the temp folder.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Files {
  [TestClass, DoNotParallelize]
  public class FilesGuardTests {
    [TestInitialize] public void Passive() { object _; InProcess.Run("ping", null, out _); }

    static string Asked(string path) { string full; return FilesGuard.Check(path, out full); }
    static void Refused(string path, string why = "") {
      string said = Asked(path);
      Assert.AreEqual(FilesGuard.Refusal + (why.Length == 0 ? "" : " (" + why + ")"), said);
    }

    /// FILES-266
    [TestMethod]
    public void A_test_run_may_write_in_its_sandbox_and_nowhere_else() {
      using (var b = new FilesBox()) {
        b.File_(b.P("in\\a.txt"), "a"); b.File_(b.Outside("o.txt"), "o");
        foreach (string ok in new[] { "in", "in\\a.txt", "in\\new.txt", "not\\yet\\there.txt" }) Assert.IsNull(Asked(b.P(ok)), ok);
        Refused(b.Outside("o.txt")); Refused(b.Outside("new.txt")); Refused(b.Home);
        Refused(b.P("..\\outside\\o.txt")); Refused(b.P("in\\..\\..\\outside\\o.txt")); Refused(b.P("in/../../outside/o.txt"));
        Refused(b.Sandbox + "2\\a.txt");   // a name that only starts like the sandbox's
        // one bad path among good ones refuses the whole job
        List<string> full;
        Assert.AreEqual(FilesGuard.Refusal, FilesGuard.Check(new List<string> { b.P("in\\a.txt"), b.Outside("o.txt") }, out full));
        // with no sandbox named, nothing at all may be written
        string was = Environment.GetEnvironmentVariable(FilesGuard.EnvVar);
        try {
          Environment.SetEnvironmentVariable(FilesGuard.EnvVar, null);
          StringAssert.StartsWith(Asked(b.P("in\\a.txt")) ?? "(allowed)", FilesGuard.Refusal);
        } finally { Environment.SetEnvironmentVariable(FilesGuard.EnvVar, was); }
        Assert.AreEqual("o", b.Text(b.Outside("o.txt")));
      }
    }

    /// FILES-266, FILES-267
    [TestMethod]
    public void A_link_out_of_the_sandbox_and_a_file_with_a_twin_are_refused() {
      using (var b = new FilesBox()) {
        b.Dir(b.Outside("far")); b.Dir(b.P("near"));
        b.Junction(b.P("out"), b.Outside("far")); b.Junction(b.P("in"), b.P("near"));
        const string Link = "a link inside the sandbox points out of it", Twin = "a file with several hard links could change its twin outside";
        Refused(b.P("out"), Link); Refused(b.P("out\\new.txt"), Link); Refused(b.P("out\\a\\b\\c.txt"), Link);
        Assert.IsNull(Asked(b.P("in\\new.txt")), "a junction to a folder of the sandbox is fine");
        b.File_(b.Outside("twin.txt"), "t"); b.HardLink(b.P("twin.txt"), b.Outside("twin.txt")); b.File_(b.P("alone.txt"), "a");
        Refused(b.P("twin.txt"), Twin);
        Assert.IsNull(Asked(b.P("alone.txt")));
      }
    }

    /// FILES-267
    [TestMethod]
    public void A_merge_is_refused_for_a_link_or_a_twin_anywhere_in_the_folder_it_would_write_into() {
      using (var b = new FilesBox()) {
        b.File_(b.P("plain\\one\\two\\a.txt"), "a"); b.File_(b.P("plain\\b.txt"), "b"); b.Dir(b.P("empty"));
        Assert.IsNull(FilesGuard.CheckSubtree(b.P("plain"))); Assert.IsNull(FilesGuard.CheckSubtree(b.P("empty")));
        b.Dir(b.Outside("far")); b.Dir(b.P("linked\\one\\two"));
        b.Junction(b.P("linked\\one\\two\\out"), b.Outside("far"));
        Assert.AreEqual(FilesGuard.Refusal + " (a link inside the folder the merge would write into points elsewhere)", FilesGuard.CheckSubtree(b.P("linked")));
        b.File_(b.Outside("twin.txt"), "t"); b.Dir(b.P("twinned\\one\\two"));
        b.HardLink(b.P("twinned\\one\\two\\t.txt"), b.Outside("twin.txt"));
        Assert.AreEqual(FilesGuard.Refusal + " (a file with several hard links could change its twin outside)", FilesGuard.CheckSubtree(b.P("twinned")));
      }
    }

    /// FILES-269
    [TestMethod]
    public void Odd_paths_are_refused_in_words_that_never_name_them_and_a_long_one_is_taken() {
      using (var b = new FilesBox()) {
        const string Device = "files: a device path (\\\\?\\ or \\\\.\\) is not accepted; use a normal C:\\ or \\\\server\\share path",
          Stream = "files: a path names a hidden file stream (a second ':'), which is not accepted",
          NotFull = "files: a path is not an absolute local or network path",
          Reserved = "files: a path names a device reserved by Windows (like CON or NUL), not a file";
        foreach (var (path, words) in new[] {
          ("\\\\?\\" + b.P("canary"), Device), ("\\\\.\\canary", Device), (b.P("canary.txt:hidden"), Stream), (b.P("canary.txt::$DATA"), Stream),
          ("canary.txt", NotFull), ("\\canary.txt", NotFull), ("C:canary.txt", NotFull), ("//canary/share/a.txt", NotFull), ("", "files: a path is missing"),
        }) {
          Assert.AreEqual(words, Asked(path));
          Assert.IsFalse(words.Contains("canary"));
        }
        // whether NUL inside a folder is the device is Windows' own answer (11 takes only the bare name): the guard must follow it, never guess
        string nul; string said = FilesGuard.Check("C:\\NUL", out nul);
        Assert.AreEqual(Path.GetFullPath("C:\\NUL").StartsWith("\\\\.\\", StringComparison.Ordinal) ? Reserved : FilesGuard.Refusal, said);
        // . and .., forward slashes and the trailing dots Windows drops are worked out before anything is compared
        string full;
        Assert.IsNull(FilesGuard.Check(b.Sandbox.Replace('\\', '/') + "/x/./y/../a.txt. ", out full));
        Assert.AreEqual(b.P("x\\a.txt"), full);
        string deep = b.P(string.Join("\\", Enumerable.Repeat(new string('d', 60), 6)) + "\\a.txt");
        Assert.IsTrue(deep.Length > 260);
        Assert.IsNull(FilesGuard.Check(deep, out full)); Assert.AreEqual(deep, full);
      }
    }
  }
}
