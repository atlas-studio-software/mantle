using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarFrame;

/// <summary>The bar's window ends at its islands: a click above one or between two goes to the app under it, at rest, while the
/// bar moves and at another scale, and the shadow round the islands goes with the bar.</summary>
[TestClass]
public class BarShapeTests
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out Win32.RECT r);
    const string Shade = "Mantle shadow (bar)";

    string? _dir;

    [TestCleanup]
    public void Cleanup()
    {
        if (_dir != null) foreach (string l in FrameProbe.Log(_dir).Split('\n').Where(l => l.Contains(" on top: ", StringComparison.Ordinal))) Console.WriteLine("the app said: " + l.Trim());
        if (FrameProbe.PrimaryScale() != 100) { FrameProbe.SetScale(100); Thread.Sleep(3000); }
        FrameProbe.CursorAway();
        Host.KillAll();
    }

    static string Tail(string dir, int n = 25) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - n))); }

    /// A window by its class, title and place in the order, never by a number alone.
    static string Who(IntPtr h) => $"a {Win32.ClassOf(h)} window \"{Win32.Title(h)}\" ({(ZOrder.IsTopmost(h) ? "always on top" : "an ordinary one")})";

    /// Who has the bar's place, and what the app said about being on top.
    static string Order(IntPtr top, IntPtr bar, string dir) => $"There is {Who(top)}; the bar is {Who(bar)}. It said:\n"
        + string.Join("\n", FrameProbe.Log(dir).Split('\n').Where(l => l.Contains("bar on top", StringComparison.Ordinal) || l.Contains("bar raise", StringComparison.Ordinal))) + "\nLog:\n" + Tail(dir);

    /// The bar has this point; a raise after a click elsewhere may take one beat of its clock.
    static void IsTheBars(string what, int x, int y, IntPtr bar, string dir)
    {
        IntPtr top = FrameProbe.TopAt(x, y);
        if (top == bar) return;
        string at = Order(top, bar, dir);
        bool late = Host.Until(() => FrameProbe.TopAt(x, y) == bar, 2500);
        Assert.IsTrue(late, $"{what} is not the bar's. {at}");
        Console.WriteLine($"{what} was covered for a moment. {at}");
    }

    /// What the shadow took of the frames of each reveal and hide, as the app said it. The first reveal is printed and not judged:
    /// it comes seconds after the start, and on a cloud PC still busy with that the bar itself gets only a frame or two of it.
    static void ShadowCost(string dir, int moves)
    {
        Host.Until(() => FrameProbe.Count(dir, "bar shadow (") >= moves, 3000);
        var m = Regex.Matches(FrameProbe.Log(dir), @"bar shadow \((up|down)\): (\d+) frames, median ([\d.]+) ms, worst ([\d.]+) ms");
        foreach (Match x in m) Console.WriteLine(x.Value);
        Assert.IsTrue(m.Count >= moves, $"{m.Count} of {moves} moves said what the shadow took. Log:\n" + Tail(dir));
        double V(Match x, int i) => double.Parse(x.Groups[i].Value, CultureInfo.InvariantCulture);
        foreach (Match x in m.Skip(1))
        {
            Assert.IsTrue(V(x, 2) >= 3, "the shadow did not go with the bar: " + x.Value);
            Assert.IsTrue(V(x, 3) <= 4 && V(x, 4) <= 16, "the shadow takes too much of a frame: " + x.Value);
        }
    }

    /// The islands as the app last said them, on the screen (px).
    static Rectangle[] Islands(string dir, double s)
    {
        var m = Regex.Matches(FrameProbe.Log(dir), @"left ([\d.]+)\+([\d.]+), dock ([\d.]+)\+([\d.]+)[^\r\n]*?, right ([\d.]+)\+([\d.]+) in a");
        Assert.AreNotEqual(0, m.Count, "the bar never said where its islands are. Log:\n" + Tail(dir));
        double N(int i) => double.Parse(m[^1].Groups[i].Value, CultureInfo.InvariantCulture);
        int h = FrameProbe.ScreenH;
        return new[] { 1, 3, 5 }.Select(i => Rectangle.FromLTRB((int)((12 + N(i)) * s), h - (int)(56 * s), (int)((12 + N(i) + N(i + 1)) * s), h - (int)(12 * s))).ToArray();
    }

    /// A press at each place beside the islands puts the app under it in front, whichever app was there before.
    static void ClicksGoThrough(string what, IntPtr bar, string dir, double s, Host.Fixture under, Host.Fixture other)
    {
        var i = Islands(dir, s);
        Console.WriteLine($"{what}: islands {string.Join("  ", i)}");
        int mid = i[0].Top + i[0].Height / 2, up = i[0].Top - (int)(20 * s);
        var beside = new List<(string, Point)> {
            ("above the M", new(i[0].Left + i[0].Width / 2, up)), ("above the dock", new(i[1].Left + i[1].Width / 2, up)), ("above the clock", new(i[2].Right - 40, up)),
            ("between the dock and the status island", new((i[1].Right + i[2].Left) / 2, mid)) };
        if (i[1].Left - i[0].Right > 20) beside.Add(("between the M and the dock", new((i[0].Right + i[1].Left) / 2, mid)));
        foreach (var (where, p) in beside)
        {
            ZOrder.Click(80, 110);
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == other.Hwnd, 3000), "the other window is not in front");
            FrameProbe.MoveTo(p.X, p.Y); Thread.Sleep(60);
            IntPtr top = FrameProbe.TopAt(p.X, p.Y);
            Mouse.Down(MouseButton.Left); Thread.Sleep(40); Mouse.Up(MouseButton.Left);
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == under.Hwnd, 2500, 30),
                $"{what}, {where}: the click at {p} did not reach the app under it; there was {(top == bar ? "the bar" : top == under.Hwnd ? "that app" : Who(top))}. Log:\n" + Tail(dir));
        }
        for (int n = 0; n < 3; n++)
            IsTheBars($"{what}: island {n}", i[n].Left + i[n].Width / 2, mid, bar, dir);
        foreach (var (x, side) in new[] { (i[0].Left + 6, "left"), (i[2].Right - 6, "right") })
            IsTheBars($"{what}: the {side} end", x, mid, bar, dir);
    }

    static void Behind(Host.Fixture under, Host.Fixture other)
    {
        SetWindowPos(under.Hwnd, IntPtr.Zero, 0, FrameProbe.ScreenH - 400, FrameProbe.ScreenW, 400, 0x0004 | 0x0010);
        SetWindowPos(other.Hwnd, IntPtr.Zero, 10, 10, 300, 200, 0x0004 | 0x0010);
    }

    /// BAR-004, BAR-007
    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void A_click_beside_an_island_goes_to_the_app_under_it_and_one_on_an_island_does_not(string theme)
    {
        string dir = _dir = FrameProbe.NewDir("shape-" + theme);
        using var app = BarApp.Launch("shape-" + theme, theme, extra: new[] { "--bench-out=" + dir });
        using var under = new Host.Fixture("Under", 40, 300, exe: Host.Fixture.Native);
        using var other = new Host.Fixture("Other", 40, 60, exe: Host.Fixture.NativeB);
        Behind(under, other);
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar shape: the window ends at its islands", 8000), "the window has no shape. Log:\n" + Tail(dir));
        Thread.Sleep(1500);
        Assert.IsTrue(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, Shade)), "the islands have no shadow. Log:\n" + Tail(dir));
        Host.Screenshot("bar-shape-" + theme);
        ClicksGoThrough("at 100 %", bar, dir, 1, under, other);
        // the M: its tip shows whole above the island, and a press there is the bar's
        var m = Islands(dir, 1)[0];
        FrameProbe.MoveTo(m.Left + 22, m.Top + 22);
        Thread.Sleep(1600);
        Host.Screenshot("bar-shape-tip-" + theme);
        ZOrder.Click(80, 110);
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == other.Hwnd, 3000), "the other window is not in front");
        ZOrder.Click(m.Left + 22, m.Top + 22);
        Thread.Sleep(700);
        Assert.AreNotEqual(under.Hwnd, Win32.GetForegroundWindow(), "a click on the M went to the app under it");
        ZOrder.Click(m.Left + 22, m.Top + 22);
        if (theme == "dark") return;
        Thread.Sleep(700);
        FrameProbe.SetScale(150);
        Assert.IsTrue(FrameProbe.LogHas(dir, "at 150 %", 8000), "the bar did not hear the scale. Log:\n" + Tail(dir));
        Thread.Sleep(2500);
        Behind(under, other);
        Host.Screenshot("bar-shape-150");
        ClicksGoThrough("at 150 %", bar, dir, 1.5, under, other);
    }

    /// BAR-004: while the bar comes and goes nothing above it is taken from the app there, and the shadow comes and goes with it.
    [TestMethod]
    public void A_bar_that_comes_and_goes_takes_only_its_islands_and_its_shadow_goes_with_it()
    {
        FrameProbe.CursorAway();
        string dir = _dir = FrameProbe.NewDir("shape-hover");
        using var app = BarApp.Launch("shape-hover", "light", wait: false, env: new Dictionary<string, string> { ["MANTLE_TEST_HOVER"] = "1" }, extra: new[] { "--bench-out=" + dir });
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: at rest", 20000), "the hover bar never came to rest hidden. Log:\n" + Tail(dir));
        using var under = new Host.Fixture("Under", 40, 300, exe: Host.Fixture.Native);
        using var other = new Host.Fixture("Other", 40, 60, exe: Host.Fixture.NativeB);
        Behind(under, other);
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle), shade = FrameProbe.Find(app.Proc.Id, Shade);
        Assert.AreNotEqual(IntPtr.Zero, shade, "no window for the shadow");
        Assert.IsFalse(FrameProbe.Showing(shade), "the shadow of a hidden bar is on the screen");
        for (int round = 0; round < 2; round++)
        {
            FilmStrip? film = round == 1 ? new FilmStrip(new Rectangle(0, FrameProbe.ScreenH - 130, 220, 130)) : null;
            FrameProbe.CursorToEdge();
            Assert.IsTrue(Host.Until(() => FrameProbe.Showing(bar), 3000, 10), "the bar did not come up. Log:\n" + Tail(dir));
            var i = Islands(dir, 1);
            var t = System.Diagnostics.Stopwatch.StartNew();
            int looks = 0;
            while (t.ElapsedMilliseconds < 900)
            {
                foreach (var r in i)
                    Assert.AreEqual(under.Hwnd, FrameProbe.TopAt(r.Left + r.Width / 2, r.Top - 20), $"{t.ElapsedMilliseconds} ms after it came, 20 px above an island is not the app's");
                looks++;
            }
            Console.WriteLine($"round {round}: {looks} looks while it rose");
            film?.Done().Save("bar-shape-rise", 14);
            Assert.IsTrue(FrameProbe.Showing(shade), "the bar is up without its shadow. Log:\n" + Tail(dir));
            foreach (var r in i) Assert.AreEqual(bar, FrameProbe.TopAt(r.Left + r.Width / 2, r.Top + 22), "an island is not the bar's once it is up");
            Assert.AreNotEqual(0, GetWindowRgnBox(bar, out var box), "the bar has no shape");
            FrameProbe.GetWindowRect(bar, out var w);
            Assert.AreEqual(i[0].Top - w.Top, box.Top, 2, "the shape does not begin at the islands");
            Host.Screenshot("bar-shape-up-" + round);
            film = round == 1 ? new FilmStrip(new Rectangle(0, FrameProbe.ScreenH - 130, 220, 130)) : null;
            FrameProbe.CursorAway();
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(bar), 5000, 20), "the bar did not go. Log:\n" + Tail(dir));
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(shade), 200, 10), "the shadow stayed when the bar had gone. Log:\n" + Tail(dir));
            film?.Done().Save("bar-shape-sink", 10);
        }
        ShadowCost(dir, 4);
        Assert.IsFalse(FrameProbe.Log(dir).Contains("was not drawn by Windows", StringComparison.Ordinal), "the shadow failed. Log:\n" + Tail(dir));
    }
}
