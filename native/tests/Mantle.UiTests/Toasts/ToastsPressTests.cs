using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Mantle.UiTests.Clips;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Toasts;

/// <summary>A banner under the real mouse button. Every other banner test presses through UIA, which sends no pointer event, and
/// so none of them saw that a real press ended Mantle (WinUI refuses UIElement.Scale and CenterPoint, E_ACCESSDENIED, on an
/// element that has a RenderTransform). Windows' animation effects are switched on before Mantle starts: the cloud PC has them
/// off, the card then does not give, and the tests would prove nothing. The banners are toasts.testShow's and toasts.testOwn's: made up, none of Windows'.</summary>
[TestClass]
public class ToastsPressTests : ClipsKit
{
    const string Banners = "Mantle notifications";
    const string One = """{"cmd":"testShow","n":1,"sticky":true,"app":"Harbor Notes","title":"Press me","body":"A made-up banner."}""";

    [TestCleanup]
    public void Rest()
    {
        Mouse.Up(MouseButton.Left);   // a test that failed with the button down
        FrameProbe.CursorAway();
        Host.KillAll();
    }

    /// The card gives a little while the button is down, and the press opens what the banner is about, or says why not.
    [TestMethod]
    public void A_press_on_a_banner_gives_a_little_and_opens_it()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-one", One);
        using var plain = Plain();
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        Point at = Body(app, 990001);
        FrameProbe.MoveTo(at.X, at.Y);
        Thread.Sleep(400);   // the hover's own look
        int rest = Wide(c);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(150);
        int held = Given(app, c, rest);
        Host.Screenshot("toasts-press-held");
        Mouse.Up(MouseButton.Left);
        Clicked(app, 990001);
        // nothing opened: the card stays, at its full size again
        if (AppLog.Of(app).Contains("card 990001 clicked: not opened"))
            Assert.IsTrue(Host.Until(() => Math.Abs(Wide(c) - rest) <= 1, 3000), $"the card did not come back: {rest} wide at rest, {held} held, {Wide(c)} now");
        Fine(app);
    }

    /// With Windows' animation effects off the press opens the banner as well, and the card stays as wide as it is.
    [TestMethod]
    public void A_press_with_animations_off_opens_the_banner_and_the_card_keeps_its_width()
    {
        using var off = new WindowsAnimations(false);
        using BarApp app = Up("toastspress-still", One);
        using var plain = Plain();
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        Point at = Body(app, 990001);
        FrameProbe.MoveTo(at.X, at.Y);
        Thread.Sleep(400);
        int rest = Wide(c), held = rest;
        Mouse.Down(MouseButton.Left);
        for (int i = 0; i < 12; i++) { Thread.Sleep(50); held = Math.Min(held, Wide(c)); }
        Mouse.Up(MouseButton.Left);
        Clicked(app, 990001);
        Fine(app);
        Assert.IsTrue(rest - held <= 1, $"the card gave under the press with animations off: {rest} wide at rest, {held} held");
    }

    /// Two banners up, the second one still coming in: only the pressed one opens.
    [TestMethod]
    public void A_press_on_a_banner_that_just_came_opens_only_that_one()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-two", One, One);
        using var plain = Plain();
        FrameProbe.MoveTo(5, 5);
        Next(app, 990001);
        Still(app, "toast-990001");
        Next(app, 990002);
        Rectangle c = El(app, "toast-990002").BoundingRectangle;
        FrameProbe.MoveTo(c.Left + c.Width / 2, c.Top + c.Height / 2);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(150);
        Mouse.Up(MouseButton.Left);
        Clicked(app, 990002);
        Fine(app);
        Assert.IsFalse(AppLog.Of(app).Contains("card 990001 clicked"), "the other banner was clicked too:\n" + Said(app));
        Assert.IsNotNull(Find(app, "toast-990001"), "the other banner went:\n" + Said(app));
    }

    /// Pressed, dragged off and let go somewhere else: nothing opens or closes, and the card is its full size again.
    [TestMethod]
    public void A_press_dragged_off_a_banner_does_nothing()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-off", One);
        using var plain = Plain();
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        Point at = Body(app, 990001);
        FrameProbe.MoveTo(at.X, at.Y);
        Thread.Sleep(400);
        int rest = Wide(c);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(150);
        int held = Given(app, c, rest);
        FrameProbe.MoveTo(c.Left - 200, c.Top - 200);
        Mouse.Up(MouseButton.Left);
        Assert.IsTrue(Host.Until(() => Math.Abs(Wide(c) - rest) <= 1, 3000), $"the card did not come back: {rest} wide at rest, {held} held, {Wide(c)} now");
        Thread.Sleep(700);
        Fine(app);
        Assert.IsFalse(Regex.IsMatch(AppLog.Of(app), "card 990001 (clicked|left)"), "the banner answered a press that was let go outside it:\n" + Said(app));
        Assert.IsNotNull(Find(app, "toast-990001"), "the banner went:\n" + Said(app));
    }

    /// The X closes the banner and opens nothing, and the card does not give under a press that is not meant for it.
    [TestMethod]
    public void A_press_on_the_X_closes_the_banner_and_opens_nothing()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-x", One);
        using var plain = Plain();
        Next(app, 990001);
        Rectangle c = Still(app, "toast-990001");
        Point x = Middle(El(app, "x-990001").BoundingRectangle);
        FrameProbe.MoveTo(x.X, x.Y);
        Thread.Sleep(400);
        int rest = Wide(c);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(300);
        int held = Wide(c);
        Mouse.Up(MouseButton.Left);
        Says(app, "card 990001 left (the X)");
        Fine(app);
        Assert.IsFalse(AppLog.Of(app).Contains("card 990001 clicked"), "the X opened the banner:\n" + Said(app));
        Assert.IsTrue(Math.Abs(held - rest) <= 1, $"the card gave under a press on its X: {rest} wide at rest, {held} held");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-990001") == null, 5000), "the banner stays:\n" + Said(app));
    }

    /// A button of Mantle's own banner is told to who put the banner up.
    [TestMethod]
    public void A_press_on_a_button_of_Mantles_own_banner_answers()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-own",
            """{"cmd":"testOwn","key":"u","dnd":0,"quns":5,"title":"Mantle has news","body":"Its own card.","actions":[{"id":"ok","label":"OK","primary":true}]}""");
        FrameProbe.MoveTo(5, 5);
        Next(app, -1);
        Still(app, "toast--1");
        Point ok = Middle(El(app, "act--1-ok").BoundingRectangle);
        FrameProbe.MoveTo(ok.X, ok.Y);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(150);
        Mouse.Up(MouseButton.Left);
        Says(app, "card -1: \"ok\" answered");
        Fine(app);
    }

    /// "+N more" is a card of its own to the pointer: the same press, the same give.
    [TestMethod]
    public void A_press_on_the_more_button_opens_the_list()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-more", """{"cmd":"testShow","n":4,"sticky":true,"app":"Harbor Notes"}""");
        FrameProbe.MoveTo(5, 5);
        Second(app, "--test-surface=show:toasts");
        El(app, "more", 15000);
        Point more = Middle(Still(app, "more"));
        FrameProbe.MoveTo(more.X, more.Y);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(150);
        Mouse.Up(MouseButton.Left);
        Says(app, "\"+N more\": the list opened");
        Fine(app);
    }

    /// Another window takes the front while the button is down on a banner: the press still counts.
    [TestMethod]
    public void A_press_on_a_banner_outlives_another_window_taking_the_front()
    {
        using var on = new WindowsAnimations(true);
        using BarApp app = Up("toastspress-front", One);
        using var other = new Host.Fixture("Front taker", 60, 60, "pwsh.exe");
        using var plain = Plain();
        Next(app, 990001);
        Still(app, "toast-990001");
        Point at = Body(app, 990001);
        FrameProbe.MoveTo(at.X, at.Y);
        Assert.AreNotEqual(other.Hwnd, Win32.GetForegroundWindow(), "the other window is in front already");
        Mouse.Down(MouseButton.Left);
        Assert.IsTrue(ZOrder.Foreground(other.Hwnd), "the other window could not take the front");
        Mouse.Up(MouseButton.Left);
        Clicked(app, 990001);
        Fine(app);
    }

    // ---- what is asserted after every press ---------------------------------------------------------------------------------------

    /// Mantle is still there, nothing went unhandled, and the give was drawn rather than given up on.
    static void Fine(BarApp app)
    {
        Thread.Sleep(400);
        string log = AppLog.Of(app);
        Assert.IsFalse(log.Contains("UNHANDLED", StringComparison.Ordinal), "an unhandled error:\n" + Said(app));
        Assert.IsFalse(app.Proc.HasExited, "the press ended Mantle:\n" + Said(app));
        Assert.IsFalse(log.Contains("a press is not drawn", StringComparison.Ordinal), "the give was refused:\n" + Said(app));
    }

    /// The press got through, and the card shows what came of it: gone, or a line that says why nothing opened.
    static void Clicked(BarApp app, long id)
    {
        Says(app, $"card {id} clicked: ");
        if (AppLog.Of(app).Contains($"card {id} clicked: opened")) { Says(app, $"card {id} left (clicked)"); return; }
        Assert.IsTrue(Host.Until(() => Find(app, "note-" + id)?.Name.Length > 0, 4000), "nothing opened and the card does not say so:\n" + Said(app));
    }

    /// The card's width while it is held: .985 of 360 is 5 less.
    static int Given(BarApp app, Rectangle c, int rest)
    {
        int held = rest;
        bool gave = Host.Until(() => { held = Wide(c); return rest - held >= 3; }, 1500);
        Assert.IsTrue(gave && rest - held <= 9, $"the card does not give a little under the press: {rest} wide at rest, {held} held\n" + Said(app));
        return held;
    }

    /// How wide the card is drawn, from the screen: the dark run in the row through its middle, over the light plain window.
    static int Wide(Rectangle c)
    {
        int from = c.Left - 20, wide = Math.Min(c.Right + 8, FrameProbe.ScreenW) - from;
        byte[] p = Win32.Grab(from, c.Top + c.Height / 2, wide, 1);
        int Lum(int x) => (114 * p[x * 4] + 587 * p[x * 4 + 1] + 299 * p[x * 4 + 2]) / 1000;
        int ground = Lum(0), face = Lum(26);
        Assert.IsTrue(ground - face > 60, $"the card ({face}) does not stand out from the plain window ({ground})");
        var dark = Enumerable.Range(0, wide).Where(x => Lum(x) < (ground + face) / 2).ToList();
        return dark[^1] - dark[0] + 1;
    }

    // ---- how a banner is made and found (ToastsHandTests' ways) -------------------------------------------------------------------

    BarApp Up(string profile, params string[] steps) => Launch(profile, "dark", toasts: "[" + string.Join(",", steps) + "]");

    /// A plain light window over the whole work area, so what is dark on it is Mantle's.
    static Host.Fixture Plain()
    {
        var f = new Host.Fixture("Plain ground", 100, 100, "pwsh.exe");
        FrameProbe.Maximise(f.Hwnd, frame: true);
        Assert.IsTrue(ZOrder.Foreground(f.Hwnd), "the plain window could not be put in front");
        Assert.IsTrue(Host.Until(() => FrameProbe.GetWindowRect(f.Hwnd, out var r) && r.Right - r.Left > FrameProbe.ScreenW * 9 / 10, 5000), "the plain window is not maximised");
        Thread.Sleep(500);   // Windows' own maximise movement
        return f;
    }

    static void Next(BarApp app, long id)
    {
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => Find(app, "toast-" + id) != null, 15000, 50), $"banner {id} did not come:\n" + Said(app));
    }

    static Point Middle(Rectangle r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);
    static Point Body(BarApp app, long id) => Middle(El(app, "title-" + id).BoundingRectangle);

    static AutomationElement? Find(BarApp app, string id)
    {
        try {
            IntPtr h = Handle(app, Banners);
            return h == IntPtr.Zero ? null : Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId(id));
        } catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    static AutomationElement El(BarApp app, string id, int ms = 5000)
    {
        AutomationElement? e = Host.Until(() => Find(app, id), ms);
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
    static string Said(BarApp app) => string.Join("\n", AppLog.Of(app).Split('\n').Where(x => Regex.IsMatch(x, "toast|banner|card|UNHANDLED")).TakeLast(25));
}
