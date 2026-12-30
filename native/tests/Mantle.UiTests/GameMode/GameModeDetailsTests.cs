using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.GameMode;

/// <summary>
/// The Game mode row's Details, in dark: Esc closes one thing at a time (Details first, then quick settings), and a double
/// click on the switch is one decision. Quick settings never takes the focus, so Esc reaches it by the watch every open
/// pop-up has; a --test run has that watch only with --test-popwatch. MANTLE_TEST_QS_KEYS=1 lets the panel take the
/// keyboard (a CI runner only).
/// </summary>
[TestClass]
public class GameModeDetailsTests
{
    [TestMethod]
    public void Esc_closes_Details_first_then_quick_settings_and_a_double_click_is_one_decision()
    {
        string dir = FrameProbe.NewDir("gamemode-details");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture, ["MANTLE_TEST_QS_KEYS"] = "1" };
        using var app = BarApp.Launch("gamemode-details", "dark", env: env, extra: new[] { "--bench-out=" + dir, "--test-popwatch" });
        Host.LogContains(() => FrameProbe.Log(dir), "pop-ups: the outside watch arms while one is open", "the watch that hears Esc is not there", 8000);
        var q = new GameModeQs(app, dir);

        q.Click("qs.gamemode.more");
        q.Has("qs: game mode row: details open", "Details did not open");
        q.El("qs.gamemode.row.none");
        q.Has("qs: game mode row: details took the keyboard (test)", "the test panel did not take the keyboard for Details");
        Host.Screenshot("gamemode-details-dark");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        q.Has("qs: game mode row: details closed (Esc); the focus is back on Details: yes", "Esc did not close Details (or the focus did not go back)");
        Assert.AreEqual("collapsed", q.Status("qs.gamemode.more"), "Details is not drawn closed after Esc");
        Thread.Sleep(400);
        Assert.IsTrue(FrameProbe.Showing(q.H), "Esc in Details closed quick settings");
        Assert.IsFalse(q.Log.Contains("pop-up Quick settings: closed (Esc)", StringComparison.Ordinal), "the pop-up heard the Esc too");

        int before = q.Count("qs: game mode row: switched ");
        var r = q.El("qs.gamemode.switch").BoundingRectangle;
        Mouse.DoubleClick(new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        q.Has("qs: game mode row: switched ", "the row did not hear the switch");
        Thread.Sleep(1500);
        Assert.AreEqual(before + 1, q.Count("qs: game mode row: switched "), "a double click on the switch sent more than one call");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        q.Has("pop-up Quick settings: closed (Esc)", "the second Esc did not close quick settings");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(q.H), 3000), "quick settings is still on screen after the second Esc");
    }
}
