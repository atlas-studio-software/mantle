using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Screenshot;

/// <summary>
/// What a person watches for while capturing: nothing blinks, fades are fades, a card glides with the bar, the memory comes
/// back, and the overlay fits a screen that has changed. Every film and picture is kept in native/out/ui for a look.
/// </summary>
[TestClass]
public sealed class ShotHandTests
{
    [TestCleanup]
    public void Cleanup() { Mouse.Up(MouseButton.Left); ShotCardApp.Away(); Host.KillAll(); }

    static Point Mid(AutomationElement e) => ShotCardApp.Mid(e.BoundingRectangle);
    static bool Pressed(AutomationElement w, string id) => ShotApp.El(w, id).Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;
    static Color C((byte B, byte G, byte R) c) => Color.FromArgb(c.R, c.G, c.B);
    static Color Px(int x, int y) => C(ShotApp.Px(x, y));
    static double Mb(System.Diagnostics.Process p) { p.Refresh(); return p.PrivateMemorySize64 / 1048576.0; }

    static void DragTo(Point a, Point b)
    {
        ShotApp.MoveTo(a); Thread.Sleep(80);
        Mouse.Down(MouseButton.Left); Thread.Sleep(60);
        ShotApp.MoveTo(b);
        Thread.Sleep(220);
    }

    static void Close(ShotApp app, AutomationElement w, string why) { Mouse.Click(Mid(ShotApp.El(w, "shot.close"))); app.Gone(why); }

    [TestMethod]
    public void Twenty_captures_never_blink_and_leave_no_memory_behind()
    {
        using var on = new WindowsAnimations(true);
        using var app = new ShotApp("shothand-blink");
        ShotApp.MoveTo(new Point(FrameProbe.ScreenW - 60, FrameProbe.ScreenH - 160));
        var area = new Rectangle(20, 200, 160, 120);
        double early = 0;
        var bad = new List<string>();
        for (int round = 1; round <= 20; round++)
        {
            var strip = new FilmStrip(area);
            var w = app.Open();
            strip.Done(200, 2000);
            Assert.AreEqual(0, ShotApp.Off(area, dim: true, tol: 2), $"round {round}: the frozen picture under the dim");
            // every picture in between lies between the desktop and the dimmed picture: no white, no black, no empty window
            var f0 = strip.Frames[0]; var f1 = strip.Frames[^1];
            foreach (var f in strip.Frames)
                for (int y = area.Top + 7; y < area.Bottom; y += 23)
                    for (int x = area.Left + 5; x < area.Right; x += 19)
                    {
                        Color a = strip.At(f0, x, y), b = strip.At(f1, x, y), c = strip.At(f, x, y);
                        static bool In(int v, int p, int q) => v >= Math.Min(p, q) - 8 && v <= Math.Max(p, q) + 8;
                        if (!In(c.R, a.R, b.R) || !In(c.G, a.G, b.G) || !In(c.B, a.B, b.B)) bad.Add($"round {round}, {f.Ms:0} ms, {x},{y}: {c} between {a} and {b}");
                    }
            if (round == 1 || bad.Count > 0) strip.Save("shothand-blink-" + round);
            Assert.AreEqual(0, bad.Count, "a picture that is neither the desktop nor the dimmed screen:\n" + string.Join("\n", bad.Take(6)));
            Close(app, w, $"round {round}");
            ShotApp.MoveTo(new Point(FrameProbe.ScreenW - 60, FrameProbe.ScreenH - 160), 2);
            Thread.Sleep(300);
            if (round == 5) early = Mb(app.App.Proc);
        }
        Thread.Sleep(1500);
        double late = Mb(app.App.Proc);
        Console.WriteLine($"SHOT-MEM overlay: {early:0} MB after 5, {late:0} MB after 20");
        Assert.IsTrue(late - early < 30, $"15 captures more cost {late - early:0} MB ({early:0} to {late:0})");
    }

