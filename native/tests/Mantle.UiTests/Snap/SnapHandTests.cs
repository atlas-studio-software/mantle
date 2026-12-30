using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.BarFrame;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Snap;

/// <summary>
/// The rows of window snapping that used to be "by hand": what the refusals say about real windows (fixed size, full screen,
/// busy, hung, one that undoes a maximize), a maximized window's one movement, the pages and the pictures of Snap Assist, the
/// panel above everything and whole from its first picture, a rest, the display's scale and the exit. The rig is SnapSurfaceTests'.
/// </summary>
public partial class SnapSurfaceTests
{
    const long ThickFrame = 0x00040000, Caption = 0x00C00000;
    const uint NoActivate = 0x0010, NoZ = 0x0004, FrameChanged = 0x0020, NoSize = 0x0001, NoMove = 0x0002;

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

    [TestCleanup]
    public void BackTo100()
    {
        FrameProbe.CursorAway();
        if (FrameProbe.PrimaryScale() == 100) return;
        FrameProbe.SetScale(100);
        Host.Until(() => FrameProbe.PrimaryScale() == 100, 6000);
    }

    static void ToFront(IntPtr h, string what)
    {
        Assert.IsTrue(ZOrder.Foreground(h), what + " is in front");
    }

    static void NoticeSays(Run run, string words, string what)
    {
        run.Up("snap.notice", what);
        string said = "";
        Assert.IsTrue(Host.Until(() => run.Shown() is var h && h != IntPtr.Zero && (said = Part(Host.Uia.FromHandle(h), "snap.notice")?.Name ?? "").Contains(words, StringComparison.Ordinal), 3000, 30),
            $"{what}: the notice says '{said}'\n" + run.Tail());
    }

