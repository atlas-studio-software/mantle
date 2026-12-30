using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Mantle.UiTests.BarFrame;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Osd;

/// <summary>The volume pop-up where a person used to look: a press on the empty part of the pill, the panel under another
/// topmost window, a change of scale while it is up, and a click on the shadow beside the panel. The volumes are made up;
/// nothing is read from or sent to Windows.</summary>
[TestClass]
public class OsdHandTests
{
    const string Title = "Mantle volume";
    const string Apps = "\"sessions\":[{\"key\":\"music\",\"name\":\"Tunes\",\"active\":true,\"level\":80,\"muted\":false},{\"key\":\"call\",\"name\":\"Chatter\",\"active\":true,\"level\":45,\"muted\":true}]";

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    static void OnTop(IntPtr h) => SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x4000);

    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out Win32.RECT r);
    static IntPtr Hwnd(BarApp app) => FrameProbe.Find(app.Proc.Id, Title);
    static Win32.RECT Rect(IntPtr h) { FrameProbe.GetWindowRect(h, out var r); return r; }
    static double Scale(IntPtr h) => Win32.GetDpiForWindow(h) / 96.0;

    static (BarApp App, string Dir) Launch(string profile, string osd)
    {
        Win32.DpiAware();
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture[..^1] + "," + Apps + "}", ["MANTLE_TEST_OSD"] = osd };
        var app = BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir });
        Host.Started(() => FrameProbe.Log(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "surface osd: made at start, hidden and parked", 20000), "the pop-up was not made at start. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
        return (app, dir);
    }

    static void Second(BarApp app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile)}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    static AutomationElement Pill(BarApp app, string dir)
    {
        Second(app, "--test-surface=show:osd");
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(Hwnd(app)), 6000), "the pop-up is not on screen. Log:\n" + Tail(dir));
        return Host.Uia.FromHandle(Hwnd(app));
    }

    static AutomationElement Part(AutomationElement w, string id, string dir)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 4000);
        Assert.IsNotNull(e, "no \"" + id + "\" in the pop-up. Log:\n" + Tail(dir));
        return e!;
    }

    /// OSD-035
    [TestMethod]
    public void A_press_on_the_empty_part_of_the_pill_reaches_it_and_changes_nothing()
    {
        var (app, dir) = Launch("osd-hand-press", "");
        using var _ = app;
        var w = Pill(app, dir);
        IntPtr h = Hwnd(app);
        var num = Part(w, "num", dir);
        string before = num.Name;
        var r = Rect(h); double s = Scale(h);
        // the pane is 18 DIP inside its window; 4 DIP under its upper edge there is no control
        var at = new Point((r.Left + r.Right) / 2, r.Top + (int)(22 * s));
        foreach (var id in new[] { "level", "glyph", "more" })
            Assert.IsFalse(Part(w, id, dir).BoundingRectangle.Contains(at) && id != "level", "a button is there, the test needs another spot");
        QsClick.Clear(at, app.Proc.Id, "the pill");
        FrameProbe.MoveTo(at.X, at.Y);
        Mouse.Down(MouseButton.Left); Thread.Sleep(60); Mouse.Up(MouseButton.Left);
        Assert.IsTrue(FrameProbe.LogHas(dir, "DIP on the pane", 2000), "the press did not reach the pill. Log:\n" + Tail(dir));
        Assert.AreEqual(before, num.Name, "a press on the empty part changed the level");
        Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "a press on the pill took the keyboard");
        var sw = Stopwatch.StartNew();
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 6000, 15), "the pill stayed. Log:\n" + Tail(dir));
        Console.WriteLine($"PRESS: gone {sw.ElapsedMilliseconds} ms after the pointer left");
        Assert.IsTrue(sw.ElapsedMilliseconds > 1200, "its time did not start again");
    }

    /// OSD-094
    [DataTestMethod, DataRow(false), DataRow(true)]
    public void A_panel_another_window_covers_is_raised_once_and_else_taken_down_with_the_reason(bool stays)
    {
        var (app, dir) = Launch("osd-hand-covered-" + (stays ? "stays" : "once"), "{\"level\":62,\"ms\":8000}");
        using var _ = app;
        using var cover = new Host.Fixture("Cover", 40, 60, exe: Host.Fixture.Native);
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        int top = Rect(bar).Top + (int)(56 * Scale(bar));
        // over the whole place the panel can take, and not over the bar
        SetWindowPos(cover.Hwnd, IntPtr.Zero, FrameProbe.ScreenW / 2 - 330, top - 480, 660, 472, 0x0004 | 0x0010);
        var vol = app.Find("bar.volume");
        Assert.IsTrue(Host.Until(() => vol.Name == "Volume 62%", 8000), "the speaker is named \"" + vol.Name + "\"");
        var vr = vol.BoundingRectangle; var at = new Point(vr.Left + vr.Width / 2, vr.Top + vr.Height / 2);
        QsClick.Clear(at, app.Proc.Id, "bar.volume");
        using var stop = new CancellationTokenSource();
        int times = 0;
        long covered = -1;   // ms from the panel on the screen to the cover over it
        var over = new Thread(() =>
        {
            while (!stop.IsCancellationRequested && !FrameProbe.Showing(Hwnd(app))) Thread.Sleep(4);
            if (!stays)
            {
                // soon after it shows: the app looks only for a moment whether something covers the panel, and then never again
                var sw = Stopwatch.StartNew();
                Thread.Sleep(15); OnTop(cover.Hwnd); times++;
                while (!ZOrder.IsTopmost(cover.Hwnd) && sw.ElapsedMilliseconds < 1000) Thread.Sleep(1);   // OnTop only asks: the cover's own thread does it
                Volatile.Write(ref covered, sw.ElapsedMilliseconds);
                return;
            }
            while (!stop.IsCancellationRequested) { OnTop(cover.Hwnd); times++; Thread.Sleep(3); }
        }) { IsBackground = true };
        over.Start();
        try
        {
            Mouse.RightClick(at);
            if (!stays)
            {
                Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: opened by a right click on the speaker", 6000), "the panel did not open. Log:\n" + Tail(dir));
                Assert.IsTrue(over.Join(3000), "the other window never came over the panel");
                long after = Volatile.Read(ref covered);
                Console.WriteLine($"COVERED ONCE: {after} ms after the panel showed");
                if (after > 50) Assert.Inconclusive($"the other window came over the panel only {after} ms after it showed, maybe after the app's look: this try proves nothing");
                IntPtr h = Hwnd(app); var r = Rect(h);
                Assert.IsTrue(FrameProbe.Showing(h), "the panel is not on screen. Log:\n" + Tail(dir));
                Assert.AreEqual(h, FrameProbe.TopAt((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), $"covered once, {after} ms after it showed, the panel is still under the other window. Log:\n" + Tail(dir));
                Assert.AreEqual(1, times, "the other window covered it once");
                Host.Screenshot("osd-hand-raised");
                return;
            }
            Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: not seen on the screen: another window stayed in front of it", 6000), "nothing said the panel is covered. Log:\n" + Tail(dir));
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 3000), "a panel nobody can see is still up. Log:\n" + Tail(dir));
            stop.Cancel(); over.Join(2000);
            AutomationElement? why = null;
            Assert.IsTrue(Host.Until(() => (why = Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(app.Proc.Id))
                .SelectMany(x => x.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))).FirstOrDefault(x => (x.Name ?? "").Contains("nother window stayed in front of it", StringComparison.Ordinal))) != null, 6000, 150),
                "Quick Settings does not say why. Log:\n" + Tail(dir));
            Host.Screenshot("osd-hand-covered");
            Console.WriteLine("COVERED: " + why!.Name);
        }
        finally { stop.Cancel(); }
    }

    /// OSD-102
    [TestMethod]
    public void A_change_of_scale_puts_it_over_the_bar_again()
    {
        Win32.DpiAware();
        if (FrameProbe.PrimaryScale() != 100) Assert.Inconclusive("the cloud PC did not start at 100 %");
        var (app, dir) = Launch("osd-hand-scale", "{\"level\":62,\"ms\":15000}");
        using var _ = app;
        string Say = "";
        bool Right(double s)
        {
            IntPtr h = Hwnd(app), bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
            if (!FrameProbe.Showing(h) || bar == IntPtr.Zero) { Say = "not on screen"; return false; }
            var r = Rect(h); double edge = Rect(bar).Top + 56 * Scale(bar);
            var c = new Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
            Say = $"{r.Left},{r.Top}..{r.Right},{r.Bottom} at {Scale(h)}, the bar's edge at {edge}, screen {FrameProbe.ScreenW}, on top {FrameProbe.TopAt(c.X, c.Y) == h}";
            return Math.Abs(r.Right - r.Left - 324 * s) <= 3 && Math.Abs(r.Bottom - edge) <= 3 && Math.Abs(c.X - FrameProbe.ScreenW / 2.0) <= 3 && FrameProbe.TopAt(c.X, c.Y) == h;
        }
        try
        {
            Pill(app, dir);
            Assert.IsTrue(Host.Until(() => Right(1), 4000, 50), "at 100 %: " + Say);
            string ok = FrameProbe.SetScale(150);
            Assert.IsTrue(ok.StartsWith("ok", StringComparison.Ordinal), "the scale did not change: " + ok);
            Assert.IsTrue(Host.Until(() => Right(1.5), 8000, 50), "shown while the scale went to 150 %: " + Say + "\n" + Tail(dir));
            Thread.Sleep(600);
            Assert.IsTrue(Right(1.5), "it moved off again: " + Say);
            Host.Screenshot("osd-hand-150");
            Console.WriteLine("SCALE 150: " + Say);
            Second(app, "--test-surface=hide:osd");
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 4000), "it did not hide");
            FrameProbe.SetScale(100);
            Thread.Sleep(1500);
            Pill(app, dir);
            Assert.IsTrue(Host.Until(() => Right(1), 4000, 50), "shown after a change it was hidden for: " + Say + "\n" + Tail(dir));
        }
        finally { FrameProbe.SetScale(100); }
    }

    /// OSD-109
    [TestMethod]
    public void A_click_on_the_shadow_beside_the_panel_goes_to_the_app_under_it()
    {
        var (app, dir) = Launch("osd-hand-shadow", "{\"level\":62,\"ms\":15000}");
        using var _ = app;
        using var under = new Host.Fixture("Under", 40, 60, exe: Host.Fixture.Native);
        using var other = new Host.Fixture("Other", 40, 60, exe: Host.Fixture.NativeB);
        var w = Pill(app, dir);
        IntPtr h = Hwnd(app);
        var r = Rect(h);
        SetWindowPos(under.Hwnd, IntPtr.Zero, r.Left - 200, r.Top - 300, r.Right - r.Left + 400, r.Bottom - r.Top + 300, 0x0004 | 0x0010);
        SetWindowPos(other.Hwnd, IntPtr.Zero, 10, 10, 200, 160, 0x0004 | 0x0010);
        void Beside(string what)
        {
            var q = Rect(h); double s = Scale(h);
            Assert.AreEqual(h, FrameProbe.TopAt((q.Left + q.Right) / 2, (q.Top + q.Bottom) / 2), what + ": a click on it does not reach it");
            foreach (var (side, p) in new[] { ("left", new Point(q.Left + (int)(12 * s), (q.Top + q.Bottom) / 2)), ("right", new Point(q.Right - (int)(12 * s), (q.Top + q.Bottom) / 2)), ("above", new Point((q.Left + q.Right) / 2, q.Top + (int)(11 * s))) })
            {
                ZOrder.Click(80, 110);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == other.Hwnd, 3000), "the other window is not in front");
                FrameProbe.MoveTo(p.X, p.Y); Thread.Sleep(80);
                IntPtr top = FrameProbe.TopAt(p.X, p.Y);
                string hit = top == under.Hwnd ? "the app under it" : top == h ? "the pop-up" : top == other.Hwnd ? "the other app" : "window " + top;
                int kind = GetWindowRgnBox(h, out var cut);
                Mouse.Down(MouseButton.Left); Thread.Sleep(40); Mouse.Up(MouseButton.Left);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == under.Hwnd, 2500, 30), $"{what}, {side}: the click on the shadow did not reach the app under it. At {p.X},{p.Y} is {hit}; the pop-up is {q.Left},{q.Top}..{q.Right},{q.Bottom}, cut to {cut.Left},{cut.Top}..{cut.Right},{cut.Bottom} (kind {kind}); in front: {(Win32.GetForegroundWindow() is var f && f == other.Hwnd ? "still the other app" : f == h ? "the pop-up" : "window " + f)}. Log:\n" + Tail(dir));
                Assert.IsTrue(FrameProbe.Showing(h), $"{what}, {side}: the pop-up went. Log:\n" + Tail(dir));
            }
        }
        Thread.Sleep(500);
        Host.Screenshot("osd-hand-shadow-pill");
        Beside("the pill");
        Part(w, "more", dir).AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => Math.Abs(Rect(h).Right - Rect(h).Left - 384 * Scale(h)) <= 2, 4000), "the panel did not open. Log:\n" + Tail(dir));
        Thread.Sleep(500);
        Host.Screenshot("osd-hand-shadow");
        Beside("the panel");
    }
}
