using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Snap;

/// <summary>
/// Mantle's window snapping on the screen: the Win+Z picker, Snap Assist and the notice. A --test run holds no keyboard
/// shortcut, so each test names its own windows and the chord in the file MANTLE_TEST_SNAP names; the app hands them to
/// snap.lab, which can move, offer or focus no other window (SNAP-109). From there on everything is real: the panel, the
/// keys typed at it, the clicks, and the sidecar's move of the test's window.
/// <para>The sidecar of a test run is passive: it moves a window only when Mantle itself started that window's process, and
/// gives the keyboard to none. So a window that is to be moved is a stand-in the app starts for the test (Run.Start,
/// SnapStandIns in Core), and where the keyboard would go back to a window the test checks that Core asked for it, was
/// refused in plain words, and that the panel nobody sees does not keep it. That the window then really has the keyboard
/// is not provable here.</para>
/// <para>Contract: a top-level window titled "Mantle snap", on a monitor only while a panel is up; ids snap.picker with
/// snap.zone.&lt;layout&gt;.&lt;n&gt;, snap.assist with snap.list and snap.tile.&lt;n&gt;, snap.foot, snap.notice. The real chord, a second
/// monitor and a window running as administrator are not provable here.</para>
/// </summary>
[TestClass]
public class SnapSurfaceTests
{
    const string Title = "Mantle snap", Chord = "Win+Z";

    /// A window the app under test started for the test: it ends with the app, and with the test run.
    sealed record StandIn(System.Diagnostics.Process Proc, IntPtr Hwnd, string Title);

    /// One app run with its script file.
    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _script;
        readonly JsonArray _windows;
        readonly List<StandIn> _started = new();
        readonly string _kit;
        int _n;

        /// <param name="mine">windows the test made itself: they can be asked about, but the sidecar will not move them.</param>
        public Run(string profile, string theme, params Host.Fixture[] mine)
        {
            _windows = new JsonArray(mine.Select(f => (JsonNode)Id(f.Hwnd)).ToArray());
            _kit = Path.Combine(Path.GetTempPath(), "mantle-snap-fixture", Guid.NewGuid().ToString("N")[..8]);
            string old = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-uitest-snap-" + profile);   // an earlier run's lines prove nothing
            foreach (var f in Directory.Exists(old) ? Directory.GetFiles(old, "*log*") : Array.Empty<string>()) try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            _script = Path.Combine(Path.GetTempPath(), "mantle-snap-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
            App = BarApp.Launch("uitest-snap-" + profile, theme, env: new Dictionary<string, string> { ["MANTLE_TEST_SNAP"] = _script });
            Host.LogContains(Log, "the snap feature was told", "the snap window was never made", 30000);
        }

        public string Log()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
            var all = new System.Text.StringBuilder();
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*log*") : Array.Empty<string>())
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
            return all.ToString();
        }

        public string Tail() { var l = Log(); return l.Length > 2500 ? l[^2500..] : l; }

