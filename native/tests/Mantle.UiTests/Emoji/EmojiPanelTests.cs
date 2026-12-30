using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Clipboard;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Emoji;

/// <summary>
/// The emoji panel (EmojiSurface; Electron's ui/emoji/*) on the production path: Win+. comes as a second start's
/// --test-chord, the panel opens over a made-up app's window and never takes its place in front, a click picks (a DRY RUN in
/// a test: nothing is typed anywhere), and the keys go to the search. In a test the helper watches no keys, so the key test
/// asks for the panel's own keyboard mode (MANTLE_TEST_EMOJI_KEYS=1), the one it falls back to when the watch fails.
/// <para>Contract: a top-level window titled "Mantle emoji"; ids emoji.q (Name "Search emoji: ..."), emoji.list,
/// emoji.cell.&lt;n&gt;, emoji.tab.&lt;id&gt; and emoji.cat.&lt;id&gt; (ItemStatus "selected"), emoji.tone, emoji.tone.&lt;n&gt;,
/// emoji.empty.t.</para>
/// </summary>
[TestClass]
public class EmojiPanelTests
{
    const string Title = "Mantle emoji";

    sealed class Rig : IDisposable
    {
        public required BarApp App;
        public required string Dir;
        public string Log => FrameProbe.Log(Dir);
        public void Has(string needle, string why, int ms = 5000) => Host.LogContains(() => Log, needle, why, ms);

        public static Rig Up(string profile, bool keys = false)
        {
            string dir = FrameProbe.NewDir(profile);
            var env = new Dictionary<string, string>();
            if (keys) env["MANTLE_TEST_EMOJI_KEYS"] = "1";
            var r = new Rig { Dir = dir, App = BarApp.Launch(profile, "dark", env: env, extra: new[] { "--bench-out=" + dir }) };
            r.Has("told the emoji feature the panel is ready", "the emoji surface never said it was ready", 15000);
            return r;
        }

        public IntPtr Shown() => Win32.WindowsOf(App.Proc.Id, Title).FirstOrDefault(FrameProbe.Showing);
        public void Chord(string c = "Win+.") => ClipboardSurfaceTests.Second(App, "--test-chord=" + c);

        public AutomationElement Open()
        {
            Chord();
            var h = Host.Until(() => Shown() is var x && x != IntPtr.Zero ? (object)x : null, 5000);
            Assert.IsNotNull(h, "no emoji panel in 5 s after Win+.");
            return Host.Uia.FromHandle((IntPtr)h!);
        }