    [TestMethod]
    public void The_drag_has_a_thin_white_edge_in_an_accent_ring_its_size_stands_still_and_the_bar_fades()
    {
        using var on = new WindowsAnimations(true);
        using var app = new ShotApp("shothand-drag");
        var w = app.Open();
        double k = Win32.GetDpiForWindow(app.Shown()) / 96.0;
        var hint = ShotApp.El(w, "shot.hint").BoundingRectangle;
        var from = new Point(300, 420);
        Assert.IsFalse(hint.Contains(from) || hint.Top <= 460 && hint.Bottom >= 420, $"the drag keeps clear of the hint at {hint}");

        // the hint goes as a fade, not a blink
        ShotApp.MoveTo(from); Thread.Sleep(300);
        var strip = new FilmStrip(hint);
        Mouse.Down(MouseButton.Left); Thread.Sleep(40);
        ShotApp.MoveTo(new Point(from.X + 40, from.Y + 40));
        strip.Done(400, 3000);
        strip.Save("shothand-hint-fades");
        var a = strip.Frames[0]; var z = strip.Frames[^1];
        (int X, int Y, int D) far = (0, 0, 0);
        for (int y = hint.Top + 2; y < hint.Bottom - 2; y += 2)
            for (int x = hint.Left + 2; x < hint.Right - 2; x += 2)
            { int d = FilmStrip.Off(strip.At(a, x, y), strip.At(z, x, y)); if (d > far.D) far = (x, y, d); }
        Assert.IsTrue(far.D > 60, $"the hint goes away while an area is dragged (the greatest change is {far.D})");
        var steps = strip.Frames.Select(f => (f.Ms, V: FilmStrip.Off(strip.At(f, far.X, far.Y), strip.At(z, far.X, far.Y)))).ToList();
        var said = string.Join(" ", steps.Select(s => $"{s.Ms:0}:{s.V}"));
        Console.WriteLine("SHOT-FADE " + said);
        Assert.IsTrue(steps.Any(s => s.V > far.D * .1 && s.V < far.D * .9), "the hint blinks out, with no step between: " + said);
        double t0 = steps.Last(s => s.V >= far.D * .95).Ms, t1 = steps.First(s => s.V <= far.D * .05).Ms;
        Assert.IsTrue(t1 - t0 < 400, $"the fade takes {t1 - t0:0} ms: {said}");

        // the size stands still while its digits change
        var widths = new List<string>();
        var wide = new List<int>();
        foreach (int n in new[] { 111, 288, 144, 400, 317 })
        {
            ShotApp.MoveTo(new Point(from.X + n, from.Y + n)); Thread.Sleep(160);
            var e = ShotApp.El(w, "shot.size");
            if (!Regex.IsMatch(e.Name, @"^\d{3} × \d{3}$")) { widths.Add($"{e.Name} (not three by three digits)"); continue; }
            wide.Add(e.BoundingRectangle.Width);
            widths.Add($"{e.Name}={e.BoundingRectangle.Width}");
        }
        Assert.IsTrue(wide.Count >= 4 && wide.Max() - wide.Min() <= 1, "the size's width moves with its digits: " + string.Join(", ", widths));
        Host.Screenshot("shothand-size-dark");
        Edge(from, 317, "Rectangle");
        Mouse.Click(MouseButton.Right); Thread.Sleep(300);
        Mouse.Up(MouseButton.Left); Thread.Sleep(200);
        if (app.Shown() == IntPtr.Zero) w = app.Open();

        // Copy text draws the same edge
        Mouse.Click(Mid(ShotApp.El(w, "shot.mode.text")));
        if (!Host.Until(() => Pressed(w, "shot.mode.text"), 2000)) { Console.WriteLine("SHOT-TEXT not here"); return; }
        DragTo(from, new Point(from.X + 317, from.Y + 317));
        Host.Screenshot("shothand-text-edge");
        Edge(from, 317, "Copy text");
        Console.WriteLine("SHOT-TEXT edge seen");
        Mouse.Click(MouseButton.Right); Thread.Sleep(200);
        Mouse.Up(MouseButton.Left);
    }

