using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.QuickSettings;

/// <summary>
/// "Power use" in quick settings on a real screen: its row, its three tabs, a failed read and clearing the history. Every
/// answer is made up (MANTLE_TEST_QS_ANSWERS), so no reading of the PC is asked for, drawn or deleted.
/// </summary>
[TestClass]
public class PowerUseTests
{
    const string On = """{"ok":true,"on":true,"power":true}""";
    const string LongName = "Example Drawing Studio with quite a long name";

    static string NowReply(string watts, double editor) => $$"""
        {"ok":true,"at":1,"windowMs":2000,"source":"battery","shareOf":"pc","battery":{"percent":60,"charging":false,"secondsLeft":13200},
         "total":{"mw":{{watts}},"why":null},"chip":{"pkgMw":4100,"coresMw":3000,"gfxMw":200,"why":null},"caption":"Estimated from what each app used.","notes":[],
         "rows":[{"key":"a","kind":"app","name":"Example Editor","path":"C:\\Apps\\editor.exe","share":{{editor.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"mw":2600,"why":null},
                 {"key":"b","kind":"app","name":"Example Player","path":"C:\\Apps\\player.exe","share":0.12,"mw":900,"why":null},
                 {"key":"c","kind":"app","name":"{{LongName}}","path":null,"share":0.04,"mw":300,"why":null},
                 {"key":"windows","kind":"windows","name":"Windows","path":null,"share":0.08,"mw":600,"why":null},
                 {"key":"chip-rest","kind":"chip-rest","name":"Rest of the processor","path":null,"share":0.1,"mw":800,"why":null},
                 {"key":"pc-rest","kind":"pc-rest","name":"Screen and the rest of the PC","path":null,"share":0.32,"mw":2500,"why":null}]}
        """;

    /// Four hours from 8 in the morning on the clock of the PC the test runs on; 9 to 10 am is the busiest.
    static string TodayReply()
    {
        long T(int hour) => new DateTimeOffset(DateTime.Today.AddHours(hour)).ToUnixTimeMilliseconds();
        return $$"""
        {"ok":true,"range":"today","shareOf":"chip","empty":false,"emptyWhy":null,"caption":"Estimated from what each app used.","notes":[],
         "hours":[{"t":{{T(8)}},"chipWh":2.0,"totalWh":null,"power":"ac","covered":1},{"t":{{T(9)}},"chipWh":4.2,"totalWh":6.5,"power":"battery","covered":1},
                  {"t":{{T(10)}},"chipWh":1.0,"totalWh":2.5,"power":"mixed","covered":0.5},{"t":{{T(11)}},"chipWh":0,"totalWh":null,"power":"ac","covered":0}],
         "rows":[{"key":"a","kind":"app","name":"Example Editor","path":"C:\\Apps\\editor.exe","share":0.3,"wh":2.2},
                 {"key":"b","kind":"app","name":"Example Player","path":"C:\\Apps\\player-today.exe","share":0.2,"wh":1.4},
                 {"key":"windows","kind":"windows","name":"Windows","path":null,"share":0.1,"wh":0.7}],
         "totals":{"chipWh":7.2,"totalWh":null,"totalWhy":"Only on battery"} }
        """;
    }

    const string Failed = """{"ok":false,"reason":"the history file is in use"}""";
    const string Empty = """{"ok":true,"range":"24h","empty":true,"emptyWhy":"Nothing was recorded in the last 24 hours","hours":[],"rows":[],"caption":"Estimated from what each app used.","notes":[]}""";

