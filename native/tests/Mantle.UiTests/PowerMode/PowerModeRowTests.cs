using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mantle.UiTests.QuickSettings;

namespace Mantle.UiTests.PowerModes;

/// <summary>
/// The Power mode row's plan half and its keys, over the MANTLE_TEST_QS fixture (nothing of Windows is read or changed):
/// off the Balanced plan the installed plans are the control and a refused one says why (BAR-740, 741), on Balanced they sit
/// behind their button (BAR-742), and the arrow keys, Home and End move the choice (BAR-734). MANTLE_TEST_QS_KEYS=1 lets the
/// test panel take the keyboard (a CI runner only).
/// </summary>
[TestClass]
public class PowerModeRowTests
{
    const string PlainPart = "\"powermode\":{\"ok\":true,\"mode\":\"balanced\",\"inForce\":\"balanced\",\"available\":true,\"settable\":true,\"source\":\"ac\",\"saver\":false,\"reason\":null},";
    const string Refused = "this is a test run, so Windows was not changed";

    static string Plans(bool onBalanced)
        => "\"plans\":[{\"guid\":\"11111111-1111-4111-8111-111111111111\",\"name\":\"Balanced\",\"active\":" + (onBalanced ? "true" : "false") + ",\"balanced\":true}," +
           "{\"guid\":\"22222222-2222-4222-8222-222222222222\",\"name\":\"High performance\",\"active\":" + (onBalanced ? "false" : "true") + "}]";

    static string Fixture(bool onBalanced)
    {
        string part = "\"powermode\":{\"ok\":true,\"mode\":\"balanced\",\"inForce\":\"balanced\",\"available\":" + (onBalanced ? "true" : "false") +
            ",\"settable\":true,\"source\":\"ac\",\"saver\":false,\"reason\":null," + Plans(onBalanced) + "},";
        Assert.IsTrue(QuickSettingsTests.Fixture.Contains(PlainPart, StringComparison.Ordinal), "the shared fixture's power mode part changed; this test replaces it");
        return QuickSettingsTests.Fixture.Replace(PlainPart, part, StringComparison.Ordinal);
    }

    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";
    static void Has(string dir, string needle, string why, int ms = 8000) => Host.LogContains(() => FrameProbe.Log(dir), needle, why, ms);

