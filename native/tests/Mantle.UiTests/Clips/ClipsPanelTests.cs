using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clips;

/// <summary>
/// The record panel (Win+G) in the real app, over a real window of another app. Record and Stop are pressed for real; the keys they
/// would send are never sent (the sidecar only says what it would press), and Windows' recorder is a file the test keeps growing.
/// </summary>
[TestClass]
public class ClipsPanelTests : ClipsKit
{
    const string AppTitle = "Notes - Harbor", AppName = "Harbor";

    /// An ordinary app in front: the one the panel offers to record.
    static Host.Fixture InFront()
    {
        var f = new Host.Fixture(AppTitle, 120, 120, "pwsh.exe");
        Assert.IsTrue(ZOrder.Foreground(f.Hwnd), "the test's own app could not be put in front");
        return f;
    }

    static string P(BarApp app, string id) => Name(app, PanelTitle, "clips.rec." + id);
    static void Says(BarApp app, string id, string want, int ms = 8000) => NameIs(app, PanelTitle, "clips.rec." + id, s => s == want, $"\"{want}\"", ms);

    [TestMethod]
    public void Win_G_opens_the_panel_over_the_app_in_front_and_again_keeps_the_one_panel()
    {
        AddVideo("Meadow", DateTime.Now.AddMinutes(-5));
        using BarApp app = Launch("clips-open");
        using var front = InFront();
        Assert.IsFalse(AppLog.Of(app).Contains("made the record panel's window"), "the panel had a window before the first Win+G");
        Assert.AreEqual(IntPtr.Zero, Handle(app, PanelTitle));

        OpenPanel(app);
        Says(app, "app", AppName);
        Says(app, "status", "Ready to record " + AppName);
        Says(app, "rec", "Record " + AppName);
        Assert.AreEqual("0:00", P(app, "clock"));
        Assert.AreEqual("", P(app, "warn"));
        Assert.AreEqual("Record (R)", Tip(app, PanelTitle, "clips.rec.rec"));
        Assert.AreEqual("The window Windows will record", Tip(app, PanelTitle, "clips.rec.app"));
        Says(app, "last", "Open Meadow in Clips");
        IntPtr h = Handle(app, PanelTitle);
        Assert.IsTrue(ZOrder.IsTopmost(h), "the panel is not above other windows");
        Assert.IsTrue(ZOrder.IsAbove(h, front.Hwnd), "the panel is under the app in front");
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == front.Hwnd, 3000), "the panel took the front from the app it is to record");

        // bottom right of the screen, wholly on it, and clear of the bar while the bar is up
        Win32.RECT mon = Win32.MonitorRect(h);
        Rectangle card = At(app, PanelTitle, "clips.rec.card"), screen = Rectangle.FromLTRB(mon.Left, mon.Top, mon.Right, mon.Bottom);
        Assert.IsTrue(screen.Contains(card), $"the card {card} is not wholly on the screen {screen}");
        Assert.IsTrue(card.Left > screen.Left + screen.Width / 2 && card.Top > screen.Top + screen.Height / 3, $"the card {card} is not in the corner of {screen}");
        Host.Screenshot("clips-panel-dark");

        // a second Win+G is not a way out: the same panel stays
        WinG(app);
        Thread.Sleep(700);
        Assert.AreEqual(h, Handle(app, PanelTitle), "a second Win+G did not keep the panel");
        Assert.AreEqual(1, AppLog.Of(app).Split("made the record panel's window").Length - 1, "a second window was made");
        Assert.AreEqual(1, Win32.WindowsOf(app.Proc.Id, PanelTitle).Count(), "there are two panels");
    }

    [TestMethod]
    public void The_light_panel_with_no_clips_says_so()
    {
        using BarApp app = Launch("clips-light", "light");
        using var front = InFront();
        OpenPanel(app);
        Says(app, "nolast", "No clips yet");
        Assert.IsNull(El(app, PanelTitle, "clips.rec.last"), "a last clip is offered with none in the folder");
        Says(app, "status", "Ready to record " + AppName);
        Host.Screenshot("clips-panel-light");
        // a light card is light: a strip along its own foot, well inside it
        Rectangle card = At(app, PanelTitle, "clips.rec.card");
        double light = Host.Luminance(new Rectangle(card.X + 8, card.Bottom - 24, card.Width - 16, 12));
        Assert.IsTrue(light > 140, $"the light card is dark (luminance {light:0})");
    }

    [TestMethod]
    public void Record_runs_the_clock_and_Stop_ends_it_with_the_new_clip_shown()
    {
        using BarApp app = Launch("clips-rec", fakeRecorder: true);
        using var front = InFront();
        OpenPanel(app);
        Says(app, "rec", "Record " + AppName);
        Press(app, PanelTitle, "clips.rec.rec");
        NameIs(app, PanelTitle, "clips.rec.status", s => s.StartsWith("Starting Windows", StringComparison.Ordinal), "that Windows' recorder is starting");
        Assert.AreEqual(front.Hwnd, Win32.GetForegroundWindow(), "the press on Record took the front from the app Windows is to record");
        Assert.IsFalse(Enabled(app, PanelTitle, "clips.rec.rec"), "Record can be pressed again while Windows is starting");

        using (var rec = new Growing(Path.Combine(Folder, VideoName("Regatta", DateTime.Now)))) {
            Says(app, "status", "Recording " + AppName, 10000);
            Says(app, "rec", "Stop " + AppName);
            Assert.AreEqual("Stop (R)", Tip(app, PanelTitle, "clips.rec.rec"));
            string first = P(app, "clock");
            Assert.IsTrue(Host.Until(() => Secs(P(app, "clock")) >= Secs(first) + 2, 6000), $"the clock stands at {first}\n{Tail(app)}");
            Host.Screenshot("clips-panel-recording-dark");

            // the microphone: the press reaches Windows' setting (dry in a test), and the panel says when it counts
            if (Enabled(app, PanelTitle, "clips.rec.mic")) {
                Press(app, PanelTitle, "clips.rec.mic");
                Says(app, "micnote", "from the next recording");
                Assert.AreEqual("", P(app, "warn"));
            }
            else Console.WriteLine("NOT PROVEN here: the microphone switch (Windows' setting is unknown on this machine: \"" + P(app, "micnote") + "\")");

            Press(app, PanelTitle, "clips.rec.rec");
            Host.LogContains(() => AppLog.Of(app), "record: Stop pressed", "Stop did not reach the recorder", 5000);
        }
        Host.LogContains(() => AppLog.Of(app), "record: the recording ended", "the recording never ended", 15000);
        Says(app, "status", "Ready to record " + AppName);
        Says(app, "rec", "Record " + AppName);
        Says(app, "last", "Open Regatta in Clips");
        Assert.IsFalse(AppLog.Of(app).Contains("Regatta"), "a clip's name (a window's title) is in the log");
    }

    /// The card's keys once it has the keyboard, what its controls are called, and the hint that stands in for Record in a rest.
    [TestMethod]
    public void The_cards_keys_record_and_open_Clips_and_in_a_rest_it_says_which_keys_to_press()
    {
        using BarApp app = Launch("clips-keys-panel", fakeRecorder: true);
        using var front = InFront();
        void Focus()
        {
            OpenPanel(app);
            Says(app, "status", "Ready to record " + AppName);
            Rectangle st = At(app, PanelTitle, "clips.rec.status");
            Mouse.Click(new Point(st.X + 4, st.Y + st.Height / 2));
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == Handle(app, PanelTitle), 3000), "a click on the card did not give it the keyboard");
        }
        Focus();
        Assert.AreEqual("Record " + AppName, P(app, "rec"));
        Assert.AreEqual("Microphone", P(app, "mic"));
        Assert.AreEqual("Record the microphone too (M)", Tip(app, PanelTitle, "clips.rec.mic"));
        Assert.AreEqual("Open Clips", P(app, "open"));
        Assert.AreEqual("Open Clips (O)", Tip(app, PanelTitle, "clips.rec.open"));
        Keyboard.Type(VirtualKeyShort.KEY_M);
        if (Enabled(app, PanelTitle, "clips.rec.mic")) Says(app, "micnote", "from the next recording");
        else Assert.AreEqual("unknown", P(app, "micnote"), "the switch is off without saying why");
        Says(app, "status", "Ready to record " + AppName);   // the card in front is not the app to record
        Keyboard.Type(VirtualKeyShort.KEY_O);
        Gone(app, PanelTitle, "O");
        Need(app, GalleryTitle, "clips.gal.close", 20000);
        Press(app, GalleryTitle, "clips.gal.close");
        Gone(app, GalleryTitle, "its close button");

        Assert.IsTrue(ZOrder.Foreground(front.Hwnd));
        Focus();
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Gone(app, PanelTitle, "Esc");
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == front.Hwnd, 3000), "Esc did not give the front back to the app the card had it from");

        Focus();
        Keyboard.Type(VirtualKeyShort.KEY_R);
        NameIs(app, PanelTitle, "clips.rec.status", s => s.StartsWith("Starting Windows", StringComparison.Ordinal), "that R started Windows' recorder");
        Assert.AreEqual(front.Hwnd, Win32.GetForegroundWindow(), "R did not give the front back to the app Windows is to record");
        Press(app, PanelTitle, "clips.rec.close");
        Gone(app, PanelTitle, "its close button");

        Assert.IsTrue(ZOrder.Foreground(front.Hwnd));
        Second(app, "--test-rest=on:uitest-game runs");
        Host.LogContains(() => AppLog.Of(app), "mantle: test-rest on: ok: ", "the rest did not answer", 15000);
        OpenPanel(app);
        Says(app, "hint", "Press them to record. Mantle never sends keys to a game.");
        Assert.AreEqual("Press Win+Alt+R: Mantle never sends keys to a game", Tip(app, PanelTitle, "clips.rec.rec"));
        // and a click on the card never takes the front from one
        Rectangle at = At(app, PanelTitle, "clips.rec.hint");
        Mouse.Click(new Point(at.X + 4, at.Y + at.Height / 2));
        Assert.IsFalse(Host.Until(() => Win32.GetForegroundWindow() == Handle(app, PanelTitle), 1500), "a click on the card took the front from the game");
        Assert.AreEqual(front.Hwnd, Win32.GetForegroundWindow(), "the app in front lost the front");
    }

    [TestMethod]
    public void A_recording_that_never_starts_says_why()
    {
        using BarApp app = Launch("clips-nostart", fakeRecorder: true);
        using var front = InFront();
        OpenPanel(app);
        Says(app, "rec", "Record " + AppName);
        Press(app, PanelTitle, "clips.rec.rec");
        NameIs(app, PanelTitle, "clips.rec.warn", s => s == "Windows did not start a recording within 15 s (Game Bar may be off in Settings > Gaming, or this app cannot be recorded).", "that Windows did not start", 25000);
        Assert.IsTrue(Host.Until(() => Enabled(app, PanelTitle, "clips.rec.rec"), 3000), "Record stays off after the failure");
        Host.Screenshot("clips-panel-warning-dark");
    }

    [TestMethod]
    public void With_Mantles_own_window_in_front_Record_is_off_and_says_why()
    {
        using BarApp app = Launch("clips-own");
        OpenGallery(app);
        OpenPanel(app);
        NameIs(app, PanelTitle, "clips.rec.status", s => s == "Mantle's own window is in front: click the app to record first.", "to click the app first");
        Assert.IsFalse(Enabled(app, PanelTitle, "clips.rec.rec"), "Record is on with nothing to record");
    }

    [TestMethod]
    public void The_close_button_closes_the_panel_and_the_next_Win_G_brings_it_back()
    {
        using BarApp app = Launch("clips-close");
        using var front = InFront();
        OpenPanel(app);
        Assert.AreEqual("Close (Esc)", Tip(app, PanelTitle, "clips.rec.close"));
        Press(app, PanelTitle, "clips.rec.close");
        Gone(app, PanelTitle, "its close button");
        OpenPanel(app);
        Says(app, "status", "Ready to record " + AppName);
        Assert.AreEqual(1, AppLog.Of(app).Split("made the record panel's window").Length - 1, "the second Win+G made a new window instead of using the kept one");
    }

    [TestMethod]
    public void Esc_and_a_click_outside_close_it_and_a_click_on_the_card_does_not()
    {
        using BarApp app = Launch("clips-esc", watch: true);
        using var front = InFront();
        OpenPanel(app);
        Rectangle card = At(app, PanelTitle, "clips.rec.card");
        Rectangle st = At(app, PanelTitle, "clips.rec.status");
        Mouse.Click(new Point(st.X + 4, st.Y + st.Height / 2));
        Thread.Sleep(600);
        Assert.AreNotEqual(IntPtr.Zero, Handle(app, PanelTitle), "a click on the card closed it");
        Mouse.Click(new Point(card.Left - 160, card.Top - 60));
        Gone(app, PanelTitle, "a click outside");
        Host.LogContains(() => AppLog.Of(app), "record panel hidden (a click outside)");

        Assert.IsTrue(ZOrder.Foreground(front.Hwnd));
        OpenPanel(app);
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Gone(app, PanelTitle, "Esc");
        Host.LogContains(() => AppLog.Of(app), "record panel hidden (Esc)");
    }

    [TestMethod]
    public void Another_app_coming_to_the_front_closes_it()
    {
        using BarApp app = Launch("clips-away", away: true);
        using var other = new Host.Fixture("Ledger - Orchard", 620, 120, "pwsh.exe");
        using var front = InFront();
        OpenPanel(app);
        Thread.Sleep(800);
        Assert.AreNotEqual(IntPtr.Zero, Handle(app, PanelTitle), "it closed with nothing new in front");
        Assert.IsTrue(ZOrder.Foreground(other.Hwnd));
        Gone(app, PanelTitle, "another app came to the front");
        Host.LogContains(() => AppLog.Of(app), "record panel hidden (another app came to the front)");
    }

    [TestMethod]
    public void Open_Clips_opens_the_gallery_and_the_last_clip_opens_that_clip()
    {
        AddUsual();
        using BarApp app = Launch("clips-last");
        using var front = InFront();
        OpenPanel(app);
        Press(app, PanelTitle, "clips.rec.open");
        Gone(app, PanelTitle, "Open Clips");
        Assert.IsNotNull(Need(app, GalleryTitle, "clips.gal.close", 20000));
        TitlesAre(app, "Harbor,Lagoon,Meadow,Canyon", 15000);
        Assert.IsNull(El(app, GalleryTitle, "clips.gal.back"), "Open Clips opened a clip nobody asked for");
        Press(app, GalleryTitle, "clips.gal.close");
        Gone(app, GalleryTitle, "its close button");

        Assert.IsTrue(ZOrder.Foreground(front.Hwnd));
        OpenPanel(app);
        Says(app, "last", "Open Harbor in Clips");
        Press(app, PanelTitle, "clips.rec.last");
        Gone(app, PanelTitle, "a press on the last clip");
        NameIs(app, GalleryTitle, "clips.gal.title", s => s == "Harbor", "the last clip, open", 20000);
    }

    /// Win+Shift+S's overlay opens with Record on, or the panel comes back and says why it did not: never nothing at all.
    [TestMethod]
    public void Record_a_region_opens_the_screenshot_overlay_with_Record_on()
    {
        using BarApp app = Launch("clips-region");
        Host.LogContains(() => AppLog.Of(app), "the capture overlay is up", "the capture overlay was never made", 15000);
        using var front = InFront();
        OpenPanel(app);
        Press(app, PanelTitle, "clips.rec.region");
        Host.LogContains(() => AppLog.Of(app), "record panel hidden (Record a region or window)", "the panel stayed up", 5000);
        IntPtr Overlay() => Win32.WindowsOf(app.Proc.Id, ShotApp.Title).FirstOrDefault(h => !ShotApp.Cloaked(h));   // a parked one is hidden or cloaked
        string why = "";
        Assert.IsTrue(Host.Until(() => Overlay() != IntPtr.Zero || (why = P(app, "warn")).Contains("recorder did not start"), 15000),
            "neither the overlay nor a reason came up:\n" + Tail(app));
        Assert.AreNotEqual(IntPtr.Zero, Overlay(), "the overlay did not open; the panel says why: " + why);
        var w = Host.Uia.FromHandle(Overlay());
        Assert.IsTrue(Host.Until(() => ShotApp.El(w, "shot.hint").Name == "Drag an area to record \u00B7 Esc to cancel", 3000), "the overlay is not on Record: " + ShotApp.El(w, "shot.hint").Name);
        // it closes with a short motion (HideNow) and only then hides its window; a quick overlay is up before that ends (run 20261230-053436-26356c)
        var beside = System.Diagnostics.Stopwatch.StartNew();
        Gone(app, PanelTitle, "the overlay came up", 1500);
        Console.WriteLine($"clips region: the panel's window was gone {beside.ElapsedMilliseconds} ms after the overlay was seen on Record");
        ShotApp.MoveTo(new Point(900, 700));                       // the keyboard, the way a person gives it: a click, which picks nothing
        Mouse.Click(new Point(900, 700));
        Thread.Sleep(150);
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => Overlay() == IntPtr.Zero, 3000), "Esc did not put the overlay away");
    }

    /// CLIPS-010: while Mantle rests for a game the other surfaces are gone, but Win+G still opens the panel. Record is a hint there:
    /// Mantle never sends a key to a game.
    [TestMethod]
    public void Win_G_opens_the_panel_while_Mantle_rests_for_a_game_and_after_it()
    {
        using BarApp app = Launch("clips-rest");
        using var front = InFront();
        Second(app, "--test-rest=on:uitest-game runs");
        Host.LogContains(() => AppLog.Of(app), "mantle: test-rest on: ok: ", "the rest did not answer", 15000);
        Assert.AreEqual(IntPtr.Zero, Handle(app, PanelTitle));
        Second(app, "--test-surface=show:launcher");
        Host.LogContains(() => AppLog.Of(app), "mantle: test-surface show:launcher: NOT ok: Mantle is resting", "the launcher was shown during the rest", 8000);

        OpenPanel(app);
        Says(app, "status", "A game is in front");
        Assert.IsFalse(El(app, PanelTitle, "clips.rec.rec")!.IsEnabled, "Record can be pressed while Mantle rests for a game");
        Press(app, PanelTitle, "clips.rec.close");
        Gone(app, PanelTitle, "its close button during a rest");

        Second(app, "--test-rest=off:uitest-game exited");
        Host.LogContains(() => AppLog.Of(app), "mantle: test-rest off: ok: ", "the wake did not answer", 15000);
        Assert.IsTrue(ZOrder.Foreground(front.Hwnd));
        OpenPanel(app);
        Says(app, "status", "Ready to record " + AppName);
        Assert.AreEqual("", P(app, "warn"));
    }

    static int Secs(string clock)
    {
        int s = 0;
        foreach (string p in clock.Split(':')) s = s * 60 + (int.TryParse(p, out int n) ? n : 0);
        return s;
    }
}
