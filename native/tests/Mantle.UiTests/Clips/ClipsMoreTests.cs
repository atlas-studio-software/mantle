using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace Mantle.UiTests.Clips;

/// <summary>What a day with the gallery meets beyond the first look: odd file names, an Undo that is refused, many cards by key, an empty
/// folder's advice, the window's size, how long a toast stays, and a longer clip's 5 s steps. Files are made up, in the test's own folder.</summary>
[TestClass]
public class ClipsMoreTests : ClipsKit
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint flags);
    const uint NoMove = 2, NoZOrder = 4, NoActivate = 16;

    static string G(BarApp app, string id) => Name(app, GalleryTitle, "clips.gal." + id);
    static string S(BarApp app, string id) => Status(app, GalleryTitle, "clips.gal." + id);
    static bool Shown(BarApp app, string id) => El(app, GalleryTitle, "clips.gal." + id) != null;
    static void StatusIs(BarApp app, string id, string want)
    {
        string last = "";
        Assert.IsTrue(Host.Until(() => (last = S(app, id)) == want, 5000), $"{id} should stand at {want}; it stands at {last}\n{Tail(app)}");
    }
    static void Key(VirtualKeyShort k) => Keyboard.Type(k);

    /// Every word an element holds, in reading order.
    static List<string> Words(AutomationElement? of)
    {
        try { return of == null ? new() : of.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Properties.Name.ValueOrDefault ?? "").ToList(); }
        catch (Exception e) when (BarApp.Gone(e)) { return new(); }
    }
    static List<string> AllWords(BarApp app) { IntPtr h = Handle(app, GalleryTitle); return h == IntPtr.Zero ? new() : Words(Host.Uia.FromHandle(h)); }

    /// The id of the element with the keyboard.
    static string Focused()
    {
        try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception e) when (BarApp.Gone(e)) { return ""; }
    }

    static bool Green(Point at)
    {
        byte[] p = Win32.Grab(at.X, at.Y, 1, 1);
        return p[1] > p[0] + 20 && p[1] > p[2] + 20;
    }

    [TestMethod]
    public void A_screenshot_with_odd_signs_in_its_name_shows_and_one_that_is_no_picture_says_so()
    {
        DateTime t = DateTime.Now;
        AddShot("Level #2 100%41 done", t.AddSeconds(-30), Color.FromArgb(30, 170, 90));
        File.WriteAllText(Path.Combine(Folder, ShotName("Quarry", t.AddSeconds(-60))), "not a picture");
        using BarApp app = Launch("clips-odd");
        OpenGallery(app);
        OpenClip(app, "Level #2 100%41 done");
        StatusIs(app, "title", "picture");
        StringAssert.Contains(G(app, "meta"), "640×360");
        Rectangle all = At(app, GalleryTitle, "clips.gal");
        int x = all.X + all.Width / 2, y = all.Y + all.Height / 2;
        double s = Win32.GetDpiForWindow(Handle(app, GalleryTitle)) / 96.0;
        int half = (int)(150 * s);
        Assert.IsTrue(Host.Until(() => Green(new Point(x - half, y)) && Green(new Point(x, y)) && Green(new Point(x + half, y)), 5000), "the picture's green is not across the middle of the viewer");
        Assert.AreEqual("", G(app, "bad"));
        Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => !Shown(app, "back"), 5000), "Esc did not close the picture");
        OpenClip(app, "Quarry");
        NameIs(app, GalleryTitle, "clips.gal.bad", w => w.StartsWith("This screenshot cannot be shown here (", StringComparison.Ordinal) && w.EndsWith("Show in folder opens it with Windows.", StringComparison.Ordinal), "why it cannot be shown");
        Assert.AreEqual("", S(app, "title"));
    }

    /// CLIPS-088: a clip shows its thumbnail until it plays, and when playing is refused it shows it again beside the reason.
    [TestMethod]
    public void A_play_that_is_refused_says_why_over_the_clips_picture_and_Play_tries_again()
    {
        AddVideo("Harbor", DateTime.Now.AddSeconds(-30));
        using BarApp app = Launch("clips-refuse", playWhy: "the made-up reason");
        OpenGallery(app);
        TitlesAre(app, "Harbor", 15000);
        Assert.IsTrue(Host.Until(() => S(app, "card.0") == "picture", 20000), "the clip has no thumbnail, so there is no poster to see\n" + Tail(app));
        OpenClip(app, "Harbor");
        Plays(app);
        // the made-up movie is one flat blue, then one flat orange (clips.synth); the stage under the poster is neither
        Rectangle all = At(app, GalleryTitle, "clips.gal");
        double s = Win32.GetDpiForWindow(Handle(app, GalleryTitle)) / 96.0;
        var spots = new[] { -150, 150 }.Select(dx => new Point(all.X + all.Width / 2 + (int)(dx * s), all.Y + all.Height / 2)).ToArray();
        static bool Near(byte[] p, int r, int g, int b) => Math.Abs(p[2] - r) < 26 && Math.Abs(p[1] - g) < 26 && Math.Abs(p[0] - b) < 26;
        bool Pictured() => spots.All(at => Win32.Grab(at.X, at.Y, 1, 1) is var p && (Near(p, 70, 110, 160) || Near(p, 200, 150, 90)));
        string Seen() => string.Join(" and ", spots.Select(at => Win32.Grab(at.X, at.Y, 1, 1)).Select(p => $"{p[2]},{p[1]},{p[0]}"));
        Assert.IsTrue(Host.Until(Pictured, 5000), "the clip at rest shows no picture of it: " + Seen());
        Assert.IsTrue(Shown(app, "bigplay"), "no big play button on a clip at rest");

        Press(app, GalleryTitle, "clips.gal.bigplay");
        NameIs(app, GalleryTitle, "clips.gal.bad", w => w == "It did not play (the made-up reason).", "why it did not play");
        Assert.AreEqual("Play", G(app, "play"));
        Assert.IsFalse(Shown(app, "bigplay"), "the big button still stands over a clip that did not play");
        Assert.IsTrue(Host.Until(Pictured, 5000), "the player is gone and the clip's picture is not back: " + Seen());

        Press(app, GalleryTitle, "clips.gal.play");
        NameIs(app, GalleryTitle, "clips.gal.play", w => w == "Pause", "\"Pause\": the second Play opens the clip anew");
        Assert.AreEqual("", G(app, "bad"), "the old reason is still up while the clip plays");
        Assert.IsTrue(Host.Until(() => Value(app, GalleryTitle, "clips.gal.seek") > 300, 6000), "the clip does not move\n" + Tail(app));
    }

    [TestMethod]
    public void An_undo_that_was_refused_says_why_and_can_be_pressed_again()
    {
        AddUsual();
        string file = Directory.GetFiles(Folder, "Lagoon*").Single();
        byte[] bytes = File.ReadAllBytes(file);
        using BarApp app = Launch("clips-undo2");
        OpenGallery(app);
        TitlesAre(app, "Harbor,Lagoon,Meadow,Canyon", 15000);
        Key(VirtualKeyShort.HOME); Key(VirtualKeyShort.RIGHT); Key(VirtualKeyShort.DELETE);
        ToastSays(app, "Moved “Lagoon” to the Recycle Bin.");
        File.WriteAllText(file, "someone else's file under the same name");
        Press(app, GalleryTitle, "clips.gal.undo");
        ToastSays(app, "Not restored: ");
        Assert.AreEqual("someone else's file under the same name", File.ReadAllText(file), "Undo wrote over a file");
        Assert.IsTrue(Shown(app, "undo"), "a refused Undo is not offered again\n" + Tail(app));
        File.Delete(file);
        Press(app, GalleryTitle, "clips.gal.undo");
        Assert.IsTrue(Host.Until(() => File.Exists(file) && new FileInfo(file).Length == bytes.Length, 5000), "the second Undo did not bring the file back\n" + Tail(app));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file));
        TitlesAre(app, "Harbor,Lagoon,Meadow,Canyon");
    }

    [TestMethod]
    public void Down_goes_one_row_the_grid_is_one_tab_stop_and_the_chosen_card_has_a_ring()
    {
        DateTime day = DateTime.Today.AddDays(-1).AddHours(12);
        for (int i = 0; i < 9; i++) AddShot("Shot" + (char)('A' + i), day.AddMinutes(-i), Color.FromArgb(120, 120, 120));
        using BarApp app = Launch("clips-grid");
        OpenGallery(app);
        Assert.IsTrue(Host.Until(() => Cards(app).Count >= 6 && Cards(app).Take(6).All(c => Status(app, GalleryTitle, c.Id) == "picture"), 20000), "the cards have no pictures: " + Titles(app));
        Settle(app, GalleryTitle, "clips.gal.card.0");
        int top = At(app, GalleryTitle, "clips.gal.card.0").Y, cols = 1;
        while (cols < 9 && Math.Abs(At(app, GalleryTitle, "clips.gal.card." + cols).Y - top) <= 1) cols++;
        Assert.IsTrue(cols is > 1 and < 9, $"{cols} columns: this window cannot show a row below, so nothing would be proven");
        void On(int i) => Assert.IsTrue(Host.Until(() => Focused() == "clips.gal.card." + i, 3000), $"the keys should be on card {i}; they are on \"{Focused()}\"\n{Tail(app)}");
        byte[] Edge(int i) { Rectangle r = At(app, GalleryTitle, "clips.gal.card." + i); return Win32.Grab(r.X + r.Width / 2, r.Y + 1, 1, 1); }
        static int Apart(byte[] a, byte[] b) => Math.Abs(a[0] - b[0]) + Math.Abs(a[1] - b[1]) + Math.Abs(a[2] - b[2]);

        Key(VirtualKeyShort.HOME); On(0);
        Assert.IsTrue(Host.Until(() => Apart(Edge(0), Edge(1)) > 60, 3000), "the chosen card has no ring");
        byte[] ring = Edge(0);
        Key(VirtualKeyShort.RIGHT); On(1);
        Assert.IsTrue(Host.Until(() => Apart(Edge(1), ring) < 12 && Apart(Edge(0), ring) > 60, 3000), "the ring did not move with the choice");
        Key(VirtualKeyShort.LEFT); On(0);
        Key(VirtualKeyShort.DOWN); On(cols);
        Key(VirtualKeyShort.UP); On(0);
        Key(VirtualKeyShort.RIGHT); On(1);
        Key(VirtualKeyShort.TAB);
        Assert.IsTrue(Host.Until(() => Focused() is { Length: > 0 } f && !f.StartsWith("clips.gal.card.", StringComparison.Ordinal), 3000), $"Tab went to another card: {Focused()}");
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB); On(1);
    }

    [TestMethod]
    public void An_empty_folder_says_how_to_make_a_clip_and_a_count_of_none_is_blank()
    {
        using BarApp app = Launch("clips-hint");
        OpenGallery(app);
        NameIs(app, GalleryTitle, "clips.gal.empty", w => w == "No clips yet", "\"No clips yet\"", 15000);
        List<string> said = AllWords(app);
        CollectionAssert.Contains(said, "Press Win G, then Record. Windows saves clips and screenshots in your Captures folder.");
        CollectionAssert.DoesNotContain(said, "0", "a filter with nothing in it shows a 0");
        Press(app, GalleryTitle, "clips.gal.image");
        Assert.IsTrue(Host.Until(() => AllWords(app).Contains("Press Win Alt PrtScn in a game. Windows saves screenshots in your Captures folder."), 5000), "Screenshots does not say how to take one");
        AddShot("Lagoon", DateTime.Now, Color.SeaGreen);
        TitlesAre(app, "Lagoon", 15000);
        Assert.IsTrue(Host.Until(() => AllWords(app).Count(w => w == "1") == 2, 5000), "All and Screenshots should count 1: " + string.Join("|", AllWords(app)));
        CollectionAssert.DoesNotContain(AllWords(app), "0", "Videos shows a 0");
    }

    [TestMethod]
    public void The_window_is_centred_in_its_size_and_never_smaller_than_its_least()
    {
        AddShot("Lagoon", DateTime.Now.AddSeconds(-50), Color.SeaGreen);
        using BarApp app = Launch("clips-size");
        OpenGallery(app);
        IntPtr h = Handle(app, GalleryTitle);
        Assert.AreEqual("Clips", Win32.Title(h));
        double s = Win32.GetDpiForWindow(h) / 96.0;
        var mi = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        Assert.IsTrue(GetMonitorInfoW(MonitorFromWindow(h, 2), ref mi) && GetWindowRect(h, out _));
        GetWindowRect(h, out RECT r);
        RECT w = mi.Work;
        double wide = Math.Min(1180 * s, w.Right - w.Left - 80 * s), tall = Math.Min(760 * s, w.Bottom - w.Top - 80 * s);
        string is_ = $"{r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top} in {w.Left},{w.Top} {w.Right - w.Left}x{w.Bottom - w.Top} at {s}";
        Assert.AreEqual(wide, r.Right - r.Left, 2, "its width: " + is_);
        Assert.AreEqual(tall, r.Bottom - r.Top, 2, "its height: " + is_);
        Assert.AreEqual((w.Left + w.Right) / 2.0, (r.Left + r.Right) / 2.0, 2, "not in the middle: " + is_);
        Assert.AreEqual((w.Top + w.Bottom) / 2.0, (r.Top + r.Bottom) / 2.0, 2, "not in the middle: " + is_);

        SetWindowPos(h, IntPtr.Zero, 0, 0, (int)(300 * s), (int)(200 * s), NoMove | NoZOrder | NoActivate);
        Assert.IsTrue(Host.Until(() => GetWindowRect(h, out RECT n) && Math.Abs(n.Right - n.Left - 640 * s) <= 2 && Math.Abs(n.Bottom - n.Top - 420 * s) <= 2, 4000), "it can be made smaller than 640 by 420");
        Assert.IsTrue(Host.Until(() => Shown(app, "close"), 3000), "its close button is gone at the smallest size");
        OpenClip(app, "Lagoon");
        Assert.AreEqual("Clips", Win32.Title(h), "an open clip changed the window's title");
    }

    [TestMethod]
    public void A_toast_stays_longer_with_Undo_and_a_new_one_takes_its_place()
    {
        AddUsual();
        using BarApp app = Launch("clips-toast");
        OpenGallery(app);
        TitlesAre(app, "Harbor,Lagoon,Meadow,Canyon", 15000);
        Key(VirtualKeyShort.HOME); Key(VirtualKeyShort.RIGHT); Key(VirtualKeyShort.DELETE);
        ToastSays(app, "Moved “Lagoon” to the Recycle Bin.");
        var up = System.Diagnostics.Stopwatch.StartNew();
        Assert.IsTrue(Shown(app, "undo"));
        Assert.IsTrue(Host.Until(() => !Shown(app, "undo"), 12000), "the toast with Undo never goes");
        Assert.IsTrue(up.ElapsedMilliseconds is > 6500 and < 10500, $"the toast with Undo stayed {up.ElapsedMilliseconds} ms, not about 8 s");

        Key(VirtualKeyShort.HOME); Key(VirtualKeyShort.DELETE);
        ToastSays(app, "Moved “Harbor” to the Recycle Bin.");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_C);      // the chosen card; the test's clipboard refuses
        ToastSays(app, "Not copied: ");
        up.Restart();
        Assert.IsFalse(Shown(app, "undo"), "the new toast kept the old one's Undo");
        Assert.IsTrue(Host.Until(() => !Shown(app, "toast"), 9000), "the toast never goes");
        Assert.IsTrue(up.ElapsedMilliseconds is > 3000 and < 7000, $"a plain toast stayed {up.ElapsedMilliseconds} ms, not about 4.5 s");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string f, uint access, uint share, IntPtr sec, uint make, uint flags, IntPtr like);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationFile(SafeFileHandle f, IntPtr[] io, byte[] info, int size, int kind);

    /// Whether a process has the file open. Windows is asked for the file's users: a try at opening it alone tells nothing, since the
    /// player's stream stands aside for it (an oplock: its own handle is closed, the try succeeds) and the clip has lost its file.
    static bool Uses(int pid, string file)
    {
        using SafeFileHandle f = CreateFileW(file, 0x80 /* FILE_READ_ATTRIBUTES */, 7 /* shared with everyone */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        Assert.IsFalse(f.IsInvalid, "the clip's file cannot be asked about: " + Marshal.GetLastWin32Error());
        var info = new byte[4096];                              // a count, then that many process ids, each 8 bytes
        int r = NtQueryInformationFile(f, new IntPtr[2], info, info.Length, 47 /* FileProcessIdsUsingFileInformation */);
        Assert.AreEqual(0, r, $"Windows did not say who uses the clip's file (0x{r:X8})");
        return Enumerable.Range(0, BitConverter.ToInt32(info, 0)).Any(i => BitConverter.ToInt64(info, 8 + 8 * i) == pid);
    }

    [TestMethod]
    public void The_arrows_step_five_seconds_the_line_is_dragged_and_Esc_lets_the_file_go()
    {
        string file = AddVideo("Harbor", DateTime.Now.AddSeconds(-30), 12000);
        using BarApp app = Launch("clips-steps");
        OpenGallery(app);
        OpenClip(app, "Harbor");
        Plays(app, "0:12");
        Key(VirtualKeyShort.RIGHT); StatusIs(app, "seek", "0:05.0");
        Key(VirtualKeyShort.RIGHT); StatusIs(app, "seek", "0:10.0");
        Key(VirtualKeyShort.LEFT); StatusIs(app, "seek", "0:05.0");
        Rectangle line = At(app, GalleryTitle, "clips.gal.seek");
        int y = line.Y + line.Height / 2;
        double Head() => Value(app, GalleryTitle, "clips.gal.seek");
        // real moves: a Mouse.Position jump reaches a WinUI window as no pointer event, so no head could follow it
        FrameProbe.MoveTo(line.X + line.Width / 4, y);
        Mouse.Down(MouseButton.Left);
        try {
            Assert.IsTrue(Host.Until(() => Math.Abs(Head() - 3000) < 250, 4000), $"pressing a quarter along went to {S(app, "seek")}");
            FrameProbe.MoveTo(line.X + line.Width * 3 / 4, y);
            Assert.IsTrue(Host.Until(() => Math.Abs(Head() - 9000) < 250, 4000), $"the play head does not follow the mouse: {S(app, "seek")}");
        }
        finally { Mouse.Up(MouseButton.Left); }
        FrameProbe.MoveTo(line.X + line.Width / 3, y - 200);
        Thread.Sleep(300);
        Assert.AreEqual(9000, Head(), 250, "the play head still follows the mouse after its button was let go");
        Assert.IsTrue(Uses(app.Proc.Id, file), "Mantle does not have the open clip's file open, so letting it go would prove nothing");
        Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => !Shown(app, "back"), 5000), "Esc did not close the clip\n" + Tail(app));
        Assert.IsTrue(Host.Until(() => !Uses(app.Proc.Id, file), 8000), "Mantle still has the closed clip's file open");
        Assert.IsTrue(Host.Until(() => Focused() == "clips.gal.card.0", 3000), $"the keys are not back on its card: \"{Focused()}\"");
    }

    [TestMethod]
    public void A_card_shows_a_wide_picture_its_time_and_size_and_what_it_is()
    {
        AddUsual();
        using BarApp app = Launch("clips-card");
        OpenGallery(app);
        TitlesAre(app, "Harbor,Lagoon,Meadow,Canyon", 15000);
        Assert.IsTrue(Host.Until(() => Words(El(app, GalleryTitle, "clips.gal.card.0")).Contains("0:03"), 15000), "the video's chip should say 0:03: " + string.Join("|", Words(El(app, GalleryTitle, "clips.gal.card.0"))));
        double s = Win32.GetDpiForWindow(Handle(app, GalleryTitle)) / 96.0;
        var meta = new Regex(@"^\d{1,2}:\d{2} [AP]M · \d+(\.\d+)? (B|KB|MB)$");
        foreach (var (title, chip, not) in new[] { ("Harbor", "0:03", "Screenshot"), ("Lagoon", "Screenshot", "Video") }) {
            AutomationElement c = Card(app, title);
            List<string> w = Words(c);
            CollectionAssert.Contains(w, title);
            CollectionAssert.Contains(w, chip);
            CollectionAssert.DoesNotContain(w, not);
            Assert.AreEqual(1, w.Count(meta.IsMatch), "no \"time · size\" line: " + string.Join("|", w));
            Rectangle r = c.BoundingRectangle;
            Assert.AreEqual(r.Width * 9 / 16.0 + 44 * s, r.Height, 3, $"the picture is not 16:9 in a card of {r.Width}x{r.Height}");
        }
    }
}
