using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Layouts;

/// <summary>What the parity list left to be looked at by hand: which windows a save keeps, how each kind of window is put
/// back (maximized, minimized, already there, with a smallest size, busy), that nobody loses the front meanwhile, and the
/// pop-up in the dark theme, without movement and in a run nobody may see.</summary>
public sealed partial class LayoutsTests
{
    [StructLayout(LayoutKind.Sequential)] struct Placement { public int Length, Flags, Show; public Point Min, Max; public Win32.RECT Normal; }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref Placement p);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

    /// "Desk" (one window), "Two" (the same place and one to its right) and "Big" (the same window, maximized).
    static string Three(string exe)
    {
        static JsonNode Layout(string json) => JsonNode.Parse(json)!["layouts"]![0]!.DeepClone();
        var two = Layout(Saved("Two", exe, 0.05, 0.3, 0.3, 0.4));
        ((JsonArray)two["entries"]!).Add(Layout(Saved("-", exe, 0.6, 0.3, 0.3, 0.4))["entries"]![0]!.DeepClone());
        var big = Layout(Saved("Big", exe, 0.05, 0.3, 0.3, 0.4));
        big["entries"]![0]!["state"] = "max";
        return new JsonObject { ["layouts"] = new JsonArray(Layout(Saved("Desk", exe, 0.05, 0.3, 0.3, 0.4)), two, big) }.ToJsonString();
    }

    /// Picks the layout in this row of the Layouts menu and waits for its result.
    static void Restore(App app, int row, int rows)
    {
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, rows);
        Then(app, () => Press(app, "topbar.menu.1." + row), "layouts: shown (", "the layout gave no result", 30000);
    }

    /// Replaces the layout in this row of the Save menu: two presses, no key.
    static void Replace(App app, int row, int rows)
    {
        OpenMenu(app);
        Sub(app, SaveMenu, "Save layout…", 1, rows);
        Then(app, () => Press(app, "topbar.menu.1." + row), "topbar: armed: a layout row (layoutSave)", "Replace did not ask first");
        Thread.Sleep(400);   // past the double-click guard
        Then(app, () => Press(app, "topbar.menu.1." + row), "layouts: shown (", "the second press gave no result", 12000);
    }

    /// The pop-up's headline, once it starts like this, and the reason lines under it.
    static (string Text, List<string> Lines) Told(App app, string start)
    {
        string text = "";
        var lines = new List<string>();
        bool ok = Host.Until(() => {
            IntPtr h = FrameProbe.Find(app.Proc.Id, PopTitle);
            if (!FrameProbe.Showing(h)) return false;
            var root = Host.Uia.FromHandle(h);
            text = root.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast"))?.Name ?? "";
            lines.Clear();
            for (int i = 0; root.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast.line." + i)) is { } l; i++) lines.Add(l.Name);
            return text.StartsWith(start, StringComparison.Ordinal);
        }, 5000, 50);
        Assert.IsTrue(ok, $"the pop-up never said \"{start}…\" (last: \"{text}\"); the app's log:\n{Tail(app.Log)}");
        return (text, lines);
    }

    static IntPtr TheWindow(App app, ForegroundGuard guard)
    {
        var p = app.Fixtures().Single();
        guard.Own(p.Id);
        return Win32.WindowsOf(p.Id, FixtureTitle).Single();
    }

    /// Both windows of "Two": the one there was, and the one that restore started.
    static (IntPtr First, IntPtr Second) Two(App app, ForegroundGuard guard)
    {
        Restore(app, 0, 6);
        IntPtr first = TheWindow(app, guard);
        Restore(app, 1, 6);
        Told(app, "Two: 1 placed, 1 opened");
        var progs = app.Fixtures();
        Assert.AreEqual(2, progs.Count, "the layout of two did not start the one that was missing, once");
        foreach (var p in progs) guard.Own(p.Id);
        return (first, progs.SelectMany(p => Win32.WindowsOf(p.Id, FixtureTitle)).Single(h => h != first));
    }

    static Rectangle NormalSpot(IntPtr h)
    {
        var p = new Placement { Length = Marshal.SizeOf<Placement>() };
        Assert.IsTrue(GetWindowPlacement(h, ref p), "no placement for the test's window");
        return Rectangle.FromLTRB(p.Normal.Left, p.Normal.Top, p.Normal.Right, p.Normal.Bottom);
    }

    /// The saved part of the work area, give or take Windows' invisible borders.
    static void InPlace(Rectangle r, double x, double y, double w, double h, string why)
    {
        var work = FrameProbe.WorkArea();
        int ww = work.Right - work.Left, wh = work.Bottom - work.Top;
        Assert.IsTrue(Math.Abs(r.Left - work.Left - x * ww) <= 12 && Math.Abs(r.Top - work.Top - y * wh) <= 12
            && Math.Abs(r.Width - w * ww) <= 24 && Math.Abs(r.Height - h * wh) <= 24, $"{why}: {r} is not {x:P0}, {y:P0}, {w:P0} x {h:P0} of the work area {ww}x{wh}");
    }

    // ------------------------------------------------------------------ which windows a save keeps

    /// SNAP-135, SNAP-136: a minimized window and one on another virtual desktop are not kept, and the minimized one is said;
    /// no title goes to the file or the log.
    [TestMethod]
    public void A_save_keeps_the_windows_on_this_desktop_and_says_which_it_left_out()
    {
        using var app = Launch("layouts-which", Three);
        using var guard = new ForegroundGuard("layouts-which", app.Proc.Id);
        var (first, second) = Two(app, guard);

        Replace(app, 2, 5);
        Told(app, "Replaced Desk: 2 windows");
        Assert.AreEqual(2, Stored(app)[0]!["entries"]!.AsArray().Count, "both windows are on screen, and the layout does not hold two");

        ShowWindow(second, 7 /* SW_SHOWMINNOACTIVE */);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(second), 3000), "the test could not minimize its own window");
        Replace(app, 2, 5);
        var told = Told(app, "Replaced Desk: 1 window");
        Assert.IsTrue(told.Lines.Any(l => l.StartsWith("1 minimised window left out", StringComparison.Ordinal)), "the pop-up does not say that a minimized window was left out: " + string.Join(" | ", told.Lines));
        Host.Screenshot("layouts-hand-left-out");
        Assert.AreEqual(1, Stored(app)[0]!["entries"]!.AsArray().Count);
        ShowWindow(second, 4 /* SW_SHOWNOACTIVATE */);
        Assert.IsTrue(Host.Until(() => !Win32.IsIconic(second), 3000), "the test could not bring its own window back");

        string kept = Stored(app)[0]!["entries"]!.ToJsonString();
        bool made = false;
        try
        {
            Chord(0x44 /* D */);
            made = Host.Until(() => FrameProbe.Cloaked(first), 5000);
            if (!made) Assert.Inconclusive("this runner made no second desktop for Ctrl+Win+D");
            Replace(app, 2, 5);
            told = Told(app, "Desk: not saved");
            StringAssert.StartsWith(told.Lines.FirstOrDefault() ?? "", "there are no windows on screen to save");
            Assert.AreEqual(kept, Stored(app)[0]!["entries"]!.ToJsonString(), "a save that kept nothing changed the layout");
        }
        finally
        {
            if (made) { Chord(0x73 /* F4 */); Host.Until(() => !FrameProbe.Cloaked(first), 5000); }
        }
        Replace(app, 2, 5);
        Told(app, "Replaced Desk: 2 windows");
        Assert.IsFalse(Read(app.LayoutsFile).Contains(FixtureTitle, StringComparison.OrdinalIgnoreCase), "a window title was written to layouts.json");
        // only the lines window layouts writes itself: a --test run also traces the window in front by its title
        var own = app.Log.Split('\n').Where(l => l.Contains("layouts: ", StringComparison.Ordinal)).ToList();
        Assert.IsTrue(own.Any(l => l.Contains("replaced a layout of 2 windows", StringComparison.Ordinal)), "window layouts wrote nothing about the save, so its lines say nothing about titles");
        Assert.IsFalse(own.Any(l => l.Contains(FixtureTitle, StringComparison.OrdinalIgnoreCase)), "window layouts wrote a window title to the log");
    }

    /// Ctrl+Win and one key.
    static void Chord(byte vk)
    {
        const uint Up = 2, Ext = 1;
        keybd_event(0x11, 0, 0, IntPtr.Zero); keybd_event(0x5B, 0, Ext, IntPtr.Zero); keybd_event(vk, 0, 0, IntPtr.Zero);
        keybd_event(vk, 0, Up, IntPtr.Zero); keybd_event(0x5B, 0, Ext | Up, IntPtr.Zero); keybd_event(0x11, 0, Up, IntPtr.Zero);
    }

    // ------------------------------------------------------------------ how each kind of window is put back

    /// SNAP-139: a maximized entry is maximized and keeps where it goes back to; a minimized window comes back into its spot;
    /// one that is there already is not touched at all.
    [TestMethod]
    public void A_maximized_a_minimized_and_an_already_placed_window_each_end_as_they_were_saved()
    {
        using var app = Launch("layouts-states", Three);
        using var guard = new ForegroundGuard("layouts-states", app.Proc.Id);
        Restore(app, 0, 6);
        IntPtr w = TheWindow(app, guard);
        InPlace(Rect(w), 0.05, 0.3, 0.3, 0.4, "the started window");
        Told(app, "Desk: 1 opened");

        // two pixels off is "already there": a move would put it back on the pixel
        var at = Rect(w);
        var off = new Rectangle(at.X + 2, at.Y + 2, at.Width, at.Height);
        SetWindowPos(w, IntPtr.Zero, off.X, off.Y, off.Width, off.Height, 0x0014);
        Assert.IsTrue(Host.Until(() => Rect(w) == off, 3000), "the test could not move its own window");
        Restore(app, 0, 6);
        Told(app, "Desk: all 1 window is already in place");
        Assert.AreEqual(off, Rect(w), "a window that was in place was moved");

        ShowWindow(w, 7 /* SW_SHOWMINNOACTIVE */);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(w), 3000), "the test could not minimize its own window");
        Restore(app, 0, 6);
        Told(app, "Desk: 1 placed");
        Assert.IsTrue(Host.Until(() => !Win32.IsIconic(w), 3000), "the minimized window did not come back");
        InPlace(Rect(w), 0.05, 0.3, 0.3, 0.4, "the window that was minimized");

        // maximized from somewhere else: its way back is the saved spot, not where it was
        Move(w, new Rectangle(at.X + 200, at.Y + 60, 440, 300));
        Restore(app, 2, 6);
        Told(app, "Big: 1 placed");
        Assert.IsTrue(Host.Until(() => FrameProbe.IsZoomed(w), 3000), "a window saved maximized is not maximized");
        InPlace(NormalSpot(w), 0.05, 0.3, 0.3, 0.4, "where the maximized window goes back to");
        Host.Screenshot("layouts-hand-max");
        Restore(app, 2, 6);
        Told(app, "Big: all 1 window is already in place");
        Assert.IsTrue(FrameProbe.IsZoomed(w), "a maximized window that was in place is not maximized any more");
        Assert.AreEqual(1, app.Fixtures().Count, "a restore of an open program started it again");
    }

    /// SNAP-143: a window that will not be so small keeps its size and the pop-up says so; one that is busy, and one that has
    /// stopped answering, are left where they are, in plain words. (A window run as administrator needs a person.)
    [TestMethod]
    public void A_window_with_a_smallest_size_and_one_that_does_not_answer_are_said_in_plain_words()
    {
        using var app = Launch("layouts-refused", exe => Saved("Desk", exe, 0.05, 0.3, 0.2, 0.25));
        using var guard = new ForegroundGuard("layouts-refused", app.Proc.Id);
        Restore(app, 0, 4);
        IntPtr w = TheWindow(app, guard);
        int narrow = Rect(w).Width;
        Win32.PostMessageW(w, 0x100, (IntPtr)0x74 /* F5 */, 0);
        Assert.IsTrue(Host.Until(() => Rect(w).Width >= 640 && Rect(w).Width > narrow, 3000), $"the test's window took no smallest size: {Rect(w)}");
        // it grew where it stood, on its saved corner: from there a restore has nothing to move, so it starts from somewhere else
        Move(w, new Rectangle(FrameProbe.WorkArea().Left + 420, FrameProbe.WorkArea().Top + 60, 660, 470));
        Restore(app, 0, 4);
        var told = Told(app, "Desk: 1 placed");
        Assert.IsTrue(told.Lines.Any(l => l.Contains("it kept a bigger size (", StringComparison.Ordinal) && l.Contains("it has a minimum size", StringComparison.Ordinal)), "the pop-up does not say that the window stayed bigger: " + string.Join(" | ", told.Lines));
        Host.Screenshot("layouts-hand-bigger");

        var stay = new Rectangle(FrameProbe.WorkArea().Left + 260, FrameProbe.WorkArea().Top + 120, 660, 470);
        Move(w, stay);
        var asleep = System.Diagnostics.Stopwatch.StartNew();
        Win32.PostMessageW(w, 0x100, (IntPtr)0x75 /* F6: 14 s without an answer */, 0);
        Thread.Sleep(200);
        Restore(app, 0, 4);
        told = Told(app, "Desk: 1 couldn’t be moved");
        StringAssert.Matches(told.Lines.FirstOrDefault() ?? "", new("(did not answer right away|is not responding).*so it was left where it is"));
        Assert.IsTrue(asleep.ElapsedMilliseconds < 13500, "the restore took longer than the window was busy: it says nothing");
        Thread.Sleep((int)Math.Max(0, 6500 - asleep.ElapsedMilliseconds));   // Windows calls it hung after 5 s
        Restore(app, 0, 4);
        told = Told(app, "Desk: 1 couldn’t be moved");
        StringAssert.Matches(told.Lines.FirstOrDefault() ?? "", new("(did not answer right away|is not responding).*so it was left where it is"));
        foreach (var no in new[] { "UIPI", "0x", "SendMessage", "hwnd" }) Assert.IsFalse(told.Lines.Any(l => l.Contains(no, StringComparison.OrdinalIgnoreCase)), $"the pop-up says \"{no}\"");
        Host.Screenshot("layouts-hand-hung");
        Assert.IsTrue(asleep.ElapsedMilliseconds < 13500, "the second restore took longer than the window was busy");
        Thread.Sleep((int)Math.Max(0, 15000 - asleep.ElapsedMilliseconds));
        Assert.IsTrue(Near(Rect(w), stay), $"the window that did not answer was moved all the same: {Rect(w)}, not {stay}");
        Restore(app, 0, 4);
        Told(app, "Desk: 1 placed");
    }

    /// SNAP-162: somebody types in one window while a layout is put back round it, one window open and one minimized: every key
    /// arrives and the front is never lost, not even for a moment. A maximized one that is in place is not touched either.
    [TestMethod]
    public void A_restore_never_takes_the_front_from_the_window_you_type_in()
    {
        using var app = Launch("layouts-front", Three);
        using var guard = new ForegroundGuard("layouts-front", app.Proc.Id);
        var (first, second) = Two(app, guard);
        var work = FrameProbe.WorkArea();
        using var mine = new Host.Fixture("Typing goes here", work.Left + 340, work.Top + 60, Host.Fixture.NativeB);
        guard.Own(mine.Proc.Id);

        // both refuse the size they are asked for, which keeps the placing busy for about 2 s each: time to type in
        foreach (var h in new[] { first, second })
        {
            int narrow = Rect(h).Width;
            Win32.PostMessageW(h, 0x100, (IntPtr)0x74 /* F5 */, 0);
            Assert.IsTrue(Host.Until(() => Rect(h).Width >= 640 && Rect(h).Width > narrow, 3000), $"the test's window took no smallest size: {Rect(h)}");
        }
        Move(first, new Rectangle(work.Left + 120, work.Top + 90, 660, 470));
        ShowWindow(second, 7);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(second), 3000), "the test could not minimize its own window");
        TypeThrough(app, guard, mine, 1, 300, "putting back an open and a minimized window", first, second);
        var told = Told(app, "Two: 2 placed");
        Assert.IsTrue(told.Lines.Any(l => l.Contains("it kept a bigger size (", StringComparison.Ordinal)), "no window kept its bigger size, so the placing was not slowed: " + string.Join(" | ", told.Lines));
        Assert.IsTrue(!Win32.IsIconic(second), "the minimized window did not come back");

        // only a window that must be maximized may come to the front; once it is, nothing does
        ShowWindow(second, 7);
        Restore(app, 2, 6);
        IntPtr big = Host.Until(() => FrameProbe.IsZoomed(first) || FrameProbe.IsZoomed(second), 3000) ? (FrameProbe.IsZoomed(first) ? first : second) : IntPtr.Zero;
        Assert.AreNotEqual(IntPtr.Zero, big, "no window was maximized");
        TypeThrough(app, guard, mine, 2, 500, "a maximized window that is in place");
        Told(app, "Big: all 1 window is already in place");
        Assert.IsTrue(FrameProbe.IsZoomed(big), "the maximized window was touched");
    }

    /// Picks a layout from the menu (which has the keyboard while it is open), puts the typing window in front again (a --test
    /// run does not give the front back after a pick) and types from then until so long after the result.
    /// <param name="placed">the windows that must move meanwhile, the minimized one last; none = nothing moves, so there is
    /// no placing to type in</param>
    static void TypeThrough(App app, ForegroundGuard guard, Host.Fixture mine, int row, int after, string what, params IntPtr[] placed)
    {
        const ushort Key = 0x4A;
        const string Result = "layouts: shown (";
        guard.Front(mine.Hwnd, "the test's typing window never came to the front");
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 6);

        var start = DateTime.Now;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string At(long ms) => ms < 0 ? "never" : start.AddMilliseconds(ms).ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        var was = placed.Select(Rect).ToArray();
        var moved = placed.Select(_ => -1L).ToArray();   // when each window was first seen somewhere else
        var keys = new List<long>();
        bool stop = false;
        var watching = new Thread(() => {
            while (!Volatile.Read(ref stop))
            {
                for (int i = 0; i < placed.Length; i++) if (moved[i] < 0 && Rect(placed[i]) != was[i]) moved[i] = clock.ElapsedMilliseconds;
                Thread.Sleep(10);
            }
        }) { IsBackground = true };
        var typing = new Thread(() => { while (!Volatile.Read(ref stop)) { keys.Add(clock.ElapsedMilliseconds); FrameProbe.Tap(Key); Thread.Sleep(40); } }) { IsBackground = true };

        int results = Count(app.Log, Result), lost, had;
        long ended = -1;
        watching.Start();
        try
        {
            Press(app, "topbar.menu.1." + row);
            guard.Front(mine.Hwnd, "the test's typing window never came to the front after the pick");
            lost = mine.LostFront;
            had = mine.Keys.Count(k => k == Key);
            typing.Start();
            if (Host.Until(() => Count(app.Log, Result) > results, 30000, 20)) ended = clock.ElapsedMilliseconds;
            Thread.Sleep(after);
        }
        finally
        {
            Volatile.Write(ref stop, true);
            watching.Join(3000);
            if (typing.IsAlive) typing.Join(3000);
        }
        int sent = keys.Count;
        long began = moved.Length == 0 || moved.Contains(-1) ? -1 : moved.Min();
        Console.WriteLine($"{what}: picked {At(0)}; windows first moved {string.Join(", ", moved.Select(At))}; result {At(ended)}; {sent} keys, the first {At(sent > 0 ? keys[0] : -1)}, the last {At(sent > 0 ? keys[^1] : -1)}, {keys.Count(t => began >= 0 && t >= began && t <= ended)} of them during the placing; the app's lines:\n"
            + string.Join("\n", app.Log.Split('\n').Where(l => l.Contains("layouts: ", StringComparison.Ordinal)).TakeLast(3)));
        Assert.IsTrue(ended >= 0, $"{what}: the layout gave no result; the app's log:\n{Tail(app.Log)}");

        Host.Until(() => mine.Keys.Count(k => k == Key) - had >= sent, 2000);
        Assert.IsTrue(sent >= (placed.Length > 0 ? 10 : 5), $"{what}: only {sent} keys were typed, too few to tell");
        Assert.AreEqual(sent, mine.Keys.Count(k => k == Key) - had, $"{what}: keys got lost");
        Assert.AreEqual(lost, mine.LostFront, $"{what}: the typing window lost the front");
        Assert.AreEqual(mine.Hwnd, Win32.GetForegroundWindow(), $"{what}: another window is in front");
        if (placed.Length == 0) return;
        Assert.IsTrue(began >= 0, $"{what}: a window was never seen to move");
        Assert.IsTrue(keys.Any(t => t >= began && t <= ended), $"{what}: says nothing: no key was typed while the windows were being placed");
        Assert.IsTrue(keys[0] < moved[^1], $"{what}: says nothing: the minimized window was back before the first key");
    }

    // ------------------------------------------------------------------ the pop-up

    /// SNAP-169: the dark pop-up reads over a light window and over the bare desktop, and with Windows' animations off it is
    /// simply there; with them on it fades.
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void The_dark_pop_up_reads_over_any_window_and_only_fades_when_windows_do(bool moves)
    {
        using var motion = new WindowsAnimations(moves);
        string tag = moves ? "" : "-still";
        using var app = Launch("layouts-dark" + tag, exe => Saved("Desk", exe, 0, 0, 1, 0.94), theme: "dark");
        using var guard = new ForegroundGuard("layouts-dark" + tag, app.Proc.Id);
        Restore(app, 0, 4);
        IntPtr w = TheWindow(app, guard);
        Told(app, "Desk: 1 opened");
        IntPtr pop = FrameProbe.Find(app.Proc.Id, PopTitle);
        Gone(app);

        // over the light window: it is already in place, so nothing but the pop-up changes there
        Restore(app, 0, 4);
        Told(app, "Desk: all 1 window is already in place");
        Thread.Sleep(400);
        Reads(pop, "layouts-hand-dark-light" + tag);
        var area = Pane(pop);
        Assert.IsTrue(Rect(w).Bottom - 8 /* Windows' invisible border */ >= area.Bottom, $"the light window {Rect(w)} does not lie behind the whole pop-up {area}");
        Gone(app);
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 4);
        var film = new FilmStrip(area);
        Then(app, () => Press(app, "topbar.menu.1.0"), "layouts: shown (", "the layout gave no result", 12000);
        film.Done(400).Save("layouts-hand-dark-film" + tag);
        var end = film.Frames[^1];
        int x = area.Left + area.Width / 2, y = area.Top + area.Height / 2;
        while (y > area.Top + 2 && FilmStrip.Off(film.At(end, x, y), film.At(film.Frames[0], x, y)) < 60) y -= 2;
        Color from = film.At(film.Frames[0], x, y), to = film.At(end, x, y);
        Assert.IsTrue(FilmStrip.Off(from, to) >= 60, "the film shows no pop-up");
        int between = film.Frames.Count(f => FilmStrip.Off(film.At(f, x, y), from) > 12 && FilmStrip.Off(film.At(f, x, y), to) > 12);
        if (moves) Assert.IsTrue(between >= 2, $"with animations on the pop-up does not fade: {between} picture(s) on the way");
        else Assert.IsTrue(between <= 1, $"with animations off the pop-up still fades: {between} pictures on the way");
        Gone(app);

        // over the bare desktop
        Move(w, new Rectangle(area.Left, area.Top - 400, 420, 300));
        Restore(app, 0, 4);
        Told(app, "Desk: 1 placed");
        ShowWindow(w, 7);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(w), 3000), "the test could not minimize its own window");
        Thread.Sleep(400);
        Reads(pop, "layouts-hand-dark-desktop" + tag);
    }

    static void Gone(App app) => Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, PopTitle)), 12000), "the pop-up did not go away:\n" + Tail(app.Log));

    /// The part of the pop-up's window that is drawn: the window is a fixed, larger, see-through one, cut to the pane's shape.
    static Rectangle Pane(IntPtr pop)
    {
        Assert.AreNotEqual(0, GetWindowRgnBox(pop, out var cut), "the pop-up's window is not cut to its pane");
        var r = Rect(pop);
        return new Rectangle(r.Left + cut.Left, r.Top + cut.Top, cut.Right - cut.Left, cut.Bottom - cut.Top);
    }

    /// The pop-up's lightest marks against its ground, by the measure for readable text.
    static void Reads(IntPtr pop, string picture)
    {
        Assert.IsTrue(FrameProbe.Showing(pop), "the pop-up went before it was looked at");
        Host.Screenshot(picture);
        var r = Pane(pop);
        byte[] px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        static double Lin(byte v) { double c = v / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        var row = new List<double>();
        for (int y = r.Height / 4; y < r.Height * 3 / 4; y++)
            for (int x = r.Width / 4; x < r.Width * 3 / 4; x++)
            {
                int i = (y * r.Width + x) * 4;
                row.Add(0.0722 * Lin(px[i]) + 0.7152 * Lin(px[i + 1]) + 0.2126 * Lin(px[i + 2]));
            }
        row.Sort();
        double ground = row[row.Count / 2], ink = row[(int)(row.Count * 0.997)];
        double ratio = (ink + 0.05) / (ground + 0.05);
        Assert.IsTrue(ratio >= 4.5, $"{picture}: the words stand {ratio:0.0} to 1 from their ground (wanted 4.5): ink {ink:0.000}, ground {ground:0.000}");
    }

    /// SNAP-170: a test run nobody may see: the pop-up is made and says its words, but not one pixel changes and a click goes
    /// through it.
    [TestMethod]
    public void In_a_run_nobody_may_see_the_pop_up_shows_nothing_and_takes_no_click()
    {
        using var app = Launch("layouts-unseen", Three, seen: false);
        using var guard = new ForegroundGuard("layouts-unseen", app.Proc.Id);
        Restore(app, 0, 6);
        IntPtr w = TheWindow(app, guard);
        Told(app, "Desk: 1 opened");
        Gone(app);
        Restore(app, 0, 6);
        Told(app, "Desk: all 1 window is already in place");
        IntPtr pop = FrameProbe.Find(app.Proc.Id, PopTitle);
        var r = Rect(pop);
        byte[] with = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        Assert.IsTrue(GetLayeredWindowAttributes(pop, out _, out byte alpha, out uint flags) && (flags & 2) != 0 && alpha == 0, $"the pop-up is not fully see-through (alpha {alpha}, flags {flags})");
        long ex = GetWindowLongPtr(pop, -20).ToInt64();
        Assert.IsTrue((ex & 0x20) != 0 && (ex & 0x08000000) != 0, $"the pop-up nobody sees takes clicks or keys (ex style 0x{ex:x})");
        Assert.AreNotEqual(pop, FrameProbe.TopAt(r.Left + r.Width / 2, r.Top + r.Height / 2), "a click on the pop-up nobody sees would land on it");
        Assert.IsTrue(FrameProbe.Showing(pop), "the pop-up went before it was looked at");
        Gone(app);
        Assert.IsTrue(with.AsSpan().SequenceEqual(Win32.Grab(r.X, r.Y, r.Width, r.Height)), "the pop-up nobody may see changed what is on the screen");
        Assert.IsTrue(Win32.IsWindowVisible(w));
    }
}
