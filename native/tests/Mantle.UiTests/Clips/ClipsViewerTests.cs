using System.Drawing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clips;

/// <summary>One clip open in the gallery: play, seek, trim, copy, share, delete and undo, each pressed on the real control and checked in
/// the files. The Recycle Bin is a folder of the test's own; the clipboard, the share sheet and Explorer are never reached.</summary>
[TestClass]
public class ClipsViewerTests : ClipsKit
{
    static string G(BarApp app, string id) => Name(app, GalleryTitle, "clips.gal." + id);
    static string S(BarApp app, string id) => Status(app, GalleryTitle, "clips.gal." + id);
    static bool Shown(BarApp app, string id) => El(app, GalleryTitle, "clips.gal." + id) != null;
    static void Set(BarApp app, string id, double ms) => Need(app, GalleryTitle, "clips.gal." + id).Patterns.RangeValue.Pattern.SetValue(ms);
    static void StatusIs(BarApp app, string id, string want)
    {
        string last = "";
        Assert.IsTrue(Host.Until(() => (last = S(app, id)) == want, 5000), $"{id} should stand at {want}; it stands at {last}\n{Tail(app)}");
    }
    static void Key(VirtualKeyShort k) => Keyboard.Type(k);

    BarApp Open(string profile, string title, string theme = "dark", bool usual = true)
    {
        if (usual) AddUsual();
        BarApp app = Launch(profile, theme);
        try { OpenGallery(app); OpenClip(app, title); return app; }
        catch { app.Dispose(); throw; }
    }

    void Look(string theme)
    {
        using BarApp app = Open("clips-view-" + theme, "Harbor", theme);
        Plays(app);
        StringAssert.StartsWith(G(app, "meta"), DateTime.Now.ToString("MMM d", System.Globalization.CultureInfo.GetCultureInfo("en-US")) + ", ");
        StringAssert.Matches(G(app, "meta"), new System.Text.RegularExpressions.Regex(@"^[A-Z][a-z]{2} \d{1,2}, \d{1,2}:\d{2} [AP]M · 0:03 · 640×360 · \d+(\.\d+)? (B|KB|MB)$"));
        Assert.IsTrue(Shown(app, "bigplay"), "no big play button on a clip at rest");
        Set(app, "trimstart", 1000);
        Host.Screenshot("clips-viewer-" + theme);
    }

    [TestMethod] public void The_dark_viewer_shows_the_clip_ready_to_play() => Look("dark");
    [TestMethod] public void The_light_viewer_shows_the_clip_ready_to_play() => Look("light");

    [TestMethod]
    public void Play_runs_the_clip_to_its_end_and_Pause_holds_it()
    {
        using BarApp app = Open("clips-play", "Harbor");
        Plays(app);
        Assert.AreEqual("Play", G(app, "play"));
        Press(app, GalleryTitle, "clips.gal.play");
        NameIs(app, GalleryTitle, "clips.gal.play", s => s == "Pause", "\"Pause\"");
        Assert.IsTrue(Host.Until(() => Value(app, GalleryTitle, "clips.gal.seek") > 300, 6000), "the clip does not move\n" + Tail(app));
        Press(app, GalleryTitle, "clips.gal.play");
        NameIs(app, GalleryTitle, "clips.gal.play", s => s == "Play", "\"Play\"");
        Thread.Sleep(300);
        double held = Value(app, GalleryTitle, "clips.gal.seek");
        Thread.Sleep(600);
        Assert.AreEqual(held, Value(app, GalleryTitle, "clips.gal.seek"), 1, "the paused clip still moves");
        Key(VirtualKeyShort.SPACE);
        NameIs(app, GalleryTitle, "clips.gal.play", s => s == "Pause", "\"Pause\" after Space");
        NameIs(app, GalleryTitle, "clips.gal.play", s => s == "Play", "\"Play\" at the end of the clip", 10000);
        Assert.AreEqual("0:03 / 0:03", G(app, "time"));
    }

    [TestMethod]
    public void The_line_seeks_by_mouse_and_by_key()
    {
        using BarApp app = Open("clips-seek", "Harbor");
        Plays(app);
        Rectangle line = At(app, GalleryTitle, "clips.gal.seek");
        Mouse.Click(new Point(line.X + line.Width / 2, line.Y + line.Height / 2));
        Assert.IsTrue(Host.Until(() => Math.Abs(Value(app, GalleryTitle, "clips.gal.seek") - 1500) < 60, 4000), $"a click on the middle went to {S(app, "seek")}");
        Key(VirtualKeyShort.LEFT); StatusIs(app, "seek", "0:00.0");
        Key(VirtualKeyShort.OEM_PERIOD); StatusIs(app, "seek", "0:00.0");
        Assert.AreEqual(33, Value(app, GalleryTitle, "clips.gal.seek"), 2, "one frame on");
        Key(VirtualKeyShort.OEM_COMMA);
        Assert.IsTrue(Host.Until(() => Value(app, GalleryTitle, "clips.gal.seek") < 1, 3000), "one frame back");
        Key(VirtualKeyShort.RIGHT); StatusIs(app, "seek", "0:03.0");      // five seconds on, held at the end
    }

