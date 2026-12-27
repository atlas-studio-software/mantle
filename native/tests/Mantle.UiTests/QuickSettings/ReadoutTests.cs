using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.QuickSettings;

/// <summary>
/// The bar's speaker, network and battery buttons (Surfaces/Bar/QuickSettings/BarWindow.Readouts.cs, lane n-bar-qs): what
/// they are called from a made-up reading, the wheel, the right and middle clicks, and the slider moving the speaker.
/// The words and glyphs themselves are Mantle.Core's (ReadoutViewTests). Every set is a DRY RUN in --test (the log says what
/// would have been sent), so the runner's volume, network and power are never changed.
/// </summary>
[TestClass]
public class ReadoutTests
{
    /// QuickSettingsTests.Fixture (volume 62, the network "Mantle test" at 80 %) with a "battery" part.
    static string With(string battery) => QuickSettingsTests.Fixture[..^1] + ",\"battery\":" + battery + "}";
    const string Charging = "{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":true,\"charging\":true}";

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot(TestContext.TestName ?? "test");
        FrameProbe.CursorAway();
        Host.KillAll();
    }

    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";

    static (BarApp App, string Dir) Launch(string profile, string fixture, params (string Key, string Value)[] more)
    {
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = fixture };
        foreach (var (k, v) in more) env[k] = v;
        var app = BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir });
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        return (app, dir);
    }

    /// A second start of the same profile (a --test surface command), waited for.
    static void Second(BarApp app, string arg, params (string Key, string Value)[] env)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = System.Diagnostics.Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    static AutomationElement Named(BarApp app, string id, string name, string dir, int ms = 8000)
    {
        var e = app.Find(id);
        Assert.IsTrue(Host.Until(() => (e.Name ?? "") == name, ms), $"{id} is named \"{e.Name}\", not \"{name}\". Log:\n" + Tail(dir));
        return e;
    }

    static AutomationElement Panel(BarApp app, string dir)
    {
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open. Log:\n" + Tail(dir));
        return Host.Uia.FromHandle(h);
    }

    /// The middle of a bar button, with the runner's taskbar taken off it first (QsClick's guard) and the pointer on it.
    static System.Drawing.Point Over(BarApp app, AutomationElement e)
    {
        var r = e.BoundingRectangle;
        var at = new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        QsClick.Clear(at, app.Proc.Id, e.Properties.AutomationId.ValueOrDefault ?? "");
        Mouse.Position = at;
        return at;
    }

    [TestMethod]
    public void The_three_buttons_are_named_by_their_first_readings()
    {
        var (app, dir) = Launch("ro-names", With(Charging));
        using var _ = app;
        Named(app, "bar.volume", "Volume 62%", dir);
        var net = Named(app, "bar.network", "Mantle test, Internet access", dir);
        Assert.AreEqual("connected", Status(net));
        var bat = Named(app, "bar.battery", "Battery status: 72% available (plugged in, charging)", dir);
        Assert.AreEqual("charging", Status(bat));
        Host.Screenshot("bar-readouts-light");
    }

    [TestMethod]
    public void A_battery_that_cannot_be_read_stays_on_the_bar_and_says_so()
    {
        var (app, dir) = Launch("ro-battery-unread", With("{\"ok\":false,\"reason\":\"Windows is busy\"}"));
        using var _ = app;
        var bat = Named(app, "bar.battery", "Battery status: unknown", dir);
        Assert.AreEqual("error", Status(bat));
        Host.Screenshot("bar-battery-unread-light");
    }

    [TestMethod]
    public void The_wheel_over_the_speaker_moves_the_volume_two_percent_a_notch()
    {
        var (app, dir) = Launch("ro-wheel", QuickSettingsTests.Fixture);
        using var _ = app;
        var vol = Named(app, "bar.volume", "Volume 62%", dir);
        Over(app, vol);
        FrameProbe.Wheel(1);
        Named(app, "bar.volume", "Volume 64%", dir, 3000);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: dry run (--test): volume=64 ", 3000), "the notch was not sent. Log:\n" + Tail(dir));
        Thread.Sleep(600);   // past the 400 ms rest: the next notch counts from the level that was read back
        Assert.AreEqual("Volume 64%", vol.Name, "the speaker did not keep what the wheel set");
        FrameProbe.Wheel(-1);
        Named(app, "bar.volume", "Volume 62%", dir, 3000);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: dry run (--test): volume=62 ", 3000), "the notch down was not sent. Log:\n" + Tail(dir));
    }

    [TestMethod]
    public void A_right_or_a_middle_click_on_the_speaker_opens_the_app_volumes_and_nothing_of_the_bar()
    {
        var (app, dir) = Launch("ro-mixer", QuickSettingsTests.Fixture);
        using var _ = app;
        var vol = Named(app, "bar.volume", "Volume 62%", dir);
        Mouse.RightClick(Over(app, vol));
        Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: opened by a right click on the speaker", 4000), "the right click did not open the app volumes. Log:\n" + Tail(dir));
        Mouse.Click(Over(app, vol), MouseButton.Middle);
        Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: opened by a middle click on the speaker", 4000), "the middle click did not open the app volumes. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("qs: the panel opened", StringComparison.Ordinal), "quick settings opened as well. Log:\n" + Tail(dir));
    }

    /// The volume pop-up switched off (features.json, as the tray's switch saves it) refuses the app volumes, so quick
    /// settings opens and says why.
    [TestMethod]
    public void App_volumes_that_cannot_open_send_the_click_to_quick_settings_with_the_reason()
    {
        const string profile = "ro-mixer-off";
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        Directory.CreateDirectory(ud);
        File.WriteAllText(Path.Combine(ud, "features.json"), "{\"osd\":false}");
        var (app, dir) = Launch(profile, QuickSettingsTests.Fixture);
        using var _ = app;
        var vol = Named(app, "bar.volume", "Volume 62%", dir);
        Mouse.RightClick(Over(app, vol));
        Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: did not open by a right click: ", 4000), "the refusal is not in the log. Log:\n" + Tail(dir));
        var w = Panel(app, dir);
        var said = Host.Until(() => w.FindFirstDescendant(cf => cf.ByName("App volumes did not open: The pop-up is switched off in the tray")), 3000);
        Assert.IsNotNull(said, "quick settings does not say why the app volumes did not open. Log:\n" + Tail(dir));
        Host.Screenshot("qs-mixer-refused-light");
    }

    [TestMethod]
    public void A_right_click_on_the_network_button_opens_quick_settings_and_the_slider_moves_the_speaker()
    {
        var (app, dir) = Launch("ro-slider", QuickSettingsTests.Fixture);
        using var _ = app;
        var net = Named(app, "bar.network", "Mantle test, Internet access", dir);
        Mouse.RightClick(Over(app, net));
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel opened from bar.network", 3000), "the right click did not open quick settings. Log:\n" + Tail(dir));
        var w = Panel(app, dir);
        var slider = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("qs.volume")), 3000);
        Assert.IsNotNull(slider, "no qs.volume");
        slider!.Patterns.RangeValue.Pattern.SetValue(30);
        Named(app, "bar.volume", "Volume 30%", dir, 3000);
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar volume: Volume 30%, 1 waves", 2000), "the speaker's glyph did not follow the slider. Log:\n" + Tail(dir));
    }

    /// MANTLE_TEST_OSD holds the volume pop-up up for 20 s (osd.testShow), so only the bar's own pop-up can take it down.
    [TestMethod]
    public void Opening_a_pop_up_of_the_bar_takes_the_volume_pop_up_down()
    {
        var (app, dir) = Launch("ro-osd-down", QuickSettingsTests.Fixture, ("MANTLE_TEST_OSD", "{\"level\":62}"));
        using var _ = app;
        bool Up() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle volume"));
        Second(app, "--test-surface=show:osd", ("MANTLE_TEST_QS", QuickSettingsTests.Fixture), ("MANTLE_TEST_OSD", "{\"level\":62}"));
        Assert.IsTrue(Host.Until(Up, 10000), "the volume pop-up never came up. Log:\n" + Tail(dir));
        QsClick.Click(app.Find("bar.network"));
        Panel(app, dir);
        Assert.IsTrue(Host.Until(() => !Up(), 3000), "the volume pop-up stayed over quick settings. Log:\n" + Tail(dir));
    }
}