    static void Edge(Point from, int n, string mode)
    {
        int y = from.Y + 40;
        Color white = Px(from.X - 1, y), ring = Px(from.X - 2, y), outside = Px(from.X - 3, y);
        string said = $"{mode}: at the left edge, going out: {white}, {ring}, then {outside}";
        Assert.IsTrue(Math.Min(white.R, Math.Min(white.G, white.B)) >= 200, "no thin white line; " + said);
        Assert.IsTrue(FilmStrip.Off(ring, white) > 40 && FilmStrip.Off(ring, outside) > 40, "no accent line right round the white one; " + said);
        Assert.AreEqual(ring.ToArgb(), Px(from.X - 2, from.Y + n - 40).ToArgb(), "the ring has one colour all the way; " + said);
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void The_chosen_mode_stands_out_and_Tab_shows_a_ring_on_each_button(string theme)
    {
        using var app = new ShotApp("shothand-bar-" + theme, theme);
        var w = app.Open();
        ShotApp.MoveTo(new Point(200, 600)); Thread.Sleep(300);
        double k = Win32.GetDpiForWindow(app.Shown()) / 96.0;
        string[] ids = ["shot.mode.rect", "shot.mode.window", "shot.mode.full", "shot.mode.text"];
        var rects = ids.Select(i => ShotApp.El(w, i).BoundingRectangle).ToArray();
        Color Ground(Rectangle r) => Px(r.X + r.Width / 2, r.Bottom - (int)(5 * k));
        Host.Screenshot("shothand-bar-" + theme);
        int chosen = Array.FindIndex(ids, i => Pressed(w, i));
        for (int i = 0; i < ids.Length; i++)
            if (i != chosen)
                Assert.IsTrue(FilmStrip.Off(Ground(rects[chosen]), Ground(rects[i])) >= 12, $"{theme}: the chosen {ids[chosen]} ({Ground(rects[chosen])}) looks like {ids[i]} ({Ground(rects[i])})");

        // a click gives the bar the keyboard; then Tab goes round
        Mouse.Click(Mid(ShotApp.El(w, "shot.mode.window"))); Thread.Sleep(200);
        ShotApp.MoveTo(new Point(200, 600)); Thread.Sleep(300);
        var seen = new Dictionary<string, Color>();
        for (int i = 0; i < 6; i++)
        {
            FrameProbe.Tap(0x09); Thread.Sleep(250);
            var e = Host.Uia.FocusedElement();
            string id = e.Properties.AutomationId.ValueOrDefault ?? "";
            var r = e.BoundingRectangle;
            int x = r.X + r.Width / 2;
            Color ring = Px(x, r.Y + 1), under = Px(x, r.Y + (int)(4 * k) + 1);
            Assert.IsTrue(FilmStrip.Off(ring, under) >= 40, $"{theme}: no ring to see on {id}: {ring} on {under}");
            Assert.AreEqual(ring.ToArgb(), Px(x, r.Bottom - 2).ToArgb(), $"{theme}: the ring on {id} goes all the way round");
            seen[id] = ring;
            if (i is 0 or 2) Host.Screenshot($"shothand-tab-{theme}-{i}");
        }
        Assert.IsTrue(seen.Count >= 5, "Tab goes through the whole bar: " + string.Join(" ", seen.Keys));
        Assert.AreEqual(1, seen.Values.Distinct().Count(), "one ring colour on every button: " + string.Join(" ", seen));
        Close(app, w, theme);
    }

    // ---- the screen itself changes. Cloud PC only: Host.Guard has refused everywhere else before this can run. ----
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string? device, int mode, byte[] devmode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsW(byte[]? devmode, uint flags);
    static byte[] Mode(int i, out Size size)
    {
        var d = new byte[220];
        BitConverter.GetBytes((ushort)220).CopyTo(d, 68);
        size = EnumDisplaySettingsW(null, i, d) ? new Size(BitConverter.ToInt32(d, 172), BitConverter.ToInt32(d, 176)) : Size.Empty;
        return d;
    }

    [TestMethod]
    public void After_the_screen_changes_the_next_capture_fits_it_exactly()
    {
        Host.Guard();
        Mode(-1, out var was);
        byte[]? other = null; Size small = default;
        for (int i = 0; i < 400; i++)
        {
            var d = Mode(i, out var s);
            if (s.IsEmpty) break;
            if (s != was && s.Width >= 1024 && s.Height >= 720 && BitConverter.ToInt32(d, 168) == 32) { other = d; small = s; }
        }
        if (other == null) Assert.Inconclusive($"this screen has no other size than {was}");
        using var app = new ShotApp("shothand-screens");
        void Fits(Size s, string why)
        {
            app.Says($"the capture overlay is ready for 1 screen(s): {s.Width}x{s.Height}", why, 12000);
            Thread.Sleep(500);
            var w = app.Open();
            ShotApp.MoveTo(new Point(s.Width - 40, s.Height / 2)); Thread.Sleep(200);
            Assert.AreEqual(new Rectangle(Point.Empty, s), ShotApp.RectOf(app.Shown()), why + ": the overlay covers the screen");
            foreach (var r in new[] { new Rectangle(0, 200, 300, 200), new Rectangle(s.Width - 400, s.Height - 300, 300, 100) })
                Assert.AreEqual(0, ShotApp.Off(r, dim: true, tol: 2), $"{why}: pixels of {r} that are not the picture, one for one");
            Host.Screenshot($"shothand-screen-{s.Width}x{s.Height}");
            Close(app, w, why);
        }
        app.Says("the capture overlay is up", "the overlay of the first screen", 20000);
        try
        {
            Assert.AreEqual(0, ChangeDisplaySettingsW(other, 0), "Windows changed the size of the screen");
            Fits(small, "a smaller screen");
            // a change under an open capture waits for its end
            var open = app.Open();
            int ready = Regex.Matches(app.Log, "the capture overlay is ready for").Count;
            Assert.AreEqual(0, ChangeDisplaySettingsW(null, 0), "Windows put the size back");
            app.Says("the open capture keeps its own", "the change under an open capture", 8000);
            Thread.Sleep(1200);
            Assert.AreEqual(ready, Regex.Matches(app.Log, "the capture overlay is ready for").Count, "nothing was rebuilt under the open capture");
            Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "the open capture is still there");
            Close(app, open, "the capture that was open");
            Assert.IsTrue(Host.Until(() => Regex.Matches(app.Log, "the capture overlay is ready for").Count > ready, 8000), "the windows did not follow the screen after the capture:\n" + app.Tail());
            Fits(was, "the screen as it was");
        }
        finally { ChangeDisplaySettingsW(null, 0); }
    }

