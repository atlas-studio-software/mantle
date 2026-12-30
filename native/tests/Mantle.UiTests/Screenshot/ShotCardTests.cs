using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Screenshot;

/// <summary>
/// The card after a capture, from outside (Surfaces/Screenshot/ShotCard*): what it says in every state, what each button
/// really does in the feature, that it never takes the keyboard, how its time runs, and that no size cuts it.
/// </summary>
[TestClass]
public sealed class ShotCardTests
{
    [TestCleanup]
    public void Cleanup() { ShotCardApp.Away(); Host.KillAll(); }

    static string Shot => ShotCardApp.Capture(ShotCardApp.Cut);

    /// SHOT-078, SHOT-079, SHOT-083, SHOT-084, SHOT-111, SHOT-390, SHOT-391.
    [TestMethod]
    public void ShotCard_comes_up_in_the_corner_with_the_picture_and_leaves_the_keyboard_where_it_was()
    {
        using var app = new ShotCardApp("shotcard-up", ShotCardApp.Steps(Shot, Shot, """{"clear":true}"""));
        Assert.AreEqual(IntPtr.Zero, FrameProbe.Find(app.App.Proc.Id, ShotCardApp.Title), "the card's window is there before any capture (it is made on demand)");
        using var other = new Host.Fixture("ShotCard Other", 60, 60, Host.Fixture.Native);
        var r0 = ShotApp.RectOf(other.Hwnd);
        Mouse.Click(new Point(r0.X + r0.Width / 2, r0.Y + 12));
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == other.Hwnd, 3000), "the other app never got the keyboard");
        ShotCardApp.Away();

        int seq = app.Card();
        var win = app.Shown();
        Assert.AreEqual(other.Hwnd, Win32.GetForegroundWindow(), "the card took the keyboard from the app in front:\n" + app.Tail());
        app.Says("screenshot-card: raised: on top of everything", "the card is not on top");
        Assert.AreNotEqual(0L, ShotApp.ExStyle(win) & 0x80L, "the card's window is no tool window, so it would be in Alt+Tab");

        app.Says($"screenshot-card: #{seq}: card up (shot, can save, 7000 ms)", "a copied card with Save has 7 s");
        app.Untouched(seq);
        app.Parts("copied, nothing saved", "picture", "title", "status", "save", "close");
        app.Reads("shot.card.title", "Screenshot copied", "copied");
        app.Reads("shot.card.status", ShotCardApp.CutSize, "the size");
        app.Reads("shot.card.save", "Save", "Save");
        Assert.AreEqual("The screenshot", app.Name("shot.card.picture"));
        Assert.IsFalse(app.El("shot.card.picture").IsEnabled, "nothing is saved, so the picture opens nothing");
        var card = app.Whole("copied");
        Assert.IsTrue(card.Width < 370 * app.Scale, $"a card with only Save is narrower than the widest ({card.Width} px)");

        // the small picture is the selection, the right way round: blue grows to the right, green grows downwards
        app.Says($"screenshot-card: #{seq}: small picture drawn from", "the small picture was not drawn");
        Thread.Sleep(200);
        SamePicture(app.Rect("shot.card.picture"));

        // the next capture: the old card is off the screen before the frame is taken, and the new one is a card of its own
        int next = app.Card();
        Assert.AreNotEqual(seq, next);
        string log = app.Log;
        int gone = log.IndexOf($"screenshot-card: #{seq}: card gone (", StringComparison.Ordinal), up = log.IndexOf($"screenshot-card: #{next}: card up (", StringComparison.Ordinal);
        Assert.IsTrue(gone >= 0 && gone < up, $"card {seq} did not go before card {next} came:\n{app.Tail()}");
        Assert.AreEqual(other.Hwnd, Win32.GetForegroundWindow(), "the second card took the keyboard");

        app.Step();
        app.Gone(next, "a test step cleared it");
        // nothing is kept for a card that may never come again
        app.Says("screenshot-card: window closed (no card for 30 s)", "the unused window was kept", 36000);
        Assert.AreEqual(IntPtr.Zero, FrameProbe.Find(app.App.Proc.Id, ShotCardApp.Title), "the unused window is still there");
    }

    static void SamePicture(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        for (int iy = 1; iy < 6; iy++)
            for (int ix = 1; ix < 8; ix++)
            {
                int x = r.Width * ix / 8, y = r.Height * iy / 6, o = (y * r.Width + x) * 4;
                var want = ShotApp.Pattern(ShotCardApp.Cut.X + ShotCardApp.Cut.Width * ix / 8, ShotCardApp.Cut.Y + ShotCardApp.Cut.Height * iy / 6);
                Assert.IsTrue(Math.Abs(px[o] - want.B) <= 12 && Math.Abs(px[o + 1] - want.G) <= 12 && Math.Abs(px[o + 2] - want.R) <= 12,
                    $"the small picture at {x},{y} of {r.Width}x{r.Height} is B{px[o]} G{px[o + 1]} R{px[o + 2]}, the capture there is B{want.B} G{want.G} R{want.R}");
            }
    }

    /// SHOT-080, SHOT-081, SHOT-093, SHOT-094, SHOT-101, SHOT-102, SHOT-110, SHOT-407.
    [TestMethod]
    public void ShotCard_Save_writes_the_file_once_then_offers_the_path_and_the_folder()
    {
        using var app = new ShotCardApp("shotcard-save", ShotCardApp.Steps(Shot));
        int seq = app.Card();
        Assert.AreEqual(0, app.Files().Length, "nothing is saved until you ask");
        app.Click("shot.card.save", twice: true);   // the second click falls where Show in folder comes up
        app.Reads("shot.card.title", "Saved to Screenshots", "after Save", 8000);
        app.Parts("saved", "picture", "title", "status", "folder", "copyPath", "close");
        app.Reads("shot.card.status", ShotCardApp.CutSize + " · also copied", "after Save");
        Assert.AreEqual(1, app.Files().Length, "one Save, one file");
        ShotApp.SameAsFrame(app.Files()[0], ShotCardApp.Cut);
        Assert.AreEqual(1, app.Count($@"screenshot-card: #{seq}: cardSave \("), "a double press saved twice:\n" + app.Tail());
        app.Says($"screenshot-card: #{seq}: cardSave (button) ok", "Save by the pointer");
        Thread.Sleep(600);
        Assert.IsFalse(app.Log.Contains("cardFolder (", StringComparison.Ordinal), "a double-click on Save opened the folder:\n" + app.Tail());
        var pic = app.El("shot.card.picture");
        Assert.IsTrue(pic.IsEnabled, "the file is there, so the picture opens it");
        Assert.AreEqual("Open " + Path.GetFileName(app.Files()[0]), pic.Name);
        ShotCardApp.Away();
        var before = app.Whole("saved");

        app.Click("shot.card.copyPath");
        app.Reads("shot.card.copyPath", "Path copied", "after Copy path");
        app.Whole("Path copied");
        app.Says($"screenshot-card: #{seq}: cardCopyPath (button) ok", "Copy path did not reach the feature");
        app.Reads("shot.card.copyPath", "Copy path", "2 s later", 5000);
        Assert.AreEqual(before, app.Whole("Copy path again"));

        app.Click("shot.card.folder");
        app.Says($"screenshot-card: #{seq}: cardFolder (button) ok", "Show in folder did not reach the feature");
        app.Gone(seq, "folder");
        Assert.IsFalse(app.Log.Contains("was refused", StringComparison.Ordinal), "the feature refused something the card sent:\n" + app.Tail());
    }

    /// SHOT-085, SHOT-098, SHOT-103, SHOT-106.
    [TestMethod]
    public void ShotCard_saved_by_itself_opens_from_its_picture_and_closes_from_the_X()
    {
        using var app = new ShotCardApp("shotcard-auto", ShotCardApp.Steps(Shot, Shot), save: true);
        int seq = app.Card();
        app.Says($"screenshot-card: #{seq}: card up (shot, saved, 5000 ms)", "a saved card has 5 s");
        app.Parts("saved by itself", "picture", "title", "status", "folder", "copyPath", "close");
        app.Reads("shot.card.title", "Screenshot copied", "saved by itself");
        app.Reads("shot.card.status", "Saved to Screenshots · " + ShotCardApp.CutSize, "saved by itself");
        app.Whole("saved by itself");
        app.Click("shot.card.picture", twice: true);
        app.Gone(seq, "opened");
        Assert.AreEqual(1, app.Count($@"screenshot-card: #{seq}: cardOpen \(button\) ok"), "a double-click opens once:\n" + app.Tail());

        ShotCardApp.Away();
        int next = app.Card();
        app.Click("shot.card.close");
        app.Gone(next, "closed");
        Assert.AreEqual(2, app.Files().Length, "both captures are files");
    }

    /// SHOT-086, SHOT-095, SHOT-091.
    [TestMethod]
    public void ShotCard_a_save_that_fails_says_why_and_Try_again_saves()
    {
        using var app = new ShotCardApp("shotcard-fail", ShotCardApp.Steps(Shot), fileInTheWay: true);
        int seq = app.Card();
        var small = app.Whole("copied");
        app.Click("shot.card.save");
        app.Reads("shot.card.save", "Try again", "a file stands where the folder should be", 10000);
        app.Parts("not saved", "picture", "title", "status", "warn", "save", "close");
        string warn = app.Name("shot.card.warn");
        StringAssert.StartsWith(warn, "Not saved: ");
        Assert.IsTrue(warn.Length > "Not saved: ".Length + 5, $"no reason: \"{warn}\"");
        NoJargon(warn);
        app.Reads("shot.card.title", "Screenshot copied", "the copy still worked");
        app.Says($"screenshot-card: #{seq}: cardSave (button) failed", "the failure is in the log");
        ShotCardApp.Away();
        var big = app.Whole("not saved");
        Assert.IsTrue(big.Height > small.Height, "the card did not grow for the reason");
        app.Picture("dark-not-saved");

        File.Delete(app.Out);
        app.Click("shot.card.save");
        app.Reads("shot.card.title", "Saved to Screenshots", "Try again", 10000);
        app.Parts("saved on the second try", "picture", "title", "status", "folder", "copyPath", "close");
        Assert.AreEqual(1, app.Files().Length);
        app.Whole("saved on the second try");
    }

    static void NoJargon(string s) => Assert.IsFalse(Regex.IsMatch(s, @"sidecar|shot\.|Exception|0x[0-9A-Fa-f]|HRESULT|undefined|\bnull\b|NaN|[A-Za-z]:\\"), $"jargon on the card: \"{s}\"");

    /// SHOT-097, SHOT-104, SHOT-106 to SHOT-109, SHOT-118 (the bar is up in a test run, so every card here stands lifted above it).
    [TestMethod]
    public void ShotCard_goes_by_itself_but_waits_for_the_pointer_and_for_the_keyboard()
    {
        using var app = new ShotCardApp("shotcard-life", ShotCardApp.Steps(Shot, Shot, Shot, Shot), env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_CARD_MS"] = "2500" });
        int seq = app.Card();
        app.Gone(seq, "timeout", 4500);

        // the pointer holds it, and it has the time it had left when the pointer goes
        seq = app.Card();
        ShotApp.MoveTo(ShotCardApp.Mid(app.Rect("shot.card.title")));
        app.Says($"screenshot-card: #{seq}: held by the pointer, ", "the pointer does not hold the card");
        Thread.Sleep(3500);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "the card went under the pointer:\n" + app.Tail());
        ShotCardApp.Away();
        app.Says($"screenshot-card: #{seq}: let go, ", "the card does not let go when the pointer leaves");
        var m = Regex.Match(app.Log, $@"#{seq}: held by the pointer, (\d+) ms left[\s\S]*#{seq}: let go, (\d+) ms left");
        Assert.IsTrue(m.Success && m.Groups[1].Value == m.Groups[2].Value, $"the time went on under the pointer: {m.Groups[1].Value} and then {m.Groups[2].Value} ms");
        app.Gone(seq, "timeout", 4000);

        // a click gives the card the keyboard and holds nothing; the keyboard on a button does
        seq = app.Card();
        app.GiveKeyboard();
        Assert.IsFalse(app.Log.Contains($"#{seq}: held by the keyboard", StringComparison.Ordinal), "a click pinned the card");
        Keyboard.Type(VirtualKeyShort.RIGHT);
        app.Says($"screenshot-card: #{seq}: held by the keyboard, ", "the keyboard on a button does not hold the card");
        Thread.Sleep(3500);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "the card went with the keyboard on it:\n" + app.Tail());
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone(seq, "Esc");

        // the keyboard goes on to another app with a button of the card still marked: that holds nothing
        using var other = new Host.Fixture("ShotCard Other", 60, 60, Host.Fixture.Native);
        seq = app.Card();
        app.GiveKeyboard();
        Keyboard.Type(VirtualKeyShort.RIGHT);
        app.Says($"screenshot-card: #{seq}: held by the keyboard, ", "the keyboard on a button does not hold the card");
        var r = ShotApp.RectOf(other.Hwnd);
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + 12));
        ShotCardApp.Away();
        app.Says($"screenshot-card: #{seq}: let go, ", "the card is still held after the keyboard went to another app");
        app.Gone(seq, "timeout", 4500);
        Assert.IsFalse(app.Log.Contains("was refused", StringComparison.Ordinal), "the feature refused a hold or a dismiss:\n" + app.Tail());
    }

    /// SHOT-094 (the keyboard's half), SHOT-096, SHOT-105.
    [TestMethod]
    public void ShotCard_keys_walk_its_buttons_in_a_ring_and_Ctrl_S_saves()
    {
        using var app = new ShotCardApp("shotcard-keys", ShotCardApp.Steps(Shot, Shot));
        int seq = app.Card();
        app.GiveKeyboard();
        Keyboard.Type(VirtualKeyShort.RIGHT); app.Focus("shot.card.save", "Right from the card's ground");
        app.Whole("with a focus ring");
        app.Picture("dark-focus");
        Keyboard.Type(VirtualKeyShort.RIGHT); app.Focus("shot.card.close", "Right again");
        Keyboard.Type(VirtualKeyShort.RIGHT); app.Focus("shot.card.save", "Right from the last");
        Keyboard.Type(VirtualKeyShort.LEFT); app.Focus("shot.card.close", "Left from the first");
        Keyboard.Type(VirtualKeyShort.LEFT); app.Focus("shot.card.save", "Left again");

        // Save with the keyboard on it: it goes on at Show in folder, and the ring has the new buttons
        Keyboard.Type(VirtualKeyShort.RETURN);
        app.Reads("shot.card.title", "Saved to Screenshots", "Enter on Save", 8000);
        app.Says($"screenshot-card: #{seq}: cardSave (key) ok", "Enter on Save is the keyboard's");
        app.Focus("shot.card.folder", "after a save by the keyboard");
        foreach (var id in new[] { "shot.card.copyPath", "shot.card.close", "shot.card.picture", "shot.card.folder" }) { Keyboard.Type(VirtualKeyShort.RIGHT); app.Focus(id, "the saved card's ring"); }
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone(seq, "Esc");

        // Tab walks the same ring, and Ctrl+S saves from wherever the keyboard is
        seq = app.Card();
        app.Untouched(seq);
        app.GiveKeyboard();
        Keyboard.Type(VirtualKeyShort.TAB); app.Focus("shot.card.save", "Tab from the card's ground");
        app.Says($"screenshot-card: #{seq}: held by the keyboard, ", "Tab onto a button does not hold the card");
        Keyboard.Type(VirtualKeyShort.TAB); app.Focus("shot.card.close", "Tab again");
        Keyboard.Type(VirtualKeyShort.TAB); app.Focus("shot.card.save", "Tab from the last");
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB); app.Focus("shot.card.close", "Shift+Tab from the first");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_S);
        app.Reads("shot.card.title", "Saved to Screenshots", "Ctrl+S", 8000);
        app.Says($"screenshot-card: #{seq}: cardSave (key) ok", "Ctrl+S is the keyboard's");
        Assert.AreEqual(2, app.Files().Length);
    }

    /// The tooltip a real pointer brings up over a part of the card.
    static void Tip(ShotCardApp app, string id, string want)
    {
        ShotCardApp.Away();
        ShotApp.MoveTo(ShotCardApp.Mid(app.Rect(id)));
        string said = "";
        Assert.IsTrue(Host.Until(() =>
        {
            foreach (var root in Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(app.App.Proc.Id)))
                foreach (var t in root.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ToolTip)))
                    if ((said = t.Properties.Name.ValueOrDefault ?? "") == want) return true;
            return false;
        }, 4000), $"the tooltip of {id} says \"{said}\", not \"{want}\"");
    }

    /// SHOT-083, SHOT-093, SHOT-098, SHOT-100, SHOT-102, SHOT-103, SHOT-108, SHOT-110.
    [TestMethod]
    public void ShotCard_says_what_each_part_does_and_a_pressed_button_neither_repeats_nor_pins_it()
    {
        using var app = new ShotCardApp("shotcard-tips", ShotCardApp.Steps(Shot));
        int seq = app.Card();
        // The left half: the open mark comes up in the right bottom corner in the accent colour, and its light is not the picture's.
        double Light() { var r = app.Rect("shot.card.picture"); r.Inflate(-6, -6); r.Width /= 2; return Host.Luminance(r); }
        double rest = Light();
        Tip(app, "shot.card.picture", "Copied: press Save to keep it as a file");
        Thread.Sleep(200);
        Assert.AreEqual(rest, Light(), 1.5, "a picture that opens nothing looks as if it could be pressed");
        Tip(app, "shot.card.save", "Save it as a PNG in your screenshots folder (Ctrl+S)");
        app.Click("shot.card.save");
        app.Reads("shot.card.title", "Saved to Screenshots", "after Save", 8000);
        ShotCardApp.Away();
        app.Whole("saved");
        rest = Light();
        Tip(app, "shot.card.picture", "Open " + Path.GetFileName(app.Files()[0]));
        Assert.IsTrue(Host.Until(() => Light() < rest - 3, 2000), $"a picture that can be opened looks the same under the pointer ({rest:0.0} and {Light():0.0})");
        Tip(app, "shot.card.folder", "Show the file in its folder");
        Tip(app, "shot.card.copyPath", "Copy the file's full path, to paste into a chat or a terminal");
        Tip(app, "shot.card.close", "Close");
        app.Click("shot.card.copyPath", twice: true);
        app.Reads("shot.card.copyPath", "Path copied", "after Copy path");
        ShotCardApp.Away();
        app.Reads("shot.card.copyPath", "Copy path", "2 s later", 5000);
        Assert.AreEqual(1, app.Count($@"screenshot-card: #{seq}: cardCopyPath \("), "a double press copied twice:\n" + app.Tail());
        app.Gone(seq, "timeout", 9000);   // the button pressed last is still on the card and does not keep it
    }

    /// SHOT-081, SHOT-095, SHOT-099, SHOT-102, SHOT-105: these cards are only drawn, so the feature refuses their buttons.
    [TestMethod]
    public void ShotCard_a_button_that_fails_says_so_on_the_card_and_the_card_stays()
    {
        using var app = new ShotCardApp("shotcard-refused", ShotCardApp.Steps(
            """{"card":{"kind":"shot","title":"Screenshot copied","status":"1280 × 720","canSave":true}}""",
            """{"card":{"kind":"shot","title":"Screenshot copied","status":"1280 × 720","saved":true,"fileName":"Screenshot.png"}}"""));
        ShotCardApp.Away();
        int seq = app.Card();
        int narrow = app.Whole("copied").Width;
        app.Click("shot.card.save");
        app.Reads("shot.card.save", "Try again", "a save the feature refuses", 8000);
        StringAssert.StartsWith(app.Name("shot.card.warn"), "Not saved: ");
        NoJargon(app.Name("shot.card.warn"));
        ShotCardApp.Away();

        seq = app.Card();
        Assert.IsTrue(app.Whole("saved").Width > narrow, $"a saved card, with two buttons, is no wider ({app.Rect().Width}) than a copied one ({narrow})");
        app.GiveKeyboard();
        Keyboard.Type(VirtualKeyShort.LEFT);
        app.Focus("shot.card.close", "Left with nothing marked");
        app.Click("shot.card.copyPath");
        app.Reads("shot.card.copyPath", "Not copied", "a copy the feature refuses");
        string why = "";
        Assert.IsTrue(Host.Until(() => (why = app.El("shot.card.copyPath").HelpText).StartsWith("Not copied: ", StringComparison.Ordinal), 2000), "the button does not say why: " + why);
        NoJargon(why);
        app.Click("shot.card.picture");
        Assert.IsTrue(Host.Until(() => (why = app.Find("shot.card.warn")?.Properties.Name.ValueOrDefault ?? "").StartsWith("Not opened: ", StringComparison.Ordinal), 4000), "a picture that does not open says nothing: " + why);
        NoJargon(why);
        ShotCardApp.Away();
        app.Whole("not opened");
        Assert.IsFalse(app.Log.Contains($"#{seq}: card gone", StringComparison.Ordinal), "the card went although nothing opened");
    }

    /// SHOT-080, SHOT-081, SHOT-087 to SHOT-092, SHOT-112 to SHOT-115: how each is drawn. Which words come when is the
    /// feature's, and tested there (Mantle.Core.Tests/Features/Screenshot).
    [TestMethod]
    public void ShotCard_every_message_fits_and_shows_only_what_belongs_to_it()
    {
        const string Long = "Not copied: another app is holding the clipboard, so try again in a moment · Not saved: the folder for your screenshots is on a drive that is not there any more, so pick another one in Settings";
        using var app = new ShotCardApp("shotcard-words", ShotCardApp.Steps(
            """{"card":{"kind":"text","title":"Copied 3 lines","preview":"Meeting moved to Thursday, room 204, bring…","status":"Plain text on the clipboard"}}""",
            """{"card":{"kind":"text","title":"No text found in that area","status":"Nothing was copied: try a larger area"}}""",
            """{"card":{"kind":"text","title":"Text not copied","warn":"Another app is holding the clipboard"}}""",
            """{"card":{"kind":"note","title":"Windows' Snipping Tool was opened instead","warn":"Mantle's own capture could not come to the front"}}""",
            """{"card":{"kind":"shot","title":"Screenshot not copied","status":"1280 × 720","warn":"WARN","canSave":true,"saveLabel":"Try again"}}""".Replace("WARN", Long),
            """{"card":{"kind":"shot","title":"Saved to a folder with a name that is much too long for the one line it has here","status":"1920 × 1080 · also copied","saved":true,"fileName":"Screenshot.png"}}""",
            """{"card":{"kind":"shot","title":"Screenshot saved","status":"Saved to Screenshots · 1280 × 720","warn":"Not copied: another app is holding the clipboard","saved":true,"fileName":"Screenshot.png"}}""",
            Shot));
        ShotCardApp.Away();
        void Is(string what, params string[] parts)
        {
            app.Untouched(app.Card());
            app.Parts(what, parts);
            app.Whole(what);
            foreach (var id in parts.Where(i => i is "title" or "status" or "warn" or "preview")) NoJargon(app.Name("shot.card." + id));
        }
        Is("text copied", "title", "preview", "status", "close");
        Assert.AreEqual("“Meeting moved to Thursday, room 204, bring…”", app.Name("shot.card.preview"));
        app.Picture("dark-text");
        Is("no text", "title", "status", "close");
        Is("text not copied", "title", "warn", "close");
        Is("a note", "title", "warn", "close");
        app.Picture("dark-note");
        Is("both failed", "title", "status", "warn", "save", "close");
        app.Reads("shot.card.warn", Long, "both reasons");
        app.Picture("dark-both-failed");
        // as wide as its longest wrapped line, so a little under the most it may be
        double wide = app.Rect().Width / app.Scale;
        Assert.IsTrue(wide is > 340 and <= 373 && app.Rect("shot.card.warn").Height > 30 * app.Scale, $"a long reason wraps inside the widest card ({wide:0} DIP)");
        Is("a long name", "picture", "title", "status", "folder", "copyPath", "close");
        Assert.IsTrue(app.Rect("shot.card.title").Height <= 21 * app.Scale, "the title is one line");
        Is("saved, not copied", "picture", "title", "status", "warn", "folder", "copyPath", "close");
        app.Picture("dark-saved-not-copied");
        // a picture's card after all of these is a whole picture card again
        Is("a capture after text", "picture", "title", "status", "save", "close");
        app.Reads("shot.card.title", "Screenshot copied", "a capture after text");
    }

    /// SHOT-120 (light and dark), SHOT-121; the pictures to look at.
    [TestMethod]
    public void ShotCard_is_dark_and_light_and_changes_while_it_is_up()
    {
        var wide = new Rectangle(140, 90, 640, 400);
        using var app = new ShotCardApp("shotcard-theme", ShotCardApp.Steps(
            ShotCardApp.Capture(wide),
            """{"theme":"light"}""",
            """{"theme":"dark"}""",
            """{"theme":"light","card":{"kind":"text","title":"Copied 3 lines","preview":"Meeting moved to Thursday, room 204, bring…","status":"Plain text on the clipboard"}}"""));
        ShotCardApp.Away();
        int seq = app.Card();
        app.Untouched(seq);
        app.Picture("dark-copied");
        double dark = app.Ground();
        Assert.IsTrue(dark < 90, $"the dark card's ground is {dark:0} of 255");
        ShotApp.MoveTo(ShotCardApp.Mid(app.Rect("shot.card.status")));   // held from here on

        app.Step();
        app.Says("screenshot-card: theme light", "the theme did not change");
        Thread.Sleep(600);
        app.Picture("light-copied");
        // no desktop picture in a test: the flat colour under the light lift, about 170 (Shell/Levitate Fallback)
        double light = app.Ground();
        Assert.IsTrue(light > dark + 60, $"the light card's ground is {light:0} of 255, the dark one was {dark:0}");
        app.Whole("light");
        Assert.AreEqual(1, app.Count(@"screenshot-card: #\d+: card up"), "a theme change made a new card");

        app.Click("shot.card.save");
        app.Reads("shot.card.title", "Saved to Screenshots", "Save in light", 8000);
        ShotCardApp.Away();
        Thread.Sleep(300);
        app.Whole("light, saved");
        app.Picture("light-saved");
        var p = app.Rect("shot.card.picture");
        ShotApp.MoveTo(ShotCardApp.Mid(p));
        Thread.Sleep(300);
        app.Picture("light-saved-hover");
        Assert.AreEqual(app.Ground(), light, 3, "under the pointer the light card is the same whether the pointer or the theme came last");

        app.Step();
        // the pointer is on it: dark's own 5 % sheen (about 9 of 255), not light's 12 % (about 21)
        Assert.IsTrue(Host.Until(() => app.Ground() < dark + 14, 3000), $"back in dark the ground is {app.Ground():0} of 255, it was {dark:0}");
        ShotApp.MoveTo(ShotCardApp.Mid(app.Rect("shot.card.status")));
        Thread.Sleep(300);
        app.Picture("dark-saved");
        ShotCardApp.Away();
        app.Gone(seq, "timeout", 9000);

        app.Card();
        app.Picture("light-text");
    }

    /// SHOT-116, SHOT-402, SHOT-403, BAR-128: with the bar away the card rests 12 above the hidden pill, not in the bare corner.
    [TestMethod]
    public void ShotCard_stands_above_the_bar_and_comes_down_when_the_bar_goes()
    {
        using var app = new ShotCardApp("shotcard-bar", ShotCardApp.Steps("""{"card":{"kind":"text","title":"Copied 3 lines","preview":"Meeting moved to Thursday…","status":"Plain text on the clipboard","life":120000}}"""),
            wait: false, env: new Dictionary<string, string> { ["MANTLE_TEST_HOVER"] = "1" });
        app.Says("bar hidden: at rest", "the bar did not hide at rest", 20000);
        app.Card();
        var low = app.Whole("the bar is hidden");
        double rest = app.Lift();
        Assert.IsTrue(rest > 0 && rest < 44, $"the card rests {rest} above the corner, not just over the hidden pill");
        double s = app.Scale;

        FrameProbe.CursorToEdge();
        app.Says("bar revealed (the cursor reached the bottom edge)", "the bar did not come up");
        var bar = FrameProbe.Find(app.App.Proc.Id, BarApp.WindowTitle);
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(bar), 2000), "no bar on the screen");
        // the pill in its window: 28 of shadow room at the sides, 56 above (Surfaces/Osd BarPill)
        var b = ShotApp.RectOf(bar);
        int pillRight = (int)(b.Right - 28 * s), pillTop = (int)(b.Top + 56 * s);
        if (pillRight <= low.Right - 240 * s)
            Assert.Inconclusive($"on this screen ({FrameProbe.ScreenW}x{FrameProbe.ScreenH}) the bar ends at {pillRight}, short of the card at {low.Left}: nothing to rise above");
        app.Says("screenshot-card: the bar came up: the card goes to ", "the card did not follow the bar up");
        Thread.Sleep(700);
        var high = app.Whole("above the bar");
        app.Picture("dark-above-the-bar");
        Assert.AreEqual(pillTop - 12 * s, high.Bottom, 3, "the card stands 12 above the pill");
        Assert.AreEqual(low.Size, high.Size, "the card's size is its own, lifted or not");
        Assert.AreNotEqual(app.Shown(), ShotApp.At(low.X + low.Width / 2, low.Bottom - 4), "where the card was, the pointer belongs to what is there now");

        FrameProbe.CursorAway();
        app.Says(FormattableString.Invariant($"screenshot-card: the bar went: the card goes to {rest:0} DIP above the corner"), "the card did not come down with the bar");
        Thread.Sleep(700);
        Assert.AreEqual(low, app.Whole("the bar is gone again"), "back where it rested");
    }

    /// SHOT-405, SHOT-408: quick settings opens under the card: the card rises over it, whole and with nothing of either covered,
    /// and comes down when it closes. The shadow round the card is seen in both places and takes no click in either (Whole).
    [TestMethod]
    public void ShotCard_makes_room_for_an_open_pop_up_of_the_bar_and_its_shadow_takes_no_clicks()
    {
        using var app = new ShotCardApp("shotcard-popup", ShotCardApp.Steps("""{"card":{"kind":"text","title":"Copied 3 lines","preview":"Meeting moved to Thursday…","status":"Plain text on the clipboard","life":120000}}"""));
        app.Card();
        var low = app.Whole("nothing open");
        double stood = app.Lift();
        IntPtr h = IntPtr.Zero;
        bool Showing() => FrameProbe.Showing(h = FrameProbe.Find(app.App.Proc.Id, "Mantle pop-up: Quick settings"));
        Assert.IsTrue(QsClick.Until(app.App.Find("bar.volume"), Showing, 3000), "quick settings did not open:\n" + app.Tail());
        app.Says("screenshot-card: a pop-up of the bar opened: the card goes to ", "the card did not make room");
        ShotCardApp.Away();
        Thread.Sleep(700);
        var high = app.Whole("quick settings is open");
        var pop = Host.Uia.FromHandle(h).BoundingRectangle;
        Assert.IsTrue(pop.IntersectsWith(low), $"quick settings ({pop}) does not come where the card stood ({low}), so this proves nothing");
        Assert.IsTrue(high.Bottom <= pop.Top, $"the card ({high}) is not above quick settings ({pop})");
        Assert.AreEqual(low.Size, high.Size, "the card's size is its own, lifted or not");
        app.Picture("dark-above-quick-settings");

        Assert.IsTrue(QsClick.Until(app.App.Find("bar.volume"), () => !Showing(), 3000), "quick settings did not close");
        app.Says(FormattableString.Invariant($"screenshot-card: a pop-up of the bar closed: the card goes to {stood:0} DIP above the corner"), "the card did not come down with quick settings");
        ShotCardApp.Away();
        Assert.IsTrue(Host.Until(() => app.Rect() == low, 5000), $"the card ({app.Rect()}) did not come back down to {low}:\n{app.Tail()}");
        Assert.AreEqual(low, app.Whole("quick settings is closed again"), "back where it stood");
    }
}