    static int Times(string text, string part)
    {
        int n = 0;
        for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    /// A second start of the same profile: the app's own command line.
    static void Second(Run run, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", "--profile-name=" + run.App.Profile, "--user-data=" + Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + run.App.Profile), arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    static bool Same(byte[] a, byte[] b, double share, out double got, int off = 14)
    {
        int same = 0, n = Math.Min(a.Length, b.Length) / 4;
        for (int i = 0; i < n * 4; i += 4)
            if (Math.Abs(a[i] - b[i]) <= off && Math.Abs(a[i + 1] - b[i + 1]) <= off && Math.Abs(a[i + 2] - b[i + 2]) <= off) same++;
        got = same / (double)Math.Max(1, n);
        return got >= share;
    }

    // ------------------------------------------------------------ the refusals

    /// The window has not moved yet: once Windows stops counting it as maximized, the edge it reports takes in the frame that hangs a few px over the screen.
    static bool StillMaximized(Rectangle p, Rectangle full, double scale) => p.Contains(full) && Rectangle.Inflate(full, (int)(10 * scale), (int)(10 * scale)).Contains(p);

    /// SNAP-036: a maximized window goes to its half in one movement: no stop at its own size on the way.
    [TestMethod]
    public void A_maximized_window_goes_to_its_half_in_one_movement()
    {
        using var run = new Run("onemove", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        ToFront(a.Hwnd, "the test's window");
        run.Press(a.Hwnd, "Win+Up");
        Assert.IsTrue(Host.Until(() => IsZoomed(a.Hwnd), 3000, 30), "Win+Up did not maximize the window\n" + run.Tail());
        Thread.Sleep(700);
        int one = Times(run.Log(), " 1 move(s)");
        Rectangle full = Seen(a.Hwnd);
        var places = new List<Rectangle> { full };
        bool stop = false;
        var eye = new Thread(() => { while (!Volatile.Read(ref stop)) { Rectangle r = Seen(a.Hwnd); if (r != places[^1]) places.Add(r); Thread.Sleep(2); } }) { IsBackground = true };
        eye.Start();
        run.Press(a.Hwnd, "Win+Left");
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left from maximized");
        Thread.Sleep(700);
        Volatile.Write(ref stop, true);
        eye.Join(2000);
        Assert.AreEqual(1, places.Count(p => !StillMaximized(p, full, Win32.GetDpiForWindow(a.Hwnd) / 96.0)), "the window stood at more than its first and its last place: " + string.Join(" then ", places) + "\n" + run.Tail());
        Assert.IsTrue(Times(run.Log(), " 1 move(s)") > one, "the snap was not one move\n" + run.Tail());
    }

    /// SNAP-039, 040, 041: a window that undoes a maximize, one with no resize border, one over the whole screen.
    [TestMethod]
    public void A_window_that_undoes_a_maximize_a_fixed_one_and_a_full_screen_one_are_each_told_why()
    {
        using var run = new Run("refused", "dark");
        var a = run.Start("Stubborn tool", 200, 160);
        ToFront(a.Hwnd, "the window that undoes a maximize");
        Type(VirtualKeyShort.F9);
        Rectangle at = Seen(a.Hwnd);
        run.Press(a.Hwnd, "Win+Up");
        NoticeSays(run, "did not maximize", "Win+Up on a window that undoes it");
        Assert.IsFalse(IsZoomed(a.Hwnd), "the window is maximized after all");
        Assert.AreEqual(at, Seen(a.Hwnd), "the window that undid it is somewhere else");

        var b = run.Start("Fixed size tool", 240, 200, Host.Fixture.NativeB);
        long style = GetLong(b.Hwnd, -16).ToInt64();
        SetLong(b.Hwnd, -16, new IntPtr(style & ~ThickFrame));
        at = Seen(b.Hwnd);
        run.Press(b.Hwnd, "Win+Left");
        NoticeSays(run, "has a fixed size (it has no resize border), so it cannot be snapped to fill a zone", "Win+Left on a window with no resize border");
        Host.Screenshot("snap-hand-fixed");
        Assert.AreEqual(at, Seen(b.Hwnd), "a refused window was moved");
        ToFront(b.Hwnd, "the fixed window");
        run.Press(b.Hwnd, "Win+Up");
        Assert.IsTrue(Host.Until(() => IsZoomed(b.Hwnd), 3000, 30), "a window needs no resize border to be maximized\n" + run.Tail());

        var c = run.Start("Harbor Run", 240, 200);
        SetLong(c.Hwnd, -16, new IntPtr(GetLong(c.Hwnd, -16).ToInt64() & ~Caption));
        var mon = Win32.MonitorRect(c.Hwnd);
        Rectangle all = Rectangle.FromLTRB(mon.Left, mon.Top, mon.Right, mon.Bottom), put = all;
        for (int i = 0; i < 4 && Seen(c.Hwnd) != all; i++)   // the invisible resize edge is let out over the sides
        {
            SetWindowPos(c.Hwnd, IntPtr.Zero, put.X, put.Y, put.Width, put.Height, NoZ | FrameChanged);
            Thread.Sleep(200);
            Rectangle got = Seen(c.Hwnd);
            put = Rectangle.FromLTRB(put.Left + all.Left - got.Left, put.Top + all.Top - got.Top, put.Right + all.Right - got.Right, put.Bottom + all.Bottom - got.Bottom);
        }
        Assert.AreEqual(all, Seen(c.Hwnd), "the test's window is not over the whole screen");
        run.Press(c.Hwnd, "Win+Left");
        NoticeSays(run, "is full screen", "Win+Left on a borderless window over the whole screen");
        Host.Screenshot("snap-hand-fullscreen");
        Assert.AreEqual(all, Seen(c.Hwnd), "a full-screen window was moved");
    }

    /// SNAP-043: a window whose app does not answer, first for a moment and then for long, is left where it is and says so.
    [TestMethod]
    public void A_busy_window_and_a_hung_one_are_left_where_they_are_and_said_so()
    {
        using var run = new Run("hung", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        ToFront(a.Hwnd, "the test's window");
        Rectangle at = Seen(a.Hwnd);
        Keyboard.Type(VirtualKeyShort.F6);                                 // its thread sleeps 14 s from here
        var t = Stopwatch.StartNew();
        Thread.Sleep(150);
        run.Press(a.Hwnd, "Win+Left");
        NoticeSays(run, "is busy and did not answer, so it was left where it is. Try again in a moment.", $"Win+Left {t.ElapsedMilliseconds} ms into its work");
        Assert.AreEqual(at, Seen(a.Hwnd), "a busy window was moved");
        Thread.Sleep((int)Math.Max(0, 6500 - t.ElapsedMilliseconds));
        run.Press(a.Hwnd, "Win+Left");
        NoticeSays(run, "is not responding, so it was left where it is. Try again once it responds.", $"Win+Left {t.ElapsedMilliseconds} ms into its work");
        Host.Screenshot("snap-hand-hung");
        Assert.AreEqual(at, Seen(a.Hwnd), "a hung window was moved");
        Thread.Sleep((int)Math.Max(0, 15500 - t.ElapsedMilliseconds));
        run.Press(a.Hwnd, "Win+Left");
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left once it answers again");
    }

    // ------------------------------------------------------------ the panel

    /// SNAP-077, 096: Win+Z while another program is typed in, with an always-on-top window where the picker comes: the picker is
    /// above it and has the arrows at once.
    [TestMethod]
    public void The_picker_takes_the_arrows_at_once_and_is_above_an_always_on_top_window()
    {
        using var typed = new Host.Fixture("Team notes", 40, 420, exe: Host.Fixture.NativeB);
        using var top = new Host.Fixture("Always on top", 300, 180, exe: Host.Fixture.NativeB);
        using var run = new Run("above", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        SetWindowPos(top.Hwnd, new IntPtr(-1), 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        ToFront(typed.Hwnd, "the window being typed in");
        Type(VirtualKeyShort.KEY_Q);
        Assert.IsTrue(Host.Until(() => typed.Keys.Contains((int)VirtualKeyShort.KEY_Q), 2000, 30), "the other window is not being typed in");

        run.Press(a.Hwnd, Chord);
        run.HasKeys("Win+Z over another program");
        Keyboard.Type(VirtualKeyShort.RIGHT);
        var w = run.Up("snap.picker", "Win+Z");
        WaitChosen(run, w, "snap.zone.halves.1", "the first arrow");
        Assert.IsFalse(typed.Keys.Contains((int)VirtualKeyShort.RIGHT), "the arrow went to the window underneath");
        StringAssert.Contains(Foot(w), "right half", "the foot says the zone, not a warning");
        Host.Screenshot("snap-hand-above");

        Rectangle face = Need(w, "snap.picker").BoundingRectangle, under = Seen(top.Hwnd), both = Rectangle.Intersect(face, under);
        Assert.IsTrue(both.Width > 60 && both.Height > 60, $"the always-on-top window at {under} is not where the picker is ({face})");
        Assert.AreEqual(run.Shown(), FrameProbe.TopAt(both.X + both.Width / 2, both.Y + both.Height / 2), "the always-on-top window is over the picker\n" + run.Tail());
        Assert.IsTrue((GetLong(top.Hwnd, -20).ToInt64() & 8) != 0, "the other window is not on top any more: the check proves nothing");
    }

    /// SNAP-095, 097: ten times Win+Z: the panel is there whole in its first picture, in its place, with no fade.
    [TestMethod]
    public void Ten_times_the_picker_is_there_whole_at_once_and_in_its_place()
    {
        using var run = new Run("whole", "dark");
        using var motion = new WindowsAnimations(true);
        var a = run.Start("Quarterly plan", 200, 160);
        FrameProbe.MoveTo(4, 420);
        run.Press(a.Hwnd, Chord);
        var w = run.Up("snap.picker", "Win+Z");
        run.HasKeys("Win+Z");
        Rectangle face = Need(w, "snap.picker").BoundingRectangle, inner = Rectangle.Inflate(face, -10, -10);
        IntPtr snap = run.Shown();
        Rectangle place = Host.Uia.FromHandle(snap).BoundingRectangle;
        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        for (int i = 1; i <= 10; i++)
        {
            Thread.Sleep(350);
            var film = new FilmStrip(inner);
            run.Press(a.Hwnd, Chord);
            w = run.Up("snap.picker", "Win+Z, time " + i);
            Rectangle now = Host.Uia.FromHandle(snap).BoundingRectangle;
            film.Done();
            if (i == 1) film.Save("snap-hand-whole");
            byte[] ground = film.Frames[0].Px, whole = film.Frames[^1].Px;
            Assert.IsFalse(Same(ground, whole, 0.6, out double alike), $"time {i}: the first picture is already the picker ({alike:P0} alike): the check proves nothing");
            foreach (var f in film.Frames)
            {
                bool ok = Same(f.Px, ground, 0.97, out double g) | Same(f.Px, whole, 0.97, out double p);
                if (!ok) film.Save("snap-hand-whole-bad");
                Assert.IsTrue(ok, $"time {i}: a picture {f.Ms:0} ms in is neither the ground ({g:P1}) nor the whole picker ({p:P1}); {film.Frames.Count} pictures\n" + run.Tail());
            }
            Assert.AreEqual(place, now, $"time {i}: the picker is in another place");
            Type(VirtualKeyShort.ESCAPE);
            run.Gone("Esc, time " + i);
        }
    }

    /// SNAP-102: while a game runs there is no snap window; when it ends the picker opens again.
    [TestMethod]
    public void A_game_takes_the_open_picker_away_and_after_it_the_picker_opens_again()
    {
        using var run = new Run("rest", "dark");
        var a = run.Start("Quarterly plan", 200, 160);
        run.Press(a.Hwnd, Chord);
        run.Up("snap.picker", "Win+Z");
        IntPtr snap = run.Shown();
        int made = Times(run.Log(), "the snap feature was told");
        Second(run, "--test-rest=on:uitest-game runs");
        Host.LogContains(run.Log, "test-rest on: ok: ", "the rest did not come", 10000);
        run.Gone("the game");
        Assert.IsTrue(Host.Until(() => !Win32.IsWindow(snap), 5000, 50), "the snap window is still there while the game runs\n" + run.Tail());
        Assert.AreEqual(0, Win32.WindowsOf(run.App.Proc.Id, Title, hidden: true).Count, "a snap window while the game runs");
        Second(run, "--test-rest=off:uitest-game exited");
        Host.LogContains(run.Log, "test-rest off: ok: ", "the rest did not end", 10000);
        Assert.IsTrue(Host.Until(() => Times(run.Log(), "the snap feature was told") > made, 10000, 60), "the snap window was not made again\n" + run.Tail());
        Assert.AreEqual("picker", (string?)run.Press(a.Hwnd, Chord)["mode"], "Win+Z after the game\n" + run.Tail());
        run.Up("snap.picker", "Win+Z after the game");
        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        run.Press(a.Hwnd, "Win+Left");
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left after the game");
    }

    /// SNAP-110: Mantle quits with the picker open: its window goes, the test's window stays as it was until the end.
    [TestMethod]
    public void Quitting_with_the_picker_open_takes_the_snap_window_with_it()
    {
        using var other = new Host.Fixture("Team notes", 60, 420, exe: Host.Fixture.NativeB);
        using var run = new Run("quit", "dark", other);
        Rectangle at = Seen(other.Hwnd);
        run.Press(other.Hwnd, Chord);
        run.Up("snap.picker", "Win+Z");
        IntPtr snap = run.Shown();
        Rectangle face = Need(Host.Uia.FromHandle(snap), "snap.picker").BoundingRectangle;
        Second(run, "--quit");
        Assert.IsTrue(Host.Until(() => run.App.Proc.HasExited, 20000, 50), "Mantle did not quit with the picker open\n" + run.Tail());
        Assert.AreEqual(0, run.App.Proc.ExitCode, "Mantle did not quit cleanly\n" + run.Tail());
        Assert.IsFalse(Win32.IsWindow(snap), "the snap window outlived Mantle");
        Assert.AreNotEqual(snap, FrameProbe.TopAt(face.X + face.Width / 2, face.Y + face.Height / 2), "something of the picker still takes the clicks");
        Assert.AreEqual(at, Seen(other.Hwnd), "the quit moved a window");
    }

    // ------------------------------------------------------------ Snap Assist

    /// SNAP-079: with the other half taken already there is nothing to offer.
    [TestMethod]
    public void No_Snap_Assist_opens_when_the_other_half_already_holds_a_window()
    {
        using var run = new Run("filled", "dark");
        var a = run.Start("Quarterly plan", 60, 80);
        var b = run.Start("Team notes", 300, 200, Host.Fixture.NativeB);
        var c = run.Start("Photo library", 120, 300);
        run.Press(b.Hwnd, "Win+Right");
        Fills(run, b, 0.5, 0, 0.5, 1, "Win+Right");
        var w = run.Up("snap.assist", "the left half is empty");
        Assert.AreEqual(2, Tiles(w).Count, "the windows offered for the left half");
        run.HasKeys("Snap Assist");
        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        Assert.IsNull((string?)run.Press(a.Hwnd, "Win+Left")["mode"], "Snap Assist opened for a half that is taken\n" + run.Tail());
        Fills(run, a, 0, 0, 0.5, 1, "Win+Left");
        for (int i = 0; i < 20; i++) { Assert.AreEqual(IntPtr.Zero, run.Shown(), "Snap Assist came up over the half that is taken\n" + run.Tail()); Thread.Sleep(50); }
        Fills(run, b, 0.5, 0, 0.5, 1, "the window on the right");
        Assert.IsFalse(Win32.IsIconic(c.Hwnd), "the third window changed");
    }

    /// So many windows in the bottom-left quarter, one more snapped to the top-left: Assist comes in the bare top-right quarter.
    static (Run Run, List<StandIn> Many, Rectangle Quarter, byte[] Bare) Crowd(string profile, int count)
    {
        var run = new Run(profile, "dark");
        try
        {
            var a = run.Start("Quarterly plan", 40, 90);
            Rectangle work = Work(a.Hwnd);
            var many = new List<StandIn>();
            for (int i = 0; i < count; i++) many.Add(run.Start($"Window {i + 1}", work.Left + 10 + i % 6 * 10, work.Top + work.Height / 2 + 20 + i % 4 * 8, i % 2 == 0 ? Host.Fixture.Native : Host.Fixture.NativeB));
            var q = Rectangle.FromLTRB(work.Left + work.Width / 2 + 24, work.Top + 70, work.Right - 24, work.Top + work.Height / 2 - 24);
            FrameProbe.MoveTo(4, 420);
            Thread.Sleep(300);
            byte[] bare = Win32.Grab(q.X, q.Y, q.Width, q.Height);
            run.Press(a.Hwnd, Chord);
            run.Up("snap.picker", "Win+Z");
            run.HasKeys("Win+Z");
            Type(VirtualKeyShort.KEY_4);
            Type(VirtualKeyShort.RETURN);
            run.Up("snap.assist", "after the first window");
            run.HasKeys("Snap Assist");
            Host.LogContains(run.Log, "live pictures: ", "the pictures were never asked for", 4000);
            Thread.Sleep(600);
            return (run, many, q, bare);
        }
        catch { run.Dispose(); throw; }
    }

    static AutomationElement Panel(Run run) => Host.Uia.FromHandle(run.Shown());

    /// The tiles on view, in order, with where they are.
    static List<(int I, Rectangle At, AutomationElement El)> OnView(Run run)
    {
        var w = Panel(run);
        var list = new List<(int, Rectangle, AutomationElement)>();
        Rectangle face = Need(w, "snap.assist").BoundingRectangle;
        foreach (var e in w.FindAllDescendants())
        {
            string id = e.Properties.AutomationId.ValueOrDefault ?? "";
            if (!id.StartsWith("snap.tile.", StringComparison.Ordinal)) continue;
            Rectangle r = e.BoundingRectangle;
            if (r.Width > 20 && r.Height > 20 && face.Contains(r) && !e.IsOffscreen) list.Add((int.Parse(id[10..], System.Globalization.CultureInfo.InvariantCulture), r, e));
        }
        return list;
    }

    static string? Hint(Run run) => Panel(run).FindAllDescendants().Select(e => e.Properties.Name.ValueOrDefault ?? "").FirstOrDefault(n => n.Contains("more below", StringComparison.Ordinal) || n.Contains("more above", StringComparison.Ordinal));

    /// Each picture on view is in its own tile: light at the four ends of the preview, the panel's own dark between and under them.
    static void PicturesStand(Run run, List<(int I, Rectangle At, AutomationElement El)> tiles, double scale, string what)
    {
        foreach (var (i, at, _) in tiles)
        {
            double pad = 6 * scale, w = at.Width - 2 * pad, h = w * 10 / 16;
            foreach (var (fx, fy) in new[] { (0.12, 0.14), (0.88, 0.14), (0.12, 0.86), (0.88, 0.86) })
            {
                var spot = new Rectangle((int)(at.X + pad + fx * w) - 2, (int)(at.Y + pad + fy * h) - 2, 5, 5);
                double lum = 0;
                Assert.IsTrue(Host.Until(() => (lum = Bright(spot)) > 140, 2500, 60), $"{what}: the picture of tile {i} ({at}) is not at {fx}, {fy} of its place: brightness {lum:0}\n" + run.Tail());
            }
            double foot = Bright(new Rectangle(at.Right - (int)(14 * scale), at.Bottom - (int)(14 * scale), (int)(8 * scale), (int)(6 * scale)));
            Assert.IsTrue(foot < 120, $"{what}: something light is over the end of tile {i}'s title ({foot:0})");
        }
    }

    /// SNAP-083, 084, 087: icons, the "more below" line, the pages, each picture in its tile, and nothing left after Esc.
    /// A quarter of a 1920x1080 display holds 15 tiles (5 by 3) at their smallest size, as Electron's does; the rest are paged.
    [TestMethod]
    public void Snap_Assist_pages_through_many_windows_with_every_picture_in_its_tile_and_leaves_none()
    {
        const int Count = 22, OnPage = 15;
        var (run, many, q, bare) = Crowd("many", Count);
        using var own = run;
        var first = OnView(run);
        Host.Screenshot("snap-hand-page-1");
        Assert.AreEqual(OnPage, first.Count, $"the tiles on view of {Count}");
        Assert.AreEqual(0, first[0].I, "the first page starts with the first window");
        string? hint = Hint(run);
        Assert.AreEqual($"{Count - OnPage} more below", hint, "the line at the bottom right");
        PicturesStand(run, first, 1, "the first page");

        // the picture before each title: an icon or a letter, not bare ground
        foreach (var (i, at, _) in first)
        {
            var px = Win32.Grab(at.X + 8, at.Bottom - 6 - 14 - 8, 16, 16);
            var ground = Win32.Grab(at.Right - 12, at.Bottom - 12, 1, 1);
            int drawn = 0;
            for (int k = 0; k < px.Length; k += 4) if (Math.Abs(px[k] - ground[0]) + Math.Abs(px[k + 1] - ground[1]) + Math.Abs(px[k + 2] - ground[2]) > 40) drawn++;
            Assert.IsTrue(drawn >= 50, $"tile {i} has no icon and no letter before its title ({drawn} of 256 pixels)");
        }

        // down the rows, page by page, to the last window
        int pages = 1, last = first[^1].I;
        for (int k = 0; k < Count && last < Count - 1; k++)
        {
            int asked = Times(run.Log(), "live pictures: ");
            Type(VirtualKeyShort.DOWN);
            Host.Until(() => Times(run.Log(), "live pictures: ") > asked, 600, 30);
            var now = OnView(run);
            Assert.IsTrue(now.Count > 0, "no tile is on view after Down\n" + run.Tail());
            if (now[^1].I == last) continue;
            pages++;
            last = now[^1].I;
            Assert.AreEqual(first[0].At.Y, now[0].At.Y, "a page does not start with a whole row");
            PicturesStand(run, now, 1, "page " + pages);
            string h = Hint(run) ?? "";
            StringAssert.StartsWith(h, "more above", "the line once rows are above");
            Assert.AreEqual(last < Count - 1, h.Contains("more below", StringComparison.Ordinal), $"the line says '{h}' with window {last + 1} of {Count} on view");
        }
        Assert.AreEqual(Count - 1, last, "Down never came to the last window\n" + run.Tail());
        Host.Screenshot("snap-hand-page-last");

        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        double alike = 0;
        bool clean = Host.Until(() => Same(Win32.Grab(q.X, q.Y, q.Width, q.Height), bare, 0.995, out alike), 2000, 60);
        Host.Screenshot("snap-hand-after-esc");
        Assert.IsTrue(clean, $"after Esc the quarter is not the bare desktop it was ({alike:P1} alike)");
        Assert.AreEqual(Count, many.Count(m => Win32.IsWindow(m.Hwnd)), "a window went with the panel");
    }

    /// SNAP-088: a window that ended has no picture, before its page comes or while it is on view: its tile says so without a
    /// key being pressed, and when none on view has a picture the foot does. A tile off the page is not in the tree.
    [TestMethod]
    public void A_picture_that_cannot_be_drawn_says_why_in_its_tile_and_when_all_fail_at_the_foot()
    {
        const int Count = 17, Last = Count - 1, OnView2 = 10;               // the second page shows tiles 5 to 16
        var (run, many, _, _) = Crowd("nopicture", Count);
        using var own = run;
        var w = Panel(run);
        var names = new Dictionary<int, string>();
        void Read() { foreach (var (i, _, el) in OnView(run)) names[i] = el.Name; }
        void End(string title)
        {
            var one = many.First(m => m.Title == title);
            Host.Kill(one.Proc);
            Assert.IsTrue(Host.Until(() => !Win32.IsWindow(one.Hwnd), 5000, 30), title + " did not end");
        }
        string[] Words(int i) => Need(w, "snap.tile." + i).FindAllDescendants().Select(e => e.Properties.Name.ValueOrDefault ?? "").Where(n => n.Length > 3 && n != names[i]).ToArray();

        Read();
        Assert.IsFalse(names.ContainsKey(Last), "the last window is on the first page: there is nothing to page");
        Type(VirtualKeyShort.END);
        WaitChosen(run, w, "snap.tile." + Last, "End");
        Read();
        Assert.AreEqual(Count, names.Count, "the windows offered on the two pages\n" + run.Tail());
        Type(VirtualKeyShort.HOME);
        WaitChosen(run, w, "snap.tile.0", "Home");
        Assert.IsNull(Part(w, "snap.tile." + Last), "the last tile is still on view after Home");

        // off view: said when its page comes
        End(names[Last]);
        Type(VirtualKeyShort.END);
        WaitChosen(run, w, "snap.tile." + Last, "End again");
        Assert.IsTrue(Host.Until(() => Words(Last).Length > 0, 4000, 60), "the tile of a window that ended off view says nothing\n" + run.Tail());
        Host.Screenshot("snap-hand-nopicture-one");
        Assert.IsFalse(Foot(w).Contains("No live pictures", StringComparison.Ordinal), "the foot warns although other pictures are drawn: " + Foot(w));

        // on view: said by itself
        Assert.AreEqual("", string.Join(" | ", Words(OnView2)), "a tile whose window runs already says why it is empty: the check proves nothing");
        End(names[OnView2]);
        Assert.IsTrue(Host.Until(() => Words(OnView2).Length > 0, 2000, 60), "the tile of a window that ended on view says nothing 2 s later\n" + run.Tail());
        Host.Screenshot("snap-hand-nopicture-on-view");
        Assert.AreEqual("", string.Join(" | ", Words(OnView2 - 1)), "the tile beside it, whose window runs, says why it is empty");
        Assert.IsFalse(Foot(w).Contains("No live pictures", StringComparison.Ordinal), "the foot warns although other pictures are drawn: " + Foot(w));

        foreach (var (i, n) in names) if (i is not (Last or OnView2)) End(n);
        Assert.IsTrue(Host.Until(() => Foot(w).StartsWith("No live pictures: ", StringComparison.Ordinal), 4000, 60), $"no picture on view and the foot says '{Foot(w)}'\n" + run.Tail());
        Type(VirtualKeyShort.HOME);
        WaitChosen(run, w, "snap.tile.0", "Home");
        Assert.IsTrue(Host.Until(() => Words(0).Length > 0, 2000, 60), "the first tile says nothing\n" + run.Tail());
        StringAssert.StartsWith(Foot(w), "No live pictures: ", "the foot on the first page");
        Host.Screenshot("snap-hand-nopicture-all");
    }

    /// SNAP-108: at 125 % the picker, the tiles and the pictures in them stand where they do at 100 %.
    [TestMethod]
    public void At_125_percent_the_picker_and_the_pictures_stand_where_they_should()
    {
        Assert.AreEqual(100, FrameProbe.PrimaryScale(), "the display does not start at 100 %");
        using var run = new Run("scale", "dark");
        var a = run.Start("Quarterly plan", 60, 120);
        var b = run.Start("Team notes", 40, 330, Host.Fixture.NativeB);
        // the panel is the window less the room round it for its shadow (SnapSpot.RoomSide, RoomTop, RoomBelow); the face is
        // what is inside the panel's padding. Electron's 400x268 holds 16 px of shadow on each side: a panel of 368x236.
        (Size Panel, int Content) Picker(double scale)
        {
            run.Press(a.Hwnd, Chord);
            var w = run.Up("snap.picker", "Win+Z");
            run.HasKeys("Win+Z");
            Rectangle all = w.BoundingRectangle, face = Need(w, "snap.picker").BoundingRectangle;
            int By(double dip) => (int)Math.Round(dip * scale);
            var panel = Rectangle.FromLTRB(all.Left + By(44), all.Top + By(26), all.Right - By(44), all.Bottom - By(88));
            Assert.IsTrue(Work(a.Hwnd).Contains(panel), $"the picker {panel} is not inside the work area");
            Assert.IsTrue(panel.Contains(face), $"the picker's content {face} is not inside its panel {panel}");
            return (panel.Size, face.Width);
        }
        var (at100, in100) = Picker(1);
        Assert.IsTrue(Math.Abs(at100.Width - 368) <= 2 && Math.Abs(at100.Height - 236) <= 2, $"at 100 % the picker is {at100}, not 368x236");
        Assert.IsTrue(Math.Abs(in100 - 340) <= 2, $"at 100 % the picker's content is {in100} wide, not 340");
        Type(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        string set = FrameProbe.SetScale(125);
        Assert.IsTrue(set.StartsWith("ok", StringComparison.Ordinal), "the display's scale could not be changed: " + set);
        Assert.IsTrue(Host.Until(() => FrameProbe.PrimaryScale() == 125, 8000), "the display is not at 125 %");
        Thread.Sleep(2500);
        var (at125, in125) = Picker(1.25);
        Host.Screenshot("snap-hand-125-picker");
        Assert.IsTrue(Math.Abs(at125.Width - 460) <= 3 && Math.Abs(at125.Height - 295) <= 3, $"at 125 % the picker is {at125}, not 460x295\n" + run.Tail());
        Assert.IsTrue(Math.Abs(in125 - 425) <= 3, $"at 125 % the picker's content is {in125} wide, not 425\n" + run.Tail());
        Type(VirtualKeyShort.KEY_1);
        Type(VirtualKeyShort.RETURN);
        Fills(run, a, 0, 0, 0.5, 1, "the left half at 125 %");
        run.Up("snap.assist", "the right half is empty");
        Host.LogContains(run.Log, "live pictures: 1 of 1", "the picture was never drawn", 4000);
        Thread.Sleep(600);
        Host.Screenshot("snap-hand-125-assist");
        Rectangle face2 = Need(Panel(run), "snap.assist").BoundingRectangle, work = Work(a.Hwnd);
        Assert.IsTrue(face2.Left >= work.Left + work.Width / 2 - 30 && work.Contains(face2), $"Snap Assist {face2} is not in the right half of {work}");
        var tiles = OnView(run);
        Assert.AreEqual(1, tiles.Count, "the one other window is offered");
        PicturesStand(run, tiles, 1.25, "at 125 %");
        Assert.IsTrue(Win32.IsWindow(b.Hwnd), "the other window is gone");
    }
}
