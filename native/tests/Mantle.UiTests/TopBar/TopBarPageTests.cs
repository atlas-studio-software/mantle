using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// The top bar's page (lane n-topbar): what a screen reader hears (TOP-003), an open menu over a theme change (TOP-199),
/// the dropdown's edges and dark sizes (TOP-187/188/200), and a desktop picture that cannot be read (TOP-181).
/// </summary>
public partial class TopBarSurfaceTests
{
    [TestMethod]
    public void The_titles_are_a_menu_bar_and_the_rows_menu_items_for_a_screen_reader()
    {
        using var app = Launch("topbar-roles");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        var menus = Find(win, "topbar.menus");
        Assert.AreEqual(ControlType.MenuBar, menus.ControlType, "the titles' host is not a menu bar");
        Assert.AreEqual("Menu bar", menus.Name);
        Assert.AreEqual(ControlType.Group, Find(win, "topbar.stats").ControlType, "the stats are still a group");
        foreach (var id in new[] { "topbar.title.mantle", "topbar.title.app", "topbar.title.m0" }) {
            Assert.AreEqual(ControlType.MenuItem, Find(win, id).ControlType, id + " is not a menu item");
            Assert.AreEqual("Opens a menu", Find(win, id).HelpText, id);
        }
        Invoke(win, "topbar.title.m0");
        Host.LogContains(() => app.Log, "topbar: menu opened: m0 (11 rows)", "File did not open", 4000);
        Assert.AreEqual(ControlType.MenuItem, Find(win, "topbar.menu.0.2").ControlType, "a row is not a menu item");
        Assert.AreEqual("Opens a submenu", Find(win, "topbar.menu.0.2").HelpText);
        Assert.IsFalse(app.Proc.HasExited);
    }

    [TestMethod]
    public void A_theme_change_with_a_menu_open_lays_it_out_again_in_the_new_sizes_and_keeps_it_open()
    {
        using var app = Launch("topbar-menu-theme");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        double s = Win32.GetDpiForWindow(bar) / 96.0;
        Invoke(win, "topbar.title.m0");
        Host.LogContains(() => app.Log, "topbar: menu opened: m0 (11 rows)", "File did not open", 4000);
        Host.LogContains(() => app.Log, "topbar: dropdown shadow drawn: ", "a light dropdown has no shadow", 4000);
        double light = Box(win, "topbar.menu.0.2").Height / s;
        Host.Screenshot("topbar-menu-light-edges");

        Second(app, "light", "--test-theme=dark");
        Host.LogContains(() => app.Log, "topbar: the open menu is drawn again in the new theme", "the open menu was not laid out again", 6000);
        Assert.IsTrue(Host.Until(() => Box(win, "topbar.menu.0.2").Height / s >= 29, 4000), $"a dark row is {Box(win, "topbar.menu.0.2").Height / s:0.#} DIP tall, want at least 30 (light: {light:0.#})");
        Assert.AreEqual("Recent Files", NameOf(win, "topbar.menu.0.2"));
        Assert.IsFalse(app.Log.Contains("topbar: menu closed (", StringComparison.Ordinal), "the theme change closed the menu");
        // it hangs from its title where the title now stands, inside the window
        var title = Box(win, "topbar.title.m0"); var box = Find(win, "topbar.menu.0").BoundingRectangle;
        Assert.IsTrue(Math.Abs(title.Left - box.Left) <= 12 * s, $"the menu ({box}) is not under its title ({title})");
        FrameNativeRect(bar, out var r);
        Assert.IsTrue(Host.Until(() => { FrameNativeRect(bar, out r); return r.Bottom >= Find(win, "topbar.menu.0").BoundingRectangle.Bottom; }, 4000), "the window did not grow to the taller menu");
        Host.Screenshot("topbar-menu-dark-edges");
        Assert.IsFalse(app.Proc.HasExited, "the app exited over a theme change with a menu open");
    }

    [TestMethod]
    public void A_desktop_picture_that_cannot_be_read_is_said_first_in_the_Mantle_menu_and_once_on_the_strip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-badstill-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string still = Path.Combine(dir, "still.png");
        File.WriteAllText(still, "not a picture");
        string look = GlassTests.Fixture("top-badstill", still);
        using var app = Launch("topbar-badstill", env: psi => { psi.Environment["LOOK_SYNC_DIR"] = look; psi.Environment["MANTLE_TEST_GLASS"] = ""; });
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "glass top bar: no picture, a plain fill: ", "the bad picture was not noticed", 8000);
        var win = Host.Uia.FromHandle(bar);
        const string said = "The top bar cannot show the desktop behind it: the desktop picture could not be read";
        Assert.IsTrue(Host.Until(() => Find(win, "topbar.note").Name.Contains(said, StringComparison.Ordinal), 4000), "the strip does not say it");
        Invoke(win, "topbar.title.mantle");
        Host.LogContains(() => app.Log, "topbar: menu opened: mantle (15 rows)", "the Mantle menu has no reason row", 4000);
        Assert.AreEqual(said, NameOf(win, "topbar.menu.0.0"));
        Assert.AreEqual("About Mantle", NameOf(win, "topbar.menu.0.2"));
    }
}
