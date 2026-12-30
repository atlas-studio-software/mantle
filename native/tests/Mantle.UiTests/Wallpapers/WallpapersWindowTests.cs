using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>The Wallpapers window with a mouse and a keyboard (docs/lanes/wallpapers-window.md): its grid, a card's details and settings,
/// adding, removing and Undo, and the window itself. Made-up pictures only, in a --test Mantle.</summary>
[TestClass]
public class WallpapersWindowTests
{
    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void It_opens_with_its_pictures_and_closes_from_its_button_and_with_Esc(string theme)
    {
        using var r = new WallsWindow("open-" + theme, theme, items: WallsWindow.Pictures(8));
        r.Until(() => r.Cards().Count == 8, "eight pictures are not eight cards");
        foreach (var id in new[] { "walls.side", "walls.tab.library", "walls.tab.builtin", "walls.add", "walls.minimise", "walls.maximise", "walls.close", "walls.set" })
            Assert.IsTrue(r.Has(id), "no " + id + "; ids: " + string.Join(", ", r.Ids()));
        Assert.AreEqual("Made up p1", r.Text("walls.name"), "it opens on its first card, and the side is about that one");
        Assert.IsFalse(r.Has("walls.hint"), "the side says to pick a wallpaper although one is picked");
        for (int i = 0; i < 8; i += 3)
        {
            var c = r.Cards()[i].BoundingRectangle;
            int n = int.Parse(WallsWindow.Called(r.Cards()[i])["Made up p".Length..]) - 1;
            Walls.Sees(new Rectangle(c.X + c.Width / 2 - 4, c.Y + c.Height * 45 / 100, 8, 8), WallsWindow.Far(n), "card " + i + " does not show its picture");
        }
        r.Shot("open-" + theme);

        r.ClickCard("Made up p3");
        r.Until(() => r.Text("walls.name") == "Made up p3", "a click did not open the card");
        r.Shot("details-" + theme);

        r.Click("walls.maximise");
        r.Until(() => r.Text("walls.maximise") == "Restore", "the window did not grow");
        r.Click("walls.maximise");
        r.Until(() => r.Text("walls.maximise") != "Restore", "the window did not go back");
        r.Click("walls.close");
        Assert.IsTrue(Host.Until(() => !r.IsUp(), 5000), "the window stayed after its close button");
        r.Open();                                                             // and it comes back
        r.ClickCard("Made up p2");
        r.Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => !r.IsUp(), 5000), "Esc did not close the window");
    }

    [TestMethod]
    public void The_head_moves_the_window_its_buttons_do_not_and_Minimise_puts_it_away()
    {
        using var r = new WallsWindow("head", items: WallsWindow.Pictures(2));
        Assert.AreEqual(WallsWindow.Title, r.Win.Name);
        Assert.IsTrue(r.El("walls.island").BoundingRectangle.Top - r.Win.BoundingRectangle.Top < 10, "Windows' own title bar is above it");
        int pct = FrameProbe.PrimaryScale();
        void Drag(Point from)
        {
            FilesRun.MoveTo(from);
            Mouse.Down(MouseButton.Left);
            try { Thread.Sleep(80); FilesRun.MoveTo(new Point(from.X + 60, from.Y + 40), 20); }
            finally { Mouse.Up(MouseButton.Left); }
            Wait.UntilInputIsProcessed();
        }
        var was = r.Win.BoundingRectangle;
        Drag(new Point(was.X + was.Width / 3, was.Y + 26 * pct / 100));       // the middle of its 52 px head
        r.Until(() => Math.Abs(r.Win.BoundingRectangle.X - was.X - 60) <= 6 && Math.Abs(r.Win.BoundingRectangle.Y - was.Y - 40) <= 6, "the head did not move the window with the mouse");
        was = r.Win.BoundingRectangle;
        var b = r.El("walls.add").BoundingRectangle;
        Drag(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
        Thread.Sleep(300);
        Assert.AreEqual(was, r.Win.BoundingRectangle, "a button in the head moved the window");
        r.Click("walls.minimise");
        var state = r.Win.Patterns.Window.Pattern.WindowVisualState;
        r.Until(() => state.Value == FlaUI.Core.Definitions.WindowVisualState.Minimized, "Minimise did not put it away");
        r.Open();
        r.Until(() => state.Value == FlaUI.Core.Definitions.WindowVisualState.Normal && r.Win.BoundingRectangle == was, "opening it again did not bring it back to its place");
    }

    [TestMethod]
    public void A_picture_goes_on_the_desktop_from_its_button_and_with_a_double_click()
    {
        using var r = new WallsWindow("set", items: WallsWindow.Pictures(4));
        r.ClickCard("Made up p1");
        r.Until(() => r.Text("walls.name") == "Made up p1" && r.Text("walls.set") == "Set as wallpaper", "the details do not offer to set it");
        Assert.IsNull(r.Selected, "one click alone already changed the desktop");
        r.Click("walls.set");
        r.Until(() => r.Selected == "p1" && WallsWindow.OnDesktop(r.Card("Made up p1")) && r.Text("walls.set") == "On your desktop", "the button did not put it on the desktop", 15000);
        r.Click("walls.pause");
        r.Until(() => r.Text("walls.pause").StartsWith("Play"), "Pause did not become Play");
        r.Click("walls.pause");
        r.Until(() => r.Text("walls.pause").StartsWith("Pause"), "Play did not become Pause");

        r.DoubleClickCard("Made up p2");
        r.Until(() => r.Selected == "p2" && WallsWindow.OnDesktop(r.Card("Made up p2")), "a double click did not put it on the desktop", 15000);
        Assert.IsFalse(WallsWindow.OnDesktop(r.Card("Made up p1")), "two cards say they are on the desktop");

        r.ClickCard("Made up p2");
        r.Key(VirtualKeyShort.RIGHT);
        r.Until(() => r.Text("walls.name") == "Made up p3", "the right arrow did not go to the next card");
        r.Key(VirtualKeyShort.RETURN);
        r.Until(() => r.Selected == "p3", "Enter did not put it on the desktop", 15000);
        r.Shot("set");
    }

    const string Settings = """
        {
          "speed": { "type": "slider", "text": "Speed", "value": 20, "min": 0, "max": 100, "step": 1 },
          "stars": { "type": "checkbox", "text": "Show the stars", "value": true },
          "tint": { "type": "color", "text": "Tint", "value": "#6096BA" },
          "mood": { "type": "dropdown", "text": "Mood", "value": 0, "items": ["Morning", "Evening", "Night"] },
          "words": { "type": "textbox", "text": "Greeting", "value": "Hello" }
        }
        """;

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void A_wallpapers_settings_change_with_the_mouse_and_are_kept(string theme)
    {
        var items = WallsWindow.Pictures(2).Append(("web", "web", "index.html", Encoding.UTF8.GetBytes("<!doctype html><title>made up</title>"))).ToArray();
        using var r = new WallsWindow("settings-" + theme, theme, before: w => File.WriteAllText(Path.Combine(w.Library, "web", "LivelyProperties.json"), Settings), items: items);
        r.ClickCard("Made up web");
        r.Until(() => r.Has("walls.field.0") && r.Text("walls.field.0.value") == "20", "its slider did not come with its value");
        r.Shot("settings-" + theme);

        r.Drag("walls.field.0", .8);
        r.Until(() => int.TryParse(r.Text("walls.field.0.value"), out int n) && n is > 70 and < 90, "the number beside the slider did not follow the drag");
        int now = int.Parse(r.Text("walls.field.0.value"));
        r.Until(() => (double?)r.Item("web")?["values"]?["speed"] == now, "what the slider was left on was not kept");
        r.Click("walls.field.1");
        r.Until(() => (bool?)r.Item("web")?["values"]?["stars"] == false, "the switch was not kept");
        r.Click("walls.field.3");
        r.Until(() => r.Has("walls.list.2"), "the list did not open");
        r.Shot("list-" + theme);
        r.Click("walls.list.2");
        r.Until(() => (double?)r.Item("web")?["values"]?["mood"] == 2 && !r.Has("walls.list"), "the choice from the list was not kept");

        r.ClickCard("Made up p1");
        r.Until(() => r.Text("walls.name") == "Made up p1", "the other card did not open");
        r.ClickCard("Made up web");
        r.Until(() => r.Text("walls.field.0.value") == now.ToString(), "the slider forgot its value");
        r.Click("walls.reset");
        r.Until(() => r.Text("walls.field.0.value") == "20" && ((double?)r.Item("web")?["values"]?["speed"] ?? 20) == 20, "Reset did not bring its own values back");
    }

    [TestMethod]
    public void Remove_takes_a_card_away_and_Undo_brings_it_back()
    {
        using var r = new WallsWindow("remove", items: WallsWindow.Pictures(5));
        r.ClickCard("Made up p2");
        r.Until(() => r.Text("walls.name") == "Made up p2", "the card did not open");
        r.Click("walls.remove");
        r.Until(() => r.Card("Made up p2") == null && r.Cards().Count == 4 && r.Has("walls.undo"), "Remove did not take the card away and offer Undo");
        StringAssert.Contains(r.Text("walls.news"), "Made up p2");
        r.Shot("removed");
        r.Click("walls.undo");
        r.Until(() => r.Card("Made up p2") != null && r.Cards().Count == 5 && !r.Has("walls.undo"), "Undo did not bring it back");
        Assert.IsTrue(File.Exists(Path.Combine(r.Up.Library, "p2", "p2.png")), "the card is back without its file");

        r.ClickCard("Made up p4");
        r.Key(VirtualKeyShort.DELETE);
        r.Until(() => r.Card("Made up p4") == null && r.Has("walls.undo"), "Delete did not remove the card the keys are on");
        r.Click("walls.news.close");
        r.Until(() => !r.Has("walls.undo"), "the notice did not close");
        Assert.IsNull(r.Card("Made up p4"), "closing the notice brought the card back");
    }

    [TestMethod]
    public void Add_brings_a_picture_in_and_says_why_another_file_was_not()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-walls-add-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string good = Path.Combine(dir, "made-up hills.png"), bad = Path.Combine(dir, "made-up words.txt");
            File.WriteAllBytes(good, WallsWindow.Scene(5));
            File.WriteAllText(bad, "not a picture");
            using var r = new WallsWindow("add", env: new Dictionary<string, string> { ["MANTLE_TEST_WALLS_FILES"] = good + "|" + bad }, items: WallsWindow.Pictures(2));
            r.Click("walls.add");
            r.Until(() => r.Cards().Count == 3, "the picture did not come in", 20000);
            Assert.AreEqual(3, r.Library["items"]!.AsArray().Count);
            r.Until(() => r.Text("walls.news").Contains("made-up words"), "nothing says why the other file was not added");
            Assert.IsTrue(File.Exists(good), "adding moved his file instead of copying it");
            r.Shot("added");
            foreach (string line in r.Up.Log.Split('\n')) Assert.IsFalse(line.Contains("made-up hills") || line.Contains("made-up words"), "a file's name is in the log: " + line);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// One window for the wide layout, for a list that changes under the keyboard, and for the folder button.
    [TestMethod]
    public void The_wide_window_holds_its_places_and_a_folder_with_a_page_comes_in()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-walls-folder-" + Guid.NewGuid().ToString("N")[..8]), page = Path.Combine(dir, "Made up page");
        Directory.CreateDirectory(page);
        try
        {
            File.WriteAllText(Path.Combine(page, "index.html"), "<!doctype html><title>x</title><body style='background:#246'></body>");
            File.WriteAllBytes(Path.Combine(page, "thumb.png"), WallsWindow.Scene(5));
            using var r = new WallsWindow("folder", env: new Dictionary<string, string> { ["MANTLE_TEST_WALLS_FOLDER"] = page }, items: WallsWindow.Pictures(8));
            double pct = FrameProbe.PrimaryScale() / 100.0;
            r.ClickCard("Made up p2");
            var (side, grid) = (r.El("walls.side").BoundingRectangle, r.El("walls.grid").BoundingRectangle);
            Assert.IsTrue(side.Left >= grid.Right - 2 && Math.Abs(side.Width - 340 * pct) <= 40 * pct, $"the details are {side.Width / pct:0} wide, not about 340");
            Assert.IsTrue(r.Cards().Min(c => c.BoundingRectangle.Width) >= 196 * pct - 2, "a card is narrower than 196");
            Assert.IsTrue(r.El("walls.name").BoundingRectangle.Top - side.Top > 150 * pct, "there is no large picture over the title");
            Assert.AreEqual("Made up p2", r.Text("walls.name"));
            Assert.AreEqual(80052, Convert.ToInt32(r.El("walls.name").Properties.HeadingLevel.Value), "the title is not a heading");
            r.Shot("wide");
            // Something else changes the list: the cards stay the same cards, with the keyboard where it was.
            r.Up.Do("set p3");
            r.Until(() => r.Card("Made up p3") is { } c && WallsWindow.OnDesktop(c), "the card does not say it is on the desktop");
            Assert.IsTrue(r.Card("Made up p2")!.Properties.HasKeyboardFocus.Value, "the change took the keyboard from the card");
            r.Click("walls.addFolder");
            r.Until(() => r.Cards().Count == 9, "the folder did not come in", 20000);
            Assert.AreEqual("web", (string?)r.Library["items"]![8]!["type"]);
            Assert.IsTrue(File.Exists(Path.Combine(page, "index.html")), "adding moved his folder instead of copying it");
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void An_empty_library_says_so_and_leads_to_the_built_in_photos()
    {
        using var r = new WallsWindow("empty", items: []);
        r.Until(() => r.Has("walls.empty") && r.Has("walls.empty.add"), "an empty library says nothing");
        r.Shot("empty");
        r.Click("walls.tab.builtin");
        r.Until(() => r.Has("walls.card.0") && r.Has("walls.shuffle") && r.Has("walls.chip.city"), "the built-in photos did not come");
        int all = r.Cards().Count;
        r.Shot("builtin");
        r.Click("walls.chip.city");
        r.Until(() => r.Cards().Count is > 0 and var n && n < all, "a category did not narrow the photos");
        r.Click("walls.shuffle");
        r.Until(() => r.Selected is { Length: > 0 } && r.Cards().Any(WallsWindow.OnDesktop), "Shuffle put nothing on the desktop", 15000);
        Assert.IsFalse(r.Has("walls.remove"), "a built-in photo offers Remove");
        Assert.IsTrue(r.Has("walls.side.credit"), "a built-in photo does not name its photographer");
        Assert.IsTrue(r.Has("walls.credit"), "the line under the photos is not there");
    }

    [TestMethod]
    public void A_card_whose_file_is_gone_says_so()
    {
        using var r = new WallsWindow("gone", before: w => File.Delete(Path.Combine(w.Library, "p2", "p2.png")), items: WallsWindow.Pictures(3));
        r.Until(() => FilesRun.NameOf(r.Card("Made up p2")).Contains(", "), "the card does not say that its file is gone");
        r.ClickCard("Made up p2");
        r.Until(() => r.Text("walls.name") == "Made up p2" && r.Text("walls.trouble.0").Contains("is missing"), "the details do not say it");
        r.Shot("gone");
        r.DoubleClickCard("Made up p2");
        r.Until(() => r.Text("walls.news").Contains("Made up p2"), "nothing says why it cannot be used");
        Assert.IsNull(r.Selected);
    }

    [TestMethod]
    public void A_right_click_opens_the_cards_menu_and_Esc_closes_only_that()
    {
        using var r = new WallsWindow("menu", items: WallsWindow.Pictures(4));
        r.RightClickCard("Made up p2");
        r.Until(() => r.Has("walls.menu.set") && r.Has("walls.menu.remove"), "no menu at the card");
        r.Until(() => r.Has("walls.field.0"), "the settings of the card did not come to the side");
        Assert.IsTrue(r.Has("walls.menu.set") && r.Has("walls.menu.remove"), "the menu went away when the card's settings came");
        r.Shot("menu");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => !r.Has("walls.menu"), "Esc did not close the menu");
        Assert.IsTrue(r.IsUp(), "Esc closed the window with the menu");
        r.RightClickCard("Made up p3");
        r.Click("walls.menu.set");
        r.Until(() => r.Selected == "p3", "the menu did not put it on the desktop", 15000);
    }

    [TestMethod]
    public void A_narrow_window_puts_the_details_under_the_pictures()
    {
        using var r = new WallsWindow("narrow", items: WallsWindow.Pictures(8));
        r.ClickCard("Made up p1");
        Assert.IsTrue(r.El("walls.side").BoundingRectangle.Left >= r.El("walls.grid").BoundingRectangle.Right - 2, "the details are not beside the pictures");
        int pct = FrameProbe.PrimaryScale();
        r.Resize(800 * pct / 100, 640 * pct / 100);
        r.Until(() => r.El("walls.side").BoundingRectangle.Top >= r.El("walls.grid").BoundingRectangle.Bottom - 2, "the details did not go under the pictures");
        var win = r.Win.BoundingRectangle;
        foreach (var id in new[] { "walls.set", "walls.add", "walls.close" }) Assert.IsTrue(win.Contains(r.El(id).BoundingRectangle), id + " is cut off");
        r.Shot("narrow");
        // The large picture gives its room to the buttons, and nothing is wider than the window.
        Assert.IsTrue(r.El("walls.name").BoundingRectangle.Top - r.El("walls.side").BoundingRectangle.Top < 60 * pct / 100, "the large picture is still there");
        r.Click("walls.tab.builtin");
        r.Until(() => r.Has("walls.chip.city"), "the built-in photos did not come");
        var chips = r.Ids().Where(i => i.StartsWith("walls.chip.")).Select(i => r.El(i).BoundingRectangle).ToArray();
        Assert.IsTrue(chips.All(win.Contains), "a kind of photo is cut off");
        Assert.IsFalse(r.Has("walls.credit"), "the line under the photos is still there");
        r.Resize(200, 200);
        win = r.Win.BoundingRectangle;
        Assert.IsTrue(win.Width >= 760 * pct / 100 - 2 && win.Height >= 480 * pct / 100 - 2, $"the window went under its smallest size: {win.Width} x {win.Height}");
        r.Shot("smallest");
        // Under the pictures the details take no width, so all eleven kinds fit on one line even at 800. Beside them they do not
        // fit, and that is where the last ones have to go to a second line instead of out of sight.
        r.Resize(1000 * pct / 100, 640 * pct / 100);
        r.Until(() => r.El("walls.side").BoundingRectangle.Left >= r.El("walls.grid").BoundingRectangle.Right - 2, "the details did not come back beside the pictures");
        Rectangle[] Kinds() => r.Ids().Where(i => i.StartsWith("walls.chip.")).Select(i => r.El(i).BoundingRectangle).ToArray();
        r.Until(() => Kinds().Select(c => c.Top).Distinct().Count() > 1, "the kinds do not wrap");
        var side = r.El("walls.side").BoundingRectangle;
        Assert.IsTrue(Kinds().All(c => c.Width > 0 && c.Right <= side.Left), "a kind of photo is cut off beside the details: " + string.Join(" ", Kinds()));
        r.Shot("kinds-wrap");
    }

    [TestMethod]
    public void Three_hundred_pictures_open_at_once_and_only_the_ones_on_screen_are_held()
    {
        byte[] one = WallsWindow.Scene(0);
        using var r = new WallsWindow("many", items: Enumerable.Range(1, 300).Select(i => ("n" + i, "picture", "n.png", one)).ToArray());
        int ms = int.Parse(Regex.Match(r.Up.Log, @"wallpapers: shown \(.*\) in (\d+) ms").Groups[1].Value);
        Console.WriteLine($"300 pictures: the window was up in {ms} ms");
        Assert.IsTrue(ms < 3000, $"the window took {ms} ms to open");
        var grid = r.El("walls.grid").BoundingRectangle;
        FilesRun.MoveTo(new Point(grid.X + grid.Width / 2, grid.Y + grid.Height / 2));
        for (int i = 0; i < 120 && r.Try("walls.card.299") == null; i++) { FilesRun.Wheel(-5); Thread.Sleep(40); }
        r.Until(() => r.Has("walls.card.299"), "the wheel did not reach the last picture");
        r.Until(() => Grid() is var (cards, drawn, _, held) && cards == 300 && held == drawn, "the last pictures did not come");
        var (_, on, made, kept) = Grid();
        Console.WriteLine($"300 pictures: {on} drawn, {made} made, {kept} held at the end");
        Assert.IsTrue(on < 80 && made < 100 && kept <= on, $"{on} cards drawn, {made} made, {kept} pictures held for a window that shows a few rows");
        r.Shot("many");

        (int Cards, int Drawn, int Made, int Held) Grid()
        {
            var m = Regex.Matches(r.Up.Log, @"grid: (\d+) cards, (\d+) drawn, (\d+) made, (\d+) pictures held").Last();
            int N(int i) => int.Parse(m.Groups[i].Value);
            return (N(1), N(2), N(3), N(4));
        }
    }
}
