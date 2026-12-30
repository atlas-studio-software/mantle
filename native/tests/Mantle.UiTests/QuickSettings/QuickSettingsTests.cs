using System.Text.Json;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.QuickSettings;

/// <summary>
/// The quick-settings pop-up (Surfaces/Bar/QuickSettings, lane native-bar-qs) from outside: it opens from the bar's
/// speaker, network and battery buttons, draws MANTLE_TEST_QS's made-up readings (so every runner sees the same panel),
/// and every click is a DRY RUN in --test: the log says what would have been sent, and the runner's Wi-Fi, volume and
/// power mode are never changed. Ids: docs/lanes/quick-settings.md.
/// </summary>
[TestClass]
public class QuickSettingsTests
{
    public const string Fixture = "{\"volume\":{\"level\":62,\"muted\":false}," +
        "\"wifi\":{\"ok\":true,\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Mantle test\",\"band\":\"5 GHz\",\"signal\":80}," +
        "\"bluetooth\":{\"ok\":true,\"present\":true,\"on\":false,\"radio\":\"off\",\"canSwitch\":true}," +
        "\"brightness\":{\"ok\":true,\"present\":true,\"level\":70}," +
        "\"nightlight\":{\"ok\":true,\"present\":true,\"on\":false}," +
        "\"power\":{\"ok\":true,\"present\":true,\"saver\":false,\"percent\":72,\"ac\":true,\"charging\":true}," +
        "\"powermode\":{\"ok\":true,\"mode\":\"balanced\",\"inForce\":\"balanced\",\"available\":true,\"settable\":true,\"source\":\"ac\",\"saver\":false,\"reason\":null}," +
        // the second tile row (Electron's mock: ui/bar/mock-mantle.js qxState / pjState)
        "\"qstiles\":{\"on\":true,\"dnd\":{\"ok\":true,\"on\":false,\"writable\":true,\"reason\":null,\"rule\":null}," +
        "\"airplane\":{\"ok\":true,\"on\":false,\"canSet\":true,\"reason\":null},\"focus\":null,\"timer\":{\"ok\":true,\"reason\":null}}," +
        "\"project\":{\"on\":true,\"read\":{\"current\":\"extend\",\"available\":[\"internal\",\"clone\",\"extend\",\"external\"],\"unavailable\":{},\"connected\":2}}}";

    /// Lane qs-click-guard (EM t_3c8d4f): QsClick's guarded real click (as QuickSettingsTilesTests and CornersRowTests):
    /// the point must be the app's own window before the click, else the runner's taskbar is taken off the bar first.
    /// Never a retry (QsClick.Click, not QsClick.Until); the click and its 350 ms settle are as before.
    static void ClickEl(AutomationElement e) => QsClick.Click(e);

    public TestContext TestContext { get; set; } = null!;

