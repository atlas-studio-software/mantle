using System.Drawing;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clipboard;

/// The checks a person would make at the clipboard panel with their eyes and a watch.
public partial class ClipboardPanelTests
{
    [TestMethod]   // CLIP-073
    [DataRow("dark")]
    [DataRow("light")]
    public void Over_a_colourful_window_it_is_glass_with_clear_corners_and_no_flat_flash(string theme)
    {
        using var under = new Host.Fixture("Clip colours", 40, 40, Host.Fixture.Native);
        SetWindowPos(under.Hwnd, IntPtr.Zero, 40, 40, 900, 640, 0x14);
        using var r = Rig.Up("uitest-clip-colours-" + theme, [Text(3, "Alpha"), Text(2, "Beta"), Text(1, "Gamma")], theme);
        var b = r.Get("clip.panel").BoundingRectangle;
        r.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        SetWindowPos(under.Hwnd, IntPtr.Zero, b.X - 80, b.Y - 60, b.Width + 160, Math.Min(b.Height + 120, 640), 0x14);
        Thread.Sleep(400);
        Frames.Paint(under.Hwnd, b.Width + 160, 700);
        var mon = Win32.MonitorRect(r.App.Hwnd);
        PointTo(new Point(mon.Left + (mon.Right - mon.Left) / 2, mon.Top + 200));
        Thread.Sleep(300);

        // it comes in as itself: no moment in which its middle is one flat colour, unlike both the window under it and the panel
        var strip = new Rectangle(b.X + 20, b.Y + 8, b.Width - 40, 60);
        var f = Frames.Burst(strip, 3000, () => ClipboardSurfaceTests.Second(r.App, "--test-chord=Win+V"));
        double travel = Frames.Travel(f);
        Console.WriteLine($"CLIP-IN {theme}: {f.Count - 2} between, travel {travel:0.00}");
        Assert.IsTrue(Frames.Apart(f[0], f[^1]) > 5, "the panel did not come");
        double Spread(byte[] p) { double s = 0, q = 0; int n = p.Length / 4; for (int i = 0; i < p.Length; i += 4) { double l = (p[i] + p[i + 1] + p[i + 2]) / 3.0; s += l; q += l * l; } return Math.Sqrt(q / n - s / n * (s / n)); }
        double least = f.Min(Spread), end = Math.Min(Spread(f[0]), Spread(f[^1]));
        Assert.IsTrue(least > end * 0.6, $"on its way in it was nearly one flat colour ({least:0.0}, at its flattest end {end:0.0})");

        var now = Win32.Grab(b.X - 80, b.Y - 60, b.Width + 160, b.Height + 120);
        int w = b.Width + 160;
        Host.Screenshot("clip-hand-colours-" + theme);
        double Hue(int x, int y, out double sat) { int i = ((y - b.Y + 60) * w + x - b.X + 80) * 4; var c = Color.FromArgb(now[i + 2], now[i + 1], now[i]); sat = c.GetSaturation(); return c.GetHue(); }
        foreach (int x in new[] { b.Left, b.Right - 1 })
            foreach (int step in new[] { 1, -1 })
            {
                // the corner pixel against the one 30 above or below the panel in the same stripe
                int at = step > 0 ? b.Top : b.Bottom - 1, far = step > 0 ? b.Top - 30 : b.Bottom + 29;
                double a = Hue(x, far, out double s1), c = Hue(x, at, out double s2), d = Math.Abs(a - c);
                Console.WriteLine($"CLIP-CORNER {theme}: {x},{at} hue {c:0} sat {s2:0.00}, outside {a:0} sat {s1:0.00}");
                Assert.IsTrue(s1 < 0.15 || d is < 30 or > 330, $"the corner at {x},{at} has not the colour under it: hue {c:0}, outside {a:0}");
            }
    }

    [TestMethod]   // CLIP-064, 072
    public void Without_the_keyboard_the_notice_stays_and_a_file_and_a_folder_have_their_own_pictures()
    {
        using var r = Rig.Up("uitest-clip-hand-stay", [FilesOf(2, "Plan.txt", "Photos"), Text(1, "Alpha")], keys: "refused", open: false);
        r.Open(click: false);
        r.Is(() => r.Name("clip.note.t").StartsWith("No keyboard. ", StringComparison.Ordinal), "no notice");
        Host.Screenshot("clip-hand-files");
        var row = r.Get("clip.row.0").BoundingRectangle;
        var names = r.Get("clip.row.0").FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text));
        var file = names.First(t => t.Name == "Plan.txt").BoundingRectangle;
        var folder = names.First(t => t.Name == "Photos").BoundingRectangle;
        // the little picture stands right before its name
        byte[] Icon(Rectangle n) => Win32.Grab(n.X - 22, n.Y + n.Height / 2 - 9, 20, 18);
        Assert.IsTrue(file.X - 22 >= row.X && folder.X - 22 >= row.X, "no room for a picture before the name");
        foreach (var (what, px) in new[] { ("file", Icon(file)), ("folder", Icon(folder)) })
            Assert.IsTrue(Enumerable.Range(0, 360).Select(i => px[i * 4 + 1]).Distinct().Count() > 6, "no picture before the " + what);
        Assert.IsTrue(Frames.Apart(Icon(file), Icon(folder)) > 2, "a file and a folder have the same picture");
        for (int i = 0; i < 9; i++)                                        // the short notices go after 6 s; this one is said for as long as it is true
        {
            Thread.Sleep(10000);
            Assert.IsTrue(r.Name("clip.note.t").StartsWith("No keyboard. ", StringComparison.Ordinal), $"the notice was gone after {(i + 1) * 10} s");
        }
    }
}
