using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.Clips;
using Mantle.UiTests.QuickSettings;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Toasts;

/// <summary>
/// The bottom-right corner is shared: a notification banner that is up moves above the screenshot card or Clips' record panel when
/// one of them comes, and back down when it goes. The banner is toasts.testShow's (no Windows toast behind it), a sticky one, so it
/// is still there when the corner is free again. What is measured is where the cards stand on the screen, by UI Automation.
/// </summary>
[TestClass]
public class ToastsCornerTests : ClipsKit
{
    const string Banners = "Mantle notifications";
    const string Banner = """[{"cmd":"testShow","n":1,"sticky":true,"title":"Build finished","body":"All checks passed."}]""";

    [TestMethod]
    public void A_banner_stands_above_the_screenshot_card_and_comes_down_when_it_goes()
    {
        string card = """{"card":{"kind":"text","title":"Copied 3 lines","preview":"Meeting moved to Thursday, room 204","status":"Plain text on the clipboard","life":120000}}""";
        using var app = new ShotCardApp("toastscard", ShotCardApp.Steps(card), "dark", env: new Dictionary<string, string> { ["MANTLE_TEST_TOASTS"] = Banner });
        Rectangle alone = Up(app.App);
        app.Card();
        Rectangle at = app.Rect();
        Assert.IsTrue(at.IntersectsWith(alone), $"the card ({at}) does not come where the banner stood ({alone}), so this proves nothing");
        Above(app.App, at, "the screenshot card");
        Host.Screenshot("toasts-corner-card-dark");
        app.Click("shot.card.close");
        Assert.IsTrue(Host.Until(() => app.Shown() == IntPtr.Zero, 8000), "the card did not close:\n" + app.Tail());
        Down(app.App, alone, "the screenshot card");
    }

    [TestMethod]
    public void A_banner_stands_above_the_record_panel_and_comes_down_when_it_goes()
    {
        using BarApp app = Launch("toastspanel", "light", toasts: Banner);
        using var front = new Host.Fixture("Notes - Harbor", 120, 120, "pwsh.exe");
        Assert.IsTrue(ZOrder.Foreground(front.Hwnd), "the test's own app could not be put in front");
        Rectangle alone = Up(app);
        OpenPanel(app);
        Rectangle at = At(app, PanelTitle, "clips.rec.card");
        Assert.IsTrue(at.IntersectsWith(alone), $"the panel ({at}) does not come where the banner stood ({alone}), so this proves nothing");
        Above(app, at, "the record panel");
        Host.Screenshot("toasts-corner-panel-light");
        Press(app, PanelTitle, "clips.rec.close");
        Assert.IsTrue(Host.Until(() => Handle(app, PanelTitle) == IntPtr.Zero, 8000), "the panel did not close:\n" + Tail(app));
        Down(app, alone, "the record panel");
    }

    /// BAR-127: a pop-up of the bar that opens under a banner lifts it, and it comes down again when the pop-up closes.
    [TestMethod]
    public void A_banner_makes_room_for_an_open_pop_up_of_the_bar_and_comes_down_when_it_closes()
    {
        using BarApp app = Launch("toastspopup", "dark", toasts: Banner);
        Rectangle alone = Up(app);
        IntPtr h = IntPtr.Zero;
        bool Showing() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings"));
        Assert.IsTrue(QsClick.Until(app.Find("bar.volume"), Showing, 3000), "quick settings did not open:\n" + Said(app));
        Rectangle r = default, at = default;
        Assert.IsTrue(Host.Until(() => { at = Host.Uia.FromHandle(h).BoundingRectangle; return !(r = Now(app)).IsEmpty && r.Bottom <= at.Top; }, 5000, 100),
            $"the banner ({r}) is not above quick settings ({at}):\n{Said(app)}");
        StringAssert.Contains(AppLog.Of(app), "banners moved: a pop-up of the bar is open (now above ");
        Host.Screenshot("toasts-corner-popup-dark");
        Assert.IsTrue(QsClick.Until(app.Find("bar.volume"), () => !Showing(), 3000), "quick settings did not close");
        Assert.IsTrue(Host.Until(() => (r = Now(app)).Bottom >= alone.Bottom, 5000), $"the banner ({r}) did not come back down to {alone}:\n{Said(app)}");
    }

    /// The banner's card on the screen, at rest.
    static Rectangle Up(BarApp app)
    {
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => !Now(app).IsEmpty, 15000), "no banner came:\n" + Said(app));
        return Still(app);
    }

    static Rectangle Now(BarApp app)
    {
        try {
            IntPtr h = Handle(app, Banners);
            if (h == IntPtr.Zero) return default;
            foreach (AutomationElement e in Host.Uia.FromHandle(h).FindAllDescendants())
                if (Regex.IsMatch(e.Properties.AutomationId.ValueOrDefault ?? "", @"^toast-\d+$")) return e.BoundingRectangle;
        } catch (Exception e) when (BarApp.Gone(e)) { }
        return default;
    }

    /// The same place twice, 200 ms apart.
    static Rectangle Still(BarApp app)
    {
        Rectangle last = default;
        Assert.IsTrue(Host.Until(() => { Rectangle r = Now(app); bool same = !r.IsEmpty && r == last; last = r; return same; }, 6000, 200), "the banner does not come to rest:\n" + Said(app));
        return last;
    }

    static void Above(BarApp app, Rectangle what, string name)
    {
        Rectangle r = default;
        Assert.IsTrue(Host.Until(() => !(r = Now(app)).IsEmpty && r.Bottom <= what.Top, 5000), $"the banner ({r}) is not above {name} ({what}):\n{Said(app)}");
        r = Still(app);
        Assert.IsTrue(r.Bottom <= what.Top && what.Top - r.Bottom < 60, $"the banner ({r}) is not just above {name} ({what}):\n{Said(app)}");
        StringAssert.Contains(AppLog.Of(app), $"banners moved: {name} is up (now above ");
    }

    static void Down(BarApp app, Rectangle alone, string name)
    {
        Rectangle r = default;
        Assert.IsTrue(Host.Until(() => (r = Now(app)) == alone, 5000), $"the banner ({r}) did not come back to where it stood ({alone}):\n{Said(app)}");
        StringAssert.Contains(AppLog.Of(app), $"banners moved: {name} went (now above ");
    }

    static string Said(BarApp app) => string.Join("\n", AppLog.Of(app).Split('\n').Where(x => x.Contains("toast") || x.Contains("banner") || x.Contains("card")).TakeLast(25));
}
