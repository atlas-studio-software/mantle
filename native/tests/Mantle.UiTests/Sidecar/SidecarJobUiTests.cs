using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Sidecar;

/// <summary>
/// Lane native-r7-sidecar: the sidecar can never outlive the app. The app is killed by its own PID
/// (Process.Kill, not its tree), as a crash or Task Manager would end it, and its sidecar must be gone
/// within seconds.
/// <para>What ends it has to be the APP's job, so the test rules out everything else:</para>
/// <list type="bullet">
/// <item>The sidecar is a stand-in (tests/Mantle.SidecarStub, through MANTLE_SIDECAR_EXE, honoured only with
/// --test) that never reads stdin and never watches --parent-pid: the real sidecar's own exits (stdin EOF,
/// parent watch) cannot be what ends it.</item>
/// <item>TestRunJob's job ends its members only when the test host exits, and the host is running while the
/// assertion waits.</item>
/// <item>The app's log says the sidecar is "in Mantle's own job" (IsProcessInJob on the app's job handle).</item>
/// </list>
/// The stand-in's first start exits by itself (code 3), so the one killed here is the RESTARTED sidecar:
/// the restart ladder's new process joins the same job.
/// </summary>
[TestClass]
public class SidecarJobUiTests
{
    static readonly Regex Started = new(@"started the sidecar, pid (\d+)(.*)$", RegexOptions.Multiline);

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "";
        public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch (IOException) { return ""; } } }
        public void Dispose() { Host.Kill(Proc); }
    }

    static string? StubExe()
    {
        var bin = Path.Combine(Host.RepoRoot, "native", "tests", "Mantle.SidecarStub", "bin");
        if (!Directory.Exists(bin)) return null;
        return Directory.GetFiles(bin, "Mantle.SidecarStub.exe", SearchOption.AllDirectories)
            .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault();
    }

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(30));

    [TestMethod]
    public void Killing_the_app_ends_its_restarted_sidecar_through_the_apps_own_job()
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        string stub = StubExe() ?? throw new AssertFailedException("no Mantle.SidecarStub.exe under native/tests/Mantle.SidecarStub/bin (the UI test project references it, so dotnet test builds it)");
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-sidecar-job-" + Guid.NewGuid().ToString("N")[..6]);
        var stubDir = Path.Combine(ud, "stub");
        Directory.CreateDirectory(ud);
        // no redirection, like the other UI tests: the app inherits the test run's output pipe, the setup of the 80-minute hang
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", "--profile-name=uitest-sidecar-job", $"--user-data={ud}", "--theme=light" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_SIDECAR_EXE"] = stub;
        psi.Environment["MANTLE_SIDECAR_STUB_DIR"] = stubDir;

        Process? side = null;
        using var app = new App { Proc = Host.Track(Process.Start(psi)!), Ud = ud };
        try {
            Host.LogContains(() => app.Log, "test run using the sidecar at " + stub, "the stand-in sidecar was not taken", 20000);
            // the first start, its "crash", and the restart
            Assert.IsTrue(Host.Until(() => Started.Matches(app.Log).Count >= 2, 30000),
                "the app did not start the sidecar twice (start, then the restart after its exit with code 3):\n" + Tail(app.Log));
            Host.LogContains(() => app.Log, "sidecar exited with code 3; restarting", "the first stand-in's exit was not seen as a crash");
            var starts = Started.Matches(app.Log);
            foreach (Match m in starts)
                StringAssert.Contains(m.Groups[2].Value, "in Mantle's own job", "a sidecar start is not in the app's job: " + m.Value);
            int pid = int.Parse(starts[1].Groups[1].Value);
            // the app logs the start as it creates the process; the stand-in writes its note once its runtime is up
            Assert.IsTrue(Host.Until(() => File.Exists(Path.Combine(stubDir, $"start-2-{pid}.txt")), 10000), $"pid {pid} from the log is not the stand-in's second start: " + string.Join(", ", Directory.GetFiles(stubDir).Select(f => Path.GetFileName(f))));

            side = Process.GetProcessById(pid);
            Assert.IsTrue(side.StartTime >= app.Proc.StartTime, $"pid {pid} started before the app: not its sidecar");
            Thread.Sleep(1000);
            Assert.IsFalse(side.HasExited, "the restarted stand-in ended by itself, so its end below would prove nothing");

            // the crash: the app's own PID, not its tree
            app.Proc.Kill(entireProcessTree: false);
            Assert.IsTrue(app.Proc.WaitForExit(10000), "the app did not end within 10 s of Process.Kill");
            var sw = Stopwatch.StartNew();
            bool gone = side.WaitForExit(5000);
            Assert.IsTrue(gone, $"the sidecar (pid {pid}) outlived the killed app by 5 s: the app's job did not end it (the test host and its own job are still running, so nothing else would have)");
            Console.WriteLine($"sidecar job: pid {pid} ended {sw.ElapsedMilliseconds} ms after the app was gone");
        } finally {
            try { if (side is { HasExited: false }) { side.Kill(entireProcessTree: false); side.WaitForExit(5000); } } catch (Exception) { }
            side?.Dispose();
        }
    }

    // ---- the real helper program, always --passive (it can read, never change the shell), spoken to over its own pipes

    sealed class Helper : IDisposable
    {
        public readonly Process P;
        readonly StringBuilder _said = new();
        readonly Task _reader;
        public Helper(params string[] args)
        {
            var psi = new ProcessStartInfo(BuiltSidecar.Path)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.Latin1,   // Latin1: a byte order mark would show
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            P = Process.Start(psi)!;
            _reader = Task.Run(() => { var b = new char[4096]; int n; while ((n = P.StandardOutput.Read(b, 0, b.Length)) > 0) lock (_said) _said.Append(b, 0, n); });
        }
        public string Said { get { lock (_said) return _said.ToString(); } }
        /// <summary>every whole line so far, each parsed: a line that is not one JSON object fails the test here</summary>
        public List<JsonElement> Lines()
        {
            string s = Said;
            return s[..(s.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        }
        public void Send(string line) { P.StandardInput.Write(line + "\n"); P.StandardInput.Flush(); }
        public JsonElement? Answer(int id)
        {
            foreach (var l in Lines()) if (l.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == id) return l;
            return null;
        }
        public JsonElement Ask(int id, string cmdAndArgs)
        {
            Send("{\"id\":" + id + "," + cmdAndArgs + "}");
            Assert.IsTrue(Host.Until(() => Answer(id) != null, 15000, 20), $"no answer to {cmdAndArgs} within 15 s");
            return Answer(id)!.Value;
        }
        public int Nameless() => Lines().Count(l => l.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Null);
        public bool Ready() => Host.Until(() => Said.Contains("\"ready\""), 20000, 20);
        /// <summary>the exit code, with everything it said read to the end</summary>
        public int End(int ms = 10000)
        {
            Assert.IsTrue(P.WaitForExit(ms), $"the helper was still running {ms} ms later; it said:\n" + Tail(Said));
            _reader.Wait(5000);
            return P.ExitCode;
        }
        public void Dispose() { try { if (!P.HasExited) { P.Kill(); P.WaitForExit(5000); } } catch (Exception) { } P.Dispose(); }
    }

    [TestMethod]
    public void The_helper_answers_every_line_even_a_broken_one_and_a_parked_lane_holds_nothing_up()
    {
        Host.Guard();
        using var h = new Helper("--passive");
        Assert.IsTrue(h.Ready(), "the helper never said it was ready");
        Assert.AreEqual('{', h.Said[0], "something stands before the first message (a byte order mark?)");
        var first = h.Lines()[0];
        // sidecar/README.md: "first line, always" (SC-013). What was said too early is named, or a red run doesn't tell who did it
        Assert.AreEqual("ready", first.GetProperty("ev").GetString(), "something was said before the ready line: " + first.GetRawText());
        Assert.AreEqual(h.P.Id, first.GetProperty("pid").GetInt32());
        Assert.IsTrue(first.GetProperty("passive").GetBoolean());
        Assert.IsFalse(string.IsNullOrEmpty(first.GetProperty("version").GetString()));

        int id = 1;
        foreach (var bad in new[] { "{\"id\":", "[1]", "{\"a\":1} {\"b\":2}", "{\"a\":1}", new string('[', 200000), new string('x', 17 * 1024 * 1024) })
        {
            int before = h.Nameless();
            h.Send(bad);
            Assert.IsTrue(Host.Until(() => h.Nameless() > before, 20000, 20), $"a broken line ({bad[..Math.Min(12, bad.Length)]}..., {bad.Length} characters) got no answer");
            Assert.IsTrue(h.Ask(++id, "\"cmd\":\"ping\"").GetProperty("ok").GetBoolean(), "the helper stopped answering after a broken line");
        }
        StringAssert.Contains(h.Said, "over the 16 MB line cap");
        Assert.AreEqual("unknown command: no-such-thing", h.Ask(++id, "\"cmd\":\"no-such-thing\"").GetProperty("error").GetString());

        // one lane asleep for 20 s: a question on another is answered long before that
        int parked = ++id;
        h.Send("{\"id\":" + parked + ",\"cmd\":\"sleep\",\"lane\":\"slow\",\"ms\":20000}");
        var ping = h.Ask(++id, "\"cmd\":\"ping\"").GetProperty("result");
        Assert.IsNull(h.Answer(parked), "the parked lane was not parked, so this proves nothing");
        foreach (var k in new[] { "version", "dpiMode", "commands", "load", "caches", "watches", "features" }) Assert.IsTrue(ping.TryGetProperty(k, out _), "ping has no " + k);
        Assert.IsTrue(ping.GetProperty("dpiAware").GetBoolean(), "the helper is not DPI aware: every size it reads would be wrong on a scaled screen");
        Assert.AreNotEqual("0", ping.GetProperty("selfHwnd").ToString());
        Assert.AreEqual("refused: sidecar is passive (test mode)", h.Ask(++id, "\"cmd\":\"taskbar\",\"mode\":\"autohide\"").GetProperty("error").GetString());
        h.P.StandardInput.Close();   // with a lane still asleep, the end is not held up either
        Assert.AreEqual(0, h.End());
    }

    [TestMethod]
    public void However_its_owner_goes_the_helper_puts_things_back_and_ends()
    {
        Host.Guard();
        var dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-helper-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var how in new[] { "quit", "closed", "owner killed" })
            {
                string note = Path.Combine(dir, how.Replace(' ', '-') + ".json");
                using var owner = how == "owner killed" ? new Helper("--passive") : null;
                if (owner != null) Assert.IsTrue(owner.Ready(), "the stand-in owner did not start");
                using var h = new Helper(owner == null ? ["--passive", "--state-file=" + note] : ["--passive", "--state-file=" + note, "--parent-pid=" + owner.P.Id]);
                Assert.IsTrue(h.Ready(), how + ": the helper never said it was ready");
                Assert.IsTrue(Host.Until(() => File.Exists(note), 10000, 20), how + ": no recovery note was written at start");
                h.Ask(1, "\"cmd\":\"ping\"");
                Assert.IsFalse(Restored(note), how + ": the note says restored while the helper runs");
                if (how == "quit") h.Send("{\"id\":2,\"cmd\":\"quit\"}");
                else if (how == "closed") h.P.StandardInput.Close();
                else owner!.P.Kill();
                Assert.AreEqual(0, h.End(5000), how + ": exit code");
                var said = h.Lines();
                if (how == "quit") Assert.IsTrue(h.Answer(2)!.Value.GetProperty("ok").GetBoolean(), "quit was not answered before the end");
                Assert.IsTrue(said.Any(l => l.TryGetProperty("message", out var m) && m.GetString()!.StartsWith("sidecar shutting down: ")), how + ": it never said why it ended");
                var last = said.Last(l => l.TryGetProperty("ev", out var e) && e.GetString() == "restore");
                Assert.IsTrue(last.GetProperty("done").GetBoolean(), how + ": " + last.GetRawText());
                string detail = last.GetProperty("detail").GetString()!;
                int at = -1;
                foreach (var step in new[] { "cursor clip: ", "morphs: stopped", "tray watch: unhooked", "keyboard hook: uninstalled", "state file: restored:true written", "loop thread: hooks off, parked" })
                {
                    int here = detail.IndexOf(step, StringComparison.Ordinal);
                    Assert.IsTrue(here > at, $"{how}: \"{step}\" is missing or out of order: {detail}");
                    at = here;
                }
                Assert.IsTrue(Restored(note), how + ": the recovery note does not say restored");
            }
            using var orphan = new Helper("--passive", "--parent-pid=2147483600");
            Assert.AreEqual(0, orphan.End(20000));
            StringAssert.Contains(orphan.Said, "parent pid 2147483600 is not running; exiting rather than outliving it");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        static bool Restored(string note) => JsonDocument.Parse(File.ReadAllText(note)).RootElement.GetProperty("restored").GetBoolean();
    }

    [TestMethod]
    public void The_taskbar_guard_waits_for_its_helper_and_leaves_a_line_about_what_it_found()
    {
        Host.Guard();
        var note = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-guard-" + Guid.NewGuid().ToString("N")[..6] + ".log");
        try
        {
            using (var none = new Helper("--taskbar-guard=0", "--guard-dry-run", "--guard-note=" + note)) Assert.AreEqual(2, none.End());
            StringAssert.Contains(File.ReadAllText(note), "no --taskbar-guard=<pid> to watch");
            using (var gone = new Helper("--taskbar-guard=2147483600", "--guard-dry-run", "--guard-note=" + note)) Assert.AreEqual(2, gone.End());
            StringAssert.Contains(File.ReadAllText(note), "was not running, so there was nothing to guard");

            using var h = new Helper("--passive");
            Assert.IsTrue(h.Ready(), "the helper never said it was ready");
            using var guard = new Helper("--taskbar-guard=" + h.P.Id, "--guard-dry-run", "--guard-note=" + note);
            Assert.IsFalse(guard.P.WaitForExit(1500), "the guard left while its helper was still running");
            h.P.Kill();   // no goodbye: nothing of the helper's own can put anything back
            Assert.AreEqual(0, guard.End());
            StringAssert.Contains(File.ReadAllText(note), $"taskbar guard (dry run): sidecar {h.P.Id} exited (code ");
        }
        finally { try { File.Delete(note); } catch (IOException) { } }
    }
}
