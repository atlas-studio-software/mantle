using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>The Win key opens the launcher over an app that fills the screen, as a person does it: the app was just clicked, the key
/// goes through Windows and Mantle's own hook, and what is typed next belongs to the launcher. Counted, because the fault came
/// "sometimes". Cloud PC only (Mantle is its shell).</summary>
[TestClass]
public class LauncherFrontTests
{
    /// The app in front: another process, maximized, a text box that says which letters reached it. Modes (set by a message):
    /// 0 never asks for the front, 1 takes it back once, n ms after it lost it, 2 takes it back every time.
    const string AppSource = """
        using System; using System.Diagnostics; using System.Drawing; using System.Runtime.InteropServices; using System.Windows.Forms;
        public class FrontApp : Form {
          [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
          [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
          [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
          [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
          [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
          int mode, taken; Timer t = new Timer();
          static void Say(string s) { Console.Out.WriteLine(s + " " + Stopwatch.GetTimestamp()); Console.Out.Flush(); }
          public FrontApp(string title) {
            Text = title; WindowState = FormWindowState.Maximized; BackColor = Color.White;
            var b = new TextBox(); b.Multiline = true; b.Dock = DockStyle.Fill; Controls.Add(b);
            b.KeyPress += (s, e) => Say("KEY " + (int)e.KeyChar);
            Activated += (s, e) => Say("FRONT");
            Deactivate += (s, e) => { Say("LOST"); if (mode == 2 || (mode == 1 && taken == 0)) t.Start(); };
            t.Tick += (s, e) => { t.Stop(); taken++; Back(); if (mode == 2 && GetForegroundWindow() != Handle) t.Start(); };
            Shown += (s, e) => Say("READY " + Handle);
          }
          void Back() {
            uint me = GetCurrentThreadId(), to = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
            bool on = to != 0 && to != me && AttachThreadInput(me, to, true);
            bool got = SetForegroundWindow(Handle);
            if (on) AttachThreadInput(me, to, false);
            Say("BACK " + (got ? 1 : 0));
          }
          protected override void WndProc(ref Message m) {
            if (m.Msg == 0x8007) { mode = (int)m.WParam; taken = 0; t.Stop(); t.Interval = Math.Max(1, (int)m.LParam); return; }
            base.WndProc(ref m);
          }
        }
        """;

    sealed class FrontApp : IDisposable
    {
        public readonly IntPtr Hwnd;
        readonly Process _p;
        readonly string _ps = Path.Combine(Path.GetTempPath(), "mantle-front-" + Guid.NewGuid().ToString("N")[..8] + ".ps1");
        public readonly ConcurrentQueue<(string What, string Arg, long At)> Said = new();

        public FrontApp(string title)
        {
            File.WriteAllText(_ps, "$src = @'\n" + AppSource + "\n'@\nAdd-Type -TypeDefinition $src -ReferencedAssemblies System.Windows.Forms, System.Drawing\n[Windows.Forms.Application]::Run((New-Object FrontApp '" + title + "'))\n");
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var x in new[] { "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", _ps }) psi.ArgumentList.Add(x);
            _p = Host.Track(Process.Start(psi)!);
            _p.OutputDataReceived += (_, e) =>
            {
                var w = (e.Data ?? "").Split(' ');
                if (w.Length >= 2 && long.TryParse(w[^1], out long at)) Said.Enqueue((w[0], w.Length > 2 ? w[1] : "", at));
            };
            _p.BeginOutputReadLine();
            Assert.IsTrue(Host.Until(() => Said.Any(s => s.What == "READY"), 60000), "the test's own full-width app did not come");
            Hwnd = (IntPtr)long.Parse(Said.First(s => s.What == "READY").Arg, CultureInfo.InvariantCulture);
        }