    /// A failed test leaves its screen behind (as BarTests' cleanup), so the next miss comes with a picture.
    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot(TestContext.TestName ?? "test");
        Host.KillAll();
    }
    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }

    static (BarApp App, string Dir) Launch(string profile, string theme = "light", string? fixture = Fixture)
    {
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string>();
        if (fixture != null) env["MANTLE_TEST_QS"] = fixture;
        var app = BarApp.Launch(profile, theme, env: env, extra: new[] { "--bench-out=" + dir });
        return (app, dir);
    }

    static AutomationElement Panel(BarApp app, string dir)
    {
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open. Log:\n" + Tail(dir));
        var w = Host.Uia.FromHandle(h);
        var p = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("qs.panel")), 3000);
        Assert.IsNotNull(p, "the pop-up has no qs.panel");
        return w;
    }

    static AutomationElement El(AutomationElement w, string id)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 3000);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);

    /// The top-level window under a screen point and its process (0 when none).
    static (IntPtr Top, uint Pid) Under(System.Drawing.Point at)
    {
        IntPtr h = WindowFromPoint(at);
        IntPtr top = h == IntPtr.Zero ? IntPtr.Zero : GetAncestor(h, 2 /* GA_ROOT */);
        uint pid = 0;
        if (top != IntPtr.Zero) GetWindowThreadProcessId(top, out pid);
        return (top, pid);
    }

    /// Lane qs-click-guard (EM t_3c8d4f): the intermittent "quick settings did not open" of
    /// Opens_from_the_speaker_draws_the_readings_and_every_click_is_a_dry_run (runs 20261116-064001 and
    /// 20261202-094717-2a563d: no press in the app's log) made deterministic. The runner's auto-hidden taskbar holds the
    /// foreground and so lies over Mantle's bar (QsClick.cs, Win32.TaskbarAutoHide); this class's click must still reach
    /// the speaker and open the panel. Precondition: the taskbar really is the window under bar.volume; if the runner
    /// will not put it there, the test is Inconclusive, never a pass. The taskbar is always put back down (finally).
    [TestMethod]
    public void A_click_on_the_speaker_while_the_runners_taskbar_holds_the_front_still_opens_quick_settings()
    {
        var (app, dir) = Launch("qs-taskbar-front");
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        var vol = app.Find("bar.volume");
        var r = vol.BoundingRectangle;
        var at = new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        IntPtr tray = FindWindowW("Shell_TrayWnd", null);
        try
        {
            if (tray == IntPtr.Zero) Assert.Inconclusive("this runner has no Windows taskbar (Shell_TrayWnd), so it cannot lie over the bar");
            bool front = ZOrder.Foreground(tray);
            bool over = Host.Until(() => Under(at).Top == tray, 2000);
            Console.WriteLine($"qs taskbar front: the taskbar {(front ? "took" : "did NOT take")} the foreground; under {at}: {(over ? "the taskbar" : "pid " + Under(at).Pid)}");
            if (!over) Assert.Inconclusive($"the runner would not put its taskbar over bar.volume at {at} (foreground {(front ? "taken" : "refused")}), so this case could not be set up");
            ClickEl(vol);
            Panel(app, dir);
            Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel opened from bar.volume", 2000), "no opened line. Log:\n" + Tail(dir));
        }
        finally { Win32.TaskbarAutoHide(true); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
    static string TrayRect(IntPtr h) => GetWindowRect(h, out var r) ? $"{r.Left},{r.Top},{r.Right},{r.Bottom}" : "no rect";

    /// The taskbar's "Show hidden icons" flyout when it is open (Windows 11's XAML island, else Windows 10's window).
    static IntPtr Flyout()
    {
        foreach (var cls in new[] { "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow" })
        {
            IntPtr h = FindWindowW(cls, null);
            if (h != IntPtr.Zero && Win32.IsWindowVisible(h)) return h;
        }
        return IntPtr.Zero;
    }

    /// Lane now-live (EM t_804367), from run g_e5f4c2 (20261203-004848-7e62ae): the guard of the test above failed with
    /// "bar.volume ... is covered by '' [Shell_TrayWnd]" while the taskbar's "Show hidden icons" flyout was open (the failure's
    /// picture; its arrow sits at about bar.volume's point, so an unguarded click there opens it). In the WDE's run
    /// 20261202-212017-c7e9cf the same guard took a taskbar that only held the foreground off the bar. Auto-hide alone does
    /// not drop a taskbar whose flyout is open, so the guard must let the shell go first. Set-up: auto-hide off (the taskbar
    /// on the bottom edge, over the bar), the flyout opened through UI Automation, auto-hide back on WITHOUT handing the
    /// foreground away (as it was on the runner). Precondition: the flyout is open and the taskbar is the window under
    /// bar.volume, else Inconclusive, never a pass. The class's guarded click must still open quick settings.
    [TestMethod]
    public void A_click_on_the_speaker_while_the_taskbars_hidden_icons_flyout_is_open_still_opens_quick_settings()
    {
        var (app, dir) = Launch("qs-taskbar-flyout");
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        var vol = app.Find("bar.volume");
        System.Drawing.Point Centre()
        {
            var r = vol.BoundingRectangle;
            return new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }
        var at = Centre();
        IntPtr tray = FindWindowW("Shell_TrayWnd", null);
        try
        {
            if (tray == IntPtr.Zero) Assert.Inconclusive("this runner has no Windows taskbar (Shell_TrayWnd)");
            string hidden = TrayRect(tray);
            Win32.TaskbarAutoHide(false);
            bool front = ZOrder.Foreground(tray);
            // the arrow: a button of the taskbar named "Show hidden icons" (Windows' own words, any case)
            var arrow = Host.Until(() => Host.Uia.FromHandle(tray).FindAllDescendants()
                .FirstOrDefault(e => (e.Properties.Name.ValueOrDefault ?? "").Contains("hidden icons", StringComparison.OrdinalIgnoreCase)), 3000);
            if (arrow == null) Assert.Inconclusive("this runner's taskbar has no \"Show hidden icons\" arrow, so the flyout case cannot be set up");
            if (arrow!.Patterns.Invoke.IsSupported) arrow.Patterns.Invoke.Pattern.Invoke();
            else { var ar = arrow.BoundingRectangle; ZOrder.Click(ar.Left + ar.Width / 2, ar.Top + ar.Height / 2); }
            IntPtr fly = IntPtr.Zero;
            bool open = Host.Until(() => (fly = Flyout()) != IntPtr.Zero, 3000);
            if (!open) Assert.Inconclusive("the \"Show hidden icons\" flyout did not open on this runner");
            Win32.TaskbarAutoHide(true, handOff: false);
            // the bar may move when the taskbar's work area changes: aim at where bar.volume is now
            bool over = Host.Until(() => { at = Centre(); return Under(at).Top == tray && Flyout() != IntPtr.Zero; }, 3000);
            IntPtr fg = Win32.GetForegroundWindow();
            GetWindowThreadProcessId(fg, out uint fgPid);
            Console.WriteLine($"qs taskbar flyout: auto-hide off then on (taskbar {hidden} -> {TrayRect(tray)}); the taskbar {(front ? "took" : "did NOT take")} the foreground; flyout open {Flyout() != IntPtr.Zero}; in front: '{Win32.Title(fg)}' (pid {fgPid}){(fg == tray ? " = the taskbar" : fg == fly ? " = the flyout" : "")}; under {at}: {(Under(at).Top == tray ? "the taskbar" : "pid " + Under(at).Pid)}");
            if (!over) Assert.Inconclusive($"the runner would not keep its taskbar over bar.volume at {at} with the flyout open, so this case could not be set up");
            ClickEl(vol);
            Panel(app, dir);
            Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel opened from bar.volume", 2000), "no opened line. Log:\n" + Tail(dir));
        }
        finally
        {
            if (Flyout() != IntPtr.Zero) FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            Win32.TaskbarAutoHide(true);
        }
    }

    [TestMethod]
    public void Opens_from_the_speaker_draws_the_readings_and_every_click_is_a_dry_run()
    {
        var (app, dir) = Launch("qs-dry");
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        ClickEl(app.Find("bar.volume"));
        var w = Panel(app, dir);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel opened from bar.volume", 2000), "no opened line. Log:\n" + Tail(dir));

        var wifi = El(w, "qs.tile.wifi");
        Assert.IsTrue(Host.Until(() => Status(wifi).StartsWith("on"), 3000), "Wi-Fi is not drawn on: " + Status(wifi));
        Assert.AreEqual("Mantle test · 5 GHz", Help(wifi));
        Assert.AreEqual("off", Status(El(w, "qs.tile.bluetooth")));
        Assert.AreEqual("Off · Settings", Help(El(w, "qs.tile.saver")));
        Assert.AreEqual("62%", El(w, "qs.volume.value").Name);
        Assert.AreEqual("70%", El(w, "qs.brightness.value").Name);
        Assert.AreEqual("72% · charging", El(w, "qs.power").Name);
        Host.Screenshot("qs-open-light");

        // Wi-Fi off: the tile flips, and nothing is sent to Windows
        ClickEl(wifi);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: dry run (--test): wifi=false would ask the sidecar wifi {\"on\":false}; nothing was sent, Windows was not changed", 3000), "no dry-run line. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => Status(wifi).StartsWith("off"), 2000), "the Wi-Fi tile did not flip: " + Status(wifi));
        Assert.IsTrue(FrameProbe.LogHas(dir, "mantle: qs.set wifi=false -> ok, reads false", 2000), "no set line. Log:\n" + Tail(dir));

        // mute: the same
        var mute = El(w, "qs.mute");
        ClickEl(mute);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: dry run (--test): mute=true would ask the sidecar volume {\"muted\":true}", 3000), "no mute dry run. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => Status(El(w, "qs.mute")) == "muted", 2000), "mute did not show muted");

        // the energy saver tile and the footer's two links only say what they would open in a test run (BAR-563, 570, 571)
        foreach (var (id, words) in new[] {
            ("qs.tile.saver", "would open energy saver settings (ms-settings:batterysaver)"),
            ("qs.windows", "would open Windows quick settings (ms-actioncenter:controlcenter"),
            ("qs.gear", "would open settings (ms-settings:)") }) {
            ClickEl(El(w, id));
            Assert.IsTrue(FrameProbe.LogHas(dir, "qs: dry run (--test): " + words, 3000), $"no dry-run line after a click on {id}. Log:\n" + Tail(dir));
            Thread.Sleep(500);   // the note under the tiles moves the footer once
        }

        // power mode: one level down since lane r15-quick-settings (the sparse layout), so More settings first
        ClickEl(El(w, "qs.more.row"));
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the More settings view opened", 2000), "More settings did not open. Log:\n" + Tail(dir));
        Assert.AreEqual("chosen", Status(El(w, "qs.powermode.balanced")));
        // a change in a test run is refused with Electron's words, and the row says so
        ClickEl(El(w, "qs.powermode.performance"));
        Assert.IsTrue(FrameProbe.LogHas(dir, "powermode: set performance (dry run): refused (this is a test run, so Windows was not changed)", 3000), "no power mode line. Log:\n" + Tail(dir));
        // the refusal is the row's note (powermode.js .pmnote), as Electron words it
        Assert.IsTrue(Host.Until(() => El(w, "qs.powermode.note").Name == "Power mode did not change: this is a test run, so Windows was not changed.", 2000), "the power mode row did not say why");
        Assert.AreEqual("chosen", Status(El(w, "qs.powermode.balanced")), "the mode moved although Windows was not changed");

        // its own button again closes it, and the watch is let go
        ClickEl(app.Find("bar.volume"));
        IntPtr h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 2000), "quick settings did not close on its own button");
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel closed (its button was clicked again); its watch is let go", 2000), "no closed line. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("NOT DONE"), "a set failed:\n" + Tail(dir));
    }

    /// Lane r15-quick-settings, the sparse layout (apps-r3/mantle-bar panels/quick.js): the main view has the tiles, the
    /// two sliders, ONE row "More settings" and the footer, and no power mode, game mode or hot corners row; that row goes
    /// one level down to a view with a back arrow, the title "More settings" and those rows, and no footer.
    [TestMethod]
    public void Sparse_main_view_has_the_more_settings_row_and_its_view_holds_the_rows()
    {
        var (app, dir) = Launch("qs-sparse");
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        ClickEl(app.Find("bar.volume"));
        var w = Panel(app, dir);
        var row = El(w, "qs.more.row");
        Assert.AreEqual("More settings", row.Name);
        Assert.AreEqual("Power mode, game mode, top bar, hot corners", Help(row));
        foreach (var id in new[] { "qs.tile.wifi", "qs.more.wifi", "qs.more.bluetooth", "qs.brightness", "qs.volume", "qs.mute", "qs.more.sound", "qs.power", "qs.windows", "qs.gear" })
            El(w, id);
        foreach (var id in new[] { "qs.powermode.balanced", "qs.gamemode.switch", "qs.topbar.button", "qs.corners.grid", "qs.view.more-settings" })
            Assert.IsNull(w.FindFirstDescendant(cf => cf.ByAutomationId(id)), id + " is drawn on the main view; the sparse layout keeps it one level down");
        Host.Screenshot("qs-sparse-light");

        ClickEl(row);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the More settings view opened", 2000), "More settings did not open. Log:\n" + Tail(dir));
        Assert.IsNotNull(El(w, "qs.view.more-settings"));
        Assert.AreEqual("More settings", El(w, "qs.more.title").Name);
        var back = El(w, "qs.more.back");
        Assert.AreEqual("Back to quick settings", back.Name);
        foreach (var id in new[] { "qs.powermode.balanced", "qs.powermode.performance", "qs.gamemode.switch", "qs.corners.grid" })
            El(w, id);
        // no footer one level down: the main view (and its footer) is gone once its sink ends
        Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("qs.power")) == null && w.FindFirstDescendant(cf => cf.ByAutomationId("qs.more.row")) == null, 2000),
            "the main view (its footer, the More settings row) is still drawn under the More settings view");
        Host.Screenshot("qs-more-settings-light");
        // one heading for all four rows, and the line under a row starts where its heading does (quick.css .qs-head, .qs-why)
        var page = El(w, "qs.view.more-settings").BoundingRectangle;
        string heads = "";
        Assert.IsTrue(Host.Until(() => {
            var seen = new[] { "Power mode", "Game mode", "Top bar", "Hot corners" }
                .Select(n => (Name: n, Box: w.FindFirstDescendant(cf => cf.ByName(n).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)))?.BoundingRectangle ?? default))
                .Append((Name: "the line under Game mode", Box: w.FindFirstDescendant(cf => cf.ByAutomationId("qs.gamemode.why"))?.BoundingRectangle ?? default))
                .Where(h => h.Box.Height > 0 && h.Box.Bottom < page.Bottom).ToArray();   // the last rows can be scrolled out
            heads = string.Join(", ", seen.Select(h => $"{h.Name} {h.Box}"));
            var names = seen.Where(h => !h.Name.StartsWith("the line")).ToArray();
            return names.Length >= 2 && names.All(h => h.Box.Height == names[0].Box.Height) && seen.All(h => Math.Abs(h.Box.Left - names[0].Box.Left) <= 1);
        }, 2000), $"the rows' headings are not one size and one left edge (the view is {page}): {heads}");

        ClickEl(back);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the More settings view closed (the back arrow)", 2000), "the back arrow did not leave the view. Log:\n" + Tail(dir));
        Assert.IsNotNull(El(w, "qs.more.row"));
        Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("qs.view.more-settings")) == null, 2000), "the More settings view is still drawn after the back arrow");
    }

    /// The prototype's More settings view holds four rows; the fourth is the Top bar row (round 2 C, Electron master
    /// ui/bar/topbarhide.js): "Top bar", one status line from topbar.state, and a Hide / Show top bar button. It is read,
    /// never pressed here (a press hides this test's top bar; Core TopBarQsRowTests covers the words and the press).
    [TestMethod]
    public void More_settings_view_has_a_top_bar_row()
    {
        var (app, dir) = Launch("qs-topbar-row");
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        ClickEl(app.Find("bar.volume"));
        var w = Panel(app, dir);
        Assert.IsNull(w.FindFirstDescendant(cf => cf.ByAutomationId("qs.topbar")), "the Top bar row is drawn on the main view; the sparse layout keeps it one level down");
        ClickEl(El(w, "qs.more.row"));
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the More settings view opened", 2000), "More settings did not open. Log:\n" + Tail(dir));
        Assert.AreEqual("Top bar", El(w, "qs.topbar").Name);
        var sub = El(w, "qs.topbar.sub");
        var btn = El(w, "qs.topbar.button");
        // the status comes from topbar.state once it answers; "Unavailable" would mean the top bar never answered
        Assert.IsTrue(Host.Until(() => (sub.Name ?? "").Length > 0 && sub.Name != "Unavailable", 4000), $"the Top bar row says \"{sub.Name}\" (topbar.state did not answer?). Log:\n" + Tail(dir));
        Console.WriteLine($"Top bar row: \"{sub.Name}\", button \"{btn.Name}\"");
        Assert.IsTrue(btn.Name is "Hide top bar" or "Show top bar", $"the button says \"{btn.Name}\"");
        StringAssert.Contains(sub.Name, "·", "the status line is not one of the row's states");
        Host.Screenshot("qs-topbar-row-light");
    }

    /// The four headings of More settings and the words on their right share one edge each: 4 in from the row, as the
    /// prototype draws them (quick.css .qs-head). Power mode alone was inset once, so its heading stood 4 px off the rest.
    [TestMethod]
    public void The_four_headings_of_more_settings_line_up_on_both_sides()
    {
        var (app, dir) = Launch("qs-heading-edges");
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        ClickEl(app.Find("bar.volume"));
        var w = Panel(app, dir);
        ClickEl(El(w, "qs.more.row"));
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the More settings view opened", 2000), "More settings did not open. Log:\n" + Tail(dir));

        var button = El(w, "qs.topbar.button");   // as wide as the row, so its edges are the row's
        var rows = new[] { ("Power mode", "qs.powermode.sub"), ("Game mode", "qs.gamemode.sub"), ("Top bar", "qs.topbar.sub"), ("Hot corners", "qs.corners.sub") }
            .Select(r => (Name: r.Item1, Value: El(w, r.Item2), Head: Host.Until(() => w.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text).And(cf.ByName(r.Item1))), 3000)))
            .ToArray();
        foreach (var r in rows)
        {
            Assert.IsNotNull(r.Head, $"no heading \"{r.Name}\" in More settings");
            Assert.IsTrue(Host.Until(() => (r.Value.Name ?? "").Length > 0 && r.Value.BoundingRectangle.Width > 0, 4000), $"nothing stands on the right of \"{r.Name}\". Log:\n" + Tail(dir));
        }
        string Places() => string.Join("; ", rows.Select(r => $"{r.Name} {r.Head!.BoundingRectangle.Left}..{r.Value.BoundingRectangle.Right} (\"{r.Value.Name}\")")) + $"; the row {button.BoundingRectangle.Left}..{button.BoundingRectangle.Right}";
        Assert.IsTrue(Host.Until(() => { string a = Places(); Thread.Sleep(200); return a == Places(); }, 5000), "the view did not come to rest: " + Places());
        Console.WriteLine("QS-HEADINGS " + Places());
        Host.Screenshot("qs-heading-edges-light");

        double scale = Win32.GetDpiForWindow(app.Hwnd) / 96.0;
        var edge = button.BoundingRectangle;
        foreach (var r in rows)
        {
            Assert.AreEqual(4 * scale, r.Head!.BoundingRectangle.Left - edge.Left, 1.01, $"\"{r.Name}\" does not start 4 in from the row: {Places()}");
            Assert.AreEqual(4 * scale, edge.Right - r.Value.BoundingRectangle.Right, 1.01, $"the words on the right of \"{r.Name}\" do not end 4 in from the row: {Places()}");
        }
    }

    /// Lane r15-quick-settings, the offline state (the prototype's ?net=off): MANTLE_TEST_NET=off draws the bar's network
    /// button offline whatever the runner's network is, and the Wi-Fi tile follows the same switch (BarWindow.Network.cs
    /// sets QsPanel.ForcedOffline): on, "Not connected" (one bar lit, the rest faint), never the fixture's network.
    [TestMethod]
    public void Offline_test_switch_draws_the_wifi_tile_not_connected_like_the_bar_button()
    {
        string dir = FrameProbe.NewDir("qs-netoff");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = Fixture, ["MANTLE_TEST_NET"] = "off" };
        using var app = BarApp.Launch("qs-netoff", "light", env: env, extra: new[] { "--bench-out=" + dir });
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        var net = app.Find("bar.network");
        Assert.IsTrue(Host.Until(() => (net.Name ?? "") == "Not connected, Wi-Fi is on but not connected to a network", 8000), $"the network button is named \"{net.Name}\"");
        ClickEl(net);
        var w = Panel(app, dir);
        var wifi = El(w, "qs.tile.wifi");
        Assert.IsTrue(Host.Until(() => Help(wifi) == "Not connected", 3000), $"the Wi-Fi tile says \"{Help(wifi)}\", not \"Not connected\"");
        StringAssert.StartsWith(Status(wifi), "on", "the Wi-Fi tile is not drawn on (Wi-Fi on, nothing connected)");
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: MANTLE_TEST_NET=off: the Wi-Fi tile is drawn on and not connected", 2000), "no offline line. Log:\n" + Tail(dir));
        Host.Screenshot("qs-offline-light");
    }

    /// Lane r16-trial-fixes: the launcher's window had room round its island (the shadow's) that took a click without
    /// closing it. Quick settings (a levitated pop-up in the islands look) has no such room: its window region is the
    /// island's rounded shape (PopupWindow.Place / Clip; the motion slack below it is in the region only while a motion
    /// runs), so a click just below the island reaches what is under it and the outside watch closes the pop-up.
    [TestMethod]
    public void A_click_just_below_the_island_closes_quick_settings_as_an_outside_click()
    {
        string dir = FrameProbe.NewDir("qs-below");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = Fixture };
        using var app = BarApp.Launch("qs-below", "light", env: env, extra: new[] { "--bench-out=" + dir, "--test-popwatch" });
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: a --test run with MANTLE_TEST_QS", 15000), "the fixture was not taken. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "pop-ups: the outside watch arms while one is open", 3000), "--test-popwatch did not arm the outside watch. Log:\n" + Tail(dir));
        ClickEl(app.Find("bar.volume"));
        Panel(app, dir);
        IntPtr h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings");
        Assert.IsTrue(FrameProbe.LogHas(dir, "pop-up Quick settings: shown at ", 3000), "quick settings never said where it was shown. Log:\n" + Tail(dir));
        // the island's rectangle (physical px) as the host placed it, without the motion slack below it
        var m = Regex.Match(FrameProbe.Log(dir), @"pop-up Quick settings: shown at (-?\d+),(-?\d+) (\d+)x(\d+)(, levitated)?");
        Assert.IsTrue(m.Success, "the shown line has no rectangle. Log:\n" + Tail(dir));
        int l = int.Parse(m.Groups[1].Value), t = int.Parse(m.Groups[2].Value), w = int.Parse(m.Groups[3].Value), ht = int.Parse(m.Groups[4].Value);
        string look = m.Groups[5].Success ? "levitated" : "not levitated";
        double s = Win32.GetDpiForWindow(h) / 96.0;
        Thread.Sleep(800);   // the entrance has landed: the region is the island's shape again
        int x = l + w / 2, y = t + ht + (int)Math.Round(10 * s);
        ZOrder.Click(x, y);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 2000), $"a click 10 DIP below the island ({look}) at ({x}, {y}) did not close quick settings. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "pop-up Quick settings: closed (a left click outside)", 2000), "the close was not an outside click. Log:\n" + Tail(dir));
    }

    [TestMethod]
    public void Opens_from_network_and_battery_in_dark_and_reads_the_runner_without_a_fixture()
    {
        var (app, dir) = Launch("qs-dark", "dark", fixture: null);
        using var _ = app;
        ClickEl(app.Find("bar.network"));
        var w = Panel(app, dir);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel opened from bar.network", 2000), "no opened line. Log:\n" + Tail(dir));
        // the runner's own readings (read only): every tile says something, never a blank
        foreach (var id in new[] { "qs.tile.wifi", "qs.tile.bluetooth", "qs.tile.nightlight", "qs.tile.saver",
                                  "qs.tile.airplane", "qs.tile.dnd", "qs.tile.focus", "qs.tile.project", "qs.tile.cast" })
            Assert.IsTrue(Host.Until(() => Help(El(w, id)).Length > 0, 3000), id + " has no words");
        Assert.IsTrue(El(w, "qs.power").Name.Length > 0, "the footer has no battery line");
        Host.Screenshot("qs-open-dark-runner");
        // lane r14-bar-review: with no battery the bar has no battery button (it takes no room), so the battery click is
        // only made on a machine with one; on the runner the test says so instead of passing quietly
        var (hasBattery, noBattery) = Win32.Battery();
        if (!hasBattery) {
            Assert.IsNull(app.TryFind("bar.battery", 500), $"this machine has no battery ({noBattery}), yet the bar shows a battery button");
            Assert.IsFalse(FrameProbe.Log(dir).Contains("qs.set"), "a set was made without a click");
            Assert.Inconclusive($"the battery button was not clicked: {noBattery}, so the bar draws no battery button (the network part ran)");
        }
        ClickEl(app.Find("bar.battery"));   // another anchor of the same pop-up: closes it (one toggle per key)
        IntPtr h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 2000), "the battery button did not close it");
        ClickEl(app.Find("bar.battery"));
        Panel(app, dir);
        Assert.IsTrue(FrameProbe.LogHas(dir, "qs: the panel opened from bar.battery", 2000), "the battery button did not open it. Log:\n" + Tail(dir));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("qs.set"), "a set was made without a click");
    }
}
