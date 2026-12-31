using System.Drawing;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Mantle.UiTests.Updates.UpdatesOnScreen;

namespace Mantle.UiTests.Updates;

/// <summary>
/// "A new Mantle is out" as a person meets it: Look now in Settings, the banner and its buttons, the tray's row, the switch.
/// GitHub is a small server of the test's own on 127.0.0.1 and every release is made up. A test run opens no browser, which is
/// also how the "could not open the link" card is reached. Windows' quiet state is stood in for, so the runner's own never matters.
/// </summary>
[TestClass]
public class UpdatesTests
{
    const string Tag = PretendGitHub.Tag;
    const string Looks = "about.updates.on", Switch = "settings.row.about.updates.on";

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot(TestContext.TestName ?? "updates");
        Host.KillAll();
    }

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void Look_now_finds_a_new_Mantle_and_its_banner_goes_with_Later_and_comes_back_from_the_tray(string theme)
    {
        using var hub = new PretendGitHub("updates-offer-" + theme);
        using var k = OpenAbout(hub, "updates-offer-" + theme, theme);
        Assert.IsFalse(Tray(k.App).Contains(TrayRow), "the tray offers a version nobody has looked for");
        k.Press(Look);
        long id = Card(k.App, $"Mantle {Tag} is out");
        Assert.IsTrue(Text(k.App, "body-" + id).Contains("Mantle 9. Download Mantle-Setup.exe and run it. It closes Mantle, installs the new version and starts it again."), "the banner says: " + Text(k.App, "body-" + id));
        foreach (var (act, says) in new[] { ("download", "Download"), ("page", "Release page"), ("later", "Later") })
            Assert.AreEqual(says, Text(k.App, $"act-{id}-{act}"));
        Rectangle card = Still(k.App, "toast-" + id);
        foreach (var act in new[] { "download", "page", "later" }) Assert.IsTrue(card.Contains(El(k.App, $"act-{id}-{act}").BoundingRectangle), $"the {act} button is outside the banner");
        Host.Screenshot("updates-banner-" + theme);
        Assert.IsTrue(Tray(k.App).Contains(TrayRow), "the tray has no row for it: " + Tray(k.App));

        El(k.App, $"act-{id}-later").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => CardId(k.App, "is out") == null, 5000), "Later left the banner up:\n" + k.Tail());
        Assert.IsTrue(Host.Until(() => k.Saved("updates", "laterTag") == $"\"{Tag}\"", 5000), "Later was not kept: " + k.Saved("updates", "laterTag"));
        Assert.IsTrue(Tray(k.App).Contains(TrayRow), "Later took the tray's row away");

        Second(k.App, "--test-tray=update");
        Card(k.App, $"Mantle {Tag} is out");
        Assert.AreEqual(1, hub.Asked, "showing it again asked GitHub again");
    }

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void A_download_that_cannot_be_opened_says_why_and_gives_the_link(string theme)
    {
        using var hub = new PretendGitHub("updates-link-" + theme);
        using var k = OpenAbout(hub, "updates-link-" + theme, theme);
        k.Press(Look);
        El(k.App, $"act-{Card(k.App, $"Mantle {Tag} is out")}-download").AsButton().Invoke();
        long id = Card(k.App, $"Mantle could not open the download for {Tag}");
        Assert.IsTrue(Text(k.App, "body-" + id).Contains("A test run opens nothing in Windows"), "the reason is missing: " + Text(k.App, "body-" + id));
        Assert.IsTrue(Text(k.App, "detail-" + id).Contains($"https://example.test/mantle/{Tag}/Mantle-Setup.exe"), "the link is missing: " + Text(k.App, "detail-" + id));
        Still(k.App, "toast-" + id);
        Host.Screenshot("updates-link-failed-" + theme);
        El(k.App, $"act-{id}-ok").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => CardId(k.App, "could not open") == null, 5000), "OK left the card up:\n" + k.Tail());
        Assert.IsTrue(Tray(k.App).Contains(TrayRow), "the release cannot be reached any more");
    }

    [TestMethod]
    public void A_release_without_the_installer_offers_its_page_only()
    {
        using var hub = new PretendGitHub("updates-page", installer: false);
        using var k = OpenAbout(hub, "updates-page", "light");
        k.Press(Look);
        long id = Card(k.App, $"Mantle {Tag} is out");
        Assert.AreEqual("Open release page", Text(k.App, $"act-{id}-page"));
        Assert.IsNull(Find(k.App, $"act-{id}-download"), "there is a Download button with nothing to download");
        Assert.IsTrue(Text(k.App, "body-" + id).Contains("has no Mantle-Setup.exe yet"), "the banner does not say why: " + Text(k.App, "body-" + id));
    }

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void Settings_say_when_Mantle_last_looked_show_the_offer_again_and_switch_the_looking_off(string theme)
    {
        using var hub = new PretendGitHub("updates-settings-" + theme);
        using var k = OpenAbout(hub, "updates-settings-" + theme, theme);
        Assert.IsTrue(Host.Until(() => k.Name(Last) == "Not looked yet", 5000), "before any look: " + k.Name(Last));
        Assert.IsNull(k.Try(Offer), "there is a new Mantle before anybody looked");
        k.Turns(Switch, true, "at first");
        Assert.IsTrue(Help(k, Looks).Contains("It asks GitHub for the latest release"), "the switch does not say what it does: " + Help(k, Looks));

        // no usable answer: the row says it in words and Look now can be pressed again
        hub.Broken = true;
        k.Press(Look);
        Assert.IsTrue(Host.Until(() => Help(k, LastRow).StartsWith("Couldn't check for updates: ", StringComparison.Ordinal), 8000), $"a failed look reads \"{k.Name(Last)}\", \"{Help(k, LastRow)}\"\n{k.Tail()}");
        k.See(Last);
        Host.Screenshot("updates-settings-failed-" + theme);
        hub.Broken = false;
        Assert.IsTrue(Host.Until(() => k.El(Look).IsEnabled, 5000), "Look now stays off after a failed look");
        k.Press(Look);
        Assert.IsTrue(Host.Until(() => k.Name(Last).StartsWith("Last looked ", StringComparison.Ordinal) && Help(k, LastRow) == "There is a new version", 8000), $"after the look: \"{k.Name(Last)}\", \"{Help(k, LastRow)}\"\n{k.Tail()}");
        Assert.IsTrue(Host.Until(() => k.Name(Named) == $"Mantle {Tag} is out", 5000), "the offer's row reads: " + k.Name(Named));
        Still(k.App, "toast-" + Card(k.App, "is out"));
        Host.Screenshot("updates-settings-offer-" + theme);

        // the banner again, from here
        El(k.App, $"act-{Card(k.App, "is out")}-later").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => CardId(k.App, "is out") == null, 5000));
        k.Press(Offer);
        Card(k.App, $"Mantle {Tag} is out");

        // off: the banner, the tray's row and the offer go, and the page says so
        k.El(Switch).Patterns.Toggle.Pattern.Toggle();   // not the mouse: on a small screen the banner may lie over the page
        k.Turns(Switch, false, "switched off");
        Assert.IsTrue(Host.Until(() => k.Switch("updates") == "false", 5000), "the switch is not saved: " + k.Switch("updates"));
        Assert.IsTrue(Host.Until(() => CardId(k.App, "is out") == null && k.Try(Offer) == null, 5000), "the offer stays while the checks are off:\n" + k.Tail());
        Assert.IsFalse(Tray(k.App).Contains(TrayRow), "the tray still offers it: " + Tray(k.App));
        Assert.IsTrue(Host.Until(() => Help(k, LastRow) == "Update checks are turned off", 5000), "the page does not say it is off: " + Help(k, LastRow));
        Assert.IsFalse(k.El(Look).IsEnabled, "Look now can be pressed while the checks are off");
        Assert.AreEqual(2, hub.Asked, "something asked by itself");
        k.Press(Switch);
        k.Turns(Switch, true, "switched on again");
    }
}
