using System.Drawing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clips;

/// <summary>The gallery's list in the real app: groups, filters, pictures, live changes, keys, and what it says when there is nothing.</summary>
[TestClass]
public class ClipsGalleryTests : ClipsKit
{
    const string All = "Harbor,Lagoon,Meadow,Canyon";

    static string G(BarApp app, string id) => Name(app, GalleryTitle, "clips.gal." + id);
    static bool Shown(BarApp app, string id) => El(app, GalleryTitle, "clips.gal." + id) != null;
    static void Counts(BarApp app, string all, string video, string image)
    {
        string last = "";
        Assert.IsTrue(Host.Until(() => (last = string.Join("/", new[] { "all", "video", "image" }.Select(t => Status(app, GalleryTitle, "clips.gal." + t)))) == $"{all}/{video}/{image}", 8000),
            $"the filters should count {all}/{video}/{image}; they count {last}\n{Tail(app)}");
    }

    void Look(string theme)
    {
        AddUsual();
        using BarApp app = Launch("clips-gal-" + theme, theme);
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        Assert.AreEqual("Today", G(app, "day.0"));
        Assert.AreEqual("Yesterday", G(app, "day.1"));
        Counts(app, "4", "3", "1");
        Assert.AreEqual("", G(app, "banner"));
        List<(string Id, string Name)> cards = Cards(app);
        StringAssert.StartsWith(cards[0].Name, "Harbor, video");
        StringAssert.StartsWith(cards[1].Name, "Lagoon, screenshot");
        // every card has its picture (a video's comes from Windows' thumbnailer)
        string without = "";
        Assert.IsTrue(Host.Until(() => (without = string.Join(", ", Cards(app).Where(c => Status(app, GalleryTitle, c.Id) != "picture").Select(c => c.Name))).Length == 0, 30000),
            "no picture on: " + without + "\n" + Tail(app));
        // the screenshot's own green, in the middle of its card's picture
        Rectangle r = At(app, GalleryTitle, cards[1].Id);
        var px = Win32.Grab(r.X + r.Width / 2, r.Y + r.Height / 3, 1, 1);
        Assert.IsTrue(px[1] > px[0] && px[1] > px[2], $"Lagoon's picture is not its green: b{px[0]} g{px[1]} r{px[2]}");
        Host.Screenshot("clips-gallery-" + theme);
    }

    [TestMethod] public void The_dark_gallery_shows_the_clips_by_day_with_their_pictures() => Look("dark");
    [TestMethod] public void The_light_gallery_shows_the_clips_by_day_with_their_pictures() => Look("light");

