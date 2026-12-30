using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.ScreenRec;

/// <summary>
/// Screen recording end to end on a real screen: the real app, the real recorder (Mantle.Sidecar.exe --record) and a real MP4 that
/// is opened again and decoded (--rec-probe): its length, size, frame count and the colours in the middle of it. The recorded
/// window is the sidecar's own stand-in (--rec-standin): four coloured quadrants and a moving bar. A --test run can record nothing
/// else: MANTLE_REC_TEST_STANDIN names it, and the recorder refuses every other window.
/// <para>Where the machine cannot record at all (no Windows Graphics Capture, no encoder) a test is Inconclusive with the recorder's
/// own reason; it never passes.</para>
/// </summary>
[TestClass]
public class ScreenRecTests
{
    const string ControlTitle = "Mantle Recording";
    const int W = 640, H = 400;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void Setup() { Host.Guard(); Win32.DpiAware(); try { Directory.Delete(SaveDir, true); } catch (DirectoryNotFoundException) { } }

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot("rec-failed-" + TestContext.TestName);
        Host.KillAll();
    }

    /// Where a --test recording goes (ScreenRecEngine: never the user's Videos folder).
    static string SaveDir => Path.Combine(Path.GetTempPath(), "mantle-rec-feature-test");

    static string Sidecar => BuiltSidecar.Path;

    // ---- the sidecar's other roles ---------------------------------------------------------------------------------------------------

    sealed class Role : IDisposable
    {
        public readonly Process P;
        public readonly BlockingCollection<string> Out = new();
        public Role(params string[] args)
        {
            var psi = new ProcessStartInfo(Sidecar) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            P = Host.Track(Process.Start(psi)!);
            P.OutputDataReceived += (_, e) => { if (e.Data != null) Out.Add(e.Data); };
            P.ErrorDataReceived += (_, _) => { };
            P.BeginOutputReadLine(); P.BeginErrorReadLine();
        }
        public JsonElement Event(string ev, int ms)
        {
            var sw = Stopwatch.StartNew();
            var seen = new List<string>();
            while (sw.ElapsedMilliseconds < ms)
                if (Out.TryTake(out var l, 200)) {
                    seen.Add(l);
                    if (l.StartsWith('{') && JsonDocument.Parse(l).RootElement is var o && o.TryGetProperty("ev", out var n) && n.GetString() == ev) return o;
                } else if (P.HasExited && Out.Count == 0) break;
            throw new AssertFailedException($"no \"{ev}\" from the sidecar's {P.StartInfo.ArgumentList[0]} in {ms} ms; it said: {string.Join(" | ", seen)}");
        }
        public void Say(string line) { try { P.StandardInput.WriteLine(line); P.StandardInput.Flush(); } catch (IOException) { } }
        public void Dispose() { Say("close"); if (!P.WaitForExit(3000)) Host.Kill(P); }
    }

    sealed record StandIn(Role Role, long Hwnd, int Pid, Rectangle At) : IDisposable
    {
        public string Env => $"{Hwnd}:{Pid}:{At.Width}:{At.Height}";
        public void Dispose() => Role.Dispose();
    }

    static StandIn Stand()
    {
        var r = new Role("--rec-standin", $"--at=120,160,{W},{H}", "--secs=120");
        var o = r.Event("standin", 15000);
        long hwnd = o.GetProperty("hwnd") is { ValueKind: JsonValueKind.String } s ? long.Parse(s.GetString()!) : o.GetProperty("hwnd").GetInt64();
        Ordinary(new IntPtr(hwnd));
        return new(r, hwnd, o.GetProperty("pid").GetInt32(), new(o.GetProperty("x").GetInt32(), o.GetProperty("y").GetInt32(), o.GetProperty("w").GetInt32(), o.GetProperty("h").GetInt32()));
    }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

    /// The stand-in is a tool window with a hidden owner, so that it stays out of the taskbar on a desktop in use. Windows Server
    /// refuses to capture such a window (ArgumentException from CreateForWindow); a window the user records is an ordinary one.
    static void Ordinary(IntPtr h)
    {
        const int EX = -20, OWNER = -8;
        SetWindowLongPtrW(h, OWNER, IntPtr.Zero);
        SetWindowLongPtrW(h, EX, new IntPtr((GetWindowLongPtrW(h, EX).ToInt64() & ~0x80L) | 0x40000L));     // not a tool window, an app window
        SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x37);                                                    // the new frame, nothing else
        Console.WriteLine($"stand-in: style 0x{GetWindowLongPtrW(h, -16).ToInt64():X}, ex 0x{GetWindowLongPtrW(h, EX).ToInt64():X}, owner 0x{GetWindow(h, 4).ToInt64():X}");
    }

    static JsonElement Probe(string file, string? points = null)
    {
        using var r = points == null ? new Role("--rec-probe=" + file) : new Role("--rec-probe=" + file, "--points=" + points);
        var o = r.Event("probe", 60000);
        Console.WriteLine("probe: " + o);
        Assert.IsTrue(o.GetProperty("ok").GetBoolean(), "the saved file does not play: " + o);
        return o;
    }

    // ---- the app ---------------------------------------------------------------------------------------------------------------------

    static BarApp Launch(string profile, StandIn si, string theme = "dark", params (string, string)[] more)
    {
        var env = new Dictionary<string, string> { ["MANTLE_SIDECAR_EXE"] = Sidecar, ["MANTLE_REC_TEST_STANDIN"] = si.Env };
        foreach (var (k, v) in more) env[k] = v;
        var app = BarApp.Launch(profile, theme, env: env);
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("screenrec: ready"), 15000), "screen recording did not start up:\n" + Tail(app));
        return app;
    }

    static string Tail(BarApp app)
    {
        var l = AppLog.Of(app).Split('\n').Where(x => x.Contains("rec", StringComparison.OrdinalIgnoreCase) || x.Contains("test-surface")).ToArray();
        return string.Join("\n", l.TakeLast(30));
    }

    static void Second(BarApp app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    static AutomationElement? Win(BarApp app, string title)
    {
        var l = Win32.WindowsOf(app.Proc.Id, title).Where(Win32.IsWindowVisible).ToList();
        return l.Count == 0 ? null : Host.Uia.FromHandle(l[0]);
    }

    static AutomationElement? El(BarApp app, string id, string title = ControlTitle)
    {
        var e = Win(app, title)?.FindFirstDescendant(cf => cf.ByAutomationId(id));
        return e != null && !e.IsOffscreen ? e : null;
    }

    static string Name(BarApp app, string id) { try { return El(app, id)?.Properties.Name.ValueOrDefault ?? ""; } catch (Exception e) when (BarApp.Gone(e)) { return ""; } }

    static bool Counting(string clock) => clock.Length >= 4 && char.IsDigit(clock[0]) && clock.Contains(':');

    /// The pill is counting: a recording is running. A machine that cannot record says so on the card, and the test is Inconclusive.
    static void Running(BarApp app)
    {
        Host.Until(() => Counting(Name(app, "rec.clock")) || Name(app, "rec.title").Length > 0, 30000);
        if (Counting(Name(app, "rec.clock"))) return;
        string title = Name(app, "rec.title"), why = Name(app, "rec.detail");
        string[] cannot = { "encoder", "Graphics Capture", "not supported", "graphics", "Direct3D", "no picture" };
        if (title.Length > 0 && cannot.Any(c => why.Contains(c, StringComparison.OrdinalIgnoreCase)))
            Assert.Inconclusive($"this machine cannot record, so nothing was proven: \"{title}: {why}\"\n{Tail(app)}");
        Assert.Fail($"no recording started: \"{title}: {why}\"\n{Tail(app)}");
    }

    static void Click(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    static string Saved()
    {
        string[] mp4 = Directory.Exists(SaveDir) ? Directory.GetFiles(SaveDir, "*.mp4") : Array.Empty<string>();
        Assert.AreEqual(1, mp4.Length, "saved files: " + string.Join(", ", mp4.Select(Path.GetFileName)));
        Assert.AreEqual(0, Directory.GetFiles(SaveDir, "*.part").Length, "a half-written file was left behind");
        return mp4[0];
    }

    /// The picture in the middle of the file is the stand-in's four quadrants (within what H.264 does to flat colours).
    static void Colours(JsonElement probe, params (int R, int G, int B)[] want)
    {
        var px = probe.GetProperty("pixels").EnumerateArray().ToArray();
        Assert.AreEqual(want.Length, px.Length, "points read: " + probe);
        for (int i = 0; i < want.Length; i++) {
            int[] got = px[i].ValueKind == JsonValueKind.Array ? px[i].EnumerateArray().Select(x => x.GetInt32()).TakeLast(3).ToArray()
                : new[] { px[i].GetProperty("r").GetInt32(), px[i].GetProperty("g").GetInt32(), px[i].GetProperty("b").GetInt32() };
            bool near = Math.Abs(got[0] - want[i].R) < 45 && Math.Abs(got[1] - want[i].G) < 45 && Math.Abs(got[2] - want[i].B) < 45;
            Assert.IsTrue(near, $"point {i} is ({string.Join(",", got)}), the window was {want[i]} there: {probe}");
        }
    }

    static readonly (int, int, int) Red = (230, 40, 40), Green = (40, 200, 60), Blue = (40, 70, 230), White = (245, 245, 245);

    static void Plays(JsonElement p, double min, double max, int w, int h, int fps)
    {
        double secs = p.GetProperty("durationSec").GetDouble();
        long frames = p.GetProperty("frames").GetInt64();
        Assert.IsTrue(secs >= min && secs <= max, $"the video is {secs} s long; the recording ran {min:N1} to {max:N1} s: {p}");
        Assert.AreEqual(w, p.GetProperty("w").GetInt32(), "width: " + p);
        Assert.AreEqual(h, p.GetProperty("h").GetInt32(), "height: " + p);
        Assert.AreEqual(fps, p.GetProperty("fps").GetDouble(), 1, "frame rate: " + p);
        // every frame that belongs in its length is in it: the recorder repeats a picture rather than leave a hole
        Assert.AreEqual(secs * fps, frames, Math.Max(3, secs * fps * 0.06), $"{frames} frames in {secs} s at {fps} fps: {p}");
    }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr into, int size, out int got);

    /// The recorders THIS app started: its children whose command line asks for --record. Its ordinary sidecar (the same exe, started
    /// a moment after the app) and other tests' processes are never counted.
    static List<Process> Recorders(BarApp app)
    {
        var l = new List<Process>();
        var me = (IntPtr)app.Proc.Id;
        IntPtr m = Marshal.AllocHGlobal(65536);
        try {
            foreach (Process p in Process.GetProcessesByName("Mantle.Sidecar")) {
                try {
                    if (NtQueryInformationProcess(p.Handle, 0, m, 48, out _) != 0 || Marshal.ReadIntPtr(m, 40) != me) continue;       // its parent
                    if (NtQueryInformationProcess(p.Handle, 60, m, 65536, out _) != 0) continue;                                                       // its command line
                    string line = Marshal.PtrToStringUni(Marshal.ReadIntPtr(m, 8), (ushort)Marshal.ReadInt16(m) / 2);
                    if (line.TrimEnd().EndsWith("--record", StringComparison.Ordinal)) l.Add(p);
                } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }     // it has just ended
            }
        } finally { Marshal.FreeHGlobal(m); }
        return l;
    }

    /// The one recorder of this app. Two at once would be a fault of the app, not of the test.
    static Process Recorder(BarApp app)
    {
        List<Process> l = Recorders(app);
        Assert.AreEqual(1, l.Count, "recorders running for one recording: " + string.Join(", ", l.Select(p => p.Id)) + "\n" + Tail(app));
        return l[0];
    }

    [TestMethod]
    public void A_recording_starts_counts_stops_and_the_saved_file_plays()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec", si);
        Assert.AreEqual(0, Recorders(app).Count, "a recorder runs before anything is recorded");
        Assert.IsNull(Win(app, ControlTitle), "the control exists before anything is recorded");

        Second(app, "--test-surface=show:screenrec");
        Running(app);
        var sw = Stopwatch.StartNew();
        Recorder(app);
        // top centre of the screen
        var pill = El(app, "rec.stop")!.BoundingRectangle;
        var mon = Win32.MonitorRect(app.Hwnd);
        Assert.IsTrue(pill.Top >= mon.Top && pill.Bottom < mon.Top + (mon.Bottom - mon.Top) / 5 && Math.Abs((pill.Left + pill.Right) / 2 - (mon.Left + mon.Right) / 2) < 140, "the control is not at the top centre: " + pill);
        Host.LogContains(() => AppLog.Of(app), "the control is left out of captures");
        string c1 = Name(app, "rec.clock");
        Assert.IsTrue(Host.Until(() => Name(app, "rec.clock") is var c && Counting(c) && c != c1, 3000, 40), "the clock stands still at " + c1);
        Thread.Sleep(Math.Max(0, 3500 - (int)sw.ElapsedMilliseconds));

        var stop = El(app, "rec.stop");
        Assert.IsNotNull(stop, "no Stop on the control");
        Click(stop!);
        double ran = sw.Elapsed.TotalSeconds;
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), $"no saved card; it says \"{Name(app, "rec.title")}: {Name(app, "rec.detail")}\"\n{Tail(app)}");
        string file = Saved();
        Assert.AreEqual(Path.GetFileName(file), Name(app, "rec.name"), "the card names another file");
        StringAssert.Matches(Path.GetFileName(file), new System.Text.RegularExpressions.Regex(@"^Recording \d{4}-\d\d-\d\d \d{6}\.mp4$"), "the file's name");
        Assert.IsTrue(Host.Until(() => Recorders(app).Count == 0, 5000), "the recorder is still running after its file was saved");

        var p = Probe(file);
        Plays(p, ran - 1.0, ran + 1.5, W, H, 30);
        Colours(p, Red, Green, Blue, White);

        // the card's buttons (a --test run only says what it would open)
        Click(El(app, "rec.copy")!);
        Assert.IsTrue(Host.Until(() => Name(app, "rec.status").StartsWith("Copied", StringComparison.Ordinal), 3000), "Copy says: " + Name(app, "rec.status"));
        Click(El(app, "rec.folder")!);
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("TESTREC folder"), 3000), "Show in folder did nothing:\n" + Tail(app));
        Assert.IsTrue(Host.Until(() => Win(app, ControlTitle) == null, 3000), "the card stayed after Show in folder");
        Assert.IsFalse(app.Proc.HasExited, "the app exited during the test");
    }

    /// The PC's sound. A machine with no sound device records without it and says so; then this test proves only that.
    [TestMethod]
    public void The_pcs_sound_is_in_the_file_or_the_reason_it_is_not_is_said()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-sound", si);
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Thread.Sleep(2500);
        Second(app, "--test-surface=hide:screenrec");
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title").Length > 0, 20000), "no card:\n" + Tail(app));
        var p = Probe(Saved());
        string line = AppLog.Of(app).Split('\n').LastOrDefault(l => l.Contains("sound", StringComparison.OrdinalIgnoreCase) || l.Contains("audio", StringComparison.OrdinalIgnoreCase)) ?? "";
        if (!p.GetProperty("audio").GetBoolean()) {
            Assert.AreNotEqual("", Name(app, "rec.note"), "no sound in the file, and the card does not say so: " + line);
            Assert.Inconclusive($"no sound could be recorded on this machine, so sound in the file is not proven. The card said \"{Name(app, "rec.note")}\"; the log: {line}");
        }
        Assert.AreEqual("AAC", p.GetProperty("audioFormat").GetString());
        Assert.AreEqual(p.GetProperty("durationSec").GetDouble(), p.GetProperty("audioEndSec").GetDouble(), 0.4, "sound and picture end apart: " + p);
    }

    [TestMethod]
    public void The_recorded_window_closes_and_what_was_recorded_is_saved()
    {
        var si = Stand();
        using var app = Launch("uitest-rec-closes", si);
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Thread.Sleep(2000);
        si.Dispose();
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title").Length > 0, 20000), "no card after the window closed:\n" + Tail(app));
        Assert.AreEqual("Recording saved", Name(app, "rec.title"), Name(app, "rec.detail"));
        // a second line may say why there is no sound (the cloud machine has no sound device)
        Assert.AreEqual("Stopped because the window closed", Name(app, "rec.note").Split('\n')[0].Trim(), "the card does not say why it stopped");
        var p = Probe(Saved());
        Plays(p, 1.0, 5.5, W, H, 30);
        Colours(p, Red, Green, Blue, White);
    }

    /// Mantle is killed mid-recording: the recorder is not in Mantle's kill-on-close job, so it ends the file itself.
    [TestMethod]
    public void Mantle_dies_while_recording_and_the_file_still_plays()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-dies", si);
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Recorder(app);
        Thread.Sleep(2500);
        Host.Kill(app.Proc);
        Assert.IsTrue(Host.Until(() => Directory.GetFiles(SaveDir, "*.mp4").Length == 1 && Directory.GetFiles(SaveDir, "*.part").Length == 0, 15000),
            "the recorder did not finish the file: " + string.Join(", ", Directory.GetFiles(SaveDir).Select(Path.GetFileName)));
        Assert.IsTrue(Host.Until(() => Recorders(app).Count == 0, 5000), "the recorder outlived its file");
        var p = Probe(Saved());
        Plays(p, 1.5, 6.5, W, H, 30);
        Colours(p, Red, Green, Blue, White);
    }

    /// The recorder itself is killed: what it left cannot be played, and the card says so instead of nothing.
    [TestMethod]
    public void The_recorder_dies_and_the_card_says_nothing_was_saved()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-crash", si);
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Recorder(app).Kill();
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title").Length > 0, 10000), "no card after the recorder died:\n" + Tail(app));
        Assert.AreEqual("Recording not saved", Name(app, "rec.title"));
        Assert.AreNotEqual("", Name(app, "rec.detail"), "the card gives no reason");
        Assert.AreEqual(0, Directory.GetFiles(SaveDir, "*.mp4").Length);
        Assert.IsNull(El(app, "rec.open"), "Open is offered for a file that is not there");
        Console.WriteLine("the card: " + Name(app, "rec.detail"));
    }

    /// Win+Shift+S's overlay when a person can see it (a parked one is hidden or cloaked).
    static AutomationElement? Overlay(BarApp app)
    {
        foreach (var h in Win32.WindowsOf(app.Proc.Id, ShotApp.Title)) if (!ShotApp.Cloaked(h)) return Host.Uia.FromHandle(h);
        return null;
    }

    /// The overlay is up with Record on, and has the keyboard the way a person gives it: a click, which picks nothing.
    static AutomationElement OverlayWithRecord(BarApp app, string when)
    {
        Assert.IsTrue(Host.Until(() => Overlay(app) != null, 15000), $"no overlay {when}:\n{Tail(app)}");
        var w = Overlay(app)!;
        Assert.IsTrue(Host.Until(() => ShotApp.El(w, "shot.hint").Name == "Drag an area to record \u00B7 Esc to cancel", 3000), $"{when} the overlay says \"{ShotApp.El(w, "shot.hint").Name}\"");
        ShotApp.MoveTo(new Point(900, 700));
        Mouse.Click(new Point(900, 700));
        Thread.Sleep(150);
        return w;
    }

    /// Drag a 320 x 240 area over the stand-in and let go; before that the overlay says how big it is.
    static void DragArea(AutomationElement w, StandIn si, string shot)
    {
        var a = new Point(si.At.X + 100, si.At.Y + 60);
        ShotApp.MoveTo(a);
        Mouse.Down(MouseButton.Left);
        ShotApp.MoveTo(new Point(a.X + 320, a.Y + 240));
        Thread.Sleep(200);
        string size = ShotApp.El(w, "shot.size").Name;
        Host.Screenshot(shot);
        Mouse.Up(MouseButton.Left);
        StringAssert.Contains(size, "320", "the overlay does not say how big the area is");
    }

    /// Asked for with nothing picked (the clips panel), recording has no picker of its own: Win+Shift+S's overlay opens with Record on.
    [TestMethod]
    public void Asked_for_with_nothing_picked_the_screenshot_overlay_picks_the_area_and_that_is_what_the_file_holds()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-pick", si, "dark", ("MANTLE_REC_TEST_ASK", "pick"));
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("the capture overlay is up"), 15000), "the capture overlay was never made:\n" + Tail(app));
        Second(app, "--test-surface=show:screenrec");
        OverlayWithRecord(app, "the first time");

        // Esc: gone, and nothing is recorded
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => Overlay(app) == null, 3000), "Esc did not close the overlay");
        Thread.Sleep(800);
        Assert.IsNull(Win(app, ControlTitle), "a cancelled pick showed something");

        Second(app, "--test-surface=show:screenrec");
        DragArea(OverlayWithRecord(app, "the second time"), si, "screenrec-area-dark");

        Running(app);
        Assert.IsNull(Overlay(app), "the overlay is still up while the recording runs");
        Thread.Sleep(2200);
        Click(El(app, "rec.stop")!);
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), $"\"{Name(app, "rec.title")}: {Name(app, "rec.detail")}\"\n{Tail(app)}");
        // a --test run records an area of that size in the middle of the stand-in, so all four colours are in it
        var p = Probe(Saved(), "0.1,0.1;0.9,0.1;0.1,0.9;0.9,0.9");
        Plays(p, 1.2, 5, 320, 240, 30);
        Colours(p, Red, Green, Blue, White);
    }

    /// Win+Shift+S, Record, an area, the pill, Win+Shift+S again, the saved card: one thing from the first press to the file.
    [TestMethod]
    public void Win_Shift_S_records_the_dragged_area_once_the_overlay_is_gone_and_stops_it_again()
    {
        using var si = Stand();
        using var shot = new ShotApp("uitest-rec-chord", env: new Dictionary<string, string> { ["MANTLE_SIDECAR_EXE"] = Sidecar, ["MANTLE_REC_TEST_STANDIN"] = si.Env });
        var app = shot.App;
        Assert.IsTrue(Host.Until(() => shot.Log.Contains("screenrec: ready"), 15000), "screen recording did not start up:\n" + Tail(app));
        var w = shot.Open();
        shot.ClickAway(900, 700);
        Assert.AreEqual("Record instead of a screenshot (V)", ShotApp.El(w, "shot.record").HelpText, "Record is not on offer");
        Keyboard.Type(VirtualKeyShort.KEY_V);
        DragArea(OverlayWithRecord(app, "after V"), si, "screenrec-chord-dark");

        Running(app);
        shot.Gone("a recording runs");
        // what a person sees is what is recorded: the first frame is taken after the overlay has left the screen
        int gone = shot.Log.IndexOf("the overlay was off the screen after", StringComparison.Ordinal), first = shot.Log.IndexOf("ms after the ask", StringComparison.Ordinal);
        Assert.IsTrue(gone >= 0 && first > gone, $"the overlay left at {gone} and the recording began at {first} in the log:\n{shot.Tail()}");
        Assert.AreEqual(0, Directory.GetFiles(shot.Out).Length, "Record also saved a screenshot");
        Thread.Sleep(2200);

        shot.Chord();
        shot.Says("stopped the screen recording", "the second press");
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), $"\"{Name(app, "rec.title")}: {Name(app, "rec.detail")}\"\n{Tail(app)}");
        Assert.AreEqual(IntPtr.Zero, shot.Shown(), "the press that stops a recording also opened the overlay");
        Host.Screenshot("screenrec-chord-saved-dark");
        var p = Probe(Saved(), "0.1,0.1;0.9,0.1;0.1,0.9;0.9,0.9");
        Plays(p, 1.2, 8, 320, 240, 30);
        Colours(p, Red, Green, Blue, White);

        // and the press after that is a screenshot again
        w = shot.Open();
        shot.ClickAway(900, 700);
        Assert.AreEqual(FlaUI.Core.Definitions.ToggleState.Off, ShotApp.El(w, "shot.record").Patterns.Toggle.Pattern.ToggleState.Value, "Record is still on in the next capture");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        shot.Gone("Esc");
    }

    /// REC-077: a Stop that did not work is said in the control, under the clock, and the recording and its Stop go on.
    [TestMethod]
    public void A_Stop_that_is_refused_says_why_in_the_control_and_the_next_one_saves()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-refused", si, "dark", ("MANTLE_REC_TEST_STOPWHY", "the recorder is busy"));
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Assert.IsNull(El(app, "rec.why"), "the control gives a reason before anything went wrong");
        int low = El(app, "rec.stop")!.BoundingRectangle.Bottom;
        Click(El(app, "rec.stop")!);
        Assert.IsTrue(Host.Until(() => Name(app, "rec.why") == "Not stopped: the recorder is busy", 5000), $"the control says \"{Name(app, "rec.why")}\"\n{Tail(app)}");
        var said = El(app, "rec.why")!.BoundingRectangle;
        Assert.IsTrue(said.Top >= low - 2 && said.Height > 8, $"the reason is at {said}, Stop ends at {low}");
        IntPtr h = Win32.WindowsOf(app.Proc.Id, ControlTitle).Single(Win32.IsWindowVisible);
        Assert.IsTrue(Host.Until(() => Screenshot.ShotApp.At(said.X + said.Width / 2, said.Y + said.Height / 2) == h, 3000), "the reason is outside the control's shape, so nobody sees it");
        var stop = El(app, "rec.stop")!;
        Assert.IsTrue(stop.IsEnabled, "Stop cannot be pressed again");
        Assert.AreEqual("Stop recording (Win+Shift+S)", stop.HelpText);
        string was = Name(app, "rec.clock");
        Assert.IsTrue(Host.Until(() => Counting(Name(app, "rec.clock")) && Name(app, "rec.clock") != was, 5000), "the clock stands still, and the recording runs on");

        Click(El(app, "rec.stop")!);
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), $"\"{Name(app, "rec.title")}: {Name(app, "rec.detail")}\"\n{Tail(app)}");
        Assert.IsNull(El(app, "rec.why"), "the saved card still says why the first Stop did not work");
    }

    /// The control as a person sees it, in both themes. It is left out of every capture, so this run alone leaves that off.
    [TestMethod]
    public void Pictures_of_the_control_and_the_card_in_both_themes()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-look", si, "dark", ("MANTLE_REC_TEST_SHOW", "1"));
        foreach (string theme in new[] { "dark", "light" }) {
            Second(app, "--test-theme=" + theme);
            Second(app, "--test-surface=show:screenrec");
            Running(app);
            Thread.Sleep(1500);
            var r = El(app, "rec.clock")!.BoundingRectangle;
            double lum = Host.Luminance(new Rectangle(r.Left, r.Top - 5, r.Width, 3));
            Assert.IsTrue(theme == "dark" ? lum < 90 : lum > 170, $"the {theme} control's face reads {lum:N0}");
            Host.Screenshot("screenrec-pill-" + theme);
            Click(El(app, "rec.stop")!);
            Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), Tail(app));
            Thread.Sleep(700);
            Host.Screenshot("screenrec-card-" + theme);
            Click(El(app, "rec.close")!);
            Assert.IsTrue(Host.Until(() => Win(app, ControlTitle) == null, 3000), "the X did not close the card");
        }
    }

    /// REC-077 (the tooltips), REC-079 to REC-083, REC-085, REC-089, REC-094 (the X).
    [TestMethod]
    public void The_control_takes_only_its_own_clicks_never_the_keyboard_and_grows_into_the_card_in_place()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-window", si);
        IntPtr had = Win32.GetForegroundWindow();
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        IntPtr h = Win32.WindowsOf(app.Proc.Id, ControlTitle).Single(Win32.IsWindowVisible);
        double k = Win32.GetDpiForWindow(h) / 96.0;
        Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "the control took the keyboard");
        long ex = GetWindowLongPtrW(h, -20).ToInt64();
        Assert.AreEqual(0x08000088L, ex & 0x08000088L, $"never active, no taskbar button, on top: its style is 0x{ex:X}");
        Assert.AreEqual(0x11u, Screenshot.ShotApp.Protection(h), "Windows leaves the control out of captures");

        var stop = El(app, "rec.stop")!.BoundingRectangle;
        var mon = Win32.MonitorRect(app.Hwnd);
        int mid = (mon.Left + mon.Right) / 2, y = stop.Top + stop.Height / 2;
        int L = mid, R = mid, T = y, B = y;   // the shape, by whose window each place is
        bool Ours(int x, int at) => Screenshot.ShotApp.At(x, at) == h;
        Assert.IsTrue(Ours(mid, y), "the middle of the control is not its window");
        while (L > mid - 400 && Ours(L - 1, y)) L--;
        while (R < mid + 400 && Ours(R + 1, y)) R++;
        while (T > mon.Top && Ours(mid, T - 1)) T--;
        while (B < y + 400 && Ours(mid, B + 1)) B++;
        Assert.AreEqual(40 * k, B - T + 1, 2, "the control's height");
        Assert.AreEqual(mid, (L + R) / 2.0, 2, "the control is not in the middle of the screen");
        Assert.IsTrue(R - L + 1 >= 160 * k && R - L + 1 < 300 * k, $"the control takes clicks over {(R - L + 1) / k:N0} px of width: more, or less, than it shows");
        Assert.IsFalse(Ours(L + 2, T + 1), "the control's ends are not round: its corner takes a click");

        Assert.AreEqual("Stop recording (Win+Shift+S)", El(app, "rec.stop")!.HelpText);
        Click(El(app, "rec.stop")!);
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), Tail(app));
        Assert.AreEqual(h, Win32.WindowsOf(app.Proc.Id, ControlTitle).Single(Win32.IsWindowVisible), "the card is another window than the control");
        Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "the card took the keyboard");
        Assert.AreEqual(0x11u, Screenshot.ShotApp.Protection(h), "Windows leaves the card out of captures");
        Assert.IsTrue(Host.Until(() => Ours(mid, T + (int)(60 * k)), 3000), "the card is not where the control was");
        foreach (var (id, tip) in new[] { ("rec.open", "Open the recording"), ("rec.copy", "Copy the video file, to paste into Discord or a chat"), ("rec.folder", "Show the recording in its folder"), ("rec.close", "Close") })
            Assert.AreEqual(tip, El(app, id)!.HelpText, id);
        uint clip = GetClipboardSequenceNumber();   // a --test run says what it would copy and leaves the user's clipboard alone
        Click(El(app, "rec.copy")!);
        Assert.IsTrue(Host.Until(() => Name(app, "rec.status").StartsWith("Copied", StringComparison.Ordinal), 5000), "Copy said nothing");
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("TESTREC copy " + Path.GetFileName(Saved())), 3000), "the card says Copied and the saved file was not what it copied:\n" + Tail(app));
        Assert.AreEqual(clip, GetClipboardSequenceNumber(), "a test run wrote to the clipboard");
        Assert.IsNotNull(El(app, "rec.open"), "the card went when Copy was pressed");
        Click(El(app, "rec.close")!);
        Assert.IsTrue(Host.Until(() => Win(app, ControlTitle) == null, 3000), "the X did not close the card");
        Assert.IsFalse(Ours(mid, y), "a closed card still takes the clicks where it was");
    }

    /// With Mantle's own bar in front a press on the control or the card does its work and the bar keeps the front (NeverFront.cs).
    [TestMethod]
    public void A_press_on_the_control_and_the_card_leaves_the_front_with_the_bar()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-front", si);
        using var guard = new ForegroundGuard("uitest-rec-front", app.Proc.Id);
        void Pressed(string id, string what, Func<bool> did)
        {
            guard.Require(Win32.GetForegroundWindow() == app.Hwnd, what + " took the front by being shown");
            Click(El(app, id)!);
            Assert.IsTrue(Host.Until(did, 20000), what + ": the press did nothing\n" + Tail(app));
            Host.Until(() => Win32.GetForegroundWindow() == app.Hwnd, 2000);
            Thread.Sleep(400);   // and it is still there a moment later
            guard.Require(Win32.GetForegroundWindow() == app.Hwnd, what + ": the press left something else in front\n" + Tail(app));
        }
        guard.Front(app.Hwnd, "Mantle's bar was not given the front");
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Pressed("rec.stop", "the recording control", () => Name(app, "rec.title") == "Recording saved");
        Thread.Sleep(700);   // the card has grown to its size
        Pressed("rec.copy", "the recording card", () => Name(app, "rec.status").StartsWith("Copied", StringComparison.Ordinal));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfoW(uint what, uint p, out int on, uint how);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

    /// REC-076 and REC-098 (the dot), REC-087, REC-092, REC-096: a card with bad news is amber and has no buttons; a new recording takes its place at once.
    [TestMethod]
    public void A_failed_card_is_amber_without_buttons_and_a_new_recording_takes_its_place()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-amber", si, "dark", ("MANTLE_REC_TEST_SHOW", "1"));
        static int Warm(byte[] p)
        {
            int n = 0;
            for (int i = 0; i + 3 < p.Length; i += 4) if (p[i + 2] > 150 && p[i + 2] > p[i] + 60) n++;
            return n;
        }
        // the round mark at the card's top left: the pixels in the warning's colour. Counted, not averaged: the mark is a
        // thin line on a faint disc, so over its whole box the average is the glass behind it whatever the line's colour
        int Mark()
        {
            var t = El(app, "rec.title")!.BoundingRectangle;
            int s = Math.Max(1, t.Height / 18);
            return Warm(Win32.Grab(t.X - 48 * s, t.Y, 36 * s, 36 * s));
        }
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        // the dot left of the clock: red, dimming with the seconds, or still where Windows' animation effects are off
        var c = El(app, "rec.clock")!.BoundingRectangle;
        double k = Win32.GetDpiForWindow(app.Hwnd) / 96.0;
        int lo = int.MaxValue, hi = int.MinValue;
        for (int i = 0; i < 22; i++, Thread.Sleep(100))
        {
            var q = Win32.Grab(c.X - (int)(14.5 * k), c.Y + c.Height / 2 - 1, 2, 2);
            int red = q[2] - q[0];
            lo = Math.Min(lo, red); hi = Math.Max(hi, red);
        }
        Assert.IsTrue(hi > 60, $"the dot is not red: red over blue {lo} to {hi}");
        bool moves = !SystemParametersInfoW(0x1042, 0, out int on, 0) || on != 0;   // SPI_GETCLIENTAREAANIMATION
        Assert.AreEqual(moves, hi - lo > 25, $"animation effects are {(moves ? "on" : "off")} and the dot went from {lo} to {hi}");
        Recorder(app).Kill();
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording not saved", 10000), "no card after the recorder died:\n" + Tail(app));
        Thread.Sleep(500);   // the card has grown to its size
        var bad = Mark();
        Host.Screenshot("screenrec-card-failed");
        Assert.IsTrue(bad >= 20, $"the failed card's mark is not in the warning's colour ({bad} such pixels)");
        foreach (var id in new[] { "rec.open", "rec.copy", "rec.folder" }) Assert.IsNull(El(app, id), id + " is offered for a file that is not there");
        var d = El(app, "rec.detail")!.BoundingRectangle;
        Assert.IsTrue(d.Width <= 342 * Win32.GetDpiForWindow(app.Hwnd) / 96.0, $"the reason is {d.Width} px wide");

        Second(app, "--test-surface=show:screenrec");
        Assert.IsTrue(Host.Until(() => Counting(Name(app, "rec.clock")), 15000), "no control in the old card's place:\n" + Tail(app));
        Assert.AreEqual("", Name(app, "rec.title"), "the old card is still there with the control");
        Thread.Sleep(1200);
        Assert.IsTrue(Counting(Name(app, "rec.clock")), "the old card's closing took the control with it");
        si.Dispose();
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), Tail(app));
        Thread.Sleep(500);
        var good = Mark();
        Assert.IsTrue(good * 4 < bad, $"a saved card's mark is in the warning's colour too: {good} such pixels, a failed one's has {bad}");
        var n = El(app, "rec.note")!.BoundingRectangle;
        int warm = Warm(Win32.Grab(n.X, n.Y, n.Width, n.Height));
        Assert.IsTrue(warm > 40, $"why it stopped is not in the warning's colour ({warm} such pixels)");
    }

    /// The recorder by itself (Mantle.Sidecar.exe --record), its settings as its first line. `test` lets it record the stand-in and nothing else.
    static Role Record(StandIn si, string file, object more)
    {
        var spec = new Dictionary<string, object?> { ["mode"] = "window", ["hwnd"] = si.Hwnd.ToString(), ["fps"] = 30, ["audio"] = false, ["mic"] = false, ["out"] = Path.Combine(SaveDir, file), ["maxSecs"] = 2, ["minFreeMb"] = 256, ["test"] = true, ["allowPid"] = si.Pid };
        foreach (var p in more.GetType().GetProperties()) spec[p.Name] = p.GetValue(more);
        var r = new Role("--record");
        r.Say(JsonSerializer.Serialize(spec));
        return r;
    }

    /// REC-035, REC-036, REC-038, REC-065: each is refused before a picture is taken, in words, and leaves no file.
    [TestMethod]
    public void The_recorder_says_why_it_will_not_start_and_leaves_no_file()
    {
        using var si = Stand();
        void No(string want, object more)
        {
            using var r = Record(si, "no.mp4", more);
            StringAssert.StartsWith(r.Event("error", 15000).GetProperty("error").GetString(), want);
            Assert.IsTrue(r.P.WaitForExit(5000), "the recorder stays after it refused: " + want);
            Assert.AreEqual(0, Directory.Exists(SaveDir) ? Directory.GetFiles(SaveDir).Length : 0, "a file was left after: " + want);
        }
        No("there is not enough free disk space to record (", new { minFreeMb = 2000000000 });
        No("there is no screen at that point", new { mode = "monitor", test = false, x = 90000, y = 90000 });
        No("that window has closed", new { hwnd = "1" });
        ShowWindow(new IntPtr(si.Hwnd), 6);   // SW_MINIMIZE
        No("that window is minimized; restore it first", new { });
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);

    /// REC-012, REC-013, REC-021, REC-030, REC-031, REC-033, REC-066: the length is the recorder's own limit, 2 s here and 4 hours in the app.
    [TestMethod]
    public void The_recorder_stops_at_its_limit_follows_a_window_that_moves_or_grows_and_never_writes_over_a_file()
    {
        using var si = Stand();
        Directory.CreateDirectory(SaveDir);
        string old = Path.Combine(SaveDir, "clip.mp4");
        File.WriteAllText(old, "someone's older clip");
        JsonElement Made(string name, object more, Action whileIt)
        {
            using var r = Record(si, "clip.mp4", more);
            r.Event("started", 30000);
            whileIt();
            var done = r.Event("done", 20000);
            Assert.AreEqual("it reached the 2-second limit", done.GetProperty("why").GetString());
            Assert.AreEqual(name, done.GetProperty("name").GetString(), "the file's name when it is taken");
            return Probe(Path.Combine(SaveDir, name));
        }
        var h = new IntPtr(si.Hwnd);
        var p = Made("clip (2).mp4", new { fps = 60 }, () => SetWindowPos(h, IntPtr.Zero, 380, 300, 0, 0, 0x15));   // moved, same size
        Plays(p, 1.8, 2.6, W, H, 60);
        Colours(p, Red, Green, Blue, White);
        SetWindowPos(h, IntPtr.Zero, 0, 0, W - 1, H - 1, 0x16);   // odd sides: the video's are the even ones below them
        File.WriteAllText(old + ".part", "half of an older recording");
        p = Made("clip (3).mp4", new { }, () => { Thread.Sleep(500); SetWindowPos(h, IntPtr.Zero, 0, 0, W + 160, H + 120, 0x16); });
        Plays(p, 1.8, 2.6, W - 2, H - 2, 30);
        Assert.AreEqual("someone's older clip", File.ReadAllText(old), "the older file was written over");
        Assert.AreEqual("half of an older recording", File.ReadAllText(old + ".part"), "another recording's unfinished file was written over");
        Assert.AreEqual(1, Directory.GetFiles(SaveDir, "*.part").Length, "a half-written file was left behind");
    }

    /// What it costs: processor time of the recorder and of the app while recording, printed for the lane's notes.
    [TestMethod]
    public void What_a_recording_costs_is_measured()
    {
        using var si = Stand();
        using var app = Launch("uitest-rec-cost", si);
        Thread.Sleep(3000);
        double App(Process p) { p.Refresh(); return p.TotalProcessorTime.TotalMilliseconds; }
        double i0 = App(app.Proc);
        Thread.Sleep(4000);
        double idleMs = (App(app.Proc) - i0) / 4;
        Second(app, "--test-surface=show:screenrec");
        Running(app);
        Thread.Sleep(1500);
        Process rec = Recorder(app);
        double a0 = App(app.Proc), r0 = App(rec);
        var sw = Stopwatch.StartNew();
        Thread.Sleep(6000);
        double s = sw.Elapsed.TotalSeconds, am = (App(app.Proc) - a0) / s, rm = (App(rec) - r0) / s;
        rec.Refresh();
        string line = $"RECCOST {W}x{H} 30 fps: recorder {rm:N0} ms of one core per s, {rec.PrivateMemorySize64 / 1048576} MB private; app {am:N0} ms per s while recording, {idleMs:N0} idle; {Environment.ProcessorCount} cores; "
            + (AppLog.Of(app).Split('\n').LastOrDefault(l => l.Contains("encoder", StringComparison.OrdinalIgnoreCase)) ?? "encoder not named").Trim();
        Console.WriteLine(line);
        File.WriteAllText(Path.Combine(Host.OutDir, "screenrec-cost.txt"), line);
        Second(app, "--test-surface=hide:screenrec");
        Assert.IsTrue(Host.Until(() => Name(app, "rec.title") == "Recording saved", 20000), Tail(app));
        Assert.IsTrue(am < 250, "the app itself works too hard while recording: " + line);
    }
}
