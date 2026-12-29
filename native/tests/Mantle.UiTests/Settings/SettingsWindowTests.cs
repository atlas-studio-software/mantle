using System.Drawing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>The Settings window itself: opened, sized, moved about in, searched, closed and opened again.</summary>
[TestClass]
public class SettingsWindowTests
{
    [TestMethod]
    public void Win_I_opens_it_at_Home_with_its_frame_and_Close_destroys_it()
    {
        using var k = new SettingsRig("settings-window", "dark");
        Assert.IsFalse(k.Up, "a Settings window is there before anyone asked");
        k.Open();
        k.Heading("Home");
        RowsCame(1);
        foreach (var id in new[] { "settings.island", "settings.title", "settings.find", "settings.min", "settings.close", "settings.back", "settings.side.mantle", "settings.side.kinds" }) k.El(id);
        Assert.IsTrue(k.On("settings.side.home"), "Home is not the marked section");
        Assert.IsFalse(k.El("settings.back").IsEnabled, "Back is on with nowhere to go back to");

        // 1040 x 700 where it fits, in the middle of what the bar leaves
        var r = k.Bounds;
        var m = Win32.MonitorRect(k.Hwnd);
        double s = k.Scale;
        Assert.IsTrue(r.Width <= 1040 * s + 2 && r.Width >= 760 * s - 2 && r.Height <= 700 * s + 2 && r.Height >= 520 * s - 2, $"the window is {r} at {s}");
        Assert.IsTrue(Math.Abs((r.Left + r.Right) / 2 - (m.Left + m.Right) / 2) <= 3, $"not centred: {r} on {m.Left}-{m.Right}");
        Host.Screenshot("settings-home-dark");

        // no smaller than its smallest
        k.Size(400, 300);
        Assert.IsTrue(Host.Until(() => k.Bounds.Width >= 760 * s - 2 && k.Bounds.Height >= 520 * s - 2, 4000), $"it could be made {k.Bounds} at {s}");
        k.Kinds("rows");
        var page = k.El("settings.page").BoundingRectangle;
        foreach (var id in new[] { "settings.row.ex.toggle", "settings.row.ex.choice", "settings.row.ex.slider", "settings.row.ex.text", "settings.row.ex.folder" })
        {
            var b = k.See(id).BoundingRectangle;
            Assert.IsTrue(b.Left >= page.Left && b.Right <= page.Right + 1, $"{id} at {b} runs out of the page {page} in the smallest window");
        }
        Host.Screenshot("settings-narrow-dark");

        k.Press("settings.close", scroll: false);
        Assert.IsTrue(Host.Until(() => !Win32.IsWindow(k.Hwnd), 6000), "Close left its window behind:\n" + k.Tail());
        Host.LogContains(() => k.Log, "settings: destroyed", "Close");
        var was = k.Hwnd;
        k.Open();                                                          // from nothing again
        Assert.AreNotEqual(was, k.Hwnd);
        k.Heading("Home");
        RowsCame(2);

        // the size it was left at comes back; Win+I on the window in front closes it
        Assert.IsTrue(Math.Abs(k.Bounds.Width - 760 * s) <= 4, $"it was left {760 * s} wide and came back {k.Bounds.Width}");
        k.Front();
        k.WinI();
        Assert.IsTrue(Host.Until(() => !k.Up, 6000), "Win+I on the window in front did not close it:\n" + k.Tail());
        Assert.IsFalse(k.App.Proc.HasExited, "closing Settings took Mantle with it");

        // NOTE-907: the open's own line has a time for its first rows (it said "rows not drawn" while Settings had no sections)
        void RowsCame(int opens)
            => Assert.IsTrue(Host.Until(() => System.Text.RegularExpressions.Regex.Matches(k.Log, @"settings: opened \(.*, interactive \d+ ms").Count == opens, 5000),
                $"open {opens} has no time for its first rows:\n{k.Tail()}");
    }

