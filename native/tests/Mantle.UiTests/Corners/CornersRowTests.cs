using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Corners;

/// <summary>
/// Quick settings' Hot corners row (Surfaces/Desktop/CornersRow.cs, ui/bar/corners.js) over the real [Feature("corners")]:
/// the four tiles laid out like the screen with the defaults, a tile opens its choices, a chip saves at once (in the TEST
/// profile's features\corners.json, never %APPDATA%\mantle) and the tile says the new action, the current chip just
/// closes, and one corner is open at a time. A --test run never reads the real cursor,
/// so no corner fires here; the row's words are the Core tests' (CornerRowTests).
/// </summary>
[TestClass]
public class CornersRowTests
{
    static void ClickEl(AutomationElement e) => QsClick.Click(e);   // the real click, with GlassTests' taskbar guard (QsClick)
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static void Has(string dir, string needle, string why, int ms = 8000) => Host.LogContains(() => FrameProbe.Log(dir), needle, why, ms);

    static AutomationElement El(AutomationElement w, string id, int ms = 3000)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), ms);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    /// The thing by its id once it lies still inside the panel. An open Details pushes the corners out of the scrolling view:
    /// the wheel over the panel brings them back, as a person would. The pointer goes there by a real move (WinUI hears nothing
    /// of a SetCursorPos jump) and rests on the scrolling view's own left edge, under the back arrow's: the panel's middle is
    /// the open Details' list, which scrolls by itself.
    static AutomationElement Reach(AutomationElement w, string id)
    {
        var e = El(w, id);
        bool In()
        {
            var r = e.BoundingRectangle; var p = w.BoundingRectangle;
            return r.Width > 0 && r.Height > 0 && r.Top >= p.Top && r.Bottom <= p.Bottom && !e.IsOffscreen;
        }
        bool Still() { var a = e.BoundingRectangle; Thread.Sleep(200); return a == e.BoundingRectangle; }
        Host.Until(Still, 3000);   // Details has unfolded
        var pop = w.BoundingRectangle;
        var at = new System.Drawing.Point((pop.Left + El(w, "qs.more.back").BoundingRectangle.Left) / 2, pop.Top + pop.Height / 2);
        QsClick.Clear(at, w.Properties.ProcessId.ValueOrDefault, "the left edge of More settings");
        FrameProbe.MoveTo(at.X, at.Y);
        Thread.Sleep(150);
        for (int i = 0; i < 20 && !In(); i++) { FrameProbe.Wheel(-1); Thread.Sleep(200); }
        Assert.IsTrue(In(), $"{id} cannot be scrolled into view (it is at {e.BoundingRectangle}, the panel at {w.BoundingRectangle}, the pointer at {Mouse.Position})");
        Host.Until(Still, 3000);
        return e;
    }

    static bool Gone(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id)) is not { IsOffscreen: false };

    [TestMethod]
    public void The_row_shows_the_corners_like_the_screen_a_chip_saves_at_once_and_one_corner_opens_at_a_time()
    {
        string dir = FrameProbe.NewDir("corners-row");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch("corners-row", "light", env: env, extra: new[] { "--bench-out=" + dir });
        IntPtr h = IntPtr.Zero;
        // the guarded click (QsClick: one retry only when it logged that another window took the click)
        Assert.IsTrue(QsClick.Until(app.Find("bar.volume"), () => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open");
        var w = Host.Uia.FromHandle(h);
        // lane r15-quick-launcher: the sparse quick settings keep the Hot corners row one level down, under "More settings"
        // the row takes a press only once the pop-up is on screen (a press before "shown at" can be lost)
        Has(dir, "pop-up Quick settings: shown at", "quick settings never said it was on screen");
        QsClick.Until(El(w, "qs.more.row"), () => FrameProbe.Log(dir).Contains("qs: the More settings view opened", StringComparison.Ordinal), 3000);
        Has(dir, "qs: the More settings view opened", "More settings did not open", 500);   // the failure, with the log's end

        // the defaults: Task view top left, Show desktop bottom right, the other two Off
        Assert.IsTrue(Host.Until(() => El(w, "qs.corners.sub").Name == "2 on · push the pointer in", 6000), $"the sub-caption says \"{El(w, "qs.corners.sub").Name}\" and the first line \"{w.FindFirstDescendant(cf => cf.ByAutomationId("qs.corners.line.0"))?.Name}\"; log: {string.Join(" / ", FrameProbe.Log(dir).Split((char)10).Where(l => l.Contains("corners")).TakeLast(6))}");
        Assert.AreEqual("Hot corners: pick what each screen corner does", El(w, "qs.corners.grid").Name);
        Assert.AreEqual("Top left corner: Task view", El(w, "qs.corners.tile.tl").Name);
        Assert.AreEqual("Top right corner: Off", El(w, "qs.corners.tile.tr").Name);
        Assert.AreEqual("Bottom right corner: Show desktop", El(w, "qs.corners.tile.br").Name);
        var tl = El(w, "qs.corners.tile.tl").BoundingRectangle; var br = El(w, "qs.corners.tile.br").BoundingRectangle;
        Assert.IsTrue(br.Left > tl.Left && br.Top > tl.Top, $"the tiles are not laid out like the screen (tl {tl}, br {br})");
        Assert.IsTrue(Host.Until(() => El(w, "qs.corners.line.0").Name == "This is a test copy of Mantle: corners only pretend to act.", 3000), "no test-copy line");
        Assert.IsTrue(Gone(w, "qs.corners.chip.off"), "choices show before a tile was clicked");
        Host.Screenshot("corners-row-light");

        // a tile opens its choices; a different chip saves at once
        ClickEl(El(w, "qs.corners.tile.tr"));
        Has(dir, "qs: hot corners row: tr open", "the top-right tile did not open");
        StringAssert.StartsWith(Status(El(w, "qs.corners.tile.tr")), "expanded");
        Assert.AreEqual("pressed", Status(El(w, "qs.corners.chip.off")), "the current choice (Off) is not marked");
        Assert.IsNotNull(El(w, "qs.corners.chip.lock"));
        Host.Screenshot("corners-row-open-light");
        ClickEl(El(w, "qs.corners.chip.lock"));
        Has(dir, "corners: the top-right corner is now Lock screen (quick settings)", "the feature did not save the choice");
        Has(dir, "qs: hot corners row: set tr to lock: saved", "the row did not hear the save");
        Assert.IsTrue(Host.Until(() => El(w, "qs.corners.tile.tr").Name == "Top right corner: Lock screen", 3000), $"the tile says \"{El(w, "qs.corners.tile.tr").Name}\"");
        Assert.IsTrue(Host.Until(() => El(w, "qs.corners.sub").Name == "3 on · push the pointer in", 3000), "the sub-caption did not count the new corner");
        Assert.IsTrue(Host.Until(() => Gone(w, "qs.corners.chip.lock"), 3000), "the choices stayed open after a save");
        Assert.IsFalse(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mantle", "features", "corners.json"))
            && File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mantle", "features", "corners.json")).Contains("\"tr\":\"lock\""), "the choice went to %APPDATA%\\mantle");

        // the current chip just closes (no save)
        ClickEl(El(w, "qs.corners.tile.tr"));
        ClickEl(El(w, "qs.corners.chip.lock"));
        Has(dir, "qs: hot corners row: tr closed (its own choice)", "the current chip did not just close");

        // one corner open at a time; clicking the open tile again closes it (Esc: the next test)
        ClickEl(El(w, "qs.corners.tile.tl"));
        Has(dir, "qs: hot corners row: tl open", "the top-left tile did not open");
        ClickEl(El(w, "qs.corners.tile.bl"));
        Has(dir, "qs: hot corners row: bl open", "the bottom-left tile did not open");
        StringAssert.StartsWith(Status(El(w, "qs.corners.tile.tl")), "collapsed", "two corners are open at once");
        ClickEl(El(w, "qs.corners.tile.bl"));
        Has(dir, "qs: hot corners row: bl closed", "clicking the open tile did not close it");
        Assert.IsTrue(Host.Until(() => Gone(w, "qs.corners.chip.off"), 3000), "the choices stayed open");
        Assert.IsTrue(FrameProbe.Showing(h), "the panel closed");
    }

    /// CORN-068 (and game mode's Details, BAR-815) the way a live Mantle hears Esc: the pop-up does not have the keyboard,
    /// its keyboard watch does (--test-popwatch arms it here). Each press closes one thing, the panel last.
    [TestMethod]
    public void Esc_closes_an_open_corner_then_Details_then_the_panel_with_the_keyboard_elsewhere()
    {
        string dir = FrameProbe.NewDir("corners-esc");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch("corners-esc", "light", env: env, extra: new[] { "--bench-out=" + dir, "--test-popwatch" });
        Has(dir, "pop-ups: the outside watch arms while one is open", "--test-popwatch did not arm the watch");
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(QsClick.Until(app.Find("bar.volume"), () => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open");
        var w = Host.Uia.FromHandle(h);
        Has(dir, "pop-up Quick settings: shown at", "quick settings never said it was on screen");
        QsClick.Until(El(w, "qs.more.row"), () => FrameProbe.Log(dir).Contains("qs: the More settings view opened", StringComparison.Ordinal), 3000);
        Has(dir, "qs: the More settings view opened", "More settings did not open", 500);
        Assert.IsTrue(Host.Until(() => El(w, "qs.corners.tile.tr").IsEnabled, 6000), "the corners were never read");
        ClickEl(El(w, "qs.gamemode.more"));
        Has(dir, "qs: game mode row: details open", "Details did not open");
        ClickEl(Reach(w, "qs.corners.tile.tr"));
        Has(dir, "qs: hot corners row: tr open", "the top-right tile did not open");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Has(dir, "qs: hot corners row: Esc closed the tr choices", "Esc did not close the choices");
        Assert.IsTrue(Host.Until(() => Gone(w, "qs.corners.chip.off"), 3000), "the choices stayed on screen");
        Thread.Sleep(400);
        Assert.IsTrue(FrameProbe.Showing(h), "Esc closed the panel along with the choices");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("details closed (Esc)"), "one Esc closed two things");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Has(dir, "qs: game mode row: details closed (Esc)", "the next Esc did not close Details");
        Thread.Sleep(400);
        Assert.IsTrue(FrameProbe.Showing(h), "Esc in Details closed quick settings");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Has(dir, "pop-up Quick settings: closed (Esc)", "the last Esc did not close the panel");
    }
}
