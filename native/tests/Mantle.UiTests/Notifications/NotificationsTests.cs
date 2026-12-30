using System.Drawing;
using System.Drawing.Imaging;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Notifications;

/// <summary>
/// The bar's right cluster from outside (lane native-r7-notif): the bell and its notification centre, the tray strip
/// with its per-theme tones, the chips on the "more" pip and the More menu. MANTLE_TEST_NOTIFS and MANTLE_TEST_TRAY are
/// the lists (the runner's own are never read), and every dismiss, clear, open, tray click and key press is a DRY RUN:
/// the log says what would have been sent. Ids: docs/lanes/notifications.md.
/// </summary>
[TestClass]
public class NotificationsTests
{
    static long Ago(int min) => DateTimeOffset.Now.ToUnixTimeMilliseconds() - min * 60000L;

    /// Three apps, four toasts, two unread (the newest two), one that cannot be opened.
    internal static string Toasts() =>   // also OlderSurfacesThemeFlipTests' notifs case
        "[{\"id\":104,\"aumid\":\"com.squirrel.Discord.Discord\",\"app\":\"Discord\",\"timeMs\":" + Ago(2) + ",\"title\":\"Alex\",\"body\":\"are you still coming to dinner tonight?\",\"attribution\":\"#general\",\"opens\":\"app\",\"unread\":true}," +
        "{\"id\":103,\"aumid\":\"com.squirrel.Discord.Discord\",\"app\":\"Discord\",\"timeMs\":" + Ago(26) + ",\"title\":\"Jordan\",\"body\":\"sent a picture\",\"opens\":\"app\",\"unread\":true}," +
        "{\"id\":101,\"aumid\":\"com.readdle.SparkDesktop\",\"app\":\"Spark\",\"timeMs\":" + Ago(180) + ",\"title\":\"Calendar update\",\"body\":\"Your Saturday meeting has moved.\",\"opens\":\"app\",\"unread\":false}," +
        "{\"id\":90,\"aumid\":\"NotifyIconGeneratedAumid_1\",\"app\":\"A notification-area icon\",\"timeMs\":" + Ago(300) + ",\"title\":\"Sync paused\",\"body\":\"Resume from the tray icon.\",\"opens\":\"none\",\"opensWhy\":\"it came from a notification-area icon\",\"unread\":false}]";

