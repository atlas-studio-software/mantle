using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Mantle.UiTests.Clips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Toasts;

/// <summary>
/// The banner card itself, in both themes: what is on it, its X, its click, the time held while the pointer is on it, the cards that
/// make room for each other, and Mantle's own card with progress, detail and buttons. Every banner is made up by the test
/// (toasts.testShow / testOwn): no notification is read, posted or removed, and no app's Windows banner is touched.
/// </summary>
[TestClass]
public class ToastsCardTests : ClipsKit
{
    const string Banners = "Mantle notifications";
    // a 1x1 picture, and one that is no picture at all
    const string Dot = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    const string Bad = "data:image/png;base64,AAAA";

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void An_apps_card_shows_its_parts_as_plain_text_and_its_X_closes_only_it(string theme)
    {
        const string body = "Line one of the message. Line two of the message goes on for a while. Line three of the message goes on for a while. Line four must not make the card any taller than three lines of text, however long it is.";
        using BarApp app = Up("toastscard-" + theme, theme,
            Step($$"""{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"<b>Build finished</b>","body":"{{body}}","attribution":"via Harbor","logo":"{{Dot}}","circle":true,"image":"{{Bad}}"}"""),
            Step("""{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Mail","title":"A second one","body":"Short."}"""));
        Next(app, 990001);
        AutomationElement card = El(app, "toast-990001");
        Assert.AreEqual("Harbor Notes. <b>Build finished</b>. " + body, card.Name, "a reader is not told the app, the title and the text");
        Assert.AreEqual("<b>Build finished</b>", El(app, "title-990001").Name, "the title is not plain text");
        Assert.AreEqual("Harbor Notes", El(app, "app-990001").Name);
        Assert.AreEqual("via Harbor", El(app, "via-990001").Name);
        Assert.AreEqual("Close", El(app, "x-990001").Name);
        double s = Win32.GetDpiForWindow(Handle(app, Banners)) / 96.0;
        Rectangle c = Still(app, "toast-990001"), t = El(app, "title-990001").BoundingRectangle, b = El(app, "body-990001").BoundingRectangle, x = El(app, "x-990001").BoundingRectangle;
        Assert.AreEqual(360 * s, c.Width, 2, "the card is not 360 wide");
        Assert.IsTrue(b.Height <= 3 * 18 * s + 3, $"the text is taller than three lines ({b.Height})");
        Assert.IsTrue(t.Left - c.Left > 36 * s, "the sender's picture has no room before the text");
        Assert.IsTrue(b.Top >= t.Bottom - 1 && c.Contains(b) && c.Contains(x) && x.Right > c.Right - 40 * s, "the parts are not where they belong");
        Assert.IsTrue(c.Height < 180 * s, $"a picture that cannot be shown keeps its room ({c.Height})");
        Host.Screenshot("toasts-card-" + theme);

        // a second card goes under it, nearest the corner, and the first one makes room with an 8 gap
        Next(app, 990002);
        Rectangle two = Still(app, "toast-990002"), one = Still(app, "toast-990001");
        Assert.IsTrue(one.Bottom < two.Top, "the newest card is not nearest the corner");
        Assert.IsTrue(two.Top - one.Bottom <= 14 * s, $"the gap between two cards is {two.Top - one.Bottom}");
        Host.Screenshot("toasts-stack-" + theme);

        El(app, "x-990002").AsButton().Invoke();
        Says(app, "card 990002 left (the X)");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990002") == null, 4000), "the closed card is still there");
        Assert.AreEqual(two.Bottom, Still(app, "toast-990001").Bottom, 2, "the card that stays did not come down to the corner");
        Assert.IsFalse(AppLog.Of(app).Contains("card 990002 clicked"), "the X also counted as a click on the card");
        Assert.IsFalse(AppLog.Of(app).Contains("Build finished") || AppLog.Of(app).Contains("Harbor"), "the log carries what a notification says");
    }

    [TestMethod]
    public void A_click_opens_or_says_why_not_on_the_card()
    {
        using BarApp app = Up("toastscard-click", "light", Step("""{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"Press me"}"""));
        Next(app, 990001);
        El(app, "toast-990001").Patterns.Invoke.Pattern.Invoke();
        Says(app, "card 990001 clicked: ");
        if (AppLog.Of(app).Contains("card 990001 clicked: opened")) { Says(app, "card 990001 left (clicked)"); return; }
        Assert.IsTrue(Host.Until(() => Find(app, "note-990001")?.Name.Length > 0, 4000), "nothing opened and the card does not say so:\n" + Said(app));
    }

