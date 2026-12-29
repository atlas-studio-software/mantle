using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.GameMode;

/// <summary>
/// BAR-814: the three options under Details (ui/bar/gamemode.js opts): each one is a real checkbox, a press reaches the
/// feature, the feature says what it switched, and the row's own words follow. A --test run writes nothing to Windows.
/// </summary>
[TestClass]
public class GameModeOptionsTests
{
    static void ClickEl(AutomationElement e) { var r = e.BoundingRectangle; ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2); Thread.Sleep(350); }
    static void Has(string dir, string needle, string why, int ms = 8000) => Host.LogContains(() => FrameProbe.Log(dir), needle, why, ms);

    static AutomationElement El(AutomationElement w, string id, int ms = 3000)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), ms);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    static bool Ticked(AutomationElement w, string id) => El(w, id).Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;

    /// <summary>The tick box sits at the left of its row, so the press goes there (the label may be wider than the pop-up).</summary>
    static void Press(AutomationElement w, string id)
    {
        var e = El(w, id);
        if (e.Patterns.ScrollItem.TryGetPattern(out var p)) { p.ScrollIntoView(); Thread.Sleep(250); }
        var r = El(w, id).BoundingRectangle;
        ZOrder.Click(r.Left + 16, r.Top + r.Height / 2);
        Thread.Sleep(350);
    }

    [TestMethod]
    public void Each_option_under_Details_is_switched_by_its_tick_box_and_the_row_says_the_new_state()
    {
        string dir = FrameProbe.NewDir("gamemode-options");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch("gamemode-options", "light", env: env, extra: new[] { "--bench-out=" + dir });
        ClickEl(app.Find("bar.volume"));
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open");
        Has(dir, "pop-up Quick settings: shown at", "quick settings never said it was on screen");
        var w = Host.Uia.FromHandle(h);
        var row = El(w, "qs.more.row");
        Host.Until(() => { var a = row.BoundingRectangle; Thread.Sleep(150); return a == row.BoundingRectangle; }, 3000);   // the entrance has ended
        QsClick.Until(row, () => FrameProbe.Log(dir).Contains("qs: the More settings view opened", StringComparison.Ordinal), 3000);
        Has(dir, "qs: the More settings view opened", "More settings did not open", 500);   // the failure, with the log's end
        Assert.IsTrue(Host.Until(() => El(w, "qs.gamemode.switch").Name == "Game mode: Turn on", 5000), "the row never heard the feature");
        ClickEl(El(w, "qs.gamemode.more"));
        Has(dir, "qs: game mode row: details open", "Details did not open");

        Assert.AreEqual("Turn on by itself for games", El(w, "qs.gamemode.opt.auto").Name);
        Assert.AreEqual("Lift Energy saver while gaming on battery", El(w, "qs.gamemode.opt.liftSaver").Name);
        Assert.AreEqual("Boost: free memory and power for the game", El(w, "qs.gamemode.opt.boost").Name);
        Assert.IsTrue(Ticked(w, "qs.gamemode.opt.auto"), "it does not turn on by itself out of the box");
        Assert.IsFalse(Ticked(w, "qs.gamemode.opt.liftSaver"), "Energy saver is lifted without being asked");

        Press(w, "qs.gamemode.opt.auto");
        Has(dir, "gamemode: automatic: false", "the feature did not hear the first option");
        Has(dir, "qs: game mode row: auto off", "the row did not say its first option changed");
        Assert.IsTrue(Host.Until(() => El(w, "qs.gamemode.sub").Name == "Off · starts only by hand", 5000), $"the row says \"{El(w, "qs.gamemode.sub").Name}\"");
        Assert.IsFalse(Ticked(w, "qs.gamemode.opt.auto"), "the box is still ticked");

        Press(w, "qs.gamemode.opt.liftSaver");
        Has(dir, "gamemode: lift Energy saver while gaming: true", "the feature did not hear the second option");
        Assert.IsTrue(Host.Until(() => Ticked(w, "qs.gamemode.opt.liftSaver"), 3000), "the second box is not ticked");

        bool boost = Ticked(w, "qs.gamemode.opt.boost");
        Press(w, "qs.gamemode.opt.boost");
        Has(dir, "gamemode: boost: switched " + (boost ? "off" : "on"), "the feature did not hear the third option");
        Assert.IsTrue(Host.Until(() => Ticked(w, "qs.gamemode.opt.boost") != boost, 3000), "the third box did not change");

        Press(w, "qs.gamemode.opt.auto");
        Has(dir, "gamemode: automatic: true", "the first option did not come back on");
        Assert.IsTrue(Host.Until(() => El(w, "qs.gamemode.sub").Name == "Off · starts with your games", 5000), $"the row says \"{El(w, "qs.gamemode.sub").Name}\"");
        Host.Screenshot("gamemode-options-light");
    }
}