    /// A 16 px square in one colour as a data: PNG (the tray's picture shape).
    static string Png(Color c)
    {
        using var b = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        for (int y = 3; y < 13; y++) for (int x = 3; x < 13; x++) b.SetPixel(x, y, c);
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    const string Hid = "is in Windows' hidden-icons flyout, which only exists while that flyout is open";
    static string Tray() =>
        "[{\"id\":\"n:1\",\"title\":\"Windows Update\",\"icon\":\"" + Png(Color.FromArgb(255, 255, 255, 255)) + "\",\"promoted\":true,\"clickable\":true,\"reason\":null}," +
        "{\"id\":\"n:5\",\"title\":\"Sync\",\"icon\":\"" + Png(Color.FromArgb(255, 21, 23, 27)) + "\",\"promoted\":true,\"clickable\":true,\"reason\":null}," +
        "{\"id\":\"n:7\",\"title\":\"Lettered\",\"icon\":null,\"promoted\":null,\"clickable\":false,\"reason\":\"Windows did not say whether it can be clicked\"}," +
        "{\"id\":\"n:3\",\"title\":\"Tailscale\",\"icon\":\"" + Png(Color.FromArgb(255, 47, 111, 224)) + "\",\"promoted\":false,\"clickable\":false,\"reason\":\"Tailscale " + Hid + "\"}]";

    // guarded: Windows' taskbar over the bar would take the press, and its clock there opens Windows' own notification centre
    static void ClickEl(AutomationElement e) => QuickSettings.QsClick.Click(e);
    // UI Automation Invoke: a button scrolled out of the list (it caps at 300) cannot be reached by the mouse
    static void Press(AutomationElement e) { e.Patterns.Invoke.Pattern.Invoke(); Thread.Sleep(350); }
    static void RightClickEl(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        var at = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        QuickSettings.QsClick.Clear(at, e.Properties.ProcessId.ValueOrDefault, e.Properties.AutomationId.ValueOrDefault ?? "a right click");
        FlaUI.Core.Input.Mouse.RightClick(at);
        Thread.Sleep(350);
    }

    static (BarApp App, string Dir) Launch(string profile, string theme = "light", bool notifs = true, bool tray = false)
    {
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string>();
        if (notifs) env["MANTLE_TEST_NOTIFS"] = Toasts();
        if (tray) env["MANTLE_TEST_TRAY"] = Tray();
        var app = BarApp.Launch(profile, theme, env: env, extra: new[] { "--bench-out=" + dir });
        return (app, dir);
    }

    static Func<string> Log(string dir) => () => FrameProbe.Log(dir);

    static AutomationElement Pop(BarApp app, string dir, string name, string panelId)
    {
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: " + name)), 3000), name + " did not open. Log:\n" + Tail(dir));
        var w = Host.Uia.FromHandle(h);
        Assert.IsNotNull(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(panelId)), 3000), "the pop-up has no " + panelId);
        return w;
    }

    static AutomationElement El(AutomationElement w, string id, int ms = 3000)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), ms);
        Assert.IsNotNull(e, "no " + id);
        return e!;
    }

    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";
    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }

    [TestMethod]
    public void Bell_counts_the_new_ones_and_the_centre_draws_groups_dismisses_and_clears_as_dry_runs()
    {
        var (app, dir) = Launch("ntf-centre");
        using var _ = app;
        Host.LogContains(Log(dir), "notifs: a --test run with MANTLE_TEST_NOTIFS: 4 made-up notifications", "the fixture was not taken", 15000);
        var bell = app.Find("bar.notifications");
        Assert.IsTrue(Host.Until(() => Status(bell) == "new 2", 5000), "the bell does not count 2 new: " + Status(bell));
        Assert.AreEqual("Notifications — 4 (2 new)", bell.Name);
        Assert.IsNotNull(app.TryFind("bar.notifications.badge", 2000), "no count beside the bell");
        Assert.IsTrue(bell.BoundingRectangle.Width > 36 * Win32.GetDpiForWindow(app.Hwnd) / 96.0, "the bell did not widen for its count");
        Host.Screenshot("notifs-bell-new");

        ClickEl(bell);
        var w = Pop(app, dir, "Notifications", "notifs.panel");
        Host.LogContains(Log(dir), "notifs: the panel opened (4 notifications, 2 new)");
        Assert.AreEqual("Notifications · 4", El(w, "notifs.head").Name);
        Assert.AreEqual("Discord", El(w, "notifs.group.0").Name);
        Assert.AreEqual("Spark", El(w, "notifs.group.1").Name);
        Assert.AreEqual("unread", Status(El(w, "notifs.card.104")));
        Assert.AreEqual("seen", Status(El(w, "notifs.card.101")));
        Assert.AreEqual("seen dead", Status(El(w, "notifs.card.90")));
        StringAssert.StartsWith(Help(El(w, "notifs.card.90")), "Mantle cannot open this one: it came from a notification-area icon");
        Assert.AreEqual("#general · 2 min ago", El(w, "notifs.card.104.meta").Name);
        // opening the panel marks them seen: the count goes, the dot stays on what was new at the open
        Assert.IsTrue(Host.Until(() => Status(bell) == "some", 3000), "the bell still counts after the open: " + Status(bell));
        Host.Screenshot("notifs-centre-light");

        Press(El(w, "notifs.card.104.x"));
        Host.LogContains(Log(dir), "notifs: dry run (--test): dismiss: would dismiss 1 notification (104) in Windows; nothing was sent, Windows was not changed");
        Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("notifs.card.104")) == null, 3000), "the dismissed card is still drawn");
        Assert.IsTrue(Host.Until(() => El(w, "notifs.head").Name == "Notifications · 3", 2000), "the head did not count 3");

        Press(El(w, "notifs.group.1.x"));
        Host.LogContains(Log(dir), "notifs: dry run (--test): dismiss that app's notifications: would dismiss 1 notification (101) in Windows");

        Press(El(w, "notifs.clear"));
        Host.LogContains(Log(dir), "notifs: dry run (--test): clear all: would dismiss 2 notifications (103, 90) in Windows");
        Assert.IsTrue(Host.Until(() => El(w, "notifs.empty").Name == "No notifications", 3000), "no empty state after Clear all");
        Assert.IsTrue(Host.Until(() => Status(bell) == "none", 2000), "the bell did not go to none: " + Status(bell));

        // the link to Windows' own centre: the panel closes and Win+N is a dry run
        ClickEl(El(w, "notifs.windows"));
        Host.LogContains(Log(dir), "sys.keys: dry run (--test): would press win+n; nothing was pressed");
        IntPtr h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 2000), "the centre did not close for Windows' own");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("notifs: the panel could not be resized"), "a resize failed:\n" + Tail(dir));
    }

    /// Eight toasts of four apps, the newest first (ids 108..101); `extra` is put into the newest one.
    static string Eight(string extra = "", string extra2 = "") =>
        "[" + string.Join(",", Enumerable.Range(0, 8).Select(i => "{\"id\":" + (108 - i) + ",\"aumid\":\"app." + i / 2 + "\",\"app\":\"App " + i / 2 + "\",\"timeMs\":" +
            (DateTimeOffset.Now.ToUnixTimeMilliseconds() - 65_000 - i * 3_600_000L) + ",\"title\":\"Toast " + (108 - i) + "\",\"body\":\"Made up for a test.\",\"opens\":\"app\",\"unread\":" + (i < 2 ? "true" : "false") +
            (i == 0 ? extra : i == 1 ? extra2 : "") + "}")) + "]";

    static double Dip(BarApp app, double px) => px * 96.0 / Win32.GetDpiForWindow(app.Hwnd);

    [TestMethod]
    public void The_centre_says_why_when_seen_dismiss_clear_or_open_fails_names_a_plainer_source_and_ages_its_cards_by_itself()
    {
        // BAR-828, 836 (the 30 s re-render), 845, 852, 857 (240 with a note), in dark
        string dir = FrameProbe.NewDir("ntf-fails");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_NOTIFS"] = "{\"toasts\":" + Eight() + ",\"detail\":\"no database\",\"fail\":{\"seen\":\"the disk is full\",\"remove\":\"Windows said no.\",\"open\":\"The app is gone.\"}}" };
        using var app = BarApp.Launch("ntf-fails", "dark", env: env, extra: new[] { "--bench-out=" + dir });
        Host.LogContains(Log(dir), "notifs: a --test run with MANTLE_TEST_NOTIFS: 8 made-up notifications", "the fixture was not taken", 15000);
        ClickEl(app.Find("bar.notifications"));
        var w = Pop(app, dir, "Notifications", "notifs.panel");
        void Note(string want) => Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("notifs.note"))?.Name == want, 3000),
            "the note is not \"" + want + "\" but \"" + w.FindFirstDescendant(cf => cf.ByAutomationId("notifs.note"))?.Name + "\"");

        Note("could not mark these as seen, so the bell may keep counting them: the disk is full");
        Assert.AreEqual("Plainer than it could be: Showing text only: pictures and links are not available on this PC right now.", El(w, "notifs.detail").Name);
        Host.LogContains(Log(dir), "levitated (", "the centre is not a levitated panel", 3000);
        Assert.AreEqual(240, Dip(app, El(w, "notifs.scroll").BoundingRectangle.Height), 2, "the list's height with a note");
        Host.Screenshot("notifs-note-dark");

        Press(El(w, "notifs.card.108.x"));
        Note("Could not dismiss it failed: Windows said no.");
        Press(El(w, "notifs.clear"));
        Note("Could not clear them all failed: Windows said no.");
        ClickEl(El(w, "notifs.card.108"));
        Note("Could not open App 0 failed: The app is gone.");
        Assert.AreEqual("Notifications · 8", El(w, "notifs.head").Name, "a failure took something out of the list");
        Assert.IsTrue(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications")), "the centre closed on an open that failed");

        // nothing is pressed from here on: only the panel's own 30 s ticker can move the age
        string age = El(w, "notifs.card.108.meta").Name;
        StringAssert.EndsWith(age, " min ago");
        Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("notifs.card.108.meta"))?.Name is { } now && now != age && now.EndsWith(" min ago", StringComparison.Ordinal), 100_000),
            "the card still says \"" + age + "\" after 100 s");
    }

    [TestMethod]
    public void The_open_centre_takes_a_new_one_as_seen_shows_pictures_and_a_mouse_click_opens_a_card()
    {
        // BAR-827, 837 (the picture; a broken one takes no room), 841 (the mouse), 857 (a 300 list; levitated: 360 wide), in light
        string dir = FrameProbe.NewDir("ntf-later");
        string pic = Png(Color.FromArgb(255, 47, 111, 224));
        var env = new Dictionary<string, string> { ["MANTLE_TEST_NOTIFS"] = "{\"toasts\":" + Eight(",\"image\":\"" + pic + "\"", ",\"image\":\"data:image/png;base64,AAAA\"") +
            ",\"later\":[{\"id\":200,\"aumid\":\"app.late\",\"app\":\"Late\",\"timeMs\":" + Ago(0) + ",\"title\":\"Just in\",\"opens\":\"app\"}]}" };
        using var app = BarApp.Launch("ntf-later", "light", env: env, extra: new[] { "--bench-out=" + dir });
        Host.LogContains(Log(dir), "notifs: a --test run with MANTLE_TEST_NOTIFS: 8 made-up notifications", "the fixture was not taken", 15000);
        var bell = app.Find("bar.notifications");
        Assert.IsTrue(Host.Until(() => Status(bell) == "new 2", 5000), "the bell does not count 2 new: " + Status(bell));
        ClickEl(bell);
        var w = Pop(app, dir, "Notifications", "notifs.panel");
        Assert.IsTrue(Host.Until(() => Status(bell) == "some", 3000), "the bell still counts after the open: " + Status(bell));
        Assert.AreEqual(360, Dip(app, w.BoundingRectangle.Width), 3, "the levitated pop-up's width");
        Host.LogContains(Log(dir), "levitated (", "the centre is not a levitated panel", 3000);
        Assert.AreEqual(300, Dip(app, El(w, "notifs.scroll").BoundingRectangle.Height), 2, "the list's height without a note");
        Host.Until(() => Math.Abs(Dip(app, El(w, "notifs.card.108.pic").BoundingRectangle.Height) - 132) <= 2, 3000);   // read off the disk after the list is drawn
        Assert.AreEqual(132, Dip(app, El(w, "notifs.card.108.pic").BoundingRectangle.Height), 2, "the picture's height");
        Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("notifs.card.107.pic")) == null, 3000), "a picture that cannot be read still takes room");
        Host.Screenshot("notifs-picture-light");

        Press(El(w, "notifs.card.107.x"));
        Host.LogContains(Log(dir), "notifs: the test list's 1 later notification arrived", "the later one did not arrive", 5000);
        Assert.AreEqual("Just in", El(w, "notifs.card.200").Name);
        Assert.AreEqual("Late", El(w, "notifs.group.0").Name, "the newest app is not first");
        Assert.AreEqual("Notifications · 8", El(w, "notifs.head").Name);
        Assert.IsTrue(Host.Until(() => Status(bell) == "some", 3000), "the open centre did not mark the new one as seen: " + Status(bell));

        ClickEl(El(w, "notifs.card.200"));
        Host.LogContains(Log(dir), "notifs: dry run (--test): would open notification 200 (its app) and dismiss it; nothing was opened or sent");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications")), 3000), "the centre stayed open after a card was opened");
    }

    /// better: the button's own tooltip never lies over the pop-up it opened, and is back after the close (PopupHost.HushTip).
    [TestMethod]
    public void The_bells_tooltip_steps_aside_while_its_panel_is_open_and_comes_back_after()
    {
        var (app, dir) = Launch("ntf-tip");
        using var _ = app;
        Host.LogContains(Log(dir), "notifs: a --test run with MANTLE_TEST_NOTIFS: 4 made-up notifications", "the fixture was not taken", 15000);
        var bell = app.Find("bar.notifications");
        var r = bell.BoundingRectangle;
        HashSet<IntPtr> Up() => FrameProbe.All(app.Proc.Id).Where(x => FrameProbe.Showing(x.Hwnd)).Select(x => x.Hwnd).ToHashSet();
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);
        Thread.Sleep(800);
        var rest = Up();
        var titles = new HashSet<string>();   // what a tooltip's own window is called
        // the bar is still settling at the first tries, and a re-layout drops a tooltip that is about to open
        bool TipShows()
        {
            for (int i = 0; i < 4; i++) {
                FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);
                Thread.Sleep(400);
                FrameProbe.MoveTo(r.Left + r.Width / 2, r.Top + r.Height / 2);
                if (!Host.Until(() => Up().Except(rest).Any(), 3000)) continue;
                var now = Up();
                foreach (var x in FrameProbe.All(app.Proc.Id).Where(x => now.Contains(x.Hwnd) && !rest.Contains(x.Hwnd))) titles.Add(x.Title);
                Console.WriteLine("tooltip window: " + string.Join(", ", titles.Select(t => "\"" + t + "\"")));
                return true;
            }
            return false;
        }
        Assert.IsTrue(TipShows(), "no tooltip in 4 tries, so the test cannot tell");

        ClickEl(bell);
        Pop(app, dir, "Notifications", "notifs.panel");
        IntPtr panel = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications");
        FrameProbe.MoveTo(r.Left + r.Width / 2 + 3, r.Top + r.Height / 2);   // still on the bell
        Thread.Sleep(2000);
        var up = Up();
        var over = FrameProbe.All(app.Proc.Id).Where(x => up.Contains(x.Hwnd) && !rest.Contains(x.Hwnd) && x.Hwnd != panel).Select(x => x.Title).ToList();
        Host.Screenshot("notifs-no-tip-over-panel");
        Console.WriteLine("beside the panel: " + string.Join(", ", over.Select(t => "\"" + t + "\"")));
        Assert.IsFalse(over.Any(titles.Contains), "a tooltip lies over the panel: " + string.Join(", ", over));

        ClickEl(bell);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(panel), 3000), "its button did not close the panel");
        Assert.IsTrue(TipShows(), "the tooltip did not come back after the close");
    }

    [TestMethod]
    public void The_centre_takes_the_keyboard_an_early_Enter_presses_nothing_Tab_reaches_a_card_Enter_opens_it_and_Esc_closes()
    {
        // BAR-844; MANTLE_TEST_NOTIFS_KEYS=1 lets this test centre take the keyboard (a CI runner only); every open is a dry run
        string dir = FrameProbe.NewDir("ntf-keys");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_NOTIFS"] = Toasts(), ["MANTLE_TEST_NOTIFS_KEYS"] = "1" };
        using var app = BarApp.Launch("ntf-keys", "light", env: env, extra: new[] { "--bench-out=" + dir });
        Host.LogContains(Log(dir), "notifs: a --test run with MANTLE_TEST_NOTIFS: 4 made-up notifications", "the fixture was not taken", 15000);
        var bell = app.Find("bar.notifications");
        ClickEl(bell);
        Pop(app, dir, "Notifications", "notifs.panel");
        Host.LogContains(Log(dir), "notifs: the centre has the keyboard", "the test centre did not take the keyboard");

        // the keyboard rests on a stop that does nothing: an Enter before any Tab never clears or opens anything
        Keyboard.Type(VirtualKeyShort.RETURN);
        Thread.Sleep(700);
        string log = FrameProbe.Log(dir);
        Assert.IsFalse(log.Contains("would dismiss") || log.Contains("would open notification"), "an Enter before any Tab pressed something:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications")), "the centre closed on an early Enter");

        // Esc closes it and the keyboard goes back
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Host.LogContains(Log(dir), "notifs: the panel closed (Esc)", "Esc did not close the centre");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications")), 3000), "the centre is still on screen after Esc");
        // the hand-back never gives the keyboard to Windows' own taskbar (it would come up over the bar): on a runner
        // whose taskbar had it before the open, the desktop gets it instead
        Host.LogContains(Log(dir), "pop-up Notifications: gave the keyboard back", "the centre did not give the keyboard back");
        string back = ClassOf(Win32.GetForegroundWindow());
        Assert.IsFalse(back is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd", "the keyboard went back to Windows' taskbar:\n" + Tail(dir));

        // opened again (once its exit has finished): it takes the keyboard again
        Host.LogContains(Log(dir), "pop-up Notifications: exit done, parked", "the centre's exit did not finish");
        ClickOnBar(app, bell);
        Pop(app, dir, "Notifications", "notifs.panel");
        Assert.IsTrue(Host.Until(() => Count(FrameProbe.Log(dir), "notifs: the centre has the keyboard") == 2, 5000), "the second open did not take the keyboard");

        // Tab walks on until the newest card (Discord's, 104) has the keyboard; the dead card (90) is never a stop
        for (int i = 0; i < 8 && !FrameProbe.Log(dir).Contains("notifs: key focus: card 104"); i++) { Keyboard.Type(VirtualKeyShort.TAB); Thread.Sleep(250); }
        Host.LogContains(Log(dir), "notifs: key focus: card 104", "Tab never reached the newest card");
        Host.Screenshot("notifs-card-focus-light");
        Keyboard.Type(VirtualKeyShort.RETURN);
        Host.LogContains(Log(dir), "notifs: key Enter: opens notification 104", "Enter on the card did nothing");
        Host.LogContains(Log(dir), "notifs: dry run (--test): would open notification 104 (its app) and dismiss it", "the card was not opened as a dry run");
        IntPtr h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 3000), "the centre did not close once the card opened");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("90 (its app)"), "the dead card was opened");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, char[] buf, int max);
    static string ClassOf(IntPtr h) { var b = new char[256]; int n = GetClassNameW(h, b, b.Length); return n > 0 ? new string(b, 0, n) : ""; }
    static uint PidAt(Point p) { GetWindowThreadProcessId(GetAncestor(WindowFromPoint(p), 2), out uint pid); return pid; }

    /// A press on a bar button once nothing covers it. Handing the keyboard back can give the foreground to the runner's
    /// own taskbar (it had it before the open; desk-watch, run 43831510908), which then sits over the bar: hide it as
    /// StripTests does, and say what covers the button if it stays covered.
    internal static void ClickOnBar(BarApp app, AutomationElement e)
    {
        var r = e.BoundingRectangle;
        var at = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        if (!Host.Until(() => PidAt(at) == (uint)app.Proc.Id, 3000, 100)) {
            // an auto-hidden taskbar stays up while it holds the foreground (run 43835062492): hand that to the runner's
            // desktop, as the harness's desk reset does by clicking it
            // (and an auto-hidden one stays up while the pointer rests on it: the pointer is moved off the bar first)
            Win32.TaskbarAutoHide(true);
            SetCursorPos(at.X, at.Y - 400);
            ZOrder.Foreground(FindWindowW("Progman", null));
            if (!Host.Until(() => PidAt(at) == (uint)app.Proc.Id, 3000, 100))
                Assert.Fail($"the button at {at} is covered by another window ({Win32.Title(GetAncestor(WindowFromPoint(at), 2))})");
        }
        ZOrder.Click(at.X, at.Y); Thread.Sleep(350);
    }

    static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }

    [TestMethod]
    public void A_list_that_cannot_be_read_mutes_the_bell_says_why_and_a_right_click_opens_it_in_dark()
    {
        var (app, dir) = Launch("ntf-off", theme: "dark", notifs: false);
        using var _ = app;
        Host.LogContains(Log(dir), "notifs: the bell says \"Notifications unavailable", "the bell never said unavailable", 15000);
        var bell = app.Find("bar.notifications");
        Assert.IsTrue(Host.Until(() => Status(bell) == "off", 3000), "the bell is not off: " + Status(bell));
        var pip = app.TryFind("bar.more.pip", 5000);
        Assert.IsNotNull(pip, "no pip on more");
        StringAssert.StartsWith(Help(pip!), "warn: More — ");
        StringAssert.Contains(Help(pip!), "\nnotifications off: ");
        Assert.IsFalse(Help(pip!).Contains("Now playing not reading", StringComparison.Ordinal), "a reading that has not come yet is no problem: " + Help(pip!));
        // the bar's first moments may not take a right-click yet: tried until the centre shows (3 tries)
        for (int i = 0; i < 3 && !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications")); i++) { RightClickEl(bell); Thread.Sleep(700); }
        var w = Pop(app, dir, "Notifications", "notifs.panel");
        Assert.AreEqual("Notifications unavailable", El(w, "notifs.empty").Name);
        Host.Screenshot("notifs-centre-off-dark");
        // a right-click only opens: a second one leaves it open; the bell's click closes it
        RightClickEl(bell);
        IntPtr h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Notifications");
        Assert.IsTrue(FrameProbe.Showing(h), "a right-click closed the centre");
        ClickEl(bell);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 2000), "the bell did not close the centre");
    }

    [TestMethod]
    public void Tray_strip_draws_tones_dims_the_unclickable_and_clicks_are_dry_runs_and_the_more_menu_lists_the_hidden()
    {
        var (app, dir) = Launch("ntf-tray", notifs: false, tray: true);
        using var _ = app;
        Host.LogContains(Log(dir), "tray: a --test run with MANTLE_TEST_TRAY: 4 made-up icons", "the tray fixture was not taken", 15000);
        Host.LogContains(Log(dir), "tray: the strip shows 3 icons, 1 hidden in Windows' flyout", "the strip was not drawn", 5000);
        var white = app.Find("bar.tray.n:1");
        Assert.IsTrue(Host.Until(() => Status(white) == "light", 3000), "the white icon is not measured light: " + Status(white));
        Assert.IsTrue(Host.Until(() => Status(app.Find("bar.tray.n:5")) == "dark", 3000), "the black icon is not measured dark");
        Assert.AreEqual("normal off", Status(app.Find("bar.tray.n:7")));
        Assert.IsNull(app.TryFind("bar.tray.n:3", 500), "a hidden-flyout icon is on the strip");
        // the strip sits left of the separator: before the downloads button
        Assert.IsTrue(white.BoundingRectangle.Right < app.Find("bar.downloads").BoundingRectangle.Left, "the strip is not left of the cluster");
        Host.Screenshot("tray-strip-light");

        ClickEl(white);
        Host.LogContains(Log(dir), "tray: dry run (--test): would left-click the notification-area icon n:1; nothing was sent");
        RightClickEl(app.Find("bar.tray.n:5"));
        Host.LogContains(Log(dir), "tray: dry run (--test): would right-click the notification-area icon n:5; nothing was sent");
        ClickEl(app.Find("bar.tray.n:7"));
        var pip = app.Find("bar.more.pip");
        Assert.IsTrue(Host.Until(() => Help(pip).Contains("can’t click Lettered: Windows did not say whether it can be clicked", StringComparison.Ordinal), 3000), "the refused click raised no chip: " + Help(pip));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("notification-area icon n:7"), "an unclickable icon was sent a click");

        // the More menu: the chips in words, the hidden icon (dimmed, its click says why), the items as dry runs
        ClickEl(app.Find("bar.more"));
        var m = Pop(app, dir, "More", "more.panel");
        Assert.AreEqual("Test copy: it changes nothing on this PC", El(m, "more.who").Name);
        StringAssert.StartsWith(Help(El(m, "more.prob.trayclick")), "warn: Windows did not say");
        var hidden = El(m, "bar.tray.n:3");
        Assert.IsTrue(Host.Until(() => Status(hidden) == "normal off", 2000), "the hidden icon is not dimmed: " + Status(hidden));
        MoreLevitated(app, dir, m);
        Host.Screenshot("more-menu-light");
        Press(hidden);
        // the click says, under the row, the same reason its tooltip gives (the sidecar's words, or Mantle's plain fallback)
        string said = Help(hidden).Split("\n\n").Last();
        Assert.IsTrue(Host.Until(() => El(m, "more.hidwhy").Name == said, 2000), "the hidden icon's click did not say why: " + El(m, "more.hidwhy").Name + " (tooltip: " + said + ")");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("notification-area icon n:3"), "a hidden icon was sent a click");
        var quit = El(m, "more.quit");
        Press(quit);
        Assert.IsTrue(Host.Until(() => Status(El(m, "more.quit")) == "armed", 2000), "Quit did not arm");
        Assert.AreEqual("Click again to quit", El(m, "more.quit").Name);
        Press(El(m, "more.settings"));
        Host.LogContains(Log(dir), "more: dry run (--test): would open Settings (ms-settings:); nothing was opened");
        Assert.IsFalse(app.Proc.HasExited, "the test copy quit");

        // each of these closes the menu and does its one thing (BAR-578, 580, 581); a test copy only says what
        foreach (var (id, name, says) in new[] {
            ("more.taskbar", "Open taskbar settings", "more: dry run (--test): would open taskbar settings (ms-settings:taskbar); nothing was opened"),
            ("more.restore", "Restore Windows taskbar", "more: dry run (--test): would restore Windows' taskbar; nothing was changed"),
            ("more.restart", "Restart Mantle", "more: dry run (--test): would restart Mantle; nothing was closed"),
        }) {
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: More")), 3000), "the menu did not close before " + name);
            ClickEl(app.Find("bar.more"));
            m = Pop(app, dir, "More", "more.panel");
            var item = El(m, id);
            Assert.AreEqual(name, item.Name);
            Press(item);
            Host.LogContains(Log(dir), says);
        }
        Assert.IsFalse(app.Proc.HasExited, "the test copy closed itself");
    }

    // ---- the More menu's "Mantle Settings" (lane native/bar-menu-mantle-settings) ----
    // It sits right after Windows' "Settings" and opens Mantle's own Settings island through the settings.open command
    // (SettingsFeature.Open), via "the bar's More menu". In a --test run the island is never activated (WS_EX_NOACTIVATE),
    // so these tests see only the host log, the window count (UI Automation and Win32) and the window handle. They can't
    // see foreground, focus or z-order, so whether a second open brings the window to the front is not checked here.

    const string MantleSettingsTitle = "Mantle Settings";
    const string OpenedFromMore = "settings: opened (the bar's More menu)";

    /// Top-level "Mantle Settings" windows of this app, counted by UI Automation (the desktop's children).
    static int SettingsWindowsByUia(BarApp app) =>
        Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByName(MantleSettingsTitle)).Count(e => e.Properties.ProcessId.ValueOrDefault == app.Proc.Id);

    /// Opens the More list and presses "Mantle Settings"; the list closes after the pick.
    static void PressMantleSettings(BarApp app, string dir)
    {
        ClickEl(app.Find("bar.more"));
        var m = Pop(app, dir, "More", "more.panel");
        var item = El(m, "more.mantle-settings");
        Assert.AreEqual("Mantle Settings", item.Name);
        Press(item);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: More")), 3000), "the More list stayed open after Mantle Settings was chosen");
    }

    [TestMethod]
    public void More_menu_Mantle_Settings_opens_Mantle_Settings_through_settings_open()
    {
        var (app, dir) = Launch("more-mset-1", notifs: false);
        using var _ = app;
        app.Find("bar.more");
        PressMantleSettings(app, dir);
        Host.LogContains(Log(dir), OpenedFromMore, "settings.open was not called from the More menu", 5000);
        Host.LogContains(Log(dir), "settings: shown", "the Settings island did not show", 5000);
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => (h = Win32.WindowsOf(app.Proc.Id, MantleSettingsTitle).FirstOrDefault()) != IntPtr.Zero, 5000), "no visible 'Mantle Settings' window");
        string log = FrameProbe.Log(dir);
        Assert.AreEqual(1, Count(log, OpenedFromMore), "opened lines");
        Assert.AreEqual(1, Count(log, "settings: made the window"), "made-window lines");
        Assert.AreEqual(1, Count(log, "settings: shown"), "shown lines");
        Assert.AreEqual(1, Win32.WindowsOf(app.Proc.Id, MantleSettingsTitle).Count, "Mantle Settings windows (Win32)");
        Assert.AreEqual(1, SettingsWindowsByUia(app), "Mantle Settings windows (UI Automation)");
        Assert.IsFalse(app.Proc.HasExited, "the test copy quit");
    }

    [TestMethod]
    public void More_menu_Mantle_Settings_twice_reuses_the_one_Settings_window()
    {
        var (app, dir) = Launch("more-mset-2", notifs: false);
        using var _ = app;
        app.Find("bar.more");
        PressMantleSettings(app, dir);
        Host.LogContains(Log(dir), "settings: shown", "the Settings island did not show", 5000);
        IntPtr first = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => (first = Win32.WindowsOf(app.Proc.Id, MantleSettingsTitle).FirstOrDefault()) != IntPtr.Zero, 5000), "no visible 'Mantle Settings' window");

        // again while it is up: SettingsFeature.Open logs "opened" on every successful open (the reuse path too), but
        // the window comes to the front; no second one is made and it is not shown again (SettingsSurface.Open)
        PressMantleSettings(app, dir);
        Assert.IsTrue(Host.Until(() => Count(FrameProbe.Log(dir), OpenedFromMore) == 2, 5000), "the second press did not reach settings.open:\n" + Tail(dir));
        Thread.Sleep(1000);   // time for a wrong second window or a second "shown" to appear
        string log = FrameProbe.Log(dir);
        Assert.AreEqual(2, Count(log, OpenedFromMore), "opened lines");
        Assert.AreEqual(1, Count(log, "settings: made the window"), "made-window lines (a second window was made)");
        Assert.AreEqual(1, Count(log, "settings: shown"), "shown lines (the island was shown again)");
        var now = Win32.WindowsOf(app.Proc.Id, MantleSettingsTitle);
        Assert.AreEqual(1, now.Count, "Mantle Settings windows (Win32)");
        Assert.AreEqual(first, now[0], "the Settings window is not the same window");
        Assert.AreEqual(1, SettingsWindowsByUia(app), "Mantle Settings windows (UI Automation)");
        Assert.IsFalse(app.Proc.HasExited, "the test copy quit");
    }

    [TestMethod]
    public void Tray_tones_hold_in_dark_and_follow_a_theme_switch()
    {
        var (app, dir) = Launch("ntf-tray-dark", theme: "dark", notifs: false, tray: true);
        using var _ = app;
        Host.LogContains(Log(dir), "tray: the strip shows 3 icons", "the strip was not drawn", 15000);
        Assert.IsTrue(Host.Until(() => Status(app.Find("bar.tray.n:1")) == "light", 3000), "the white icon is not light in dark");
        Assert.IsTrue(Host.Until(() => Status(app.Find("bar.tray.n:5")) == "dark", 3000), "the black icon is not dark in dark");
        Host.Screenshot("tray-strip-dark");

        // the More menu in dark, with an armed row
        ClickEl(app.Find("bar.more"));
        var m = Pop(app, dir, "More", "more.panel");
        MoreLevitated(app, dir, m);
        Press(El(m, "more.quit"));
        Assert.IsTrue(Host.Until(() => Status(El(m, "more.quit")) == "armed", 2000), "Quit did not arm");
        Host.Screenshot("more-menu-dark");
    }

    /// The More menu in the islands look: a levitated panel 300 wide, its rows 36 tall inside it.
    static void MoreLevitated(BarApp app, string dir, AutomationElement m)
    {
        Assert.IsTrue(Host.Until(() => System.Text.RegularExpressions.Regex.IsMatch(FrameProbe.Log(dir), @"pop-up More: shown at [^\r\n]*, levitated \("), 5000), "the More menu is not a levitated panel:\n" + Tail(dir));
        // the panel is the whole window, 300 wide; its element reports what is drawn in it, the 8 of padding a side left out
        var at = System.Text.RegularExpressions.Regex.Matches(FrameProbe.Log(dir), @"pop-up More: shown at -?\d+,-?\d+ (\d+)x\d+")[^1];
        double wide = Dip(app, double.Parse(at.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(300, wide, 3, "the More panel's width");
        Assert.AreEqual(284, Dip(app, El(m, "more.settings").BoundingRectangle.Width), 3, "a row's width inside the panel's padding");
        foreach (var id in new[] { "more.settings", "more.mantle-settings", "more.restore", "more.restart", "more.quit" })
            Assert.AreEqual(36, Dip(app, El(m, id).BoundingRectangle.Height), 2, id + "'s height");
    }
}
