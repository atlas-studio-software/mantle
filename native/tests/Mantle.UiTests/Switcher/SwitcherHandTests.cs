using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Mantle.UiTests.ScreenRec;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Switcher;

/// <summary>How Mantle's Alt+Tab looks and moves, read off the screen, and what the helper puts in its list: the rows a person
/// used to look at. The hook's events come from the script file, as in SwitcherSurfaceTests.</summary>
[TestClass]
public class SwitcherHandTests
{
    const string Title = "Mantle switcher";

    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _script = Path.Combine(Path.GetTempPath(), "mantle-switcher-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        int _n;

        public Run(string tag, string theme)
        {
            App = BarApp.Launch("uitest-swhand-" + tag + "-" + Guid.NewGuid().ToString("N")[..8], theme, env: new Dictionary<string, string> { ["MANTLE_TEST_SWITCHER"] = _script });
            Host.LogContains(Log, "the switcher window draws", "the switcher's own drawing check never passed", 30000);
        }

        public string Log()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
            var all = new StringBuilder();
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*log*") : Array.Empty<string>())
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
            return all.ToString();
        }

        public void Play(params JsonObject[] events)
        {
            ScriptFile.Put(_script, new JsonObject { ["n"] = ++_n, ["events"] = new JsonArray(events.Select(e => (JsonNode)e).ToArray()) }.ToJsonString());
            JsonObject? got = null;
            Host.Until(() => (got = ScriptFile.Answer(_script)) != null && (bool?)got["ok"] == true, 8000, 40);
            Assert.IsTrue(got != null && (bool?)got["ok"] == true, "the app did not take the events: " + (got?.ToJsonString() ?? "no answer"));
        }

