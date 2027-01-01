using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>The wallpaper player on the desktop layer (Features/Wallpapers/WallpaperPlayer.cs): each kind, pause, unload, failure,
/// quick switches and what it costs. When to do what is WallPlayer's, tested in Core (WallPlayerTests).</summary>
[TestClass]
public class WallpaperPlayerTests
{
    static readonly Color Green = Color.FromArgb(40, 150, 80), Purple = Color.FromArgb(120, 50, 160), Red = Color.FromArgb(190, 40, 40), Blue = Color.FromArgb(30, 60, 200);

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Clean()
    {
        if (TestContext.CurrentTestOutcome is not (UnitTestOutcome.Passed or UnitTestOutcome.Inconclusive) && Host.Allowed) Host.Screenshot("walls-failed-" + TestContext.TestName);
        Host.KillAll();
    }

    [TestMethod]
    public void A_picture_is_drawn_under_the_panes_at_the_size_it_is_shown()
    {
        using var w = Walls.Up("picture", ("p1", "picture", "a.png", Walls.Png(Green, 4000, 2250)), ("p2", "picture", "b.png", Walls.Png(Purple)));
        var at = w.Spot();
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        Walls.Sees(at, Green, "the picture is seen between the panes");
        StringAssert.Contains(w.Log, "wallpaper: Mantle's own is on the desktop (p1, picture); the panes lie over it");
        StringAssert.Contains(w.Log, "no still, it lies over the wallpaper", "the panes let their own still go");
        var m = Regex.Match(w.Log, @"wallpaper p1: a picture of 4000x2250, decoded at (\d+)x(\d+) for (\d+)x(\d+)");
        Assert.IsTrue(m.Success, "the size it was decoded at:\n" + w.Tail());
        Assert.IsTrue(int.Parse(m.Groups[1].Value) <= int.Parse(m.Groups[3].Value) && int.Parse(m.Groups[2].Value) <= int.Parse(m.Groups[4].Value), "never larger than the desktop: " + m.Value);

        w.Do("set p2");
        w.Is("picture running p2 loaded 1", "the other one took over and the first was let go");
        Walls.Sees(at, Purple, "the other picture is seen");
        Host.Screenshot("walls-picture");
    }

    [TestMethod]
    public void A_gif_moves_and_stands_still_while_paused()
    {
        using var w = Walls.Up("gif", ("g1", "gif", "a.gif", Walls.Gif(Red, Blue)));
        var at = w.Spot();
        w.Do("set g1");
        w.Is("gif running g1 loaded 1", "the GIF is on the desktop");
        Thread.Sleep(1200);   // the fade is over
        Assert.AreEqual(2, Walls.Colours(at, 3000), "both its pictures pass by");
        w.Do("pause on");
        w.Is("gif paused g1 loaded 1", "it is held");
        Thread.Sleep(600);
        Assert.AreEqual(1, Walls.Colours(at, 2500), "held: it stands still");
        Color held = Walls.At(at);
        Assert.IsTrue(Walls.Near(held, Red, 30) || Walls.Near(held, Blue, 30), $"held: it is still drawn, the screen has {held}");
        w.Do("pause off");
        w.Is("gif running g1 loaded 1", "it goes on");
        Assert.AreEqual(2, Walls.Colours(at, 3000), "it moves again");
    }

