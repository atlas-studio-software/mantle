using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Mantle.UiTests.Clips;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Toasts;

/// <summary>What a banner looks like and how it moves, read from the screen's own pixels over a plain window: the parts of a card,
/// its ink, its shadow, how it comes, goes and makes room, and how the stack rides with the bar. The banners are toasts.testShow's
/// and toasts.testOwn's, so there is no Windows notification behind them.</summary>
[TestClass]
public class ToastsHandTests : ClipsKit
{
    const string Banners = "Mantle notifications";

    [TestCleanup]
    public void Rest()
    {
        FrameProbe.CursorAway();
        Host.KillAll();
        if (FrameProbe.PrimaryScale() != 100) { FrameProbe.SetScale(100); Host.Until(() => FrameProbe.PrimaryScale() == 100, 6000); }
    }

    /// The sender's picture square and round, the ink of the theme, the shadow (light only), nothing round the card, the red ink
    /// of a failure, five lines at most, and a screen reader that is told once.
    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void A_card_has_its_themes_ink_and_shadow_a_round_or_square_sender_and_nothing_round_it(string theme)
    {
        string red = Red();
        string many = string.Join(" ", Enumerable.Range(1, 60).Select(i => "word" + i));
        using BarApp app = Up("toastshand-look-" + theme, theme,
            $$"""{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Chat","title":"A round sender","body":"Short.","logo":"{{red}}","circle":true}""",
            $$"""{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Chat","title":"A square sender","body":"Short.","logo":"{{red}}"}""",
            """{"cmd":"testIds","ids":[]}""",
            $$"""{"cmd":"testOwn","key":"u","dnd":0,"quns":5,"tone":"error","title":"The update did not finish","body":"{{many}}","progress":"Stopped","pct":60,"actions":[{"id":"ok","label":"OK","primary":true}]}""");
        using var plain = Plain();
        FrameProbe.MoveTo(5, 5);
        // one listener as a screen reader has it (the whole desktop, there before the banner's window), one on that window itself
        var far = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var near = new System.Collections.Concurrent.ConcurrentQueue<string>();
        IDisposable Listen(AutomationElement on, System.Collections.Concurrent.ConcurrentQueue<string> to) =>
            on.RegisterAutomationEvent(Host.Uia.EventLibrary.Element.LiveRegionChangedEvent, TreeScope.Subtree, (e, _) => {
                try { to.Enqueue(e.Properties.AutomationId.ValueOrDefault ?? ""); } catch (Exception x) when (BarApp.Gone(x)) { }
            });
        int Told(System.Collections.Concurrent.ConcurrentQueue<string> by, long id) => by.Count(x => x == "toast-" + id);
        using var desktop = Listen(Host.Uia.GetDesktop(), far);
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        bool first = Host.Until(() => Told(far, 990001) > 0, 4000);
        using var window = Listen(Host.Uia.FromHandle(Handle(app, Banners)), near);
        double s = Win32.GetDpiForWindow(Handle(app, Banners)) / 96.0;
        Color ground = Pixel(Screen(plain).Left + 40, c.Top);

        // round, then square
        Assert.IsTrue(Reddish(Logo(app, 990001, 18, 18)) && !Reddish(Logo(app, 990001, 3, 3)), "the sender's picture is not round");
        Host.Screenshot("toasts-hand-round-" + theme);

        // the theme's ink, the shadow only in light, and nothing else round the card
        (int lo, int hi) = Ink(app, "title-990001");
        Assert.IsTrue(theme == "light" ? lo < 110 && hi > 200 : lo < 90 && hi > 190, $"the title's ink ({lo}..{hi}) is not the {theme} one");
        int face = Lum(Pixel(c.Left + 6, c.Top + c.Height / 2));
        Assert.IsTrue(theme == "light" ? face > 190 : face < 90, $"the card's face ({face}) is not the {theme} one");
        int under = Lum(ground) - Lum(Pixel(c.Left + c.Width / 2, c.Bottom + (int)(5 * s)));
        if (theme == "light") Assert.IsTrue(under >= 2, $"the light card has no shadow ({under})");
        else Assert.IsTrue(Math.Abs(under) <= 2, $"the dark card has a shadow ({under})");
        Rectangle w = FrameProbe.ShownPart(Handle(app, Banners));   // the window itself is as tall as the display
        var round = Win32.Grab(w.Left, w.Top, w.Width, w.Height);
        int wide = w.Width, high = w.Height, worst = 0;
        for (int y = 0; y < high; y++)
            foreach (int x in y == 0 || y == high - 1 ? Enumerable.Range(0, wide) : new[] { 0, wide - 1 })
                if (w.Left + x < FrameProbe.ScreenW && w.Top + y >= Screen(plain).Top)
                    worst = Math.Max(worst, FilmStrip.Off(ground, Color.FromArgb(round[(y * wide + x) * 4 + 2], round[(y * wide + x) * 4 + 1], round[(y * wide + x) * 4])));
        Assert.IsTrue(worst <= 6, $"the banner's window shows as a square round the card (its edge is {worst} off the ground)");
        if (theme == "dark") Assert.IsTrue(FilmStrip.Off(ground, Pixel(c.Left, c.Top)) <= 12, "the corner outside the round card is not see-through");

        Next(app, 990002);
        Still(app, "toast-990002");
        Assert.IsTrue(Reddish(Logo(app, 990002, 18, 18)) && Reddish(Logo(app, 990002, 3, 3)), "the sender's picture is not square");
        Assert.IsFalse(Reddish(Logo(app, 990002, 0, 0)), "the square sender's corners are not rounded");
        Host.Screenshot("toasts-hand-senders-" + theme);
        Host.Until(() => Told(near, 990002) > 0, 4000);
        string heard = $"heard on the desktop: {string.Join(", ", far)}; on the banners' window: {string.Join(", ", near)}";
        Assert.AreEqual(1, Told(near, 990002), "a screen reader is not told once that a second banner came; " + heard);
        Assert.IsTrue(first, "a screen reader is not told that the first banner came; " + heard);
        Assert.AreEqual(1, Told(far, 990001), "the first banner was read out more than once; " + heard);
        Assert.AreEqual(0, Told(near, 990001), "the first banner was read out again when the second came; " + heard);

        // Mantle's own, failed: red ink, a red line, five lines of text, a face that does not answer the pointer
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990001") == null && Find(app, "toast-990002") == null, 6000), "the apps' cards are still there:\n" + Said(app));
        Next(app, -1);
        c = Still(app, "toast--1");
        Assert.IsTrue(Danger(app, "title--1") > 60, $"a failure's title is not red ({Danger(app, "title--1")})");
        Assert.IsTrue(Danger(app, "app--1") < 40, "the app's name went red too, so red says nothing");
        Rectangle body = El(app, "body--1").BoundingRectangle, line = El(app, "progress--1").BoundingRectangle;
        Assert.IsTrue(body.Height > 4 * 18 * s && body.Height <= 5 * 18 * s + 3, $"a long text is not cut at five lines ({body.Height})");
        int at = line.Bottom + (int)Math.Round(6 * s);
        int left = c.Left + (int)(17 * s), full = c.Width - (int)(29 * s);
        Color done = Pixel(left + full * 30 / 100, at), rest = Pixel(left + full * 85 / 100, at);
        Assert.IsTrue(done.R - done.B > 60 && rest.R - rest.B < 40, $"the failed line is not red as far as it got ({done}, then {rest})");
        byte[] Face() => Win32.Grab(c.Left + (int)(4 * s), c.Top + c.Height / 2, 4, 12);
        byte[] was = Face();
        FrameProbe.MoveTo(c.Left + c.Width / 2, body.Top + body.Height / 2);
        Thread.Sleep(600);   // nothing is to happen
        Assert.IsTrue(Face().SequenceEqual(was), "Mantle's own card answers the pointer as if a click opened something");
        Host.Screenshot("toasts-hand-failed-" + theme);
    }