    static AutomationElement? Find(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));

    static AutomationElement El(AutomationElement w, string id, int ms = 3000)
    {
        var e = Host.Until(() => Find(w, id), ms);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    /// Opens quick settings, then More settings, where the row lives.
    static AutomationElement OpenRow(BarApp app, string dir)
    {
        Has(dir, "qs: a --test run with MANTLE_TEST_QS", "the fixture was not taken", 15000);
        QsClick.Click(app.Find("bar.volume"));
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 5000), "quick settings did not open");
        Has(dir, "pop-up Quick settings: shown at", "quick settings never said it was on screen");
        var w = Host.Uia.FromHandle(h);
        QsClick.Click(El(w, "qs.more.row"));
        Has(dir, "qs: the More settings view opened", "More settings did not open", 5000);
        return w;
    }

    static Dictionary<string, string> Env(bool onBalanced) => new() { ["MANTLE_TEST_QS"] = Fixture(onBalanced), ["MANTLE_TEST_QS_KEYS"] = "1" };

    [TestMethod]
    public void Off_balanced_the_plans_are_listed_and_a_refused_one_says_why()
    {
        string dir = FrameProbe.NewDir("powermode-plans");
        using var app = BarApp.Launch("powermode-plans", "light", env: Env(false), extra: new[] { "--bench-out=" + dir });
        var w = OpenRow(app, dir);

        var bal = El(w, "qs.powermode.plan.0", 6000);
        var high = El(w, "qs.powermode.plan.1");
        Assert.AreEqual("Balanced", bal.Name);
        Assert.AreEqual("High performance", high.Name);
        Assert.AreEqual("chosen", Status(high), "the plan in use is not the chosen one");
        Assert.AreEqual("High performance (current)", Help(high));
        Assert.AreEqual("Balanced — switch to this plan. Power modes work on this plan", Help(bal));
        Assert.IsNull(Find(w, "qs.powermode.performance"), "the mode switch is still drawn although no mode applies on this plan");
        Assert.IsNull(Find(w, "qs.powermode.plan-toggle"), "the plans have a button although they are the control");

        QsClick.Click(bal);
        Has(dir, "powermode: plan (dry run): refused (" + Refused + ")", "the plan was not asked for");
        Assert.IsTrue(Host.Until(() => Find(w, "qs.powermode.plan-note")?.Name == "Power plan did not change: " + Refused + ".", 3000), "the row did not say why the plan stayed");
        Assert.IsTrue(Host.Until(() => Status(El(w, "qs.powermode.plan.1")) == "chosen", 3000), "the choice did not spring back to the plan in use");
        Assert.AreEqual("", Status(El(w, "qs.powermode.plan.0")), "two plans are chosen");
    }

    [TestMethod]
    public void On_balanced_the_plans_open_and_close_from_their_button()
    {
        string dir = FrameProbe.NewDir("powermode-toggle");
        using var app = BarApp.Launch("powermode-toggle", "dark", env: Env(true), extra: new[] { "--bench-out=" + dir });
        var w = OpenRow(app, dir);

        var toggle = El(w, "qs.powermode.plan-toggle", 6000);
        Assert.AreEqual("Plan: Balanced", toggle.Name);
        Assert.AreEqual("closed", Status(toggle));
        Assert.AreEqual("chosen", Status(El(w, "qs.powermode.balanced")), "the mode switch is not drawn on the Balanced plan");
        Assert.IsNull(Find(w, "qs.powermode.plan.0"), "the plans are open before their button was pressed");

        QsClick.Click(toggle);
        Assert.IsTrue(Host.Until(() => Find(w, "qs.powermode.plan.1") != null, 3000), "the plans did not open");
        toggle = El(w, "qs.powermode.plan-toggle");
        Assert.AreEqual("Hide power plans", toggle.Name);
        Assert.AreEqual("open", Status(toggle));

        QsClick.Click(toggle);
        Assert.IsTrue(Host.Until(() => Find(w, "qs.powermode.plan.1") == null, 3000), "the plans did not close");
        Assert.AreEqual("Plan: Balanced", El(w, "qs.powermode.plan-toggle").Name);
    }

    [TestMethod]
    public void The_arrow_keys_move_the_power_mode()
    {
        string dir = FrameProbe.NewDir("powermode-keys");
        using var app = BarApp.Launch("powermode-keys", "light", env: Env(true), extra: new[] { "--bench-out=" + dir });
        var w = OpenRow(app, dir);

        // the panel takes no keyboard of its own: Game mode's Details takes it for a test run, then the mode in use, the
        // one tab stop of the switch, gets the focus
        QsClick.Click(El(w, "qs.gamemode.more", 6000));
        Has(dir, "qs: game mode row: details took the keyboard (test)", "the test panel did not take the keyboard");
        var bal = El(w, "qs.powermode.balanced", 6000);
        bal.Focus();
        Assert.IsTrue(Host.Until(() => El(w, "qs.powermode.balanced").Properties.HasKeyboardFocus.ValueOrDefault, 3000), "the chosen mode does not take the keyboard");
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Has(dir, "powermode: set performance (dry run): refused (" + Refused + ")", "Right did not ask for the next mode");
        Assert.IsTrue(Host.Until(() => Find(w, "qs.powermode.note")?.Name == "Power mode did not change: " + Refused + ".", 3000), "the row did not say why the mode stayed");
        Assert.AreEqual("chosen", Status(El(w, "qs.powermode.balanced")), "the mode moved although Windows was not changed");
    }
}
