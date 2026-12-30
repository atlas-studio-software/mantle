using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.BarFrame;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Osd;

/// <summary>
/// The volume and brightness pop-up under a real pointer: the pill's track, wheel, glyph and hover hold; the panel with every
/// app's own volume, opened from the bar's speaker, and the ways it closes; where the pop-up stands beside the bar; and what
/// brightness and an unreadable volume look like. MANTLE_TEST_QS holds made-up volumes and apps, MANTLE_TEST_OSD what a show
/// draws, so nothing is read from or sent to Windows: every set is a dry run and says so in the log.
/// </summary>
[TestClass]
public class OsdPanelTests
{
    const string Title = "Mantle volume";
    const string Apps = "\"sessions\":[" +
        "{\"key\":\"music\",\"name\":\"Tunes\",\"active\":true,\"level\":80,\"muted\":false}," +
        "{\"key\":\"call\",\"name\":\"Chatter\",\"active\":true,\"level\":45,\"muted\":true}," +
        "{\"key\":\"sys\",\"name\":\"System sounds\",\"active\":false,\"system\":true,\"level\":100,\"muted\":false}]";

    static string With(string part) => QuickSettingsTests.Fixture[..^1] + "," + part + "}";
    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }

    static (BarApp App, string Dir) Launch(string profile, string osd = "{\"level\":62,\"ms\":1500}", string? qs = null, bool hover = false, params string[] extra)
    {
        Win32.DpiAware();
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = qs ?? With(Apps), ["MANTLE_TEST_OSD"] = osd };
        if (hover) env["MANTLE_TEST_HOVER"] = "1";
        var app = BarApp.Launch(profile, "light", wait: !hover, env: env, extra: extra.Append("--bench-out=" + dir).ToArray());
        Host.Started(() => FrameProbe.Log(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "surface osd: made at start, hidden and parked", 20000), "the pop-up was not made at start. Log:\n" + Tail(dir));
        FrameProbe.CursorAway();
        return (app, dir);
    }

    /// A second start of the same profile (a --test surface command), waited for.
    static void Second(BarApp app, string arg)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = System.Diagnostics.Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    static IntPtr Hwnd(BarApp app) => FrameProbe.Find(app.Proc.Id, Title);

    static AutomationElement Shown(BarApp app, string dir)
    {
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = Hwnd(app)), 6000), "the pop-up is not on screen. Log:\n" + Tail(dir));
        return Host.Uia.FromHandle(h);
    }

    static AutomationElement Pill(BarApp app, string dir)
    {
        Second(app, "--test-surface=show:osd");
        return Shown(app, dir);
    }

    static AutomationElement Part(AutomationElement w, string id, string dir)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 4000);
        Assert.IsNotNull(e, "no \"" + id + "\" in the pop-up. Log:\n" + Tail(dir));
        return e!;
    }

    static bool Gone(BarApp app, int ms) => Host.Until(() => !FrameProbe.Showing(Hwnd(app)), ms);
    static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2); }
    static Win32.RECT Rect(IntPtr h) { FrameProbe.GetWindowRect(h, out var r); return r; }
    static double Scale(IntPtr h) => Win32.GetDpiForWindow(h) / 96.0;

    /// The bar's speaker, right clicked: the panel on screen with its rows drawn.
    static AutomationElement OpenApps(BarApp app, string dir, bool down = false)
    {
        var vol = app.Find("bar.volume");
        Assert.IsTrue(Host.Until(() => vol.Name == "Volume 62%", 8000), "the speaker is named \"" + vol.Name + "\". Log:\n" + Tail(dir));
        var at = Mid(vol);
        QsClick.Clear(at, app.Proc.Id, "bar.volume");
        int before = FrameProbe.Count(dir, "app volumes: opened by a right click on the speaker");
        Mouse.RightClick(at);
        Assert.IsTrue(Host.Until(() => FrameProbe.Count(dir, "app volumes: opened by a right click on the speaker") > before, 4000), "the right click did not open the app volumes. Log:\n" + Tail(dir));
        var w = Shown(app, dir);
        Over(app, down);   // the open panel goes after 1.5 s like the pill unless the pointer is on it (osd.js fader), as a user's would be
        Part(w, "panel", dir);
        return w;
    }

    /// The pointer onto the pop-up's level row: its lower edge stays where it is while the panel grows above it. No UI
    /// Automation here: the pop-up is up for 1.5 s, and a slow first search would use them.
    static void Over(BarApp app, bool down = false)
    {
        IntPtr h = Hwnd(app);
        var r = Rect(h);
        var at = new Point((r.Left + r.Right) / 2, down ? r.Top + (int)(41 * Scale(h)) : r.Bottom - (int)(41 * Scale(h)));   // 18 of room for the shadow, then half the pill's row
        QsClick.Clear(at, app.Proc.Id, "the pop-up");
        FrameProbe.MoveTo(at.X, at.Y);
    }

    static AutomationElement App(AutomationElement w, string key, string dir) => Part(w, "app:" + key, dir);

    // ------------------------------------------------------------------ the pill

    /// The track dragged with the button held, the wheel in even steps of 2 (after a drag to an odd number too), and the
    /// glyph: each changes what the pill shows and asks for the same number, once.
    [TestMethod]
    public void The_pills_track_wheel_and_glyph_set_the_volume_they_show()
    {
        var (app, dir) = Launch("osd-pill", "{\"level\":62,\"ms\":8000}");
        using var _ = app;
        var w = Pill(app, dir);
        var num = Part(w, "num", dir);
        Assert.AreEqual("62", num.Name);
        var track = Part(w, "level", dir).BoundingRectangle;
        int y = track.Top + track.Height / 2;
        var from = new Point(track.Left + track.Width * 62 / 100, y);
        QsClick.Clear(from, app.Proc.Id, "level");
        FrameProbe.MoveTo(from.X, from.Y);
        Mouse.Down(MouseButton.Left);
        try
        {
            for (int i = 1; i <= 8; i++) { FrameProbe.MoveTo(from.X - (int)(track.Width * 0.04 * i), y); Thread.Sleep(30); }
            Assert.IsTrue(Host.Until(() => int.TryParse(num.Name, out int n) && n is >= 26 and <= 34, 2000), "dragged to about 30, the number is " + num.Name + ". Log:\n" + Tail(dir));
        }
        finally { Mouse.Up(MouseButton.Left); }
        int at = int.Parse(num.Name);
        Assert.IsTrue(FrameProbe.LogHas(dir, "volume=" + at + " would ask the sidecar", 3000), "the drag's last number (" + at + ") was not asked for. Log:\n" + Tail(dir));

        Thread.Sleep(900);   // the wheel's own step starts from the level the pill settled on
        FrameProbe.Wheel(1);
        int up = at % 2 == 0 ? at + 2 : at + 1;
        Assert.IsTrue(Host.Until(() => num.Name == up.ToString(), 2000), "one notch up from " + at + " reads " + num.Name + ", want " + up + ". Log:\n" + Tail(dir));
        FrameProbe.Wheel(-1);
        Assert.IsTrue(Host.Until(() => num.Name == (up - 2).ToString(), 2000), "one notch down from " + up + " reads " + num.Name + ". Log:\n" + Tail(dir));

        var glyph = Part(w, "glyph", dir);
        Assert.AreEqual("Mute (mute key)", glyph.Name);
        QsClick.Click(glyph);
        Assert.IsTrue(Host.Until(() => Part(w, "glyph", dir).Name == "Unmute (mute key)", 3000), "the glyph does not say Unmute after the click. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "glyph clicked (volume)", 1000), "no click line. Log:\n" + Tail(dir));
        Host.Screenshot("osd-pill-muted-light");
        // read, not set: ZOrder.Foreground gives a window the foreground
        Assert.AreNotEqual(Hwnd(app), Win32.GetForegroundWindow(), "using the pill took the foreground");
    }

    /// The pointer over the pill holds it well past its time; leaving lets it go. The pointer never on it: it goes by itself.
    [TestMethod]
    public void The_pointer_over_the_pill_holds_it_and_leaving_lets_it_go()
    {
        // the real show (osd.show), not the made-up one: that is held up and taken down on its own clock, pointer or not
        var (app, dir) = Launch("osd-hold", osd: "");
        using var _ = app;
        Pill(app, dir);
        Assert.IsTrue(Gone(app, 5000), "the pill did not go by itself. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "osd: faded and hidden (seq 1)", 2000), "no fade line. Log:\n" + Tail(dir));

        Pill(app, dir);
        Over(app);
        Thread.Sleep(4500);
        Assert.IsTrue(FrameProbe.Showing(Hwnd(app)), "the pill went with the pointer on it. Log:\n" + Tail(dir));
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);   // a real move: a set cursor position gives the pill no leave
        Assert.IsTrue(Gone(app, 5000), "the pill stayed after the pointer left. Log:\n" + Tail(dir));
    }

    // ------------------------------------------------------------------ the panel

    /// Opened from the speaker: on top, the apps with their own level and mute, each set of the app it is on.
    [TestMethod]
    public void The_panel_shows_each_app_and_sets_only_that_one()
    {
        var (app, dir) = Launch("osd-apps");
        using var _ = app;
        var w = OpenApps(app, dir);
        IntPtr h = Hwnd(app);
        var r = Rect(h);
        Assert.AreEqual(h, FrameProbe.TopAt((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), "something covers the panel");
        Assert.IsTrue(ZOrder.IsTopmost(h), "the panel is not kept on top");
        Assert.AreEqual("Sound", w.FindFirstDescendant(cf => cf.ByName("Sound"))?.Name);

        var tunes = App(w, "music", dir); var call = App(w, "call", dir);
        Assert.AreEqual("Tunes", Part(tunes, "aname", dir).Name);
        Assert.AreEqual("80", Part(tunes, "aval", dir).Name);
        StringAssert.StartsWith(Part(tunes, "amute", dir).Name, "Mute");
        StringAssert.StartsWith(Part(call, "amute", dir).Name, "Unmute");
        Host.Screenshot("osd-apps-light");

        QsClick.Click(Part(tunes, "amute", dir));
        Assert.IsTrue(Host.Until(() => Part(tunes, "amute", dir).Name.StartsWith("Unmute", StringComparison.Ordinal), 3000), "the app's mute did not turn. Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "an app's volume would ask the sidecar", 2000), "the mute was not asked for. Log:\n" + Tail(dir));
        Part(tunes, "alevel", dir).Patterns.RangeValue.Pattern.SetValue(30);
        Assert.IsTrue(Host.Until(() => Part(tunes, "aval", dir).Name == "30", 3000), "the app's number reads " + Part(tunes, "aval", dir).Name + ". Log:\n" + Tail(dir));
        Assert.AreEqual("45", Part(call, "aval", dir).Name, "another app's number moved");
        Assert.AreEqual("62", Part(w, "num", dir).Name, "the master volume moved");
        Assert.IsFalse(FrameProbe.Log(dir).Contains("volume=30 would ask", StringComparison.Ordinal), "an app's slider asked for the master volume");
    }

    static string Many(int n) => "\"sessionsDevice\":\"Test speakers\",\"sessions\":[" + string.Join(",", Enumerable.Range(1, n).Select(i =>
        $"{{\"key\":\"a{i}\",\"name\":\"App {i}\",\"active\":true,\"level\":{10 + i},\"muted\":false{(i == 1 ? ",\"path\":\"C:/fake/one.exe\",\"sessions\":3" : "")}}}")) + "]";

    /// Every tooltip of the app's, in whichever small window it is drawn.
    static IEnumerable<AutomationElement> Tips(BarApp app) => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(app.Proc.Id))
        .SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ToolTip)));

    /// The tooltips there are now, at most five, for a failure's words.
    static string TipsNow(BarApp app)
    {
        try { return string.Join(", ", Tips(app).Take(5).Select(t => "\"" + t.Name + "\"")) is { Length: > 0 } s ? s : "none"; }
        catch (Exception e) { return "not readable (" + e.GetType().Name + ")"; }   // one closed while it was read
    }

    /// A tooltip of the app's with these words.
    static bool Tip(BarApp app, params string[] words) => Host.Until(() => Tips(app)
        .Any(t => words.All(x => t.Name.Contains(x, StringComparison.Ordinal) || t.FindAllDescendants().Any(c => c.Name.Contains(x, StringComparison.Ordinal)))), 5000);

    /// The middle of a part once the panel has grown to its size and stands still.
    static Point Still(AutomationElement e)
    {
        var at = Mid(e);
        Host.Until(() => { Thread.Sleep(250); var now = Mid(e); bool same = now == at; at = now; return same; }, 5000);
        return at;
    }

    /// The pointer goes there and rests 1.8 s with nobody asking UI Automation anything (asking may itself keep a tooltip away): the app's windows that came up meanwhile.
    static List<IntPtr> RestOn(BarApp app, Point at)
    {
        HashSet<IntPtr> Up() => FrameProbe.All(app.Proc.Id).Select(x => x.Hwnd).Where(FrameProbe.Showing).ToHashSet();
        var before = Up(); var came = new List<IntPtr>();
        FrameProbe.MoveTo(at.X, at.Y);
        for (int i = 0; i < 18; i++) { Thread.Sleep(100); foreach (var x in Up()) if (!before.Contains(x) && !came.Contains(x)) came.Add(x); }
        return came;
    }
    static string Kinds(List<IntPtr> hs) => hs.Count == 0 ? "no window" : string.Join(", ", hs.Select(x => $"{Win32.ClassOf(x)} at {Rect(x).Left},{Rect(x).Top} {(FrameProbe.Showing(x) ? "still up" : "gone again")}"));
    /// The panel's own lines in the log.
    static string Own(string dir) => string.Join("\n", FrameProbe.Log(dir).Split('\n').Where(x => x.Contains("osd: ", StringComparison.Ordinal)).Select(x => "OSD-TIP " + x.Trim()));

    /// Nine apps at once: the head names the speaker, the tooltips say the rest, and the list stops at its height and scrolls
    /// to the last app without moving the panel or the level.
    [TestMethod]
    public void A_long_list_names_its_speaker_and_scrolls_to_the_last_app()
    {
        var (app, dir) = Launch("osd-many", qs: With(Many(9)));
        using var _ = app;
        var w = OpenApps(app, dir);
        IntPtr h = Hwnd(app);
        var name = Host.Until(() => w.FindFirstDescendant(cf => cf.ByName("Test speakers")), 4000);
        Assert.IsNotNull(name, "the head does not name the speaker. Log:\n" + Tail(dir));
        var at = Still(name!);
        var first = Mid(Part(App(w, "a1", dir), "aname", dir));   // looked up now: later it would disturb the resting pointer
        var spoke = RestOn(app, at);
        string kinds = Kinds(spoke);
        Host.Screenshot("osd-tip-rest");
        bool speaker = Tip(app, "Playing on Test speakers");
        string there = $"the pointer went to {at}, the name is at {name!.BoundingRectangle}, the panel at {Rect(h).Left},{Rect(h).Top}, and the point is {(FrameProbe.TopAt(at.X, at.Y) == h ? "the panel's" : "a " + Win32.ClassOf(FrameProbe.TopAt(at.X, at.Y)) + "'s")}; the pointer {(FrameProbe.Count(dir, "osd: pointer on the speaker's name") > 0 ? "entered it" : "never entered it")}; tooltips there were: {TipsNow(app)}; resting there brought {kinds}";
        at = first;
        var told = RestOn(app, at);
        string appKinds = Kinds(told);
        Host.Screenshot("osd-tip-rest-app");
        bool appTip = Tip(app, "App 1", "C:/fake/one.exe", "3 audio sessions, one slider");
        // both are looked at before either fails, so a failure says whether one is missing or both
        Console.WriteLine(Own(dir));
        Console.WriteLine($"OSD-TIP speaker: {speaker}, {kinds}; app: {appTip}, {appKinds}");
        Assert.IsTrue(speaker && appTip, $"the speaker's name {(speaker ? "has its tooltip" : "has no tooltip")} ({there}); the first app's name {(appTip ? "has its tooltip" : "has no tooltip with its path and sessions")} (the pointer went to {at}; tooltips there are: {TipsNow(app)}; resting there brought {appKinds}).\n" + Own(dir) + "\nLog:\n" + Tail(dir));

        var before = Rect(h);
        int floor = App(w, "a1", dir).BoundingRectangle.Top + (int)(337 * Scale(h));   // the list's own height, 336
        var last = App(w, "a9", dir);
        bool In() => !last.Properties.IsOffscreen.ValueOrDefault && last.BoundingRectangle.Height > 0 && last.BoundingRectangle.Bottom <= floor;
        Assert.IsFalse(In(), "all nine apps are in the list at once: it does not stop at its height");
        at = Mid(App(w, "a3", dir));
        FrameProbe.MoveTo(at.X, at.Y);
        Assert.IsTrue(Host.Until(() => { FrameProbe.Wheel(-1); return In(); }, 5000), "the wheel does not bring the last app into the list. Log:\n" + Tail(dir));
        Assert.AreEqual("62", Part(w, "num", dir).Name, "the wheel over the list moved the volume");
        Assert.AreEqual(before.Top, Rect(h).Top, "the panel moved while its list scrolled");
        Host.Screenshot("osd-many-light");
    }

    /// Under a bar at the top (a made-up one) the panel opens downwards: the level row on top, the head and the apps under it.
    [TestMethod]
    public void Under_a_bar_at_the_top_the_panel_opens_downwards()
    {
        var (app, dir) = Launch("osd-down", FormattableString.Invariant($"{{\"level\":62,\"ms\":8000,\"bar\":[{FrameProbe.ScreenW / 2 - 300},8,600,56]}}"));
        using var _ = app;
        var w = OpenApps(app, dir, down: true);
        Still(Part(w, "panel", dir));
        var pill = Part(w, "num", dir).BoundingRectangle;
        var panel = Part(w, "panel", dir).BoundingRectangle;
        Assert.IsTrue(panel.Height > 0 && pill.Bottom <= panel.Top, $"the panel is not under the level row: the number is at {pill}, the panel at {panel}. Log:\n" + Tail(dir));
        Assert.IsFalse(app.Proc.HasExited, "Mantle ended. Log:\n" + Tail(dir));
        Host.Screenshot("osd-down-light");
    }

    /// Nothing is playing: the panel says so instead of an empty space.
    [TestMethod]
    public void The_panel_says_when_no_app_plays_sound()
    {
        var (app, dir) = Launch("osd-noapps", qs: With("\"sessionsDevice\":\"Test speakers\",\"sessions\":[]"));
        using var _ = app;
        var w = OpenApps(app, dir);
        Assert.IsNotNull(Host.Until(() => w.FindFirstDescendant(cf => cf.ByName("No apps are playing sound")), 4000), "the empty panel says nothing. Log:\n" + Tail(dir));
        Assert.AreEqual("An app appears here while it plays sound on Test speakers.", Part(w, "stateText", dir).Name);
        Host.Screenshot("osd-noapps-light");
    }

    /// Windows does not say which apps play: the panel says that and why, and its button asks again without closing it.
    [TestMethod]
    public void The_panel_says_why_the_apps_cannot_be_read_and_try_again_asks_again()
    {
        var (app, dir) = Launch("osd-apps-refused", qs: With("\"sessionsError\":\"Windows gave no answer\""));
        using var _ = app;
        var w = OpenApps(app, dir);
        Assert.IsNotNull(Host.Until(() => w.FindFirstDescendant(cf => cf.ByName("The apps can’t be read")), 4000), "the panel does not say that the apps can't be read. Log:\n" + Tail(dir));
        StringAssert.Contains(Part(w, "stateText", dir).Name, "Windows gave no answer");
        var again = Mid(Part(w, "retry", dir));
        QsClick.Clear(again, app.Proc.Id, "retry");
        ZOrder.Click(again.X, again.Y);
        Thread.Sleep(400);
        Assert.IsTrue(FrameProbe.Showing(Hwnd(app)), "Try again closed the panel. Log:\n" + Tail(dir));
        Assert.IsNotNull(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("retry")), 3000), "the button went away though the apps still can't be read");
        Host.Screenshot("osd-apps-refused");
    }

    /// Esc closes the panel, a click on it does not, a click outside does.
    [TestMethod]
    public void The_panel_closes_with_Esc_and_with_a_click_outside_but_not_inside()
    {
        var (app, dir) = Launch("osd-close", extra: "--test-popwatch");
        using var _ = app;
        OpenApps(app, dir);
        Thread.Sleep(500);
        Keyboard.Press(VirtualKeyShort.ESCAPE); Keyboard.Release(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(FrameProbe.LogHas(dir, "app volumes: closed with Esc", 3000), "Esc did not close the panel. Log:\n" + Tail(dir));
        Assert.IsTrue(Gone(app, 3000), "the panel is still on screen after Esc");

        FrameProbe.CursorAway();
        var w = OpenApps(app, dir);
        Thread.Sleep(500);
        var inside = Mid(Part(w, "num", dir));
        QsClick.Clear(inside, app.Proc.Id, "num");
        ZOrder.Click(inside.X, inside.Y);
        Thread.Sleep(700);
        Assert.IsTrue(FrameProbe.Showing(Hwnd(app)), "a click on the panel closed it. Log:\n" + Tail(dir));
        ZOrder.Click(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);
        Assert.IsTrue(FrameProbe.LogHas(dir, "closed by a click outside", 3000), "a click outside did not close the panel. Log:\n" + Tail(dir));
        Assert.IsTrue(Gone(app, 3000), "the panel is still on screen after a click outside");
    }

    /// Another app comes to the front: the panel goes.
    [TestMethod]
    public void The_panel_goes_when_another_app_comes_to_the_front()
    {
        var (app, dir) = Launch("osd-away", extra: new[] { "--test-popwatch", "--test-popwatch-away" });
        using var _ = app;
        OpenApps(app, dir);
        using var fx = new Host.Fixture("Mantle osd fixture", 200, 200);
        Assert.IsTrue(ZOrder.Foreground(fx.Hwnd), "the fixture could not take the foreground");
        Assert.IsTrue(FrameProbe.LogHas(dir, "closed, another app came to the front", 4000), "the panel stayed. Log:\n" + Tail(dir));
        Assert.IsTrue(Gone(app, 3000), "the panel is still on screen");
    }

    // ------------------------------------------------------------------ where it stands

    /// Bottom centre of the display, its lower edge at the bar's upper edge; the panel grows upward from the same spot.
    [TestMethod]
    public void It_stands_centred_just_over_the_bar_and_the_panel_grows_upward()
    {
        var (app, dir) = Launch("osd-place", "{\"level\":62,\"ms\":8000}");
        using var _ = app;
        var w = Pill(app, dir);
        IntPtr h = Hwnd(app), bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        Thread.Sleep(600);
        var r = Rect(h); var b = Rect(bar); var wa = FrameProbe.WorkArea();
        double s = Scale(h);
        Assert.IsTrue(Math.Abs((r.Left + r.Right) / 2.0 - (wa.Left + wa.Right) / 2.0) <= 2, $"not centred: {r.Left}..{r.Right} on {wa.Left}..{wa.Right}");
        double pill = b.Top + 56 * Scale(bar);   // the bar's window has 56 DIP of room over its pill
        Assert.IsTrue(Math.Abs(r.Bottom - pill) <= 2, $"the pop-up's lower edge is at {r.Bottom}, the bar's upper edge at {pill}");
        Assert.IsTrue(Math.Abs((r.Right - r.Left) - 324 * s) <= 2, $"the pill's window is {r.Right - r.Left} px wide at {s}");

        Part(w, "more", dir).AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => Math.Abs(Rect(h).Right - Rect(h).Left - 384 * s) <= 2, 4000), "the panel is not 348 + 36 DIP wide. Log:\n" + Tail(dir));
        Thread.Sleep(400);
        var p = Rect(h);
        Assert.IsTrue(Math.Abs(p.Bottom - r.Bottom) <= 2, $"the panel's lower edge moved from {r.Bottom} to {p.Bottom}");
        Assert.IsTrue(p.Top < r.Top, "the panel did not grow upward");
    }

    /// The bar hides and comes back while the pop-up is up: it glides down with the bar and up again with it.
    [TestMethod]
    public void It_glides_with_a_bar_that_comes_and_goes()
    {
        var (app, dir) = Launch("osd-glide", "{\"level\":62,\"ms\":12000}", hover: true);
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: at rest", 20000), "the bar did not hide at rest. Log:\n" + Tail(dir));
        Pill(app, dir);
        IntPtr h = Hwnd(app);
        Thread.Sleep(500);
        int low = Rect(h).Bottom;
        FrameProbe.CursorToEdge();
        Assert.IsTrue(FrameProbe.LogHas(dir, "glide up with the bar", 3000), "it did not rise with the bar. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => Rect(h).Bottom < low - 20, 2000), $"its lower edge is still at {Rect(h).Bottom} (was {low})");
        FrameProbe.CursorAway();
        Assert.IsTrue(FrameProbe.LogHas(dir, "glide down with the bar", 5000), "it did not follow the bar down. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => Math.Abs(Rect(h).Bottom - low) <= 2, 2000), $"it came to rest at {Rect(h).Bottom}, not {low}");
    }

    // ------------------------------------------------------------------ brightness, and a volume that cannot be read

    [TestMethod]
    public void Brightness_has_its_name_no_mute_no_apps_and_the_wheel_sets_it()
    {
        var (app, dir) = Launch("osd-bright", "{\"kind\":\"brightness\",\"level\":70,\"ms\":8000}");
        using var _ = app;
        var w = Pill(app, dir);
        Assert.AreEqual("70", Part(w, "num", dir).Name);
        Assert.IsTrue(w.FindAllDescendants().Any(e => (e.Properties.Name.ValueOrDefault ?? "").StartsWith("Brightness", StringComparison.Ordinal)), "nothing in the pill says Brightness");
        var more = w.FindFirstDescendant(cf => cf.ByAutomationId("more"));
        Assert.IsTrue(more == null || more.Properties.IsOffscreen.ValueOrDefault, "brightness offers the apps");
        var glyph = w.FindFirstDescendant(cf => cf.ByAutomationId("glyph"));
        Assert.IsTrue(glyph == null || !(glyph.Name ?? "").Contains("ute", StringComparison.Ordinal), "brightness offers a mute");
        Host.Screenshot("osd-brightness-light");
        // the wheel over it sets the brightness it shows, never the volume
        var num = Mid(Part(w, "num", dir));
        FrameProbe.MoveTo(num.X, num.Y);
        FrameProbe.Wheel(1);
        Assert.IsTrue(Host.Until(() => Part(w, "num", dir).Name == "72", 2000), "one notch up from 70 reads " + Part(w, "num", dir).Name + ". Log:\n" + Tail(dir));
        Assert.IsTrue(FrameProbe.LogHas(dir, "brightness=72 would ask the sidecar", 3000), "the brightness was not asked for. Log:\n" + Tail(dir));
        Assert.AreEqual(0, FrameProbe.Count(dir, "volume=72 would ask the sidecar"), "the wheel over the brightness set the volume");
    }

    [TestMethod]
    public void A_volume_that_cannot_be_read_says_so_on_the_pill()
    {
        var (app, dir) = Launch("osd-dead", "{\"dead\":true,\"reason\":\"no speaker is connected\",\"ms\":8000}");
        using var _ = app;
        var w = Pill(app, dir);
        Assert.AreEqual("—", Part(w, "num", dir).Name);
        var why = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("why")), 3000);
        StringAssert.StartsWith(why?.Name ?? "", "Volume is unavailable", "the pill does not say why");
        Host.Screenshot("osd-dead-light");
    }
}