        public IntPtr Shown()
        {
            var mon = Win32.MonitorRect(App.Hwnd);
            foreach (var h in Win32.WindowsOf(App.Proc.Id, Title))
            {
                FrameProbe.GetWindowRect(h, out var r);
                if (r.Right > r.Left && r.Right > mon.Left && r.Left < mon.Right && r.Bottom > mon.Top && r.Top < mon.Bottom) return h;
            }
            return IntPtr.Zero;
        }
        public AutomationElement Up()
        {
            Assert.IsTrue(Host.Until(() => Shown() != IntPtr.Zero, 5000, 20), "the switcher did not come on screen in 5 s");
            return Host.Uia.FromHandle(Shown());
        }
        public void Gone() => Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, 3000, 20), "the switcher stayed on screen");

        public void Dispose()
        {
            App.Dispose();
            foreach (var f in new[] { _script, _script + ".out", _script + ".tmp" }) try { File.Delete(f); } catch (IOException) { }
        }
    }

    static JsonObject Win(Host.Fixture f) => new() { ["hwnd"] = f.Hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["title"] = f.Title, ["pid"] = f.Proc.Id, ["minimized"] = false, ["hung"] = false };
    static JsonArray List(params Host.Fixture[] w) => new(w.Select(x => (JsonNode)Win(x)).ToArray());
    static JsonObject Open(long seq, int sel, params Host.Fixture[] w) => new() { ["op"] = "open", ["seq"] = seq, ["sel"] = sel, ["current"] = 0, ["backwards"] = false, ["tracking"] = true, ["list"] = List(w) };
    static JsonObject Move(long seq, int sel, int at = 0) => new() { ["op"] = "move", ["seq"] = seq, ["sel"] = sel, ["key"] = "tab", ["at"] = at };
    static JsonObject Esc(long seq) => new() { ["op"] = "cancel", ["seq"] = seq, ["why"] = "esc" };
    static AutomationElement Tile(AutomationElement w, int i)
    {
        var t = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.tile." + i)), 5000);
        Assert.IsNotNull(t, "no tile " + i);
        return t!;
    }

    static double Far(byte[] a, byte[] b) { double d = 0; for (int i = 0; i < a.Length; i++) d += Math.Abs(a[i] - b[i]); return d; }
    static List<(double Ms, double Left)> Way(FilmStrip s)
    {
        double all = Math.Max(1, Far(s.Frames[0].Px, s.Frames[^1].Px));
        return s.Frames.Select(f => (f.Ms, Far(f.Px, s.Frames[^1].Px) / all)).ToList();
    }
    static string Say(List<(double Ms, double Left)> w) => string.Join(" ", w.Select(p => $"{p.Ms:0}:{p.Left:0.00}"));
    static double Took(List<(double Ms, double Left)> w) => w.Count < 2 ? 0 : w.First(p => p.Left <= 0.02).Ms - w[1].Ms;

    static Host.Fixture[] Four() => new[] {
        new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native), new Host.Fixture("Team notes", 480, 60, exe: Host.Fixture.NativeB),
        new Host.Fixture("Photo library", 40, 360, exe: Host.Fixture.Native), new Host.Fixture("Music", 480, 360, exe: Host.Fixture.NativeB) };

    /// SWI-049, SWI-071, SWI-072, SWI-101
    [DataTestMethod]
    [DataRow("light", true)]
    [DataRow("dark", true)]
    [DataRow("light", false)]
    public void It_is_there_at_once_one_tile_is_marked_and_the_mark_slides_only_with_animations_on(string theme, bool moving)
    {
        using var _ = new WindowsAnimations(moving);
        string way = theme + (moving ? "" : "-still");
        var f = Four();
        try
        {
            using var run = new Run(way, theme);
            var parts = new Parts();
            FrameProbe.CursorAway();
            run.Play(Open(1, 1, f[0], f[1], f[2]));
            var w = run.Up();
            Thread.Sleep(700);
            FrameProbe.GetWindowRect(run.Shown(), out var wr);
            var box = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
            var t0 = Tile(w, 0).BoundingRectangle; var t1 = Tile(w, 1).BoundingRectangle; var t2 = Tile(w, 2).BoundingRectangle;
            Host.Screenshot("sw-hand-" + way);

            parts.Do("mark", () => {
                // a tile's edge, half way down its caption, against the panel just outside it
                int Edge(Rectangle t) => Enumerable.Range(-1, 5).Max(i => FilmStrip.Off(Px(t.X + i, t.Bottom - 12), Px(t.X - 5, t.Bottom - 12)));
                int[] e = { Edge(t0), Edge(t1), Edge(t2) };
                string[] type = { TypeOf(w, f[0].Title), TypeOf(w, f[1].Title), TypeOf(w, f[2].Title) };
                Console.WriteLine($"MARK {way}: edges {string.Join(' ', e)}; titles {string.Join(" | ", type)}");
                Assert.IsTrue(e[1] >= 25 && e[0] < e[1] / 2 && e[2] < e[1] / 2, $"one tile only has the ring: {string.Join(' ', e)}");
                Assert.IsTrue(type[1].EndsWith("600", StringComparison.Ordinal) && type[0].EndsWith("400", StringComparison.Ordinal) && type[2].EndsWith("400", StringComparison.Ordinal), "the chosen title is the bolder one: " + string.Join(" | ", type));
            });

            parts.Do("slide", () => {
                var s = new FilmStrip(new Rectangle(t0.X - 6, t1.Bottom - 20, t2.Right - t0.X + 12, 12));
                run.Play(Move(1, 2));
                s.Done();
                s.Save("sw-hand-slide-" + way, 10);
                var g = Way(s);
                Console.WriteLine($"SLIDE {way}: {Say(g)} took {Took(g):0} ms");
                if (moving) Assert.IsTrue(s.Frames.Count >= 5 && Took(g) is > 120 and < 600, $"the mark does not slide: {Say(g)}");
                else Assert.IsTrue(s.Frames.Count is 2 or 3, $"with animations off in Windows the mark still slides: {Say(g)}");
            });

            parts.Do("held", () => {
                // a held Tab, 30 a second, twelve times: when the keys stop, so does the mark
                var s = new FilmStrip(new Rectangle(t0.X - 6, t1.Bottom - 20, t2.Right - t0.X + 12, 12));
                run.Play(Enumerable.Range(1, 12).Select(i => Move(1, (2 + i) % 3, i * 33)).ToArray());
                s.Done(700, 5000);
                var g = Way(s);
                double last = g.First(p => p.Left <= 0.02 && g.SkipWhile(q => q.Ms < p.Ms).All(q => q.Left <= 0.02)).Ms - g[1].Ms;
                Console.WriteLine($"HELD {way}: {s.Frames.Count} pictures, at rest {last:0} ms after the first move (the last key is 363 ms after it)");
                Assert.IsTrue(last < 363 + 380, $"the mark is still on its way {last - 363:0} ms after the last key");
                Assert.IsTrue(s.Frames.Count >= 6, "the mark did not follow the keys");
            });

            parts.Do("new-window", () => {
                int had = 3;
                var s = new FilmStrip(new Rectangle(0, box.Y, FrameProbe.ScreenW, box.Height));
                run.Play(new JsonObject { ["op"] = "windows", ["seq"] = 1, ["sel"] = 2, ["list"] = List(f[0], f[1], f[2], f[3]) });
                Assert.IsTrue(Host.Until(() => run.Shown() is var h && h != IntPtr.Zero && Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("switcher.tile." + had)) != null, 4000), "the new window has no tile");
                s.Done();
                var g = Way(s);
                s.Save("sw-hand-new-" + way, 8);
                Console.WriteLine($"NEW {way}: {Say(g)}");
                if (moving) Assert.IsTrue(s.Frames.Count >= 4, "the new tile does not fade in: " + Say(g));
                else Assert.IsTrue(Took(g) < 150, "with animations off in Windows the new tile still fades: " + Say(g));
            });

            parts.Do("at-once", () => {
                run.Play(Esc(1)); run.Gone();
                Thread.Sleep(500);
                for (int i = 0; i < 4; i++)
                {
                    int seq = 10 + i;
                    var s = new FilmStrip(box);
                    run.Play(Open(seq, 1, f[0], f[1], f[2]));
                    run.Up();
                    s.Done();
                    var g = Way(s);
                    if (i == 0) s.Save("sw-hand-opens-" + way, 6);
                    Console.WriteLine($"OPEN {way} {i + 1}: {Say(g)}");
                    Assert.IsTrue(s.Frames.Count <= 5 && Took(g) < 130, $"time {i + 1}: it does not stand there at once: {Say(g)}");
                    run.Play(Esc(seq)); run.Gone();
                    Thread.Sleep(300);
                }
            });
            parts.Judge();
        }
        finally { foreach (var x in f) x.Dispose(); }
    }

    static Color Px(int x, int y) { var b = Win32.Grab(x, y, 1, 1); return Color.FromArgb(b[2], b[1], b[0]); }

    static string TypeOf(AutomationElement w, string text)
    {
        var t = w.FindFirstDescendant(cf => cf.ByName(text).And(cf.ByControlType(ControlType.Text)));
        if (t == null) return "no text";
        var r = t.Patterns.Text.Pattern.DocumentRange; var a = t.Automation.TextAttributeLibrary;
        return $"{Convert.ToDouble(r.GetAttributeValue(a.FontSize), CultureInfo.InvariantCulture) * 96 / 72:0.#} px {r.GetAttributeValue(a.FontWeight)}";
    }

    /// SWI-102
    [TestMethod]
    public void At_150_percent_it_is_in_the_middle_and_every_picture_is_in_its_tile()
    {
        Win32.DpiAware();
        if (FrameProbe.PrimaryScale() != 100) Assert.Inconclusive("the cloud PC did not start at 100 %");
        string ok = FrameProbe.SetScale(150);
        Assert.IsTrue(ok.StartsWith("ok", StringComparison.Ordinal), "the scale did not change: " + ok);
        var f = new[] { new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native), new Host.Fixture("Team notes", 480, 60, exe: Host.Fixture.NativeB) };
        try
        {
            Thread.Sleep(1500);
            using var run = new Run("150", "light");
            FrameProbe.CursorAway();
            run.Play(Open(1, 1, f));
            var w = run.Up();
            Thread.Sleep(700);
            Host.Screenshot("sw-hand-150");
            var h = run.Shown();
            FrameProbe.GetWindowRect(h, out var r);
            Console.WriteLine($"150: dpi {Win32.GetDpiForWindow(h)}, window {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}, tiles {Tile(w, 0).BoundingRectangle} {Tile(w, 1).BoundingRectangle}, screen {FrameProbe.ScreenW}x{FrameProbe.ScreenH}");
            Assert.AreEqual(144u, (uint)Win32.GetDpiForWindow(h), "the window's scale");
            Assert.AreEqual(FrameProbe.ScreenW / 2.0, (r.Left + r.Right) / 2.0, 2, "in the middle across");
            Assert.AreEqual(FrameProbe.ScreenH / 2.0, (r.Top + r.Bottom) / 2.0, 60, "in the middle of what the bars leave");
            for (int i = 0; i < 2; i++)
            {
                var t = Tile(w, i).BoundingRectangle;
                Assert.IsTrue(t.Left >= r.Left && t.Right <= r.Right && t.Top >= r.Top && t.Bottom <= r.Bottom, $"tile {i} {t} is not inside the window");
                // the picture (a light window) fills the box and nothing of it lies beside the tile
                var mid = Px(t.X + t.Width / 2, t.Y + (t.Height - 48) / 2);
                Assert.IsTrue(mid.GetBrightness() > 0.6, $"tile {i} has no picture in its middle ({mid})");
            }
            var a = Tile(w, 0).BoundingRectangle; var b = Tile(w, 1).BoundingRectangle;
            int gap = (a.Right + b.Left) / 2;
            var line = Enumerable.Range(0, 20).Select(i => Px(gap, a.Y + 6 + i * (a.Height - 12) / 20)).ToList();
            Assert.IsTrue(line.All(c => FilmStrip.Off(c, line[0]) <= 14), "a picture lies over the gap between two tiles: " + string.Join(' ', line.Select(c => c.Name)));
        }
        finally { foreach (var x in f) x.Dispose(); FrameProbe.SetScale(100); }
    }

    /* ---- the list the helper makes -------------------------------------------------------------- */

    sealed class Helper : IDisposable
    {
        readonly Process _p;
        readonly System.Collections.Concurrent.BlockingCollection<string> _lines = new();
        int _id;
        public Helper()
        {
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(BuiltSidecar.Path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
            psi.ArgumentList.Add("--passive"); psi.ArgumentList.Add("--parent-pid=" + Environment.ProcessId);
            _p = Host.Track(Process.Start(psi)!);
            _p.OutputDataReceived += (_, e) => { if (e.Data != null) _lines.Add(e.Data); };
            _p.BeginOutputReadLine();
            Assert.IsNotNull(Line(o => o.TryGetProperty("ev", out var v) && v.GetString() == "ready"), "the helper did not start in 20 s");
        }
        JsonElement? Line(Func<JsonElement, bool> want)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 20000)
                if (_lines.TryTake(out string? l, 100) && l.StartsWith('{')) { var o = JsonDocument.Parse(l).RootElement; if (want(o)) return o; }
            return null;
        }
        JsonElement Ask(object args)
        {
            _p.StandardInput.WriteLine(JsonSerializer.Serialize(args)); _p.StandardInput.Flush();
            var r = Line(o => !o.TryGetProperty("ev", out _) && o.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == _id) ?? throw new AssertFailedException("the helper gave no answer in 20 s");
            Assert.IsTrue(r.GetProperty("ok").GetBoolean(), r.ToString());
            return r.GetProperty("result");
        }
        static List<string> Rows(JsonElement list) => list.EnumerateArray().Select(w => w.GetProperty("hwnd") + " " + w.GetProperty("title").GetString()).ToList();
        public List<string> Bar() => Rows(Ask(new { id = ++_id, cmd = "windows" }));
        public List<string> AltTab() => Rows(Ask(new { id = ++_id, cmd = "hotkey", op = "list" }).GetProperty("list"));
        public void Dispose() => Host.Kill(_p);
    }

    const string Forms = """
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -Namespace W -Name D -MemberDefinition '[DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);'
        function New-Form($t, $x) { $f = New-Object Windows.Forms.Form; $f.Text = $t; $f.StartPosition = 'Manual'; $f.SetBounds($x, 380, 180, 120); $f }
        $a = New-Form 'List plain' 20; $a.Show()
        $b = New-Form 'List tool' 220; $b.FormBorderStyle = 'FixedToolWindow'; $b.ShowInTaskbar = $false; $b.Show()
        $c = New-Form 'List owned' 420; $c.ShowInTaskbar = $false; $c.Show($a)
        $d = New-Form '' 620; $d.Show()
        $e = New-Form 'List hidden' 820; [void]$e.Handle
        $g = New-Form 'List cloaked' 820; $g.Show(); $on = 1; [void][W.D]::DwmSetWindowAttribute($g.Handle, 13, [ref]$on, 4)
        $h = New-Form 'List minimised' 20; $h.Show(); $h.WindowState = 'Minimized'
        [Console]::Out.WriteLine('READY ' + $d.Handle); [Console]::Out.Flush()
        [Windows.Forms.Application]::Run($a)
        """;

    /// SWI-034, SWI-037
    [TestMethod]
    public void The_list_has_every_window_a_person_can_go_to_no_other_and_is_the_bars_own()
    {
        Host.Guard();
        string ps = Path.Combine(Path.GetTempPath(), "mantle-list-" + Guid.NewGuid().ToString("N")[..8] + ".ps1");
        File.WriteAllText(ps, Forms);
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var x in new[] { "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", ps }) psi.ArgumentList.Add(x);
        var p = Host.Track(Process.Start(psi)!);
        var other = Four();
        try
        {
            var ready = p.StandardOutput.ReadLine() ?? "";
            Assert.IsTrue(ready.StartsWith("READY ", StringComparison.Ordinal), "the test's own windows did not come: " + ready);
            string untitled = ready[6..].Trim();
            using var helper = new Helper();
            List<string> bar = new(), alt = new();
            bool same = Host.Until(() => { bar = helper.Bar().Order(StringComparer.Ordinal).ToList(); alt = helper.AltTab().Order(StringComparer.Ordinal).ToList(); return bar.SequenceEqual(alt) && alt.Any(l => l.EndsWith("List minimised", StringComparison.Ordinal)); }, 8000, 300);
            Console.WriteLine($"LIST {alt.Count}: {string.Join(" | ", alt.Select(l => l[(l.IndexOf(' ') + 1)..]))}");
            Assert.IsTrue(same, "the bar's list and the switcher's differ:\nbar: " + string.Join(" | ", bar) + "\nAlt+Tab: " + string.Join(" | ", alt));
            bool Has(string t) => alt.Any(l => l.EndsWith(" " + t, StringComparison.Ordinal));
            foreach (var t in new[] { "List plain", "List minimised" }.Concat(other.Select(o => o.Title))) Assert.IsTrue(Has(t), $"'{t}' is missing");
            foreach (var t in new[] { "List tool", "List owned", "List hidden", "List cloaked" }) Assert.IsFalse(Has(t), $"'{t}' is offered");
            Assert.IsFalse(alt.Any(l => l.StartsWith(untitled + " ", StringComparison.Ordinal)), "a window with no title is offered");
            // Windows' own desktop and taskbar
            foreach (var l in alt)
            {
                string cls = Win32.ClassOf((IntPtr)long.Parse(l[..l.IndexOf(' ')], CultureInfo.InvariantCulture));
                Assert.IsFalse(cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" or "MSCTFIME UI" or "Default IME" or "Button" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland", "a window of Windows' own is offered: " + cls);
            }
        }
        finally { Host.Kill(p); foreach (var o in other) o.Dispose(); try { File.Delete(ps); } catch (IOException) { } }
    }
}