    // ---- the card ----

    static readonly Dictionary<string, string> LongLife = new() { ["MANTLE_SHOT_TEST_CARD_MS"] = "120000" };
    static string Shot => ShotCardApp.Capture(ShotCardApp.Cut);

    /// The small picture shows the middle of this box of the screen, right way up (red and green change slowly enough to survive the shrinking).
    static void PictureOf(Rectangle on, Rectangle box, string why)
    {
        double k = Math.Min(box.Width / 208.0, box.Height / 132.0), left = box.X + (box.Width - 208 * k) / 2, top = box.Y + (box.Height - 132 * k) / 2;
        int looked = 0;
        for (int iy = 1; iy < 12; iy++)
            for (int ix = 1; ix < 16; ix++)
            {
                double x = left + 208 * k * ix / 16, y = top + 132 * k * iy / 12;
                // away from where the pattern jumps
                if (x % 256 is < 34 or > 222 || y % 256 is < 34 or > 222) continue;
                looked++;
                var got = Px(on.X + on.Width * ix / 16, on.Y + on.Height * iy / 12);
                var want = C(ShotApp.Pattern((int)x, (int)y));
                Assert.IsTrue(FilmStrip.Off(got, want) <= 24, $"{why}: the small picture at {ix}/16,{iy}/12 is {got}, the capture there is {want}");
            }
        Assert.IsTrue(looked >= 12, $"{why}: only {looked} places could be compared");
    }

    [TestMethod]
    public void A_card_slides_in_shows_the_whole_screen_small_and_the_next_one_shows_only_its_own()
    {
        using var on = new WindowsAnimations(true);
        var all = new Rectangle(0, 0, FrameProbe.ScreenW, FrameProbe.ScreenH);
        using var app = new ShotCardApp("shothand-slide", ShotCardApp.Steps(ShotCardApp.Capture(all, "full"), Shot, Shot, Shot, Shot), env: LongLife);
        ShotCardApp.Away();
        app.Card();
        app.Picture("hand-whole-screen");
        PictureOf(app.Rect("shot.card.picture"), all, "the whole screen");
        app.Card();
        var r = app.Rect(); double s = app.Scale;
        app.Picture("hand-dark");
        PictureOf(app.Rect("shot.card.picture"), ShotCardApp.Cut, "the second capture");

        // the card's place while the next one slides in: the column through its picture
        var pic = app.Rect("shot.card.picture");
        var area = Rectangle.FromLTRB(pic.Left - 4, r.Top - (int)(20 * s), pic.Right + 4, Math.Min(all.Bottom, r.Bottom + (int)(20 * s)));
        int x = pic.X + pic.Width / 2;
        // A slow PC can catch only one picture of a move this short, so up to three showings are looked at and one of them has
        // to have the pictures in between. None may shoot past its place.
        bool fades = false, rises = false;
        string said = "";
        for (int n = 1; n <= 3 && !(fades && rises); n++)
        {
            app.Click("shot.card.close");
            ShotCardApp.Away();
            Assert.IsTrue(Host.Until(() => app.Shown() == IntPtr.Zero, 3000), "the card went");
            Thread.Sleep(400);
            var strip = new FilmStrip(area);
            app.Card();
            strip.Done(300, 3000);
            strip.Save(n == 1 ? "shothand-slide-in" : "shothand-slide-in-" + n, 14);
            var col = Column(strip, strip.Frames[^1], x, pic);
            var path = strip.Frames.Select(f => (f.Ms, At: Find(strip, f, x, pic, col, 24, 24))).ToList();
            var ground = strip.At(strip.Frames[0], x, pic.Y + pic.Height / 2); var there = strip.At(strip.Frames[^1], x, pic.Y + pic.Height / 2);
            var fade = strip.Frames.Select(f => (f.Ms, V: FilmStrip.Off(strip.At(f, x, pic.Y + pic.Height / 2), there))).ToList();
            string one = string.Join(" ", path.Zip(fade, (p, q) => $"{p.Ms:0}:{p.At.D}px/{q.V}"));
            Console.WriteLine($"SHOT-SLIDE {n}: {one}");
            said += (n > 1 ? " | " : "") + one;
            int full = FilmStrip.Off(ground, there);
            Assert.IsTrue(full > 30, "the picture differs from the desktop under it");
            Assert.IsFalse(path.Any(p => p.At.Err < 10 && p.At.D < -1), "the card shoots past its place: " + one);
            fades = fade.Any(f => f.V > full * .1 && f.V < full * .9);
            rises = path.Any(p => p.At.Err < 40 && p.At.D is >= 1 and <= 14);
        }
        Assert.IsTrue(fades, "the card is there at once, it does not fade in: " + said);
        Assert.IsTrue(rises, "the card does not come up from below its place: " + said);
    }

