using System.Drawing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>Every kind of row a Settings page can have, changed with the real mouse and keyboard on the made-up pages.
/// What each real page shows is proven in Mantle.Core.Tests; here it is what a person sees and presses.</summary>
[TestClass]
public class SettingsRowsTests
{
    [TestMethod]
    public void Switches_choices_sliders_and_fields_change_and_what_did_not_take_springs_back()
    {
        using var k = new SettingsRig("settings-rows", "light");
        k.Open();
        k.Kinds("rows");
        Host.Screenshot("settings-rows-1-light");

        k.Press("settings.row.ex.toggle");
        k.Turns("settings.row.ex.toggle", true, "a switch");
        k.Press("settings.row.ex.refuse");
        k.Says("ex.refuse", "the made-up device said no");
        k.Turns("settings.row.ex.refuse", false, "a refused switch");
        k.El("settings.why.ex.refuse");                                    // and in words on the screen
        Host.Screenshot("settings-refused-light");
        Assert.IsFalse(k.El("settings.row.ex.off").IsEnabled, "a switch this PC cannot use can be pressed");
        k.Says("ex.off", "No pen on this PC");
        // a shield before it is touched, on a switch as on a button, and in the words a screen reader says
        Assert.AreEqual("Hibernation, asks for administrator permission", k.Name("settings.row.ex.admin"));
        Assert.AreEqual("Hide the pointer while typing", k.Name("settings.row.ex.toggle"), "a plain switch says it asks for an administrator");
        k.Press("settings.row.ex.admin");                                  // a test run never prompts, and says so
        k.Says("ex.admin", "Test run: nothing was changed");
        k.Turns("settings.row.ex.admin", true, "a switch that needs an administrator");

        k.Press("settings.opt.ex.choice.right");
        k.Turns("settings.opt.ex.choice.right", true, "a choice");
        Assert.IsFalse(k.On("settings.opt.ex.choice.left"), "two of one choice are marked");
        k.Press("settings.opt.ex.choice.right");
        Thread.Sleep(400);
        Assert.IsTrue(k.On("settings.opt.ex.choice.right"), "pressing the chosen one took its mark away");

        k.Press("settings.row.ex.many");
        k.Press("settings.opt.ex.many.c");
        Assert.IsTrue(Host.Until(() => k.El("settings.row.ex.many").Properties.FullDescription.ValueOrDefault == "Plain, extra large", 4000), "the dropdown does not show what was chosen");
        k.Press("settings.row.ex.many");
        Host.Screenshot("settings-dropdown-light");
        k.Press("settings.row.ex.many");

        double Volume() => k.El("settings.row.ex.slider").Patterns.RangeValue.Pattern.Value.Value;
        Assert.AreEqual(40, Volume(), "the slider does not start where it was read");
        k.Press("settings.row.ex.slider");                                 // the middle of its track
        Assert.IsTrue(Host.Until(() => Volume() is > 45 and < 55, 4000), $"a press in the middle put it at {Volume()}");

        // fields: Enter saves, and so does the button that shows while it differs
        k.Front();
        k.Press("settings.row.ex.number");
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("12");
        k.Key(VirtualKeyShort.ENTER);
        k.Is(() => k.Typed("settings.row.ex.number"), "12", "a number");
        // typed and not sent, then + : it goes on from what was typed, not from what was there before
        k.Press("settings.row.ex.number");
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("20");
        k.Press("settings.more-of.ex.number");
        k.Is(() => k.Typed("settings.row.ex.number"), "21", "20 typed, then +");
        k.Press("settings.less.ex.number");
        k.Is(() => k.Typed("settings.row.ex.number"), "20", "then -");
        k.Press("settings.row.ex.text");
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("Another");
        k.Press("settings.save.ex.text");
        Assert.IsTrue(Host.Until(() => k.Try("settings.save.ex.text") is null or { IsOffscreen: true }, 4000), "Save is still there with nothing to save");
        k.Press("settings.row.ex.folder");                                 // a test run never opens Windows' dialog
        Assert.IsTrue(Host.Until(() => k.Name("settings.why.ex.folder").Contains("a test run never opens a folder dialog", StringComparison.Ordinal), 4000), $"the folder row says \"{k.Name("settings.why.ex.folder")}\"");
        Host.Screenshot("settings-rows-2-light");
        // how full something is: a bar under its words, said as a share of it
        var row = k.See("settings.used.ex.used");
        Assert.AreEqual("42% used", k.Name("settings.used.ex.used"));
        Assert.AreEqual(FlaUI.Core.Definitions.ControlType.ProgressBar, row.ControlType, "what the used bar is to a screen reader");
        Assert.IsTrue(row.BoundingRectangle is { Width: > 100, Height: >= 5 }, $"the used bar is {row.BoundingRectangle}");
        Host.Screenshot("settings-used-light");

        // what was changed is still so when the page is made again
        k.Press("settings.back", scroll: false);
        k.Heading("Test pages");
        k.Press("settings.page.kinds.rows");
        k.Heading("Every kind of row");
        k.Turns("settings.row.ex.toggle", true, "after leaving the page");
        k.Turns("settings.opt.ex.choice.right", true, "after leaving the page");
        k.Is(() => k.Typed("settings.row.ex.number"), "20", "after leaving the page");
        k.Is(() => k.Typed("settings.row.ex.text"), "Another", "after leaving the page");
    }

