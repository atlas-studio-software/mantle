using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Updates;

/// <summary>
/// "A new Mantle is out" as a person meets it: Look now in Settings, the banner and its buttons, the tray's row, the switch.
/// GitHub is a small server of the test's own on 127.0.0.1 and every release is made up. A test run opens no browser, which is
/// also how the "could not open the link" card is reached. Windows' quiet state is stood in for, so the runner's own never matters.
/// </summary>
[TestClass]
public class UpdatesTests
{
    const string Banners = "Mantle notifications", Tag = PretendGitHub.Tag, TrayRow = "Update Mantle to " + Tag;
    const string Last = "settings.group.about.updates.last", Named = "settings.group.about.updates.offer", Looks = "settings.group.about.updates.on", Look = "settings.row.about.updates.look", Offer = "settings.row.about.updates.offer", Switch = "settings.row.about.updates.on";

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
        using var k = Up(hub, "updates-offer-" + theme, theme);
        Assert.IsFalse(Tray(k).Contains(TrayRow), "the tray offers a version nobody has looked for");
        k.Press(Look);
        long id = Card(k, $"Mantle {Tag} is out");
        Assert.IsTrue(Text(k, "body-" + id).Contains("Mantle 9. Download Mantle-Setup.exe and run it. It closes Mantle, installs the new version and starts it again."), "the banner says: " + Text(k, "body-" + id));
        foreach (var (act, says) in new[] { ("download", "Download"), ("page", "Release page"), ("later", "Later") })
            Assert.AreEqual(says, Text(k, $"act-{id}-{act}"));
        Rectangle card = Still(k, "toast-" + id);
        foreach (var act in new[] { "download", "page", "later" }) Assert.IsTrue(card.Contains(El(k, $"act-{id}-{act}").BoundingRectangle), $"the {act} button is outside the banner");
        Host.Screenshot("updates-banner-" + theme);
        Assert.IsTrue(Tray(k).Contains(TrayRow), "the tray has no row for it: " + Tray(k));