    [TestMethod]
    public void The_trim_handles_move_by_mouse_and_key_and_Reset_puts_them_back()
    {
        using BarApp app = Open("clips-trim", "Harbor");
        Plays(app);
        Assert.IsFalse(Enabled(app, GalleryTitle, "clips.gal.save"), "Save is on with nothing trimmed");
        Assert.IsFalse(Shown(app, "reset"), "Reset is offered with nothing trimmed");
        Rectangle line = At(app, GalleryTitle, "clips.gal.seek"), a = At(app, GalleryTitle, "clips.gal.trimstart");
        var from = new Point(a.X + a.Width / 2, a.Y + a.Height / 2);
        Mouse.MoveTo(from);
        Mouse.Down(MouseButton.Left);
        for (int i = 1; i <= 4; i++) { Mouse.MoveTo(new Point(from.X + line.Width * i / 12, from.Y)); Thread.Sleep(40); }
        Mouse.Up(MouseButton.Left);
        Assert.IsTrue(Host.Until(() => Math.Abs(Value(app, GalleryTitle, "clips.gal.trimstart") - 1000) < 120, 4000), $"the dragged start stands at {S(app, "trimstart")}\n{Tail(app)}");
        Assert.IsTrue(Enabled(app, GalleryTitle, "clips.gal.save"), "Save is off with a trim made");
        double was = Value(app, GalleryTitle, "clips.gal.trimstart");
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.RIGHT);       // the handle has the keys: a tenth
        Assert.IsTrue(Host.Until(() => Math.Abs(Value(app, GalleryTitle, "clips.gal.trimstart") - was - 100) < 2, 3000), $"Shift+Right moved it from {was} to {Value(app, GalleryTitle, "clips.gal.trimstart")}");
        Press(app, GalleryTitle, "clips.gal.reset");
        StatusIs(app, "trimstart", "0:00.0"); StatusIs(app, "trimend", "0:03.0");
        Assert.IsTrue(Host.Until(() => !Shown(app, "reset") && !Enabled(app, GalleryTitle, "clips.gal.save"), 3000), "Reset left something to save");