    [TestMethod]
    public void Buttons_ask_first_go_where_they_say_and_a_try_out_can_be_kept_or_put_back()
    {
        using var k = new SettingsRig("settings-buttons", "dark");
        k.Open();
        k.Kinds("rows");
        k.Press("settings.row.ex.button");
        Assert.IsTrue(Host.Until(() => k.Name("settings.row.ex.button").Contains("Yes, reset", StringComparison.Ordinal), 4000), "it did not ask first");
        k.Says("ex.button", "It cannot be undone");
        Host.Screenshot("settings-confirm-dark");
        k.Press("settings.row.ex.button");
        k.Says("ex.button", "1");
        Assert.IsFalse(k.Name("settings.row.ex.button").Contains("Yes, reset", StringComparison.Ordinal), "it is still asking");

        k.Press("settings.row.ex.windows");                                // a page of Windows Settings: nothing opens in a test run
        k.Says("ex.windows", "test run");

        Assert.IsNull(k.Try("settings.keep.ex.keep"), "Keep is there with nothing to keep");
        k.Press("settings.row.ex.start");
        k.El("settings.keep.ex.keep");
        Host.Screenshot("settings-keep-dark");
        k.Press("settings.back.ex.keep");
        Assert.IsTrue(Host.Until(() => k.Try("settings.keep.ex.keep") == null, 5000), "Put back left the question there");
        k.Press("settings.row.ex.start");
        k.Press("settings.keep.ex.keep");
        Assert.IsTrue(Host.Until(() => k.Try("settings.keep.ex.keep") == null, 5000), "Keep left the question there");
        k.Press("settings.row.ex.start");
        k.El("settings.keep.ex.keep");
        Assert.IsTrue(Host.Until(() => k.Try("settings.keep.ex.keep") == null, 26000), "the 20 seconds ran out and the question is still there");
    }

    [TestMethod]
    public void Mantle_s_own_switches_and_options_are_saved_as_Electron_saves_them()
    {
        using var k = new SettingsRig("settings-saved", "dark");
        k.Open();
        k.Kinds("rows");
        k.Press("settings.row.ex.feature");
        k.Is(() => k.Switch("run"), "false", "Run off, in features.json");
        k.Press("settings.row.ex.feature");
        k.Is(() => k.Switch("run"), "true", "Run on again");
        k.Press("settings.opt.ex.shotmode.window");
        k.Is(() => k.Saved("screenshot", "mode"), "\"window\"", "Start in");
        k.Press("settings.row.ex.shotsave");
        k.Is(() => k.Saved("screenshot", "autoSave"), "true", "Also save every screenshot");
        k.Press("settings.opt.ex.fps.60");                                 // it starts at 30
        k.Is(() => k.Saved("screenrec", "fps"), "60", "Frame rate, a number in the file");
        k.Press("settings.opt.ex.fps.30");
        k.Is(() => k.Saved("screenrec", "fps"), "30", "Frame rate, a number in the file");
        Host.Screenshot("settings-rows-3-dark");
    }

