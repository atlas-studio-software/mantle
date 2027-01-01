using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>USE-048: the REAL Screen time page over a made-up PC (MANTLE_SETTINGS_TEST_MACHINE): what it draws, measured, and
/// what the mouse and the keyboard do on it. Its words and states without a window are in Mantle.Core.Tests
/// (ScreenTimePageTests), "loading" among them: it can not be held open here.</summary>
[TestClass]
public class ScreenTimeTests
{
    const string Get = "usage.screentime.get", Set = "usage.screentime.set", Clear = "usage.screentime.clear";
    const string Record = "settings.row.screentime.record", Hours = "settings.row.screentime.hours", Week = "settings.row.screentime.week";
    const string Editor = "editor.exe", Player = "player.exe", Long = "drawing.exe";

    /// Wed 18 Nov 2026 and the six days before it: none, an hour, next to nothing, the longest time a label has, and two more.
    static readonly (string Date, int Seconds, string Says)[] Days =
    [
        ("2026-11-12", 0, "Thu 12 Nov, 0 min"), ("2026-11-13", 3600, "Fri 13 Nov, 1 h"), ("2026-11-14", 40, "Sat 14 Nov, under a minute"), ("2026-11-15", 37920, "Sun 15 Nov, 10 h 32 min"),
        ("2026-11-16", 7800, "Mon 16 Nov, 2 h 10 min"), ("2026-11-17", 5400, "Yesterday, Tue 17 Nov, 1 h 30 min"), ("2026-11-18", 7200, "Today, Wed 18 Nov, 2 h"),
    ];
    static string Today => Days[^1].Date;
    static readonly int[] ByHour = [0, 0, 0, 0, 0, 0, 0, 0, 30, 1800, 0, 0, 0, 0, 2850, 2520, 0, 0, 0, 0, 0, 0, 0, 0];
    static string Hour(int h) => $"{(h % 12 == 0 ? 12 : h % 12)} {(h < 12 ? "am" : "pm")}";
    static string Col(string date) => "settings.col.screentime.week." + date;

    // ---- the made-up PC ----------------------------------------------------------------------------------------------

    static JsonObject App(string key, string name, int seconds, string? icon = null) => new() { ["key"] = key, ["name"] = name, ["icon"] = icon, ["seconds"] = seconds };
    static JsonObject Day(string date, int total, params JsonObject[] apps) => new() { ["date"] = date, ["totalSec"] = total, ["apps"] = new JsonArray(apps) };