        /// Has the app start a window of the test's own, from a copy of the UI fixture in the one folder it may start one from.
        public StandIn Start(string title, int x, int y, string exe = Host.Fixture.Native)
        {
            if (!Directory.Exists(_kit))
            {
                Directory.CreateDirectory(_kit);
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(Host.Fixture.NativePath(Host.Fixture.NativeB))!, "Mantle.UiFixture*")) File.Copy(f, Path.Combine(_kit, Path.GetFileName(f)));
            }
            var got = Ask(new JsonObject { ["start"] = new JsonObject { ["exe"] = Path.Combine(_kit, exe), ["title"] = title, ["x"] = x, ["y"] = y } }, "the app did not start a window for the test", 25000);
            var one = new StandIn(Host.Track(System.Diagnostics.Process.GetProcessById((int)got["pid"]!)), new IntPtr((long)got["hwnd"]!), title);
            _started.Add(one);
            _windows.Add((JsonNode)Id(one.Hwnd));
            Assert.AreEqual(title, Win32.Title(one.Hwnd), "the window the app started");
            Thread.Sleep(250);   // its own coming to the front is over before a panel is up
            return one;
        }

        /// Presses a chord for one of the test's windows (null chord = only asks) and returns what is open after it.
        public JsonObject Press(IntPtr? target, string? chord) =>
            Ask(new JsonObject { ["windows"] = _windows.DeepClone(), ["target"] = target is { } t ? Id(t) : null, ["chord"] = chord }, "the app did not take the chord", 15000);

        JsonObject Ask(JsonObject o, string bad, int ms)
        {
            o["n"] = ++_n;
            string text = o.ToJsonString();
            string ans = _script + ".out", tmp = _script + ".tmp";
            File.Delete(ans);
            File.WriteAllText(tmp, text);
            File.Move(tmp, _script, true);
            JsonObject? got = null;
            Host.Until(() =>
            {
                try { got = File.Exists(ans) ? JsonNode.Parse(File.ReadAllText(ans)) as JsonObject : null; }
                catch (Exception e) when (e is IOException or JsonException) { got = null; }
                return got != null && (bool?)got["ok"] == true;
            }, ms, 40);
            Assert.IsTrue(got != null && (bool?)got["ok"] == true, bad + ": " + (got?.ToJsonString() ?? "no answer") + "\n" + Tail());
            return got!;
        }

        /// The snap window while it is on the bar's monitor, else zero.
        public IntPtr Shown()
        {
            var mon = Win32.MonitorRect(App.Hwnd);
            foreach (var h in Win32.WindowsOf(App.Proc.Id, Title))
            {
                var r = Host.Uia.FromHandle(h).BoundingRectangle;
                if (r.Width > 0 && r.Right > mon.Left && r.Left < mon.Right && r.Bottom > mon.Top && r.Top < mon.Bottom) return h;
            }
            return IntPtr.Zero;
        }

        /// The face with this id, once it is on the screen.
        public AutomationElement Up(string id, string what)
        {
            AutomationElement? face = null;
            Host.Until(() => Shown() is var h && h != IntPtr.Zero && (face = Part(Host.Uia.FromHandle(h), id)) is { IsOffscreen: false }, 6000, 30);
            Assert.IsNotNull(face, $"{what}: {id} did not come on screen in 6 s\n" + Tail());
            return Host.Uia.FromHandle(Shown());
        }

        public void Gone(string what) => Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, 3000, 30), what + ": the snap window stayed on screen\n" + Tail());

        /// The panel has the keyboard, so what the test types can only go to it.
        public void HasKeys(string what) =>
            Assert.IsTrue(Host.Until(() => Shown() is var h && h != IntPtr.Zero && Win32.GetForegroundWindow() == h, 3000, 30), what + ": the panel did not get the keyboard\n" + Tail());

        /// Core asked for the keyboard for a window (nobody but the passive sidecar can say no here), took the refusal, and
        /// the panel that went does not keep the keyboard.
        public void AskedForKeys(string after, IntPtr panel)
        {
            string said = "could not give the focus back after " + after + ": refused: sidecar is passive (test mode)";
            Host.LogContains(Log, said, "the window was never to get the keyboard back", 3000);
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() != panel, 3000, 30), after + ": the closed panel kept the keyboard\n" + Tail());
        }

        public void Dispose()
        {
            App.Dispose();
            foreach (var s in _started) Host.Kill(s.Proc);
            Host.Until(() => { try { if (Directory.Exists(_kit)) Directory.Delete(_kit, true); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }, 3000, 100);
            try { File.WriteAllText(Path.Combine(Host.OutDir, $"snap-log-{App.Profile}.txt"), Log()); } catch (IOException) { }
            foreach (var f in new[] { _script, _script + ".out", _script + ".tmp" }) try { File.Delete(f); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------------ helpers

    [StructLayout(LayoutKind.Sequential)] struct R { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MI { public int cb; public R Mon, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr mon, ref MI mi);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetLong(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetLong(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out R r, int cb);

    static string Id(IntPtr h) => h.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);

    static Rectangle Work(IntPtr h)
    {
        var mi = new MI { cb = Marshal.SizeOf<MI>() };
        Assert.IsTrue(GetMonitorInfo(MonitorFromWindow(h, 2), ref mi), "the monitor of a test window");
        return Rectangle.FromLTRB(mi.Work.Left, mi.Work.Top, mi.Work.Right, mi.Work.Bottom);
    }

    /// The window as it is seen (without Windows' invisible resize edge).
    static Rectangle Seen(IntPtr h)
    {
        Assert.AreEqual(0, DwmGetWindowAttribute(h, 9, out R r, Marshal.SizeOf<R>()), "the frame of a test window");
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    /// The fixture fills a cell of its monitor's work area, given in parts of it (the gap between windows is let through).
    static void Fills(Run run, StandIn f, double x, double y, double w, double h, string what)
    {
        const int Slack = 40;
        Rectangle work = Work(f.Hwnd), at = default;
        var want = new Rectangle((int)(work.X + x * work.Width), (int)(work.Y + y * work.Height), (int)(w * work.Width), (int)(h * work.Height));
        bool Near(int a, int b) => Math.Abs(a - b) <= Slack;
        bool ok = Host.Until(() => { at = Seen(f.Hwnd); return Near(at.Left, want.Left) && Near(at.Top, want.Top) && Near(at.Right, want.Right) && Near(at.Bottom, want.Bottom); }, 4000, 50);
        Assert.IsTrue(ok, $"{what}: the window is at {at}, not near {want}\n" + run.Tail());
    }

    static AutomationElement? Part(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));

    static AutomationElement Need(AutomationElement w, string id)
    {
        var e = Host.Until(() => Part(w, id), 3000, 30);
        Assert.IsNotNull(e, id + " is not on the panel");
        return e!;
    }

    static bool Chosen(AutomationElement w, string id) => Part(w, id)?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;

    static void WaitChosen(Run run, AutomationElement w, string id, string what) =>
        Assert.IsTrue(Host.Until(() => Chosen(w, id), 2000, 30), $"{what}: {id} is not the chosen one\n" + run.Tail());

    static string Foot(AutomationElement w) => Part(w, "snap.foot")?.Name ?? "";

    static void Type(VirtualKeyShort k) { Keyboard.Type(k); Thread.Sleep(80); }

    static void Click(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    static List<string> Tiles(AutomationElement w)
    {
        var l = new List<string>();
        for (int i = 0; Part(w, "snap.tile." + i) is { } t; i++) l.Add(t.Name);
        return l;
    }

    static double Bright(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height));
        double s = 0;
        for (int i = 0; i < px.Length; i += 4) s += 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
        return s / (px.Length / 4);
    }

    // ------------------------------------------------------------ the picker

    void PickerPicture(string theme)
    {
        using var run = new Run("picker-" + theme, theme);
        var a = run.Start("Quarterly plan", 200, 160);
        Assert.AreEqual("picker", (string?)run.Press(a.Hwnd, Chord)["mode"], "Win+Z\n" + run.Tail());
        var w = run.Up("snap.picker", "Win+Z");
        run.HasKeys("Win+Z");
        Thread.Sleep(300);
        Host.Screenshot("snap-picker-" + theme);

        // SNAP-064, 067: five layouts, on the window's own monitor, reaching under its maximize button
        foreach (var (layout, zones) in new[] { ("halves", 2), ("thirds", 3), ("wide", 2), ("quarters", 4), ("columns", 4) })
        {
            for (int z = 0; z < zones; z++) Assert.IsNotNull(Part(w, $"snap.zone.{layout}.{z}"), $"the zone {layout} {z}");
            Assert.IsNull(Part(w, $"snap.zone.{layout}.{zones}"), $"{layout} has one zone too many");
        }
        Assert.AreEqual("Quarters, top-left quarter", Need(w, "snap.zone.quarters.0").Name, "a zone's name for a screen reader");
        Rectangle face = Need(w, "snap.picker").BoundingRectangle, frame = Seen(a.Hwnd), work = Work(a.Hwnd);
        Assert.IsTrue(work.Contains(face), $"the picker {face} is not inside the work area {work}");
        Assert.IsTrue(face.Right > frame.Right - 200 && face.Left < frame.Right && face.Top < frame.Top + 120, $"the picker {face} is not under the maximize button of the window at {frame}");
        WaitChosen(run, w, "snap.zone.halves.0", "as it opens");

        // the empty cell after the last layout: no zone and no words in it (the strip under the foot caught the foot's text)
        Rectangle last = Need(w, "snap.zone.columns.3").BoundingRectangle;
        double lum = Bright(Rectangle.FromLTRB(last.Right + 30, last.Top + last.Height / 3, face.Right - 24, last.Bottom - last.Height / 3));
        Assert.IsTrue(theme == "dark" ? lum < 110 : lum > 150, $"the {theme} picker's own ground has brightness {lum:0}");

        IntPtr panel = run.Shown();
        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        run.AskedForKeys("Esc", panel);
        Assert.AreEqual(frame, Seen(a.Hwnd), "Esc moved the window");
    }

    [TestMethod] public void Picker_opens_under_the_windows_maximize_button_and_Esc_gives_the_keyboard_back() => PickerPicture("dark");
    [TestMethod] public void Picker_in_light() => PickerPicture("light");

    [TestMethod]
    public void Digits_and_arrows_choose_a_zone_and_Enter_puts_the_window_there()
    {
        using var run = new Run("keys", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        run.Press(a.Hwnd, Chord);
        var w = run.Up("snap.picker", "Win+Z");
        run.HasKeys("Win+Z");

        Type(VirtualKeyShort.KEY_4);
        WaitChosen(run, w, "snap.zone.quarters.0", "4");
        Type(VirtualKeyShort.RIGHT);
        WaitChosen(run, w, "snap.zone.quarters.1", "Right");
        StringAssert.Contains(Foot(w), "top-right quarter", "the line at the foot says the zone");
        Type(VirtualKeyShort.UP);
        WaitChosen(run, w, "snap.zone.halves.1", "Up goes to the layout above, same place");
        Type(VirtualKeyShort.LEFT);
        WaitChosen(run, w, "snap.zone.halves.0", "Left");
        Type(VirtualKeyShort.KEY_2);
        Type(VirtualKeyShort.TAB);
        WaitChosen(run, w, "snap.zone.thirds.1", "2 then Tab");
        Assert.IsFalse(Chosen(w, "snap.zone.halves.0"), "two zones are chosen");

        Type(VirtualKeyShort.RETURN);
        Fills(run, a, 1 / 3.0, 0, 1 / 3.0, 1, "Enter on the middle third");
    }

    [TestMethod]
    public void A_click_on_a_zone_snaps_and_a_click_away_only_closes()
    {
        using var run = new Run("mouse", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        Rectangle before = Seen(a.Hwnd), work = Work(a.Hwnd);
        run.Press(a.Hwnd, Chord);
        run.Up("snap.picker", "Win+Z");
        run.HasKeys("Win+Z");
        Mouse.Click(new Point(work.Left + 30, work.Bottom - 120));
        run.Gone("a click away");
        Assert.AreEqual(before, Seen(a.Hwnd), "a click away moved the window");

        run.Press(a.Hwnd, Chord);
        run.Up("snap.picker", "Win+Z");
        run.Press(a.Hwnd, Chord);
        run.Gone("Win+Z again");

        run.Press(a.Hwnd, Chord);
        var w = run.Up("snap.picker", "Win+Z the third time");
        Click(Need(w, "snap.zone.halves.1"));
        Fills(run, a, 0.5, 0, 0.5, 1, "a click on the right half");
    }

    // ------------------------------------------------------------ Snap Assist

    void AssistFills(string theme)
    {
        // the test's own, not the app's, and not in the list: nothing here may touch it
        using var stranger = new Host.Fixture("Not in this test", 500, 380, exe: Host.Fixture.NativeB);
        using var run = new Run("assist-" + theme, theme);
        var a = run.Start("Quarterly plan", 60, 80);
        var b = run.Start("Team notes", 500, 80, Host.Fixture.NativeB);
        var c = run.Start("Photo library", 60, 380);
        ShowWindow(c.Hwnd, 6);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(c.Hwnd), 3000, 30), "the third window is minimized");
        Thread.Sleep(300);   // Windows has given the front to another window before a panel is up
        Rectangle strangerAt = Seen(stranger.Hwnd);

        run.Press(a.Hwnd, Chord);
        var w = run.Up("snap.picker", "Win+Z");
        run.HasKeys("Win+Z");
        Type(VirtualKeyShort.KEY_4);
        Type(VirtualKeyShort.RETURN);
        Fills(run, a, 0, 0, 0.5, 0.5, "the top-left quarter");

        w = run.Up("snap.assist", "after the first window");
        run.HasKeys("Snap Assist");
        var names = Tiles(w);
        CollectionAssert.AreEquivalent(new[] { b.Title, c.Title + ", minimized" }, names, "the other windows, and only the ones this test made\n" + run.Tail());
        Rectangle area = Need(w, "snap.assist").BoundingRectangle, work = Work(a.Hwnd);
        Assert.IsTrue(area.Left >= work.Left + work.Width / 2 - 40 && area.Bottom <= work.Top + work.Height / 2 + 40, $"Snap Assist {area} is not in the empty top-right quarter of {work}");
        int bi = names.IndexOf(b.Title);
        Host.LogContains(run.Log, "live pictures: ", "the pictures were never asked for", 4000);
        Thread.Sleep(600);
        Host.Screenshot("snap-assist-" + theme);
        var tile = Need(w, "snap.tile." + bi).BoundingRectangle;
        double lum = Bright(new Rectangle(tile.X + tile.Width / 4, tile.Y + tile.Height / 3, tile.Width / 2, tile.Height / 5));
        Assert.IsTrue(lum > 150, $"the tile does not show its (light) window: brightness {lum:0}\n" + run.Tail());

        WaitChosen(run, w, "snap.tile.0", "as it opens");
        Type(VirtualKeyShort.END);
        WaitChosen(run, w, "snap.tile.1", "End");
        Type(VirtualKeyShort.HOME);
        WaitChosen(run, w, "snap.tile.0", "Home");
        Click(Need(w, "snap.tile." + bi));
        Fills(run, b, 0.5, 0, 0.5, 0.5, "the window clicked, in the top-right quarter");

        // the next empty zone, with the window that is left
        Assert.IsTrue(Host.Until(() => Tiles(Host.Uia.FromHandle(run.Shown() is var h && h != IntPtr.Zero ? h : run.App.Hwnd)) is [var one] && one.StartsWith(c.Title, StringComparison.Ordinal), 6000, 60),
            "Snap Assist did not go on to the next zone with the last window\n" + run.Tail());
        run.HasKeys("Snap Assist for the third zone");
        IntPtr panel = run.Shown();
        Type(VirtualKeyShort.RETURN);
        Fills(run, c, 0, 0.5, 0.5, 0.5, "the minimized window, back and in the bottom-left quarter");
        Assert.IsFalse(Win32.IsIconic(c.Hwnd), "the window placed is still minimized");
        run.AskedForKeys("Snap Assist", panel);
        Assert.AreEqual(strangerAt, Seen(stranger.Hwnd), "a window outside the test's list was moved");
    }

    [TestMethod] public void Assist_offers_the_other_windows_and_goes_on_to_the_next_empty_zone() => AssistFills("dark");
    [TestMethod] public void Assist_in_light() => AssistFills("light");

    [TestMethod]
    public void An_arrow_snap_opens_Assist_and_Esc_leaves_the_rest_as_it_is()
    {
        using var run = new Run("arrow", "dark");
        var a = run.Start("Quarterly plan", 60, 80);
        var b = run.Start("Team notes", 500, 80, Host.Fixture.NativeB);
        Rectangle other = Seen(b.Hwnd);
        run.Press(a.Hwnd, "Win+Left");
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left");
        run.Up("snap.assist", "after Win+Left");
        run.HasKeys("Snap Assist");
        IntPtr panel = run.Shown();
        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        Assert.AreEqual(other, Seen(b.Hwnd), "Esc moved the other window");
        run.AskedForKeys("Esc", panel);
        Fills(run, a, 0, 0, 0.5, 1, "after Esc, still where Win+Left put it");
    }

    // ------------------------------------------------------------ the notice

    [TestMethod]
    public void A_window_that_cannot_be_resized_gets_a_notice_that_never_takes_the_keyboard()
    {
        using var a = new Host.Fixture("Fixed size tool", 200, 160, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Team notes", 640, 160, exe: Host.Fixture.NativeB);
        const long ThickFrame = 0x00040000, MaximizeBox = 0x00010000;
        SetLong(a.Hwnd, -16, new IntPtr(GetLong(a.Hwnd, -16).ToInt64() & ~(ThickFrame | MaximizeBox)));
        using var run = new Run("notice", "dark", a, b);
        Host.Uia.FromHandle(b.Hwnd).AsWindow().SetForeground();
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == b.Hwnd, 3000, 30), "the window being typed in is in front");
        Rectangle before = Seen(a.Hwnd);

        var r = run.Press(a.Hwnd, Chord);
        Assert.IsNull((string?)r["mode"], "a picker opened for a window that cannot be resized");
        var w = run.Up("snap.notice", "a refused snap");
        string said = Need(w, "snap.notice").Name;
        StringAssert.Contains(said, "Could not snap", "the notice's title");
        StringAssert.Contains(said, "fixed size", "the notice's reason");
        Assert.AreEqual(b.Hwnd, Win32.GetForegroundWindow(), "the notice took the keyboard");
        Keyboard.Type(VirtualKeyShort.KEY_Q);
        Assert.IsTrue(Host.Until(() => b.Keys.Contains((int)VirtualKeyShort.KEY_Q), 2000, 30), "typing does not reach the window any more");
        Host.Screenshot("snap-notice-dark");

        Assert.IsTrue(Host.Until(() => run.Shown() == IntPtr.Zero, 11000, 60), "the notice did not go by itself\n" + run.Tail());
        Assert.AreEqual(before, Seen(a.Hwnd), "a refused window was moved");
        Assert.AreEqual(b.Hwnd, Win32.GetForegroundWindow(), "the keyboard moved as the notice went");
    }

    [TestMethod]
    public void Notice_in_light_and_a_chord_with_no_test_window_touches_nothing()
    {
        using var a = new Host.Fixture("Quarterly plan", 200, 160, exe: Host.Fixture.Native);
        using var run = new Run("notice-light", "light", a);
        Rectangle before = Seen(a.Hwnd);
        Host.Uia.FromHandle(a.Hwnd).AsWindow().SetForeground();
        Assert.IsNull((string?)run.Press(null, Chord)["mode"], "a picker opened for the window in front, which the test did not name");
        run.Up("snap.notice", "a test run without a window");
        Thread.Sleep(300);
        Host.Screenshot("snap-notice-light");
        Assert.AreEqual(before, Seen(a.Hwnd), "the window in front was moved");
    }

    // ------------------------------------------------------------ the arrows by themselves

    /// Snap one test window with the arrows while another program's window has the keyboard, then up and down with it in front.
    [TestMethod]
    public void The_arrows_move_a_window_without_its_coming_to_the_front_and_give_its_first_place_back()
    {
        using var other = new Host.Fixture("Team notes", 640, 160, exe: Host.Fixture.NativeB);   // not in the test's list: no Snap Assist, never moved
        using var run = new Run("arrows", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        void Front(IntPtr h, string what)
        {
            Host.Uia.FromHandle(h).AsWindow().SetForeground();
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == h, 3000, 30), what + " is in front");
        }
        void Says(string words, string what)
        {
            run.Up("snap.notice", what);
            string said = "";
            Assert.IsTrue(Host.Until(() => run.Shown() is var h && h != IntPtr.Zero && (said = Part(Host.Uia.FromHandle(h), "snap.notice")?.Name ?? "").Contains(words, StringComparison.Ordinal), 3000, 30),
                $"{what}: the notice says '{said}'\n" + run.Tail());
        }
        Rectangle first = Seen(a.Hwnd);
        Front(other.Hwnd, "the other window");

        // SNAP-036, 037: one move each, and the keyboard stays where it is
        run.Press(a.Hwnd, "Win+Left");
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left");
        Host.LogContains(run.Log, " 1 move(s)", "a snap of an ordinary window is one move", 2000);
        run.Press(a.Hwnd, "Win+Up");
        Fills(run, a, 0, 0, 0.5, 0.5, "Win+Up from the left half");
        Assert.AreEqual(other.Hwnd, Win32.GetForegroundWindow(), "a snap brought its window to the front");

        // SNAP-038: up once more is maximize, only for the window in front
        run.Press(a.Hwnd, "Win+Up");
        Says("only maximizes the active window", "Win+Up on a window that is not in front");
        Fills(run, a, 0, 0, 0.5, 0.5, "after the refusal");
        Assert.AreEqual(other.Hwnd, Win32.GetForegroundWindow(), "the refusal changed the window in front");
        // SNAP-094: on top, no taskbar button, no resize border
        IntPtr snap = run.Shown();
        long ex = GetLong(snap, -20).ToInt64(), style = GetLong(snap, -16).ToInt64();
        Assert.IsTrue((ex & 0x8) != 0, $"the snap window is not on top (0x{ex:x})");
        Assert.IsTrue((ex & 0x40000) == 0 && (ex & 0x80) != 0, $"the snap window can have a taskbar button (0x{ex:x})");
        Assert.IsTrue((style & 0x00040000) == 0, $"the snap window can be resized (0x{style:x})");

        // SNAP-026: quarter, maximized, left half, back: the place it had before the FIRST of them
        Front(a.Hwnd, "the test's window");
        run.Press(a.Hwnd, "Win+Up");
        Assert.IsTrue(Host.Until(() => IsZoomed(a.Hwnd), 3000, 30), "Win+Up on the window in front did not maximize it\n" + run.Tail());
        run.Press(a.Hwnd, "Win+Left");
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left from maximized");
        run.Press(a.Hwnd, "Win+Right");
        Rectangle back = default;
        Assert.IsTrue(Host.Until(() => { back = Seen(a.Hwnd); return Math.Abs(back.X - first.X) <= 2 && Math.Abs(back.Y - first.Y) <= 2 && Math.Abs(back.Width - first.Width) <= 2 && Math.Abs(back.Height - first.Height) <= 2; }, 4000, 50),
            $"Win+Right put the window at {back}, not back at {first}\n" + run.Tail());

        // SNAP-039: no button for it, no maximize and no minimize
        const long Boxes = 0x00010000 | 0x00020000;
        SetLong(a.Hwnd, -16, new IntPtr(GetLong(a.Hwnd, -16).ToInt64() & ~Boxes));
        run.Press(a.Hwnd, "Win+Up");
        Says("cannot be maximized (it has no maximize button)", "Win+Up without a maximize button");
        run.Press(a.Hwnd, "Win+Down");
        Says("cannot be minimized (it has no minimize button)", "Win+Down without a minimize button");
        Assert.IsFalse(IsZoomed(a.Hwnd) || Win32.IsIconic(a.Hwnd), "a refused window changed all the same");
    }
}