        El(k, $"act-{id}-later").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => CardId(k, "is out") == null, 5000), "Later left the banner up:\n" + k.Tail());
        Assert.IsTrue(Host.Until(() => k.Saved("updates", "laterTag") == $"\"{Tag}\"", 5000), "Later was not kept: " + k.Saved("updates", "laterTag"));
        Assert.IsTrue(Tray(k).Contains(TrayRow), "Later took the tray's row away");

        Second(k, "--test-tray=update");
        Card(k, $"Mantle {Tag} is out");
        Assert.AreEqual(1, hub.Asked, "showing it again asked GitHub again");
    }

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void A_download_that_cannot_be_opened_says_why_and_gives_the_link(string theme)
    {
        using var hub = new PretendGitHub("updates-link-" + theme);
        using var k = Up(hub, "updates-link-" + theme, theme);
        k.Press(Look);
        El(k, $"act-{Card(k, $"Mantle {Tag} is out")}-download").AsButton().Invoke();
        long id = Card(k, $"Mantle could not open the download for {Tag}");
        Assert.IsTrue(Text(k, "body-" + id).Contains("A test run opens nothing in Windows"), "the reason is missing: " + Text(k, "body-" + id));
        Assert.IsTrue(Text(k, "detail-" + id).Contains($"https://example.test/mantle/{Tag}/Mantle-Setup.exe"), "the link is missing: " + Text(k, "detail-" + id));
        Still(k, "toast-" + id);
        Host.Screenshot("updates-link-failed-" + theme);
        El(k, $"act-{id}-ok").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => CardId(k, "could not open") == null, 5000), "OK left the card up:\n" + k.Tail());
        Assert.IsTrue(Tray(k).Contains(TrayRow), "the release cannot be reached any more");
    }

    [TestMethod]
    public void A_release_without_the_installer_offers_its_page_only()
    {
        using var hub = new PretendGitHub("updates-page", installer: false);
        using var k = Up(hub, "updates-page", "light");
        k.Press(Look);
        long id = Card(k, $"Mantle {Tag} is out");
        Assert.AreEqual("Open release page", Text(k, $"act-{id}-page"));
        Assert.IsNull(Find(k, $"act-{id}-download"), "there is a Download button with nothing to download");
        Assert.IsTrue(Text(k, "body-" + id).Contains("has no Mantle-Setup.exe yet"), "the banner does not say why: " + Text(k, "body-" + id));
    }

    [TestMethod]
    [DataRow("light"), DataRow("dark")]
    public void Settings_say_when_Mantle_last_looked_show_the_offer_again_and_switch_the_looking_off(string theme)
    {
        using var hub = new PretendGitHub("updates-settings-" + theme);
        using var k = Up(hub, "updates-settings-" + theme, theme);
        Assert.IsTrue(Host.Until(() => k.Name(Last) == "Not looked yet", 5000), "before any look: " + k.Name(Last));
        Assert.IsNull(k.Try(Offer), "there is a new Mantle before anybody looked");
        k.Turns(Switch, true, "at first");
        Assert.IsTrue(Help(k, Looks).Contains("It asks GitHub for the latest release"), "the switch does not say what it does: " + Help(k, Looks));

        // no usable answer: the row says it in words and Look now can be pressed again
        hub.Broken = true;
        k.Press(Look);
        Assert.IsTrue(Host.Until(() => Help(k, Last).StartsWith("Couldn't check for updates: ", StringComparison.Ordinal), 8000), $"a failed look reads \"{k.Name(Last)}\", \"{Help(k, Last)}\"\n{k.Tail()}");
        k.See(Last);
        Host.Screenshot("updates-settings-failed-" + theme);
        hub.Broken = false;
        Assert.IsTrue(Host.Until(() => k.El(Look).IsEnabled, 5000), "Look now stays off after a failed look");
        k.Press(Look);
        Assert.IsTrue(Host.Until(() => k.Name(Last).StartsWith("Last looked ", StringComparison.Ordinal) && Help(k, Last) == "There is a new version", 8000), $"after the look: \"{k.Name(Last)}\", \"{Help(k, Last)}\"\n{k.Tail()}");
        Assert.IsTrue(Host.Until(() => k.Name(Named) == $"Mantle {Tag} is out", 5000), "the offer's row reads: " + k.Name(Named));
        Still(k, "toast-" + Card(k, "is out"));
        Host.Screenshot("updates-settings-offer-" + theme);

        // the banner again, from here
        El(k, $"act-{Card(k, "is out")}-later").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => CardId(k, "is out") == null, 5000));
        k.Press(Offer);
        Card(k, $"Mantle {Tag} is out");

        // off: the banner, the tray's row and the offer go, and the page says so
        k.El(Switch).Patterns.Toggle.Pattern.Toggle();   // not the mouse: on a small screen the banner may lie over the page
        k.Turns(Switch, false, "switched off");
        Assert.IsTrue(Host.Until(() => k.Switch("updates") == "false", 5000), "the switch is not saved: " + k.Switch("updates"));
        Assert.IsTrue(Host.Until(() => CardId(k, "is out") == null && k.Try(Offer) == null, 5000), "the offer stays while the checks are off:\n" + k.Tail());
        Assert.IsFalse(Tray(k).Contains(TrayRow), "the tray still offers it: " + Tray(k));
        Assert.IsTrue(Host.Until(() => Help(k, Last) == "Update checks are turned off", 5000), "the page does not say it is off: " + Help(k, Last));
        Assert.IsFalse(k.El(Look).IsEnabled, "Look now can be pressed while the checks are off");
        Assert.AreEqual(2, hub.Asked, "something asked by itself");
        k.Press(Switch);
        k.Turns(Switch, true, "switched on again");
    }

    // ---- how it is started and read ------------------------------------------------------------------------------------------

    /// Settings open at About Mantle, with Windows' quiet state stood in for by a card of the test's own that is taken away again.
    static SettingsRig Up(PretendGitHub hub, string profile, string theme)
    {
        var env = hub.Env;
        env["MANTLE_TEST_TOASTS"] = """[{"cmd":"testOwn","key":"quiet","dnd":0,"quns":5,"title":"Not quiet"},{"cmd":"testOwn","key":"quiet","drop":true}]""";
        var k = new SettingsRig(profile, theme, madeUp: false, env: env);
        try
        {
            Second(k, "--test-surface=show:toasts");
            Card(k, "Not quiet");
            Second(k, "--test-surface=show:toasts");
            Assert.IsTrue(Host.Until(() => CardId(k, "Not quiet") == null, 8000), "the test's own card stays:\n" + k.Tail());
            k.Open();
            k.Press("settings.side.about");
            k.Heading("About Mantle");
            k.El(Look, 8000);
            return k;
        }
        catch { k.Dispose(); throw; }
    }

    static void Second(SettingsRig k, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={k.App.Profile}", $"--user-data={k.Ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(20000), "the second start (" + arg + ") did not exit in 20 s");
    }

    /// The tray's rows as the app has them now.
    static string Tray(SettingsRig k)
    {
        int had = Count(k.Log);
        Second(k, "--test-tray");
        Assert.IsTrue(Host.Until(() => Count(k.Log) > had, 5000), "the tray's rows were not said:\n" + k.Tail());
        return Regex.Matches(k.Log, TrayLine)[^1].Value;
    }
    /// The rows joined by " | ". The first one is Mantle's health, whose words are the machine's own: a runner may have something to look at.
    const string TrayLine = @"test-tray: [^\r\n]* \| [^\r\n]*";
    static int Count(string log) => Regex.Matches(log, TrayLine).Count;

    static string Help(SettingsRig k, string id)
    {
        try { return k.Try(id)?.Properties.HelpText.ValueOrDefault ?? ""; }
        catch (Exception e) when (BarApp.Gone(e)) { return ""; }
    }

    static AutomationElement? Window(SettingsRig k)
    {
        IntPtr h = Win32.WindowsOf(k.App.Proc.Id, Banners).Where(Win32.IsWindowVisible).FirstOrDefault();
        return h == IntPtr.Zero ? null : Host.Uia.FromHandle(h);
    }

    static AutomationElement? Find(SettingsRig k, string id)
    {
        try { return Window(k)?.FindFirstDescendant(cf => cf.ByAutomationId(id)); }
        catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    static AutomationElement El(SettingsRig k, string id)
    {
        AutomationElement? e = Host.Until(() => Find(k, id), 5000);
        Assert.IsNotNull(e, $"\"{id}\" is not on the banner:\n" + k.Tail());
        return e!;
    }

    static string Text(SettingsRig k, string id) => El(k, id).Name;

    /// The number of the banner whose title has these words, null when there is none.
    static object? CardId(SettingsRig k, string words)
    {
        try
        {
            foreach (var e in Window(k)?.FindAllDescendants() ?? [])
                if (e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("title-", StringComparison.Ordinal) && e.Name.Contains(words, StringComparison.Ordinal))
                    return long.Parse(id["title-".Length..], System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (BarApp.Gone(e)) { }
        return null;
    }

    static long Card(SettingsRig k, string words)
    {
        object? id = Host.Until(() => CardId(k, words), 15000);
        Assert.IsNotNull(id, $"no banner says \"{words}\":\n" + k.Tail());
        return (long)id!;
    }

    static Rectangle Still(SettingsRig k, string id)
    {
        Rectangle last = default;
        Assert.IsTrue(Host.Until(() => { Rectangle r = Find(k, id)?.BoundingRectangle ?? default; bool same = !r.IsEmpty && r == last; last = r; return same; }, 6000, 200), $"\"{id}\" does not come to rest:\n" + k.Tail());
        return last;
    }
}
