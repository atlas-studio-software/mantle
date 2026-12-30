using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Mantle.UiTests.ScreenRec;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Unfold;

/// <summary>
/// The quick unfold when an app's window maximizes or restores, as a person sees it. The app's own sidecar is started here in its test
/// mode, where it only ever animates windows this test made, and is told to draw for real. Most cases stretch the unfold to a second
/// or two, so that it can be filmed, pointed at and typed through; what it looks like at any one moment is the same.
/// </summary>
[TestClass]
public sealed class MaxFoldHandTests
{
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, int data, IntPtr extra);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public uint Size; public int MinAnimate; }
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint param, ref ANIMATIONINFO info, uint ini);

    const int Maximize = 3, Minimize = 6, Restore = 9;
    static readonly IntPtr Topmost = new(-1);

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void Setup() { Host.Guard(); Win32.DpiAware(); FrameProbe.CursorAway(); }

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot("maxfold-hand-failed-" + TestContext.TestName);
        Host.KillAll();
        try { File.Delete(Record); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string Record => Path.Combine(Path.GetTempPath(), "mantle-maxfold-test", "maxfold-windows.json");

    /// Windows' own minimize and maximize animation, on or off for one case, then as it was (never saved).
    sealed class WindowMoves : IDisposable
    {
        readonly int _was;
        public WindowMoves(bool on)
        {
            var i = new ANIMATIONINFO { Size = 8 };
            Assert.IsTrue(SystemParametersInfoW(0x48, 8, ref i, 0), "Windows did not say whether windows are animated");
            _was = i.MinAnimate;
            Put(on ? 1 : 0);
        }
        static void Put(int v) { var i = new ANIMATIONINFO { Size = 8, MinAnimate = v }; SystemParametersInfoW(0x49, 8, ref i, 0); }
        public void Dispose() => Put(_was);
    }

    /// The sidecar, spoken to as the app speaks to it.
    sealed class Side : IDisposable
    {
        public readonly Process Proc;
        readonly List<JsonElement> _said = new();
        readonly BlockingCollection<JsonElement> _answers = new();
        int _id;

        public Side()
        {
            var psi = new ProcessStartInfo(BuiltSidecar.Path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false) };
            psi.ArgumentList.Add("--passive"); psi.ArgumentList.Add("--parent-pid=" + Environment.ProcessId);
            Proc = Host.Track(Process.Start(psi)!);
            Proc.OutputDataReceived += (sender, e) => {
                if (e.Data is not { } l || !l.StartsWith('{')) return;
                JsonElement o = JsonDocument.Parse(l).RootElement;
                if (o.TryGetProperty("ev", out JsonElement _)) lock (_said) _said.Add(o); else _answers.Add(o);
            };
            Proc.ErrorDataReceived += (_, _) => { };
            Proc.BeginOutputReadLine(); Proc.BeginErrorReadLine();
            Assert.IsTrue(Host.Until(() => Events("ready").Count > 0, 20000, 20), "the sidecar did not start in 20 s");
        }

        public JsonElement Ask(string cmd, Dictionary<string, object>? with = null)
        {
            int id = ++_id;
            var o = new Dictionary<string, object>(with ?? new()) { ["id"] = id, ["cmd"] = cmd };
            Proc.StandardInput.WriteLine(JsonSerializer.Serialize(o));
            Proc.StandardInput.Flush();
            var t = Stopwatch.StartNew();
            while (t.ElapsedMilliseconds < 10000)
                if (_answers.TryTake(out JsonElement a, 200) && a.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == id)
                {
                    Assert.IsTrue(a.GetProperty("ok").GetBoolean(), cmd + " was refused: " + a);
                    return a.GetProperty("result");
                }
            Assert.Fail("no answer to " + cmd + " in 10 s");
            return default;
        }

        /// On, as the app sends it, but seen. `windows`: a stand-in for "Windows animates its windows"; null reads the real setting.
        public void On(int ms, bool? windows = true, bool? reduced = false, int hold = 300)
        {
            var c = new Dictionary<string, object> { ["on"] = true, ["ms"] = ms, ["baseMix"] = 0, ["innerDark"] = 0, ["darkCap"] = 0.32, ["strips"] = 24, ["cover"] = "left", ["holdMs"] = hold };
            if (windows is { } w) c["testWinAnim"] = w;
            if (reduced is { } r) c["testReduced"] = r;
            JsonElement s = Ask("maxfold.config", c);
            Assert.IsTrue(s.GetProperty("armed").GetBoolean(), "the unfold is not on: " + s);
        }

        public JsonElement State() => Ask("maxfold.state");
        public IntPtr Overlay => new(State().GetProperty("overlay").GetInt64());
        public long Flagged => State().GetProperty("flaggedHwnd") is { ValueKind: JsonValueKind.Number } n ? n.GetInt64() : 0;

        public List<JsonElement> Events(string ev) { lock (_said) return _said.Where(e => e.GetProperty("ev").GetString() == ev).ToList(); }
        public List<JsonElement> Kinds(params string[] kinds) => Events("maxfold").Where(e => kinds.Contains(Text(e, "kind"))).ToList();
        public int Done => Kinds("done").Count;

        /// The end of play number `n` (0 is the first).
        public JsonElement End(int n, int max = 8000)
        {
            Assert.IsTrue(Host.Until(() => Done > n, max, 5), $"unfold {n + 1} never ended; it said: " + string.Join(" | ", Events("maxfold")));
            return Kinds("done")[n];
        }

        public void Dispose() => Host.Kill(Proc);
    }

    static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static double Num(JsonElement e, string name) => e.GetProperty(name).GetDouble();
    static bool Cut(JsonElement done) => done.GetProperty("cancelled").GetBoolean();

    static void Key(IntPtr h, int vk) => Win32.PostMessageW(h, 0x100, (IntPtr)vk, 0);

    /// A press as a hand makes it. The unfold looks once a frame which keys are down, so a press and release within one
    /// frame, which no hand does, is not a press to it.
    const int HeldMs = 90;
    static void PressKey(byte vk) { keybd_event(vk, 0, 0, 0); Thread.Sleep(HeldMs); keybd_event(vk, 0, 2, 0); }
    static void PressMouse(int x, int y) { FrameProbe.MoveTo(x, y); Thread.Sleep(60); mouse_event(0x2, 0, 0, 0, 0); Thread.Sleep(HeldMs); mouse_event(0x4, 0, 0, 0, 0); }

    /// Nothing of it is on the screen: hidden, or fully see-through (LWA_ALPHA at 0), as the watchdog leaves it until its thread moves again.
    static bool Unseen(IntPtr h) => !Win32.IsWindowVisible(h) || (GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & 2) != 0 && alpha == 0);

    /// A window of the test's own, in front, showing `face` (a function key of the fixture; 0 = its plain grey).
    static Host.Fixture Window(ForegroundGuard g, int face = 0, string exe = Host.Fixture.Native, int x = 180, int y = 140)
    {
        var f = new Host.Fixture("Unfold " + Guid.NewGuid().ToString("N")[..6], x, y, exe);
        g.Own(f.Proc.Id);
        if (face != 0) { Key(f.Hwnd, face); Assert.IsTrue(Host.Until(() => f.Keys.Contains(face), 5000, 20), "the test window did not take its face"); }
        g.Front(f.Hwnd, "the test window is in front");
        Thread.Sleep(300);
        return f;
    }
    const int Lines = 0x71, White = 0x72, Living = 0x73, Hidden = 0x7A;

    ForegroundGuard Guard() => new(TestContext.TestName!, Environment.ProcessId);

    /// The window's part of the primary screen, and a strip across the middle of its content.
    static Rectangle Band(int tall = 24) => new(0, FrameProbe.ScreenH * 55 / 100, FrameProbe.ScreenW, tall);

    static double Light(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
    static double Mean(FilmStrip s, FilmStrip.Frame f, int from, int to) { double sum = 0; int n = 0; for (int x = from; x < to; x += 3) { sum += Light(s.At(f, x, s.Area.Y + 8)); n++; } return sum / n; }
    static bool Same(FilmStrip s, FilmStrip.Frame a, FilmStrip.Frame b, int from, int to, int within)
    {
        for (int x = from; x < to; x += 2) if (FilmStrip.Off(s.At(a, x, s.Area.Y + 8), s.At(b, x, s.Area.Y + 8)) > within) return false;
        return true;
    }

    static string Said(Side s) => string.Join(" | ", s.Events("maxfold").TakeLast(6));

    static void Gone(Side s, string when, int ms = 400)
    {
        IntPtr o = s.Overlay;
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(o), ms, 5), when + ": the unfold is still on the screen");
        FrameProbe.GetWindowRect(o, out var r);
        Assert.IsTrue(r.Right - r.Left == 1 && r.Bottom - r.Top == 1, $"{when}: the hidden window is {r.Right - r.Left}x{r.Bottom - r.Top}, not put away at 1x1");
    }

    // ---- what it looks like ---------------------------------------------------------------------------------------------------

    [TestMethod]
    public void The_left_half_stands_still_while_the_right_one_opens_from_the_middle_and_it_lands_without_a_jump()
    {
        using var s = new Side();
        s.On(1200, windows: false);
        using var g = Guard();
        using var f = Window(g, White);
        int w = FrameProbe.ScreenW, mid = w / 2;
        int n = 0;
        foreach (bool open in new[] { true, false })
        {
            string what = open ? "maximize" : "restore";
            var film = new FilmStrip(open ? Band() : new Rectangle(180, 140 + 180, 420, 24));
            ShowWindow(f.Hwnd, open ? Maximize : Restore);
            JsonElement end = s.End(n++);
            film.Done();
            film.Save("maxfold-hand-" + what, 14);
            Assert.IsTrue(Text(end, "action") == what && Text(end, "mode") == "full" && !Cut(end) && end.GetProperty("endedSharp").GetBoolean(), what + ": " + end);

            int l = film.Area.Left + 14, r = film.Area.Right - 14, c = (film.Area.Left + film.Area.Right) / 2;
            var last = film.Frames[^1];
            // From the first picture of the unfold on, the left half is the window as it will be.
            double whole = Mean(film, last, c + 12, r);
            int from = film.Frames.FindIndex(p => Same(film, p, last, l, c - 12, 10) && Mean(film, p, c + 12, r) < whole - 40);
            Assert.IsTrue(from >= 0, what + ": the right half was never dim");
            var play = film.Frames.Skip(from).ToList();
            Assert.IsTrue(play.Count >= 6, $"{what}: only {play.Count} pictures of the unfold were caught");
            foreach (var p in play) Assert.IsTrue(Same(film, p, last, l, c - 12, 10), $"{what}: the left half did not stand still at {p.Ms:0} ms");
            // The right one goes from dark to the window's own light, never back, and never black.
            var light = play.Select(p => Mean(film, p, c + 12, r)).ToList();
            string seen = string.Join(" ", light.Select(v => v.ToString("0")));
            TestContext.WriteLine(what + " right half: " + seen);
            Assert.IsTrue(light[0] < light[^1] - 40, $"{what}: the right half did not start dim: {seen}");
            for (int i = 1; i < light.Count; i++) Assert.IsTrue(light[i] >= light[i - 1] - 4, $"{what}: the right half went back at picture {i}: {seen}");
            // Few pictures a second make every step bigger, and it brightens fast in the middle and again at the end: the last step
            // is a jump only when it is bigger than any step of the opening itself.
            double most = Math.Max(8, Enumerable.Range(1, light.Count - 2).Max(i => light[i] - light[i - 1]));
            Assert.IsTrue(light[^1] - light[^2] <= most, $"{what}: it landed with a jump: {seen}");
            Assert.IsTrue(light.Count(v => v > light[0] + 6 && v < light[^1] - 3) >= 3, $"{what}: it did not open step by step: {seen}");
            Gone(s, what);
        }
    }

    [TestMethod]
    public void At_any_one_moment_the_opening_half_darkens_and_softens_evenly_and_beyond_it_the_window_shows_dim()
    {
        using var s = new Side();
        s.On(240, windows: false);
        using var g = Guard();
        using var white = Window(g, White);
        ShowWindow(white.Hwnd, Maximize); s.End(0);
        Assert.AreEqual("on", Text(s.State(), "veil"), "the dark slope is not drawn as one");
        Color At(byte[] px, int x) { int i = (8 * FrameProbe.ScreenW + x) * 4; return Color.FromArgb(px[i + 2], px[i + 1], px[i]); }
        byte[] Take(IntPtr h, double p, string? name, out JsonElement pose)
        {
            pose = s.Ask("maxfold.pose", new() { ["window"] = h.ToInt64(), ["p"] = p });
            Thread.Sleep(350);
            if (name != null) Host.Screenshot(name);
            Rectangle b = Band();
            return Win32.Grab(b.X, b.Y, b.Width, b.Height);
        }
        foreach (double p in new[] { 0.25, 0.5, 0.75 })
        {
            byte[] px = Take(white.Hwnd, p, $"maxfold-hand-pose-{p * 100:0}", out JsonElement pose);
            int hinge = (int)Num(pose, "xh"), edge = hinge + (int)Num(pose, "pw");
            Assert.IsTrue(edge - hinge > 60, $"at {p} the half had not opened: {pose}");
            double darkest = 255, first = Light(At(px, hinge + 6));
            for (int x = hinge + 6; x < Math.Min(edge, FrameProbe.ScreenW - 12) - 12; x++)
            {
                Color c = At(px, x), d = At(px, x + 1);
                Assert.IsTrue(FilmStrip.Off(c, d) <= 6, $"at {p} there is a step or a stripe at {x}: {c} beside {d}");
                Assert.IsTrue(Light(d) <= Light(c) + 3, $"at {p} it grows lighter again at {x}: {c} beside {d}");
                Assert.IsTrue(Math.Abs(c.R - c.B) <= 6, $"at {p} the dark has a tint at {x}: {c}");
                darkest = Math.Min(darkest, Light(c));
            }
            Assert.IsTrue(darkest >= 0.33 * 255, $"at {p} the half goes down to {darkest:0} of 255: near black");
            Assert.IsTrue(p == 0.75 || darkest < first - 8, $"at {p} it is not darker toward its moving edge: {first:0} to {darkest:0}");
            if (FrameProbe.ScreenW - 14 - edge > 60)
            {
                double beyond = Light(At(px, edge + (FrameProbe.ScreenW - 14 - edge) / 2));
                Assert.IsTrue(beyond > 14 && beyond < 200, $"at {p} the part not open yet is {beyond:0} of 255: it should be the window, dim");
            }
            for (int x = 14; x < hinge - 6; x += 5) Assert.IsTrue(Light(At(px, x)) > 245, $"at {p} the left half is not the window at {x}: {At(px, x)}");
        }
        s.Ask("maxfold.pose", new() { ["off"] = true });

        // Soft: thin black lines keep their contrast at the hinge and lose it toward the edge, and beyond it they still show, softly.
        using var lines = Window(g, Lines, Host.Fixture.NativeB, 240, 200);
        ShowWindow(lines.Hwnd, Maximize); s.End(1);
        byte[] q = Take(lines.Hwnd, 0.5, "maxfold-hand-pose-lines", out JsonElement at);
        double Contrast(int x0) { double lo = 255, hi = 0; for (int x = x0; x < x0 + 26; x++) { double v = Light(At(q, x)); lo = Math.Min(lo, v); hi = Math.Max(hi, v); } return (hi - lo) / Math.Max(1, hi); }
        int h2 = (int)Num(at, "xh"), e2 = h2 + (int)Num(at, "pw");
        double left = Contrast(h2 / 2), near = Contrast(h2 + 8), far = Contrast(e2 - 40);
        TestContext.WriteLine($"contrast of the lines: left half {left:0.00}, at the hinge {near:0.00}, at the moving edge {far:0.00}");
        Assert.IsTrue(left > 0.9 && near > 0.6, $"not sharp: left half {left:0.00}, hinge {near:0.00}");
        Assert.IsTrue(far < near - 0.1, $"the moving edge is as sharp as the hinge: {near:0.00} and {far:0.00}");
        s.Ask("maxfold.pose", new() { ["off"] = true });
    }

    [TestMethod]
    public void A_picture_that_moves_goes_on_moving_inside_the_unfold()
    {
        using var s = new Side();
        s.On(2000, windows: false);
        using var g = Guard();
        using var f = Window(g, Living);
        var film = new FilmStrip(Band());
        ShowWindow(f.Hwnd, Maximize);
        JsonElement end = s.End(0);
        film.Done(300, 600);
        film.Save("maxfold-hand-living", 14);
        Assert.IsTrue(!Cut(end) && Text(end, "mode") == "full", end.ToString());
        int mid = FrameProbe.ScreenW / 2, y = film.Area.Y + 8;
        // While it is up the right end is dim; there, both halves change between white and yellow again and again.
        foreach (int x in new[] { mid / 2, mid + 20 })
        {
            int turns = 0; bool? was = null;
            foreach (var p in film.Frames.Where(p => Light(film.At(p, mid / 2, y)) > 200 && Light(film.At(p, FrameProbe.ScreenW - 60, y)) < 190))
            {
                Color c = film.At(p, x, y);
                bool yellow = c.B < c.R / 2;
                if (was is { } b && b != yellow) turns++;
                was = yellow;
            }
            Assert.IsTrue(turns >= 4, $"the picture changed only {turns} times at {x} while the window opened");
        }
    }

    [TestMethod]
    public void Windows_own_growing_never_shows_through_or_round_it()
    {
        using var moves = new WindowMoves(true);
        using var anim = new WindowsAnimations(true);
        using var s = new Side();
        s.On(240, windows: null, reduced: null);
        using var g = Guard();
        using var f = Window(g, White);
        for (int i = 0; i < 4; i++)
        {
            var film = new FilmStrip(Band());
            ShowWindow(f.Hwnd, Maximize);
            JsonElement end = s.End(2 * i);
            film.Done();
            if (i == 0) film.Save("maxfold-hand-morph", 14);
            Assert.IsTrue(!Cut(end) && Num(end, "totalMs") >= 295, "it let go before Windows was done: " + end);
            int mid = FrameProbe.ScreenW / 2;
            var last = film.Frames[^1];
            // The left half goes from the desktop to the finished window in one picture: a window that grows would be in between.
            int from = film.Frames.FindIndex(p => Same(film, p, last, 14, mid - 12, 10));
            var between = film.Frames.Take(from).Where(p => !Same(film, p, film.Frames[0], 14, mid - 12, 10)).ToList();
            Assert.IsTrue(between.Count <= 1, $"time {i + 1}: {between.Count} pictures of Windows' own growing before the unfold");
            foreach (var p in film.Frames.Skip(from)) Assert.IsTrue(Same(film, p, last, 14, mid - 12, 10), $"time {i + 1}: something moved in the left half at {p.Ms:0} ms");
            Assert.IsTrue(Host.Until(() => s.Flagged == f.Hwnd.ToInt64(), 2000, 20), "the window in front did not get ready for its restore");
            ShowWindow(f.Hwnd, Restore);
            Assert.IsTrue(Text(s.End(2 * i + 1), "action") == "restore", "the restore did not unfold: " + Said(s));
            Thread.Sleep(300);
        }
    }

    // ---- what it lets through, and where it stands ----------------------------------------------------------------------------

    [TestMethod]
    public void Clicks_and_letters_arrive_while_it_opens_and_it_never_takes_the_front()
    {
        using var s = new Side();
        s.On(2000);
        using var g = Guard();
        using var f = Window(g, White);
        int clicks = 0;
        f.Proc.OutputDataReceived += (_, e) => { if (e.Data is { } l && l.StartsWith("CLICK ", StringComparison.Ordinal)) Interlocked.Increment(ref clicks); };
        IntPtr o = s.Overlay;
        int x = FrameProbe.ScreenW / 2 + 60, y = FrameProbe.ScreenH / 2;
        (int What, Func<bool> Came, Action Do)[] tries =
        {
            (0, () => Volatile.Read(ref clicks) > 0, () => PressMouse(x, y)),
            (1, () => f.Keys.Contains('K'), () => PressKey((byte)'K')),
        };
        for (int i = 0; i < 2; i++)
        {
            int lost = f.LostFront;
            ShowWindow(f.Hwnd, Maximize);
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(o), 2000, 2), "the unfold did not come: " + Said(s));
            Thread.Sleep(150);
            Assert.IsTrue(Win32.IsWindowVisible(o), "the unfold was gone before anything was pressed");
            Assert.AreEqual(f.Hwnd, FrameProbe.TopAt(x, y), "the pointer meets the unfold, not the window under it");
            var t = Stopwatch.StartNew();
            tries[i].Do();
            Assert.IsTrue(Host.Until(tries[i].Came, 1000, 2), (i == 0 ? "the click" : "the letter") + " did not arrive while it opened");
            TestContext.WriteLine((i == 0 ? "click" : "letter") + $" there after {t.ElapsedMilliseconds} ms");
            g.Require(Win32.GetForegroundWindow() == f.Hwnd && f.LostFront == lost, "the unfold took the front from the window");
            JsonElement end = s.End(2 * i);
            Assert.IsTrue(Cut(end) && Text(end, "cancelWhy") == "input", "a press in the middle did not end it: " + end);
            Gone(s, "after the press");
            ShowWindow(f.Hwnd, Restore);
            if (i == 0) { s.End(1); Thread.Sleep(200); }
        }
    }

    [TestMethod]
    public void It_is_right_above_its_window_and_under_whatever_stays_on_top()
    {
        using var s = new Side();
        s.On(2000, windows: false);
        using var g = Guard();
        using var bar = new Host.Fixture("Unfold on top", 300, 220, Host.Fixture.NativeB);
        g.Own(bar.Proc.Id);
        Key(bar.Hwnd, White);
        SetWindowPos(bar.Hwnd, Topmost, 0, 0, 0, 0, 0x13);
        using var f = Window(g);
        IntPtr o = s.Overlay;
        FrameProbe.GetWindowRect(o, out var rest);
        Assert.IsTrue(!Win32.IsWindowVisible(o) && rest.Right - rest.Left == 1 && rest.Bottom - rest.Top == 1, "at rest it is not hidden at 1x1");

        IntPtr Above(IntPtr h) { do h = GetWindow(h, 3 /* GW_HWNDPREV */); while (h != IntPtr.Zero && (!Win32.IsWindowVisible(h) || FrameProbe.Cloaked(h))); return h; }
        void Check(string what, bool top)
        {
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(o), 2000, 2), what + ": the unfold did not come: " + Said(s));
            Thread.Sleep(120);
            Assert.AreEqual(o, Above(f.Hwnd), what + ": the unfold is not right above its window");
            Assert.AreEqual(top, ZOrder.IsTopmost(o), what + ": the unfold is in the wrong band");
            if (!top)
            {
                Assert.IsTrue(ZOrder.IsAbove(bar.Hwnd, o), what + ": it covers a window that stays on top");
                byte[] px = Win32.Grab(500, 400, 4, 4);
                Assert.IsTrue(px[0] > 240 && px[1] > 240 && px[2] > 240, "the window that stays on top does not show over the unfold");
                Host.Screenshot("maxfold-hand-under-the-top-one");
            }
        }
        ShowWindow(f.Hwnd, Maximize); Check("maximize", false); s.End(0); Gone(s, "maximize");
        ShowWindow(f.Hwnd, Restore); Check("restore", false); s.End(1); Gone(s, "restore");
        SetWindowPos(f.Hwnd, Topmost, 0, 0, 0, 0, 0x13);
        ShowWindow(f.Hwnd, Maximize); Check("a window that stays on top", true); s.End(2); Gone(s, "on top");
    }

    [TestMethod]
    public void With_animation_effects_off_there_is_only_a_short_fade()
    {
        using var anim = new WindowsAnimations(false);
        using var s = new Side();
        s.On(1200, reduced: null);
        using var g = Guard();
        using var f = Window(g, White);
        var film = new FilmStrip(Band());
        ShowWindow(f.Hwnd, Maximize);
        JsonElement end = s.End(0);
        film.Done();
        film.Save("maxfold-hand-reduced", 8);
        Assert.IsTrue(Text(end, "mode") == "reduced" && !Cut(end) && end.GetProperty("endedSharp").GetBoolean(), end.ToString());
        TestContext.WriteLine($"the fade took {Num(end, "totalMs"):0} ms in all");
        // The fade itself is 120 ms; totalMs also holds the frames before and after it, and one frame drawn in software is about 28 ms.
        Assert.IsTrue(Num(end, "totalMs") is > 90 and < 450,$"the fade took {Num(end, "totalMs"):0} ms, not about 120");
        int mid = FrameProbe.ScreenW / 2;
        var last = film.Frames[^1];
        double full = Mean(film, last, 14, mid);
        foreach (var p in film.Frames.Skip(1))
        {
            double l = Mean(film, p, 14, mid - 12), r = Mean(film, p, mid + 12, FrameProbe.ScreenW - 14);
            if (l < 0.6 * full) continue;   // the desktop, before
            Assert.IsTrue(Math.Abs(l - r) <= 10, $"one half is not like the other at {p.Ms:0} ms ({l:0} and {r:0}): something swings");
        }
        // Its first moment, held still: the whole window at once, a little darker.
        s.Ask("maxfold.pose", new() { ["window"] = f.Hwnd.ToInt64(), ["p"] = 0, ["reduced"] = true });
        Thread.Sleep(300);
        Host.Screenshot("maxfold-hand-reduced-start");
        Rectangle b = Band();
        byte[] px = Win32.Grab(b.X, b.Y, b.Width, b.Height);
        for (int x = 14; x < b.Width - 14; x += 7)
        {
            int i = (8 * b.Width + x) * 4;
            double v = 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
            Assert.IsTrue(v is > 160 and < 215, $"the fade starts at {v:0} of 255 at {x}, not at about seven tenths everywhere");
        }
        s.Ask("maxfold.pose", new() { ["off"] = true });
    }

    // ---- when it plays, and when it stops -------------------------------------------------------------------------------------

    [TestMethod]
    public void Maximize_and_restore_unfold_and_minimizing_never_does()
    {
        using var s = new Side();
        s.On(240);
        using var g = Guard();
        using var f = Window(g);
        ShowWindow(f.Hwnd, Maximize); Assert.AreEqual("maximize", Text(s.End(0), "action"));
        Assert.IsTrue(Host.Until(() => s.Flagged == f.Hwnd.ToInt64(), 2000, 20), "the maximized window in front did not get ready for its restore");
        ShowWindow(f.Hwnd, Restore); Assert.AreEqual("restore", Text(s.End(1), "action"));
        ShowWindow(f.Hwnd, Minimize); Thread.Sleep(700);
        Assert.IsTrue(IsIconic(f.Hwnd));
        ShowWindow(f.Hwnd, Restore); Thread.Sleep(700);
        Assert.IsTrue(!IsIconic(f.Hwnd) && !FrameProbe.IsZoomed(f.Hwnd));
        Assert.AreEqual(2, s.Kinds("play", "skip").Count, "minimizing or coming back was taken for a maximize: " + Said(s));
        // The same from maximized: down to the taskbar and back to maximized.
        ShowWindow(f.Hwnd, Maximize); s.End(2); Thread.Sleep(200);
        int had = s.Kinds("play", "skip").Count;
        ShowWindow(f.Hwnd, Minimize); Thread.Sleep(700);
        ShowWindow(f.Hwnd, Restore); Thread.Sleep(700);
        Assert.IsTrue(FrameProbe.IsZoomed(f.Hwnd));
        Assert.AreEqual(had, s.Kinds("play", "skip").Count, "coming back maximized was taken for a maximize: " + Said(s));
    }

    [TestMethod]
    public void It_is_gone_the_moment_its_window_changes_again()
    {
        using var s = new Side();
        s.On(2000, windows: false);
        using var g = Guard();
        using var other = new Host.Fixture("Unfold other", 420, 260, Host.Fixture.NativeB);
        g.Own(other.Proc.Id);
        var f = Window(g);
        IntPtr o = s.Overlay;
        (string What, string Why, Action Do)[] ends =
        {
            ("it is moved", "moved", () => SetWindowPos(f.Hwnd, IntPtr.Zero, 200, 140, 700, 480, 0x14)),
            ("it is restored again", "changed again", () => ShowWindow(f.Hwnd, Restore)),
            ("it is minimized", "minimized", () => ShowWindow(f.Hwnd, Minimize)),
            ("another window maximizes", "another window", () => ShowWindow(other.Hwnd, Maximize)),
            ("it closes", "closed", () => Win32.PostMessageW(f.Hwnd, 0x10, 0, 0)),
        };
        foreach (var (what, why, act) in ends)
        {
            Host.Until(() => !s.State().GetProperty("playing").GetBoolean(), 5000, 20);
            if (what == ends[^1].What) { f.Dispose(); f = Window(g); }
            else
            {
                ShowWindow(f.Hwnd, Restore);
                Host.Until(() => !IsIconic(f.Hwnd), 2000, 20);
                if (FrameProbe.IsZoomed(f.Hwnd)) ShowWindow(f.Hwnd, Restore);   // minimized while maximized, it comes back maximized first
                Assert.IsTrue(Host.Until(() => !FrameProbe.IsZoomed(f.Hwnd) && !IsIconic(f.Hwnd), 2000, 20), what + ": the test window did not go back to its size first");
                Thread.Sleep(200);   // that restore's own unfold has started by now, and is waited for below
            }
            Host.Until(() => !s.State().GetProperty("playing").GetBoolean(), 5000, 20);
            Thread.Sleep(200);
            int had = s.Done;
            ShowWindow(f.Hwnd, Maximize);
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(o), 2000, 2), what + ": the unfold did not come: " + Said(s));
            Thread.Sleep(250);
            int seen = s.Kinds("play", "skip").Count;
            var t = Stopwatch.StartNew();
            act();
            JsonElement end = s.End(had);
            long took = t.ElapsedMilliseconds;
            // Restored again, its rectangle changes before Windows tells of it: a frame in between ends it as "moved", and the news then starts the restore's own.
            // Minimized, a frame may find the window an icon before Windows tells of it: that frame ends it at once too, and calls it "closed".
            string said = Text(end, "cancelWhy");
            Assert.IsTrue(Cut(end) && (said == why || (why == "changed again" && said == "moved") || (why == "minimized" && said == "closed")) && !end.GetProperty("endedSharp").GetBoolean(), $"{what}: {end}");
            Assert.IsTrue(took < 700, $"{what}: the unfold stayed {took} ms");
            if (why == "changed again") Assert.IsTrue(Host.Until(() => s.Kinds("play", "skip").Count > seen, 1000, 5), what + ": the restore was not noticed: " + Said(s));
            if (why is not ("changed again" or "another window")) Gone(s, what);
        }
        f.Dispose();
    }

    [TestMethod]
    public void Letting_a_key_go_and_moving_the_mouse_do_not_stop_it_and_a_letter_does()
    {
        using var s = new Side();
        s.On(1200, windows: false);
        using var g = Guard();
        using var f = Window(g);
        IntPtr o = s.Overlay;
        keybd_event(0x10, 0, 0, 0);                 // Shift down, as Win is while Win+Up is pressed
        try
        {
            Thread.Sleep(60);
            ShowWindow(f.Hwnd, Maximize);
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(o), 2000, 2), "the unfold did not come: " + Said(s));
            Thread.Sleep(250);
        }
        finally { keybd_event(0x10, 0, 2, 0); }
        for (int i = 0; i < 6; i++) { FrameProbe.MoveTo(300 + 40 * i, 300 + 20 * i); Thread.Sleep(40); }
        JsonElement end = s.End(0);
        Assert.IsTrue(!Cut(end) && Num(end, "totalMs") >= 1150, "letting a key go or moving the mouse stopped it: " + end);
        ShowWindow(f.Hwnd, Restore); s.End(1); Thread.Sleep(200);

        ShowWindow(f.Hwnd, Maximize);
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(o), 2000, 2), "the second unfold did not come: " + Said(s));
        Thread.Sleep(400);
        PressKey((byte)'L');
        end = s.End(2);
        Assert.IsTrue(Cut(end) && Text(end, "cancelWhy") == "input" && Num(end, "totalMs") < 1000, "a letter did not stop it: " + end);
        Gone(s, "after a letter");
        Assert.IsTrue(Host.Until(() => f.Keys.Contains('L'), 1000, 5), "the letter was not typed");
    }

    [TestMethod]
    public void An_unfold_that_gets_stuck_is_taken_away_and_said_in_the_log()
    {
        using var s = new Side();
        s.On(240, windows: false);
        using var g = Guard();
        using var f = Window(g);
        IntPtr o = s.Overlay;
        s.Ask("maxfold.stall", new() { ["ms"] = 2500 });
        var t = Stopwatch.StartNew();
        ShowWindow(f.Hwnd, Maximize);
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(o), 2000, 2), "the unfold did not come: " + Said(s));
        Assert.IsTrue(!Unseen(o), "the unfold was never to be seen");
        Assert.IsTrue(Host.Until(() => Unseen(o), 2000, 5), "a stuck unfold stayed on the screen");
        long stayed = t.ElapsedMilliseconds;
        TestContext.WriteLine($"a stuck unfold was gone from the screen after {stayed} ms");
        Assert.IsTrue(stayed < 1600, $"a stuck unfold stayed {stayed} ms");
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(o), 4000, 5), "its window was never really hidden");
        JsonElement end = s.End(0);
        Assert.IsTrue(Cut(end) && Text(end, "cancelWhy") == "it took too long (the watchdog hid it)", end.ToString());
        Assert.IsTrue(s.Events("log").Any(e => Text(e, "message").Contains("watchdog", StringComparison.Ordinal)), "the log does not say it");
        ShowWindow(f.Hwnd, Restore);
        Assert.IsTrue(!Cut(s.End(1)), "the next one does not play");
    }

    [TestMethod]
    public void Switched_off_nothing_is_left_of_it_and_switched_on_it_is_back()
    {
        using var s = new Side();
        s.On(240, windows: false);
        using var g = Guard();
        using var f = Window(g, White);
        ShowWindow(f.Hwnd, Maximize); s.End(0);
        ShowWindow(f.Hwnd, Restore); s.End(1);
        Thread.Sleep(300);
        IntPtr o = s.Overlay;
        s.Ask("maxfold.config", new() { ["on"] = false });
        JsonElement st = s.State();
        Assert.IsTrue(!st.GetProperty("armed").GetBoolean() && !st.GetProperty("hooked").GetBoolean() && Text(st, "thread") == "ended" && st.GetProperty("overlay").GetInt64() == 0
            && !st.GetProperty("recordExists").GetBoolean(), st.ToString());
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(o), 1000, 20), "its window is still there");
        int had = s.Events("maxfold").Count;
        var film = new FilmStrip(Band());
        ShowWindow(f.Hwnd, Maximize);
        Thread.Sleep(700);
        film.Done();
        Assert.AreEqual(had, s.Events("maxfold").Count, "off, a maximize was still noticed");
        int mid = FrameProbe.ScreenW / 2;
        var last = film.Frames[^1];
        foreach (var p in film.Frames.Where(p => Same(film, p, last, 14, mid - 12, 10)))
            Assert.IsTrue(Same(film, p, last, mid + 12, FrameProbe.ScreenW - 14, 10), $"off, the right half still opened at {p.Ms:0} ms");
        ShowWindow(f.Hwnd, Restore); Thread.Sleep(300);
        s.On(240, windows: false);
        ShowWindow(f.Hwnd, Maximize);
        JsonElement end = s.End(2);
        Assert.IsTrue(!Cut(end) && Text(end, "mode") == "full", end.ToString());
        foreach (string field in new[] { "firstFrameMs", "frames", "gapMaxMs", "missedDelta", "totalMs" }) Assert.IsTrue(end.TryGetProperty(field, out _), "the end of an unfold does not say " + field);
        TestContext.WriteLine(end.ToString());
    }

    [TestMethod]
    public void A_window_that_is_not_the_tests_own_is_left_alone_and_an_unseen_run_shows_nothing()
    {
        using var s = new Side();
        s.Ask("maxfold.config", new() { ["on"] = true, ["ms"] = 1200, ["invisible"] = true, ["testWinAnim"] = false, ["testReduced"] = false });
        using var g = Guard();
        using var f = Window(g, White);
        var film = new FilmStrip(Band());
        ShowWindow(f.Hwnd, Maximize);
        Assert.IsTrue(!Cut(s.End(0)));
        film.Done();
        int mid = FrameProbe.ScreenW / 2;
        var last = film.Frames[^1];
        foreach (var p in film.Frames.Where(p => Same(film, p, last, 14, mid - 12, 10)))
            Assert.IsTrue(Same(film, p, last, mid + 12, FrameProbe.ScreenW - 14, 10), $"an unseen run showed its unfold at {p.Ms:0} ms");

        // Started by another program than the test: the window of a stranger.
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in new[] { "/d", "/c", Host.Fixture.NativePath(Host.Fixture.NativeB), "Unfold stranger", "260", "200" }) psi.ArgumentList.Add(a);
        using Process cmd = Host.Track(Process.Start(psi)!);
        string? line = cmd.StandardOutput.ReadLine();
        Assert.IsTrue(line != null && line.StartsWith("HWND ", StringComparison.Ordinal), "the stranger's window did not come: " + line);
        var stranger = new IntPtr(long.Parse(line![5..], System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            Thread.Sleep(300);
            ShowWindow(stranger, Maximize);
            Assert.IsTrue(Host.Until(() => s.Kinds("skip").Count > 0, 3000, 10), "nothing was said of the stranger's window: " + Said(s));
            Assert.AreEqual("a test run only animates its own test windows", Text(s.Kinds("skip")[^1], "reason"));
            Assert.AreEqual(1, s.Kinds("play").Count);
        }
        finally { Win32.PostMessageW(stranger, 0x10, 0, 0); cmd.WaitForExit(5000); }
    }

    // ---- the one thing it changes in Windows ----------------------------------------------------------------------------------

    /// How many different pictures a minimize takes: Windows' own animation is several, none is one or two.
    static int MinimizePictures(IntPtr h, string? save = null)
    {
        Thread.Sleep(400);
        var film = new FilmStrip(new Rectangle(FrameProbe.ScreenW / 4, FrameProbe.ScreenH / 3, FrameProbe.ScreenW / 2, 60));
        ShowWindow(h, Minimize);
        Thread.Sleep(500);
        film.Done(300, 1500);
        if (save != null) film.Save(save, 10);
        return film.Frames.Count - 1;
    }

    /// The same count before any sidecar runs, so with Windows' own animation for certain; under 4, this PC does not draw it
    /// and the pictures can tell nothing here. The window is as it was afterwards.
    int ControlPictures(ForegroundGuard g, Host.Fixture f)
    {
        ShowWindow(f.Hwnd, Maximize);
        Assert.IsTrue(Host.Until(() => FrameProbe.IsZoomed(f.Hwnd), 2000, 20), "the test window did not maximize");
        int n = MinimizePictures(f.Hwnd, "maxfold-hand-min-control");
        TestContext.WriteLine($"pictures of a minimize before Mantle touched anything: {n}" + (n < 4 ? "; this PC does not draw Windows' own animation, so the picture checks are skipped" : ""));
        ShowWindow(f.Hwnd, Restore);
        Assert.IsTrue(Host.Until(() => !IsIconic(f.Hwnd), 2000, 20), "the test window did not come back");
        ShowWindow(f.Hwnd, Restore);
        Assert.IsTrue(Host.Until(() => !IsIconic(f.Hwnd) && !FrameProbe.IsZoomed(f.Hwnd), 2000, 20), "the test window did not go back to its size");
        g.Front(f.Hwnd, "the test window is in front after the control");
        Thread.Sleep(300);
        return n;
    }

    [TestMethod]
    public void Only_the_maximized_window_in_front_loses_windows_own_animation_and_it_comes_back_by_every_road()
    {
        using var moves = new WindowMoves(true);
        using var anim = new WindowsAnimations(true);
        using var g = Guard();
        using var other = new Host.Fixture("Unfold neighbour", 420, 260, Host.Fixture.NativeB);
        g.Own(other.Proc.Id);
        using var f = Window(g, White);
        long me = f.Hwnd.ToInt64();
        int control = ControlPictures(g, f);
        void Moves(int n, string words)
        {
            if (control >= 4) Assert.IsTrue(n >= 4, $"{words}: {n} pictures (before Mantle: {control})");
            else TestContext.WriteLine($"cannot be told here: {words} ({n} pictures)");
        }
        var s = new Side();
        s.On(240, windows: null, reduced: null);
        void Up(Side by)
        {
            if (IsIconic(f.Hwnd)) ShowWindow(f.Hwnd, Restore);
            g.Front(f.Hwnd, "the test window is in front again");
            int had = by.Done;
            if (!FrameProbe.IsZoomed(f.Hwnd)) { ShowWindow(f.Hwnd, Maximize); by.End(had); }
            Assert.IsTrue(Host.Until(() => by.Flagged == me, 3000, 20), "the maximized window in front was not taken: " + by.State());
        }

        Up(s);
        Assert.IsTrue(File.Exists(Record), "nothing was written down first");
        using (var d = JsonDocument.Parse(File.ReadAllText(Record)))
            Assert.IsTrue(d.RootElement.GetProperty("hwnd").GetInt64() == me && d.RootElement.GetProperty("pid").GetInt32() == f.Proc.Id && d.RootElement.GetProperty("set").GetBoolean()
                && !d.RootElement.GetProperty("assumedOriginal").GetBoolean(), d.RootElement.ToString());
        int without = MinimizePictures(f.Hwnd, "maxfold-hand-min-without");
        Assert.IsTrue(Host.Until(() => s.Flagged == 0 && !File.Exists(Record), 2000, 20), "minimized, it is still held");

        // Another window in front: the first has Windows' own animation again.
        Up(s);
        g.Front(other.Hwnd, "the neighbour is in front");
        Assert.IsTrue(Host.Until(() => s.Flagged == 0 && !File.Exists(Record), 2000, 20), "it is still held behind another window");
        int behind = MinimizePictures(f.Hwnd, "maxfold-hand-min-with");
        TestContext.WriteLine($"pictures of a minimize: {without} while held, {behind} after another window came in front");
        Moves(behind, "Windows' own animation did not come back behind another window");
        if (control >= 4) Assert.IsTrue(without <= behind / 2, $"while held it was still animated: {without} pictures against {behind}");

        // The restore unfolds, once, and gives it back.
        Up(s);
        int done = s.Done;
        ShowWindow(f.Hwnd, Restore);
        Assert.AreEqual("restore", Text(s.End(done), "action"));
        Assert.IsTrue(Host.Until(() => s.Flagged == 0 && !File.Exists(Record), 2000, 20), "restored, it is still held");

        // The sidecar is killed: the next one puts it back, says so once, and the window is animated again.
        Up(s);
        s.Dispose();
        Assert.IsTrue(File.Exists(Record), "after a crash nothing says what to put back");
        // The neighbour in front first, or the new one would take the window again at once. In its test mode it looks for the record when it is switched on.
        g.Front(other.Hwnd, "the neighbour is in front");
        s = new Side();
        s.On(240, windows: null, reduced: null);
        Assert.IsTrue(Host.Until(() => s.Events("log").Any(e => Text(e, "message").Contains("stopped unexpectedly last time", StringComparison.Ordinal)), 5000, 20), "the crash is not in the log");
        Assert.IsFalse(File.Exists(Record), "the record is still there");
        Assert.IsTrue(Host.Until(() => s.Kinds("restored-stale").Count == 1, 3000, 20), "the app was not told: " + Said(s));
        Moves(MinimizePictures(f.Hwnd), "after a crash the window is still without Windows' animation");

        // Mantle quits while it holds the window: put back and said.
        Up(s);
        s.Ask("quit");
        Assert.IsTrue(Host.Until(() => s.Events("restore").Any(e => Text(e, "detail").Contains("window animation: put back on the one window Mantle had switched it off for", StringComparison.Ordinal)), 6000, 20),
            "quitting does not say it put the animation back: " + string.Join(" | ", s.Events("restore")));
        Assert.IsTrue(Host.Until(() => s.Proc.HasExited && !File.Exists(Record), 6000, 20), "the record is still there after a quit");
        Moves(MinimizePictures(f.Hwnd), "after a quit the window is still without Windows' animation");
        s.Dispose();
    }

    [TestMethod]
    public void The_restore_script_puts_the_animation_back_when_mantle_is_dead()
    {
        using var moves = new WindowMoves(true);
        using var anim = new WindowsAnimations(true);
        using var g = Guard();
        using var f = Window(g, White);
        int control = ControlPictures(g, f);
        void Moves(int n, string words)
        {
            if (control >= 4) Assert.IsTrue(n >= 4, $"{words}: {n} pictures (before Mantle: {control})");
            else TestContext.WriteLine($"cannot be told here: {words} ({n} pictures)");
        }
        var s = new Side();
        s.On(240, windows: null, reduced: null);
        ShowWindow(f.Hwnd, Maximize); s.End(0);
        Assert.IsTrue(Host.Until(() => s.Flagged == f.Hwnd.ToInt64() && File.Exists(Record), 3000, 20), "the window in front was not taken");
        s.Dispose();
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Host.RepoRoot, "tools", "restore-windows.ps1"), "-NoKill", "-StateFile", Path.Combine(Path.GetDirectoryName(Record)!, "shell-state.json") }) psi.ArgumentList.Add(a);
        using Process p = Host.Track(Process.Start(psi)!);
        p.ErrorDataReceived += (_, _) => { }; p.BeginErrorReadLine();
        string said = p.StandardOutput.ReadToEnd();
        Assert.IsTrue(p.WaitForExit(60000), "the script did not end");
        StringAssert.Contains(said, "window animation: put back on the window Mantle had changed");
        Assert.IsFalse(File.Exists(Record), "the record is still there");
        Moves(MinimizePictures(f.Hwnd), "after the script the window is still without Windows' animation");
    }

    [TestMethod]
    public void A_window_that_hides_from_screen_capture_keeps_windows_own_animation()
    {
        using var s = new Side();
        s.On(240);
        using var g = Guard();
        using var f = Window(g, Hidden);
        ShowWindow(f.Hwnd, Maximize);
        Assert.IsTrue(Host.Until(() => s.Kinds("skip").Count == 1, 3000, 10), "nothing was said: " + Said(s));
        Assert.AreEqual("the app hides itself from screen capture", Text(s.Kinds("skip")[0], "reason"));
        Thread.Sleep(300);
        Assert.IsTrue(s.Flagged == 0 && !File.Exists(Record), "its animation was switched off all the same");
        ShowWindow(f.Hwnd, Restore);
        Assert.IsTrue(Host.Until(() => s.Kinds("skip").Count == 2, 3000, 10), "the restore was not left to Windows: " + Said(s));
        Assert.AreEqual(0, s.Kinds("play").Count);
        // A plain one beside it does unfold.
        using var plain = Window(g, 0, Host.Fixture.NativeB, 420, 260);
        ShowWindow(plain.Hwnd, Maximize);
        Assert.IsTrue(!Cut(s.End(0)));
        Assert.IsTrue(Host.Until(() => s.Flagged == plain.Hwnd.ToInt64(), 2000, 20), "a plain window was not taken");
    }
}