    /// A picture that loads, a sender's picture that does not, a title of many lines, an app with no icon, and what the pointer does.
    [TestMethod]
    public void A_card_crops_its_picture_shows_the_letter_and_the_age_and_answers_the_pointer()
    {
        string pic;
        using (var bmp = new Bitmap(400, 400)) {
            using (var g = Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(200, 40, 40));
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            pic = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        Assert.IsTrue(pic.Length <= 4000, "the test's picture is too long for its command");
        const string title = "A title that goes on and on, far past the end of the first line of the card and past the end of the second one too, so that it has to be cut";
        using BarApp app = Up("toastscard-pic", "light", Step($$"""{"cmd":"testShow","n":1,"app":"harbor notes","title":"{{title}}","body":"Short.","logo":"{{Bad}}","circle":true,"image":"{{pic}}"}"""));
        FrameProbe.MoveTo(5, 5);
        Next(app, 990001);
        double s = Win32.GetDpiForWindow(Handle(app, Banners)) / 96.0;
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990001")?.BoundingRectangle.Height > 180 * s, 3000), "the picture is not on the card:\n" + Said(app));
        Rectangle c = Still(app, "toast-990001"), t = El(app, "title-990001").BoundingRectangle, x = El(app, "x-990001").BoundingRectangle;
        Assert.IsTrue(t.Height > 18 * s + 3 && t.Height <= 2 * 18 * s + 3, $"the title is not cut at two lines ({t.Height})");
        Assert.IsTrue(t.Left - c.Left < 36 * s, "the sender's picture that failed keeps its room");
        Assert.IsTrue(c.Height < (180 + 130) * s, $"the picture is not cropped at 180 ({c.Height})");
        AutomationElement card = El(app, "toast-990001");
        Assert.IsNotNull(card.FindFirstDescendant(cf => cf.ByName("now")), "the card does not say when");
        Assert.IsNotNull(card.FindFirstDescendant(cf => cf.ByName("H")), "an app with no icon has no letter");

        // the face gets lighter and the X comes only under the pointer; the tooltip says what a click does
        byte[] Face() => Win32.Grab(c.Left + (int)(5 * s), c.Top + (int)(60 * s), 4, 4);
        byte[] Cross() => Win32.Grab(x.Left, x.Top, x.Width, x.Height);
        byte[] face = Face(), none = Cross();
        FrameProbe.MoveTo(t.Left + t.Width / 2, t.Top + t.Height / 2);
        Assert.IsTrue(Host.Until(() => !Face().SequenceEqual(face), 2000, 60), "the card's face does not answer the pointer");
        Assert.IsTrue(Host.Until(() => !Cross().SequenceEqual(none), 2000, 60), "the X does not come with the pointer");
        Assert.IsTrue(Host.Until(() => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(app.Proc.Id))
            .SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ToolTip)))
            .Any(e => e.Name.Contains("Go to harbor notes (it stays in your notifications)", StringComparison.Ordinal)), 5000), "the card has no tooltip that says what a click does");
        Host.Screenshot("toasts-card-picture");
    }

    /// Four from apps and one of Mantle's own: the pill at the end opens the list, the apps' cards go into it, Mantle's own stays.
    [TestMethod]
    public void More_opens_the_list_and_only_Mantles_own_card_stays()
    {
        using BarApp app = Up("toastscard-more", "light",
            Step("""{"cmd":"testOwn","key":"u","dnd":0,"quns":5,"title":"Mantle has news","body":"Its own card."}"""),
            Step("""{"cmd":"testShow","n":4,"sticky":true,"app":"Harbor Notes"}"""));
        Next(app, -1);
        Second(app, "--test-surface=show:toasts");
        AutomationElement more = El(app, "more");
        Assert.IsTrue(Host.Until(() => Find(app, "more")?.Name.StartsWith("2 more", StringComparison.Ordinal) == true, 4000), "not two cards behind the pill");
        more.AsButton().Invoke();
        Says(app, "\"+N more\": the list opened");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990004") == null && Find(app, "toast-990003") == null && Find(app, "more") == null, 4000), "an app's card stays though the list is open:\n" + Said(app));
        Assert.IsNotNull(Find(app, "toast--1"), "Mantle's own card went with the apps' cards, and it is in no list");
        Host.Screenshot("toasts-more-opened");
    }

    [TestMethod]
    public void The_pointer_on_a_card_holds_its_time_and_never_takes_the_keyboard()
    {
        using BarApp app = Up("toastscard-hover", "light", Step("""{"cmd":"testShow","n":1,"app":"Harbor Notes","title":"Read me slowly"}"""));
        using var front = new Host.Fixture("Notes - Harbor", 120, 120, "pwsh.exe");
        Assert.IsTrue(ZOrder.Foreground(front.Hwnd), "the test's own app could not be put in front");
        FrameProbe.MoveTo(5, 5);
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        FrameProbe.MoveTo(c.Left + c.Width / 2, c.Top + c.Height / 2);   // real input: a card hears nothing of a SetCursorPos jump
        Thread.Sleep(9000);   // longer than a banner's 6 s
        Assert.IsNotNull(Find(app, "toast-990001"), "the card left while the pointer was on it:\n" + Said(app));
        Assert.AreEqual(front.Hwnd, Win32.GetForegroundWindow(), "the banner took the keyboard from the app in front");
        FrameProbe.MoveTo(5, 5);
        Says(app, "card 990001 left (its time was up)", 9000);
    }

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void Mantles_own_card_shows_progress_a_failure_and_its_buttons(string theme)
    {
        using BarApp app = Up("toastscard-own-" + theme, theme,
            Step("""{"cmd":"testOwn","key":"u","dnd":0,"quns":5,"title":"Updating Mantle","body":"Mantle restarts when it is done.","progress":"Getting it ready"}"""),
            Step("""{"cmd":"testOwn","key":"u","title":"Updating Mantle","progress":"Downloading","pct":42}"""),
            Step("""{"cmd":"testOwn","key":"u","tone":"error","title":"The update did not finish","body":"The download stopped.","note":"It was not kept.","detail":"line one\nline two","actions":[{"id":"ok","label":"OK","primary":true},{"id":"open","label":"Open log"}]}"""));
        Next(app, -1);
        Assert.AreEqual("Getting it ready", El(app, "progress--1").Name);
        Assert.AreEqual("Mantle", El(app, "app--1").Name);
        Host.Screenshot("toasts-own-waiting-" + theme);
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "progress--1")?.Name == "Downloading, 42%", 6000), "the percent is not said:\n" + Said(app));
        Host.Screenshot("toasts-own-progress-" + theme);
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "act--1-ok") != null, 6000), "the failed card has no OK:\n" + Said(app));
        Assert.IsNull(Find(app, "progress--1"), "a failed update still shows progress");
        Assert.AreEqual("It was not kept.", El(app, "note--1").Name);
        Rectangle c = Still(app, "toast--1"), ok = El(app, "act--1-ok").BoundingRectangle, open = El(app, "act--1-open").BoundingRectangle;
        Assert.IsTrue(open.Right < ok.Left && ok.Right <= c.Right, "the main button is not the last one, at the right");
        Host.Screenshot("toasts-own-failed-" + theme);
        El(app, "copy--1").AsButton().Invoke();
        Says(app, "Not copied: a test run never writes to the clipboard");
        El(app, "x--1").AsButton().Invoke();
        Says(app, "card -1 left (");
    }

    // ---- how a banner is made, found and read ----------------------------------------------------------------------------------

    static string Step(string s) => s;

    BarApp Up(string profile, string theme, params string[] steps) => Launch(profile, theme, toasts: "[" + string.Join(",", steps) + "]");

    static void Next(BarApp app, long id)
    {
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-" + id) != null, 15000), $"banner {id} did not come:\n" + Said(app));
    }

    static AutomationElement? Find(BarApp app, string id)
    {
        try {
            IntPtr h = Handle(app, Banners);
            return h == IntPtr.Zero ? null : Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId(id));
        } catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    static AutomationElement El(BarApp app, string id)
    {
        AutomationElement? e = Host.Until(() => Find(app, id), 5000);
        Assert.IsNotNull(e, $"\"{id}\" is not on the banner:\n" + Said(app));
        return e!;
    }

    static Rectangle Still(BarApp app, string id)
    {
        Rectangle last = default;
        Assert.IsTrue(Host.Until(() => { Rectangle r = Find(app, id)?.BoundingRectangle ?? default; bool same = !r.IsEmpty && r == last; last = r; return same; }, 6000, 200), $"\"{id}\" does not come to rest:\n" + Said(app));
        return last;
    }

    static void Says(BarApp app, string words, int ms = 6000) => Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains(words), ms), $"not in the log: {words}\n" + Said(app));

    static string Said(BarApp app) => string.Join("\n", AppLog.Of(app).Split('\n').Where(x => Regex.IsMatch(x, "toast|banner|card")).TakeLast(25));
}
