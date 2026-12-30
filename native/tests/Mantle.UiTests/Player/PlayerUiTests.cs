using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Player;

/// <summary>Mantle Player's window (docs/parity/apps.md, PLAY-*): every button does its job, on media the test made. What the player decides is tested in Core.</summary>
[TestClass]
public class PlayerUiTests
{
    const string A = "Zephyr one", B = "Zephyr three", C = "Zephyr two";      // in the order a folder shows them
    static void Songs(PlayerRun r) { foreach (var n in new[] { A, B, C }) r.Song(n + ".m4a"); }
    static void Films(PlayerRun r) { foreach (var n in new[] { A, B, C }) r.Film(n + ".mp4"); }
    static string Song(PlayerRun r, string n) => Path.Combine(r.Music, n + ".m4a");

    [TestMethod]
    public void It_is_made_when_a_file_is_opened_plays_it_and_closing_leaves_nothing_behind()
    {
        using var r = new PlayerRun("open", Songs);
        Assert.AreEqual(0, r.Windows().Count, "a player window stood there before anything was opened");
        r.Open();                                                              // with no file: the library, as nothing was left in the queue
        r.El("player.songs.list");
        r.Click("player.nav.now"); r.Until(() => r.Try("player.nothing") != null, "an empty player says nothing about it");
        Assert.AreEqual("Nothing playing", r.Text("player.now.title"));
        r.Shot("empty");
        r.Close();

        r.Open(Song(r, B));
        r.Plays(B);
        r.Until(() => r.Text("player.position") is "0:01" or "0:02" or "0:03", "the time does not move");
        Assert.AreEqual("0:20", r.Text("player.duration"));
        r.Shot("song");
        r.Send(Song(r, A), Song(r, C));                                        // a second open goes to the same window
        r.Plays(A);
        Assert.AreEqual(1, r.Windows().Count, "two windows");
        r.Close();
        r.Until(() => { try { using var f = File.Open(Song(r, A), FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; } catch (IOException) { return false; } }, "the closed player still holds the file");
        StringAssert.Contains(r.Log(), "closed: ");

        r.Open(); r.Click("player.nav.queue");
        r.Until(() => r.Try("player.queue.item.1") != null && r.Try("player.queue.item.2") == null, "the play queue did not come back");
    }

    [TestMethod]
    public void Switched_off_a_file_opened_with_it_opens_nothing_and_the_tray_says_why_at_once()
    {
        using var r = new PlayerRun("off", Songs, features: "{\"player\":false}");
        var took = System.Diagnostics.Stopwatch.StartNew();
        r.Send(Song(r, A));
        Assert.IsTrue(Host.Until(() => r.Log().Contains("tray: Mantle Player did not open: Mantle Player is switched off (Settings > Mantle)"), 10000), "nobody said why:\n" + r.Tail());
        Assert.IsTrue(took.ElapsedMilliseconds < 15000, $"it waited {took.ElapsedMilliseconds} ms for a player that is switched off");
        Assert.AreEqual(0, r.Windows().Count, "a player window opened although it is switched off");
        Assert.IsFalse(r.Log().Contains("so the ask waits for it"), "it waited although the player had already answered");
        Assert.IsFalse(r.App.Proc.HasExited, "Mantle ended");
    }

    [TestMethod]
    public void A_file_opened_while_Mantle_is_still_starting_waits_for_the_player_and_plays()
    {
        using var r = new PlayerRun("early", Songs, early: true);
        r.Open(Song(r, B));
        r.Plays(B);
        Assert.AreEqual(1, r.Windows().Count, "two windows");
        Assert.IsFalse(r.Log().Contains("did not open"), "it was refused first:\n" + r.Tail());
        if (!r.Log().Contains("so the ask waits for it")) Assert.Inconclusive("it opened and plays, but the start was over before the file came, so the wait itself was not tested");
    }

    [TestMethod]
    public void Every_button_under_the_picture_does_its_job()
    {
        using var r = new PlayerRun("transport", Films);
        r.Open(Path.Combine(r.Videos, A + ".mp4")); r.Plays(A);
        r.Click("player.next"); r.Plays(B, "Next");
        r.Click("player.previous"); r.Plays(A, "Previous");
        r.Click("player.play"); r.Until(() => r.Text("player.play") == "Play", "Pause did not pause");
        string at = r.Text("player.position"); Thread.Sleep(1500); Assert.AreEqual(at, r.Text("player.position"), "a paused film went on");
        r.Click("player.shuffle"); r.Until(() => r.Text("player.shuffle").StartsWith("Shuffle: on"), "Shuffle");
        r.Click("player.shuffle"); r.Until(() => r.Text("player.shuffle").StartsWith("Shuffle: off"), "Shuffle again");
        foreach (var to in new[] { "all", "this one", "off" }) { r.Click("player.repeat"); r.Until(() => r.Text("player.repeat").StartsWith("Repeat: " + to), "Repeat to " + to); }
        r.Click("player.mute"); r.Until(() => r.Text("player.mute").StartsWith("Unmute") && r.Value("player.volume") == 0, "Mute");
        r.Click("player.mute"); r.Until(() => r.Text("player.mute").StartsWith("Mute") && r.Value("player.volume") > 0, "Unmute");

        r.Click("player.volume"); r.Until(() => Math.Abs(r.Value("player.volume") - 50) <= 4, "a click in the middle of the volume");
        r.Key(VirtualKeyShort.LEFT); r.Until(() => r.Value("player.volume") is > 40 and < 50, "Left on the volume");
        r.Click("player.seek"); r.Until(() => r.Text("player.position") is "0:09" or "0:10" or "0:11", "a click in the middle of the film");
        r.Key(VirtualKeyShort.HOME); r.Until(() => r.Text("player.position") == "0:00", "Home on the seek bar");
        StringAssert.Contains(r.Help("player.seek"), " of ");

        r.Click("player.speed"); r.Until(() => r.Try("player.menu") != null, "the speed menu"); r.Shot("menu");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Try("player.menu") == null, "Esc on the menu");
        r.Click("player.speed"); r.Click("player.menu.7"); r.Until(() => r.Try("player.menu") == null, "a menu row");
        r.Key(VirtualKeyShort.KEY_N, VirtualKeyShort.SHIFT); r.Plays(B, "Shift+N");
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Text("player.play") == "Play", "Space after a row picked with the mouse");
        r.Click("player.speed"); r.Until(() => r.Try("player.menu") != null, "the speed menu again");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Try("player.menu") == null, "Esc on the menu again");
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Text("player.play") == "Pause", "Space after a menu opened with the mouse");
        r.Click("player.shuffle"); r.Until(() => r.Text("player.shuffle").StartsWith("Shuffle: on"), "Shuffle before Space");
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Text("player.play") == "Play", "Space after a click on Shuffle");
        Assert.IsTrue(r.Text("player.shuffle").StartsWith("Shuffle: on"), "Space pressed Shuffle too");
        r.Click("player.shuffle"); r.Until(() => r.Text("player.shuffle").StartsWith("Shuffle: off"), "Shuffle off");

        // with the keyboard alone: Tab to a button, and Space and Enter are that button's
        TabTo(r, "player.mute");
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Text("player.mute").StartsWith("Unmute"), "Space on Mute");
        r.Key(VirtualKeyShort.RETURN); r.Until(() => r.Text("player.mute").StartsWith("Mute"), "Enter on Unmute");
        Assert.AreEqual("Play", r.Text("player.play"), "Space on a button played the film too");
        TabTo(r, "player.speed");
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Try("player.menu") != null, "Space on Speed");
        r.Key(VirtualKeyShort.RETURN); r.Until(() => r.Try("player.menu") == null, "Enter on a menu row");
        r.Until(() => HasKeys(r, "player.speed"), "the menu did not give the keyboard back");
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Try("player.menu") != null, "Space on Speed after its menu");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Try("player.menu") == null, "Esc at the end");
    }
    static bool HasKeys(PlayerRun r, string id) => r.Try(id)?.Properties.HasKeyboardFocus.ValueOrDefault == true;
    static void TabTo(PlayerRun r, string id)
    {
        for (int i = 0; i < 40 && !HasKeys(r, id); i++) r.Key(VirtualKeyShort.TAB);
        Assert.IsTrue(HasKeys(r, id), "Tab never reached " + id);
    }

    [TestMethod]
    public void Music_the_search_the_queue_and_a_playlist()
    {
        using var r = new PlayerRun("library", Songs);
        r.Open();
        r.Click("player.nav.songs"); r.Until(() => r.Try("player.song.2") != null, "the songs of the test's Music folder", 15000);
        r.Shot("music");
        int gap = r.El("player.song.0").BoundingRectangle.Top - r.El("player.songs.list").BoundingRectangle.Top;
        Assert.IsTrue(gap is >= 0 and <= 4, $"the first song stands {gap} px below the top of its list");
        r.Click("player.search"); Keyboard.Type("three");
        r.Until(() => r.Try("player.song.0") != null && r.Try("player.song.1") == null, "the search");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => !r.El("player.search").Properties.HasKeyboardFocus.ValueOrDefault, "Esc did not leave the search");
        Assert.AreEqual("three", r.El("player.search").AsTextBox().Text, "Esc took the words too");   // it only leaves the box, as in the Electron player
        r.Click("player.search"); r.Key(VirtualKeyShort.KEY_A, VirtualKeyShort.CONTROL); r.Key(VirtualKeyShort.BACK);
        r.Until(() => r.Try("player.song.2") != null, "an emptied search does not give the songs back");
        r.Click("player.tab.artists"); r.Until(() => r.Try("player.artist.0") != null, "Artists");
        r.Click("player.tab.albums"); r.Until(() => r.Try("player.albums.list") != null, "Albums");
        r.Click("player.tab.songs");
        r.Click("player.songs.playall"); r.Plays(A, "Play all");

        r.Click("player.nav.queue"); r.Until(() => r.Try("player.queue.item.2") != null, "the queue");
        r.Shot("queue");
        r.Click("player.queue.save"); r.El("player.save.name").AsTextBox().Text = "Rainy day"; r.Click("player.save.ok");
        r.Until(() => r.Try("player.save.name") == null, "the name box stayed");
        var over = r.El("player.queue.item.2").GetClickablePoint();
        FrameProbe.MoveTo(over.X, over.Y);   // real input: the row shows its tools to a pointer it hears
        r.Click("player.queue.remove.2"); r.Until(() => r.Try("player.queue.item.2") == null, "Remove");
        r.Click("player.toast.action"); r.Until(() => r.Try("player.queue.item.2") != null, "Undo");
        r.Click("player.queue.clear"); r.Until(() => r.Try("player.queue.none") != null && r.Text("player.now.title") == "Nothing playing", "Clear");

        r.Click("player.nav.playlists"); r.Click("player.playlist.0"); r.Until(() => r.Try("player.playlist.item.2") != null, "the playlist's songs");
        r.Click("player.playlists.play"); r.Plays(A, "Play on the playlist");
        r.Until(() => r.Try("player.playlists.play") == null, "a playlist that plays shows what is playing");   // as in the Electron player
        r.Click("player.nav.playlists"); r.Until(() => r.Try("player.playlist.item.2") != null, "the way back to the open playlist");
        r.Click("player.playlists.delete"); r.Until(() => r.Try("player.playlists.none") != null, "Delete");
        r.Click("player.toast.action"); r.Until(() => r.Try("player.playlist.0") != null, "Undo of the delete");
    }

    [TestMethod]
    public void A_video_full_screen_mini_and_a_narrow_window()
    {
        using var r = new PlayerRun("video", x => x.Film("Zephyr film.mp4"), hover: true);
        r.Open(Path.Combine(r.Videos, "Zephyr film.mp4")); r.Plays("Zephyr film");
        r.Click("player.play"); r.Until(() => r.Try("player.big") != null, "no big Play over a paused picture");
        var s = r.El("player.stage").BoundingRectangle;
        r.Until(() => Blue(new Point(s.X + s.Width / 4, s.Y + s.Height / 2)), "the picture is not on the stage");
        r.Shot("video");
        r.Click("player.big"); r.Until(() => r.Text("player.play") == "Pause", "the big Play");

        var before = r.Box(); var screen = Win32.MonitorRect(r.Hwnd);
        r.Click("player.full"); r.Until(() => r.Box().Width == screen.Right - screen.Left && r.Box().Height == screen.Bottom - screen.Top, "full screen does not fill the screen");
        IntPtr bar = FrameProbe.Find(r.App.Proc.Id, BarApp.WindowTitle);
        Assert.AreNotEqual(IntPtr.Zero, bar, "no bar window, hidden or not");
        int midX = (screen.Left + screen.Right) / 2, midY = (screen.Top + screen.Bottom) / 2;
        FrameProbe.SetCursorPos(midX, midY);
        r.Until(() => !FrameProbe.Showing(bar), "Mantle's bar stands over a full-screen picture");
        r.Shot("full");
        FrameProbe.SetCursorPos(midX, screen.Bottom - 1);
        r.Until(() => FrameProbe.Showing(bar), "the pointer on the bottom edge did not bring the bar up over the picture");
        r.Until(() => { FrameProbe.GetWindowRect(bar, out var b); return Enumerable.Range(1, 40).Any(i => Over(bar, new Point(b.Left + (b.Right - b.Left) * i / 41, (b.Top + b.Bottom) / 2), r.Hwnd)); }, "the bar came up under the picture, not over it");
        FrameProbe.SetCursorPos(midX, midY);
        r.Until(() => !FrameProbe.Showing(bar), "the bar stayed over the picture once the pointer had left it");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Box() == before, "Esc did not give the window its place back");

        r.Click("player.mini"); r.Until(() => r.Box().Width < before.Width / 2, "Mini is not small"); r.Shot("mini");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Box() == before, "Mini did not give the window its place back");
        r.Click("player.maximize"); r.Until(() => r.Box().Width > before.Width, "Maximize");
        r.Click("player.maximize"); r.Until(() => r.Box() == before, "Restore");

        SetWindowPos(r.Hwnd, 0, 40, 40, 560, 520, 0x14);
        r.Until(() => r.Try("player.volume") == null && r.Try("player.play") != null, "narrow keeps the wide window's controls"); r.Shot("narrow");
        r.Click("player.nav.videos"); r.Until(() => r.Try("player.video.0") != null, "Videos", 15000);

        r.Click("player.minimize"); r.Until(() => Win32.IsIconic(r.Hwnd), "Minimize");
        r.Send(); r.Until(() => !Win32.IsIconic(r.Hwnd), "opening it again did not bring it up");
        r.Close(); r.Open();
        r.Until(() => Math.Abs(r.Box().Width - 560) <= 2 && Math.Abs(r.Box().X - 40) <= 2, "it did not come back where it stood");
    }

    [TestMethod]
    public void A_film_with_subtitles_its_picture_and_the_time_under_the_pointer()
    {
        using var r = new PlayerRun("subs", x => { Films(x); File.WriteAllText(Path.Combine(x.Videos, A + ".en.srt"), "1\n00:00:00,000 --> 00:00:30,000\nA made-up line\n"); });
        r.Open(Path.Combine(r.Videos, A + ".mp4")); r.Plays(A);
        r.Until(() => r.Text("player.subtitle") == "A made-up line", "the line is not on the picture"); r.Shot("subtitles");
        r.Click("player.subtitles"); r.Until(() => r.Text("player.menu.0") == "Off" && r.Text("player.menu.1") == "English", "the choices");
        r.Click("player.menu.0"); r.Until(() => r.Try("player.subtitle") == null, "Off did not take the line away");
        r.Click("player.subtitles"); r.Click("player.menu.1"); r.Until(() => r.Text("player.subtitle") == "A made-up line", "English did not bring it back");
        Assert.IsFalse(r.El("player.sound").IsEnabled, "a choice of sound track where there is none to choose");
        Rectangle Of(string id) => r.El(id).BoundingRectangle;
        var win = r.Box();
        foreach (var id in new[] { "player.subtitles", "player.sound", "player.speed", "player.mute", "player.volume", "player.full" })
            Assert.IsTrue(Of(id).Left >= Of("player.duration").Right && Of(id).Right <= win.Right, $"{id} is cut off or under the bar ({Of(id)} in {win})");

        var bar = r.El("player.seek").BoundingRectangle;
        FrameProbe.MoveTo(bar.X + bar.Width / 2, bar.Y + bar.Height / 2);
        r.Until(() => r.Text("player.seek.tip") is "0:09" or "0:10" or "0:11", "no time over the middle of the bar"); r.Shot("seek-tip");
        var s = r.El("player.stage").BoundingRectangle; int y = s.Y + s.Height / 3;
        FrameProbe.MoveTo(s.X + s.Width / 2, y);
        r.Until(() => r.Try("player.seek.tip") == null, "the time stayed when the pointer had left");

        Mouse.Click(new Point(s.X + s.Width / 4, y)); r.Until(() => r.Text("player.play") == "Play", "a click on the picture did not pause");
        Mouse.Click(new Point(s.X + s.Width * 3 / 4, y)); r.Until(() => r.Text("player.play") == "Pause", "a second click did not play");
        var before = r.Box();
        Mouse.DoubleClick(new Point(s.X + s.Width / 2, y)); r.Until(() => r.Box().Width > before.Width && r.Text("player.play") == "Pause", "a double click is not a playing full screen");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Box() == before, "Esc did not give the window its place back");
        r.Click("player.mini"); r.Until(() => r.Box().Width < before.Width / 2 && ZOrder.IsTopmost(r.Hwnd), "Mini does not stay above other windows");
        r.Click("player.back"); r.Until(() => r.Box() == before && !ZOrder.IsTopmost(r.Hwnd), "Back to the full window");
        r.Click("player.maximize"); r.Until(() => r.Text("player.maximize") == "Restore", "a maximized window still offers Maximize");
        r.Click("player.maximize"); r.Until(() => r.Text("player.maximize") == "Maximize" && r.Box() == before, "Restore");

        r.Click("player.next"); r.Plays(B, "Next");
        r.Until(() => !r.El("player.subtitles").IsEnabled && r.Try("player.subtitle") == null, "subtitles offered for a film without any");
        StringAssert.StartsWith(r.Text("player.subtitles"), "No subtitles for this file");
    }

    [TestMethod]
    public void An_album_and_an_artist_play_and_empty_places_say_so()
    {
        using var r = new PlayerRun("cards", Songs);
        r.Open(); r.Click("player.tab.artists"); r.Until(() => r.Text("player.artist.0") == "Unknown artist, 3 songs", "the artist's card", 15000); r.Shot("artists");
        r.Click("player.artist.0"); r.Plays(A, "the artist");
        r.Until(() => r.Text("player.cover.title") == A, "the panel of a song"); r.Shot("song-panel");
        r.Click("player.next"); r.Plays(B, "Next");
        r.Click("player.nav.songs"); r.Click("player.tab.albums"); r.Until(() => r.Text("player.album.0") == "Unknown album, Unknown artist", "the album's card"); r.Shot("albums");
        r.Click("player.album.0"); r.Plays(A, "the album");
        r.Click("player.nav.songs"); r.Click("player.tab.songs");
        r.Click("player.search"); Keyboard.Type("nobody"); r.Until(() => r.Text("player.songs.none").StartsWith("No music matches"), "a search that finds nothing");
        r.Key(VirtualKeyShort.KEY_A, VirtualKeyShort.CONTROL); r.Key(VirtualKeyShort.BACK); r.Until(() => r.Try("player.song.2") != null, "the songs again");
        r.Click("player.nav.videos"); r.Until(() => r.Text("player.videos.none") == "No videos yet", "an empty Videos folder"); r.Shot("no-videos");
        r.Song("Zephyr four.m4a");
        // The pointer rests on Videos longer than a tooltip needs: nothing may come up over the line above and take its click.
        var rest = r.El("player.nav.videos").BoundingRectangle;
        FrameProbe.MoveTo(rest.X + rest.Width / 2, rest.Y + rest.Height / 2); Thread.Sleep(2000);
        r.Click("player.nav.songs"); r.Click("player.songs.rescan"); r.Until(() => r.Try("player.song.3") != null, "Rescan did not find the new song", 15000);
        r.Click("player.nav.queue"); r.Click("player.queue.clear");
        r.Until(() => r.Text("player.queue.none") == "The play queue is empty" && !r.El("player.queue.clear").IsEnabled && !r.El("player.queue.save").IsEnabled, "an empty queue");
    }

    [TestMethod]
    public void A_file_it_cannot_play_says_why_and_the_queue_goes_on()
    {
        using var r = new PlayerRun("cant", x => { File.WriteAllText(Path.Combine(x.Videos, "Zephyr broken.avi"), "RIFF0000AVI LIST"); Songs(x); }, "light");
        r.Open(Path.Combine(r.Videos, "Zephyr broken.avi"), Song(r, A));
        r.Until(() => r.Text("player.cant.reason").Length > 10, "no reason on the card"); r.Shot("cant");
        Assert.IsNotNull(r.Try("player.cant.openwith")); Assert.IsNotNull(r.Try("player.cant.show"));
        r.Click("player.cant.skip"); r.Plays(A, "Skip");
        Assert.IsNull(r.Try("player.cant"), "the card stayed");
        File.Delete(Path.Combine(r.Videos, "Zephyr broken.avi"));
    }

    [TestMethod]
    public void A_song_on_a_pc_without_a_sound_device_runs_silent_and_says_why()
    {
        using var r = new PlayerRun("mute", x => x.Tone("Zephyr tone.wav"));
        r.Open(Path.Combine(r.Music, "Zephyr tone.wav"));
        r.Until(() => r.Text("player.position") is "0:02" or "0:03" or "0:04", "it does not run: " + r.Text("player.cant.reason"), 15000);
        Assert.IsNull(r.Try("player.cant"), "the card is there as well");
        string why = r.Text("player.notice.words"); r.Shot("no-sound");
        if (why.Length == 0) Assert.Inconclusive("this PC has a sound device and plays the song, so the words for a PC without one were not seen");
        StringAssert.StartsWith(why, "There is no sound: no speakers or headphones are connected. ");
        r.Click("player.play"); r.Until(() => r.Text("player.play") == "Play", "it did not pause");
        string at = r.Text("player.position"); System.Threading.Thread.Sleep(1500);
        Assert.AreEqual(at, r.Text("player.position"), "it ran on while paused");
        r.Click("player.play"); r.Until(() => r.Text("player.position") != at, "it did not go on");
        r.Click("player.mini"); r.Until(() => r.Try("player.back") != null && r.Try("player.notice.words") == null, "the notice stands over the mini window");
        r.Click("player.back"); r.Until(() => r.Text("player.notice.words") == why, "the notice did not come back with the full window");
        r.Click("player.notice.dismiss"); r.Until(() => r.Try("player.notice.words") == null, "Dismiss did not take the notice away");
    }

    /// <summary>Where a control stands once it has stopped moving.</summary>
    static Rectangle Still(PlayerRun r, string id)
    {
        var was = Rectangle.Empty;
        r.Until(() => { var b = r.El(id).BoundingRectangle; bool still = b == was && b.Width > 0; was = b; return still; }, id + " does not stand still");
        return was;
    }
    static void Size(PlayerRun r, double w, double h) => SetWindowPos(r.Hwnd, 0, 20, 20, (int)(w * r.Scale), (int)(h * r.Scale), 0x14);

    [TestMethod]
    [DataRow("closed")]
    [DataRow("closed+")]
    [DataRow("blank")]
    [DataRow("blank+")]
    [DataRow("site")]
    [DataRow("site+")]
    [DataRow("siteblank")]
    [DataRow("siteblank+")]
    public void In_full_screen_the_controls_and_the_pointer_go_when_the_mouse_rests_and_stay_while_paused(string way)
    {
        Environment.SetEnvironmentVariable("MANTLE_POINTER_WAY", way);
        using var r = new PlayerRun("hide", x => x.Film("Zephyr film.mp4"), hover: true);
        r.Open(Path.Combine(r.Videos, "Zephyr film.mp4")); r.Plays("Zephyr film");
        var before = r.Box(); var screen = Win32.MonitorRect(r.Hwnd);
        int midX = (screen.Left + screen.Right) / 2, midY = (screen.Top + screen.Bottom) / 2;
        r.Click("player.full"); r.Until(() => r.Box().Width == screen.Right - screen.Left, "full screen does not fill the screen");
        FrameProbe.MoveTo(midX, midY);
        var play = Still(r, "player.play");                                     // read once: what is measured is the screen, not what the app says of itself
        bool Shown() => PlayerRun.Contrast(play) > 60;
        bool Gone() => PlayerRun.Contrast(play) < 25;
        r.Until(Shown, "the controls are not over the film while the mouse moves", 2000);
        bool pointer = FrameProbe.PointerSeen();
        r.Until(Gone, "the controls stayed over the film", 5000);
        Console.WriteLine($"POINTER {way}: there before {pointer}, " + FrameProbe.PointerTell());
        if (pointer) r.Until(() => !FrameProbe.PointerSeen(), "the pointer stayed over the film", 1500);
        r.Shot("full-idle");
        FrameProbe.MoveTo(midX + 60, midY); r.Until(Shown, "moving the mouse did not bring the controls back", 2000);
        if (pointer) Assert.IsTrue(FrameProbe.PointerSeen(), "moving the mouse did not bring the pointer back");
        r.Until(Gone, "the controls did not go a second time", 5000);
        r.Key(VirtualKeyShort.SPACE); r.Until(() => r.Text("player.play") == "Play" && Shown(), "a paused film has no controls");
        FrameProbe.MoveTo(midX, midY);
        Assert.IsFalse(Host.Until(Gone, 3500), "the controls went although the film is paused");
        r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Box() == before, "Esc did not give the window its place back");
        if (pointer) Assert.IsTrue(FrameProbe.PointerSeen(), "the pointer is gone outside full screen");
    }

    [TestMethod]
    [DataRow("closed")]
    [DataRow("closed+")]
    [DataRow("blank")]
    [DataRow("blank+")]
    [DataRow("site")]
    [DataRow("site+")]
    [DataRow("siteblank")]
    [DataRow("siteblank+")]
    public void The_hidden_pointer_is_back_over_another_app_when_the_film_loses_the_front_and_when_it_closes(string way)
    {
        Environment.SetEnvironmentVariable("MANTLE_POINTER_WAY", way);
        using var r = new PlayerRun("point", x => x.Film("Zephyr film.mp4"), hover: true);
        using var fx = new Host.Fixture("Mantle pointer fixture", 40, 40, Host.Fixture.Native);
        using var guard = new ForegroundGuard("player-pointer", r.App.Proc.Id, fx.Proc.Id);
        r.Open(Path.Combine(r.Videos, "Zephyr film.mp4")); r.Plays("Zephyr film");
        var screen = Win32.MonitorRect(r.Hwnd); int midX = (screen.Left + screen.Right) / 2, midY = (screen.Top + screen.Bottom) / 2;
        r.Click("player.full"); r.Until(() => r.Box().Width == screen.Right - screen.Left, "full screen does not fill the screen");
        guard.Front(r.Hwnd, "the film in front");
        FrameProbe.MoveTo(midX, midY); Thread.Sleep(300);
        if (!FrameProbe.PointerSeen()) Assert.Inconclusive("this PC draws no pointer");
        void Rests(string when)
        {
            bool gone = Host.Until(() => !FrameProbe.PointerSeen(), 6000); string a = FrameProbe.PointerTell();
            if (!gone) { mouse_event(1, 0, 0, 0, 0); Thread.Sleep(200); a += "; after a move of nothing " + FrameProbe.PointerTell(); mouse_event(1, 1, 0, 0, 0); Thread.Sleep(200); a += "; after one of 1 px " + FrameProbe.PointerTell(); }
            Console.WriteLine($"POINTER {way} {when}: {a}");
            Assert.IsTrue(gone, "the pointer stayed over the film " + when);
        }
        Rests("at first");

        // Another app's window comes up under the resting mouse and does not take the front.
        SetWindowPos(fx.Hwnd, new IntPtr(-1), midX - 60, midY - 60, 300, 200, 0x10);
        r.Until(() => FrameProbe.PointerSeen(), "the pointer is hidden over another app's window", 2000);
        guard.Require(Win32.GetForegroundWindow() == r.Hwnd, "the film lost the front");
        SetWindowPos(fx.Hwnd, new IntPtr(-1), screen.Left + 40, screen.Top + 40, 300, 200, 0x10);
        FrameProbe.MoveTo(midX + 80, midY); Rests("the second time");

        // The other app takes the front; the mouse still rests on the film.
        guard.Front(fx.Hwnd, "the other app in front");
        r.Until(() => FrameProbe.PointerSeen(), "the pointer stayed hidden over a film that is no longer in front", 2000);

        guard.Front(r.Hwnd, "the film in front again");
        FrameProbe.MoveTo(midX, midY); Rests("the third time");
        Win32.PostMessageW(r.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);           // WM_CLOSE: Alt+F4 would move the controls first
        r.Until(() => FrameProbe.PointerSeen(), "the pointer did not come back when the player closed", 4000);
    }

    [TestMethod]
    public void The_mini_window_keeps_only_what_it_needs_and_moves_by_its_picture()
    {
        using var r = new PlayerRun("mini", x => { x.Film(A + ".mp4"); x.Song(B + ".m4a"); });
        r.Open(Path.Combine(r.Videos, A + ".mp4")); r.Plays(A);
        var away = new[] { "player.nav.songs", "player.title", "player.shuffle", "player.repeat", "player.position", "player.duration", "player.speed", "player.volume", "player.full", "player.mini" };
        foreach (var id in away) Assert.IsNotNull(r.Try(id), id + " is not in the full window either");
        var before = r.Box();
        r.Click("player.mini"); r.Until(() => r.Box().Width < before.Width / 2 && r.Try("player.back") != null, "Mini is not small");
        Still(r, "player.play");
        foreach (var id in away) Assert.IsNull(r.Try(id), id + " is still in the mini window");
        Assert.IsNotNull(r.Try("player.seek"), "the mini window lost its seek bar");
        var box = r.Box(); double s = r.Scale;
        var picture = new Point(box.X + box.Width / 2, box.Y + (int)((44 * s + box.Height - 64 * s) / 2));
        r.Until(() => Blue(picture), "the mini window does not show the film");
        PlayerRun.Drag(picture, -200, -100);
        r.Until(() => Math.Abs(r.Box().X - box.X + 200) <= 12 && Math.Abs(r.Box().Y - box.Y + 100) <= 12, $"dragging the picture did not move the window: {box} to {r.Box()}");
        box = r.Box();
        var seek = Still(r, "player.seek");
        PlayerRun.Drag(new Point(seek.X + seek.Width / 4, seek.Y + seek.Height / 2), seek.Width / 3, 0);
        Assert.AreEqual(box, r.Box(), "dragging along the seek bar moved the window");
        r.Shot("mini-film");
        r.Click("player.back"); r.Until(() => r.Box() == before, "Back to the full window");

        r.Send(Path.Combine(r.Music, B + ".m4a")); r.Plays(B);
        r.Until(() => r.Text("player.cover.title") == B, "the panel of a song");
        r.Click("player.mini"); r.Until(() => Math.Abs(r.Box().Width - 380 * s) <= 2 && Math.Abs(r.Box().Height - 112 * s) <= 2, $"the mini window of a song is {r.Box().Size}");
        r.Until(() => r.Try("player.cover.title") == null, "the cover panel is still in the mini window");
        Assert.AreEqual(B, r.Text("player.now.title"));
        box = r.Box();
        PlayerRun.Drag(new Point(box.X + box.Width / 2, box.Y + (int)(6 * s)), -120, -80);
        r.Until(() => Math.Abs(r.Box().X - box.X + 120) <= 12 && Math.Abs(r.Box().Y - box.Y + 80) <= 12, $"dragging a song's mini window did not move it: {box} to {r.Box()}");
        r.Shot("mini-song");
    }

    // Three rounds of open, change and close: about 20 s, and each round needs the one before it.
    [TestMethod]
    public void It_opens_in_the_middle_and_later_where_its_normal_window_stood()
    {
        using var r = new PlayerRun("place", x => x.Film(A + ".mp4"));
        string film = Path.Combine(r.Videos, A + ".mp4");
        r.Open(film); r.Plays(A);
        double s = r.Scale; var work = FrameProbe.WorkArea(); int ww = work.Right - work.Left, wh = work.Bottom - work.Top;
        var first = r.Box(); int fw = Math.Min((int)Math.Round(980 * s), ww), fh = Math.Min((int)Math.Round(640 * s), wh);
        Assert.IsTrue(Math.Abs(first.Width - fw) <= 2 && Math.Abs(first.Height - fh) <= 2, $"the first window is {first.Size}, not {fw} x {fh}");
        Assert.IsTrue(Math.Abs(first.X - work.Left - (ww - fw) / 2) <= 2 && Math.Abs(first.Y - work.Top - (wh - fh) / 2) <= 2, $"the first window is not in the middle: {first}");

        var home = new Rectangle(60, 60, (int)(700 * s), (int)(500 * s));
        bool Home() { var b = r.Box(); return Math.Abs(b.X - home.X) <= 2 && Math.Abs(b.Y - home.Y) <= 2 && Math.Abs(b.Width - home.Width) <= 2 && Math.Abs(b.Height - home.Height) <= 2; }
        SetWindowPos(r.Hwnd, 0, home.X, home.Y, home.Width, home.Height, 0x14); r.Until(Home, "it did not take its new place");
        Thread.Sleep(1000);                                                     // the place is kept 700 ms after the last move: nothing on screen says when
        foreach (var how in new[] { "player.maximize", "player.full", "player.mini" })
        {
            r.Click(how); r.Until(() => !Home(), how + " did nothing");
            if (how == "player.mini") { Still(r, "player.play"); var b = r.Box(); PlayerRun.Drag(new Point(b.X + b.Width / 2, b.Y + b.Height / 3), -120, -60); r.Until(() => r.Box().X < b.X - 60, "the mini window did not move"); }
            Thread.Sleep(1000);                                                 // past the same 700 ms: a place that is kept by mistake is kept by now
            r.Key(VirtualKeyShort.F4, VirtualKeyShort.ALT); r.Until(() => r.Windows().Count == 0, "Alt+F4 did not close it");
            r.Open(film); r.Plays(A);
            r.Until(Home, $"closed after {how} it came back at {r.Box()}, not at {home}");
        }
        SetWindowPos(r.Hwnd, 0, 60, 60, 100, 50, 0x14);
        r.Until(() => Math.Abs(r.Box().Width - 420 * s) <= 2 && Math.Abs(r.Box().Height - 300 * s) <= 2, $"the smallest window is {r.Box().Size}");
    }

    [TestMethod]
    public void It_follows_light_and_dark_and_the_ground_behind_a_film_stays_near_black()
    {
        using var r = new PlayerRun("theme", x => x.Film(A + ".mp4"));
        r.Open(Path.Combine(r.Videos, A + ".mp4")); r.Plays(A);
        Size(r, 700, 640);                                                      // tall enough for a black band over a 16:9 film
        r.Until(() => r.Try("player.volume") == null, "the narrow window");
        var title = Still(r, "player.title"); var s = Still(r, "player.stage");
        var band = new Point(s.X + s.Width / 2, s.Y + (int)(6 * r.Scale)); var mid = new Point(s.X + s.Width / 4, s.Y + s.Height / 2);
        r.Click("player.play"); r.Until(() => Blue(mid), "the picture is not on the stage");
        bool Black() { var c = PlayerRun.Pixel(band.X, band.Y); return c.R < 30 && c.G < 30 && c.B < 30; }
        r.Until(Black, "the ground behind a film is not near-black in dark");
        double dark = Host.Luminance(title);
        r.Theme("light");
        r.Until(() => Host.Luminance(title) > dark + 50, $"the window's title bar stayed dark ({dark:0}, now {Host.Luminance(title):0})"); r.Shot("light");
        Assert.IsTrue(Black(), "the ground behind a film went light with the theme");
        r.Theme("dark");
        r.Until(() => Math.Abs(Host.Luminance(title) - dark) < 12, "the title bar did not go dark again");
        Assert.IsTrue(Black(), "the ground behind a film");
        Assert.IsFalse(r.Log().Contains("no dark frame: refused"), "Windows refused the frame's colour:\n" + r.Tail());
    }

    [TestMethod]
    public void Behind_another_window_its_ground_turns_plain()
    {
        using var r = new PlayerRun("inactive", Songs);
        r.Open(); r.El("player.songs.list");
        r.Key(VirtualKeyShort.ESCAPE);                                          // and so it is at the front
        var queue = Still(r, "player.nav.queue"); var open = Still(r, "player.open");
        Assert.IsTrue(open.Top - queue.Bottom > 30, "no empty ground in the rail to look at");
        var at = new Point(queue.X + queue.Width / 2, (queue.Bottom + open.Top) / 2);
        var plain = Color.FromArgb(19, 20, 21);                                 // LgGround, dark
        bool Plain() => PlayerRun.Near(PlayerRun.Pixel(at.X, at.Y), plain, 2);
        r.Until(() => !Plain(), "the player at the front already has the plain ground");
        var work = FrameProbe.WorkArea(); int x = work.Right - 440, y = work.Top + 20;
        using (var other = new Host.Fixture("Mantle player fixture", x, y, Host.Fixture.Native))
        {
            Mouse.Click(new Point(x + 90, y + 14));
            r.Until(() => Win32.GetForegroundWindow() == other.Hwnd, "the other window did not come to the front");
            r.Until(Plain, $"behind another window its ground is {PlayerRun.Pixel(at.X, at.Y)}, not plain"); r.Shot("inactive");
            r.Key(VirtualKeyShort.ESCAPE);                                      // a click on the title brings it to the front first
            r.Until(() => !Plain(), "at the front again its ground stayed plain");
        }
    }

    [TestMethod]
    public void The_rail_marks_the_open_view_and_counts_the_queue_and_a_narrow_window_folds_it()
    {
        using var r = new PlayerRun("rail", Songs);
        r.Open(Song(r, A), Song(r, B), Song(r, C)); r.Plays(A);
        r.Until(() => r.Words("player.nav.queue").Contains("3"), "no 3 beside the play queue: " + string.Join("|", r.Words("player.nav.queue")));
        var views = new[] { "songs", "videos", "playlists", "queue", "now" };
        foreach (var v in views)
        {
            r.Click("player.nav." + v);
            r.Until(() => views.All(o => r.On("player.nav." + o) == (o == v)), $"the mark is on {string.Join(", ", views.Where(o => r.On("player.nav." + o)))}, not on {v}");
        }
        r.Shot("rail");

        var wide = r.Box();
        var labels = views.Select(v => "player.nav." + v).Append("player.open").ToDictionary(id => id, r.Words);
        foreach (var (id, w) in labels) Assert.AreNotEqual(0, w.Length, id + " has no words in a wide window");
        var side = new[] { "player.search", "player.volume", "player.speed" }; var names = new[] { "player.now.title", "player.shuffle", "player.repeat" };
        foreach (var id in side.Concat(names)) Assert.IsNotNull(r.Try(id), id + " is missing in a wide window");

        Size(r, 700, 560);
        r.Until(() => side.All(id => r.Try(id) == null), "a narrow window keeps the search, the volume or the speed");
        r.Until(() => labels.Keys.All(id => r.Words(id).Length == 0), "the rail keeps its words: " + string.Join("|", labels.Keys.SelectMany(r.Words)));
        Assert.IsTrue(Still(r, "player.nav.queue").Width <= 64 * r.Scale, $"the folded rail's button is {r.El("player.nav.queue").BoundingRectangle.Width} px wide");
        foreach (var id in names) Assert.IsNotNull(r.Try(id), id + " went too early");
        r.Shot("narrow-760");
        Size(r, 540, 560);
        r.Until(() => names.All(id => r.Try(id) == null) && r.Try("player.play") != null && r.Try("player.next") != null, "under 560 the names, Shuffle and Repeat go and Play stays");
        r.Shot("narrow-560");
        SetWindowPos(r.Hwnd, 0, wide.X, wide.Y, wide.Width, wide.Height, 0x14);
        r.Until(() => side.Concat(names).All(id => r.Try(id) != null) && labels.All(l => r.Words(l.Key).SequenceEqual(l.Value)), "a wide window did not get everything back");
    }

    [TestMethod]
    public void An_album_s_songs_stand_by_their_number_with_year_and_cover()
    {
        var green = Color.FromArgb(40, 160, 90);
        using var r = new PlayerRun("album");
        r.Open(); r.Click("player.nav.songs");
        r.Until(() => r.Text("player.songs.none").Length > 0, "an empty Music folder says nothing", 15000);
        Assert.IsFalse(r.El("player.songs.playall").IsEnabled, "Play all with no songs");
        Assert.IsFalse(r.El("player.songs.shuffle").IsEnabled, "Shuffle with no songs");
        // the names run the other way, so an order by name is seen
        r.Song("Zephyr c.m4a", "Morning tide", "The Made-ups", "Harbour", 2, "1998", green);
        r.Song("Zephyr b.m4a", "Low water", "The Made-ups", "Harbour", 5, "1998", green);
        r.Song("Zephyr a.m4a", "Night ferry", "The Made-ups", "Harbour", 7, "1998", green);
        r.Click("player.songs.rescan"); r.Until(() => r.Try("player.song.2") != null, "Rescan did not find the songs", 15000);
        r.Until(() => r.El("player.songs.playall").IsEnabled && r.El("player.songs.shuffle").IsEnabled, "Play all and Shuffle stay off with songs there");
        var rows = new[] { ("2", "Morning tide"), ("5", "Low water"), ("7", "Night ferry") };
        for (int i = 0; i < rows.Length; i++)
            CollectionAssert.AreEqual(new[] { rows[i].Item1, rows[i].Item2, "The Made-ups", "Harbour", "1998" }, r.Words("player.song." + i), $"row {i}: " + string.Join("|", r.Words("player.song." + i)));
        r.Click("player.song.1"); r.Plays("Low water", "a click on the second song");
        r.Click("player.nav.songs");
        r.Until(() => r.Text("player.song.1") == "Low water, The Made-ups, playing now", "the playing song is not marked: " + r.Text("player.song.1"));
        Assert.AreEqual("Morning tide, The Made-ups", r.Text("player.song.0"), "a song that does not play is marked too");
        r.Shot("album-songs");

        Assert.AreEqual("Low water", r.Text("player.title"), "the title bar");
        StringAssert.Contains(r.Text("player.now.sub"), "The Made-ups"); StringAssert.Contains(r.Text("player.now.sub"), "Harbour");
        var t = Still(r, "player.now.title"); var u = r.El("player.now.sub").BoundingRectangle;
        var art = new Point(t.X - (int)(36 * r.Scale), (t.Top + u.Bottom) / 2);
        r.Until(() => PlayerRun.Near(PlayerRun.Pixel(art.X, art.Y), green, 8), $"no cover beside the song's name: {PlayerRun.Pixel(art.X, art.Y)}");
        r.Click("player.nav.now"); r.Until(() => r.Text("player.cover.title") == "Low water" && r.Text("player.cover.artist") == "The Made-ups", "the panel of a song");
        StringAssert.Contains(r.Text("player.cover.album"), "Harbour"); StringAssert.Contains(r.Text("player.cover.album"), "1998");
        r.Until(() => Cover(r, green) > 100 * 100, "no cover on the panel"); r.Shot("album-panel");
        r.Click("player.nav.queue"); r.Until(() => r.Try("player.queue.item.2") != null, "the click did not queue the whole list");
    }
    /// <summary>How many pixels above the transport have the cover's colour.</summary>
    static int Cover(PlayerRun r, Color c)
    {
        var b = r.Box(); int h = r.El("player.play").BoundingRectangle.Top - (int)(30 * r.Scale) - b.Top, n = 0;
        var px = Win32.Grab(b.X, b.Y, b.Width, h);
        for (int i = 0; i < px.Length; i += 4) if (Math.Abs(px[i] - c.B) <= 8 && Math.Abs(px[i + 1] - c.G) <= 8 && Math.Abs(px[i + 2] - c.R) <= 8) n++;
        return n;
    }

    [TestMethod]
    public void The_videos_stand_newest_first_with_their_picture_and_a_click_queues_them_all()
    {
        using var r = new PlayerRun("videos", x =>
        {
            var day = new DateTime(2026, 5, 4, 12, 0, 0);
            File.SetLastWriteTime(x.Film(A + ".mp4"), day); File.SetLastWriteTime(x.Film(B + ".mp4"), day.AddDays(2)); File.SetLastWriteTime(x.Film(C + ".mp4"), day.AddDays(1));
        });
        r.Open(); r.Click("player.nav.videos"); r.Until(() => r.Try("player.video.2") != null, "the films of the test's Videos folder", 15000);
        var want = new[] { B, C, A };                                           // neither the order of their names nor of their making
        for (int i = 0; i < 3; i++) StringAssert.StartsWith(r.Text("player.video." + i), want[i] + ", ", "card " + i);
        for (int i = 0; i < 3; i++)
        {
            var c = Still(r, "player.video." + i);
            r.Until(() => OfFilm(new Point(c.X + c.Width / 4, c.Y + c.Width * 9 / 64)), $"card {i} has no picture of its film", 15000);
        }
        r.Shot("videos");
        r.Click("player.video.0"); r.Plays(B, "the first card");
        r.Click("player.next"); r.Plays(C, "Next is the next card");
        r.Click("player.nav.queue"); r.Until(() => r.Try("player.queue.item.2") != null, "the click did not queue all the videos");
    }

    static bool Blue(Point p) { var b = Win32.Grab(p.X, p.Y, 1, 1); return b[0] > b[2] + 60; }   // BGRA; the film's first half is Walls.MovieA (70, 110, 160)
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, uint d, nint e);
    /// Either half of the film: which of its frames stands for a film is Windows' choice.
    static bool OfFilm(Point p) { var c = PlayerRun.Pixel(p.X, p.Y); return PlayerRun.Near(c, Wallpapers.Walls.MovieA, 30) || PlayerRun.Near(c, Wallpapers.Walls.MovieB, 30); }
    static bool Over(IntPtr bar, Point p, IntPtr player) { var h = GetAncestor(WindowFromPoint(p), 2); return h == bar && h != player; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
}