    [TestMethod]
    public void The_filters_show_only_their_kind_by_click_and_by_key()
    {
        AddUsual();
        using BarApp app = Launch("clips-filter");
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        Press(app, GalleryTitle, "clips.gal.video"); TitlesAre(app, "Harbor,Meadow,Canyon");
        Press(app, GalleryTitle, "clips.gal.image"); TitlesAre(app, "Lagoon");
        Press(app, GalleryTitle, "clips.gal.all"); TitlesAre(app, All);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_3); TitlesAre(app, "Lagoon");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_2); TitlesAre(app, "Harbor,Meadow,Canyon");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_1); TitlesAre(app, All);
        Counts(app, "4", "3", "1");
    }

    [TestMethod]
    public void A_clip_that_arrives_or_goes_shows_by_itself()
    {
        AddShot("Lagoon", DateTime.Now.AddSeconds(-50), Color.SeaGreen);
        using BarApp app = Launch("clips-live");
        OpenGallery(app);
        TitlesAre(app, "Lagoon", 15000);
        Counts(app, "1", "0", "1");
        string made = AddShot("Orchard", DateTime.Now, Color.IndianRed);
        TitlesAre(app, "Orchard,Lagoon", 15000);
        Counts(app, "2", "0", "2");
        File.Delete(made);
        TitlesAre(app, "Lagoon", 15000);
        Keyboard.Type(VirtualKeyShort.F5);
        Thread.Sleep(800);
        TitlesAre(app, "Lagoon");
        Assert.AreEqual("", G(app, "banner"));
    }

    [TestMethod]
    public void With_no_clips_each_filter_says_what_is_missing()
    {
        using BarApp app = Launch("clips-empty");
        OpenGallery(app);
        NameIs(app, GalleryTitle, "clips.gal.empty", s => s == "No clips yet", "\"No clips yet\"", 15000);
        Counts(app, "0", "0", "0");
        Host.Screenshot("clips-gallery-empty-dark");
        Press(app, GalleryTitle, "clips.gal.video");
        NameIs(app, GalleryTitle, "clips.gal.empty", s => s == "No videos yet", "\"No videos yet\"");
        Press(app, GalleryTitle, "clips.gal.image");
        NameIs(app, GalleryTitle, "clips.gal.empty", s => s == "No screenshots yet", "\"No screenshots yet\"");
    }

    [TestMethod]
    public void The_folder_button_asks_Windows_for_the_Captures_folder()
    {
        using BarApp app = Launch("clips-folder");
        OpenGallery(app);
        Press(app, GalleryTitle, "clips.gal.folder");
        Host.LogContains(() => AppLog.Of(app), "clips: would open the Captures folder (test: not opened)", "the folder button did nothing", 5000);
    }

    [TestMethod]
    public void The_arrow_keys_choose_a_clip_and_Enter_opens_it_and_Esc_comes_back_to_it()
    {
        AddUsual();
        using BarApp app = Launch("clips-keys");
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        void Opens(string title)
        {
            Keyboard.Type(VirtualKeyShort.ENTER);
            NameIs(app, GalleryTitle, "clips.gal.title", s => s == title, $"\"{title}\"");
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            Assert.IsTrue(Host.Until(() => !Shown(app, "back"), 5000), "Esc did not close the clip\n" + Tail(app));
        }
        Keyboard.Type(VirtualKeyShort.END); Opens("Canyon");
        Keyboard.Type(VirtualKeyShort.HOME); Opens("Harbor");
        Keyboard.Type(VirtualKeyShort.RIGHT); Opens("Lagoon");         // the focus came back to Harbor's card, so Right is Lagoon
        Keyboard.Type(VirtualKeyShort.LEFT); Opens("Harbor");
        Assert.AreNotEqual(IntPtr.Zero, Handle(app, GalleryTitle), "Esc in the list closed the gallery");
    }

    [TestMethod]
    public void The_window_buttons_work_and_a_second_ask_uses_the_same_window()
    {
        AddShot("Lagoon", DateTime.Now.AddSeconds(-50), Color.SeaGreen);
        using BarApp app = Launch("clips-win");
        OpenGallery(app);
        IntPtr h = Handle(app, GalleryTitle);
        Assert.AreEqual("Maximize", G(app, "max"));
        int before = At(app, GalleryTitle, "clips.gal").Width;
        Press(app, GalleryTitle, "clips.gal.max");
        NameIs(app, GalleryTitle, "clips.gal.max", s => s == "Restore", "\"Restore\"");
        Assert.IsTrue(Host.Until(() => At(app, GalleryTitle, "clips.gal").Width > before, 4000), $"maximizing left it {before} wide");
        Press(app, GalleryTitle, "clips.gal.max");
        NameIs(app, GalleryTitle, "clips.gal.max", s => s == "Maximize", "\"Maximize\"");
        Assert.IsTrue(Host.Until(() => Math.Abs(At(app, GalleryTitle, "clips.gal").Width - before) <= 2, 4000), "restoring did not bring its size back");

        Press(app, GalleryTitle, "clips.gal.min");
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() != h, 5000), "the minimized gallery is still in front");
        OpenGallery(app);
        Assert.AreEqual(h, Handle(app, GalleryTitle), "the second ask made a second window");
        Assert.AreEqual(1, Win32.WindowsOf(app.Proc.Id, GalleryTitle).Count(Win32.IsWindowVisible));
    }

    [TestMethod]
    public void Closing_it_leaves_nothing_behind_and_it_opens_again()
    {
        AddUsual();
        using BarApp app = Launch("clips-gone");
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        Assert.AreEqual("Close (Ctrl+W)", Tip(app, GalleryTitle, "clips.gal.close"));
        Press(app, GalleryTitle, "clips.gal.close");
        Gone(app, GalleryTitle, "its close button");
        Host.LogContains(() => AppLog.Of(app), "clips: the gallery closed (its window and page are gone)", "the engine was not told", 5000);
        Assert.AreEqual(0, Win32.WindowsOf(app.Proc.Id, GalleryTitle).Count(), "a hidden gallery window is left");
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_W);
        Gone(app, GalleryTitle, "Ctrl+W");
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        OpenClip(app, "Harbor");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_W);
        Gone(app, GalleryTitle, "Ctrl+W in an open clip");
        foreach (string t in new[] { "Harbor", "Lagoon", "Meadow", "Canyon" }) Assert.IsFalse(AppLog.Of(app).Contains(t), "a clip's name is in the log: " + t);
    }

    [TestMethod]
    public void Delete_in_the_list_moves_the_clip_to_the_bin_and_Ctrl_Z_brings_it_back()
    {
        AddUsual();
        using BarApp app = Launch("clips-listdel");
        OpenGallery(app);
        TitlesAre(app, All, 15000);
        Keyboard.Type(VirtualKeyShort.HOME); Keyboard.Type(VirtualKeyShort.RIGHT);
        Keyboard.Type(VirtualKeyShort.DELETE);
        ToastSays(app, "Moved “Lagoon” to the Recycle Bin.");
        TitlesAre(app, "Harbor,Meadow,Canyon");
        Assert.AreEqual(0, Directory.GetFiles(Folder, "Lagoon*").Length, "the file is still in the folder");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
        TitlesAre(app, All);
        Assert.AreEqual(1, Directory.GetFiles(Folder, "Lagoon*").Length, "the file did not come back");
    }
}
