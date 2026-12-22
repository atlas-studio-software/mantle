using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarTasks;

/// <summary>
/// The strip's pop-ups in the islands look (lane n-bar-look-tasks; apps-r3/mantle-bar panels/jumplist.css and look.css):
/// each one is a levitated panel, and one that is open while the theme changes takes the new theme where it stands. The
/// app menu is here; the previews, the window list and the "+N" panel are checked in their own tests with these helpers.
/// </summary>
public partial class StripTests
{
    /// The pop-up's own shown line says it is levitated.
    static void Levitated(string profile, string logName) => Assert.IsTrue(
        Host.Until(() => LogSince(profile, 0).Split('\n').Any(l => l.Contains("pop-up " + logName + ": shown at", StringComparison.Ordinal) && l.Contains(", levitated (", StringComparison.Ordinal)), 4000),
        $"\"{logName}\" is not a levitated panel; log: {Tail(LogSince(profile, 0))}");

    /// theme.set {mode} from a second start in the same profile, which hands its ask to the running app and exits; then
    /// the open pop-up's own line that it took the theme, and a shot once it has settled.
    static void FlipTheme(BarApp app, string mode, string took, string? shot)
    {
        long at = LogLength(app.Profile);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", "--theme=light", "--test-theme=" + mode }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using (var p = Process.Start(psi)!) Assert.IsTrue(p.WaitForExit(15000), "the second start (theme " + mode + ") did not exit");
        Host.LogContains(() => LogSince(app.Profile, at), took, "the open pop-up did not take the " + mode + " theme", 8000);
        Thread.Sleep(500);
        if (shot != null) Host.Screenshot(shot);
    }

    [TestMethod]
    public void The_app_menu_is_a_levitated_panel_and_takes_a_theme_change_with_the_keyboards_row_kept()
    {
        const string profile = "uitest-strip-menuislands";
        _profile = profile;
        string tag = Guid.NewGuid().ToString("N")[..6];
        var pins = PinFolder("menuislands-" + tag, ("Beta Map", CharmapExe));
        string fx = Path.Combine(Path.GetTempPath(), "mantle-jl-fixture-islands-" + tag + ".json");
        File.WriteAllText(fx, MenuFixture);
        using var app = BarApp.Launch(profile, env: new Dictionary<string, string> {
            ["MANTLE_TEST_PINS_DIR"] = pins, ["MANTLE_TEST_JUMPLIST"] = fx, ["MANTLE_TEST_JL_KEYS"] = "1" });
        Func<string> log = () => LogSince(profile, 0);
        var cs = new List<Cell>();
        Assert.IsTrue(Host.Until(() => Named(cs = Cells(app), "Beta Map") != null, 20000, 250), "the pin never showed: " + Describe(cs));

        Click(Named(cs, "Beta Map")!, MouseButton.Right, app);
        var w = Menu(app, "Beta Map", profile);
        Host.LogContains(log, "bar tasks: menu: look light (islands): rows min 36 at 0 / 12, gap 12,", "the menu was not built in the islands look", 5000);
        Levitated(profile, "right-click menu");
        Rows("light");

        // the keyboard's row (the accent ring and tick) in both themes
        Host.LogContains(log, "bar tasks: menu: the bar has the keyboard for the menu", "the menu never took the keyboard", 5000);
        Keyboard.Type(VirtualKeyShort.HOME);
        Assert.IsTrue(Host.Until(() => Focused().StartsWith("bar.jl.", StringComparison.Ordinal), 2000), "Home put the keyboard on no row");
        string row = Focused();
        Host.Screenshot("strip-menu-islands-light");
        FlipTheme(app, "dark", "bar tasks: menu: built again in the dark theme", "strip-menu-islands-dark");
        Host.LogContains(log, "bar tasks: menu: look dark (islands): rows min 36 at 0 / 12, gap 12,", "the menu was not built again in the dark look");
        Assert.IsTrue(Host.Until(() => Focused() == row, 2000), $"the keyboard was on {row} and is on '{Focused()}' after the theme change");
        Rows("dark");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(MenuGone(app, "Beta Map"), "Esc did not close the menu after the theme change");

        string Focused() { try { return Host.Uia.FocusedElement()?.AutomationId ?? ""; } catch (Exception) { return ""; } }

        void Rows(string theme)
        {
            // jumplist.css: rows 36 high, the words after 12 padding + a 20 icon box + a 12 gap
            double s = Win32.GetDpiForWindow(app.Hwnd) / 96.0;
            var pin = Jl(w, "bar.jl.pin");
            var rr = pin.BoundingRectangle;
            Assert.IsTrue(rr.Height >= 36 * s - 1, $"{theme}: a row is {rr.Height} px high, under 36 DIP ({36 * s:0.#} px)");
            var words = pin.FindFirstDescendant(cf => cf.ByName("Unpin from taskbar").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)));
            Assert.IsNotNull(words, theme + ": the row's words are not in its UI Automation tree");
            double inset = words!.BoundingRectangle.Left - rr.Left;
            Assert.AreEqual(44 * s, inset, 2.0, $"{theme}: the row's words start {inset} px in, not 44 DIP ({44 * s:0.#} px)");
            // nothing is cut off: the last row ends inside the panel
            var body = Jl(w, "bar.jl").BoundingRectangle;
            int bottom = body.Bottom;
            foreach (var b in w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button)))
                if (b.BoundingRectangle.Bottom > bottom) Assert.Fail($"{theme}: the row {b.Name} ({b.BoundingRectangle}) runs out of the menu ({body})");
        }
    }
}