/// <summary>The whole of Alt+Tab at once, with Mantle as the shell of the cloud PC: a key pressed through Windows, Mantle's
/// window, a click on a tile, the window in front.</summary>
[TestClass]
public class SwitcherLiveTests
{
    static IntPtr Shown(LiveShell m) => Win32.WindowsOf(m.Proc.Id, "Mantle switcher").FirstOrDefault(h => FrameProbe.GetWindowRect(h, out var r) && r.Left >= 0 && r.Left < FrameProbe.ScreenW && r.Top >= 0 && r.Top < FrameProbe.ScreenH && r.Right - r.Left > 100);

    /// SWI-078
    [TestMethod]
    [Timeout(300000)]
    public void A_click_on_a_tile_brings_that_window_to_the_front_and_the_keys_do_too()
    {
        Win32.DpiAware();
        string exe = MarkedKeys.App();
        using var a = new Host.Fixture("Alpha", 40, 160, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Bravo", 480, 160, exe: Host.Fixture.NativeB);
        using var m = new LiveShell("switch", exe: exe);
        var parts = new Parts();
        try
        {
            Host.LogContains(() => m.Log, "the switcher window draws", "the switcher's own drawing check never passed", 40000);
            void Front(Host.Fixture f)
            {
                FrameProbe.GetWindowRect(f.Hwnd, out var r);
                Hand.Click((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == f.Hwnd, 4000), "a click did not bring " + f.Title + " to the front");
                Thread.Sleep(200);
            }
            foreach (var round in new[] { 1, 2, 3 })
                parts.Do("click-" + round, () => {
                    Front(a); Front(b);
                    MarkedKeys.Key(MarkedKeys.Alt, true);
                    try
                    {
                        MarkedKeys.Tap(MarkedKeys.Tab);
                        Assert.IsTrue(Host.Until(() => Shown(m) != IntPtr.Zero, 5000, 20), "Alt+Tab did not bring Mantle's switcher");
                        Thread.Sleep(400);
                        Host.Screenshot("sw-live-" + round);
                        // back on Bravo first, so that only the click can choose Alpha
                        MarkedKeys.Key(MarkedKeys.Shift, true); MarkedKeys.Tap(MarkedKeys.Tab); MarkedKeys.Key(MarkedKeys.Shift, false);
                        Thread.Sleep(400);
                        var t = Host.Uia.FromHandle(Shown(m)).FindFirstDescendant(cf => cf.ByName("Alpha").And(cf.ByControlType(ControlType.ListItem)));
                        Assert.IsNotNull(t, "no tile for the window");
                        var r = t!.BoundingRectangle;
                        Hand.Click(r.X + r.Width / 2, r.Y + r.Height / 2);
                        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == a.Hwnd, 4000, 20), "the window clicked did not come to the front: " + Host.InFront(m.Proc));
                        Assert.IsTrue(Host.Until(() => Shown(m) == IntPtr.Zero, 3000, 20), "the switcher stayed after the click");
                    }
                    finally { MarkedKeys.Key(MarkedKeys.Alt, false); }
                    Thread.Sleep(300);
                    Assert.AreEqual(a.Hwnd, Win32.GetForegroundWindow(), "letting go of Alt after the click went somewhere else");
                    FrameProbe.Tap(0x4B);
                    Assert.IsTrue(Host.Until(() => a.Keys.Contains(0x4B), 3000), "it does not get the keys");
                });
            parts.Do("keys", () => {
                Front(a); Front(b);
                MarkedKeys.Key(MarkedKeys.Alt, true); MarkedKeys.Tap(MarkedKeys.Tab);
                try { Assert.IsTrue(Host.Until(() => Shown(m) != IntPtr.Zero, 5000, 20), "Alt+Tab did not bring Mantle's switcher"); }
                finally { MarkedKeys.Key(MarkedKeys.Alt, false); }
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == a.Hwnd, 4000, 20), "letting go of Alt did not switch");
                Assert.IsTrue(Host.Until(() => Shown(m) == IntPtr.Zero, 3000, 20), "the switcher stayed");
            });
        }
        finally { MarkedKeys.LetGo(); }
        parts.Judge();
    }
}
