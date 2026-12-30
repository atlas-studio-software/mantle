using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Mantle.UiTests.OnTop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarTasks;

/// <summary>
/// Keep on top from the bar's right-click menu, as it is seen: which of an app's windows it takes, the line while it runs
/// and why it failed, the lit pin of "Stop keeping on top", and the badge's size on the icon. A made-up Windows answers
/// (MANTLE_TEST_ONTOP_FAKE=1: no window is changed); MANTLE_TEST_ONTOP_FIRST makes it think for 2 s and refuse the first one, once.
/// </summary>
public partial class StripTests
{
    /// ONTOP-004, 005, 006, 007, 008.
    [TestMethod]
    public void Keep_on_top_takes_the_window_in_front_says_how_it_goes_and_lights_its_pin()
    {
        const string profile = "uitest-strip-ontop", no = "the made-up Windows said no";
        _profile = profile;
        string tag = Guid.NewGuid().ToString("N")[..6];
        var pins = PinFolder("ontop-" + tag, ("Alpha Shell", PowerShellExe));
        string fx = Path.Combine(Path.GetTempPath(), "mantle-jl-fixture-" + tag + ".json");
        File.WriteAllText(fx, MenuFixture);
        using var app = BarApp.Launch(profile, env: new Dictionary<string, string> {
            ["MANTLE_TEST_PINS_DIR"] = pins, ["MANTLE_TEST_JUMPLIST"] = fx, ["MANTLE_TEST_ONTOP_FAKE"] = "1", ["MANTLE_TEST_ONTOP_FIRST"] = no });
        using var one = new Host.Fixture($"Strip ontop one {tag}", 60, 60);
        using var two = new Host.Fixture($"Strip ontop two {tag}", 120, 120);
        Func<string> log = () => LogSince(profile, 0);
        Host.LogContains(log, "bar tasks: keep on top: the pin state is known", "the strip never learned the keep-on-top state", 20000);

        // one window in front, then the other: neither "the first in the list" nor "the newest" is right by luck in both rounds
        void Round(Host.Fixture front, Host.Fixture other, bool refusedFirst)
        {
            Assert.IsTrue(ZOrder.Foreground(front.Hwnd), "the fixture could not take the foreground");
            Cell? c = null;
            Assert.IsTrue(Host.Until(() => (c = Named(Cells(app), front.Title)) is { Active: true }, 15000, 250), $"the app's button never followed the window in front; cells: {Describe(Cells(app))}");
            Click(c!, MouseButton.Right, app);
            var w = Menu(app, "Alpha Shell", profile);
            var row = Jl(w, "bar.jl.ontop");
            Assert.AreEqual("Keep on top", row.Name);
            Assert.AreEqual("Keep this window above all the others (Win+Ctrl+T does the same for the window in front)", row.HelpText);
            var plain = RowIcon(row);
            string On(Host.Fixture f) => $"would keep window {f.Hwnd.ToInt64()} on top; nothing in Windows changed";
            int asked = Count(log(), On(front)), others = Count(log(), On(other));
            row.Patterns.Invoke.Pattern.Invoke();
            if (refusedFirst)
            {
                // the line while it runs, then why it failed, with the menu still there to try again
                Assert.IsTrue(Host.Until(() => Note(w) == ("Keeping on top…", "quiet"), 1800, 50), $"the menu does not say it is at it: {Note(w)}");
                Assert.IsTrue(Host.Until(() => Note(w) == ("Keeping on top failed: " + no, "warn"), 5000, 50), $"the menu does not say why it failed: {Note(w)}; log: {Tail(log())}");
                Assert.IsTrue(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Alpha Shell menu")), "the menu closed on a refusal");
                Assert.IsFalse(Named(Cells(app), front.Title)!.Status.Contains("kept on top", StringComparison.Ordinal), "a refused window is shown as kept on top");
                Jl(w, "bar.jl.ontop").Patterns.Invoke.Pattern.Invoke();
            }
            Assert.IsTrue(Host.Until(() => Count(log(), On(front)) == asked + 1, 6000),
                "it was not the window in front that was kept on top; log: " + Tail(log()));
            Assert.AreEqual(others, Count(log(), On(other)), "the other window was kept on top too");
            Assert.IsTrue(MenuGone(app, "Alpha Shell"), "the menu stayed after it worked");
            Assert.IsTrue(Host.Until(() => (c = Named(Cells(app), front.Title))?.Status.Contains("kept on top", StringComparison.Ordinal) == true && PinX(c!) != null, 5000),
                "the button does not show the pin: " + Describe(Cells(app)));

            // the badge: a 13 DIP disc of the accent (the islands draw no ring round it)
            if (refusedFirst)
            {
                var pin = c!.E.FindFirstDescendant(cf => cf.ByAutomationId("bar.ontop.pin")).BoundingRectangle;
                double s = GetDpiForWindow(app.Hwnd) / 96.0;
                FrameProbe.CursorAway();
                double wide = 0;
                bool right = Host.Until(() => (wide = Disc(pin, s)) >= 11.5 && wide <= 14.5, 3000);
                Enlarged(pin, s, "strip-ontop-badge-enlarged");
                Assert.IsTrue(right, $"the badge's disc is {wide:0.0} DIP wide, not 13");
                Host.Screenshot("strip-ontop-badge");
            }

            Click(c!, MouseButton.Right, app);
            w = Menu(app, "Alpha Shell", profile);
            row = Jl(w, "bar.jl.ontop");
            Assert.AreEqual("Stop keeping on top", row.Name);
            Assert.AreEqual("Mantle keeps this window above the others (Win+Ctrl+T does the same for the window in front)", row.HelpText);
            Assert.AreEqual("kept on top", row.Properties.ItemStatus.ValueOrDefault);
            var lit = RowIcon(row);
            Assert.IsTrue(lit.Count > 5 && lit.Tint > plain.Tint + 0.25, $"the pin of \"Stop keeping on top\" is not lit: {lit}, before {plain}");
            row.Patterns.Invoke.Pattern.Invoke();
            Assert.IsTrue(Host.Until(() => Named(Cells(app), front.Title) is { } k && !k.Status.Contains("kept on top", StringComparison.Ordinal) && PinX(k) == null, 6000),
                "the button still shows the pin: " + Describe(Cells(app)));
            Assert.IsTrue(MenuGone(app, "Alpha Shell"), "the menu stayed after it stopped");
        }
        Round(one, two, refusedFirst: true);
        Round(two, one, refusedFirst: false);
    }

    static int Count(string log, string line) => log.Split(line).Length - 1;

    static (string Text, string Status) Note(AutomationElement menu)
    {
        var n = menu.FindFirstDescendant(cf => cf.ByAutomationId("bar.jl.note"));
        return n == null ? ("", "") : (n.Properties.Name.ValueOrDefault ?? "", n.Properties.ItemStatus.ValueOrDefault ?? "");
    }

    /// The icon column of a menu row (left of its words), once the pointer is off it.
    static OnTopToastTests.Ink RowIcon(AutomationElement row)
    {
        var r = row.BoundingRectangle;
        double s = r.Height / 30.0;   // a row is about 30 DIP tall: near enough to stay left of the words
        return OnTopToastTests.Ink.At(r.Left + 4 * s, r.Top + 4 * s, 24 * s, r.Height - 8 * s);
    }

    /// The badge and what is round it, ten times as big, saved for a person to look at.
    static void Enlarged(System.Drawing.Rectangle pin, double s, string name)
    {
        int n = (int)Math.Round(16 * s), side = 2 * n + 1;
        int left = pin.Left + pin.Width / 2 - n, top = pin.Top + pin.Height / 2 - n;
        var px = Win32.Grab(left, top, side, side);
        using var big = new System.Drawing.Bitmap(side * 10, side * 10);
        using (var g = System.Drawing.Graphics.FromImage(big))
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    int i = (y * side + x) * 4;
                    using var ink = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(px[i + 2], px[i + 1], px[i]));
                    g.FillRectangle(ink, x * 10, y * 10, 10, 10);
                }
        big.Save(Path.Combine(Host.OutDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    /// How wide (DIP) the badge's disc is: the row of pixels through its middle whose colour is the disc's own.
    static double Disc(System.Drawing.Rectangle pin, double s)
    {
        int cx = pin.Left + pin.Width / 2, cy = pin.Top + pin.Height / 2, n = (int)Math.Round(9 * s);
        var px = Win32.Grab(cx - n, cy - n, 2 * n + 1, 2 * n + 1);
        int W = 2 * n + 1;
        (int B, int G, int R) At(int x, int y) { int i = (y * W + x) * 4; return (px[i], px[i + 1], px[i + 2]); }
        static bool Same((int B, int G, int R) a, (int B, int G, int R) b) => Math.Abs(a.B - b.B) + Math.Abs(a.G - b.G) + Math.Abs(a.R - b.R) < 90;
        // the disc's colour, 5 DIP from its middle: past the pin's 9 DIP glyph (4.5 each way), inside the disc (6.5). The colour most of
        // the four places agree on; never the app's icon beside the disc
        int near = (int)Math.Round(5 * s);
        var four = new[] { At(n - near, n), At(n + near, n), At(n, n - near), At(n, n + near) };
        var own = four.MaxBy(a => four.Count(b => Same(a, b)));
        // outwards from the middle: the pin may break the row, and past the pin the first other colour is the disc's edge
        int glyph = (int)Math.Ceiling(4.5 * s);
        int Reach(int y, int way)
        {
            int last = 0;
            for (int d = 0; d <= n; d++)
                if (Same(At(n + way * d, y), own)) last = d;
                else if (d > glyph) break;
            return last;
        }
        return Enumerable.Range(n - 1, 3).Max(y => Reach(y, -1) + Reach(y, 1) + 1) / s;
    }
}