    [TestMethod]
    public void A_video_plays_round_pauses_takes_new_settings_without_a_reload_and_shows_its_colours()
    {
        byte[] movie = Walls.Movie();
        using var w = Walls.Up("video", ("v1", "video", "a.mp4", movie));
        var at = w.Spot();
        w.Do("set v1");
        w.Is("video running v1 loaded 1", "the video is on the desktop");
        Thread.Sleep(1200);   // the fade is over
        Assert.AreEqual(2, Walls.Colours(at, 5000), "it plays, over and over: both its halves pass by");
        w.Do("pause on");
        w.Is("video paused v1 loaded 1", "it is held, and stays loaded");
        Thread.Sleep(600);
        Assert.AreEqual(1, Walls.Colours(at, 3500), "held: it stands still");
        w.Do("pause off");
        w.Is("video running v1 loaded 1", "it goes on");
        Assert.AreEqual(2, Walls.Colours(at, 5000), "it plays again");

        w.Do("prop v1 saturation -100");
        w.Do("prop v1 speed 2");
        Assert.IsTrue(Host.Until(() => Walls.At(at) is var c && Math.Abs(c.R - c.G) < 14 && Math.Abs(c.G - c.B) < 14, 6000), $"without saturation it is grey, the screen has {Walls.At(at)}");
        Assert.AreEqual(1, Regex.Matches(w.Log, "wallpaper v1: loading").Count, "new settings never load it again:\n" + w.Tail());
        Assert.IsFalse(w.Log.Contains("wallpaper v1: note"), "the colours were drawn:\n" + w.Tail());

        string still = w.RoadFile(w.Do("still", 30000) + ".jpg");
        using var jpg = new Bitmap(still);
        Color mid = jpg.GetPixel(jpg.Width / 2, jpg.Height / 2);
        Assert.IsTrue(Math.Abs(mid.R - mid.G) < 14 && Math.Abs(mid.G - mid.B) < 14, $"the still has the colours of the screen: {mid}");
    }

    /// Held in the second half of a long movie, so its first colour on the screen would be a jump back to the start.
    [TestMethod]
    public void A_video_that_stands_still_is_let_go_and_comes_back_where_it_was_without_a_flash() => LetGoAndBack("letgo", false);

    /// The same for one with changed colours, which Mantle draws itself: its picture has them too.
    [TestMethod]
    public void A_video_with_changed_colours_is_let_go_and_comes_back_with_them() => LetGoAndBack("letgo-colours", true);

    void LetGoAndBack(string name, bool coloured)
    {
        byte[] movie = Walls.Movie(24000);
        using var w = Walls.Up(name, ("v1", "video", "a.mp4", movie), ("p1", "picture", "b.png", Walls.Png(Green)));
        string file = Path.Combine(w.Library, "v1", "a.mp4");
        var at = w.Spot();
        bool Free() { try { using var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; } catch (IOException) { return false; } }
        int LetGos() => Regex.Matches(w.Log, "wallpaper v1: let go after 60 s standing still").Count;
        int Backs() => Regex.Matches(w.Log, @"wallpaper v1: playing again \d+ ms after it was asked").Count;
        if (coloured) w.Do("prop v1 brightness -40");
        w.Do("set v1");
        w.Is("video running v1 loaded 1", "the video is on the desktop");
        Thread.Sleep(1500);
        Color first = Walls.At(at);
        if (!coloured) Assert.IsTrue(Walls.Near(first, Walls.MovieA), $"its first half first, the screen has {first}");
        Assert.IsTrue(Host.Until(() => !Walls.Near(Walls.At(at), first, 30), 20000, 50), "its second half comes");
        Thread.Sleep(2000);
        w.Do("pause on");
        w.Is("video paused v1 loaded 1", "it is held");
        Thread.Sleep(500);
        Color held = Walls.At(at);

        // every colour the spot has from here on, as fast as it can be read
        var other = new System.Collections.Concurrent.ConcurrentQueue<string>();
        string step = "held"; int reads = 0; bool stop = false;
        var watch = new Thread(() => { while (!Volatile.Read(ref stop)) { Color c = Walls.At(at); reads++; if (!Walls.Near(c, held, 16)) other.Enqueue($"{step}: {c}"); Thread.Sleep(5); } }) { IsBackground = true };
        watch.Start();
        try
        {
            Assert.IsTrue(Host.Until(() => LetGos() == 1, 75000), "it is let go after its minute:\n" + w.Tail());
            step = "let go";
            Assert.IsTrue(Host.Until(Free, 5000), "nothing holds the file any more");
            w.Is("video paused v1 loaded 1", "and it is still the wallpaper");
            using (var jpg = new Bitmap(w.RoadFile(w.Do("still", 30000) + ".jpg")))
                Assert.IsTrue(Walls.Near(jpg.GetPixel(jpg.Width / 2, jpg.Height / 2), held, 20), "a still taken now is of that frame, not of the first one");
            step = "asked to play";
            w.Do("pause off");
            Assert.IsTrue(Host.Until(() => Backs() == 1, 20000), "it plays again:\n" + w.Tail());
            step = "playing again";
            Thread.Sleep(2500);                         // the picture is gone; the second half has some 7 s left
        }
        finally { Volatile.Write(ref stop, true); watch.Join(); }
        TestContext.WriteLine($"{reads} readings of the spot, {other.Count} of another colour than {held}; " + Regex.Match(w.Log, @"wallpaper v1: playing again [^\r\n]*").Value);
        Assert.AreEqual(0, other.Count, $"its colour {held} is there all the time, in {reads} readings:\n" + string.Join('\n', other.Take(20)));
        Assert.IsTrue(Host.Until(() => !Walls.Near(Walls.At(at), held, 30), 20000, 50), "and it moves: its first half comes round");
        Assert.AreEqual(1, Regex.Matches(w.Log, "wallpaper v1: loading").Count, "it was never loaded from the start:\n" + w.Tail());

        // let go once more, and another one picked while it is
        w.Do("pause on");
        Assert.IsTrue(Host.Until(() => LetGos() == 2, 80000), "it is let go again:\n" + w.Tail());
        w.Do("prop v1 fit contain");
        Assert.IsTrue(Host.Until(() => w.Log.Contains("wallpaper v1: there again, standing still,"), 20000), "another fit is shown by the video itself:\n" + w.Tail());
        w.Do("set p1");
        w.Is("picture paused p1 loaded 1", "another wallpaper takes its place");
        Walls.Sees(at, Green, "and is seen");
        Assert.IsFalse(Regex.IsMatch(w.Log, @"wallpaper \w+: (error|note)"), "nothing broke:\n" + w.Tail());
    }