    /// Comes from the right while it fades in, its place there before it; goes to the right while it fades; the others slide to
    /// their places; a line with no percent slides. With Windows' animations off all of it is a fade or a still.
    [TestMethod]
    public void Banners_come_go_and_make_room_as_one_movement_and_only_fade_with_animations_off()
    {
        using var on = new WindowsAnimations(true);
        string Card(string t) => $$"""{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"{{t}}","body":"Same size every time."}""";
        using BarApp app = Up("toastshand-motion", "dark", Card("one"), Card("two"), Card("three"), Card("four"), Card("five"), Card("six"), Card("seven"), Card("eight"), Card("nine"), Card("ten"),
            """{"cmd":"testIds","ids":[]}""",
            """{"cmd":"testOwn","key":"u","dnd":0,"quns":5,"title":"Updating Mantle","progress":"Getting it ready"}""",
            """{"cmd":"testOwn","key":"u","title":"Updating Mantle","progress":"Still getting it ready"}""");
        using var plain = Plain();
        FrameProbe.MoveTo(5, 5);
        Next(app, 990001);
        Rectangle at = Still(app, "toast-990001");
        El(app, "x-990001").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => Handle(app, Banners) is var h && (h == IntPtr.Zero || !Win32.IsWindowVisible(h)), 5000), "the only banner did not go");
        var around = Rectangle.FromLTRB(at.Left - 20, at.Top - at.Height - 60, Math.Min(at.Right + 20, FrameProbe.ScreenW), at.Bottom + 4);
        Color ground = Pixel(around.Left, around.Top);
        int midY = at.Top + at.Height / 2, col = at.Left + 7, pad = at.Bottom - 7, edge;

        // ---- it comes
        var film = new FilmStrip(around);
        Next(app, 990002);
        film.Done().Save("toasts-hand-enter");
        edge = film.Left(film.Frames[^1], midY, ground);
        var seen = film.Frames.Select(f => (f, L: film.Left(f, midY, ground))).Where(x => x.L >= 0).ToList();
        Assert.IsTrue(seen.Count >= 4 && seen.Max(x => x.L) - edge is >= 2 and <= 13, $"the banner does not come from the right: its left edge was at {string.Join(" ", seen.Select(x => x.L))}");
        Falls(seen.Select(x => x.L), "the banner's left edge on its way in", 1);
        Falls(film.Frames.Select(f => FilmStrip.Off(film.At(f, at.Right - 40, pad), film.At(film.Frames[^1], at.Right - 40, pad))), "how see-through the banner is on its way in", 3);
        var bottoms = seen.Where(x => FilmStrip.Off(film.At(x.f, col + 12, pad), ground) > 60).Select(x => film.Runs(x.f, col + 12, ground)).Where(r => r.Count > 0).Select(r => r[^1].Bottom).Distinct().ToList();
        Assert.IsTrue(bottoms.Count == 1, $"the banner's place moved while it came: its bottom was at {string.Join(" ", bottoms)}");

        // ---- another comes: the first makes room by sliding
        int one = Still(app, "toast-990002").Top;
        film = new FilmStrip(around);
        Next(app, 990003);
        film.Done().Save("toasts-hand-room");
        int up = Still(app, "toast-990002").Top;
        var tops = Tops(film, col, ground);
        int rest = tops[0];   // where this column first meets the card at rest: a little under its top, inside the round corner
        string stood = $"it stood at {string.Join(" ", tops)} (its own top went from {one} to {up})";
        Console.WriteLine("ROOM: " + stood);
        // the window's old picture shown at a new place puts the card one card too high for a frame, and then back
        Assert.IsTrue(tops.Min() >= tops[^1] - 2 && tops.Max() <= rest + 2, "the banner above left the way between its two places: " + stood);
        Assert.IsFalse(tops.Zip(tops.Skip(1)).Any(p => p.Second > p.First + 2), "the banner above jumped up for a frame when another came: " + stood);
        Assert.IsTrue(tops.Distinct().Count() >= 4, $"the banner above jumped to its place: {string.Join(" ", tops)}");
        Falls(tops, "the banner above on its way up", 1);
        Assert.IsTrue(one - up > 40, "the banner above did not move, so this proves nothing");

        // ---- the lower one goes: to the right and fading, and the one above comes down without a jump
        film = new FilmStrip(around);
        El(app, "x-990003").AsButton().Invoke();
        film.Done().Save("toasts-hand-leave");
        var lefts = film.Frames.TakeWhile(f => film.Left(f, midY, ground) >= edge - 1).Select(f => film.Left(f, midY, ground)).ToList();
        Assert.IsTrue(lefts.Max() - edge is >= 3 and <= 13, $"the banner does not go to the right: its left edge was at {string.Join(" ", lefts)}");
        tops = Tops(film, col, ground);
        Assert.IsTrue(tops.Distinct().Count() >= 4 && Math.Abs(tops[^1] - rest) <= 1, $"the banner above did not slide down to {rest}: {string.Join(" ", tops)}");
        Falls(tops.Select(t => -t), "the banner above on its way down", 1);

        // ---- animations off: a fade in its place, and the one above is there at once, whole. Six times: a banner cut off by the
        // window's old shape stood there for one frame, and not every time
        using (new WindowsAnimations(false))
        {
            for (int n = 0; n < 6; n++) OneComesOneGoes(990004 + n, n == 0 ? "" : "-" + (n + 1));
            Next(app, 990010);
        }

        void OneComesOneGoes(int id, string nth)
        {
            film = new FilmStrip(around);
            Next(app, id);
            film.Done().Save("toasts-hand-reduced" + nth);
            tops = Tops(film, col, ground).Distinct().ToList();
            Assert.IsTrue(tops.Count <= 2, $"with animations off the banner above still slides, or is cut off for a frame ({id}): {string.Join(" ", tops)}");
            film = new FilmStrip(around);
            El(app, "x-" + id).AsButton().Invoke();
            film.Done().Save("toasts-hand-reduced-leave" + nth);
            lefts = film.Frames.Select(f => film.Left(f, midY, ground)).Where(l => l >= 0).Distinct().ToList();
            Assert.IsTrue(lefts.Max() - edge <= 1, $"with animations off the banner still goes to the right: {string.Join(" ", lefts)}");
            tops = Tops(film, col, ground).Distinct().ToList();
            Assert.IsTrue(tops.Count <= 2, $"with animations off the banner above slides down, or is cut off for a frame ({id}): {string.Join(" ", tops)}");
        }

        // ---- a line with no percent: it slides, and stands still with animations off
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990010") == null, 6000), "the apps' cards are still there:\n" + Said(app));
        Next(app, -1);
        Still(app, "toast--1");
        Assert.IsTrue(Moves(app, "Getting it ready") >= 8, "the line with no percent stands still");
        using (new WindowsAnimations(false))
        {
            Second(app, "--test-surface=show:toasts");
            Assert.IsTrue(Host.Until(() => Find(app, "progress--1")?.Name == "Still getting it ready", 6000), "the card was not brought up to date:\n" + Said(app));
            Assert.AreEqual(1, Moves(app, "Still getting it ready"), "with animations off the line with no percent moves");
            Host.Screenshot("toasts-hand-still-line");
        }
    }

    /// The banners' window is taller than its cards: what is above them belongs to the app under it, until a card stands there.
    [TestMethod]
    public void Above_the_banners_a_click_goes_to_the_app_under_them_until_a_card_stands_there()
    {
        const string card = """{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"Build finished","body":"All checks passed."}""";
        using BarApp app = Up("toastshand-under", "dark", card, card);
        using var plain = Plain();
        FrameProbe.MoveTo(5, 5);
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        IntPtr banners = Handle(app, Banners);
        double s = Win32.GetDpiForWindow(banners) / 96.0;
        int x = c.Left + c.Width / 2, y = c.Top - (int)(60 * s);
        Assert.IsTrue(FrameProbe.GetWindowRect(banners, out var w) && w.Left < x && x < w.Right && w.Top < y && y < w.Bottom, $"({x}, {y}) is not inside the banners' window ({w.Left},{w.Top},{w.Right},{w.Bottom}), so this proves nothing");
        Assert.AreEqual(banners, FrameProbe.TopAt(x, c.Top + c.Height / 2), "a click on the card does not reach it");
        Assert.AreEqual(plain.Hwnd, FrameProbe.TopAt(x, y), $"a click 60 above the card does not reach the app there (the card: {c}; the window's part: {FrameProbe.ShownPart(banners)})");

        Next(app, 990002);
        Rectangle up = Still(app, "toast-990001");
        Assert.IsTrue(up.Contains(x, y), $"the first card ({up}) does not stand at ({x}, {y}), so this proves nothing");
        Assert.AreEqual(banners, FrameProbe.TopAt(x, y), $"a click on the card that moved up does not reach it (the window's part: {FrameProbe.ShownPart(banners)})");
        Assert.IsTrue(FrameProbe.ShownPart(banners).Contains(up), $"the window's part ({FrameProbe.ShownPart(banners)}) cuts the upper card off ({up})");

        El(app, "x-990002").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => FrameProbe.TopAt(x, y) == plain.Hwnd, 5000), $"the place above the card that is left was not given back (the window's part: {FrameProbe.ShownPart(banners)})");
        Assert.AreEqual(c, Still(app, "toast-990001"), "the card did not come back to its place");
    }

    /// The stack rides with a bar that comes and goes, turns round where it is, never touches the bar, and is not put on top
    /// again for it. With animations off it steps once and still never touches the bar.
    [TestMethod]
    public void The_banners_ride_with_the_bar_and_never_touch_it()
    {
        using var on = new WindowsAnimations(true);
        FrameProbe.CursorAway();
        using BarApp app = BarApp.Launch("toastshand-ride", "dark", wait: false, env: new Dictionary<string, string> {
            ["MANTLE_TEST_HOVER"] = "1", ["MANTLE_SIDECAR_EXE"] = BuiltSidecar.Path,
            ["MANTLE_TEST_TOASTS"] = """[{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"Build finished","body":"All checks passed."}]""",
        });
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("bar hidden: at rest"), 25000), "the bar never said it was at rest");
        Host.Started(() => AppLog.Of(app));
        using var plain = Plain();
        FrameProbe.CursorAway();
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(bar), 5000), "the bar is up already");
        byte[] bare = Win32.Grab(0, 0, FrameProbe.ScreenW, FrameProbe.ScreenH);
        Next(app, 990001);
        Rectangle low = Still(app, "toast-990001");
        int x = low.Right - 9;
        var area = Rectangle.FromLTRB(x - 3, low.Top - 140, x + 4, FrameProbe.ScreenH);
        int raised = Regex.Count(AppLog.Of(app), "raised: ");

        foreach (bool full in new[] { true, false })
        {
            using var anim = new WindowsAnimations(full);
            string how = full ? "" : " (animations off)";
            var film = new FilmStrip(area);
            FrameProbe.CursorToEdge();
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(bar), 3000), "the bar did not come" + how);
            film.Done(700).Save("toasts-hand-ride-up" + (full ? "" : "-still"), 14);
            Rectangle high = Still(app, "toast-990001");
            Assert.IsTrue(low.Bottom - high.Bottom > 15, $"the banner ({high}) did not make room for the bar ({low} before)" + how);
            var way = Apart(film, "on the way up" + how, bar: true);
            Falls(way, "the banner on its way up" + how, 1);
            Assert.IsTrue(full ? way.Distinct().Count() >= 4 : way.Distinct().Count() <= 2, $"on the way up{how} the banner stood at {string.Join(" ", way)}");

            film = new FilmStrip(area);
            FrameProbe.CursorAway();
            Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(bar), 4000), "the bar did not go" + how);
            film.Done(700).Save("toasts-hand-ride-down" + (full ? "" : "-still"), 14);
            way = Apart(film, "on the way down" + how, bar: false);
            Falls(way.Select(t => -t), "the banner on its way down" + how, 1);
            Assert.IsTrue(full ? way.Distinct().Count() >= 4 : way.Distinct().Count() <= 2, $"on the way down{how} the banner stood at {string.Join(" ", way)}");
            Assert.AreEqual(low, Still(app, "toast-990001"), "the banner did not come back to its place" + how);
        }

        // turned round half-way: from where it is
        IntPtr w = Handle(app, Banners);
        int Bottom() { FrameProbe.GetWindowRect(w, out var r); return r.Bottom; }
        int down = Bottom();
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(bar), 3000), "the bar did not come");
        Still(app, "toast-990001");
        int top = Bottom();
        // turned after 20 px, so one pause of a slow PC cannot hide the whole way back
        Assert.IsTrue(down - top >= 35, $"the banner only has {down - top} px to go, too few to turn it round after 20");
        FrameProbe.CursorAway();
        bool turned = false;
        var trip = FilmStrip.Watch(Bottom, () => { if (!turned && Bottom() >= top + 20) { turned = true; FrameProbe.CursorToEdge(); } return false; }, 2500);
        Assert.AreEqual(top, trip[^1].V, "the banner is not above the bar that came back: " + string.Join(" ", trip.Select(p => $"{p.Ms:0}:{p.V}")));
        int lowest = trip.Max(p => p.V), i0 = trip.FindIndex(p => p.V == lowest);
        Assert.IsTrue(lowest > top + 2 && lowest <= down, "the banner never started down");
        Assert.IsTrue(trip.Skip(i0 + 1).Select(p => p.V).Distinct().Count() >= 3, "the banner jumped when the bar turned round: " + string.Join(" ", trip.Select(p => $"{p.Ms:0}:{p.V}")));
        Assert.AreEqual(raised, Regex.Count(AppLog.Of(app), "raised: "), "the banners were put on top again for a ride");

        // The card's top in every picture; the card and the bar are two things with the bare screen between them in each one.
        List<int> Apart(FilmStrip film, string when, bool bar)
        {
            var tops = new List<int>();
            bool met = false;
            foreach (var f in film.Frames)
            {
                int from = -1; var runs = new List<(int Top, int Bottom)>();
                for (int y = area.Top; y <= area.Bottom; y++)
                {
                    int i = (y * FrameProbe.ScreenW + x) * 4;
                    bool other = y < area.Bottom && FilmStrip.Off(film.At(f, x, y), Color.FromArgb(bare[i + 2], bare[i + 1], bare[i])) > 10;
                    if (other && from < 0) from = y;
                    if (!other && from >= 0) { if (y - from > 1) runs.Add((from, y)); from = -1; }
                }
                Assert.IsTrue(runs.Count > 0, $"the banner is not there {when} at {f.Ms:0} ms");
                Assert.IsTrue(Math.Abs(runs[0].Bottom - runs[0].Top - low.Height) <= 14, $"the banner and the bar touch {when} at {f.Ms:0} ms: {string.Join(" ", runs)} (the card is {low.Height} high)");
                met |= runs.Count > 1;
                tops.Add(runs[0].Top);
            }
            Assert.IsTrue(met, $"nothing of the bar was under the banner {when}, so this proves nothing");
            return tops;
        }
    }

    /// A banner that comes while the bar is up is simply above it from its first moment: its page does not start at the bottom
    /// and travel.
    [TestMethod]
    public void A_banner_that_comes_with_the_bar_up_stands_above_it_from_the_first_moment()
    {
        using var on = new WindowsAnimations(true);
        FrameProbe.CursorAway();
        using BarApp app = BarApp.Launch("toastshand-there", "dark", wait: false, env: new Dictionary<string, string> {
            ["MANTLE_TEST_HOVER"] = "1", ["MANTLE_SIDECAR_EXE"] = BuiltSidecar.Path,
            ["MANTLE_TEST_TOASTS"] = """[{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"Build finished","body":"All checks passed."}]""",
        });
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("bar hidden: at rest"), 25000), "the bar never said it was at rest");
        Host.Started(() => AppLog.Of(app));
        using var plain = Plain();
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        FrameProbe.CursorToEdge();
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(bar), 5000), "the bar did not come");
        Thread.Sleep(900);   // its own way up

        int Foot()
        {
            IntPtr h = Handle(app, Banners);
            return h != IntPtr.Zero && Win32.IsWindowVisible(h) && FrameProbe.GetWindowRect(h, out var r) ? r.Bottom : -1;
        }
        var task = Task.Run(() => FilmStrip.Watch(Foot, () => false, 6000));
        Next(app, 990001);
        Rectangle high = Still(app, "toast-990001");
        var feet = task.Result.Where(x => x.V >= 0).ToList();
        Assert.IsTrue(Win32.IsWindowVisible(bar), "the bar went, so this proves nothing");
        Assert.IsTrue(feet.Count == 1, "the banner's window travelled on its first showing: " + string.Join(" ", feet.Select(x => $"{x.V}@{x.Ms:0}")));
        Host.Screenshot("toasts-hand-there");

        // the place without the bar is lower: so the first moment was already the one above the bar
        FrameProbe.CursorAway();
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(bar), 5000), "the bar did not go");
        Rectangle low = Still(app, "toast-990001");
        Assert.IsTrue(low.Bottom - high.Bottom > 15, $"the banner stood at {high} with the bar and at {low} without it");
    }

    /// Another display scale while a banner is up: it stands in the corner again, in the new size, and answers a click. The pill
    /// opens the list, and a list that is open is not closed by the next banner. A rest closes the window. (What a click on a real
    /// app's banner opens is ToastsRoadsTests' in Core: a made-up one has no app, so its click opens nothing.)
    [TestMethod]
    public void A_banner_follows_the_display_scale_the_click_leaves_an_open_list_and_a_rest_takes_the_window()
    {
        const string card = """{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"Build finished","body":"All checks passed."}""";
        const string four = """{"cmd":"testShow","n":4,"sticky":true,"app":"Harbor Notes"}""";
        // the watch, so the list hears Esc as it does for a person
        using BarApp app = Launch("toastshand-scale", "light", watch: true, toasts: $"[{card},{four},{card},{card}]");
        Next(app, 990001);
        Rectangle a = Still(app, "toast-990001");
        Assert.AreEqual(100, FrameProbe.PrimaryScale(), "the display does not start at 100 %");
        string set = FrameProbe.SetScale(125);
        Assert.IsTrue(set.StartsWith("ok", StringComparison.Ordinal), "the display's scale could not be changed: " + set);
        Rectangle b = default;
        bool Stands() => Math.Abs(b.Width - 450) <= 2 && Math.Abs(FrameProbe.ScreenW - b.Right - (FrameProbe.ScreenW - a.Right) * 1.25) <= 3 && Math.Abs(FrameProbe.ScreenH - b.Bottom - (FrameProbe.ScreenH - a.Bottom) * 1.25) <= 4;
        Assert.IsTrue(Host.Until(() => { b = Find(app, "toast-990001")?.BoundingRectangle ?? default; return Stands(); }, 15000, 200), $"at 125 % the banner stands at {b} (at 100 %: {a}):\n" + Said(app));
        Thread.Sleep(800);   // the change is over, and its last message heard
        b = Find(app, "toast-990001")?.BoundingRectangle ?? default;
        Assert.IsTrue(Stands(), $"at 125 % the banner does not stay where it stood: {b} (at 100 %: {a}):\n" + Said(app));
        Rectangle big = b;
        // a card keeps the text height it was measured with, and one made at 125 % has its lines rounded up to whole pixels there:
        // the same corner and width, up to 2 px in the height (at the wrong scale it is 23 off)
        bool Like(Rectangle want) => b.X == want.X && b.Width == want.Width && Math.Abs(b.Bottom - want.Bottom) <= 1 && Math.Abs(b.Height - want.Height) <= 2;
        Host.Screenshot("toasts-hand-125");
        FrameProbe.SetScale(100);
        Assert.IsTrue(Host.Until(() => (b = Find(app, "toast-990001")?.BoundingRectangle ?? default) == a, 15000, 200), $"back at 100 % the banner stands at {b}, not {a}:\n" + Said(app));

        El(app, "toast-990001").Patterns.Invoke.Pattern.Invoke();
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("card 990001 clicked: opened"), 8000), "the banner does not answer a click after the scale changed:\n" + Said(app));
        Next(app, 990005);
        El(app, "more").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("\"+N more\": the list opened"), 8000), "the pill opened nothing:\n" + Said(app));
        IntPtr List() => FrameProbe.All(app.Proc.Id).Where(w => w.Title.StartsWith("Mantle pop-up", StringComparison.Ordinal) && FrameProbe.Showing(w.Hwnd)).Select(w => w.Hwnd).FirstOrDefault();
        Assert.IsTrue(Host.Until(() => List() != IntPtr.Zero, 5000), "the list is not on the screen:\n" + Said(app));
        Second(app, "--test-surface=show:toasts");
        if (Host.Until(() => Find(app, "toast-990006") != null, 3000)) El(app, "toast-990006").Patterns.Invoke.Pattern.Invoke();
        Thread.Sleep(1500);   // nothing is to happen
        Assert.AreNotEqual(IntPtr.Zero, List(), "the list went when another banner came or was clicked:\n" + Said(app));
        Host.Screenshot("toasts-hand-list-stays");
        FrameProbe.Tap(0x1B);
        Assert.IsTrue(Host.Until(() => List() == IntPtr.Zero, 5000), "Esc did not close the list");

        // the scale changes while no banner is up: the next one is right at once, and the last one is placed again
        Assert.IsTrue(Host.Until(() => FrameProbe.Find(app.Proc.Id, Banners) is var w && (w == IntPtr.Zero || !FrameProbe.Showing(w)), 8000), "a banner is still up:\n" + Said(app));
        set = FrameProbe.SetScale(125);
        Assert.IsTrue(set.StartsWith("ok", StringComparison.Ordinal), "the display's scale could not be changed again: " + set);
        Thread.Sleep(1500);
        Next(app, 990007);
        Assert.IsTrue(Host.Until(() => (b = Find(app, "toast-990007")?.BoundingRectangle ?? default) != default && Like(big), 15000, 200), $"a banner that came after the change stands at {b}, not {big}:\n" + Said(app));
        Console.WriteLine($"SCALE 125: there through the change {big}, made after it {b}");
        FrameProbe.SetScale(100);
        Assert.IsTrue(Host.Until(() => (b = Find(app, "toast-990007")?.BoundingRectangle ?? default) != default && Like(a), 15000, 200), $"back at 100 % again it stands at {b}, not {a}:\n" + Said(app));
        Console.WriteLine("SCALE log:\n" + Said(app));
        Second(app, "--test-rest=on:test");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990007") == null, 6000), "the banner stayed through the rest:\n" + Said(app));
        Assert.IsTrue(Host.Until(() => FrameProbe.Find(app.Proc.Id, Banners) == IntPtr.Zero, 40000), "the banners' window outlived the rest by 40 s:\n" + Said(app));
    }

    // ---- reading the screen ------------------------------------------------------------------------------------------------------

    static string Red()
    {
        using var bmp = new Bitmap(48, 48);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(214, 36, 36));
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// A plain grey window over the whole work area, so what is on it is Mantle's.
    static Host.Fixture Plain()
    {
        var f = new Host.Fixture("Plain ground", 100, 100, "pwsh.exe");
        FrameProbe.Maximise(f.Hwnd, frame: true);
        Assert.IsTrue(ZOrder.Foreground(f.Hwnd), "the plain window could not be put in front");
        Rectangle r = default;
        Assert.IsTrue(Host.Until(() => { r = Screen(f); return r.Width > FrameProbe.ScreenW * 9 / 10 && FilmStrip.Off(Pixel(r.Left + 60, r.Bottom - 200), Pixel(r.Right - 60, r.Bottom - 200)) == 0; }, 5000), $"the plain window is not plain ({r})");
        Thread.Sleep(500);   // Windows' own maximise movement
        return f;
    }

    static Rectangle Screen(Host.Fixture f) { FrameProbe.GetWindowRect(f.Hwnd, out var r); return Rectangle.FromLTRB(Math.Max(0, r.Left), Math.Max(0, r.Top) + 40, Math.Min(FrameProbe.ScreenW, r.Right), r.Bottom); }

    static Color Pixel(int x, int y) { var p = Win32.Grab(x, y, 1, 1); return Color.FromArgb(p[2], p[1], p[0]); }
    static int Lum(Color c) => (114 * c.B + 587 * c.G + 299 * c.R) / 1000;
    static bool Reddish(Color c) => c.R - c.G > 90 && c.R > 150;

    /// A pixel of the sender's picture: 16 in from the card's edge, level with the title.
    static Color Logo(BarApp app, long id, int dx, int dy)
    {
        Rectangle c = El(app, "toast-" + id).BoundingRectangle, t = El(app, "title-" + id).BoundingRectangle;
        return Pixel(c.Left + 16 + dx, t.Top + dy);
    }

    /// The darkest and the lightest pixel of a line of text.
    static (int Lo, int Hi) Ink(BarApp app, string id)
    {
        Rectangle r = El(app, id).BoundingRectangle;
        var p = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int lo = 255, hi = 0;
        for (int i = 0; i < p.Length; i += 4) { int l = (114 * p[i] + 587 * p[i + 1] + 299 * p[i + 2]) / 1000; lo = Math.Min(lo, l); hi = Math.Max(hi, l); }
        return (lo, hi);
    }

    /// How red the reddest pixel of a line of text is.
    static int Danger(BarApp app, string id)
    {
        Rectangle r = El(app, id).BoundingRectangle;
        var p = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int d = 0;
        for (int i = 0; i < p.Length; i += 4) d = Math.Max(d, p[i + 2] - Math.Max(p[i], p[i + 1]));
        return d;
    }

    static List<int> Tops(FilmStrip film, int col, Color ground) => film.Frames.Select(f => film.Runs(f, col, ground)).Where(r => r.Count > 0 && r[0].Bottom - r[0].Top > 8).Select(r => r[0].Top).ToList();

    /// Never the other way (by more than `slack`).
    static void Falls(IEnumerable<int> values, string what, int slack)
    {
        var v = values.ToList();
        int low = int.MaxValue;
        foreach (int x in v) { Assert.IsTrue(low == int.MaxValue || x <= low + slack, $"{what} went back: {string.Join(" ", v)}"); low = Math.Min(low, x); }
    }

    /// In how many places the line under these words was in two seconds.
    static int Moves(BarApp app, string words)
    {
        Assert.AreEqual(words, El(app, "progress--1").Name);
        Rectangle c = Still(app, "toast--1"), r = El(app, "progress--1").BoundingRectangle;
        var film = new FilmStrip(new Rectangle(c.Left + 16, r.Bottom + 6, c.Width - 32, 1));
        Thread.Sleep(2000);
        return film.Done(0, 1).Frames.Count;
    }

    // ---- how a banner is made and found ------------------------------------------------------------------------------------------

    BarApp Up(string profile, string theme, params string[] steps) => Launch(profile, theme, toasts: "[" + string.Join(",", steps) + "]");

    static void Next(BarApp app, long id)
    {
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-" + id) != null, 15000), $"banner {id} did not come:\n" + Said(app));
    }

    static AutomationElement? Find(BarApp app, string id)
    {
        try {
            IntPtr h = Handle(app, Banners);
            return h == IntPtr.Zero ? null : Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId(id));
        } catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    static AutomationElement El(BarApp app, string id)
    {
        AutomationElement? e = Host.Until(() => Find(app, id), 5000);
        Assert.IsNotNull(e, $"\"{id}\" is not on the banner:\n" + Said(app));
        return e!;
    }

    static Rectangle Still(BarApp app, string id)
    {
        Rectangle last = default;
        Assert.IsTrue(Host.Until(() => { Rectangle r = Find(app, id)?.BoundingRectangle ?? default; bool same = !r.IsEmpty && r == last; last = r; return same; }, 6000, 200), $"\"{id}\" does not come to rest:\n" + Said(app));
        return last;
    }

    static string Said(BarApp app) => string.Join("\n", AppLog.Of(app).Split('\n').Where(x => Regex.IsMatch(x, "toast|banner|card|dpi")).TakeLast(25));
}