    [TestMethod]
    public void The_sidebar_the_page_list_the_title_and_Back_lead_where_they_say()
    {
        using var k = new SettingsRig("settings-nav", "light");
        k.Open();
        k.Press("settings.side.kinds");
        k.Heading("Test pages");
        Assert.IsTrue(k.On("settings.side.kinds") && !k.On("settings.side.home"), "the section pressed is not the marked one");
        foreach (var p in new[] { "rows", "pictures", "late", "broken" }) k.El("settings.page.kinds." + p);
        Host.Screenshot("settings-section-light");

        // one page that could not be made: it says so, and the window and the other pages stand
        k.Press("settings.page.kinds.broken");
        Assert.IsTrue(Host.Until(() => k.Name("settings.down").Contains("is down", StringComparison.Ordinal), 5000), "a broken page says nothing:\n" + k.Tail());
        Host.Screenshot("settings-down-light");
        k.Press("settings.back", scroll: false);
        k.Heading("Test pages");

        // a link to a row: its page, scrolled to it, then the way back by each of its keys and buttons
        k.Press("settings.page.kinds.rows");
        k.Heading("Every kind of row");
        k.Press("settings.row.ex.go");
        k.Heading("Pictures and lists");
        var page = k.El("settings.page").BoundingRectangle;
        Assert.IsTrue(Host.Until(() => k.El("settings.fonts.ex.fonts").BoundingRectangle is { IsEmpty: false } f && f.Top < page.Bottom && f.Bottom > page.Top, 5000), "the link did not scroll to its row");
        k.Front();
        k.Chord(VirtualKeyShort.ALT, VirtualKeyShort.LEFT);
        k.Heading("Every kind of row");
        Assert.IsTrue(Host.Until(() => k.El("settings.row.ex.go").BoundingRectangle is { IsEmpty: false } g && g.Bottom <= page.Bottom && g.Top >= page.Top, 5000), "Back did not put the page where it was scrolled to");
        k.Chord(VirtualKeyShort.ALT, VirtualKeyShort.RIGHT);
        k.Heading("Pictures and lists");
        k.Press("settings.crumb.0", scroll: false);
        k.Heading("Test pages");

        // Mantle's own pages, unchanged beside the made-up ones
        k.Press("settings.side.mantle");
        Assert.IsTrue(Host.Until(() => k.On("settings.side.mantle"), 4000));
        Host.Screenshot("settings-mantle-light");
        k.Press("settings.side.home");
        k.Heading("Home");
    }

    [TestMethod]
    public void The_search_field_finds_a_row_and_goes_to_it()
    {
        using var k = new SettingsRig("settings-search", "dark");
        k.Open();
        k.Front();
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_F);
        k.Focused("settings.find", "Ctrl+F");
        Keyboard.Type("hide the pointer");
        k.El("settings.found.ex.toggle");
        k.El("settings.list");
        Host.Screenshot("settings-search-dark");
        k.Key(VirtualKeyShort.ENTER);                                      // the first one
        k.Heading("Every kind of row");
        k.El("settings.row.ex.toggle");

        // by the word a person has for it, with the mouse
        k.Press("settings.find", scroll: false);
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("cursor");
        k.Press("settings.found.ex.toggle");
        k.Heading("Every kind of row");

        // nothing found is said, and Clear and Esc take it away
        k.Press("settings.find", scroll: false);
        k.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("qzxqzx");
        k.El("settings.nomatch");
        Host.Screenshot("settings-nomatch-dark");
        k.Press("settings.nomatch.clear");
        k.Is(() => k.Typed("settings.find"), "", "Clear");
        k.Press("settings.find", scroll: false);
        Keyboard.Type("vol");
        k.Is(() => k.Typed("settings.find"), "vol", "typing in the field");
        k.Key(VirtualKeyShort.ESCAPE);
        k.Is(() => k.Typed("settings.find"), "", "Esc in the field");
        Assert.IsTrue(k.Up, "Esc closed the window");