    [TestMethod]
    public void In_a_rest_the_file_is_let_go_and_it_comes_back_after()
    {
        byte[] movie = Walls.Movie();
        using var w = Walls.Up("rest", ("v1", "video", "a.mp4", movie));
        string file = Path.Combine(w.Library, "v1", "a.mp4");
        w.Do("set v1");
        w.Is("video running v1 loaded 1", "the video is on the desktop");
        w.Second("--test-rest=on:uitest-game runs");
        w.Is("none loaded 0", "a rest takes it off");
        Host.LogContains(() => w.Log, "wallpaper: Windows' own is on the desktop", "the panes are told", 5000);
        Assert.IsTrue(Host.Until(() => { try { using var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; } catch (IOException) { return false; } }, 5000), "nothing holds the file any more");
        w.Second("--test-rest=off:uitest-game exited");
        w.Is("video running v1 loaded 1", "it is back after the rest");
    }

    [TestMethod]
    public void What_cannot_be_shown_is_taken_off_with_the_reason_and_never_a_black_desktop()
    {
        byte[] junk = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("this is not a picture. ", 200)));
        using var w = Walls.Up("broken", ("p1", "picture", "a.png", Walls.Png(Green)), ("bad", "picture", "b.png", junk), ("worse", "video", "c.mp4", junk));
        var at = w.Spot();
        Color before = Walls.At(at);
        foreach (string id in new[] { "bad", "worse" }) {
            w.Do("set p1");
            w.Is("picture running p1 loaded 1", "one that works first");
            w.Do("set " + id);
            w.Is("none loaded 0", $"{id} is taken off, and the one before it does not stay in its place");
            string? why = Host.Until(() => Regex.Match(w.Log, $@"wallpaper {id}: error: ([^\r\n]+)") is { Success: true } m ? m.Groups[1].Value : null, 5000);
            Assert.IsNotNull(why, "the reason is said:\n" + w.Tail());
            StringAssert.DoesNotMatch(why, new Regex(@"0x|codec|HRESULT|Exception|MF_|[A-Za-z]:\\", RegexOptions.IgnoreCase), "in plain words, without a path");
            Walls.Sees(at, before, "what was there without a wallpaper is seen again");
        }
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "a good one still works after them");
    }

    [TestMethod]
    public void After_a_graphics_reset_it_comes_back_once_by_itself()
    {
        using var w = Walls.Up("reset", ("p1", "picture", "a.png", Walls.Png(Green)));
        var at = w.Spot();
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        w.Do("lost");
        Assert.IsTrue(Host.Until(() => Regex.Matches(w.Log, "wallpaper p1: a picture of").Count == 2, 8000), "it is loaded again:\n" + w.Tail());
        w.Is("picture running p1 loaded 1", "it is back");
        Walls.Sees(at, Green, "it is seen again");
        w.Do("lost");
        Host.LogContains(() => w.Log, "wallpaper p1: error: the graphics card was reset twice in a minute", "the second time the reason is said", 8000);
        w.Is("none loaded 0", "and Windows' own wallpaper is what is left");
    }

    [TestMethod]
    public void Fifty_quick_switches_leave_one_loaded_and_nothing_behind()
    {
        byte[] movie = Walls.Movie();
        using var w = Walls.Up("switches", ("p1", "picture", "a.png", Walls.Png(Green, 1920, 1080)), ("p2", "picture", "b.png", Walls.Png(Purple, 1920, 1080)), ("v1", "video", "c.mp4", movie));
        w.Do("flips 50 120 p1 p2 v1 p1 p2", 90000);   // the first round fills caches and starts Windows' player
        w.Is("picture running p2 loaded 1", "the last one asked for is on the desktop");
        var (mb0, h0) = w.Weight();
        w.Do("flips 50 120 p1 p2 v1 p1 p2", 90000);
        w.Is("picture running p2 loaded 1", "one is loaded, not a pile");
        var (mb1, h1) = w.Weight();
        TestContext.WriteLine($"50 switches: {mb0:0.0} -> {mb1:0.0} MB private, {h0} -> {h1} handles");
        Assert.IsTrue(mb1 - mb0 < 25, $"memory grew from {mb0:0.0} to {mb1:0.0} MB over 50 switches");
        Assert.IsTrue(h1 - h0 < 60, $"handles grew from {h0} to {h1} over 50 switches");
        Assert.IsFalse(Regex.IsMatch(w.Log, @"wallpaper \w+: error:"), "no switch broke:\n" + w.Tail());
    }

    [TestMethod]
    public void A_picture_at_rest_and_a_paused_video_cost_nothing()
    {
        byte[] movie = Walls.Movie();
        using var w = Walls.Up("rest-cpu", ("p1", "picture", "a.png", Walls.Png(Green, 1920, 1080)), ("v1", "video", "a.mp4", movie));
        Thread.Sleep(8000);   // the start is over
        double none = w.Cpu(10000);
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        Thread.Sleep(2000);
        double picture = w.Cpu(10000);
        w.Do("set v1");
        w.Is("video running v1 loaded 1", "the video is on the desktop");
        w.Do("pause on");
        w.Is("video paused v1 loaded 1", "the video is held");
        Thread.Sleep(3000);
        double paused = w.Cpu(10000);
        string said = $"CPU, % of one core: no wallpaper {none:0.00}, a picture {picture:0.00}, a paused video {paused:0.00}";
        TestContext.WriteLine(said);
        Assert.IsTrue(picture <= none + 0.6, said);
        Assert.IsTrue(paused <= none + 0.6, said);
    }

    [TestMethod]
    public void A_1080p_video_stays_under_three_percent_of_the_pc()
    {
        byte[] movie = Walls.Movie(6000, 1920, 1080);
        using var w = Walls.Up("video-cpu", ("v1", "video", "a.mp4", movie));
        w.Do("set v1");
        w.Is("video running v1 loaded 1", "the video is on the desktop");
        Thread.Sleep(5000);
        double pc = w.Cpu(15000) / Environment.ProcessorCount;
        string said = $"a 1080p video: {pc:0.00} % of this PC's CPU ({Environment.ProcessorCount} threads)";
        TestContext.WriteLine(said);
        if (Walls.NoCard() is { Length: > 0 } why) Assert.Inconclusive($"{why}, so the processor did the graphics card's work and the budget was not measured. {said}");
        Assert.IsTrue(pc < 3, said);
    }
}
