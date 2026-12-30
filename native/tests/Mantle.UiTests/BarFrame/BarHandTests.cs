using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Mantle.UiTests;

/// <summary>That the bar comes back to its place after a start, however it was moved in the first seconds.</summary>
[TestClass]
public class BarHandTests
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    const uint NoSize = 1, NoZ = 4, NoActivate = 0x10;

    [TestCleanup]
    public void Cleanup()
    {
        if (FrameProbe.PrimaryScale() != 100) { FrameProbe.SetScale(100); Thread.Sleep(3000); }
        FrameProbe.CursorAway();
        Host.KillAll();
    }

    static string Tail(string dir, int n = 25) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - n))); }
    static Rectangle RectOf(IntPtr h) => FrameProbe.GetWindowRect(h, out var r) ? new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : Rectangle.Empty;

    static (BarApp App, IntPtr Hwnd, string Dir) Hover(string tag, string theme = "light", params (string, string)[] env)
    {
        FrameProbe.CursorAway();
        string dir = FrameProbe.NewDir(tag);
        var e = new Dictionary<string, string> { ["MANTLE_TEST_HOVER"] = "1" };
        foreach (var (k, v) in env) e[k] = v;
        var app = BarApp.Launch("frame-" + tag, theme, wait: false, env: e, extra: new[] { "--bench-out=" + dir });
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: at rest", 20000), "the hover bar never came to rest hidden. Log:\n" + Tail(dir));
        IntPtr h = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        Assert.AreNotEqual(IntPtr.Zero, h, "no bar window");
        return (app, h, dir);
    }

    /// BAR-151, CORE-017: Windows may still move its own things after a sign-in, so the bar is placed again at 300 ms, 1.5 s
    /// and 6 s. Here the test is what moves the bar, between the last two.
    [TestMethod]
    public void A_bar_that_is_moved_just_after_a_start_is_put_back_at_6_s()
    {
        var (app, h, dir) = Hover("hand-settle", env: ("MANTLE_TEST_SETTLE", "1"));
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar placed (1.5 s after start)", 10000), "no second placing after the start. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.Log(dir).Contains("bar placed (300 ms after start)", StringComparison.Ordinal), "no first placing after the start. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("bar placed (6 s after start)", StringComparison.Ordinal), "this PC was too slow: the third placing is already past");
        var was = RectOf(h);
        Assert.IsTrue(SetWindowPos(h, IntPtr.Zero, was.X + 40, was.Y - 200, 0, 0, NoSize | NoZ | NoActivate), "the bar's window could not be moved");
        Assert.AreEqual(new Rectangle(was.X + 40, was.Y - 200, was.Width, was.Height), RectOf(h), "the bar is not where the test put it");
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar placed (6 s after start)", 10000), "no third placing after the start. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => RectOf(h) == was, 2000), $"the bar was left at {RectOf(h)}, its place is {was}. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Showing(h), "placing a hidden bar showed it");
        Assert.AreEqual(3, Regex.Matches(FrameProbe.Log(dir), @"bar placed \([^)\r\n]* after start\)").Count, "not placed three times. Log:\n" + Tail(dir));
    }
}
