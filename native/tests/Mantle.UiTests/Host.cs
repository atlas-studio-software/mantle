using System.Diagnostics;
using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>
/// Where the app is, whether the tests may run here, and every process they start (so each one is
/// killed by PID, never by name).
/// </summary>
internal static class Host
{
    static string? Env(string k) => Environment.GetEnvironmentVariable(k);

    /// <summary>A CI runner, or a machine whose owner said so. The tests show real windows and move the
    /// real mouse, which must never happen on the user's own screen.</summary>
    public static bool Allowed =>
        !string.IsNullOrEmpty(Env("CI")) || !string.IsNullOrEmpty(Env("GITHUB_ACTIONS")) || Env("MANTLE_UITEST_LOCAL") == "1";

    public static void Guard()
    {
        if (!Allowed)
            Assert.Inconclusive("refused: UI tests run only on a CI runner (CI / GITHUB_ACTIONS set) or with MANTLE_UITEST_LOCAL=1 on a machine nobody is using; they show the app and move the mouse");
    }

    public static readonly string RepoRoot = FindRoot();
    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "native", "src"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }

    public static string ExePath =>
        Env("MANTLE_NATIVE_EXE") is { Length: > 0 } e ? e : Path.Combine(RepoRoot, "native", "out", "bin", "MantleNative", "MantleNative.exe");

    public static string OutDir
    {
        get
        {
            var d = Env("MANTLE_UITEST_OUT") is { Length: > 0 } e ? e : Path.Combine(RepoRoot, "native", "out", "ui");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static readonly UIA3Automation Uia = new();

    static readonly List<Process> Alive = new();
    // lane quit-capture (EM t_21d774): every process ever started and the ones a test killed, so CopyAppLogs can write each
    // app run's exit code next to the app logs (exit-codes.csv) and the QUIT-EXIT scan can name it per pid
    static readonly List<(Process P, string Exe)> Ever = new();
    static readonly HashSet<int> KilledByTest = new();
    public static Process Track(Process p)
    {
        string exe = "";
        try { exe = Path.GetFileName(p.StartInfo.FileName); } catch { /* no start info */ }
        lock (Alive) { Alive.Add(p); Ever.Add((p, exe)); }
        return p;
    }

    public static void Kill(Process? p)
    {
        if (p == null) return;
        try { if (!p.HasExited) { lock (Alive) KilledByTest.Add(p.Id); p.Kill(); p.WaitForExit(5000); } } catch { /* already gone */ }
    }

    /// <summary>What is in front right now, for a failure's own words: the kind of window, its program, and whether the tests
    /// started it. Never a title: it may be another program's.</summary>
    /// <param name="mine">the app under test, so another Mantle in front of it is told apart</param>
    public static string InFront(Process? mine = null)
    {
        var h = Win32.GetForegroundWindow();
        if (h == IntPtr.Zero) return "no window is in front";
        int pid = Win32.PidOf(h);
        string exe;
        try { using var p = Process.GetProcessById(pid); exe = p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { exe = "(gone)"; }
        bool ours = false;
        lock (Alive)
            foreach (var (p, _) in Ever)
                try { ours |= p.Id == pid && !p.HasExited; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* let go of already */ }
        int me = -1;
        try { me = mine?.Id ?? -1; } catch (InvalidOperationException) { }
        return $"in front: a window of class {Win32.ClassOf(h)} of {exe}, "
            + (pid == me ? "another window of the app under test" : ours ? "another program these tests started and that is still running" : "not started by these tests");
    }

    /// <summary>How many processes the tests have started so far: what <see cref="EndSince"/> goes by. Not Alive, which KillAll
    /// empties in the middle of a test.</summary>
    public static int Mark() { lock (Alive) return Ever.Count; }

    /// <summary>Ends every process started since <paramref name="mark"/> that still runs, by PID. How many there were.</summary>
    public static int EndSince(int mark)
    {
        List<Process> since;
        lock (Alive) since = Ever.Skip(mark).Select(e => e.P).ToList();
        int n = 0;
        foreach (var p in since)
        {
            try { if (p.HasExited) continue; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { continue; }
            Kill(p);
            n++;
        }
        return n;
    }

    public static void KillAll()
    {
        lock (Alive) { foreach (var p in Alive) Kill(p); Alive.Clear(); }
    }

    /// <summary>
    /// Every UI test profile's app log (%TEMP%\mantle-native-uitest-*\**\*.log, and the frame tests' native-log.txt) copied to
    /// native/out/logs/ui-app/, which the CI artifacts already take (native/out/logs/**). A log in a subfolder keeps the
    /// subfolder in its name (dir--sub--file.log); a link out of the test's own folder is not followed. After KillAll, so no file is
    /// still being written. A diagnosis aid (r3-all run 46513358930): a failure's whole log comes back, not its last 1500 chars.
    /// </summary>
    public static void CopyAppLogs()
    {
        try
        {
            var to = Path.Combine(RepoRoot, "native", "out", "logs", "ui-app");
            Directory.CreateDirectory(to);
            string tmp = Path.GetTempPath();
            int n = 0;
            var deep = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };   // IgnoreInaccessible is on by default
            foreach (var dir in Directory.GetDirectories(tmp, "mantle-native-uitest-*").Concat(Directory.GetDirectories(tmp, "mantle-frame-*")))
                foreach (var f in Directory.GetFiles(dir, "*.log", deep).Concat(Directory.GetFiles(dir, "native-log.txt", deep))
                    .Where(f => !char.IsAsciiDigit(Path.GetFileName(f)[0])))   // a web view's database files (000003.log) are no logs
                {
                    try { File.Copy(f, Path.Combine(to, Path.GetFileName(dir) + "--" + Path.GetRelativePath(dir, f).Replace(Path.DirectorySeparatorChar.ToString(), "--")), true); n++; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"app log not copied: {f}: {e.Message}"); }
                }
            Console.WriteLine($"app logs: {n} copied to {to}");
            WriteExitCodes(Path.Combine(to, "exit-codes.csv"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"app logs not copied: {e.Message}"); }
    }

    /// <summary>
    /// Lane quit-capture: one line per process the tests started, "pid,exe,exit" where exit is the code in hex (0xC000027B is
    /// a stowed WinRT exception), "killed-by-test" or "running". The QUIT-EXIT scan (native/tools/quit-exit-check.ps1) reads
    /// it by the pid in each app log's "===== mantle-native start ... pid N" header.
    /// </summary>
    static void WriteExitCodes(string file)
    {
        try
        {
            var sb = new System.Text.StringBuilder("pid,exe,exit\n");
            lock (Alive)
                foreach (var (p, exe) in Ever)
                {
                    string exit;
                    int id = -1;
                    try { id = p.Id; } catch { /* never started */ }
                    try { exit = KilledByTest.Contains(id) ? "killed-by-test" : p.HasExited ? "0x" + p.ExitCode.ToString("X8") : "running"; }
                    catch { exit = "unknown"; }
                    sb.Append(id).Append(',').Append(exe).Append(',').Append(exit).Append('\n');
                }
            File.WriteAllText(file, sb.ToString());
            Console.WriteLine($"exit codes: {Ever.Count} process(es) in {file}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"exit codes not written: {e.Message}"); }
    }

    /// <summary>Polls until the function returns a non-null value or the time runs out (then null).</summary>
    public static T? Until<T>(Func<T?> f, int ms, int stepMs = 100) where T : class
    {
        var sw = Stopwatch.StartNew();
        for (; ; )
        {
            T? v = null;
            try { v = f(); } catch { /* not yet */ }
            if (v != null || sw.ElapsedMilliseconds > ms) return v;
            Thread.Sleep(stepMs);
        }
    }

    public static bool Until(Func<bool> f, int ms, int stepMs = 100) => Until(() => f() ? "y" : null, ms, stepMs) != null;

    /// <summary>
    /// The app writes its log behind the work it describes, so a window can already be shown or hidden
    /// before the line saying so reaches the file (staging run 42782943069: the hover flyout was up and the
    /// OSD was gone, but one immediate read of the log missed both lines). Read the log again until the
    /// line is there, for up to <paramref name="ms"/>.
    /// </summary>
    public static void LogContains(Func<string> log, string needle, string? why = null, int ms = 3000)
    {
        string last = "";
        if (Until(() => (last = log() ?? "").Contains(needle, StringComparison.Ordinal), ms, 50)) return;
        string tail = last.Length > 1500 ? last[^1500..] : last;
        throw new AssertFailedException($"{why ?? "the log is missing a line"}: in {ms} ms the log never said \"{needle}\"; its end:\n{tail}");
    }

    // the app's own words (StartParts.Done, FeatureHost.StartedLine / NotStartedLine): this project does not reference Mantle.Core
    const string StartJobDone = "mantle: the start job finished", SurfacesMade = "mantle: the surfaces are made, so a press opens at once",
        SurfacesNotMade = "mantle: the start did not make the surfaces";

    /// <summary>
    /// Waits until the app under test has finished starting, so that the first press or read meets a whole Mantle (lane
    /// n-uifix1). The start goes in parts: the bar is on the screen BEFORE the start job is over and before the windows of
    /// Task View, the snap picker, the launcher... are made (run 20261229-203206: Win+Tab 0.1 s too early, 14 Task View
    /// tests). Every way the UI tests start the app ends here, except the tests that are about the start itself.
    /// </summary>
    /// <param name="log">the app's log of THIS run (a profile's log file outlives a run, see BarApp.LogSince)</param>
    public static void Started(Func<string> log, int ms = 30000)
    {
        string last = "";
        bool over = Until(() => {
            last = log() ?? "";
            return last.Contains(SurfacesNotMade, StringComparison.Ordinal)
                || last.Contains(StartJobDone, StringComparison.Ordinal) && last.Contains(SurfacesMade, StringComparison.Ordinal);
        }, ms, 50);
        if (over && !last.Contains(SurfacesNotMade, StringComparison.Ordinal)) return;
        string tail = last.Length > 2500 ? last[^2500..] : last;
        throw new AssertFailedException(over
            ? $"Mantle's start failed; the log's end:\n{tail}"
            : $"Mantle had not finished starting in {ms} ms (start job over: {last.Contains(StartJobDone, StringComparison.Ordinal)}, surfaces made: {last.Contains(SurfacesMade, StringComparison.Ordinal)}); the log's end:\n{tail}");
    }

    /// <summary>A plain window owned by a process the test controls: a stand-in for "a running app".
    /// <para>Contract (lane strip-rows-flake, FixtureContractTests): the fixture writes "HWND &lt;n&gt;" to its standard output
    /// once its window is shown, and Host.Fixture takes the window from that line. A fixture that exits first fails
    /// Host.Fixture at once with its exit code and its error output, never a bare timeout (GH 47295553894 said only "did
    /// not appear in 20 s"). The 20 s wait stays as the backstop, and its message carries whatever the fixture wrote.</para></summary>
    public sealed class Fixture : IDisposable
    {
        /// <summary>The native fixture (tests/Mantle.UiFixture, built by this project's build) under its two exe names:
        /// the bar groups windows by app, so they are two apps.</summary>
        public const string Native = "Mantle.UiFixture.exe", NativeB = "Mantle.UiFixtureB.exe";
        public Process Proc { get; }
        public IntPtr Hwnd { get; }
        public string Title { get; }
        /// <summary>The keys the native fixture said it got, in order (virtual key codes).</summary>
        public int[] Keys { get { lock (_keys) return _keys.ToArray(); } }
        readonly List<int> _keys = new();
        /// <summary>How many times the native fixture lost the front, by its own count: a reading of the window in front
        /// misses a loss that is over in a few milliseconds.</summary>
        public int LostFront => Volatile.Read(ref _lost);
        int _lost;
        /// <param name="exe"><see cref="Native"/> / <see cref="NativeB"/>, or powershell.exe / pwsh.exe (a WinForms window
        /// from a PowerShell script, for tests that need the powershell.exe app, like the strip's "Alpha Shell" pin). The bar
        /// groups windows by app, so two fixtures that must get two buttons need two different exes.</param>
        /// <param name="failWith">the fixture contract's error path (FixtureContractTests): the fixture writes this text
        /// to its error output and exits 3 before it makes a window. Plain words only (no quotes).</param>
        public Fixture(string title, int x, int y, string exe = "powershell.exe", string? failWith = null)
        {
            Title = title;
            var psi = exe is Native or NativeB ? NativeStart(exe, title, x, y, failWith) : ScriptStart(exe, title, x, y, failWith);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            long shown = 0;
            var err = new System.Text.StringBuilder();
            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data is { } l && l.StartsWith("HWND ", StringComparison.Ordinal) && long.TryParse(l.AsSpan(5), out long n) && n != 0)
                    Interlocked.CompareExchange(ref shown, n, 0);
                else if (e.Data is { } k && k.StartsWith("KEY ", StringComparison.Ordinal) && int.TryParse(k.AsSpan(4), out int vk))
                    lock (_keys) _keys.Add(vk);
                else if (e.Data is { } o && o.StartsWith("OFF ", StringComparison.Ordinal) && int.TryParse(o.AsSpan(4), out int off))
                    Volatile.Write(ref _lost, off);
            };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
            var sw = Stopwatch.StartNew();
            p.Start();
            Proc = Track(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            string Said() { lock (err) return err.Length == 0 ? "(nothing on its error output)" : err.ToString().Trim(); }

            Until(() => Interlocked.Read(ref shown) != 0 || p.HasExited, 20000, 25);
            long hwnd = Interlocked.Read(ref shown);
            if (hwnd != 0) { Hwnd = new IntPtr(hwnd); return; }
            if (p.HasExited)
            {
                p.WaitForExit();   // read the redirected output to its end
                Assert.Fail($"the fixture '{title}' ({exe}) exited with code {p.ExitCode} after {sw.ElapsedMilliseconds} ms, before its window was shown: {Said()}");
            }
            Assert.Fail($"the fixture window '{title}' ({exe}) was not shown in 20 s; its error output: {Said()}");
        }

        /// The newest build of one of the two native fixtures.
        internal static string NativePath(string exe)
        {
            var bin = Path.Combine(RepoRoot, "native", "tests", "Mantle.UiFixture", "bin");
            return (Directory.Exists(bin)
                    ? Directory.GetFiles(bin, exe, SearchOption.AllDirectories).OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault()
                    : null)
                ?? throw new AssertFailedException($"no {exe} under native/tests/Mantle.UiFixture/bin (the UI test project references it, so dotnet test builds it)");
        }

        static ProcessStartInfo NativeStart(string exe, string title, int x, int y, string? failWith)
        {
            var psi = new ProcessStartInfo(NativePath(exe));
            psi.ArgumentList.Add(title);
            psi.ArgumentList.Add(x.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(y.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (failWith != null) { psi.ArgumentList.Add("-fail"); psi.ArgumentList.Add(failWith); }
            return psi;
        }

        static ProcessStartInfo ScriptStart(string exe, string title, int x, int y, string? failWith)
        {
            string fail = failWith == null ? "" : $"[Console]::Error.WriteLine('{failWith}'); exit 3; ";
            string ps = fail + "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form; " +
                        $"$f.Text = '{title}'; $f.StartPosition = 'Manual'; $f.Location = New-Object System.Drawing.Point({x}, {y}); " +
                        "$f.Size = New-Object System.Drawing.Size(420, 280); " +
                        "$f.Add_Shown({ [Console]::Out.WriteLine('HWND ' + $f.Handle.ToInt64()); [Console]::Out.Flush() }); " +
                        "[System.Windows.Forms.Application]::Run($f)";
            var psi = new ProcessStartInfo(exe);
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps)));
            return psi;
        }

        public void Dispose() => Kill(Proc);
    }

    /// <summary>Mean luminance (0-255) of a screen rectangle, from the real composited pixels
    /// (GDI BitBlt with CAPTUREBLT: System.Drawing's CopyFromScreen rejects that flag).</summary>
    public static double Luminance(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        double s = 0;
        for (int i = 0; i < px.Length; i += 4) s += 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
        return s / (r.Width * r.Height);
    }

    public static void Screenshot(string name)
    {
        try
        {
            var safe = string.Concat(name.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_'));
            FlaUI.Core.Capturing.Capture.Screen().ToFile(Path.Combine(OutDir, safe + ".png"));
        }
        catch (Exception e) { Console.WriteLine($"screenshot failed: {e.Message}"); }
    }

    public static IEnumerable<AutomationElement> AppButtons(AutomationElement window) =>
        window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
              .Where(b => (b.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("bar.app.", StringComparison.Ordinal));
}
