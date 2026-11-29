using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// Lanes r18-topbar-islands and r19-topbar-stats: the top bar's three groups (apps-r3/mantle-bar panels/top.css), the
/// menus (topbar.menus), the computer stats (topbar.stats) and the tools (topbar.tools), straight on its ground with NO
/// islands (r19: the owner, 2026-11-28; r18 had three levitated islands in these places);
/// Electron Mantle's geometry (ui/topbar/topbar.css on master: 8 DIP sides, 10 and 2 DIP gaps, 22 DIP buttons centred in
/// the 28 DIP band; r19, replacing the prototype's 12 / 6 / 24); the LvBar* inks in both
/// themes; nothing levitated. MANTLE_TEST_GLASS=electron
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
    public void The_top_bar_has_no_islands_its_three_groups_on_the_ground_with_the_prototypes_sides_gaps_and_inks_in_both_themes()
    {
        using var app = Launch("topbar-islands");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "topbar: top bar look: no islands, the menus, stats and tools on the ground (lanes r18-topbar-islands, r19-topbar-stats)", "the top bar did not build its islands", 6000);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        FrameNativeRect(bar, out var r);
        double s = Win32.GetDpiForWindow(bar) / 96.0;

        var menus = Box(win, "topbar.menus");   // the bare hosts (r19-topbar-stats: no islands)
        var stats = Box(win, "topbar.stats");
        var tools = Box(win, "topbar.tools");
        Console.WriteLine($"islands at {s * 100:0} %: menus {menus}, stats {stats}, tools {tools}, window {r.Left},{r.Top},{r.Right},{r.Bottom}");
        Host.Screenshot("topbar-islands-light");
        // Electron Mantle's bar (ui/topbar/topbar.css on master 6f5735bb): every host the whole 28 DIP band (:14)
        foreach (var (name, b) in new[] { ("menus", menus), ("stats", stats), ("tools", tools) }) {
            Near(r.Top, b.Top, 1.5, name + " host's top (the band's top)");
            Near(28 * s, b.Height, 2, name + " host's height (the 28 DIP band, topbar.css:14)");
        }
        // the sides 8 from the screen's edges (:33), 10 between the menus and the stats (:32), 2 to the tools (:124)
        Near(r.Left + 8 * s, menus.Left, 2, "the menus' left (8 DIP from the screen's edge, topbar.css:33)");
        Near(r.Right - 8 * s, tools.Right, 2, "the tools' right (8 DIP from the screen's edge, topbar.css:33)");
        Near(2 * s, tools.Left - stats.Right, 2, "the gap between the stats and the tools (topbar.css:124)");
        Assert.IsTrue(stats.Left - menus.Right >= 10 * s - 1, $"the stats are not 10 DIP right of the menus (topbar.css:32): {menus} then {stats}");

        // every control in its host, with its id and words as before
        foreach (var id in new[] { "topbar.title.mantle", "topbar.title.app", "topbar.title.m0" })
            Assert.IsTrue(Inside(menus, Box(win, id)), id + " is not in the menus host");
        foreach (var k in new[] { "cpu", "mem", "gpu", "net", "ping" })
            Assert.IsTrue(Inside(stats, Box(win, "topbar.stat." + k)), "topbar.stat." + k + " is not in the stats host");
        foreach (var id in new[] { "topbar.tool.timer", "topbar.tool.notes" })
            Assert.IsTrue(Inside(tools, Box(win, id)), id + " is not in the tools host");
        Near(28 * s, Box(win, "topbar.tool.timer").Width, 2, "the timer button's width (7 + the 14 glyph + 7: topbar.css:303, :138)");
        Near(4 * s, Box(win, "topbar.tool.timer").Left - tools.Left, 2, "the timer's left margin (topbar.css:304)");
        Near(22 * s, Box(win, "topbar.title.mantle").Height, 2, "a title's height (topbar.css:130 .t 22px)");
        Near(r.Top + 3 * s, Box(win, "topbar.title.mantle").Top, 1.5, "a title's top (22 DIP centred in 28: 3 DIP above)");
        Near(22 * s, Box(win, "topbar.stat.cpu").Height, 2, "a stat's height (topbar.css:130, .st is a .t)");
        Assert.AreEqual("Notepad++", Find(win, "topbar.title.app").Name);

        // r19-topbar-stats: nothing is levitated (no island behind the menus, the stats or the tools)
        Host.LogContains(() => app.Log, "topbar: groups (", "the top bar never said where its groups are", 6000);
        Assert.IsFalse(app.Log.Contains("levitate top bar ", StringComparison.Ordinal), "the top bar laid levitated layers (r19-topbar-stats: no islands)");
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
        foreach (var id in new[] { "topbar.menus", "topbar.stats", "topbar.tools" })
            Assert.IsNotNull(win.FindFirstDescendant(cf => cf.ByAutomationId(id)), id + " is gone after the theme change");
        foreach (var id in new[] { "topbar.island.left", "topbar.island.stats", "topbar.island.tools" })
            Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId(id)), id + " is back: the top bar has an island again");
        Assert.IsFalse(app.Log.Contains("levitate top bar ", StringComparison.Ordinal), "the theme change laid levitated layers on the top bar");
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
        Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.menus")), "an electron-face strip has the new look's menus host");
        Assert.IsFalse(app.Log.Contains("top bar look: no islands", StringComparison.Ordinal), "the electron face built the islands");
        Assert.IsFalse(app.Log.Contains("levitate top bar ", StringComparison.Ordinal), "the electron face levitated an island");
    }
}