        // just typing finds: from the sidebar, the first letter is not lost
        k.Press("settings.side.home");
        Keyboard.Type("volume");
        k.Is(() => k.Typed("settings.find"), "volume", "typing with the focus in the sidebar");
        k.El("settings.found.ex.slider");
    }

    [TestMethod]
    public void The_keyboard_alone_goes_through_the_sidebar_and_a_page_and_changes_things()
    {
        using var k = new SettingsRig("settings-keys", "light");
        k.Open();
        k.Front();
        k.Press("settings.side.home");
        k.Key(VirtualKeyShort.END);
        var last = "settings.side.kinds";
        k.Focused(last, "End in the sidebar");
        k.Key(VirtualKeyShort.ENTER);
        k.Heading("Test pages");
        k.Key(VirtualKeyShort.RIGHT);
        k.Focused("settings.page.kinds.rows", "Right out of the sidebar");
        Host.Screenshot("settings-focus-light");
        k.Key(VirtualKeyShort.ENTER);
        k.Heading("Every kind of row");

        // rows by Up and Down; Space and Enter switch; a held Enter is one press
        k.Key(VirtualKeyShort.HOME);
        k.Focused("settings.row.ex.toggle", "Home on a page");
        k.Key(VirtualKeyShort.SPACE);
        k.Turns("settings.row.ex.toggle", true, "Space");
        for (int i = 0; i < 4; i++) { Keyboard.Press(VirtualKeyShort.ENTER); Thread.Sleep(60); }
        Keyboard.Release(VirtualKeyShort.ENTER);
        Thread.Sleep(500);
        Assert.IsFalse(k.On("settings.row.ex.toggle"), "a held Enter did not switch it off exactly once:\n" + k.Tail());
        k.Key(VirtualKeyShort.DOWN);
        k.Focused("settings.row.ex.refuse", "Down");
        k.Key(VirtualKeyShort.UP);
        k.Focused("settings.row.ex.toggle", "Up");

        // a choice: Right goes along it, Space takes it
        k.Press("settings.opt.ex.choice.left");
        k.Key(VirtualKeyShort.RIGHT);
        k.Key(VirtualKeyShort.SPACE);
        k.Turns("settings.opt.ex.choice.right", true, "Right then Space");

        // a dropdown: Enter opens it on what is chosen, a letter jumps, Enter takes, Esc only closes the list
        k.Press("settings.row.ex.many");
        k.Focused("settings.opt.ex.many.a", "an open dropdown");
        Keyboard.Type("i");
        k.Focused("settings.opt.ex.many.d", "the letter I");
        Assert.AreEqual("", k.Typed("settings.find"), "a letter in an open dropdown went to the search field");
        k.Key(VirtualKeyShort.ENTER);
        Assert.IsTrue(Host.Until(() => k.El("settings.row.ex.many").Properties.FullDescription.ValueOrDefault == "Inverted", 4000), "the choice taken with Enter is not shown");
        k.Key(VirtualKeyShort.ENTER);
        k.El("settings.options.ex.many");
        k.Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => k.Try("settings.options.ex.many") is null or { IsOffscreen: true }, 3000), "Esc left the list open");
        Assert.IsTrue(k.Up, "Esc in a dropdown closed the window");
    }

    [TestMethod]
    public void A_part_that_cannot_be_drawn_says_so_leaves_the_rest_and_Try_again_draws_it()
    {
        const string part = "The links under the page";
        using var k = new SettingsRig("settings-drawfail", "dark", env: new Dictionary<string, string> { ["MANTLE_TEST_SETTINGS_DRAWFAIL"] = part });
        k.Open();                                                          // the sidebar is there all the same
        k.Heading("Home");
        k.El("settings.broken");
        Assert.AreEqual(part + " could not be shown: a made-up fault", k.Name("settings.broken"));
        Assert.IsNull(k.Try("settings.more.0"), "the part that failed is there after all");
        StringAssert.Contains(k.Log, part + " could not be drawn: ", k.Tail());
        Host.Screenshot("settings-drawfail-dark");
        k.Press("settings.broken.again", scroll: false);
        k.El("settings.more.0");
        Assert.IsTrue(Host.Until(() => k.Try("settings.broken") == null, 3000), "the line stays after the part was drawn\n" + k.Tail());
    }

    [TestMethod]
    public void A_double_click_on_the_header_fills_the_work_area_and_puts_it_back()
    {
        using var k = new SettingsRig("settings-max", "dark");
        k.Open();
        k.Front();
        var was = k.Bounds;
        var t = k.El("settings.title").BoundingRectangle;
        var p = new Point(t.Left + t.Width / 2, t.Top + t.Height / 2);
        ShotApp.MoveTo(p);
        Mouse.DoubleClick(p);
        Assert.IsTrue(Host.Until(() => k.Bounds.Width > was.Width || k.Bounds.Height > was.Height, 5000), $"still {k.Bounds}:\n" + k.Tail());
        Thread.Sleep(600);
        Host.Screenshot("settings-max-dark");
        t = k.El("settings.title").BoundingRectangle;
        p = new Point(t.Left + t.Width / 2, t.Top + t.Height / 2);
        ShotApp.MoveTo(p);
        Mouse.DoubleClick(p);
        Assert.IsTrue(Host.Until(() => Math.Abs(k.Bounds.Width - was.Width) <= 2 && Math.Abs(k.Bounds.Left - was.Left) <= 2, 5000), $"it was {was} and came back {k.Bounds}");
        k.Press("settings.min", scroll: false);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(k.Hwnd) || !Win32.IsWindowVisible(k.Hwnd), 5000), "Minimise did nothing");
        k.WinI();                                                          // minimised is not "in front": it comes back
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(k.Hwnd) && !Win32.IsIconic(k.Hwnd), 8000), "Win+I did not bring the minimised window back:\n" + k.Tail());
    }

    [TestMethod]
    public void About_says_what_the_window_is_made_of_and_why_when_it_is_solid()
    {
        // SETM-154: a cloud PC may have no wallpaper picture, so both endings are right, each in its own words
        using var k = new SettingsRig("settings-about", "light");
        k.Open();
        k.Press("settings.side.about");
        k.Heading("About Mantle");
        k.See("settings.group.about.glass");
        string Says() => k.Name("settings.group.about.glass");
        Assert.IsTrue(Host.Until(() => Says() is "Wallpaper glass window" or "Solid window (no wallpaper picture)", 10000), $"the row says \"{Says()}\"\n{k.Tail()}");
        if (Says().StartsWith("Solid", StringComparison.Ordinal))
            Assert.IsTrue(Host.Until(() => k.Status("about.glass").Length > 0, 3000), "a solid window gives no reason");
        Assert.IsFalse(k.Status("about.glass").Contains(":\\", StringComparison.Ordinal), "the reason has a path in it: " + k.Status("about.glass"));
        Host.Screenshot("settings-about-light");
    }
}