    static Color[] Column(FilmStrip s, FilmStrip.Frame f, int x, Rectangle pic) => Enumerable.Range(pic.Top + 4, pic.Height - 8).Select(y => s.At(f, x, y)).ToArray();

    /// How far below its place (up is negative) the picture stands in this frame, and how well it matches.
    static (int D, double Err) Find(FilmStrip s, FilmStrip.Frame f, int x, Rectangle pic, Color[] col, int up, int down)
    {
        (int D, double Err) best = (0, double.MaxValue);
        for (int d = -up; d <= down; d++)
        {
            int y0 = pic.Top + 4 + d;
            if (y0 < s.Area.Top || y0 + col.Length > s.Area.Bottom) continue;
            double e = 0;
            for (int i = 0; i < col.Length; i++) e += FilmStrip.Off(s.At(f, x, y0 + i), col[i]);
            e /= col.Length;
            if (e < best.Err) best = (d, e);
        }
        return best;
    }

    /// The accent line at the card's foot: how many pixels long, and how strongly it differs from the card beside it.
    static (int Long, double Strong) Line(Rectangle r, double s)
    {
        int y = r.Bottom - 1 - (int)(s / 2), up = y - (int)(6 * s), x0 = r.X + (int)(16 * s), n = r.Width - (int)(32 * s);
        var a = Win32.Grab(x0, y, n, 1); var b = Win32.Grab(x0, up, n, 1);
        int len = 0; double sum = 0;
        for (int i = 0; i < n; i++)
        {
            int d = Math.Max(Math.Abs(a[i * 4] - b[i * 4]), Math.Max(Math.Abs(a[i * 4 + 1] - b[i * 4 + 1]), Math.Abs(a[i * 4 + 2] - b[i * 4 + 2])));
            if (d > 8) { len++; sum += d; }
        }
        return (len, len == 0 ? 0 : sum / len);
    }

    [TestMethod]
    public void The_line_at_the_cards_foot_shrinks_stops_under_the_pointer_and_saving_holds_the_card()
    {
        using var on = new WindowsAnimations(true);
        using var app = new ShotCardApp("shothand-line", ShotCardApp.Steps(Shot, Shot), env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_CARD_MS"] = "12000" });
        ShotCardApp.Away();
        int seq = app.Card();
        var r = app.Rect(); double s = app.Scale;
        var a = Line(r, s); Thread.Sleep(2500);
        var b = Line(r, s);
        app.Picture("hand-line-running");
        Assert.IsTrue(a.Long > 60 && b.Long < a.Long - 20 && b.Long > 20, $"the line does not shrink: {a} then {b} of {r.Width}");
        ShotApp.MoveTo(new Point(r.X + r.Width / 2, r.Y + (int)(6 * s)));
        app.Says($"#{seq}: held by the pointer", "the pointer on the card"); Thread.Sleep(400);
        var c = Line(r, s); Thread.Sleep(1500);
        var d = Line(r, s);
        app.Picture("hand-line-held");
        Console.WriteLine($"SHOT-LINE start {a}, 2.5 s on {b}, held {c}, 1.5 s on {d}");
        Assert.IsTrue(c.Long > 0 && Math.Abs(c.Long - d.Long) <= 2, $"the line goes on under the pointer: {c} then {d}");
        Assert.IsTrue(c.Strong < b.Strong * .75, $"the line is as strong while it waits: {b} then {c}");
        ShotCardApp.Away();
        app.Says($"#{seq}: let go", "the pointer left");
        app.Gone(seq, "timeout", 14000);

        // Save pressed with nobody at the card: its own work holds it, and it is let go after
        seq = app.Card();
        app.El("shot.card.save").Patterns.Invoke.Pattern.Invoke();
        app.Says($"#{seq}: held by its own work", "the card while it saves");
        Assert.IsTrue(Host.Until(() => app.Files().Length == 1, 5000), "the picture was saved");
        app.Says($"#{seq}: let go", "the card after it has saved");
        app.Gone(seq, "timeout", 16000);
    }

    [TestMethod]
    public void A_card_that_comes_while_the_last_one_goes_stays_and_twenty_leave_no_memory()
    {
        using var on = new WindowsAnimations(true);
        using var app = new ShotCardApp("shothand-many", ShotCardApp.Steps(Enumerable.Repeat(Shot, 24).ToArray()), env: LongLife);
        ShotCardApp.Away();
        int seq = app.Card();
        var place = app.Rect();
        for (int i = 0; i < 3; i++)
        {
            // the next capture is on its way while this one is told to go
            var step = Task.Run(app.Step);
            Thread.Sleep(150 * i);
            Mouse.Click(ShotCardApp.Mid(app.Rect("shot.card.close")));
            ShotCardApp.Away();
            step.GetAwaiter().GetResult();
            Assert.IsTrue(Host.Until(() => app.Count(@"#\d+: card up \(") == i + 2, 6000), "the next card did not come:\n" + app.Tail());
            Thread.Sleep(900);
            Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "the new card went with the old one's goodbye:\n" + app.Tail());
            Assert.AreEqual(place, app.Rect(), "the new card stands in its place");
            PictureOf(app.Rect("shot.card.picture"), ShotCardApp.Cut, "the new card");
        }
        double early = 0;
        for (int i = 4; i < 24; i++) { app.Card(); if (i == 6) early = Mb(app.App.Proc); }
        app.Click("shot.card.close"); ShotCardApp.Away(); Thread.Sleep(2000);
        double late = Mb(app.App.Proc);
        Console.WriteLine($"SHOT-MEM card: {early:0} MB after 7, {late:0} MB after 24");
        Assert.IsTrue(late - early < 30, $"17 cards more cost {late - early:0} MB ({early:0} to {late:0})");
    }

