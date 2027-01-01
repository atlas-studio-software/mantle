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

    /// Mantle's own card gets more words and its buttons while it is up, the lower of two and then the upper one: nothing is cut off and
    /// the cards make room for each other.
    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void A_card_that_grows_while_it_is_up_keeps_its_words_and_makes_room(string theme)
    {
        const string body = "The first part is done. The second part went on for a while and then stopped. Nothing was lost on the way. Look at the list to see what is left, then choose whether to go on with it now or to leave it for later.";
        static string Grown(string key, string title) => $$"""{"cmd":"testOwn","key":"{{key}}","title":"{{title}}","body":"{{body}}","actions":[{"id":"ok","label":"Go on","primary":true},{"id":"later","label":"Later"}]}""";
        using BarApp app = Up("toastscard-grow-" + theme, theme,
            Step("""{"cmd":"testOwn","key":"a","dnd":0,"quns":5,"title":"The first job","body":"Short."}"""),
            Step("""{"cmd":"testOwn","key":"b","title":"The second job","body":"Short."}"""),
            Grown("b", "The second job"), Grown("a", "The first job"));
        Next(app, -1);
        Next(app, -2);
        Rectangle low = Still(app, "toast--2"), up = Still(app, "toast--1");
        Fit("before");

        Rectangle low2 = Grow(-2, low);
        Fit("the lower one grew", -2);
        Assert.AreEqual(low.Bottom, low2.Bottom, 2, "the lower card left its place at the corner");
        Assert.AreEqual(up.Height, Still(app, "toast--1").Height, 2, "the card that did not change has another height");
        Host.Screenshot("toasts-grown-lower-" + theme);

        Grow(-1, up);
        Fit("both grew", -2, -1);
        Assert.AreEqual(low2, Still(app, "toast--2"), "the lower card moved while the one above it grew");
        Host.Screenshot("toasts-grown-both-" + theme);

        Rectangle Grow(long id, Rectangle was)
        {
            Second(app, "--test-surface=show:toasts");
            Assert.IsTrue(Host.Until(() => Find(app, $"act-{id}-ok") != null, 6000), $"card {id} did not get its buttons:\n" + Said(app));
            Rectangle now = Still(app, "toast-" + id);
            Assert.IsTrue(now.Height > was.Height + 40, $"card {id} did not grow ({was.Height}, then {now.Height})");
            return now;
        }

        void Fit(string when, params long[] grown)
        {
            Rectangle a = Still(app, "toast--1"), b = Still(app, "toast--2"), win = FrameProbe.ShownPart(Handle(app, Banners));
            win.Inflate(1, 1);   // a card's edge may fall between two pixels
            Assert.IsTrue(a.Bottom < b.Top, $"{when}: the cards overlap ({a}, {b})");
            Assert.IsTrue(win.Contains(a) && win.Contains(b), $"{when}: a card is cut off by its window ({a}, {b} in {win})");
            foreach (long id in grown)
            {
                Rectangle card = id == -1 ? a : b, last = default;
                foreach (string part in new[] { "title-" + id, "body-" + id, $"act-{id}-ok", $"act-{id}-later" })
                {
                    Rectangle r = El(app, part).BoundingRectangle;
                    Assert.IsTrue(!r.IsEmpty && card.Contains(r), $"{when}: {part} is not inside its card ({r} in {card})");
                    Assert.IsTrue(part.EndsWith("-later", StringComparison.Ordinal) || r.Top >= last.Bottom - 1, $"{when}: {part} lies over what is above it ({r}, {last})");
                    last = r;
                }
                Assert.AreEqual(body, El(app, "body-" + id).Name, $"{when}: the words of card {id} are not the new ones");
            }
        }
    }

    /// An alarm card (what a finished timer shows), made up: a title of many lines, the line that is its time, the buttons that rest
    /// while one is answered, a refusal and a lost link in words. TIMER-062, 069, 070, 071, 077, 078, 079.
    [TestMethod]
    [DataRow("light", true), DataRow("dark", false)]
    public void An_alarm_card_says_what_went_wrong_and_its_line_is_the_time_it_has_left(string theme, bool moves)
    {
        const string title = "Timer done: the soup on the back burner, the bread in the oven, the tea on the table and everything else that was started this morning before anyone came down to breakfast";
        const string acts = """[{"id":"slow","label":"+1 min"},{"id":"refuse","label":"+5 min"},{"id":"again","label":"Restart"},{"id":"dismiss","label":"Dismiss","primary":true}]""";
        using var effects = new WindowsAnimations(moves);
        FrameProbe.MoveTo(5, 5);
        using BarApp app = Up("toastscard-alarm-" + theme, theme,
            Step($$"""{"cmd":"testOwn","key":"t","dnd":0,"quns":5,"alarm":true,"lifeMs":20000,"title":"{{title}}","body":"Ended at 9:41","actions":{{acts}}}"""),
            Step($$"""{"cmd":"testOwn","key":"t","lost":true,"alarm":true,"lifeMs":60000,"title":"{{title}}","body":"Ended at 9:41","actions":{{acts}}}"""));
        Next(app, -1);
        double s = Win32.GetDpiForWindow(Handle(app, Banners)) / 96.0;
        Rectangle c = Still(app, "toast--1"), t = El(app, "title--1").BoundingRectangle, b = El(app, "act--1-dismiss").BoundingRectangle;
        Assert.IsTrue(t.Height > 18 * s + 3 && t.Height <= 2 * 18 * s + 3, $"the title is not cut at two lines ({t.Height})");
        Assert.IsTrue(Find(app, "x--1") is not { } x || x.IsOffscreen || x.BoundingRectangle.IsEmpty, "an alarm card has an X beside its Dismiss");
        double face = Host.Luminance(new Rectangle(c.Left + (int)(6 * s), c.Top + c.Height / 2, 4, 4));
        Assert.IsTrue(theme == "dark" ? face < 110 : face > 180, $"the card's face reads {face:N0} in {theme}");
        Host.Screenshot("toasts-alarm-" + theme);

        // the line under the buttons: as long as the time that is left, and none at all without motion
        int Line()
        {
            var r = Rectangle.FromLTRB(c.Left + (int)(12 * s), b.Bottom + (int)(3 * s), c.Right - (int)(12 * s), c.Bottom - (int)(3 * s));
            byte[] px = Win32.Grab(r.Left, r.Top, r.Width, r.Height);
            int most = 0;
            for (int y = 0; y < r.Height; y++) {
                int n = 0, plain = ((r.Height - 1) * r.Width) * 4;   // the lowest row is the card's bare face
                for (int i = 0; i < r.Width; i++) { int p = (y * r.Width + i) * 4, q = plain + i * 4; if (Math.Abs(px[p] - px[q]) + Math.Abs(px[p + 1] - px[q + 1]) + Math.Abs(px[p + 2] - px[q + 2]) > 40) n++; }
                most = Math.Max(most, n);
            }
            return most;
        }
        int first = Line();
        if (moves) {
            Assert.IsTrue(first > 200 * s, $"no line for the time that is left ({first} px)");
            Assert.IsTrue(Host.Until(() => Line() is int now && now < first - 40 * s && now > 0, 6000), $"the line does not shrink: {first} px, then {Line()}");
        } else {
            Assert.AreEqual(0, first, "a line is drawn though Windows' animation effects are off");
        }

        // every button rests while one is answered, and all are back after it
        string[] all = ["slow", "refuse", "again", "dismiss"];
        bool On(string a) => Find(app, "act--1-" + a)?.IsEnabled == true;
        El(app, "act--1-slow").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => all.All(a => !On(a)), 1300, 30), "the buttons do not rest while one is answered: " + string.Join(" ", all.Where(On)));
        Says(app, "card -1: \"slow\" answered ok=true keep=true");
        Assert.IsTrue(Host.Until(() => all.All(On), 2000), "a button stayed grey after its answer");
        El(app, "act--1-refuse").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => Find(app, "note--1")?.Name.Contains("The test said no", StringComparison.Ordinal) == true, 4000), "a refused button does not say why:\n" + Said(app));
        Assert.IsTrue(Host.Until(() => all.All(On), 2000), "a button stayed grey after a refusal");
        Host.Screenshot("toasts-alarm-refused-" + theme);

        // the whole title under the pointer
        t = El(app, "title--1").BoundingRectangle;
        FrameProbe.MoveTo(t.Left + t.Width / 3, t.Top + t.Height / 2);
        Assert.IsTrue(Host.Until(() => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(app.Proc.Id))
            .SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ToolTip)))
            .Any(e => e.Name.Contains(title, StringComparison.Ordinal)), 5000), "the cut title is not told whole under the pointer");
        FrameProbe.MoveTo(5, 5);

        // nobody answers any more: the card says so, only Dismiss is left, and it needs nobody
        Second(app, "--test-surface=show:toasts");
        Says(app, "\"lost\"", 6000);
        El(app, "act--1-again").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => Find(app, "note--1")?.Name.Contains("lost its link to Mantle", StringComparison.Ordinal) == true, 4000), "a dead button does not say so:\n" + Said(app));
        Assert.IsTrue(On("dismiss") && !On("slow") && !On("refuse") && !On("again"), "of a card that lost its link not only Dismiss can be pressed: " + string.Join(" ", all.Where(On)));
        Host.Screenshot("toasts-alarm-lost-" + theme);
        El(app, "act--1-dismiss").AsButton().Invoke();
        Says(app, "card -1 left (dismissed after it lost its link to Mantle)");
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