        public void Gone(string why) => Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, 3000), why);
        public void Dispose() => App.Dispose();
    }

    static AutomationElement? Try(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));
    static AutomationElement El(AutomationElement w, string id) =>
        Host.Until(() => Try(w, id), 3000) ?? throw new AssertFailedException($"no {id} in the emoji panel");
    /// The element once it stands still: a place read while the panel or the row is still coming in is a click beside it.
    static AutomationElement Still(AutomationElement w, string id)
    {
        Rectangle last = default;
        return Host.Until(() =>
        {
            if (Try(w, id) is not { } e) return null;
            var now = e.BoundingRectangle;
            bool still = now.Width > 0 && now == last;
            last = now;
            if (!still) Thread.Sleep(80);
            return still ? e : null;
        }, 5000) ?? throw new AssertFailedException($"{id} never stood still in the emoji panel; last at {last}");
    }
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static void Click(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    [TestMethod]
    public void Win_period_opens_the_panel_a_click_picks_and_the_app_in_front_stays_in_front()
    {
        using var r = Rig.Up("uitest-emoji-pick");
        Assert.AreEqual(IntPtr.Zero, Win32.WindowsOf(r.App.Proc.Id, Title).FirstOrDefault(), "a window before the first Win+.");
        using var app = new Host.Fixture("Emoji target", 120, 160, Host.Fixture.Native);
        var at = Win32.MonitorRect(app.Hwnd);
        Click(Host.Uia.FromHandle(app.Hwnd));
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == app.Hwnd, 3000), "the made-up app did not come to the front");

        var w = r.Open();
        r.Has("open: cold, ", "no line for the first open");
        Assert.AreEqual(app.Hwnd, Win32.GetForegroundWindow(), "opening the panel took the keyboard from the app");
        Assert.AreEqual("selected", Status(El(w, "emoji.tab.emoji")), "the Emoji tab is not the one open");
        var box = w.BoundingRectangle;
        Assert.IsTrue(box.Left < at.Right && box.Right > at.Left && box.Top < at.Bottom && box.Bottom > at.Top, "the panel is off the display");

        // only what is in view has a cell
        int cells = El(w, "emoji.list").FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem)).Length;
        Assert.IsTrue(cells is > 20 and < 250, $"{cells} cells for a list of about two thousand");

        Click(El(w, "emoji.cell.3"));
        r.Has("pick: dry run by click", "a click on an emoji did not pick it");
        Thread.Sleep(200);
        Assert.AreEqual(app.Hwnd, Win32.GetForegroundWindow(), "the click took the keyboard from the app");
        Assert.AreNotEqual(IntPtr.Zero, r.Shown(), "a click closed the panel (it stays open for more)");
        Assert.AreEqual(1, Regex.Matches(r.Log, "pick: dry run").Count, "one click is one pick");
        Host.Screenshot("emoji-panel-dark");

        // a category and a tab are clicks too, and the app still has the keyboard
        Click(El(w, "emoji.tab.symbols"));
        Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.tab.symbols")) == "selected", 2000), "the Symbols tab did not open");
        Click(El(w, "emoji.tab.emoji"));
        Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.tab.emoji")) == "selected", 2000), "the Emoji tab did not come back");
        Assert.AreEqual(app.Hwnd, Win32.GetForegroundWindow(), "a tab took the keyboard from the app");

        // Win+; is the same chord: again closes it, and the next open is warm
        r.Chord("Win+;");
        r.Gone("Win+; did not close the open panel");
        r.Open();
        r.Has("open: warm, ", "the second open made the window again");
        Assert.IsFalse(r.App.Proc.HasExited, "the app exited during the test");
    }

    /// EMO-003, EMO-050: what the panel costs is written down, and two minutes after the close its window is gone, not only hidden.
    [TestMethod]
    public void The_panels_memory_is_measured_and_its_window_goes_two_minutes_after_the_close()
    {
        using var r = Rig.Up("uitest-emoji-idle");
        double Mb() { r.App.Proc.Refresh(); return r.App.Proc.PrivateMemorySize64 / 1048576.0; }
        double before = Mb();
        r.Open();
        Thread.Sleep(1500);
        double open = Mb();
        Assert.IsTrue(open > 0 && before > 0, "Windows did not say the memory");
        r.Chord();
        r.Gone("Win+. did not close the open panel");
        Thread.Sleep(60_000);
        Assert.AreNotEqual(0, Win32.WindowsOf(r.App.Proc.Id, Title, hidden: true).Count, "the window went after one minute, so the next open is a cold one");
        r.Has("its window is gone (2 min unused)", "the window was kept past two idle minutes", 75_000);
        Assert.IsTrue(Host.Until(() => Win32.WindowsOf(r.App.Proc.Id, Title, hidden: true).Count == 0, 5000), "the log says the window is gone, Windows still has it");
        Thread.Sleep(1500);
        Console.WriteLine($"EMOJIMEM private MB: {before:N1} before the first open, {open:N1} open, {Mb():N1} after its window went");
        Assert.IsFalse(r.App.Proc.HasExited, "the app exited during the test");
        r.Open();   // and it comes back
    }

    [TestMethod]
    public void The_skin_tone_is_chosen_from_its_row_and_said_on_its_button()
    {
        using var r = Rig.Up("uitest-emoji-tone");
        var w = r.Open();
        Click(Still(w, "emoji.tone"));
        Click(Still(w, "emoji.tone.3"));   // the row comes in one hand after the other
        Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.tone")) == "Medium", 3000), "the tone button does not say Medium: " + Status(El(w, "emoji.tone")));
    }

    static string Name(AutomationElement w, string id) => Try(w, id)?.Name ?? "(no " + id + ")";
    static void Says(AutomationElement w, string id, string what, string why) =>
        Assert.IsTrue(Host.Until(() => Name(w, id) == what, 3000), why + ": " + Name(w, id));

    /// EMO-016, 017, 026, 027, 031.
    [TestMethod]
    public void Tab_goes_round_the_tabs_and_the_search_takes_forty_letters()
    {
        using var r = Rig.Up("uitest-emoji-tabs", keys: true);
        var w = r.Open();
        r.Has("the panel has the keyboard itself", "the panel did not get the keyboard in its own-keyboard mode");
        void On(string tab)
        {
            Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.tab." + tab)) == "selected", 3000), "the tab " + tab + " did not open");
            Says(w, "emoji.q", "Search " + tab, "the search box asks for something else");
        }
        On("emoji");
        Says(w, "emoji.hint", "Enter types it and closes", "the hint, with the keyboard taken by the panel");
        foreach (var tab in new[] { "symbols", "kaomoji", "emoji" }) { Keyboard.Type(VirtualKeyShort.TAB); On(tab); }
        foreach (var tab in new[] { "kaomoji", "symbols", "emoji" })
        {
            Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            On(tab);
        }

        Keyboard.Type(VirtualKeyShort.SPACE);
        Keyboard.Type("cat");
        Says(w, "emoji.q", "Search emoji: cat", "a Space before the first letter counted");
        Keyboard.Type(VirtualKeyShort.DELETE);
        Says(w, "emoji.q", "Search emoji", "Delete did not clear the search");
        Keyboard.Type(new string('a', 43));
        Says(w, "emoji.q", "Search emoji: " + new string('a', 40), "not forty letters");
        Keyboard.Type(VirtualKeyShort.TAB);
        Says(w, "emoji.q", "Search symbols: " + new string('a', 40), "the search did not come along to the next tab");
    }

    /// EMO-004, 026, 030, 036, 037, 038, 043.
    [TestMethod]
    public void A_category_is_one_click_and_what_was_picked_leads_the_next_open()
    {
        using var r = Rig.Up("uitest-emoji-recent");
        var w = r.Open();
        Says(w, "emoji.hint", "Enter types it \u00B7 Shift+Enter types and closes", "the hint under the chosen emoji");
        Assert.IsTrue(El(w, "emoji.cell.0").Patterns.SelectionItem.Pattern.IsSelected.Value, "the first cell is not the chosen one");
        Click(Still(w, "emoji.cat.food"));
        Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.cat.food")) == "selected", 3000), "a click on Food & drink did not go there");

        Click(El(w, "emoji.tab.kaomoji"));
        Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.tab.kaomoji")) == "selected", 3000), "the Kaomoji tab did not open");
        for (int i = 0; i < 3; i++)
        {
            Click(Still(w, "emoji.cell." + i));
            int n = i + 1;
            Assert.IsTrue(Host.Until(() => Regex.Matches(r.Log, "pick: dry run by click").Count == n, 3000), $"click {n} did not pick");
        }
        r.Chord();
        r.Gone("Win+. did not close the open panel");

        w = r.Open();
        Assert.IsTrue(Host.Until(() => Status(El(w, "emoji.tab.emoji")) == "selected", 3000), "the next open is not on the Emoji tab");
        // the first three are all called "happy" on their own tab; among the picks a kaomoji goes by itself (EMO-036), so this is the third
        Says(w, "emoji.cell.0", "ヽ(・∀・)ﾉ", "the last pick does not come first");
        Assert.IsTrue(El(w, "emoji.cell.0").Patterns.SelectionItem.Pattern.IsSelected.Value, "the next open does not start on the first cell");
        // the pointer still rests where the third was clicked, now over some other emoji: only a move chooses
        var one = El(w, "emoji.cell.1").BoundingRectangle;
        Files.FilesRun.MoveTo(new Point(one.X + one.Width / 2, one.Y + one.Height / 2));
        Assert.IsTrue(Host.Until(() => El(w, "emoji.cell.1").Patterns.SelectionItem.Pattern.IsSelected.Value, 3000), "the pointer moved onto the second and did not choose it");
        foreach (var head in new[] { "Most recently used", "Used in " })
            Assert.IsTrue(w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Any(t => t.Name.StartsWith(head, StringComparison.Ordinal)), "no heading " + head);
    }

    [TestMethod]
    public void Typing_searches_the_arrows_choose_Enter_picks_and_Esc_closes()
    {
        using var r = Rig.Up("uitest-emoji-keys", keys: true);
        var w = r.Open();
        r.Has("the panel has the keyboard itself", "the panel did not get the keyboard in its own-keyboard mode");

        Keyboard.Type("rocket");
        Assert.IsTrue(Host.Until(() => El(w, "emoji.q").Name == "Search emoji: rocket", 3000), "the search says: " + El(w, "emoji.q").Name);
        Assert.IsTrue(Host.Until(() => El(w, "emoji.cell.0").Name.Contains("rocket", StringComparison.OrdinalIgnoreCase), 3000), "the first find is " + El(w, "emoji.cell.0").Name);
        Assert.IsTrue(El(w, "emoji.cell.0").Patterns.SelectionItem.Pattern.IsSelected.Value, "the first find is not the chosen one");
        Keyboard.Type(VirtualKeyShort.ENTER);
        r.Has("pick: dry run by key", "Enter did not pick the chosen emoji");

        // the slowest drawing of the run, as the panel measured it (the search itself has its own Core test)
        var ms = Regex.Matches(r.Log, @"drawn: ([0-9.]+) ms").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        Console.WriteLine("drawn, ms: " + string.Join(" ", ms));
        Assert.AreNotEqual(0, ms.Count, "no drawing was measured");

        for (int i = 0; i < 6; i++) Keyboard.Type(VirtualKeyShort.BACK);
        Assert.IsTrue(Host.Until(() => El(w, "emoji.q").Name == "Search emoji", 3000), "Backspace left: " + El(w, "emoji.q").Name);
        Keyboard.Type("zzqx");
        Assert.IsTrue(Host.Until(() => Try(w, "emoji.empty.t") is { } e && !e.IsOffscreen, 3000), "nothing says that nothing was found");
        Assert.IsFalse(r.Log.Contains("zzqx") || r.Log.Contains("rocket"), "what was searched for is in the log");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        r.Gone("Esc did not close the panel");
    }
}
