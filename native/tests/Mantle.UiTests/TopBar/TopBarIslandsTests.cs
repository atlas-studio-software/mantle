using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// Lane r18-topbar-islands: the top bar in the islands look (apps-r3/mantle-bar panels/top.css): three levitated islands
/// on its ground, the menus (topbar.island.left), the computer stats (since r19-topbar-stats NO island: a bare host,
/// topbar.stats, in the same place and size, with no levitated layers) and the tools
/// (topbar.island.tools); the prototype's sides (12), gap between the islands (6) and radius, fitted to native's 28 DIP
/// band (24 DIP islands, 2 DIP of ground above and below); the LvBar* inks in both themes. MANTLE_TEST_GLASS=electron
/// keeps the strip with no islands. The ground's tint (exactly Dim, never raised) is checked over a fixture still in
/// Glass/GlassSurfacesTests (it needs a still to say a tint).
/// </summary>
public partial class TopBarSurfaceTests
{
    static System.Drawing.Rectangle Box(AutomationElement win, string id) => Find(win, id).BoundingRectangle;

    static void Near(double want, double got, double tol, string what) =>
        Assert.IsTrue(Math.Abs(want - got) <= tol, $"{what}: {got:0.#} px, want {want:0.#} (within {tol:0.#})");

    static bool Inside(System.Drawing.Rectangle outer, System.Drawing.Rectangle inner) =>
        inner.Left >= outer.Left - 1 && inner.Right <= outer.Right + 1 && inner.Top >= outer.Top - 1 && inner.Bottom <= outer.Bottom + 1;

    [TestMethod]
    public void The_top_bar_is_three_islands_on_its_ground_with_the_prototypes_sides_gaps_and_inks_in_both_themes()
    {
        using var app = Launch("topbar-islands");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "topbar: top bar look: two islands, the stats on the ground (lanes r18-topbar-islands, r19-topbar-stats)", "the top bar did not build its islands", 6000);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        FrameNativeRect(bar, out var r);
        double s = Win32.GetDpiForWindow(bar) / 96.0;

        var menus = Box(win, "topbar.island.left");
        var stats = Box(win, "topbar.stats");   // the stats' bare host (r19-topbar-stats)
        var tools = Box(win, "topbar.island.tools");
        Console.WriteLine($"islands at {s * 100:0} %: menus {menus}, stats {stats}, tools {tools}, window {r.Left},{r.Top},{r.Right},{r.Bottom}");
        Host.Screenshot("topbar-islands-light");
        foreach (var (name, b) in new[] { ("menus", menus), ("stats", stats), ("tools", tools) }) {
            Near(r.Top + 2 * s, b.Top, 1.5, name + " island's top (2 DIP of ground above)");
            Near(24 * s, b.Height, 2, name + " island's height (24 DIP in the 28 DIP band)");
            Assert.IsTrue(b.Bottom <= r.Top + Math.Round(28 * s) - 1, $"{name} island reaches the band's bottom: {b}");
        }
        // top.css: the sides 12 from the screen's edges, 6 between the stats and the tools, the stats pushed right
        Near(r.Left + 12 * s, menus.Left, 2, "the menus island's left (12 DIP from the screen's edge)");
        Near(r.Right - 12 * s, tools.Right, 2, "the tools island's right (12 DIP from the screen's edge)");
        Near(6 * s, tools.Left - stats.Right, 2, "the gap between the stats and the tools islands");
        Assert.IsTrue(stats.Left - menus.Right >= 6 * s - 1, $"the stats island is not to the right of the menus island: {menus} then {stats}");

        // every control in its island, with its id and words as before
        foreach (var id in new[] { "topbar.title.mantle", "topbar.title.app", "topbar.title.m0" })
            Assert.IsTrue(Inside(menus, Box(win, id)), id + " is not in the menus island");
        foreach (var k in new[] { "cpu", "mem", "gpu", "net", "ping" })
            Assert.IsTrue(Inside(stats, Box(win, "topbar.stat." + k)), "topbar.stat." + k + " is not in the stats host");
        foreach (var id in new[] { "topbar.tool.timer", "topbar.tool.notes" })
            Assert.IsTrue(Inside(tools, Box(win, id)), id + " is not in the tools island");
        Near(28 * s, Box(win, "topbar.tool.timer").Width, 2, "the timer button's width (top.css .tb-tool 28)");
        Near(20 * s, Box(win, "topbar.title.mantle").Height, 2, "a title's height (the island less 2 DIP above and below)");
        Assert.AreEqual("Notepad++", Find(win, "topbar.title.app").Name);

        // each island is levitated (the frost of the still, or the flat fallback with no still)
        foreach (var what in new[] { "menus", "tools" })
            Host.LogContains(() => app.Log, "levitate top bar " + what + " island: ", "the " + what + " island laid no levitated layers", 8000);
        Assert.IsFalse(app.Log.Contains("levitate top bar stats island", StringComparison.Ordinal), "the stats laid levitated layers (r19-topbar-stats: no island behind them)");
        // light: LIGHT.md section 4 (Theme/Levitate.xaml's light LvBar*), the islands accent
        Host.LogContains(() => app.Log, "topbar: islands inks (light): text #FF0F1E21, text-2 #C20F1E21, warn #FF4C3300, hover #0D000000, open #14000000, accent #FF083F49",
            "the light islands inks are not LIGHT.md's", 4000);

        // dark: the theme event repaints the inks and the islands' dim and film
        Second(app, "light", "--test-theme=dark");
        Host.LogContains(() => app.Log, "topbar: theme dark", "the strip did not repaint in dark", 6000);
        Host.LogContains(() => app.Log, "topbar: islands inks (dark): text #FFEEF6F7, text-2 #C2E6F2F4, warn #FFE3C47E, hover #12FFFFFF, open #1FFFFFFF, accent #FFA9E7ED",
            "the dark islands inks are not the bar's", 4000);
        Thread.Sleep(400);
        Host.Screenshot("topbar-islands-dark");
        Assert.IsNotNull(win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.stats")), "the stats host is gone after the theme change");
        Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.island.stats")), "the stats have an island again");
        Assert.IsFalse(app.Proc.HasExited, "the app exited while the islands were checked");
    }

    [TestMethod]
    public void With_MANTLE_TEST_GLASS_electron_the_strip_keeps_its_earlier_face_with_no_islands()
    {
        using var app = Launch("topbar-electron", env: psi => psi.Environment["MANTLE_TEST_GLASS"] = "electron");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        Assert.AreEqual("Mantle", Find(win, "topbar.title.mantle").Name);
        Assert.AreEqual("Timer and stopwatch", Find(win, "topbar.tool.timer").Name);
        Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.island.left")), "an electron-face strip has a menus island");
        Assert.IsFalse(app.Log.Contains("top bar look: two islands", StringComparison.Ordinal), "the electron face built the islands");
        Assert.IsFalse(app.Log.Contains("levitate top bar ", StringComparison.Ordinal), "the electron face levitated an island");
    }
}
