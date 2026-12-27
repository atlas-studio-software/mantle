using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.QuickSettings;

/// <summary>
/// Quick settings' second tile row (QsPanel.Tiles.cs, ui/bar/qs-tiles.js): Airplane mode, Do not disturb, Focus,
/// Project, Cast, drawn from MANTLE_TEST_QS's <c>qstiles</c> and <c>project</c> (Electron's mock state), and every click
/// a DRY RUN: the log says what would have been asked, the tile's note says "Test run: would ...", and nothing is sent.
/// Project opens Mantle's own pop-up (its picks are dry runs too: ProjectPopupTests) and quick settings closes for it. The runner's airplane mode, Do not disturb and displays are never changed.
/// </summary>
[TestClass]
public class QuickSettingsTilesTests
{
    static void ClickEl(AutomationElement e) => QsClick.Click(e);   // the real click, with GlassTests' taskbar guard (QsClick)
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";
    static void Has(string dir, string needle, string why) => Host.LogContains(() => FrameProbe.Log(dir), needle, why);

    static AutomationElement El(AutomationElement w, string id)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 3000);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    static bool Noted(AutomationElement w, string text)
    {
        for (int i = 0; i < 8; i++) {
            var n = w.FindFirstDescendant(cf => cf.ByAutomationId("qs.tiles.note." + i));
            if (n == null) return false;
            if (n.Name == text) return true;
        }
        return false;
    }

    [TestMethod]
    public void The_five_tiles_draw_the_fixture_and_every_click_is_a_dry_run()
    {
        string dir = FrameProbe.NewDir("qs-tiles");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch("qs-tiles", "light", env: env, extra: new[] { "--bench-out=" + dir });
        Has(dir, "qs: a --test run with MANTLE_TEST_QS", "the fixture was not taken");
        IntPtr h = IntPtr.Zero;
        // the guarded click (QsClick: one retry only when it logged that another window took the click)
        Assert.IsTrue(QsClick.Until(app.Find("bar.volume"), () => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open");
        var w = Host.Uia.FromHandle(h);
        Has(dir, "qs: the panel opened from bar.volume", "no opened line");

        // the row as Electron's mock draws it (qs-tiles.js + _qstiles-core.js + _project-core.js)
        var want = new (string Id, string Sub)[] { ("airplane", "Off"), ("dnd", "Off"), ("focus", "30 min"), ("project", "Extend"), ("cast", "Windows’ panel") };
        foreach (var (id, sub) in want) {
            var t = El(w, "qs.tile." + id);
            Assert.IsTrue(Host.Until(() => Help(t) == sub, 3000), $"qs.tile.{id} says \"{Help(t)}\", not \"{sub}\"");
            Assert.AreEqual("off", Status(t), $"qs.tile.{id} is not drawn off");
        }
        Host.Screenshot("qs-tiles-light");

        // each switch: the dry-run line, the tile's note, the tile back where the state is (a test never changes it)
        ClickEl(El(w, "qs.tile.airplane"));
        Has(dir, "qs: dry run (--test): airplane mode on would ask the sidecar netair.set {\"on\":true}; nothing was sent, Windows was not changed", "no airplane dry run");
        Assert.IsTrue(Host.Until(() => Noted(w, "Test run: would turn airplane mode on (Wi-Fi, Bluetooth and mobile data go off)"), 3000), "the airplane tile has no note");
        Assert.IsTrue(Host.Until(() => Status(El(w, "qs.tile.airplane")) == "off", 2000), "the airplane tile stayed on after a dry run");

        ClickEl(El(w, "qs.tile.dnd"));
        Has(dir, "qs: dry run (--test): Do not disturb on would ask the sidecar sysnotify.dnd {\"on\":true}; nothing was sent, Windows was not changed", "no Do not disturb dry run");
        Assert.IsTrue(Host.Until(() => Noted(w, "Test run: would turn Do not disturb on (its tile)"), 3000), "the Do not disturb tile has no note");

        ClickEl(El(w, "qs.tile.focus"));
        Has(dir, "qs: dry run (--test): Focus would start a 30 min timer labelled \"Focus\" and ask the sidecar sysnotify.dnd {\"on\":true}; nothing was started", "no Focus dry run");
        Assert.IsTrue(Host.Until(() => Noted(w, "Test run: would start a 30 min Focus timer and turn Do not disturb on"), 3000), "the Focus tile has no note");

        // the ways out: nothing opens, the panel stays, the note says what would have
        ClickEl(El(w, "qs.tile.cast"));
        Has(dir, "qs: dry run (--test): would open Windows' Cast panel (sidecar keys win+k); nothing was opened", "no Cast dry run");
        Assert.IsTrue(Host.Until(() => Noted(w, "Test run: would open Windows' Cast panel (Win+K)"), 3000), "the Cast tile has no note");
        Assert.IsTrue(FrameProbe.Showing(h), "a dry-run way out closed the panel");
        Host.Screenshot("qs-tiles-notes-light");

        // no live line (QsService.Tiles logs "qs: Do not disturb on (...)", "qs: airplane mode on", "handed to ...")
        string log = FrameProbe.Log(dir);
        Assert.IsFalse(log.Contains("qs: Do not disturb on (") || log.Contains("qs: airplane mode on") || log.Contains("handed to Windows'"), "a switch went live in a test run");

        // last, because it closes the panel: Project opens Mantle's own pop-up in its place
        ClickEl(El(w, "qs.tile.project"));
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle Project")), 5000), "the Project tile did not open Mantle's pop-up");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 3000), "quick settings stayed open behind the Project pop-up");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("handed to Windows'"), "the Project tile went to Windows' own pop-up too");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint ini);
    /// Windows' "Animation effects" (SPI_GETCLIENTAREAANIMATION); off (the hosted runners have it off) is reduced motion.
    static bool AnimationsOn() => !SystemParametersInfoW(0x1042, 0, out int on, 0) || on != 0;

    static AutomationElement Open(BarApp app, string dir)
    {
        Has(dir, "qs: a --test run with MANTLE_TEST_QS", "the fixture was not taken");
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(QsClick.Until(app.Find("bar.volume"), () => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open");
        // a click sent before its first frame lands on whatever is under it
        Has(dir, "pop-up Quick settings: shown at", "quick settings drew no frame");
        Thread.Sleep(400);
        return Host.Uia.FromHandle(h);
    }

    /// A switch that lands lifts its tile and lets it settle; under reduced motion only the colour changes. A plain
    /// opening of the panel moves no tile.
    [TestMethod]
    public void A_switched_tile_lifts_and_settles_or_only_changes_colour_under_reduced_motion()
    {
        string dir = FrameProbe.NewDir("qs-tiles-motion");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch("qs-tiles-motion", "light", env: env, extra: new[] { "--bench-out=" + dir });
        var w = Open(app, dir);
        var night = El(w, "qs.tile.nightlight");
        Assert.IsTrue(Host.Until(() => Status(night) == "off", 3000), $"the Night light tile is drawn \"{Status(night)}\", not \"off\"");
        string before = FrameProbe.Log(dir);
        Assert.IsFalse(before.Contains("tile lifted and settled") || before.Contains("tile changed colour only"), "a tile moved without being switched");

        ClickEl(night);
        Has(dir, AnimationsOn() ? "qs: the nightlight tile lifted and settled" : "qs: the nightlight tile changed colour only (reduced motion)", "the switched tile did not answer");
        Assert.IsFalse(FrameProbe.Log(dir).Contains(AnimationsOn() ? "tile changed colour only" : "tile lifted and settled"), "the tile answered the other way too");
    }

    /// The tray's "Quick settings tiles" switch off (features.json, as the tray saves it): the three tiles say so, and a
    /// click says where to switch them on again and asks for nothing.
    [TestMethod]
    public void Tiles_switched_off_in_the_tray_say_so_and_a_click_only_says_where()
    {
        const string profile = "qs-tiles-off";
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        Directory.CreateDirectory(ud);
        File.WriteAllText(Path.Combine(ud, "features.json"), "{\"qstiles\":false}");
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir });
        var w = Open(app, dir);
        foreach (string id in new[] { "airplane", "dnd", "focus" }) {
            var t = El(w, "qs.tile." + id);
            Assert.IsTrue(Host.Until(() => Help(t) == "Switched off", 3000), $"qs.tile.{id} says \"{Help(t)}\", not \"Switched off\"");
            Assert.AreEqual("off; dead", Status(t), $"qs.tile.{id} is not drawn dead");
        }
        ClickEl(El(w, "qs.tile.dnd"));
        Assert.IsTrue(Host.Until(() => Noted(w, "Do not disturb: this tile is switched off in Mantle’s tray menu (Quick settings tiles)"), 3000), "the click does not say where the tiles are switched on");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("would ask the sidecar"), "a switched-off tile asked for Do not disturb");
        Host.Screenshot("qs-tiles-off-light");
    }

    /// The Bluetooth tile's three clicks (bt.js): a radio Mantle can switch is asked, one Windows locks opens Windows' own
    /// page, and one still being read says so and asks nothing.
    [TestMethod]
    [DataRow("switch", "\"canSwitch\":true", "Off", "qs: dry run (--test): bluetooth=true would ask the sidecar", null)]
    [DataRow("locked", "\"canSwitch\":false,\"access\":\"DeniedByUser\"", "Off · locked", "would open radio privacy settings (ms-settings:privacy-radios); nothing was opened", null)]
    [DataRow("pending", null, "Checking…", null, "Bluetooth is still being read for the first time")]
    public void A_click_on_the_bluetooth_tile_switches_opens_windows_page_or_says_it_is_being_read(string kind, string? part, string sub, string? logged, string? note)
    {
        const string plain = "{\"ok\":true,\"present\":true,\"on\":false,\"radio\":\"off\",\"canSwitch\":true}";
        StringAssert.Contains(QuickSettingsTests.Fixture, plain, "the shared fixture's Bluetooth part changed");
        string made = part == null ? "{\"ok\":false,\"pending\":true,\"reason\":\"Bluetooth is still being read for the first time\"}" : plain.Replace("\"canSwitch\":true", part);
        string dir = FrameProbe.NewDir("qs-bt-" + kind);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture.Replace(plain, made) };
        using var app = BarApp.Launch("qs-bt-" + kind, "light", env: env, extra: new[] { "--bench-out=" + dir });
        var w = Open(app, dir);
        var t = El(w, "qs.tile.bluetooth");
        Assert.IsTrue(Host.Until(() => Help(t) == sub, 3000), $"the Bluetooth tile says \"{Help(t)}\", not \"{sub}\"");
        ClickEl(t);
        if (logged != null) Has(dir, logged, "the click did not do its own thing");
        if (note != null) Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByName(note)) != null, 3000), $"the panel does not say \"{note}\"");
        if (kind != "switch") Assert.IsFalse(FrameProbe.Log(dir).Contains("bluetooth=true"), "a radio that cannot be switched was asked to switch");
    }
}