    static string Icon()
    {
        using var b = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.MediumSeaGreen); g.FillEllipse(Brushes.White, 8, 8, 16, 16); }
        using var m = new MemoryStream();
        b.Save(m, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(m.ToArray());
    }

    static JsonObject Full(bool on = true)
    {
        var today = Day(Today, 7200, App(Editor, "Made-up Editor", 4320, Icon()), App(Player, "Made-up Player", 2850), App("notes.exe", "Made-up Notes", 30));
        today["hours"] = new JsonArray(ByHour.Select(s => (JsonNode?)s).ToArray());
        return new()
        {
            ["ok"] = true, ["on"] = on, ["paused"] = on ? null : "off", ["idleMin"] = 5, ["keptDays"] = 30, ["notes"] = new JsonArray(), ["current"] = on ? new JsonObject { ["key"] = Editor, ["name"] = "Made-up Editor" } : null,
            ["today"] = today,
            ["days"] = new JsonArray(Days.Select(d => (JsonNode?)(d.Seconds == 0 ? Day(d.Date, 0)
                : d.Seconds > 30000 ? Day(d.Date, d.Seconds, App(Long, "A made-up drawing program with a rather long name", d.Seconds - 3600), App(Player, "Made-up Player", 3600))
                : Day(d.Date, d.Seconds, App(Editor, "Made-up Editor", d.Seconds, Icon())))).ToArray()),
        };
    }
    /// Nothing kept, screen time on or off.
    static JsonObject Nothing(bool on)
    {
        var o = Full(on);
        o["today"] = new JsonObject { ["date"] = Today, ["totalSec"] = 0, ["apps"] = new JsonArray(), ["hours"] = new JsonArray() };
        o["days"] = new JsonArray(Days.Select(d => (JsonNode?)Day(d.Date, 0)).ToArray());
        return o;
    }
    static JsonObject Turned(bool on) => new() { ["answer"] = new JsonObject { ["ok"] = true, ["on"] = on }, ["then"] = new JsonObject { [Get] = new JsonObject { ["on"] = on, ["paused"] = on ? null : "off" } } };

    /// <summary>The page open over a PC that answers <paramref name="get"/>; "changes" are the machine's (SettingsTestMachine).</summary>
    sealed class Open : IDisposable
    {
        public readonly SettingsRig K;
        readonly string _file;
        public Open(string name, string theme, JsonObject? get, JsonObject? changes = null)
        {
            // beside the test profile, never in it: the rig empties that folder
            _file = Path.Combine(Path.GetTempPath(), $"mantle-native-uitest-screentime-{name}.json");
            changes ??= new();
            if (!changes.ContainsKey(Set)) { changes[Set + " {\"on\":true}"] = Turned(true); changes[Set + " {\"on\":false}"] = Turned(false); }
            var answers = new JsonObject();
            if (get != null) answers[Get] = get;
            File.WriteAllText(_file, new JsonObject { ["answers"] = answers, ["changes"] = changes }.ToJsonString());
            File.Delete(_file + ".asked");
            K = new SettingsRig("settings-screentime-" + name, theme, env: new Dictionary<string, string> { ["MANTLE_SETTINGS_TEST_MACHINE"] = _file });
            try
            {
                K.Open();
                K.Press("settings.side.screentime");
                K.Heading("Screen time");
                K.El(Record, 8000);
                Thread.Sleep(600);                                         // the page's own coming in ends
            }
            catch { Dispose(); throw; }
        }

        /// What was asked for, but for the reads.
        public string Asked => File.Exists(_file + ".asked") ? string.Join("\n", File.ReadAllLines(_file + ".asked").Where(l => !l.StartsWith(Get, StringComparison.Ordinal))) : "";

        public void Words(string text, string what) =>
            Assert.IsTrue(Host.Until(() => K.W.FindFirstDescendant(cf => cf.ByName(text)) != null, 5000), $"{what}: the words \"{text}\" are not on the page; it has: {string.Join(", ", K.Ids())}\n{K.Tail()}");

        public void Dispose()
        {
            K.Dispose();
            try { File.Delete(_file); File.Delete(_file + ".asked"); } catch (IOException) { }
        }
    }

    // ---- measuring ---------------------------------------------------------------------------------------------------

    static bool Near(Color a, Color b, int by) => Math.Abs(a.R - b.R) <= by && Math.Abs(a.G - b.G) <= by && Math.Abs(a.B - b.B) <= by;

    /// The pointer to the page's bare edge, and its tip gone from over the columns.
    static void Away(SettingsRig k)
    {
        var p = k.El("settings.page").BoundingRectangle;
        ShotApp.MoveTo(new Point(p.Left + 6, p.Top + p.Height / 2));
        Thread.Sleep(700);
    }

    /// Every piece of text in it, those a screen reader is not told of too.
    static List<(string Text, Rectangle At)> Texts(AutomationElement root)
    {
        var walk = Host.Uia.TreeWalkerFactory.GetRawViewWalker();
        var all = new List<(string, Rectangle)>();
        void In(AutomationElement e)
        {
            for (var c = walk.GetFirstChild(e); c != null; c = walk.GetNextSibling(c))
            {
                if (c.Properties.ControlType.ValueOrDefault == ControlType.Text && c.Name is { Length: > 0 } n) all.Add((n, c.BoundingRectangle));
                In(c);
            }
        }
        In(root);
        return all;
    }

    /// <summary>A row of columns as it is on the screen: each in its place beside the last, inside the row, its bar as high as its
    /// share of the biggest, and all bars on one foot.</summary>
    /// <param name="inset">from a column's top to where the tallest bar starts, in DIP.</param>
    /// <returns>where the bars stand.</returns>
    static int Bars(SettingsRig k, string row, string[] ids, int[] seconds, int inset)
    {
        k.See(row);
        Away(k);
        double s = k.Scale;
        var box = k.El(row).BoundingRectangle;
        var page = k.El("settings.page").BoundingRectangle;
        Assert.IsTrue(box.Left >= page.Left && box.Right <= page.Right, $"{row} at {box} runs out of the page {page}");
        var cols = ids.Select(i => k.El(i).BoundingRectangle).ToArray();
        for (int i = 0; i < cols.Length; i++)
        {
            Assert.IsTrue(cols[i].Width > 6 * s && cols[i].Left >= box.Left - 1 && cols[i].Right <= box.Right + 1 && cols[i].Top >= box.Top - 1 && cols[i].Bottom <= box.Bottom + 1, $"{ids[i]} at {cols[i]} is not inside its row {box}");
            if (i == 0) continue;
            Assert.IsTrue(cols[i].Left >= cols[i - 1].Right - 1, $"{ids[i]} at {cols[i]} lies on the one before it {cols[i - 1]}");
            Assert.IsTrue(Math.Abs(cols[i].Width - cols[i - 1].Width) <= 2 && cols[i].Top == cols[i - 1].Top, $"{ids[i]} at {cols[i]} is not as the one before it {cols[i - 1]}");
        }

        using var shot = FlaUI.Core.Capturing.Capture.Rectangle(box);
        var bmp = shot.Bitmap;
        Color At(Rectangle c, int y) => bmp.GetPixel(c.Left + c.Width / 2 - box.Left, Math.Clamp(y - box.Top, 0, bmp.Height - 1));
        int most = seconds.Max(), tall = Array.IndexOf(seconds, most), none = Array.IndexOf(seconds, 0);
        int mid = cols[tall].Top + (int)((inset + 42) * s), end = cols[tall].Top + (int)((inset + 84 + 2) * s);
        var ink = At(cols[tall], mid);
        Assert.IsFalse(Near(ink, At(cols[none], mid), 30), $"{row}: the biggest bar is {ink} where the empty column beside it is {At(cols[none], mid)}");
        int foot = 0;
        foreach (int i in Enumerable.Range(0, cols.Length).OrderByDescending(i => i == tall))
        {
            var lit = Enumerable.Range(cols[i].Top, end - cols[i].Top).Where(y => Near(At(cols[i], y), ink, 12)).ToArray();
            if (seconds[i] == 0) { Assert.AreEqual(0, lit.Length, $"{ids[i]} has no time and a bar of {lit.Length} px"); continue; }
            Assert.IsTrue(lit.Length > 0, $"{ids[i]} has {seconds[i]} s and no bar");
            double want = Math.Max(4, Math.Round(84.0 * seconds[i] / most)) * s;
            Assert.IsTrue(Math.Abs(lit.Length - want) <= 2 && lit[^1] - lit[0] + 1 == lit.Length, $"{ids[i]}: its bar is {lit.Length} px from {lit[0]} to {lit[^1]}, not {want:0.#}");
            if (i == tall) foot = lit[^1];
            Assert.IsTrue(Math.Abs(lit[^1] - foot) <= 1, $"{ids[i]}: its bar ends at {lit[^1]}, the biggest at {foot}");
        }
        return foot;
    }

    /// The day columns and the words under them. Returns how wide each day's short name is, and how big its time.
    static (int[] Names, Size[] Times) WeekIsDrawn(SettingsRig k, string picked)
    {
        var times = new List<Size>();
        int foot = Bars(k, Week, Days.Select(d => Col(d.Date)).ToArray(), Days.Select(d => d.Seconds).ToArray(), 6);
        var wide = new List<int>();
        string[] brief = ["Thu", "Fri", "Sat", "Sun", "Mon", "Tue", "Today"];
        for (int i = 0; i < Days.Length; i++)
        {
            var c = k.El(Col(Days[i].Date));
            var at = c.BoundingRectangle;
            var said = Texts(c);
            string time = Days[i].Says[(Days[i].Says.LastIndexOf(", ", StringComparison.Ordinal) + 2)..];
            CollectionAssert.AreEqual(new[] { brief[i], time }, said.Select(t => t.Text).ToArray(), $"{Days[i].Date}: under its column");
            foreach (var (text, t) in said)
                Assert.IsTrue(t.Width > 4 && t.Left >= at.Left && t.Right <= at.Right && t.Top > foot && t.Bottom <= at.Bottom, $"{Days[i].Date}: \"{text}\" at {t} is not in its column {at}, under the bars' foot {foot}");
            Assert.IsTrue(said[1].At.Top >= said[0].At.Bottom - 1, $"{Days[i].Date}: its two lines lie on each other: {said[0].At}, {said[1].At}");
            wide.Add(said[0].At.Width);
            times.Add(said[1].At.Size);
        }
        // the picked day is told apart by its ground too, not only by its heavier name
        using var shot = FlaUI.Core.Capturing.Capture.Rectangle(k.El(Week).BoundingRectangle);
        var box = k.El(Week).BoundingRectangle;
        Color Ground(string date) { var r = k.El(Col(date)).BoundingRectangle; return shot.Bitmap.GetPixel(r.Left + r.Width / 2 - box.Left, r.Top + (int)(3 * k.Scale) - box.Top); }
        var (on, off) = (Ground(picked), Ground(Days.First(d => d.Date != picked).Date));
        Assert.IsFalse(Near(on, off, 3), $"the picked day's ground is {on}, another's {off}");
        return (wide.ToArray(), times.ToArray());
    }

    /// The 24 hours and the four words under them. Returns how wide those are.
    static int[] HoursAreDrawn(SettingsRig k)
    {
        int foot = Bars(k, Hours, Enumerable.Range(0, 24).Select(h => "settings.col.screentime.hours." + h).ToArray(), ByHour, 0);
        var line = k.El(Hours);
        var said = Texts(line).OrderBy(t => t.At.Left).ToArray();
        CollectionAssert.AreEqual(new[] { "12 am", "6 am", "12 pm", "6 pm" }, said.Select(t => t.Text).ToArray(), "under the hours");
        for (int i = 0; i < said.Length; i++)
        {
            var (at, col) = (said[i].At, k.El("settings.col.screentime.hours." + i * 6).BoundingRectangle);
            Assert.IsTrue(at.Left >= col.Left - 1 && at.Left <= col.Left + 4 * k.Scale && at.Top > foot && at.Bottom <= line.BoundingRectangle.Bottom, $"\"{said[i].Text}\" at {at} does not start under its hour {col}");
            if (i > 0) Assert.IsTrue(at.Left > said[i - 1].At.Right, $"\"{said[i].Text}\" runs into the one before it");
        }
        return said.Select(t => t.At.Width).ToArray();
    }

    /// Picked: its column is marked, and its name and its apps are below.
    static void Shows(SettingsRig k, string date, string name, string time, params string[] apps)
    {
        k.Turns(Col(date), true, "the picked day");
        Assert.AreEqual(1, Days.Count(d => k.On(Col(d.Date))), "more than one day is marked");
        k.Is(() => k.Name("settings.group.screentime.day"), name, date + ": its name below");
        k.Is(() => k.Name("settings.value.screentime.day"), time, date + ": its time below");
        k.Is(() => string.Join(" ", k.Ids().Where(i => i.StartsWith("settings.item.screentime.day.apps.", StringComparison.Ordinal)).Select(i => i["settings.item.screentime.day.apps.".Length..])), string.Join(" ", apps), date + ": its apps below");
    }

    /// The top of the page, then the week with its apps.
    static void Pictures(SettingsRig k, string name)
    {
        k.See(Record);
        Away(k);
        Host.Screenshot($"screentime-{name}-1-top");
        int top = k.El("settings.group.screentime.today").BoundingRectangle.Top;
        k.See(Hours);
        k.See("settings.item.screentime.today.apps." + Editor);
        Away(k);
        if (k.El("settings.group.screentime.today").BoundingRectangle.Top != top) Host.Screenshot($"screentime-{name}-2-today");   // else it is the first one again
        k.See("settings.item.screentime.day.apps." + Player);
        k.See(Week);
        Away(k);
        Host.Screenshot($"screentime-{name}-3-week");
    }

    static string Focused() { try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception e) when (BarApp.Gone(e)) { return "(gone)"; } }

    // ---- the tests ---------------------------------------------------------------------------------------------------

    [TestMethod]
    public void The_hours_and_the_week_are_drawn_to_size_and_a_day_is_picked_with_mouse_and_keys()
    {
        using var o = new Open("dark", "dark", Full());
        var k = o.K;
        k.Turns(Record, true, "recording");
        k.Says("screentime.record", "Recording now: Made-up Editor");
        HoursAreDrawn(k);
        for (int h = 0; h < 24; h++) StringAssert.StartsWith(k.Name("settings.col.screentime.hours." + h), Hour(h) + ", ", $"hour {h} says");
        Assert.AreEqual("2 pm, 48 min", k.Name("settings.col.screentime.hours.14"));
        Assert.IsFalse(k.El("settings.col.screentime.hours.14").Patterns.Toggle.IsSupported, "an hour can be pressed, and does nothing");
        WeekIsDrawn(k, Today);
        foreach (var d in Days) Assert.AreEqual(d.Says, k.Name(Col(d.Date)));
        Shows(k, Today, "Today", "2 h", Editor, Player, "notes.exe");
        Assert.AreEqual("1 h 12 min", k.Name($"settings.value.screentime.day.apps.{Editor}"));

        k.Press(Col("2026-11-15"));
        Shows(k, "2026-11-15", "Sun 15 Nov", "10 h 32 min", Long, Player);
        k.Focused(Col("2026-11-15"), "a day that was clicked");
        WeekIsDrawn(k, "2026-11-15");
        Pictures(k, "dark");

        // the keyboard goes with the picked day, and stops at the ends
        k.Front();
        k.Press(Col("2026-11-15"));
        foreach (var (key, date, name, time, apps) in new[]
        {
            (VirtualKeyShort.LEFT, "2026-11-14", "Sat 14 Nov", "under a minute", new[] { Editor }), (VirtualKeyShort.RIGHT, "2026-11-15", "Sun 15 Nov", "10 h 32 min", new[] { Long, Player }),
            (VirtualKeyShort.HOME, "2026-11-12", "Thu 12 Nov", "0 min", []), (VirtualKeyShort.LEFT, "2026-11-12", "Thu 12 Nov", "0 min", []),
            (VirtualKeyShort.END, Today, "Today", "2 h", new[] { Editor, Player, "notes.exe" }), (VirtualKeyShort.RIGHT, Today, "Today", "2 h", new[] { Editor, Player, "notes.exe" }),
            (VirtualKeyShort.LEFT, "2026-11-17", "Yesterday", "1 h 30 min", new[] { Editor }),
        })
        {
            k.Key(key);
            k.Focused(Col(date), key.ToString());
            Shows(k, date, name, time, apps);
            if (apps.Length == 0) Assert.AreEqual("Nothing recorded that day", k.Name("settings.empty.screentime.day.apps"));
        }

        // one stop for the seven: on from it, back to it, and out at its other side
        const string week = "settings.col.screentime.week.";
        void Out(string way) => Assert.IsTrue(Host.Until(() => Focused() is { Length: > 0 } f && !f.StartsWith(week, StringComparison.Ordinal), 3000), $"{way}: the keyboard is still in the week, on {Focused()}");
        k.Key(VirtualKeyShort.TAB);
        Out("Tab");
        k.Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
        k.Focused(Col("2026-11-17"), "Shift+Tab, back to the week");
        k.Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
        Out("Shift+Tab");
        k.Key(VirtualKeyShort.TAB);
        k.Focused(Col("2026-11-17"), "Tab, into the week");
        Assert.AreEqual("", o.Asked, "looking at days asked for a change");
    }

    [TestMethod]
    public void It_is_drawn_the_same_in_light()
    {
        using var o = new Open("light", "light", Full());
        HoursAreDrawn(o.K);
        WeekIsDrawn(o.K, Today);
        Pictures(o.K, "light");
    }

    [TestMethod]
    public void It_invites_and_its_button_turns_it_on()
    {
        using var o = new Open("invite", "dark", Nothing(false));
        var k = o.K;
        const string on = "settings.row.screentime.turnon";
        k.Turns(Record, false, "before it is turned on");
        k.Says("screentime.record", "Nothing is recorded until you turn it on.");
        Assert.AreEqual("Screen time is off: Turn on screen time", k.Name(on));
        StringAssert.Contains(k.El(on).Properties.HelpText.ValueOrDefault ?? "", "It is kept only on this PC, for 30 days");
        Assert.IsNull(k.Try(Week), "a week of nothing is drawn");
        Assert.IsFalse(k.El("settings.row.screentime.clear").IsEnabled, "nothing can be cleared");
        k.See(on);
        Away(k);
        Host.Screenshot("screentime-invite-dark");
        k.Press(on);
        k.Turns(Record, true, "after Turn on screen time");
        Assert.IsTrue(Host.Until(() => k.Try(on) == null, 4000), "it still invites");
        o.Words("No screen time yet: it builds up as you use apps", "on, with nothing yet");
        Assert.AreEqual(Set + " {\"on\":true}", o.Asked);
    }

    [TestMethod]
    public void Turned_off_it_keeps_showing_what_it_has()
    {
        using var o = new Open("off", "light", Full());
        var k = o.K;
        k.Press(Record);
        k.Turns(Record, false, "the switch");
        k.Says("screentime.record", "Nothing is being recorded. The history below stays until you clear it.");
        Assert.AreEqual(Set + " {\"on\":false}", o.Asked);
        Away(k);
        Host.Screenshot("screentime-off-light");
        HoursAreDrawn(k);
        WeekIsDrawn(k, Today);
        Shows(k, Today, "Today", "2 h", Editor, Player, "notes.exe");
        Assert.IsTrue(k.El("settings.row.screentime.clear").IsEnabled, "what is kept can not be cleared");
    }

    [TestMethod]
    public void With_the_feature_off_it_says_where_its_switch_is()
    {
        using var o = new Open("featureoff", "dark", new() { ["ok"] = false, ["off"] = true, ["reason"] = "Power use and screen time is off in Mantle’s features" });
        o.Words("Power use and screen time is off in Mantle’s features", "the feature is off");
        o.Words("Its switch is in Mantle’s tray menu, under Features: Power use and screen time", "the feature is off");
        Assert.IsFalse(o.K.El(Record).IsEnabled, "the switch of a feature that is off can be pressed");
        Assert.IsNull(o.K.Try(Week), "a week is drawn");
        Away(o.K);
        Host.Screenshot("screentime-featureoff-dark");
    }

    [TestMethod]
    public void A_read_that_fails_says_why_and_Try_again_reads_it_anew()
    {
        JsonObject Failed() => new() { ["answer"] = new JsonObject { ["ok"] = false, ["reason"] = "the made-up history is in use" } };
        using var o = new Open("failed", "light", null, new() { [Get] = new JsonArray(Failed(), Failed(), new JsonObject { ["answer"] = Full() }) });
        var k = o.K;
        const string again = "settings.row.screentime.retry";
        Assert.AreEqual("Screen time could not be read: Try again", k.Name(again));
        k.Says("screentime.retry", "the made-up history is in use");
        Assert.IsFalse(k.El(Record).IsEnabled, "the switch can be pressed while nothing is known");
        Away(k);
        Host.Screenshot("screentime-failed-light");
        for (int i = 0; i < 3 && k.Try(again) != null; i++) { k.Press(again); Thread.Sleep(900); }
        Assert.IsTrue(Host.Until(() => k.Try(again) == null, 4000), "Try again is still there:\n" + k.Tail());
        k.El(Week);
        k.Turns(Record, true, "after it was read");
    }

    [TestMethod]
    public void Clear_asks_first_then_clears_and_says_how_much()
    {
        using var o = new Open("clear", "light", Full(), new() { [Clear] = new JsonObject { ["answer"] = new JsonObject { ["ok"] = true, ["cleared"] = 6 }, ["then"] = new JsonObject { [Get] = Nothing(true) } } });
        var k = o.K;
        const string clear = "settings.row.screentime.clear";
        Assert.AreEqual("Clear history: Clear history…", k.Name(clear));
        k.Press(clear);
        k.Is(() => k.Name(clear), "Clear history: Yes, clear it", "the first press asks");
        k.Says("screentime.clear", "Every day kept on this PC is deleted. This can’t be undone.");
        Assert.AreEqual("", o.Asked, "the first press already cleared");
        k.El(Week);
        Host.Screenshot("screentime-clear-light");
        k.Press(clear);
        k.Says("screentime.clear", "Cleared 6 days of screen time");
        Assert.AreEqual(Clear + " {}", o.Asked);
        Assert.IsTrue(Host.Until(() => k.Try(Week) == null && k.Try(Hours) == null, 5000), "what was cleared is still shown");
        o.Words("No screen time yet: it builds up as you use apps", "cleared");
        Away(k);
        Host.Screenshot("screentime-cleared-light");
    }

    [TestMethod]
    public void In_the_narrowest_window_nothing_is_cut_or_lies_on_another()
    {
        using var o = new Open("narrow", "dark", Full());
        var k = o.K;
        int[] hours = HoursAreDrawn(k);
        var week = WeekIsDrawn(k, Today);
        int line = week.Times[0].Height;                                   // "0 min"
        Assert.IsTrue(week.Times.All(t => t.Height == line), "a time takes more than a line in the normal window: " + string.Join(", ", week.Times));
        k.Size(400, 300);                                                  // it goes no smaller than its smallest
        Assert.IsTrue(Host.Until(() => Math.Abs(k.Bounds.Width - 760 * k.Scale) <= 4, 4000), $"the window is {k.Bounds} at {k.Scale}");
        Thread.Sleep(500);
        // words that are as wide as before are not cut
        CollectionAssert.AreEqual(hours, HoursAreDrawn(k), "the words under the hours are cut");
        var now = WeekIsDrawn(k, Today);
        CollectionAssert.AreEqual(week.Names, now.Names, "the names of the days are cut");
        for (int i = 0; i < Days.Length; i++)
        {
            // a time keeps its one line whole, or breaks once between words: then neither line is less than the longer half needs
            var (was, at) = (week.Times[i], now.Times[i]);
            bool one = at == was, two = Math.Abs(at.Height - 2 * line) <= 1 && at.Width < was.Width && at.Width >= was.Width * 0.45;
            Assert.IsTrue(one || two, $"{Days[i].Says}: its time is {at} here and {was} in the normal window, a line is {line} high");
        }
        k.Press(Col("2026-11-15"));
        Shows(k, "2026-11-15", "Sun 15 Nov", "10 h 32 min", Long, Player);
        foreach (var app in new[] { Long, Player })
        {
            var item = k.See("settings.item.screentime.day.apps." + app).BoundingRectangle;
            var time = k.El("settings.value.screentime.day.apps." + app).BoundingRectangle;
            Assert.IsTrue(time.Width > 10 && time.Left >= item.Left && time.Right <= item.Right + 1 && time.Top >= item.Top - 1 && time.Bottom <= item.Bottom + 1, $"{app}: its time at {time} is not in its line {item}");
        }
        Pictures(k, "narrow");
    }
}