    static string Answers(params (string Verb, string[] Replies)[] said)
    {
        var o = new JsonObject { ["usage.icons"] = JsonNode.Parse("""{"ok":true,"icons":{}}""") };
        foreach (var (verb, replies) in said) o[verb] = new JsonArray(replies.Select(r => JsonNode.Parse(r)).ToArray());
        return o.ToJsonString();
    }

    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";
    static void Has(string dir, string needle, string why, int ms = 8000) => Host.LogContains(() => FrameProbe.Log(dir), needle, why, ms);
    static AutomationElement? Find(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));

    static AutomationElement El(AutomationElement w, string id, int ms = 5000)
    {
        var e = Host.Until(() => Find(w, id), ms);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    static void Says(AutomationElement w, string id, string words, int ms = 5000)
    {
        string last = "(not there)";
        Assert.IsTrue(Host.Until(() => (last = Find(w, id)?.Name ?? "(not there)") == words, ms), $"{id} says \"{last}\", not \"{words}\"");
    }

    static void Gone(AutomationElement w, string id, string why) => Assert.IsTrue(Host.Until(() => Find(w, id) == null, 3000), why);

    static void HasFocus(AutomationElement w, string id, string why) =>
        Assert.IsTrue(Host.Until(() => Find(w, id)?.Properties.HasKeyboardFocus.ValueOrDefault == true, 3000), $"{why} (the focus is on \"{FocusedId()}\")");
    static string FocusedId() { try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { return "?"; } }

    static (BarApp App, string Dir, AutomationElement Pop, IntPtr H) Open(string profile, string theme, string answers)
    {
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture, ["MANTLE_TEST_QS_KEYS"] = "1", ["MANTLE_TEST_QS_ANSWERS"] = answers };
        // the watch that hears Esc runs in a test only with --test-popwatch
        var app = BarApp.Launch(profile, theme, env: env, extra: new[] { "--bench-out=" + dir, "--test-popwatch" });
        try
        {
            Has(dir, "qs: a --test run with MANTLE_TEST_QS", "the fixture was not taken", 15000);
            Has(dir, "pop-ups: the outside watch arms while one is open", "--test-popwatch did not arm the watch");
            Has(dir, "qs: test: a made-up answer for usage.state", "the panel did not ask at its start whether power use is on");
            QsClick.Click(app.Find("bar.volume"));
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 5000), "quick settings did not open");
            Has(dir, "pop-up Quick settings: shown at", "quick settings never said it was on screen");
            return (app, dir, Host.Uia.FromHandle(h), h);
        }
        catch { app.Dispose(); throw; }
    }

    /// The panel takes no keyboard of its own: Game mode's Details takes it for a test run (as in PowerModeRowTests), then
    /// the main view again and the row pressed.
    static void Enter(AutomationElement w, string dir)
    {
        QsClick.Click(El(w, "qs.more.row"));
        Has(dir, "qs: the More settings view opened", "More settings did not open");
        QsClick.Click(El(w, "qs.gamemode.more"));
        Has(dir, "qs: game mode row: details took the keyboard (test)", "the test panel did not take the keyboard");
        QsClick.Click(El(w, "qs.more.back"));
        Has(dir, "qs: the More settings view closed", "More settings did not close");
        QsClick.Click(El(w, "qs.power.row"));
        Has(dir, "qs: the Power use view opened", "the row did not open the view");
        HasFocus(w, "qs.power.tab.now", "the view opened without Now under the keyboard");
    }

    /// Every part of the pane that is on screen stands between its left and right edge, the fixed ones inside its height too,
    /// and no text or name holds an app's path.
    static void NothingCut(AutomationElement w, string state)
    {
        var tabs = El(w, "qs.power.tabs").BoundingRectangle;
        var caption = El(w, "qs.power.caption");
        var foot = caption.BoundingRectangle;
        var win = w.BoundingRectangle;
        var list = El(w, "qs.power.list").BoundingRectangle;   // as wide as the pane; the tabs' strip is 2 px narrower at each side
        Assert.IsTrue(list.Left >= win.Left && list.Right <= win.Right && list.Top >= win.Top && list.Bottom <= win.Bottom, $"{state}: the list {list} is not inside the pop-up {win}");
        Assert.IsTrue(foot.Height > 0 && foot.Top > tabs.Bottom && foot.Bottom <= win.Bottom && !caption.IsOffscreen, $"{state}: the caption is not on screen: {foot} in {win}");
        int seen = 0;
        foreach (var e in w.FindAllDescendants())
        {
            string id = e.Properties.AutomationId.ValueOrDefault ?? "", name = e.Properties.Name.ValueOrDefault ?? "";
            if (!id.StartsWith("qs.power.", StringComparison.Ordinal) || id == "qs.power.row") continue;
            Assert.IsFalse((name + Help(e)).Contains(".exe", StringComparison.OrdinalIgnoreCase), $"{state}: {id} shows an app's path");
            var r = e.BoundingRectangle;
            if (r.Width <= 0 || r.Height <= 0 || id == "qs.power.clear") continue;   // clear: its empty padding hangs out on purpose, its words do not
            seen++;
            Assert.IsTrue(r.Left >= list.Left - 1 && r.Right <= list.Right + 1, $"{state}: {id} is cut: {r}, the pane is {list.Left} to {list.Right}");
        }
        Assert.IsTrue(seen > 5, $"{state}: only {seen} parts of the view are there");
        Assert.IsTrue(list.Top >= tabs.Bottom && list.Bottom <= foot.Top + 1, $"{state}: the list {list} runs over the tabs {tabs} or the caption {foot}");
    }

    const int SquareSeen = 9;

    /// How much the icon's column of a line differs from the gap beside it, at the most (the three colours added up).
    static int Square(AutomationElement w, string id)
    {
        var r = El(w, id).BoundingRectangle;
        double s = El(w, "qs.power.list").BoundingRectangle.Width / 344.0;
        int wide = (int)(22 * s), most = 0;
        var px = Win32.Grab(r.Left, r.Top, wide, r.Height);
        for (int y = 0; y < r.Height; y++) {
            int a = (y * wide + (int)(9 * s)) * 4, b = (y * wide + (int)(21 * s)) * 4;
            most = Math.Max(most, Math.Abs(px[a] - px[b]) + Math.Abs(px[a + 1] - px[b + 1]) + Math.Abs(px[a + 2] - px[b + 2]));
        }
        return most;
    }

    /// Scrolled to its end, <paramref name="id"/> is inside the list.
    static void Reaches(AutomationElement w, string id)
    {
        var list = El(w, "qs.power.list");
        if (list.Patterns.Scroll.PatternOrDefault is { } s && s.VerticallyScrollable.ValueOrDefault) s.SetScrollPercent(-1, 100);
        var box = list.BoundingRectangle;
        System.Drawing.Rectangle r = default;
        Assert.IsTrue(Host.Until(() => { r = El(w, id).BoundingRectangle; return r.Height > 0 && r.Top >= box.Top - 1 && r.Bottom <= box.Bottom + 1; }, 3000), $"{id} ({r}) cannot be scrolled into the list ({box})");
    }

    [TestMethod]
    public void The_row_is_there_only_while_power_use_is_on_and_warns_when_that_is_not_known()
    {
        {
            var (app, dir, w, h) = Open("power-row-on", "light", Answers(("usage.state", [On])));
            using var a = app;
            Assert.AreEqual("What is using power", Help(El(w, "qs.power.row")));
            // it was there in the first frame: the panel is as high as it was shown
            Thread.Sleep(1000);
            string log = FrameProbe.Log(dir);
            Assert.IsFalse(log.Contains("pop-up Quick settings: resized to", StringComparison.Ordinal), "the panel changed its height after it was shown");
            var shown = System.Text.RegularExpressions.Regex.Match(log, @"pop-up Quick settings: shown at -?\d+,-?\d+ \d+x(\d+)");
            Assert.IsTrue(shown.Success, "the log does not say how high the panel was shown");
            // its region, not its window (that has room below for the motion); the region is the panel and 1 px around it
            Assert.AreEqual(int.Parse(shown.Groups[1].Value), FrameProbe.ShownPart(h).Height, 2, "the panel is not as high as it was shown");
        }
        {
            // switched off while the panel is open: nothing moves under the pointer, the row goes when the panel is closed
            const string Gone = "qs: power use: the row is gone";
            var (app, dir, w, h) = Open("power-row-goes", "light", Answers(("usage.state", [On]), ("usage.state:open", ["""{"ok":true,"on":false,"power":true}"""])));
            using var a = app;
            Has(dir, "qs: test: a made-up answer for usage.state:open", "the opening did not ask whether power use is on");
            El(w, "qs.power.row");
            Thread.Sleep(1000);
            Assert.IsNotNull(Find(w, "qs.power.row"), "the row went away under the pointer");
            Assert.IsFalse(FrameProbe.Log(dir).Contains(Gone, StringComparison.Ordinal), "the row was taken away while the panel was open");
            QsClick.Click(app.Find("bar.volume"));
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 5000), "quick settings did not close");
            Has(dir, Gone, "the row stayed after the panel was closed");
        }
        {
            var (app, _, w, _) = Open("power-row-off", "light", Answers(("usage.state", ["""{"ok":true,"on":false,"power":true}"""])));
            using var a = app;
            El(w, "qs.more.row");
            Thread.Sleep(600);
            Assert.IsNull(Find(w, "qs.power.row"), "the row is there although power use is off");
        }
        {
            var (app, dir, w, _) = Open("power-row-bad", "light", Answers(("usage.state", ["""{"ok":false,"reason":"the helper is away"}"""])));
            using var a = app;
            Assert.IsTrue(Host.Until(() => Help(El(w, "qs.power.row")) == "Could not check if it is on: the helper is away", 3000), $"the row says \"{Help(El(w, "qs.power.row"))}\"");
            Has(dir, "qs: power use: usage.state could not be read", "the log does not say that the state could not be read");
            Host.Screenshot("qs-power-row-warns");
        }
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void The_three_tabs_draw_their_answers_and_a_failed_read_can_be_tried_again(string theme)
    {
        // Now is read every 2 s: the first answer is given often enough to be looked at in peace
        var now = Enumerable.Repeat(NowReply("7800", 0.34), 12).Append(NowReply("9100", 0.41)).ToArray();
        var (app, dir, w, _) = Open("power-tabs-" + theme, theme, Answers(("usage.state", [On]), ("usage.power.now", now),
            ("usage.power.history:today", [Failed, TodayReply()]), ("usage.power.history:24h", [Empty])));
        using var _ = app;
        Enter(w, dir);

        // ---- Now
        Says(w, "qs.power.big", "7.8 W");
        Says(w, "qs.power.line", "On battery · about 3 h 40 min left");
        Says(w, "qs.power.chip", "Processor 4.1 W · Graphics 0.2 W");
        Says(w, "qs.power.item.0", "Example Editor, 34 %, ~2.6 W");
        Says(w, "qs.power.item.1", "Example Player, 12 %, ~0.9 W");
        Says(w, "qs.power.item.2", LongName + ", 4 %, ~0.3 W");
        Says(w, "qs.power.item.3", "Windows, 8 %, ~0.6 W");
        Says(w, "qs.power.item.4", "Rest of the processor, 10 %, ~0.8 W");
        Says(w, "qs.power.item.5", "Screen and the rest of the PC, 32 %, ~2.5 W");
        Says(w, "qs.power.caption", "Estimated from what each app used.");
        NothingCut(w, "Now");
        Host.Screenshot("qs-power-now-" + theme);

        // ---- a later answer: new numbers, the same focus
        Says(w, "qs.power.big", "9.1 W", 40000);
        Says(w, "qs.power.item.0", "Example Editor, 41 %, ~2.6 W");
        HasFocus(w, "qs.power.tab.now", "a new answer moved the focus");
        Reaches(w, "qs.power.item.5");

        // ---- Today: the first read fails
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Says(w, "qs.power.state", "Could not read power history. the history file is in use");
        HasFocus(w, "qs.power.tab.today", "Right did not take the focus to Today");
        Assert.AreEqual("selected", El(w, "qs.power.tab.today").Properties.ItemStatus.ValueOrDefault);
        Assert.IsNull(Find(w, "qs.power.big"), "Now's numbers stand on Today");
        Assert.AreEqual("Try again", El(w, "qs.power.again").Name);
        NothingCut(w, "a failed read");
        Host.Screenshot("qs-power-error-" + theme);

        QsClick.Click(El(w, "qs.power.again"));
        Says(w, "qs.power.chart", "Most between 9 am and 10 am, 4.2 Wh");
        Gone(w, "qs.power.again", "Try again stayed after a good answer");
        HasFocus(w, "qs.power.tab.today", "the focus went nowhere when Try again left");
        Says(w, "qs.power.totals", "Processor 7.2 Wh");
        Says(w, "qs.power.totals.why", "Only on battery");
        Says(w, "qs.power.item.0", "Example Editor, 30 %, ~2.2 Wh");
        Says(w, "qs.power.item.2", "Windows, 10 %, ~0.7 Wh");
        Gone(w, "qs.power.item.3", "a line of Now is left over on Today");
        NothingCut(w, "Today");
        // Today has an app Now had not, so icons are asked for again: that must not give Windows, which is no app, a square
        Assert.IsTrue(Host.Until(() => FrameProbe.Count(dir, "qs: test: a made-up answer for usage.icons") >= 2, 5000), "Today did not ask for the icon of its new app");
        Thread.Sleep(400);
        Assert.IsTrue(Square(w, "qs.power.item.0") > SquareSeen, $"no square stands for an app without an icon ({Square(w, "qs.power.item.0")})");
        Assert.IsTrue(Square(w, "qs.power.item.2") <= SquareSeen, $"Windows has an app's square ({Square(w, "qs.power.item.2")})");
        Host.Screenshot("qs-power-today-" + theme);

        // ---- Last 24 h: nothing recorded
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Says(w, "qs.power.state", "No power history. Nothing was recorded in the last 24 hours");
        HasFocus(w, "qs.power.tab.24h", "Right did not take the focus to Last 24 h");
        Assert.IsNull(Find(w, "qs.power.again"), "an empty history offers to try again");
        Assert.IsNull(Find(w, "qs.power.chart"), "an empty history has a chart");
        NothingCut(w, "an empty history");
        Host.Screenshot("qs-power-empty-" + theme);
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void Clearing_asks_first_Esc_steps_back_one_thing_at_a_time_and_the_answer_is_said(string theme)
    {
        var (app, dir, w, h) = Open("power-clear-" + theme, theme, Answers(("usage.state", [On]), ("usage.power.now", [NowReply("7800", 0.34)]),
            ("usage.power.history:today", [TodayReply()]), ("usage.power.clear", ["""{"ok":true,"cleared":12}"""])));
        using var _ = app;
        const string Asked = "qs: test: a made-up answer for usage.power.clear";

        void Ask()
        {
            Keyboard.Type(VirtualKeyShort.RIGHT);
            var clear = El(w, "qs.power.clear");
            clear.Focus();   // as Tab does, it brings the button on screen
            HasFocus(w, "qs.power.clear", "the clear button does not take the keyboard");
            Keyboard.Type(VirtualKeyShort.ENTER);
            El(w, "qs.power.clear.yes");
            HasFocus(w, "qs.power.clear.keep", "the question opened without \"Keep it\" under the keyboard");
        }

        Enter(w, dir);
        Ask();
        Assert.AreEqual("Clear all power history? Every reading kept on this PC is deleted. This can’t be undone.", El(w, "qs.power.clear.ask").Name);
        Thread.Sleep(300);
        NothingCut(w, "the question");
        Reaches(w, "qs.power.clear.yes");
        Host.Screenshot("qs-power-question-" + theme);

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Gone(w, "qs.power.clear.yes", "Esc did not close the question");
        HasFocus(w, "qs.power.clear", "the focus is not back on the clear button");
        Thread.Sleep(400);   // one press is one step
        Assert.IsNotNull(Find(w, "qs.power.tabs"), "one Esc closed the question and the view");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Has(dir, "qs: the Power use view closed (Esc)", "the second Esc did not leave the view");
        HasFocus(w, "qs.power.row", "the focus is not back on the row");
        Assert.IsTrue(FrameProbe.Showing(h), "the second Esc closed quick settings");
        Assert.IsFalse(FrameProbe.Log(dir).Contains(Asked, StringComparison.Ordinal), "the history was cleared although nobody said yes");

        Keyboard.Type(VirtualKeyShort.ENTER);   // the row again, by the keyboard this time
        HasFocus(w, "qs.power.tab.now", "Enter on the row did not open the view on Now");
        Ask();
        QsClick.Click(El(w, "qs.power.clear.yes"));
        Has(dir, Asked, "yes did not ask for the clearing");
        Says(w, "qs.power.clear.said", "Power history cleared: 12 readings");
        Gone(w, "qs.power.clear.yes", "the question stayed after yes");
        HasFocus(w, "qs.power.tab.today", "the focus went nowhere when the question left");
        Host.Screenshot("qs-power-cleared-" + theme);
    }

    /// Now reads every two seconds, Today once; nothing is read behind another tab, another view or a closed panel.
    [TestMethod]
    public void It_reads_only_while_it_is_looked_at_and_the_back_arrow_leads_back()
    {
        var (app, dir, w, h) = Open("power-reads-light", "light", Answers(("usage.state", [On]), ("usage.power.now", [NowReply("7800", 0.34)]),
            ("usage.power.history:today", [TodayReply()])));
        using var _ = app;
        const string NowRead = "qs: test: a made-up answer for usage.power.now", TodayRead = "qs: test: a made-up answer for usage.power.history:today";
        const string Opened = "qs: the Power use view opened";
        int Nows() => FrameProbe.Count(dir, NowRead);
        int Todays() => FrameProbe.Count(dir, TodayRead);
        void ReadsNowAgain(int before, string why) => Assert.IsTrue(Host.Until(() => Nows() > before, 8000), $"{why} (still {before} reads of Now)");
        void NoMoreNow(string where)
        {
            int had = Nows();
            Thread.Sleep(5000);
            Assert.AreEqual(had, Nows(), $"Now was read again {where}");
        }

        Enter(w, dir);
        ReadsNowAgain(0, "the view opened on Now and did not read");
        int first = Nows();
        Thread.Sleep(7000);
        var times = FrameProbe.Log(dir).Split('\n').Where(l => l.Contains(NowRead, StringComparison.Ordinal))
            .Select(l => TimeSpan.ParseExact(l.AsSpan(0, 12), @"hh\:mm\:ss\.fff", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        string all = string.Join(", ", times.Select(t => t.ToString(@"hh\:mm\:ss\.fff")));
        Assert.IsTrue(times.Length >= first + 2, $"Now did not go on reading while it was looked at: {first} reads, 7 s later {times.Length} ({all})");
        for (int i = 1; i < times.Length; i++)
        {
            double gap = (times[i] - times[i - 1]).TotalSeconds;
            if (gap < 0) gap += 86400;   // over midnight
            Assert.IsTrue(gap >= 1.9, $"two reads of Now came {gap:0.000} s apart ({all})");
        }

        Assert.AreEqual(0, Todays(), "Today was read before anyone looked at it");
        Keyboard.Type(VirtualKeyShort.RIGHT);
        HasFocus(w, "qs.power.tab.today", "Right did not lead to Today");
        El(w, "qs.power.chart");
        Assert.AreEqual(1, Todays(), "opening Today is not one read");
        NoMoreNow("behind Today");
        Assert.AreEqual(1, Todays(), "Today was read again although nobody asked");

        int before = Nows();
        Keyboard.Type(VirtualKeyShort.LEFT);
        HasFocus(w, "qs.power.tab.now", "Left did not lead back to Now");
        ReadsNowAgain(before, "back on Now, it did not read");

        QsClick.Click(El(w, "qs.back"));
        Has(dir, "qs: the Power use view closed (", "the back arrow did not leave the view");
        El(w, "qs.power.row");
        Gone(w, "qs.power.tabs", "the pane's tabs stayed after the back arrow");
        Assert.IsTrue(FrameProbe.Showing(h), "the back arrow closed quick settings");
        NoMoreNow("after the back arrow");
        Assert.IsTrue(FrameProbe.Showing(h), "quick settings did not stay open after the back arrow");

        before = Nows();
        QsClick.Click(El(w, "qs.power.row"));
        Assert.IsTrue(Host.Until(() => FrameProbe.Count(dir, Opened) == 2, 8000), "the row did not open the view a second time");
        HasFocus(w, "qs.power.tab.now", "the second visit did not open on Now");
        ReadsNowAgain(before, "the second visit did not read");

        QsClick.Click(app.Find("bar.volume"));
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 5000), "a click on the bar's volume did not close quick settings");
        NoMoreNow("with quick settings closed");
        Assert.IsFalse(FrameProbe.Showing(h), "quick settings opened again by itself");
        Assert.AreEqual(1, Todays(), "Today was read without being looked at");
    }
}