    [TestMethod]
    public void Lists_pictures_fonts_and_the_display_map_answer_the_mouse()
    {
        using var k = new SettingsRig("settings-pictures", "dark");
        k.Open();
        k.Kinds("pictures");
        Host.Screenshot("settings-pictures-1-dark");

        // a list: an action that asks first, then the item is gone
        k.Press("settings.item.ex.list.d1.remove");
        Assert.IsNotNull(k.Try("settings.item.ex.list.d1"), "the first press already removed it");
        k.Press("settings.item.ex.list.d1.remove");
        Assert.IsTrue(Host.Until(() => k.Try("settings.item.ex.list.d1") == null, 5000), "the item is still there:\n" + k.Tail());
        k.El("settings.item.ex.list.d2");

        // an item that opens its own rows: a wrong key says why, the right one connects
        k.Press("settings.item.ex.nets.n1.open");
        k.Front();
        k.Press("settings.row.ex.password");
        Keyboard.Type("wrong");
        k.Press("settings.row.ex.join");
        k.Says("ex.join", "the password is wrong");
        Host.Screenshot("settings-network-dark");
        k.Press("settings.row.ex.password");
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("example-key");
        k.Press("settings.row.ex.join");
        Assert.IsTrue(Host.Until(() => !k.Status("ex.join").Contains("wrong", StringComparison.Ordinal), 5000), "the right key is still called wrong");
        Assert.IsFalse(k.Log.Contains("example-key", StringComparison.Ordinal), "the log holds the password");

        // a screen dragged from beside the other to under it
        k.See("settings.screen.ex.map.b");
        var a = k.El("settings.screen.ex.map.a").BoundingRectangle;
        var b = k.El("settings.screen.ex.map.b").BoundingRectangle;
        Assert.IsTrue(b.Left >= a.Right - 2, $"the screens do not start side by side: {a} and {b}");
        ShotApp.MoveTo(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        Mouse.Down(MouseButton.Left);
        ShotApp.MoveTo(new Point(a.Left + a.Width / 2, a.Bottom + b.Height / 2), 14);
        Thread.Sleep(150);
        Mouse.Up(MouseButton.Left);
        Assert.IsTrue(Host.Until(() => k.El("settings.screen.ex.map.b").BoundingRectangle.Top >= k.El("settings.screen.ex.map.a").BoundingRectangle.Bottom - 3, 5000), "the screen did not stay where it was dropped:\n" + k.Tail());
        Host.Screenshot("settings-map-dark");

        // wallpapers and themes: a press chooses; one that is not on this PC says so
        k.Press("settings.tile.ex.walls.lake");
        k.Turns("settings.tile.ex.walls.lake", true, "a wallpaper");
        Assert.IsFalse(k.On("settings.tile.ex.walls.dunes"), "two wallpapers are marked");
        // the keyboard: End and Home go to the last and the first picture, not to the page's ends
        k.Key(VirtualKeyShort.END);
        k.Focused("settings.tile.ex.walls.tower", "End in the gallery");
        k.Key(VirtualKeyShort.HOME);
        k.Focused("settings.tile.ex.walls.dunes", "Home in the gallery");
        k.Press("settings.chip.ex.walls.City");
        Assert.IsTrue(Host.Until(() => k.Try("settings.tile.ex.walls.lake") == null, 4000), "City still shows a Nature picture");
        k.El("settings.tile.ex.walls.tower");
        k.Press("settings.chip.ex.walls.All");
        k.El("settings.tile.ex.walls.lake");
        k.Press("settings.shuffle.ex.walls");
        k.Turns("settings.tile.ex.walls.dunes", true, "Shuffle");
        k.Press("settings.tile.ex.themes.night");
        k.Turns("settings.tile.ex.themes.night", true, "a theme");
        Host.Screenshot("settings-pictures-2-dark");

        k.See("settings.font.Georgia");
        k.See("settings.row.ex.mixer.player_exe");
        Host.Screenshot("settings-pictures-3-dark");
    }

    /// Home is a real page: its cards are on no made-up one. Nothing opened it once, and it stood empty with a reason in the log.
    [TestMethod]
    public void Home_shows_its_six_cards_side_by_side_and_each_opens_its_page()
    {
        using var k = new SettingsRig("settings-home", "light");
        k.Open();
        k.Press("settings.side.home");
        k.Heading("Home");
        k.El("settings.row.home.tiles", 8000);
        for (int i = 0; i < 6; i++) Assert.IsTrue(k.Name("settings.tile.home.tiles." + i).Length > 0, $"card {i} has no words");
        Assert.IsNull(k.Try("settings.tile.home.tiles.6"), "a seventh card");
        Assert.IsFalse(k.Log.Contains("could not be drawn", StringComparison.Ordinal), k.Tail());
        Host.Screenshot("settings-home-light");
        var (a, b) = (k.El("settings.tile.home.tiles.0").BoundingRectangle, k.El("settings.tile.home.tiles.1").BoundingRectangle);
        Assert.IsTrue(b.Left >= a.Right || b.Top >= a.Bottom, $"two cards lie on each other: {a} and {b}");
        k.El("settings.tile.home.tiles.0").Focus();
        k.Focused("settings.tile.home.tiles.0", "the first card");
        k.Key(VirtualKeyShort.RIGHT);
        k.Focused("settings.tile.home.tiles.1", "Right in the cards");
        k.Press("settings.tile.home.tiles.0");
        k.Heading("Sound");
    }

    [TestMethod]
    public void A_read_that_fails_says_why_and_Try_again_brings_it_back()
    {
        using var k = new SettingsRig("settings-late", "light");
        k.Open();
        k.Kinds("late");
        k.Says("ex.late", "the made-up battery is asleep");
        k.El("settings.retry");
        Host.Screenshot("settings-retry-light");
        for (int i = 0; i < 4 && k.Try("settings.retry") is { IsOffscreen: false }; i++) { k.Press("settings.retry"); Thread.Sleep(900); }
        Assert.IsTrue(Host.Until(() => k.Try("settings.retry") is null or { IsOffscreen: true }, 4000), "Try again is still there:\n" + k.Tail());
        Assert.IsFalse(k.Status("ex.late").Contains("asleep", StringComparison.Ordinal), "the reason stayed after the read came back");
    }
}