        public void Mode(int mode, int ms = 1) => Win32.PostMessageW(Hwnd, 0x8007, mode, ms);
        public string Letters(long from) => string.Concat(Said.Where(s => s.What == "KEY" && s.At >= from).Select(s => (char)int.Parse(s.Arg, CultureInfo.InvariantCulture)).Where(char.IsLetter));
        public void Dispose() { Host.Kill(_p); try { File.Delete(_ps); } catch (IOException) { } }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] static extern bool ReadSetting(uint what, uint a, out uint value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] static extern bool WriteSetting(uint what, uint a, IntPtr value, uint flags);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, int data, IntPtr extra);

    /// Mantle as the shell, the app in front, and how long Windows keeps the front for the app the person uses. A cloud PC can
    /// have that at 0, where Windows refuses nobody: then it is set as on a normal PC, and put back at the end.
    sealed class Stage : IDisposable
    {
        public readonly LiveShell M;
        public readonly FrontApp App;
        public readonly IntPtr H;
        public Action? AfterClick;                                         // the app's mode for the next press
        readonly uint _lock;
        readonly bool _set;

        public Stage(string tag)
        {
            Win32.DpiAware();
            M = new LiveShell(tag, MarkedKeys.App());
            Host.LogContains(() => M.Log, "the Win key (", "the Win key is ready", 60000);
            App = new FrontApp("Front " + Guid.NewGuid().ToString("N")[..6]);
            H = (IntPtr)Host.Until(() => FrameProbe.Find(M.Proc.Id, "Mantle launcher") is var h && h != IntPtr.Zero ? (object)h : null, 20000)!;
            ClickApp();
            ReadSetting(0x2000, 0, out _lock, 0);
            if (_lock < 200000) _set = WriteSetting(0x2001, 0, 200000, 0);
            ReadSetting(0x2000, 0, out uint now, 0);
            Console.WriteLine($"FRONT-LOCK was {_lock} ms, now {now} ms{(_lock < 200000 && !_set ? $" (could not be set: {Marshal.GetLastWin32Error()})" : "")}");
            Assert.IsTrue(now > 0, "Windows refuses nobody the front on this PC: the fault cannot show here");
            Assert.IsTrue(Host.Until(() => { MarkedKeys.Tap(MarkedKeys.LWin); return Host.Until(() => Win32.IsWindowVisible(H), 1500, 10); }, 30000), "the Win key never opened the launcher");
            Thread.Sleep(1200);
            Closed();
        }

        public System.Drawing.Point Free => new(FrameProbe.ScreenW / 12, FrameProbe.ScreenH / 3);

        public void ClickApp()
        {
            Hand.Click(Free.X, Free.Y);
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == App.Hwnd, 3000, 10), "a click did not bring the test's app to the front: " + Host.InFront(M.Proc));
        }

        /// Closed and the app in front again, whatever came before.
        public void Closed()
        {
            App.Mode(0);
            for (int i = 0; i < 3 && Win32.IsWindowVisible(H); i++)
            {
                MarkedKeys.Tap(MarkedKeys.Escape);
                if (Host.Until(() => !Win32.IsWindowVisible(H), 1500, 10)) break;
                ClickApp();
            }
            Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(H), 3000, 10), "the launcher cannot be closed");
            ClickApp();
        }

        public bool Tap() { MarkedKeys.Tap(MarkedKeys.LWin); return Host.Until(() => Win32.IsWindowVisible(H), 3000, 3); }

        /// What the launcher said since that place in the log, without the lines that have nothing to do with the front.
        public string Since(int mark) => string.Join(" | ", M.Log[Math.Min(mark, M.Log.Length)..].Split('\n')
            .Where(l => l.Contains("launcher: ", StringComparison.Ordinal) && Regex.IsMatch(l, "front|keyboard|hidden|shown \\("))
            .Select(l => l[(l.IndexOf("launcher: ", StringComparison.Ordinal) + 10)..].TrimEnd()));

        public void Dispose()
        {
            if (_set) WriteSetting(0x2001, 0, (IntPtr)_lock, 0);
            App?.Dispose();
            M.Dispose();
        }
    }

    readonly record struct Open(bool Stayed, bool Took, int Lost);

    /// One press and what came of it. Early letters are typed right behind the key, as a quick hand does.
    static Open Press(Stage s, int n, int gap, bool early)
    {
        s.Closed();
        s.AfterClick?.Invoke();
        Thread.Sleep(gap);
        int mark = s.M.Log.Length;
        long t0 = Stopwatch.GetTimestamp();
        bool shown = s.Tap();
        long up = Stopwatch.GetTimestamp();
        char L(int i) => (char)('A' + (n * 5 + i) % 26);
        string sent = "";
        if (early) for (int i = 0; i < 4; i++) { sent += L(i); FrameProbe.Tap(L(i)); Thread.Sleep(45); }
        while (Stopwatch.GetElapsedTime(up).TotalMilliseconds < 700) Thread.Sleep(5);
        bool stayed = shown && Win32.IsWindowVisible(s.H) && Win32.GetForegroundWindow() == s.H;
        sent += L(4); FrameProbe.Tap(L(4));
        Thread.Sleep(250);
        string q = "";
        if (stayed) q = Host.Uia.FromHandle(s.H).FindFirstDescendant(cf => cf.ByAutomationId("q"))?.AsTextBox().Text ?? "";
        string lost = s.App.Letters(t0).ToUpperInvariant();
        bool took = q.Contains(L(4), StringComparison.OrdinalIgnoreCase);
        Console.WriteLine($"PRESS {n,2} gap {gap,4} {(early ? "typing" : "quiet ")} shown after {(up - t0) * 1000.0 / Stopwatch.Frequency:0} ms: {(stayed ? "stayed" : "CLOSED")} {(took ? "took" : "NO LETTER")} typed {sent}, in the line {q.ToUpperInvariant()}, to the app {(lost == "" ? "none" : lost)} :: {s.Since(mark)}");
        return new(stayed, took, lost.Length);
    }

    /// LAU-022/268: it stays open and has the keyboard, every time.
    [TestMethod]
    [Timeout(900000)]
    public void The_Win_key_opens_it_with_the_keyboard_every_time_over_an_app_that_fills_the_screen()
    {
        using var s = new Stage("front");
        int[] gaps = [30, 400, 120, 900, 60, 1600], back = [5, 150, 40, 80, 20, 110];
        var parts = new Parts();
        foreach (bool takes in new[] { false, true })
            parts.Do(takes ? "takes-it-back-once" : "quiet-app", () =>
            {
                var all = new List<Open>();
                for (int i = 0; i < 24; i++)
                {
                    int ms = back[(i + i / 6) % back.Length];
                    s.AfterClick = takes ? () => s.App.Mode(1, ms) : null;
                    all.Add(Press(s, i, gaps[i % gaps.Length], i / 6 % 2 == 1));   // every gap both ways, twice: the gap alone decides whether Windows refuses the front
                }
                string sum = $"{all.Count(o => o.Stayed)} of {all.Count} stayed open, {all.Count(o => o.Took)} took the typed letter, {all.Sum(o => o.Lost)} letters went to the other app";
                Console.WriteLine($"FRONT-COUNT {(takes ? "an app that takes the front back once" : "a quiet app")}: {sum}");
                Assert.IsTrue(all.All(o => o.Stayed && o.Took), sum);
            });
        parts.Judge();
    }

    /// LAU-025: everything a person does to leave it closes it, also in its first moments; and an app that insists gets the front.
    [TestMethod]
    [Timeout(900000)]
    public void A_click_elsewhere_Alt_Tab_Esc_and_a_second_tap_close_it_at_once_and_an_app_that_insists_keeps_the_front()
    {
        using var s = new Stage("frontclose");
        var parts = new Parts();
        void Way(string name, int at, Action act, bool keepsFront = true, int within = 1200)
        {
            parts.Do(name + "-" + at, () =>
            {
                for (int i = 0; i < 3; i++)
                {
                    s.Closed();
                    Thread.Sleep(150);
                    int mark = s.M.Log.Length;
                    Assert.IsTrue(s.Tap(), "the Win key did not open it");
                    Thread.Sleep(at);
                    long t = Stopwatch.GetTimestamp();
                    act();
                    bool gone = Host.Until(() => !Win32.IsWindowVisible(s.H), within + 600, 5);
                    double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                    Thread.Sleep(1300);                                     // and it stays closed
                    bool back = Win32.IsWindowVisible(s.H);
                    string said = s.Since(mark);
                    Console.WriteLine($"CLOSE {name} at {at} ms, {i + 1}: {(gone ? $"gone after {ms:0} ms" : "STAYED")}{(back ? " and CAME BACK" : "")} :: {said}");
                    Assert.IsTrue(gone && !back, $"{name} {at} ms after the open did not close it for good: {said}");
                    if (keepsFront) Assert.AreEqual(s.App.Hwnd, Win32.GetForegroundWindow(), $"{name}: the app is not in front afterwards: {Host.InFront(s.M.Proc)}; {said}");
                }
            });
        }
        foreach (int at in new[] { 0, 50, 700 })
        {
            Way("a click elsewhere", at, () => { mouse_event(2, 0, 0, 0, 0); Thread.Sleep(20); mouse_event(4, 0, 0, 0, 0); });
            // Esc not at 0: the window is there ~25 ms after the Win key, and two presses of one hand are further apart than that
            Way("Esc", Math.Max(at, 40), () => MarkedKeys.Tap(MarkedKeys.Escape));
            Way("a second tap", at, () => MarkedKeys.Tap(MarkedKeys.LWin));
        }
        using (var other = new Host.Fixture("Alpha", 300, 200, exe: Host.Fixture.Native))
            foreach (int at in new[] { 0, 50, 700 })
                Way("Alt+Tab", at, () => { MarkedKeys.Key(MarkedKeys.Alt, true); Thread.Sleep(15); MarkedKeys.Tap(MarkedKeys.Tab); Thread.Sleep(60); MarkedKeys.Key(MarkedKeys.Alt, false); }, keepsFront: false);
        parts.Do("an-app-that-insists", () =>
        {
            for (int i = 0; i < 4; i++)
            {
                s.Closed();
                s.App.Mode(2, 15);
                Thread.Sleep(100);
                int mark = s.M.Log.Length;
                Assert.IsTrue(s.Tap(), "the Win key did not open it");
                bool gone = Host.Until(() => !Win32.IsWindowVisible(s.H), 3000, 5);
                Thread.Sleep(500);
                string said = s.Since(mark);
                Console.WriteLine($"INSISTS {i + 1}: {(gone ? "closed" : "STAYED")} :: {said}");
                Assert.IsTrue(gone, "an app that always takes the front back did not get it: " + said);
                Assert.AreEqual(s.App.Hwnd, Win32.GetForegroundWindow(), "the app that insists does not have the front: " + said);
            }
        });
        parts.Judge();
    }
}