    static readonly Dictionary<string, string> WithBar = new() { ["MANTLE_SHOT_TEST_CARD_MS"] = "120000", ["MANTLE_TEST_HOVER"] = "1" };

    static void BarUp(ShotCardApp app, string why)
    {
        int n = app.Count("the bar came up: the card goes to");
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => app.Count("the bar came up: the card goes to") > n, 6000), $"{why}: the card did not follow the bar up:\n{app.Tail()}");
    }
    static void BarDown(ShotCardApp app, string why)
    {
        int n = app.Count("the bar went: the card goes to");
        FrameProbe.CursorAway();
        Assert.IsTrue(Host.Until(() => app.Count("the bar went: the card goes to") > n, 8000), $"{why}: the card did not follow the bar down:\n{app.Tail()}");
    }
    static void BarReaches(ShotCardApp app)
    {
        FrameProbe.CursorToEdge();
        app.Says("bar revealed (the cursor reached the bottom edge)", "the bar did not come up");
        var bar = FrameProbe.Find(app.App.Proc.Id, BarApp.WindowTitle);
        Host.Until(() => FrameProbe.Showing(bar), 2000);
        double s = app.Scale;
        int right = (int)(ShotApp.RectOf(bar).Right - 28 * s);
        FrameProbe.CursorAway();
        Thread.Sleep(1500);
        if (right <= app.Rect().Right - 240 * s) Assert.Inconclusive($"on this screen ({FrameProbe.ScreenW}x{FrameProbe.ScreenH}) the bar ends short of the card: nothing to rise above");
    }

    static List<(double Ms, int D)> Path(FilmStrip strip, Rectangle pic, Color[] col, int up, int down)
    {
        int x = pic.X + pic.Width / 2;
        return strip.Frames.Select(f => (f.Ms, F: Find(strip, f, x, pic, col, up, down))).Where(p => p.F.Err < 25).Select(p => (p.Ms, p.F.D)).ToList();
    }

    [TestMethod]
    public void The_card_glides_with_the_bar_and_one_that_comes_as_the_bar_goes_ends_low()
    {
        using var on = new WindowsAnimations(true);
        using var app = new ShotCardApp("shothand-glide", ShotCardApp.Steps(Shot, Shot, Shot, Shot), wait: false, env: WithBar);
        app.Says("bar hidden: at rest", "the bar did not hide at rest", 20000);
        app.Card();
        BarReaches(app);
        var low = app.Rect(); double s = app.Scale;
        var pic = app.Rect("shot.card.picture");
        int reach = (int)(100 * s), x = pic.X + pic.Width / 2;
        var area = Rectangle.FromLTRB(x - 1, pic.Top - reach, x + 2, Math.Min(FrameProbe.ScreenH, pic.Bottom + (int)(16 * s)));

        void Smooth(FilmStrip film, Color[] col, int from, int to, string why)
        {
            var p = Path(film, pic, col, reach - 6, 10);
            string said = string.Join(" ", p.Select(q => $"{q.Ms:0}:{q.D}"));
            Console.WriteLine($"SHOT-GLIDE {why}: {said}");
            int way = Math.Abs(to - from), sign = Math.Sign(to - from);
            Assert.IsTrue(way > 20 * s && Math.Abs(p[^1].D - to) <= 1, $"{why}: ends at {p[^1].D}, not {to}: {said}");
            var mid = p.Where(q => Math.Abs(q.D - from) > 2 && Math.Abs(q.D - to) > 2).Select(q => q.D).Distinct().ToList();
            // A jump is over within one picture. A runner that misses most of the way still shows two places on it, and the time it took.
            bool At(int d, int place) => Math.Abs(d - place) <= 2;
            int first = p.FindIndex(q => !At(q.D, from) && !At(q.D, to));
            int left = first < 0 ? -1 : p.FindLastIndex(first, q => At(q.D, from)), there = first < 0 ? -1 : p.FindIndex(first, q => At(q.D, to));
            bool slow = left >= 0 && there >= 0 && p[there].Ms - p[left].Ms >= 100;
            // Fewer than 4 pictures taken on the way (counted before the card is looked for in them) cannot be asked for two places.
            int taken = slow ? film.Frames.Count(f => f.Ms > p[left].Ms && f.Ms < p[there].Ms) : 0;
            Assert.IsTrue(mid.Count >= 3 || slow && mid.Count >= (taken < 4 ? 1 : 2), $"{why}: a jump, not a glide ({taken} pictures on a slow way): {said}");
            int best = from;
            foreach (var q in p)
            {
                if (Math.Abs(best - to) > 2) Assert.IsTrue((q.D - best) * sign >= -2, $"{why}: it jerks back at {q.Ms:0} ms: {said}");
                Assert.IsTrue((q.D - to) * sign <= 14 * s, $"{why}: it shoots far past at {q.Ms:0} ms: {said}");
                if ((q.D - best) * sign > 0) best = q.D;
            }
        }

        var strip = new FilmStrip(area);
        var col = Column(strip, strip.Frames[0], x, pic);
        BarUp(app, "the bar comes");
        strip.Done(500, 4000);
        var high = app.Rect();
        Smooth(strip, col, 0, high.Y - low.Y, "up");
        app.Picture("hand-lifted");
        strip = new FilmStrip(area);
        BarDown(app, "the bar goes");
        strip.Done(500, 4000);
        Smooth(strip, col, high.Y - low.Y, 0, "down");
        Assert.AreEqual(low, app.Rect(), "back in its place");

        // a card shown while the bar is on its way out never stays where the bar was
        foreach (int early in new[] { 0, 250, 500 })
        {
            app.Click("shot.card.close");
            BarFrameUp(app);
            var step = Task.Run(app.Step);
            Thread.Sleep(early);
            FrameProbe.CursorAway();
            step.GetAwaiter().GetResult();
            Assert.IsTrue(Host.Until(() => app.Shown() != IntPtr.Zero, 6000), "the next card did not come:\n" + app.Tail());
            Assert.IsTrue(Host.Until(() => app.Find("shot.card") is { } e && e.BoundingRectangle == low, 5000), $"{early} ms: the card hangs at {app.Rect()}, its place is {low}:\n{app.Tail()}");
        }
    }

    static void BarFrameUp(ShotCardApp app)
    {
        var bar = FrameProbe.Find(app.App.Proc.Id, BarApp.WindowTitle);
        FrameProbe.CursorAway();
        Host.Until(() => !FrameProbe.Showing(bar), 5000);
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(bar), 5000), "the bar did not come up:\n" + app.Tail());
        Thread.Sleep(600);
    }

    [TestMethod]
    public void With_animations_off_the_card_is_simply_above_the_bar_and_a_lifted_card_takes_pointer_Save_and_Esc()
    {
        using var off = new WindowsAnimations(false);
        using var app = new ShotCardApp("shothand-still", ShotCardApp.Steps(Shot), wait: false, env: WithBar);
        app.Says("bar hidden: at rest", "the bar did not hide at rest", 20000);
        int seq = app.Card();
        BarReaches(app);
        var low = app.Rect(); double s = app.Scale;
        var pic = app.Rect("shot.card.picture");
        int reach = (int)(100 * s), x = pic.X + pic.Width / 2;
        var area = Rectangle.FromLTRB(x - 1, pic.Top - reach, x + 2, Math.Min(FrameProbe.ScreenH, pic.Bottom + (int)(16 * s)));
        var strip = new FilmStrip(area);
        var col = Column(strip, strip.Frames[0], x, pic);
        // every picture, those the card was not found in too: ms:place, or ms:?how far off the best match was
        string Way(FilmStrip film) => string.Join(" ", film.Frames.Select(f => (f.Ms, F: Find(film, f, x, pic, col, reach - 6, 10))).Select(q => q.F.Err < 25 ? $"{q.Ms:0}:{q.F.D}" : $"{q.Ms:0}:?{q.F.Err:0}"));
        BarUp(app, "the bar comes");
        strip.Done(500, 4000);
        var high = app.Rect();
        var up = Path(strip, pic, col, reach - 6, 10);
        string said = "up " + Way(strip);
        strip = new FilmStrip(area);
        BarDown(app, "the bar goes");
        double went = strip.Now;   // about: the log is read every 100 ms
        // a slow moment can end the film before the card is drawn in its place: film on until it is there
        Host.Until(() => Find(strip, strip.Newest, x, pic, col, reach - 6, 10) is { D: 0, Err: < 25 }, 4000, 20);
        strip.Done(300, 1000);
        var down = Path(strip, pic, col, reach - 6, 10);
        said += $"; down {Way(strip)}; the log said \"the bar went\" at about {went:0}";
        Console.WriteLine("SHOT-STILL " + said);
        Assert.IsTrue(high.Y < low.Y - 20 * s, $"the card went up: {low} to {high}");
        Assert.AreEqual($"0 {high.Y - low.Y}", string.Join(" ", up.Select(q => q.D).Distinct()), "up is one jump: " + said);
        Assert.AreEqual($"{high.Y - low.Y} 0", string.Join(" ", down.Select(q => q.D).Distinct()), "down is one jump: " + said);
        double there = down.First(q => q.D == 0).Ms;
        Assert.IsTrue(there - went <= 1000, $"the card was back in its place only {there - went:0} ms after the bar went: {said}");
        Assert.AreEqual(low, app.Rect(), "back in the corner");

        // everything works where the card is drawn while it is lifted
        BarUp(app, "again");
        Thread.Sleep(300);
        var save = app.Rect("shot.card.save");
        Assert.IsTrue(save.Bottom < low.Bottom - 20 * s, "Save is drawn with the lifted card");
        int held = app.Count($"#{seq}: held by the pointer");
        ShotApp.MoveTo(ShotCardApp.Mid(save), 2);
        Mouse.Click(ShotCardApp.Mid(save));
        Assert.IsTrue(Host.Until(() => app.Files().Length == 1, 5000), "Save on the lifted card wrote no file:\n" + app.Tail());
        Assert.IsTrue(app.Count($"#{seq}: held by the pointer") > held, "the pointer holds the lifted card:\n" + app.Tail());
        FrameProbe.CursorAway(); Thread.Sleep(1500);
        BarUp(app, "for Esc");
        Thread.Sleep(300);
        FrameProbe.Tap(0x1B);
        app.Gone(seq, "Esc");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void The_cards_buttons_answer_the_pointer_and_its_words_have_their_sizes(string theme)
    {
        using var app = new ShotCardApp("shothand-look-" + theme, ShotCardApp.Steps(Shot,
            """{"card":{"kind":"shot","title":"Screenshot saved","status":"Saved to Screenshots · 1280 × 720","warn":"Not copied: another app is holding the clipboard","saved":true,"fileName":"Screenshot.png","life":120000}}"""), theme, env: LongLife);
        ShotCardApp.Away();
        app.Card();
        app.Picture("hand-look-" + theme);
        Answers(app, "shot.card.save", theme);
        Answers(app, "shot.card.close", theme);
        app.Card();
        app.Picture("hand-look-warn-" + theme);
        Answers(app, "shot.card.folder", theme);
        Answers(app, "shot.card.copyPath", theme);
        var title = app.Rect("shot.card.title"); var status = app.Rect("shot.card.status"); var warn = app.Rect("shot.card.warn");
        Assert.IsTrue(title.Height > status.Height, $"the title's line ({title.Height}) is taller than the one under it ({status.Height})");
        // the warning's sign stands left of its words, in more than the card's own ground
        double s = app.Scale;
        var px = Win32.Grab(warn.X - (int)(18 * s), warn.Y, (int)(16 * s), (int)(16 * s));
        var g = Px(warn.X - (int)(18 * s), warn.Y);
        int ink = 0;
        for (int i = 0; i < px.Length; i += 4) if (FilmStrip.Off(Color.FromArgb(px[i + 2], px[i + 1], px[i]), g) > 40) ink++;
        Assert.IsTrue(ink > 12, $"{theme}: no sign beside the warning ({ink} pixels drawn)");
    }

    static void Answers(ShotCardApp app, string id, string theme)
    {
        ShotCardApp.Away(); Thread.Sleep(350);
        var r = app.Rect(id); double s = app.Scale;
        var at = new Point(r.X + r.Width / 2, r.Bottom - (int)(4 * s));
        // the whole card grows a little lighter under the pointer, so the button is held against the card right beside it
        var by = new Point(r.X - (int)(4 * s), r.Bottom + (int)(4 * s));
        Color before = Px(at.X, at.Y), ground = Px(by.X, by.Y);
        ShotApp.MoveTo(ShotCardApp.Mid(r)); Thread.Sleep(400);
        Color over = Px(at.X, at.Y), lit = Px(by.X, by.Y);
        // Save is filled, so the card's own light is not in it: its change counts as it is
        if (id == "shot.card.save") lit = ground;
        int answers = Math.Abs(over.R - before.R - (lit.R - ground.R)) + Math.Abs(over.G - before.G - (lit.G - ground.G)) + Math.Abs(over.B - before.B - (lit.B - ground.B));
        Console.WriteLine($"SHOT-HOVER {theme} {id}: {answers} ({before} to {over}, beside it {ground} to {lit})");
        app.Picture($"hand-over-{id[10..]}-{theme}");
        Assert.IsTrue(answers >= 15, $"{theme}: {id} does not answer the pointer: {before} then {over}, the card beside it {ground} then {lit}");
    }
}
