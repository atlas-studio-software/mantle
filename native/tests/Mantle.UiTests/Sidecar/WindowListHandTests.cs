using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Sidecar;

/// <summary>
/// Which open windows get a button on the bar, and how soon (docs/parity/sidecar.md "Window list"): the real helper reads the
/// windows of programs this test starts and closes by their own PID. What is timed runs from the moment Windows has the window,
/// the new title or the close, to the moment the bar's button says so.
/// </summary>
[TestClass]
public class WindowListHandTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, string l, uint flags, uint ms, out IntPtr res);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint what);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

    static readonly Regex Late = new(@"the UI thread (?:ran queued work|has not run queued work for) (\d+) ms");

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot("winlist-" + TestContext.TestName);
        Host.KillAll();
    }

    /// A program of the test's own: every line it writes, "NAME value", with the moment it came.
    sealed class Program : IDisposable
    {
        readonly Dictionary<string, (long Value, long At)> _said = new();
        readonly StringBuilder _err = new();
        public Process Proc { get; }
        public Program(ProcessStartInfo psi)
        {
            psi.UseShellExecute = false; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true; psi.CreateNoWindow = true;
            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => {
                long at = Stopwatch.GetTimestamp();
                if (e.Data?.Split(' ') is { Length: 2 } part && long.TryParse(part[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) lock (_said) _said[part[0]] = (v, at);
            };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_err) _err.AppendLine(e.Data); };
            p.Start();
            Proc = Host.Track(p);
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
        }
        /// The window it said, and when it said it.
        public (IntPtr Hwnd, long At) Window(string name, int ms = 40000)
        {
            (long Value, long At) got = default;
            Host.Until(() => { lock (_said) return _said.TryGetValue(name, out got) || Proc.HasExited; }, ms, 5);
            string err; lock (_err) err = _err.ToString().Trim();
            Assert.AreNotEqual(0L, got.Value, $"the test's program never said its window '{name}' (it ended: {Proc.HasExited}); its error output: {err}");
            return (new IntPtr(got.Value), got.At);
        }
        public void Dispose() => Host.Kill(Proc);
    }

    static ProcessStartInfo Fixture(string exe, string title, int x, int y)
    {
        var psi = new ProcessStartInfo(exe);
        psi.ArgumentList.Add(title);
        psi.ArgumentList.Add(x.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add(y.ToString(CultureInfo.InvariantCulture));
        return psi;
    }

    /// The bar's buttons by name, as a screen reader hears them now.
    static List<string> Names(BarApp app)
    {
        var list = new List<string>();
        foreach (var e in Host.AppButtons(app.Window))
            try { list.Add(e.Name ?? ""); } catch (Exception) { /* a button drawn again while it was read: the next look has it */ }
        return list;
    }

    static double Since(long at) => Stopwatch.GetElapsedTime(at).TotalMilliseconds;

    sealed record Cell(string Title, string Exe, int Pid, bool Icon, Rectangle At);

    static List<Cell> Cells(string dir)
    {
        try {
            using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "cells.json")));
            return d.RootElement.GetProperty("cells").EnumerateArray().Select(c => new Cell(
                c.GetProperty("title").GetString() ?? "", c.GetProperty("exe").GetString() ?? "", c.GetProperty("pid").GetInt32(), c.GetProperty("hasIcon").GetBoolean(),
                new Rectangle(c.GetProperty("x").GetInt32(), c.GetProperty("y").GetInt32(), c.GetProperty("w").GetInt32(), c.GetProperty("h").GetInt32()))).ToList();
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }   // being written: the next look has it
    }

    static bool Rename(IntPtr h, string title) => SendMessageTimeoutW(h, 0x000C /* WM_SETTEXT */, IntPtr.Zero, title, 0x0002, 3000, out _) != IntPtr.Zero;

    // ------------------------------------------------------------------ SC-057
    /// Windows' own word makes the bar's button follow, not the look every two seconds. With that look alone half of these
    /// would take over a second; here nearly all must be under it.
    [TestMethod]
    public void A_button_follows_its_window_opened_renamed_and_closed_at_once()
    {
        string tag = Guid.NewGuid().ToString("N")[..6];
        using var app = BarApp.Launch("winlist-follow", "dark");
        using var kept = new Host.Fixture($"List kept {tag}", 60, 80, Host.Fixture.Native);
        Assert.IsTrue(Host.Until(() => Names(app).Any(n => n.Contains(kept.Title, StringComparison.Ordinal)), 20000), "the bar never showed the test's first window: " + string.Join(" | ", Names(app)));

        var took = new List<(string What, double Ms)>();
        void Follow(string what, long at, Func<List<string>, bool> there)
        {
            bool ok = Host.Until(() => there(Names(app)), 6000, 10);
            took.Add((what, Since(at)));
            Assert.IsTrue(ok, $"the bar's button did not follow in 6 s: {what}; buttons: {string.Join(" | ", Names(app))}");
        }
        string b = Host.Fixture.NativePath(Host.Fixture.NativeB);
        for (int i = 0; i < 5; i++) {
            string title = $"List opened {tag} {i}";
            using var other = new Program(Fixture(b, title, 520, 80));
            var (h, at) = other.Window("HWND");
            Follow($"open {i}", at, n => n.Any(x => x.Contains(title, StringComparison.Ordinal)));
            Thread.Sleep(1300 + 170 * i);   // titles alone go out at most once a second; the odd length keeps off the two-second beat
            string now = $"List renamed {tag} {i}";
            Assert.IsTrue(Rename(h, now), "the test's own window took no new title");
            Follow($"rename {i}", Stopwatch.GetTimestamp(), n => n.Any(x => x.Contains(now, StringComparison.Ordinal)));
            Thread.Sleep(400 + 230 * i);
            Win32.PostMessageW(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            Assert.IsTrue(Host.Until(() => !Win32.IsWindow(h), 5000, 2), "the test's own window did not close");
            Follow($"close {i}", Stopwatch.GetTimestamp(), n => !n.Any(x => x.Contains(now, StringComparison.Ordinal)));
        }
        string all = string.Join(", ", took.Select(t => $"{t.What} {t.Ms:0}"));
        Console.WriteLine("SC-FOLLOW ms: " + all);
        Assert.IsTrue(took.Count(t => t.Ms >= 1000) <= 2, "the bar's buttons follow only with the look every two seconds: " + all);
        Assert.IsTrue(Names(app).Any(n => n.Contains(kept.Title, StringComparison.Ordinal)), "the window that stayed open lost its button");
    }

    // ------------------------------------------------------------------ SC-056
    static string KindsScript(string tag) => $$"""
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -Namespace T -Name D -MemberDefinition '[System.Runtime.InteropServices.DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(System.IntPtr h, int a, ref int v, int size);'
        function Make($text, $x) { $f = New-Object System.Windows.Forms.Form; $f.Text = $text; $f.StartPosition = 'Manual'; $f.Location = New-Object System.Drawing.Point($x, 400); $f.Size = New-Object System.Drawing.Size(200, 160); $f }
        $plain = Make '' 40
        $tool = Make 'Kind tool {{tag}}' 260; $tool.FormBorderStyle = 'SizableToolWindow'
        $owned = Make 'Kind owned {{tag}}' 480; $owned.Owner = $plain
        $cloaked = Make 'Kind cloaked {{tag}}' 700
        $plain.Add_Shown({
          $tool.Show(); $owned.Show(); $cloaked.Show()
          $on = 1; [void][T.D]::DwmSetWindowAttribute($cloaked.Handle, 13, [ref]$on, 4)
          foreach ($w in @(@('PLAIN', $plain), @('TOOL', $tool), @('OWNED', $owned), @('CLOAKED', $cloaked))) { [Console]::Out.WriteLine($w[0] + ' ' + $w[1].Handle.ToInt64()) }
          [Console]::Out.Flush()
        })
        [System.Windows.Forms.Application]::Run($plain)
        """;

    /// The same windows Alt+Tab has. A program with only a tool palette, a dialog of another window, a window without a title and
    /// one Windows keeps out of sight has no button; its nameless window gets one the moment it has a title.
    [TestMethod]
    public void Only_windows_a_person_would_switch_to_get_a_button()
    {
        string tag = Guid.NewGuid().ToString("N")[..6];
        string dir = FrameProbe.NewDir("winlist-kinds");
        using var app = BarApp.Launch("winlist-kinds", "dark", extra: new[] { "--bench-out=" + dir });
        var psi = new ProcessStartInfo("powershell.exe");
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(KindsScript(tag))) }) psi.ArgumentList.Add(a);
        using var kinds = new Program(psi);
        IntPtr cloaked = kinds.Window("CLOAKED").Hwnd, plain = kinds.Window("PLAIN").Hwnd, tool = kinds.Window("TOOL").Hwnd, owned = kinds.Window("OWNED").Hwnd;
        // the control: a window opened after them has its button, so the list was read with the four in it
        using var later = new Host.Fixture($"List later {tag}", 520, 80, Host.Fixture.Native);
        Assert.IsTrue(Host.Until(() => Cells(dir).Any(c => c.Title == later.Title), 20000), "the bar never showed an ordinary window");

        // the four are what they are meant to be
        foreach (var (h, what) in new[] { (plain, "nameless"), (tool, "tool"), (owned, "owned"), (cloaked, "cloaked") }) Assert.IsTrue(Win32.IsWindowVisible(h), $"the {what} window is not shown, so it proves nothing");
        Assert.AreEqual("", Win32.Title(plain));
        Assert.AreNotEqual(0L, GetWindowLongPtr(tool, -20).ToInt64() & 0x80, "the tool window is not one");
        Assert.AreEqual(plain, GetWindow(owned, 4), "the owned window has no owner");
        Assert.AreEqual(0, DwmGetWindowAttribute(cloaked, 14, out int hid, 4));
        Assert.AreNotEqual(0, hid, "Windows did not cloak the window");
        Thread.Sleep(2500);   // one more whole look of the helper: nothing may come late either
        Host.Screenshot("winlist-kinds");
        string List() => string.Join(" | ", Cells(dir).Select(c => $"{c.Title} ({Path.GetFileName(c.Exe)}, {c.Pid})"));
        Assert.IsFalse(Cells(dir).Any(c => c.Pid == kinds.Proc.Id), "a program with no window to switch to has a button: " + List());

        // none for the desktop, the taskbar or Mantle itself, each of which is on this screen now
        Assert.AreNotEqual(IntPtr.Zero, FindWindowW("Progman", null), "this PC has no desktop window");
        Assert.AreNotEqual(IntPtr.Zero, FindWindowW("Shell_TrayWnd", null), "this PC has no taskbar");
        var own = Cells(dir).Where(c => c.Pid != 0).ToList();
        Assert.IsFalse(own.Any(c => c.Pid == app.Proc.Id), "Mantle's own bar has a button on it: " + List());
        int shell = Win32.PidOf(FindWindowW("Progman", null));
        foreach (var c in own.Where(c => c.Pid == shell))
            Assert.IsTrue(Win32.WindowsOf(shell, c.Title).Any(h => Win32.ClassOf(h) == "CabinetWClass"), "a piece of the Windows shell has a button: " + List());

        // the nameless window is one to switch to as soon as it has a title
        string named = $"Kind named {tag}";
        Assert.IsTrue(Rename(plain, named), "the test's own window took no title");
        Assert.IsTrue(Host.Until(() => Cells(dir).Any(c => c.Pid == kinds.Proc.Id && c.Title == named), 5000), "a window that got its title has no button: " + List());

        // a Store app's window is Windows' frame around it: it has a button under the app's own name
        Process.Start(new ProcessStartInfo("ms-settings:about") { UseShellExecute = true })?.Dispose();
        IntPtr Frame() => Win32.VisibleTitled().FirstOrDefault(h => Win32.ClassOf(h) == "ApplicationFrameWindow" && DwmGetWindowAttribute(h, 14, out int c, 4) == 0 && c == 0);
        IntPtr frame = IntPtr.Zero;
        if (!Host.Until(() => (frame = Frame()) != IntPtr.Zero, 20000)) { Console.WriteLine("SC-STORE not here: no Store app window came on this PC"); return; }
        try {
            string title = Win32.Title(frame);
            Assert.IsTrue(Host.Until(() => Cells(dir).Any(c => c.Title == title), 6000), $"the Store app's window has no button: {List()}");
            Host.Screenshot("winlist-store");
            Assert.AreEqual(1, Cells(dir).Count(c => c.Title == title), "the Store app has two buttons: " + List());
            Console.WriteLine("SC-STORE seen: one button");
        } finally { Win32.PostMessageW(frame, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); }
    }

    // ------------------------------------------------------------------ SC-043
    /// A program this PC has never run: its button is there at once, its picture follows, and the bar never waits for it.
    [TestMethod]
    public void A_program_never_opened_before_has_its_button_at_once_and_its_picture_right_after()
    {
        string tag = Guid.NewGuid().ToString("N")[..6];
        string dir = FrameProbe.NewDir("winlist-new");
        using var app = BarApp.Launch("winlist-new", "dark", extra: new[] { "--bench-out=" + dir });
        Assert.IsTrue(Host.Until(() => Cells(dir).Count > 0 || File.Exists(Path.Combine(dir, "cells.json")), 20000), "the bar never drew its strip");
        string from = Path.GetDirectoryName(Host.Fixture.NativePath(Host.Fixture.Native))!, home = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-newapp-" + tag);
        Directory.CreateDirectory(home);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(home, Path.GetFileName(f)));
        int before = FrameProbe.Log(dir).Length;
        try {
            var times = new List<string>();
            for (int i = 0; i < 3; i++) {
                string exe = Path.Combine(home, $"mantle-new-{tag}-{i}.exe"), title = $"New program {tag} {i}";
                File.Copy(Path.Combine(home, Host.Fixture.Native), exe);
                using var p = new Program(Fixture(exe, title, 60 + 240 * i, 120));
                long at = p.Window("HWND").At;
                double button = -1, icon = -1;
                Host.Until(() => {
                    var c = Cells(dir).FirstOrDefault(c => c.Pid == p.Proc.Id);
                    if (c == null) return false;
                    if (button < 0) button = Since(at);
                    if (c.Icon) icon = Since(at);
                    return icon >= 0;
                }, 10000, 5);
                times.Add($"button {button:0} picture {icon:0}");
                Assert.IsTrue(button is >= 0 and < 1500, $"a new program's button came after {button:0} ms (-1: never)");
                Assert.IsTrue(icon >= 0 && icon - button < 3000, $"a new program's picture came after {icon:0} ms (-1: never), its button after {button:0}");
                if (i == 2) Host.Screenshot("winlist-new");
            }
            Console.WriteLine("SC-NEW ms: " + string.Join(", ", times));
            var late = Late.Matches(FrameProbe.Log(dir)[before..]).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            Assert.IsFalse(late.Any(ms => ms >= 1000), "the bar stood still while a new program came: " + string.Join(", ", late) + " ms");
        } finally {
            Host.KillAll();
            try { Directory.Delete(home, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("the test's own folder is still in use: " + e.GetType().Name); }
        }
    }
}