        // I and O: the play head's place
        Set(app, "seek", 500); Key(VirtualKeyShort.KEY_I); StatusIs(app, "trimstart", "0:00.5");
        Set(app, "seek", 2500); Key(VirtualKeyShort.KEY_O); StatusIs(app, "trimend", "0:02.5");
        Assert.AreEqual("0:00.5 – 0:02.5 (0:02.0)", G(app, "triminfo"));
        // the handles never cross: at least half a second stays
        Set(app, "trimstart", 3000); StatusIs(app, "trimstart", "0:02.0");
        // playing plays the part between them, and stops at its end
        Press(app, GalleryTitle, "clips.gal.play");
        NameIs(app, GalleryTitle, "clips.gal.play", s => s == "Pause", "\"Pause\"");
        NameIs(app, GalleryTitle, "clips.gal.play", s => s == "Play", "\"Play\" at the end of the part");
        StatusIs(app, "seek", "0:02.5");
    }

    [TestMethod]
    public void Save_makes_a_new_clip_of_the_part_and_keeps_the_original()
    {
        using BarApp app = Open("clips-save", "Harbor");
        Plays(app);
        string original = Directory.GetFiles(Folder, "Harbor*.mp4").Single();
        byte[] before = File.ReadAllBytes(original);
        Set(app, "trimstart", 1000);
        Press(app, GalleryTitle, "clips.gal.save");
        ToastSays(app, "Saved “", 60000);
        StringAssert.Contains(G(app, "toast"), "The original is kept.");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(original), "the original changed");
        string made = Directory.GetFiles(Folder, "Harbor*.mp4").Single(f => f != original);
        StringAssert.EndsWith(made, " (0m01s-0m03s).mp4");
        // the copy is a real movie: the viewer went to it and reads its length (a lossless cut may start at an earlier key frame)
        Assert.IsTrue(Host.Until(() => G(app, "time").StartsWith("0:00 / 0:0", StringComparison.Ordinal) && Enabled(app, GalleryTitle, "clips.gal.play") && !Enabled(app, GalleryTitle, "clips.gal.save"), 15000),
            $"the saved copy is not open and ready: {G(app, "time")}, \"{G(app, "bad")}\"\n{Tail(app)}");
        Assert.AreEqual("", G(app, "bad"));
        Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => Cards(app).Count == 5, 8000), "the copy is not in the list: " + Titles(app));
    }

    [TestMethod]
    public void Newer_and_Older_step_through_the_clips()
    {
        using BarApp app = Open("clips-step", "Harbor");
        Assert.IsFalse(Enabled(app, GalleryTitle, "clips.gal.prev"), "Newer is on at the newest clip");
        void At(string t) => NameIs(app, GalleryTitle, "clips.gal.title", s => s == t, $"\"{t}\"");
        Press(app, GalleryTitle, "clips.gal.next"); At("Lagoon");
        Key(VirtualKeyShort.NEXT); At("Meadow");
        Key(VirtualKeyShort.NEXT); At("Canyon");
        Assert.IsTrue(Host.Until(() => !Enabled(app, GalleryTitle, "clips.gal.next"), 3000), "Older is on at the oldest clip");
        Key(VirtualKeyShort.PRIOR); At("Meadow");
        Press(app, GalleryTitle, "clips.gal.prev"); At("Lagoon");
        Press(app, GalleryTitle, "clips.gal.back");
        Assert.IsTrue(Host.Until(() => !Shown(app, "back"), 5000), "Back did not close the clip");
    }

    /// The keys and clicks a person uses without looking for a button; after a click on a button, Space still plays the clip.
    [TestMethod]
    public void Keys_and_clicks_play_the_open_clip_and_Delete_goes_on_to_the_next()
    {
        using BarApp app = Open("clips-keys", "Harbor");
        void Playing(bool on, string by) => NameIs(app, GalleryTitle, "clips.gal.play", s => s == (on ? "Pause" : "Play"), (on ? "playing" : "paused") + " after " + by);
        void At(string t) => NameIs(app, GalleryTitle, "clips.gal.title", s => s == t, $"\"{t}\"");
        Plays(app);
        Key(VirtualKeyShort.KEY_K); Playing(true, "K");
        Key(VirtualKeyShort.OEM_PERIOD); Playing(false, "the . key");
        Set(app, "trimstart", 1500);
        Set(app, "seek", 200);
        Key(VirtualKeyShort.KEY_K); Playing(true, "K before the trim");
        Assert.IsTrue(Value(app, GalleryTitle, "clips.gal.seek") >= 1490, $"it plays from {S(app, "seek")}, before the trim's start");
        Key(VirtualKeyShort.KEY_K); Playing(false, "K");
        Rectangle line = At2(app, "seek");
        var picture = new Point(line.X + line.Width / 4, line.Y - 120);       // on the video, clear of the big play button
        Mouse.Click(picture); Playing(true, "a click on the video");
        Mouse.Click(picture); Playing(false, "a second click on the video");

        Press(app, GalleryTitle, "clips.gal.copy"); ToastSays(app, "Not copied: ");
        Key(VirtualKeyShort.SPACE); Playing(true, "a click on Copy, then Space");
        Key(VirtualKeyShort.SPACE); Playing(false, "Space");
        Press(app, GalleryTitle, "clips.gal.next"); At("Lagoon");
        Press(app, GalleryTitle, "clips.gal.next"); At("Meadow");
        Plays(app);
        Key(VirtualKeyShort.SPACE); Playing(true, "a click on Older, then Space"); At("Meadow");

        Key(VirtualKeyShort.DELETE);                                            // while it plays: the player lets go of the file
        ToastSays(app, "Moved “Meadow” to the Recycle Bin."); At("Canyon");
        using (Keyboard.Pressing(VirtualKeyShort.CONTROL)) Key(VirtualKeyShort.KEY_3);
        Assert.IsTrue(Host.Until(() => !Shown(app, "back"), 5000), "Ctrl+3 left the clip open");
        TitlesAre(app, "Lagoon");
    }
    static Rectangle At2(BarApp app, string id) => At(app, GalleryTitle, "clips.gal." + id);

    [TestMethod]
    public void A_screenshot_shows_its_picture_with_nothing_to_play_or_trim()
    {
        using BarApp app = Open("clips-shot", "Lagoon");
        StatusIs(app, "title", "picture");
        foreach (string id in new[] { "play", "bigplay", "seek", "time", "save", "trimstart", "trimend", "reset" }) Assert.IsFalse(Shown(app, id), id + " is offered on a screenshot");
        StringAssert.Contains(G(app, "meta"), "640×360");
        Assert.AreEqual("", G(app, "bad"));
        Host.Screenshot("clips-viewer-screenshot-dark");
    }

    [TestMethod]
    public void Copy_and_Share_say_why_when_Windows_refuses_and_Show_in_folder_asks_for_the_folder()
    {
        using BarApp app = Open("clips-acts", "Lagoon");
        Press(app, GalleryTitle, "clips.gal.copy"); ToastSays(app, "Not copied: ");
        Press(app, GalleryTitle, "clips.gal.share"); ToastSays(app, "The share sheet did not open: ");
        Press(app, GalleryTitle, "clips.gal.show");
        Host.LogContains(() => AppLog.Of(app), "clips: would open the Captures folder (test: not opened)", "Show in folder did nothing", 5000);
    }

    [TestMethod]
    public void Delete_moves_the_clip_to_the_bin_and_Undo_brings_the_same_file_back()
    {
        using BarApp app = Open("clips-del", "Lagoon");
        string file = Directory.GetFiles(Folder, "Lagoon*").Single();
        byte[] bytes = File.ReadAllBytes(file);
        Press(app, GalleryTitle, "clips.gal.delete");
        ToastSays(app, "Moved “Lagoon” to the Recycle Bin.");
        Assert.IsFalse(File.Exists(file), "the file is still in the folder");
        Assert.AreEqual(1, Directory.GetFiles(Bin).Length, "the file is not in the bin");
        Host.Screenshot("clips-viewer-deleted-dark");
        Press(app, GalleryTitle, "clips.gal.undo");
        Assert.IsTrue(Host.Until(() => File.Exists(file), 5000), "Undo did not bring the file back\n" + Tail(app));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file));
        if (Shown(app, "back")) Key(VirtualKeyShort.ESCAPE);
        TitlesAre(app, "Harbor,Lagoon,Meadow,Canyon");
    }

    [TestMethod]
    public void A_file_that_is_not_a_movie_says_it_cannot_be_played()
    {
        File.WriteAllText(Path.Combine(Folder, VideoName("Quarry", DateTime.Now.AddMinutes(-5))), "not a movie");
        using BarApp app = Open("clips-bad", "Quarry", usual: false);
        NameIs(app, GalleryTitle, "clips.gal.bad", s => s.StartsWith("This clip cannot be played here (", StringComparison.Ordinal) && s.EndsWith("Show in folder opens it with Windows.", StringComparison.Ordinal), "why it cannot be played", 15000);
        Assert.IsFalse(Enabled(app, GalleryTitle, "clips.gal.save"), "Save is on for a clip that cannot be read");
        Host.Screenshot("clips-viewer-unplayable-dark");
    }

    [TestMethod]
    public void A_clip_deleted_by_someone_else_while_open_says_so()
    {
        using BarApp app = Open("clips-lost", "Lagoon");
        StatusIs(app, "title", "picture");
        File.Delete(Directory.GetFiles(Folder, "Lagoon*").Single());
        ToastSays(app, "That clip is not in the Captures folder any more.", 15000);
        Assert.IsTrue(Host.Until(() => !Shown(app, "back"), 5000), "the viewer still shows a clip that is gone");
        TitlesAre(app, "Harbor,Meadow,Canyon");
    }

    /// Win+Alt+R pressed in Windows itself: the panel says so, and the clip can be neither played nor deleted until it stops.
    [TestMethod]
    public void A_recording_started_in_Windows_is_seen_and_its_clip_is_left_alone()
    {
        string file = Path.Combine(Folder, VideoName("Regatta", DateTime.Now));
        BarApp app;
        using (new Growing(file)) {
            app = Launch("clips-winrec");
            try {
                OpenPanel(app);
                NameIs(app, PanelTitle, "clips.rec.status", s => s == "Recording (started in Windows)", "that Windows is recording", 10000);
                Press(app, PanelTitle, "clips.rec.open");
                Gone(app, PanelTitle, "Open Clips");
                Assert.IsTrue(Host.Until(() => Handle(app, GalleryTitle) != IntPtr.Zero, 20000), "the gallery did not open\n" + Tail(app));
                Assert.IsTrue(ZOrder.Foreground(Handle(app, GalleryTitle)));
                Assert.IsTrue(Host.Until(() => Cards(app).Any(c => c.Name.StartsWith("Regatta, recording", StringComparison.Ordinal)), 15000), "the card does not say it is recording: " + Titles(app));
                OpenClip(app, "Regatta");
                NameIs(app, GalleryTitle, "clips.gal.note", s => s.StartsWith("This clip is still recording.", StringComparison.Ordinal), "that it is still recording");
                Assert.IsFalse(Enabled(app, GalleryTitle, "clips.gal.delete"), "Delete is on for a clip that is still recording");
                Key(VirtualKeyShort.DELETE);
                ToastSays(app, "Not deleted: that clip is still recording.");
                Assert.IsTrue(File.Exists(file), "the recording's file was moved");
            }
            catch { app.Dispose(); throw; }
        }
        using (app) {
            Host.LogContains(() => AppLog.Of(app), "record: the recording ended", "the recording never ended", 15000);
            Assert.IsTrue(Host.Until(() => Enabled(app, GalleryTitle, "clips.gal.delete"), 10000), "Delete stays off after the recording ended\n" + Tail(app));
        }
    }
}
