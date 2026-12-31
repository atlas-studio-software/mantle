using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Media;

/// <summary>
/// Spotify's section of the now-playing card, pressed for real. MANTLE_TEST_SPOTIFY makes the whole Spotify up
/// (SpotifyFixture), so the machine's own is never read, started, restarted or quit. Ids: SpotifySection.
/// </summary>
[TestClass]
public partial class SpotifyCardUiTests
{
    const string Playing = "{\"sessions\":[{\"aumid\":\"Spotify.exe\",\"app\":{\"name\":\"Spotify\",\"icon\":null},\"title\":\"Night Drive\",\"artist\":\"The Testers\"," +
        "\"status\":\"playing\",\"playing\":true,\"current\":true,\"can\":{\"play\":true,\"pause\":true,\"toggle\":true,\"next\":true,\"previous\":true}," +
        "\"timeline\":{\"available\":true,\"positionMs\":65000,\"durationMs\":215000}}]}";
    const string Lists = "\"current\":\"Night Drive|The Testers\",\"queued\":[\"One|Ada\",\"Two|Ben\"],\"nextUp\":[\"Three|Cy\"],\"library\":[\"Focus|Dee\"],\"search\":[\"Four|Eve\"]";

    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }
    static void Logged(string dir, string needle, string why, int ms = 4000) => Host.LogContains(() => FrameProbe.Log(dir), needle, why, ms);
    static void ClickEl(AutomationElement e) { var r = e.BoundingRectangle; ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2); Thread.Sleep(350); }

    static AutomationElement? Seek(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));
    static AutomationElement El(AutomationElement w, string id)
    {
        var e = Host.Until(() => Seek(w, id), 4000);
        Assert.IsNotNull(e, $"no {id}");
        return e!;
    }
    /// A repaint swaps elements under a read: such a read counts as "not yet".
    static void Eventually(Func<string> read, string want, string why)
    {
        string got = "";
        bool ok = Host.Until(() => { try { got = read(); } catch (Exception e) when (e is not UnitTestAssertException) { got = e.GetType().Name; } return got == want; }, 5000);
        Assert.IsTrue(ok, $"{why}: \"{got}\" instead of \"{want}\"");
    }
    static void Note(AutomationElement w, string want) => Eventually(() => Seek(w, "media.spot.note")?.Name ?? "", want, "the note");
    static void Is(AutomationElement w, string id, string status) => Eventually(() => Seek(w, id) is { } e ? Status(e) : "absent", status, id);

    static AutomationElement[] Rows(AutomationElement w) => w.FindAllDescendants(cf => cf.ByAutomationId("media.spot.row"));
    /// "Play One · Ada" is One: the rows, in the order drawn.
    static string Songs(AutomationElement w) => string.Join(",", Rows(w).Select(r => r.Name["Play ".Length..].Split(" · ")[0]));
    static void SongsAre(AutomationElement w, string want, string why) => Eventually(() => Songs(w), want, why);
    static AutomationElement Row(AutomationElement w, string song)
    {
        var e = Host.Until(() => Rows(w).FirstOrDefault(r => r.Name.StartsWith("Play " + song, StringComparison.Ordinal)), 4000);
        if (e == null) Assert.Fail("no row for " + song + "; the rows: " + Songs(w));
        return e!;
    }
    /// A row's own tool: it is there only under the pointer, as for a person.
    static void Tool(AutomationElement w, string song, string id, string name)
    {
        var r = Row(w, song).BoundingRectangle;
        FrameProbe.MoveTo(r.Left + 40, r.Top + r.Height / 2);   // real input: a row hears nothing of a SetCursorPos jump
        Thread.Sleep(350);
        var t = Host.Until(() => w.FindAllDescendants(cf => cf.ByAutomationId("media.spot.row." + id)).FirstOrDefault(b => b.Name == name), 3000);
        Assert.IsNotNull(t, "no tool " + name);
        ClickEl(t!);
    }

    /// More scrolls when the card is full: turn the wheel over `at` until the thing is in view.
    static void Reach(AutomationElement w, string id, System.Drawing.Point at, int notch)
    {
        Mouse.Position = at;
        for (int i = 0; i < 12 && El(w, id).IsOffscreen; i++) { FrameProbe.Wheel(notch); Thread.Sleep(200); }
        Assert.IsFalse(El(w, id).IsOffscreen, id + " cannot be scrolled into view");
    }

    static (BarApp App, string Dir) Launch(string profile, string spotify, string media = Playing, string theme = "light", bool keys = false, bool esc = false)
    {
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_MEDIA"] = media, ["MANTLE_TEST_SPOTIFY"] = "{" + spotify + "}" };
        if (keys) env["MANTLE_TEST_SPOT_KEYS"] = "1";
        // the card hears Esc from the pop-up watch (it is not a window with keys of its own), and a test run arms that only when asked
        var app = BarApp.Launch(profile, theme, env: env, extra: esc ? new[] { "--bench-out=" + dir, "--test-popwatch" } : new[] { "--bench-out=" + dir });
        return (app, dir);
    }

    static AutomationElement Card(BarApp app, string dir, string chip = "playing")
    {
        Logged(dir, "a --test run with MANTLE_TEST_SPOTIFY: its Spotify is made up", "the made-up Spotify was not taken", 15000);
        Logged(dir, $"media: the chip shows Spotify ({chip})", "the chip did not paint", 15000);
        // the line is written before the bar has laid the chip out, and the bar's start still moves things: a person clicks what stands still
        var chipEl = app.Find("bar.media.chip");
        var at = System.Drawing.Rectangle.Empty; int still = 0;
        Assert.IsTrue(Host.Until(() => { var b = chipEl.BoundingRectangle; still = b == at && b.Width > 0 ? still + 1 : 0; at = b; return still >= 4; }, 8000), $"the chip never stood still: {at}");
        ClickEl(chipEl);
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Now playing")), 4000), $"the media card did not open; clicked the chip at {at}, it is now at {chipEl.BoundingRectangle}. Log:\n" + Tail(dir));
        var w = Host.Uia.FromHandle(h);
        El(w, "media.spot.head");
        return w;
    }
    static AutomationElement Opened(BarApp app, string dir, string chip = "playing")
    {
        var w = Card(app, dir, chip);
        Is(w, "media.spot.head", "shut");
        ClickEl(El(w, "media.spot.head"));
        Is(w, "media.spot.head", "open");
        return w;
    }

    [TestMethod]
    public void The_queue_is_drawn_and_a_song_is_played_moved_and_removed_from_it()
    {
        var (app, dir) = Launch("spot-queue", Lists);
        using var _ = app;
        var w = Opened(app, dir);
        SongsAre(w, "One,Two,Three", "the queue");
        Assert.AreEqual("Play One · Ada", Row(w, "One").Name);
        Assert.AreEqual("Play Two · Ben now (the song before it are skipped)", Help(Row(w, "Two")));
        Is(w, "media.spot.tab.queue", "on");
        Eventually(() => El(w, "media.spot.head").Name, "Spotify · 2 in queue", "the head's hint");
        Host.Screenshot("spot-queue-light");
        Logged(dir, ", levitated (", "the card is not a levitated panel");

        Tool(w, "Two", "up", "Move up: Two");
        Note(w, "Moved “Two” up");
        SongsAre(w, "Two,One,Three", "the queue after the move");
        Tool(w, "One", "remove", "Remove: One");
        Note(w, "Removed “One” from the queue");
        SongsAre(w, "Two,Three", "the queue after the removal");
        ClickEl(Row(w, "Three"));
        Note(w, "Playing “Three”");
        Logged(dir, "made-up Spotify: play spotify:track:", "the song was not played");
        Eventually(() => El(w, "media.spot.state.head").Name, "Nothing is queued after this song", "the empty queue");
        Assert.AreEqual("Search below and press + to add a song.", El(w, "media.spot.state.line").Name);
    }

    /// A track change with a long queue used to draw every row again and hold the whole shell for half a second.
    [TestMethod]
    public void A_long_queue_moves_on_by_drawing_only_what_is_new()
    {
        static string Song(int i) => "Song " + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        static string Made(int from, int n) => string.Join(",", Enumerable.Range(from, n).Select(i => "\"" + Song(i) + "|Ada\""));
        static string Names(IEnumerable<int> of) => string.Join(",", of.Select(Song));
        const string Draw = "media: the queue: ", Whole = "media: the queue is whole after ";

        var (app, dir) = Launch("spot-long", "\"current\":\"Night Drive|The Testers\",\"queued\":[" + Made(1, 40) + "],\"nextUp\":[" + Made(41, 20) + "]");
        using var _ = app;
        var w = Opened(app, dir);
        SongsAre(w, Names(Enumerable.Range(1, 60)), "the long queue, whole and in order");
        Logged(dir, Whole, "the list never said that it is whole");
        int whole = FrameProbe.Log(dir).IndexOf(Whole, StringComparison.Ordinal), before = FrameProbe.Log(dir).Length;
        int full = Row(w, Song(1)).BoundingRectangle.Height;

        ClickEl(Row(w, Song(1)));
        SongsAre(w, Names(Enumerable.Range(2, 59)), "the queue after its first song was played");
        // every draw since the press, not only the last: a list thrown away in between would be the freeze again
        var draws = FrameProbe.Log(dir)[before..].Split('\n').Where(l => l.Contains(Draw, StringComparison.Ordinal)).ToList();
        Console.WriteLine("draws after the press:\n" + string.Join("\n", draws));
        Assert.AreNotEqual(0, draws.Count, "no draw of the list was logged after the press");
        foreach (var l in draws)
        {
            var built = System.Text.RegularExpressions.Regex.Match(l, @" rows, (\d+) built, ");
            Assert.IsTrue(built.Success && int.Parse(built.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= 3, "more than 3 rows were built for one track change: " + l);
        }

        // a row that was kept stands for itself: its own tool takes that very song out
        var first = Row(w, Song(2)).BoundingRectangle;
        Mouse.Position = new System.Drawing.Point(first.Left + 40, first.Top + first.Height / 2);
        for (int i = 0; i < 12 && (Row(w, Song(6)).IsOffscreen || Row(w, Song(6)).BoundingRectangle.Height < full - 1); i++) { FrameProbe.Wheel(-1); Thread.Sleep(300); }
        Tool(w, Song(6), "remove", "Remove: " + Song(6));
        Note(w, "Removed “" + Song(6) + "” from the queue");
        SongsAre(w, Names(Enumerable.Range(2, 59).Where(i => i != 6)), "the queue after the removal");

        string log = FrameProbe.Log(dir);
        var slow = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(log, "[^\n]*its \"media[^\"]*\" handler held the UI thread (\\d+) ms"))
        {
            Console.WriteLine((m.Index > whole ? "after" : "before") + " the list was whole: " + m.Value.Trim());
            if (m.Index > whole && int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 150) slow.Add(m.Value.Trim());
        }
        Assert.AreEqual(0, slow.Count, "the card held the shell for over 150 ms:\n" + string.Join("\n", slow));
    }

    [TestMethod]
    public void The_heart_shuffle_and_repeat_do_what_they_say_and_show_it()
    {
        var (app, dir) = Launch("spot-player", Lists, theme: "dark");
        using var _ = app;
        var w = Opened(app, dir);
        Is(w, "media.spot.like", "ready");
        Assert.AreEqual("Save to Liked Songs", Help(El(w, "media.spot.like")));
        ClickEl(El(w, "media.spot.like"));
        Is(w, "media.spot.like", "on");
        Note(w, "Saved to Liked Songs");
        ClickEl(El(w, "media.spot.shuffle"));
        Is(w, "media.spot.shuffle", "on");
        Assert.AreEqual("Turn shuffle off", Help(El(w, "media.spot.shuffle")));
        ClickEl(El(w, "media.spot.repeat"));
        Is(w, "media.spot.repeat", "on");
        ClickEl(El(w, "media.spot.repeat"));
        Is(w, "media.spot.repeat", "on; one");
        Assert.AreEqual("Repeat: this song (click: off)", Help(El(w, "media.spot.repeat")));
        Host.Screenshot("spot-player-dark");
        Logged(dir, ", levitated (", "the card is not a levitated panel");
        ClickEl(El(w, "media.spot.like"));
        Note(w, "Removed from Liked Songs");
        Is(w, "media.spot.like", "ready");
    }

    [TestMethod]
    public void The_library_plays_Liked_Songs_and_a_search_result_is_added_to_the_queue()
    {
        var (app, dir) = Launch("spot-library", Lists);
        using var _ = app;
        var w = Opened(app, dir);
        ClickEl(El(w, "media.spot.tab.lib"));
        Is(w, "media.spot.tab.lib", "on");
        SongsAre(w, "Liked Songs,Focus", "the library");
        Host.Screenshot("spot-library-light");
        ClickEl(Row(w, "Liked Songs"));
        Note(w, "Playing “Liked Songs”");
        Logged(dir, "made-up Spotify: playUri spotify:collection:tracks", "Liked Songs was not played");

        // this run may not take the keyboard, and the box says so when it is clicked
        ClickEl(El(w, "media.spot.search"));
        Eventually(() => (Seek(w, "media.spot.typing")?.Name ?? "").StartsWith("Typing may not reach this box: ", StringComparison.Ordinal) ? "said" : "", "said", "the typing line");
        El(w, "media.spot.search").AsTextBox().Text = "four";
        SongsAre(w, "Four", "the results");
        Tool(w, "Four", "add", "Add to queue: Four");
        Note(w, "Added “Four” to the queue");
        ClickEl(El(w, "media.spot.clear"));
        ClickEl(El(w, "media.spot.tab.queue"));
        SongsAre(w, "One,Two,Four,Three", "the queue with the added song");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("four", StringComparison.Ordinal), "the words searched for are in the log");
    }

    [TestMethod]
    public void The_keys_search_walk_the_results_and_add()
    {
        var (app, dir) = Launch("spot-keys", Lists, keys: true);
        using var _ = app;
        var w = Opened(app, dir);
        SongsAre(w, "One,Two,Three", "the queue");
        ClickEl(El(w, "media.spot.search"));
        Keyboard.Type("four");
        SongsAre(w, "Four", "the results of a typed search");
        Assert.IsNull(Seek(w, "media.spot.typing"), "the box says typing may not reach it, but it did");
        Keyboard.Type(VirtualKeyShort.DOWN);
        Thread.Sleep(200);
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.ENTER);
        Note(w, "Added “Four” to the queue");
    }

    /// BAR-979: the list is walked with Down, Up, Home and End; Alt+Up moves the song, Delete removes it, and the focus goes
    /// to the row that took its place. BAR-1002: the Tab order, with the tabs and the list one stop each.
    [TestMethod]
    public void The_list_is_walked_and_changed_with_the_keys_and_Tab_goes_round_in_order()
    {
        var (app, dir) = Launch("spot-listkeys", Lists, keys: true);
        using var _ = app;
        var w = Opened(app, dir);
        SongsAre(w, "One,Two,Three", "the queue");
        string At()
        {
            var e = Host.Uia.FocusedElement();
            if (e == null) return "nothing";
            string id = e.Properties.AutomationId.ValueOrDefault ?? "", name = e.Properties.Name.ValueOrDefault ?? "";
            return id == "media.spot.row" ? name["Play ".Length..].Split(" · ")[0] : id;
        }
        void Key(VirtualKeyShort k, string want, string why)
        {
            Keyboard.Press(k); Keyboard.Release(k); Thread.Sleep(150);
            Eventually(At, want, why);
        }
        ClickEl(El(w, "media.spot.search"));
        Eventually(At, "media.spot.search", "the search box after a click in it");
        Key(VirtualKeyShort.DOWN, "One", "Down from the box");
        Key(VirtualKeyShort.DOWN, "Two", "Down in the list");
        Key(VirtualKeyShort.END, "Three", "End");
        Key(VirtualKeyShort.UP, "Two", "Up in the list");
        Key(VirtualKeyShort.HOME, "One", "Home");
        Key(VirtualKeyShort.DOWN, "Two", "Down after Home");

        // Tab: out of the list to the box and More, and round from the tabs
        Key(VirtualKeyShort.TAB, "media.spot.search", "Tab from the list");
        Key(VirtualKeyShort.TAB, "media.spot.more", "Tab from the box");
        ClickEl(El(w, "media.spot.tab.queue"));
        Eventually(At, "media.spot.tab.queue", "the tab after a click on it");
        Key(VirtualKeyShort.TAB, "media.spot.like", "Tab from the tabs (one stop)");
        Key(VirtualKeyShort.TAB, "media.spot.shuffle", "Tab from the heart");
        Key(VirtualKeyShort.TAB, "media.spot.repeat", "Tab from shuffle");
        Key(VirtualKeyShort.TAB, "Two", "Tab into the list (one stop: the row last walked to)");

        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.UP);
        Note(w, "Moved “Two” up");
        SongsAre(w, "Two,One,Three", "the queue after Alt+Up");
        Eventually(At, "Two", "the focus after the move");
        Keyboard.Press(VirtualKeyShort.DELETE); Keyboard.Release(VirtualKeyShort.DELETE);
        Note(w, "Removed “Two” from the queue");
        SongsAre(w, "One,Three", "the queue after Delete");
        Eventually(At, "One", "the focus after the removal");
    }

    /// BAR-988: one Esc undoes one thing: the search words, then an armed Quit, then More; only then does the card close.
    [TestMethod]
    public void Esc_undoes_one_thing_at_a_time_and_only_then_closes_the_card()
    {
        var (app, dir) = Launch("spot-esc", Lists, keys: true, esc: true);
        using var _ = app;
        var w = Opened(app, dir);
        SongsAre(w, "One,Two,Three", "the queue");
        ClickEl(El(w, "media.spot.more"));
        Is(w, "media.spot.more", "open");
        ClickEl(El(w, "media.spot.search"));
        Keyboard.Type("four");
        SongsAre(w, "Four", "the results of a typed search");

        void Esc() { Keyboard.Press(VirtualKeyShort.ESCAPE); Keyboard.Release(VirtualKeyShort.ESCAPE); Thread.Sleep(500); }
        Esc();
        SongsAre(w, "One,Two,Three", "the first Esc clears the search");
        Is(w, "media.spot.more", "open");

        ClickEl(El(w, "media.spot.more"));   // shut, and open again with the keyboard in it
        Is(w, "media.spot.more", "shut");
        ClickEl(El(w, "media.spot.more"));
        Is(w, "media.spot.more", "open");
        var r = El(w, "media.spot.window").BoundingRectangle;
        Reach(w, "media.spot.quit", new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2), -1);
        ClickEl(El(w, "media.spot.quit"));
        Eventually(() => El(w, "media.spot.quit").Name, "Click again to quit", "the armed quit");
        Esc();
        Eventually(() => El(w, "media.spot.quit").Name, "Quit Spotify", "the quit after Esc");
        Is(w, "media.spot.more", "open");
        Esc();
        Is(w, "media.spot.more", "shut");
        Assert.IsTrue(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Now playing")), "the card closed before the last Esc");
        Esc();
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Now playing")), 4000), "the last Esc did not close the card. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("made-up Spotify: quit", StringComparison.Ordinal), "Esc quit Spotify");
    }

    [TestMethod]
    public void A_Spotify_that_is_not_running_is_started_and_one_opened_outside_is_restarted_after_a_second_click()
    {
        var (app, dir) = Launch("spot-start", Lists + ",\"state\":\"notrunning\"");
        using (app)
        {
            var w = Opened(app, dir);
            Assert.AreEqual("Spotify isn’t running", El(w, "media.spot.state.head").Name);
            Assert.AreEqual("Spotify · Not running", El(w, "media.spot.head").Name);
            Assert.AreEqual("Start Spotify", El(w, "media.spot.state.act").Name);
            Host.Screenshot("spot-notrunning-light");
            ClickEl(El(w, "media.spot.state.act"));
            Note(w, "Spotify started.");
            SongsAre(w, "One,Two,Three", "the queue once it runs");
        }

        var (app2, dir2) = Launch("spot-outside", Lists + ",\"state\":\"noport\"", theme: "dark");
        using (app2)
        {
            var w = Opened(app2, dir2);
            Assert.AreEqual("Spotify was opened outside Mantle", El(w, "media.spot.state.head").Name);
            ClickEl(El(w, "media.spot.state.act"));
            Eventually(() => El(w, "media.spot.state.act").Name, "Click again to restart", "the armed button");
            Assert.IsFalse(FrameProbe.Log(dir2).Contains("made-up Spotify: restart", StringComparison.Ordinal), "one click restarted Spotify");
            Host.Screenshot("spot-outside-dark");
            ClickEl(El(w, "media.spot.state.act"));
            Note(w, "Spotify restarted. Press play to carry on.");
            SongsAre(w, "One,Two,Three", "the queue after the restart");
        }
    }

    [TestMethod]
    public void What_Spotify_refuses_and_a_Spotify_that_cannot_be_reached_say_why()
    {
        var (app, dir) = Launch("spot-refuse", Lists + ",\"refuse\":{\"play\":\"the app said no\",\"library\":\"the list is locked\"}");
        using (app)
        {
            var w = Opened(app, dir);
            ClickEl(Row(w, "One"));
            Note(w, "Didn’t play it: The app said no");
            SongsAre(w, "One,Two,Three", "a refused song left the queue");
            ClickEl(El(w, "media.spot.tab.lib"));
            Eventually(() => El(w, "media.spot.state.head").Name, "Your library didn’t load", "the library's failure");
            Assert.AreEqual("The list is locked", El(w, "media.spot.state.line").Name);
            Assert.AreEqual("Try again", El(w, "media.spot.state.act").Name);
        }

        var (app2, dir2) = Launch("spot-error", "\"state\":\"error\",\"reason\":\"the test broke it\"");
        using (app2)
        {
            var w = Opened(app2, dir2);
            Assert.AreEqual("Mantle can’t reach Spotify", El(w, "media.spot.state.head").Name);
            Assert.AreEqual("The test broke it", El(w, "media.spot.state.line").Name);
        }
    }

    [TestMethod]
    public void More_has_the_window_the_game_switch_and_a_quit_that_asks_twice()
    {
        var (app, dir) = Launch("spot-more", Lists);
        using var _ = app;
        var w = Opened(app, dir);
        SongsAre(w, "One,Two,Three", "the queue");
        ClickEl(El(w, "media.spot.more"));
        Is(w, "media.spot.more", "open");
        El(w, "media.spot.line");
        Host.Screenshot("spot-more-light");
        ClickEl(El(w, "media.spot.window"));
        Note(w, "Spotify’s window is open.");
        ClickEl(El(w, "media.spot.window"));
        Note(w, "Spotify is hidden again.");

        var r = El(w, "media.spot.window").BoundingRectangle;
        var over = new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        foreach (var (id, label) in new[] { ("media.spot.gameback", "Restart Spotify after games") })
        {
            Reach(w, id, over, -1);
            Is(w, id, "on");
            ClickEl(El(w, id));
            Logged(dir, label + ": off (from the card)", id + " was not turned off");
            Is(w, id, "ready");
        }

        Reach(w, "media.spot.quit", over, 1);
        ClickEl(El(w, "media.spot.quit"));
        Eventually(() => El(w, "media.spot.quit").Name, "Click again to quit", "the armed quit");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("made-up Spotify: quit", StringComparison.Ordinal), "one click quit Spotify");
        ClickEl(El(w, "media.spot.quit"));
        Note(w, "Spotify quit.");
        Eventually(() => El(w, "media.spot.state.head").Name, "Spotify isn’t running", "the section after the quit");
    }

    [TestMethod]
    public void A_window_that_would_not_hide_says_so_and_Hide_now_hides_it()
    {
        var (app, dir) = Launch("spot-nothidden", Lists + ",\"window\":{\"state\":\"failed\",\"own\":true,\"reason\":\"the test broke it\",\"watch\":{\"state\":\"unavailable\",\"reason\":\"the list is locked\"}}", theme: "dark");
        using var _ = app;
        var w = Opened(app, dir);
        Eventually(() => El(w, "media.spot.head").Name, "Spotify · Not hidden", "the head's hint");
        Eventually(() => El(w, "media.spot.warn").Name, "The test broke it", "the reason");
        Assert.AreEqual("Hide now", El(w, "media.spot.warn.act").Name);
        StringAssert.Contains(Help(El(w, "media.spot.more")), "(something needs a look)", "More does not point at the trouble inside it");
        ClickEl(El(w, "media.spot.more"));
        Is(w, "media.spot.more", "open");
        Eventually(() => El(w, "media.spot.problem").Name, "The list is locked", "the memory watch's trouble");
        Host.Screenshot("spot-nothidden-dark");
        ClickEl(El(w, "media.spot.warn.act"));
        Note(w, "Spotify is hidden again.");
        Eventually(() => El(w, "media.spot.head").Name, "Spotify · 2 in queue", "the head once it is hidden");
        Assert.IsTrue(Host.Until(() => Seek(w, "media.spot.warn") is not { } e || e.IsOffscreen, 4000), "the warning stayed after the window was hidden");
    }

    [TestMethod]
    public void After_a_game_the_card_says_why_Spotify_is_closed_and_offers_it_at_once()
    {
        var (app, dir) = Launch("spot-game", Lists + ",\"state\":\"notrunning\",\"revive\":{\"state\":\"waiting\",\"text\":\"Spotify closed while Test Game was running: something outside Spotify ended it.\",\"plan\":\"Mantle starts it again, hidden, when Test Game exits. Press play then.\"}");
        using var _ = app;
        var w = Opened(app, dir);
        Assert.AreEqual("Spotify closed while Test Game was running: something outside Spotify ended it.", El(w, "media.spot.state.head").Name);
        Assert.AreEqual("Mantle starts it again, hidden, when Test Game exits. Press play then.", El(w, "media.spot.state.line").Name);
        Assert.AreEqual("Start it now", El(w, "media.spot.state.act").Name);
        Assert.IsFalse(FrameProbe.Log(dir).Contains("made-up Spotify: start", StringComparison.Ordinal), "Spotify was started without a click");
        Host.Screenshot("spot-game-light");
        ClickEl(El(w, "media.spot.state.act"));
        Note(w, "Spotify started.");
        SongsAre(w, "One,Two,Three", "the queue once it runs");
    }

    [TestMethod]
    public void With_nothing_playing_a_ready_Spotify_keeps_a_chip_that_plays_Liked_Songs()
    {
        var (app, dir) = Launch("spot-idle", "\"library\":[\"Focus|Dee\"]", media: "{\"sessions\":[]}");
        using var _ = app;
        var w = Card(app, dir, "idle");
        var chip = app.Find("bar.media.chip");
        Assert.AreEqual("Spotify is ready, nothing is playing", chip.Name);
        Assert.AreEqual("Spotify is ready, nothing is playing\nClick to play something", Help(chip));
        Assert.IsNull(app.TryFind("bar.media.toggle", 500), "a chip with no song has a play button");
        Assert.AreEqual("Nothing is playing", El(w, "media.card.title").Name);
        Host.Screenshot("spot-idle-light");
        ClickEl(El(w, "media.spot.liked"));
        Logged(dir, "made-up Spotify: playUri spotify:collection:tracks", "Liked Songs was not played");
    }
}
