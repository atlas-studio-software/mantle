using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.BarFrame;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.OnTop;

/// <summary>
/// The keep-on-top result pop-up as its own window: where it stands, that it never takes the keyboard or a click, how long
/// each result holds, its words and theme, and what happens when it cannot be drawn. MANTLE_TEST_ONTOP_SHOW holds the
/// made-up result each show draws; no window's "on top" is read or changed. The bar's menu, badge and tooltip are in
/// BarTasks/StripTests.Menu.cs and StripTests.PinCount.cs.
/// </summary>
[TestClass]
public class OnTopToastTests
{
    const string Title = "Mantle keep on top";
    const string Pinned = "{\"did\":\"pinned\",\"text\":\"Kept on top: Notes\",\"reason\":null,\"tone\":\"\",\"hint\":\"Win+Ctrl+T again to stop\"}";
    const string Stopped = "{\"did\":\"unpinned\",\"text\":\"No longer on top: Notes\",\"reason\":null,\"tone\":\"\",\"hint\":\"\"}";
    const string Refused = "{\"did\":\"refused\",\"text\":\"Can’t keep Notes on top\",\"reason\":\"Notes runs as administrator, so Windows doesn’t let Mantle keep it on top\",\"tone\":\"warn\",\"hint\":\"\"}";

    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }
    static Win32.RECT Rect(IntPtr h) { FrameProbe.GetWindowRect(h, out var r); return r; }
    static IntPtr Hwnd(BarApp app) => FrameProbe.Find(app.Proc.Id, Title);

    static (BarApp App, string Dir) Launch(string profile, string show, string theme = "light", bool drawFail = false, bool hover = false, string? lookDir = null)
    {
        Win32.DpiAware();
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_ONTOP_SHOW"] = show, ["MANTLE_TEST_ONTOP_FAKE"] = "1" };
        if (drawFail) env["MANTLE_TEST_ONTOP_DRAWFAIL"] = "1";
        if (hover) env["MANTLE_TEST_HOVER"] = "1";
        if (lookDir != null) env["LOOK_SYNC_DIR"] = lookDir;
        var app = BarApp.Launch(profile, theme, wait: true, env: env, extra: new[] { "--bench-out=" + dir });
        Assert.IsTrue(FrameProbe.LogHas(dir, "listening for keep-on-top results", 20000), "the pop-up never listened. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
        return (app, dir);
    }

    /// The running copy's pop-up is asked for by a second start of the same profile (a --test surface command).
    static void Ask(BarApp app)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", "--test-surface=show:ontop" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start did not exit in 15 s");
    }

    static (IntPtr H, AutomationElement Pane) Show(BarApp app, string dir)
    {
        Ask(app);
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = Hwnd(app)), 4000), "the pop-up is not on screen. Log:\n" + Tail(dir));
        var pane = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("ontop.toast")), 3000);
        Assert.IsNotNull(pane, "the pop-up has no pane. Log:\n" + Tail(dir));
        return (h, pane!);
    }

    /// ONTOP-002, 038, 039, 040: one new pin, in words, in its place, in nobody's way, and gone by itself.
    [TestMethod]
    public void A_new_pin_says_how_to_undo_it_over_the_bar_and_never_takes_the_keyboard_or_a_click()
    {
        var (app, dir) = Launch("ontop-pin", Pinned);
        using var _ = app;
        using var front = new Host.Fixture("Front window", 200, 160);
        Assert.IsTrue(ZOrder.Foreground(front.Hwnd), "the fixture could not take the foreground");
        var (h, pane) = Show(app, dir);
        var up = Stopwatch.StartNew();
        Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "the pop-up took the keyboard");
        var r = Rect(h);
        Assert.AreNotEqual(h, FrameProbe.TopAt((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), "the pop-up is in the way of a click");
        Assert.AreEqual("Kept on top: Notes", pane.Name);
        Assert.AreEqual("Win+Ctrl+T again to stop", pane.HelpText);
        double s = Win32.GetDpiForWindow(h) / 96.0;
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        var b = Rect(bar); var wa = FrameProbe.WorkArea();
        double pill = b.Top + 56 * Win32.GetDpiForWindow(bar) / 96.0;   // the bar's window has 56 DIP of room over its pill
        Assert.IsTrue(Math.Abs((r.Left + r.Right) / 2.0 - (wa.Left + wa.Right) / 2.0) <= 2, $"not centred: {r.Left}..{r.Right} on {wa.Left}..{wa.Right}");
        Assert.IsTrue(r.Bottom <= pill + 2 && r.Bottom >= pill - 40 * s, $"the pop-up's lower edge is at {r.Bottom}, the bar's upper edge at {pill}");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 4000), "the pop-up stayed. Log:\n" + Tail(dir));
        Assert.IsTrue(up.ElapsedMilliseconds < 3400, $"a new pin held {up.ElapsedMilliseconds} ms, longer than its 1.8 s and the fade");
        Assert.IsTrue(FrameProbe.LogHas(dir, "hidden (faded)", 1000), "it was not the fade that hid it. Log:\n" + Tail(dir));
        Assert.AreNotEqual(h, Win32.GetForegroundWindow());
    }

    /// ONTOP-038, 040: raised at every show, over a window that was just put on top; destroyed 30 s after the last one.
    [TestMethod]
    public void It_is_raised_at_every_show_and_its_window_goes_after_30_seconds()
    {
        var (app, dir) = Launch("ontop-again", Stopped);
        using var _ = app;
        int raised = FrameProbe.Count(dir, "ontop: raised: on top of everything");
        var (h, pane) = Show(app, dir);
        Assert.AreEqual("No longer on top: Notes", pane.Name);
        Assert.AreEqual("", pane.Properties.HelpText.ValueOrDefault ?? "", "an unpin has a second line");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 5000), "the pop-up stayed. Log:\n" + Tail(dir));
        Assert.AreEqual(h, Show(app, dir).H, "a second result within 30 s made a new window");
        // Windows is asked 60 ms after each raise whether it worked, and only then is the line written
        Assert.IsTrue(Host.Until(() => FrameProbe.Count(dir, "ontop: raised: on top of everything") >= raised + 2, 3000),
            $"it was not raised at each show ({FrameProbe.Count(dir, "ontop: raised: on top of everything") - raised} of 2). Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "the pop-up window was destroyed (30 s unused)", 40000), "an unused window stayed. Log:\n" + Tail(dir));
        Assert.AreEqual(IntPtr.Zero, Hwnd(app));
    }

    /// WIN-008, LOOK-064: a shared look that is damaged is said once, unasked, with its reason, in nobody's way, and long enough to read.
    [TestMethod]
    public void A_damaged_shared_look_is_said_by_itself_with_its_reason()
    {
        string look = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-look-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(look);
        File.WriteAllText(Path.Combine(look, "look.json"), "{ this is not a look");
        try
        {
            using var front = new Host.Fixture("Front window", 200, 160);
            var (app, dir) = Launch("ontop-look", Stopped, lookDir: look);
            using var _ = app;
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = Hwnd(app)), 15000), "nothing said that the shared look was damaged. Log:\n" + Tail(dir));
            var up = Stopwatch.StartNew();
            var pane = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("ontop.toast")), 3000);
            Assert.IsNotNull(pane, "the pop-up has no pane. Log:\n" + Tail(dir));
            Assert.AreEqual("The shared look was reset", pane!.Name);
            string why = pane.Properties.HelpText.ValueOrDefault ?? "";
            Assert.IsTrue(why.Length > 0, "no reason was given");
            Assert.IsFalse(why.Contains(look, StringComparison.OrdinalIgnoreCase), "the reason shows a folder");
            Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "the pop-up took the keyboard");
            var r = Rect(h);
            Assert.AreNotEqual(h, FrameProbe.TopAt((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), "the pop-up is in the way of a click");
            Host.Screenshot("ontop-look-reset");
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 14000), "the pop-up stayed. Log:\n" + Tail(dir));
            Assert.IsTrue(up.ElapsedMilliseconds > 5000, $"it was gone after {up.ElapsedMilliseconds} ms, too soon to read");
            Assert.IsFalse(Host.Until(() => FrameProbe.Showing(Hwnd(app)), 6000), "it was said twice. Log:\n" + Tail(dir));
        }
        finally { try { Directory.Delete(look, true); } catch (IOException) { } }
    }

    /// ONTOP-040, 041: a refusal's reason is read in full and stays longer.
    [TestMethod]
    public void A_refusal_shows_its_whole_reason_and_holds_longer()
    {
        var (app, dir) = Launch("ontop-refused", Refused);
        using var _ = app;
        var (h, pane) = Show(app, dir);
        var up = Stopwatch.StartNew();
        Assert.AreEqual("Can’t keep Notes on top", pane.Name);
        StringAssert.Contains(pane.HelpText, "runs as administrator");
        var r = Rect(h); var p = pane.BoundingRectangle;
        Assert.IsTrue(p.Top >= r.Top && p.Bottom <= r.Bottom && p.Left >= r.Left && p.Right <= r.Right, $"the words {p} are cut by the window {r.Left},{r.Top}..{r.Right},{r.Bottom}");
        Assert.IsTrue(FrameProbe.LogHas(dir, "shown (refused, warn; holds 3400 ms)", 1000), Tail(dir));
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(Hwnd(app)), 5500), "the pop-up stayed. Log:\n" + Tail(dir));
        Assert.IsTrue(up.ElapsedMilliseconds > 2300, $"a refusal held only {up.ElapsedMilliseconds} ms");
    }

    const string Quiet = "{\"did\":\"dry\",\"text\":\"Dry run: would keep Notes on top\",\"reason\":null,\"tone\":\"quiet\",\"hint\":\"test run: Mantle only changes its own test windows\"}";

    /// What is drawn in a box of the screen, read against the box's own commonest shade: how far the ink is from grey
    /// (0 = grey, 1 = one pure colour; summed over the box, so the colour fringes of thin lines cancel out), its strongest
    /// pixel, how much blue and red it takes away, and how many pixels it covers.
    internal readonly record struct Ink(double Tint, double Strong, double Blue, double Red, int Count)
    {
        public static Ink At(double x, double y, double w, double h)
        {
            int ww = (int)Math.Round(w), hh = (int)Math.Round(h);
            var px = Win32.Grab((int)Math.Round(x), (int)Math.Round(y), ww, hh);
            var bg = new double[3];
            for (int c = 0; c < 3; c++) { var v = new List<byte>(); for (int i = c; i < px.Length; i += 4) v.Add(px[i]); v.Sort(); bg[c] = v[v.Count / 2]; }
            var sum = new double[3]; double strong = 0; int n = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                double far = Enumerable.Range(0, 3).Max(c => Math.Abs(px[i + c] - bg[c]));
                if (far < 40) continue;
                n++; strong = Math.Max(strong, far);
                for (int c = 0; c < 3; c++) sum[c] += Math.Abs(px[i + c] - bg[c]);
            }
            return new Ink(n == 0 ? 0 : 1 - sum.Min() / sum.Max(), strong, sum[0], sum[2], n);
        }
    }

    /// ONTOP-002, 003, 041: which pin each result draws, read from the screen: lit for a new pin, grey and struck through for
    /// "no longer", a warning's colour with a small triangle before the reason for a refusal, paler for a dry run; and the
    /// second line is the undo, nothing, the reason, or what a test run says.
    [TestMethod]
    public void Each_result_draws_its_own_pin_and_its_own_second_line()
    {
        var (app, dir) = Launch("ontop-inks", "[" + Pinned + "," + Stopped + "," + Refused + "," + Quiet + "]");
        using var _ = app;
        (Ink Glyph, Ink Strike, Ink Triangle) Draw(string text, string line)
        {
            var (h, pane) = Show(app, dir);
            Assert.IsTrue(Host.Until(() => pane.Name == text, 2500), $"the pop-up says '{pane.Name}', not '{text}'. Log:\n" + Tail(dir));
            StringAssert.StartsWith(pane.Properties.HelpText.ValueOrDefault ?? "", line);
            if (line.Length == 0) Assert.AreEqual("", pane.Properties.HelpText.ValueOrDefault ?? "", "this result has a second line");
            double s = Win32.GetDpiForWindow(h) / 96.0;
            byte[] last = Array.Empty<byte>();
            Assert.IsTrue(Host.Until(() => {
                var r = pane.BoundingRectangle; var now = Win32.Grab(r.Left, r.Top, r.Width, r.Height);
                bool same = now.AsSpan().SequenceEqual(last); last = now; return same;
            }, 1500), "the pop-up never came to rest");
            // the pane: a 1 DIP edge, 12 of room, the 16 DIP glyph in the middle of a 26 DIP column, 9 more to the words
            var p = pane.BoundingRectangle; double x = p.Left + 18 * s, y = p.Top + p.Height / 2.0 - 8 * s;
            // the strike runs corner to corner; the pin itself leaves the glyph's top left corner empty
            return (Ink.At(x - s, y - s, 18 * s, 18 * s), Ink.At(x + 1 * s, y + 1 * s, 5 * s, 5 * s), Ink.At(p.Left + 47 * s, p.Top + p.Height / 2.0, 14 * s, p.Height / 2.0 - 5 * s));
        }

        var kept = Draw("Kept on top: Notes", "Win+Ctrl+T again to stop");
        var stopped = Draw("No longer on top: Notes", "");
        var refused = Draw("Can’t keep Notes on top", "Notes runs as administrator");
        Host.Screenshot("ontop-refused-inks");
        var quiet = Draw("Dry run: would keep Notes on top", "test run:");
        string all = $"kept {kept}; stopped {stopped}; refused {refused}; quiet {quiet}";
        Assert.IsTrue(kept.Glyph.Count > 10 && stopped.Glyph.Count > 10 && refused.Glyph.Count > 10 && quiet.Glyph.Count > 10, "a result has no pin: " + all);
        Assert.IsTrue(kept.Glyph.Tint > stopped.Glyph.Tint + 0.25, "a new pin is not lit: " + all);
        // a glyph drawn between two pixels leaves a faint touch in that corner; a strike is a line of strong ones
        static bool Struck(Ink corner) => corner.Count >= 3 && corner.Strong >= 100;
        Assert.IsTrue(Struck(stopped.Strike), "\"no longer on top\" is not struck through: " + all);
        Assert.IsTrue(!Struck(kept.Strike) && !Struck(refused.Strike) && !Struck(quiet.Strike), "a pin that is not a \"no longer\" is struck through: " + all);
        Assert.IsTrue(refused.Glyph.Tint > stopped.Glyph.Tint + 0.2 && refused.Glyph.Blue > refused.Glyph.Red * 1.3, "a refusal's pin is not in the warning colour: " + all);
        Assert.IsTrue(refused.Triangle.Count > 5 && refused.Triangle.Blue > refused.Triangle.Red * 1.3, "a refusal's reason has no warning mark before it: " + all);
        Assert.IsTrue(quiet.Glyph.Tint < kept.Glyph.Tint - 0.25 && quiet.Glyph.Strong < stopped.Glyph.Strong * 0.95, "a dry run's pin is not the paler one: " + all);
    }

    /// BAR-125, 128: over the hidden pill while the bar is away, and up with the bar when it comes.
    [TestMethod]
    public void It_rises_with_a_bar_that_comes_up_under_it()
    {
        var (app, dir) = Launch("ontop-glide", Refused, hover: true);
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: at rest", 20000), "the bar did not hide at rest. Log:\n" + Tail(dir));
        var (h, _) = Show(app, dir);
        int low = Rect(h).Bottom, edge = FrameProbe.WorkArea().Bottom;
        Assert.IsTrue(low < edge && low > edge - 44 * Win32.GetDpiForWindow(h) / 96.0, $"it rests at {low}, not just over the hidden bar at {edge}");
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => Rect(h).Bottom < low - 20, 2500), $"its lower edge is still at {Rect(h).Bottom} (was {low}). Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
    }

    /// ONTOP-041, 048: each theme draws with its own inks, and dark has no fade.
    [TestMethod]
    public void Light_and_dark_draw_with_their_own_inks()
    {
        string Ink(string theme)
        {
            var (app, dir) = Launch("ontop-" + theme, Pinned, theme);
            using var _ = app;
            Show(app, dir);
            Assert.IsTrue(FrameProbe.LogHas(dir, "theme " + theme + ": text #", 3000), "the pop-up was not drawn " + theme + ". Log:\n" + Tail(dir));
            return FrameProbe.Log(dir).Split('\n').Last(l => l.Contains("theme " + theme + ": text #", StringComparison.Ordinal)).Split("text ")[1].Trim();
        }
        Assert.AreNotEqual(Ink("light"), Ink("dark"), "both themes draw the same inks");
    }

    /// ONTOP-044: a pop-up that cannot be drawn is a log line and toastError, and the next one draws.
    [TestMethod]
    public void A_pop_up_that_fails_to_draw_is_logged_and_the_next_one_draws()
    {
        var (app, dir) = Launch("ontop-fault", Pinned, drawFail: true);
        using var _ = app;
        Ask(app);
        Assert.IsTrue(FrameProbe.LogHas(dir, "results still go to the log", 5000), "the fault was not said. Log:\n" + Tail(dir));
        Assert.IsFalse(app.Proc.HasExited, "a pop-up's fault took Mantle down");
        Show(app, dir);
        Assert.IsTrue(FrameProbe.LogHas(dir, "the pop-up draws again", 3000), "the recovery was not said. Log:\n" + Tail(dir));
    }
}
