using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mantle.UiTests.QuickSettings;

namespace Mantle.UiTests.Calendar;

/// <summary>
/// The calendar's rows that are about the screen (docs/parity/bar.md, lane n-bar-game): the clock's tooltip and the live
/// header, the wheel, the feature switched off, what is asked of Google and when, the size of the day's list, the keys
/// inside it and what a screen reader is told. Same made-up events and frozen clock as CalendarTests.cs.
/// </summary>
public partial class CalendarTests
{
    [DllImport("user32.dll", EntryPoint = "mouse_event")] static extern void MouseEvent(uint flags, int dx, int dy, int data, IntPtr extra);

    /// Seven timed events today from 15:00 UTC, an hour apart; the third has a title far wider than the flyout.
    static string Busy()
    {
        var evs = Enumerable.Range(0, 7).Select(i => {
            long s = 1794409200000 + i * 3600000L;
            string title = i == 2 ? "A planning meeting whose title is a good deal longer than the calendar is wide" : "Meeting " + (i + 1).ToString(CultureInfo.InvariantCulture);
            return $"{{\"k\":\"b{i}\",\"cal\":\"alex@example.com\",\"title\":\"{title}\",\"allDay\":false,\"s\":{s},\"e\":{s + 1800000},\"link\":\"https://www.google.com/calendar/event?eid=b{i}\"}}";
        });
        const string at = "\"events\":[";
        return Fixture[..(Fixture.IndexOf(at, StringComparison.Ordinal) + at.Length)] + string.Join(",", evs) + "]}}";
    }

    static int Times(string dir, string needle) => FrameProbe.Log(dir).Split(needle).Length - 1;
    static bool Focused(AutomationElement w, string id) => El(w, id).Properties.HasKeyboardFocus.ValueOrDefault;
    static void WantFocus(AutomationElement w, string id, string why) => Assert.IsTrue(Host.Until(() => Focused(w, id), 3000), why);
    static void WantTitle(AutomationElement w, string month, string why) =>
        Assert.IsTrue(Host.Until(() => El(w, "cal.title").Name == month, 3000), $"{why}: the title is \"{El(w, "cal.title").Name}\", want {month}");

    static void Over(BarApp app, AutomationElement e)
    {
        var r = e.BoundingRectangle;
        var at = new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        QsClick.Clear(at, app.Proc.Id, e.Properties.AutomationId.ValueOrDefault ?? "");
        FrameProbe.MoveTo(at.X, at.Y);
        Thread.Sleep(150);
    }

    /// The days a Tab press can land on.
    static string[] TabStops(AutomationElement w) => w.FindAllDescendants()
        .Where(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("cal.day.", StringComparison.Ordinal) && e.Properties.IsKeyboardFocusable.ValueOrDefault)
        .Select(e => e.Properties.AutomationId.ValueOrDefault ?? "").Distinct().ToArray();

    /// BAR-415, BAR-419: with the real clock.
    [TestMethod]
    public void The_clocks_tooltip_is_the_long_date_and_the_header_ticks_every_second()
    {
        const string profile = "cal-live";
        string dir = FrameProbe.NewDir(profile);
        using var app = BarApp.Launch(profile, "light", env: new Dictionary<string, string> { ["MANTLE_TEST_GCAL"] = Fixture }, extra: new[] { "--bench-out=" + dir });
        Has(dir, "cal: gcal.events arrived (", "the host never attached the calendar", 15000);

        string day0 = DateTime.Now.ToString("D", CultureInfo.CurrentCulture);
        // the bar is still settling at the first tries, and a re-layout drops a tooltip that is about to open
        bool said = false;
        for (int i = 0; i < 4 && !said; i++) {
            FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);
            Thread.Sleep(400);
            Over(app, app.Find("bar.clock"));
            said = Host.Until(() => FrameProbe.Log(dir).Contains("cal: the clock's tooltip says: "), 3000);
            Console.WriteLine($"clock tooltip: try {i + 1}: {(said ? "shown" : "not shown")}");
        }
        Assert.IsTrue(said, "the clock showed no tooltip in 4 tries. Log:\n" + Tail(dir));
        string day1 = DateTime.Now.ToString("D", CultureInfo.CurrentCulture);   // midnight may fall in between
        string log = FrameProbe.Log(dir);
        Assert.IsTrue(new[] { day0, day1 }.Any(d => log.Contains("cal: the clock's tooltip says: " + d + " / Click: the calendar")), "the tooltip is not the long date and \"Click: the calendar\". Log:\n" + Tail(dir));

        var w = Open(app, dir);
        var time = El(w, "cal.time");
        var seen = new List<string>();
        var until = DateTime.UtcNow.AddSeconds(4.5);
        while (DateTime.UtcNow < until) {
            string t = time.Name;
            if (seen.Count == 0 || seen[^1] != t) seen.Add(t);
            Thread.Sleep(60);
        }
        foreach (string t in seen) StringAssert.Matches(t, new Regex("^(1[0-2]|[1-9]):[0-5][0-9]:[0-5][0-9] (AM|PM)$"));
        Assert.IsTrue(seen.Count >= 4, "the header did not tick each second: " + string.Join(" | ", seen));
        var shown = DateTime.ParseExact(time.Name, "h:mm:ss tt", CultureInfo.InvariantCulture).TimeOfDay;
        double off = Math.Abs((DateTime.Now.TimeOfDay - shown).TotalSeconds);
        Assert.IsTrue(Math.Min(off, 86400 - off) <= 2.5, $"the header is {off:0.0} s from the clock");
        string date = El(w, "cal.date").Name;
        Assert.IsTrue(date == day1 || date == DateTime.Now.ToString("D", CultureInfo.CurrentCulture), "the header's date is \"" + date + "\"");
    }

    /// BAR-423, BAR-492, BAR-500, BAR-506: what a month turn does, and what it asks for.
    [TestMethod]
    public void The_wheel_turns_months_and_only_a_month_that_is_not_here_is_asked_for_once()
    {
        var (app, dir) = Launch("cal-wheel", "light");
        using var _ = app;
        var w = Open(app, dir);
        Has(dir, "cal: gcal.opened sent after the first frame", "the open was not told to the feature");
        string log = FrameProbe.Log(dir);
        Assert.IsTrue(log.IndexOf("cal: the calendar opened (", StringComparison.Ordinal) < log.IndexOf("cal: gcal.opened sent", StringComparison.Ordinal), "gcal.opened went before the calendar was open");
        Assert.AreEqual(0, Times(dir, "cal: asked gcal.want"), "opening on a month that is here asked for it");

        // one notch, one month; down is later
        Over(app, El(w, "cal.grid"));
        FrameProbe.Wheel(-1);
        WantTitle(w, "December 2026", "one notch down");
        Thread.Sleep(400);
        WantTitle(w, "December 2026", "one notch is one month");
        Assert.AreEqual(0, Times(dir, "cal: asked gcal.want"), "December is here, yet it was asked for");
        Press(El(w, "cal.day.2026-12-05"));
        Assert.IsTrue(Host.Until(() => El(w, "cal.agenda.empty").Name == "No events", 3000), "an empty day that is here does not say \"No events\"");

        // a touchpad's small steps: 20 + 20 is not a turn yet, the next 20 is
        Over(app, El(w, "cal.next"));   // the month's own row takes the wheel too
        MouseEvent(0x0800, 0, 0, -20, IntPtr.Zero); Thread.Sleep(120);
        MouseEvent(0x0800, 0, 0, -20, IntPtr.Zero); Thread.Sleep(400);
        WantTitle(w, "December 2026", "40 of a notch turned the month");
        MouseEvent(0x0800, 0, 0, -20, IntPtr.Zero);
        WantTitle(w, "January 2027", "60 of a notch did not turn the month");

        // January is not in the made-up cache: asked for once, and said
        Has(dir, "cal: asked gcal.want for 2027-01", "January was not asked for");
        Press(El(w, "cal.day.2027-01-05"));
        Assert.IsTrue(Host.Until(() => El(w, "cal.agenda.empty").Name == "Not loaded yet", 3000), "a day that is not here does not say \"Not loaded yet\"");
        Assert.IsTrue(Host.Until(() => El(w, "cal.agenda.note").Name.Contains("January is not on this PC yet ("), 3000), "the flyout does not say January is missing, and why");

        // back and forth: not asked for again
        Over(app, El(w, "cal.grid"));
        FrameProbe.Wheel(1);
        WantTitle(w, "December 2026", "one notch up");
        FrameProbe.Wheel(-1);
        WantTitle(w, "January 2027", "one notch down again");
        Thread.Sleep(500);
        Assert.AreEqual(1, Times(dir, "cal: asked gcal.want"), "January was asked for more than once in one open");
        Assert.AreEqual(1, Times(dir, "cal: gcal.opened sent"), "gcal.opened went more than once in one open");
    }

    /// BAR-427: the tray's "Google Calendar" switch off (features.json, as the tray saves it).
    [TestMethod]
    public void Switched_off_it_is_the_plain_month_and_nothing_is_asked()
    {
        const string profile = "cal-off";
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        Directory.CreateDirectory(ud);
        File.WriteAllText(Path.Combine(ud, "features.json"), "{\"gcal\":false}");
        var (app, dir) = Launch(profile, "light");
        using var _ = app;
        var w = Open(app, dir);
        Has(dir, ", no Google Calendar", "the flyout does not know the calendar is switched off");
        Has(dir, "cal: no gcal call on open (Google Calendar is off)", "the open was still told to the feature");
        var days = w.FindAllDescendants().Where(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("cal.day.", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(42, days.Length, "the month is not 42 days");
        foreach (var d in days) {
            Assert.IsFalse(Status(d).Contains("dot"), d.Name + " has a dot");
            Assert.IsFalse(Status(d).Contains("selected"), d.Name + " is selected");
        }
        string[] box = Ids(w, "cal.").Where(id => id.StartsWith("cal.agenda.", StringComparison.Ordinal) || id.StartsWith("cal.row.", StringComparison.Ordinal) || id == "cal.connect").ToArray();
        Assert.AreEqual(0, box.Length, "the plain month draws " + string.Join(", ", box));

        // a day and two more months: still nothing is asked
        Press(El(w, "cal.day.2026-11-20"));
        Press(El(w, "cal.next"));
        Press(El(w, "cal.next"));
        WantTitle(w, "January 2027", "the plain month does not turn");
        Thread.Sleep(400);
        foreach (string call in new[] { "cal: gcal.opened sent", "cal: asked gcal.want", "cal: day " }) Assert.AreEqual(0, Times(dir, call), $"switched off, the log has \"{call}\"");
        Host.Screenshot("cal-off-light");
    }

    /// BAR-501, BAR-509, BAR-510, BAR-512: the day's list by keyboard, its size, and what a screen reader is told.
    [TestMethod]
    public void The_days_list_scrolls_at_five_rows_and_is_walked_by_keyboard()
    {
        var (app, dir) = Launch("cal-busy", "light", Busy(), keys: true);
        using var _ = app;
        var w = Open(app, dir);
        Has(dir, "cal: the calendar has the keyboard; the selected day has focus", "the calendar never took the keyboard (MANTLE_TEST_CAL_KEYS=1)");
        double s = Win32.GetDpiForWindow(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Calendar")) / 96.0;
        Assert.IsTrue(Host.Until(() => Rows(w).Length == 7, 3000), "today's list is not 7 rows: " + string.Join(" | ", Rows(w)));

        // one width whatever the day holds, under 640 tall, rows of 28 in a box of 140
        double width = w.BoundingRectangle.Width;
        // the window is taller than the panel by the room a levitated pop-up lifts in (PopupLevitate.Slack, 28)
        Assert.IsTrue(w.BoundingRectangle.Height <= (640 + 28) * s + 1, $"the calendar is {w.BoundingRectangle.Height / s:0} DIP tall");
        double row0 = El(w, "cal.row.0").BoundingRectangle.Top, row1 = El(w, "cal.row.1").BoundingRectangle.Top;
        Assert.AreEqual(28 * s, row1 - row0, 1.5, "a row is not 28 DIP");
        double head = El(w, "cal.agenda.head").BoundingRectangle.Bottom, foot = El(w, "cal.notifications").BoundingRectangle.Top;
        Assert.IsTrue(foot - head >= 140 * s && foot - head <= 175 * s, $"{(foot - head) / s:0} DIP between the day's heading and the footer: 7 rows do not scroll in 140");
        Host.Screenshot("cal-busy-light");

        // what a screen reader is told
        Assert.AreEqual("Days: arrow keys move, Enter shows the day's events", El(w, "cal.grid").Name);
        Assert.AreEqual("Events of the day", El(w, "cal.agenda.list").Name);
        CollectionAssert.AreEqual(new[] { "cal.day.2026-11-11" }, TabStops(w), "the days are not one tab stop: " + string.Join(", ", TabStops(w)));

        // Enter goes into the list, Down walks it to the last row and stays, the row in focus is in view
        WantFocus(w, "cal.day.2026-11-11", "today has no focus");
        Keyboard.Type(VirtualKeyShort.RETURN);
        WantFocus(w, "cal.row.0", "Enter did not go into the day's list");
        for (int i = 1; i <= 6; i++) {
            Keyboard.Type(VirtualKeyShort.DOWN);
            WantFocus(w, "cal.row." + i.ToString(CultureInfo.InvariantCulture), $"Down did not reach row {i + 1}");
        }
        Keyboard.Type(VirtualKeyShort.DOWN);
        Thread.Sleep(300);
        WantFocus(w, "cal.row.6", "Down on the last row left it");
        Assert.IsTrue(Host.Until(() => { var r = El(w, "cal.row.6").BoundingRectangle; return r.Height > 20 * s && r.Top >= head && r.Bottom <= foot; }, 3000), "the last row has the focus but is not scrolled into view");

        // Enter opens it (a dry run), the list is drawn again with the reason, and the focus is still on the same row
        Keyboard.Type(VirtualKeyShort.RETURN);
        Has(dir, "cal: test run: the browser is not opened", "Enter on a row did not open the event");
        Assert.IsTrue(Host.Until(() => El(w, "cal.agenda.note").Name.Contains("the browser is not opened"), 3000), "the flyout does not say why nothing opened");
        WantFocus(w, "cal.row.6", "drawing the list again lost the focus");

        for (int i = 5; i >= 0; i--) {
            Keyboard.Type(VirtualKeyShort.UP);
            WantFocus(w, "cal.row." + i.ToString(CultureInfo.InvariantCulture), $"Up did not reach row {i + 1}");
        }
        Keyboard.Type(VirtualKeyShort.UP);
        WantFocus(w, "cal.day.2026-11-11", "Up on the first row did not go back to the day");

        // an empty day: the same width; Enter has no list to go to, so the day keeps the focus. Space works like Enter
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Has(dir, "cal: day 2026-11-12 selected (0 events)", "Right did not move to the 12th");
        Assert.IsTrue(Host.Until(() => Rows(w).Length == 0, 3000), "the 12th still lists today's events");
        Assert.AreEqual(width, w.BoundingRectangle.Width, 0.5, "the list changed the calendar's width");
        Keyboard.Type(VirtualKeyShort.RETURN);
        Thread.Sleep(200);
        WantFocus(w, "cal.day.2026-11-12", "Enter on an empty day lost the focus");
        Keyboard.Type(VirtualKeyShort.LEFT);
        WantFocus(w, "cal.day.2026-11-11", "Left did not come back");
        Keyboard.Type(VirtualKeyShort.SPACE);
        WantFocus(w, "cal.row.0", "Space did not go into the day's list");

        // the selected day is not in the month shown: the 1st is the one tab stop
        Press(El(w, "cal.next"));
        Press(El(w, "cal.next"));
        WantTitle(w, "January 2027", "the arrows did not turn two months");
        CollectionAssert.AreEqual(new[] { "cal.day.2027-01-01" }, TabStops(w), "with the selected day elsewhere the tab stop is " + string.Join(", ", TabStops(w)));
        Assert.IsFalse(FrameProbe.Log(dir).Contains("eid=b"), "an event's link reached the log");
    }

    /// BAR-509, BAR-512, BAR-502: with no account the one row under the month is Connect, and it opens Mantle Settings.
    [TestMethod]
    public void Signed_out_Enter_goes_to_Connect_and_Down_stays_there()
    {
        var (app, dir) = Launch("cal-connect", "dark", fixture: null, keys: true);
        using var _ = app;
        var w = Open(app, dir);
        Has(dir, "cal: no gcal call on open (not signed in)", "signed out, the open was still told to the feature");
        Has(dir, "cal: the calendar has the keyboard; the selected day has focus", "the calendar never took the keyboard (MANTLE_TEST_CAL_KEYS=1)");
        WantFocus(w, "cal.day.2026-11-11", "today has no focus");
        Keyboard.Type(VirtualKeyShort.RETURN);
        WantFocus(w, "cal.connect", "Enter did not go to Connect Google Calendar");
        Keyboard.Type(VirtualKeyShort.DOWN);
        Thread.Sleep(300);
        WantFocus(w, "cal.connect", "Down left the only row");
        Assert.AreEqual(0, Times(dir, "cal: asked gcal.want"), "signed out, a month was asked for");

        // BAR-502: the row opens Mantle Settings, and the calendar goes once it did
        Keyboard.Type(VirtualKeyShort.RETURN);
        Has(dir, "pop-up Calendar: closed (Settings opened)", "Connect did not open Mantle Settings and close the calendar", 8000);
    }
}
