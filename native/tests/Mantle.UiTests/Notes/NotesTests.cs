using System.IO;
using System.Linq;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.Timer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Notes;

/// <summary>
/// The quick notes pad the way a person uses it (NOTE-*): opened and closed by the top bar's button and by Win+Alt+N, typed
/// in, its tabs, find over every note, Delete with Undo, and a save the disk refuses. Every note here is made up and lives
/// in the run's own temp folder (MANTLE_NOTES_DIR; ToolRig). A --test pad never takes the keyboard, so the text goes in
/// through UI Automation.
/// </summary>
[TestClass]
public class NotesTests
{
    const string Mark = "<!-- mantle:note -->";

    internal static AutomationElement OpenByButton(ToolRig rig)
    {
        rig.Press(rig.Bar, "topbar.tool.notes");
        return Opened(rig);
    }

    internal static AutomationElement Opened(ToolRig rig)
    {
        Assert.IsTrue(Host.Until(() => rig.Shown(ToolRig.PadTitle), 8000), "the pad did not open:\n" + rig.Tail());
        var pad = Host.Uia.FromHandle(rig.Window(ToolRig.PadTitle));
        rig.Find(pad, "notes.text");
        rig.NameIs(pad, "notes.status", s => s.Contains(" note", StringComparison.Ordinal) && !s.StartsWith("Opening", StringComparison.Ordinal), "the pad never had its notes");
        return pad;
    }

    internal static void Closed(ToolRig rig, string why) => Assert.IsTrue(Host.Until(() => !rig.Shown(ToolRig.PadTitle), 5000), why + ":\n" + rig.Tail());

    internal static AutomationElement[] Tabs(AutomationElement pad) => pad.FindAllDescendants(cf => cf.ByAutomationId("notes.tab"));
    internal static string[] TabNames(AutomationElement pad) => Tabs(pad).Select(t => t.Properties.Name.ValueOrDefault ?? "").ToArray();
    internal static string OpenTab(AutomationElement pad) => Tabs(pad).FirstOrDefault(t => t.Properties.ItemStatus.ValueOrDefault == "selected")?.Name ?? "(none)";
    internal static string Text(AutomationElement pad) => (ToolRig.Peek(pad, "notes.text")?.AsTextBox().Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
    static void Write(ToolRig rig, AutomationElement pad, string text) => rig.Find(pad, "notes.text").AsTextBox().Text = text;

    internal static void Saved(ToolRig rig, string words, string why)
    {
        string got = "";
        if (!Host.Until(() => (got = ToolRig.Read(rig.NotesFile)).Contains(words, StringComparison.Ordinal), 6000)) Assert.Fail($"{why}; notes.md holds:\n{got}\nApp log:\n{rig.Tail()}");
    }

    internal static void Seed(ToolRig rig, params string[] notes)
    {
        Directory.CreateDirectory(rig.NotesDir);
        File.WriteAllText(rig.NotesFile, string.Concat(notes.Select(n => Mark + "\n" + n + "\n")));
    }

    [TestMethod]
    public void The_button_and_the_shortcut_open_and_close_the_pad_and_typed_words_are_saved()
    {
        using var rig = ToolRig.Launch("notes-open");
        Assert.AreEqual(IntPtr.Zero, rig.Window(ToolRig.PadTitle), "the pad has a window before it was ever opened");
        var pad = OpenByButton(rig);
        Host.Screenshot("notes-empty");
        Write(rig, pad, "Paint the shed\nTwo coats");
        Saved(rig, "Two coats", "the typed words were not saved while the pad was open");
        rig.NameIs(pad, "notes.status", s => s.StartsWith("1 note · Saved ", StringComparison.Ordinal), "the foot does not say it saved");
        CollectionAssert.AreEqual(new[] { "Paint the shed" }, TabNames(pad), "the tab is not named by the note's first line");
        Host.Screenshot("notes-typed");

        // words typed right before closing are saved by the close
        Write(rig, pad, "Paint the shed\nThree coats");
        rig.Press(rig.Bar, "topbar.tool.notes");
        Closed(rig, "a second press on the notes button did not close the pad");
        Saved(rig, "Three coats", "the last words before the close were not saved");

        rig.Second("--test-chord=Win+Alt+N");
        pad = Opened(rig);
        Assert.AreEqual("Paint the shed\nThree coats", Text(pad), "the pad came back with other words");
        rig.Second("--test-chord=Win+Alt+N");
        Closed(rig, "Win+Alt+N did not close the pad");
    }

    [TestMethod]
    public void Tabs_switch_a_new_note_is_added_and_a_deleted_one_comes_back_with_Undo()
    {
        using var rig = ToolRig.Launch("notes-tabs", r => Seed(r, "Garden\nPlant the beans", "Kitchen\nBuy flour"));
        var pad = OpenByButton(rig);
        CollectionAssert.AreEqual(new[] { "Garden", "Kitchen" }, TabNames(pad));

        string other = OpenTab(pad) == "Garden" ? "Kitchen" : "Garden";
        Tabs(pad).First(t => t.Name == other).AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => OpenTab(pad) == other && Text(pad).StartsWith(other, StringComparison.Ordinal), 4000), $"a press on {other} left {OpenTab(pad)} open with \"{Text(pad)}\"");

        rig.Press(pad, "notes.new");
        Assert.IsTrue(Host.Until(() => Tabs(pad).Length == 3 && Text(pad) == "", 4000), "New note did not open an empty note: " + string.Join(" | ", TabNames(pad)));
        Write(rig, pad, "Workshop\nSharpen the saw");
        Saved(rig, "Sharpen the saw", "the new note was not saved");
        Host.Screenshot("notes-tabs");

        rig.Press(pad, "notes.delete");
        rig.NameIs(pad, "notes.status", s => s == "Note deleted", "the foot does not say the note was deleted");
        Assert.IsTrue(Host.Until(() => Tabs(pad).Length == 2, 3000), "the deleted note's tab is still there");
        Assert.IsTrue(Host.Until(() => ToolRig.Read(Path.Combine(rig.NotesDir, "deleted.md")).Contains("Sharpen the saw", StringComparison.Ordinal), 5000), "the deleted note's words were not kept in deleted.md");
        Host.Screenshot("notes-deleted");
        rig.Press(pad, "notes.undo");
        Assert.IsTrue(Host.Until(() => Tabs(pad).Length == 3 && Text(pad) == "Workshop\nSharpen the saw", 4000), "Undo did not bring the note back: " + string.Join(" | ", TabNames(pad)));
        Saved(rig, "Sharpen the saw", "the note Undo brought back is not in notes.md");
        foreach (var words in new[] { "Plant the beans", "Buy flour" }) StringAssert.Contains(ToolRig.Read(rig.NotesFile), words, "another note lost its words");
    }

    /// NOTE-032: a thin line stands at the end of the row that has more tabs out of sight, and only there.
    [TestMethod]
    public void Many_tabs_show_a_thin_line_on_the_side_that_has_more()
    {
        const string LeftOnly = "more tabs out of sight: left yes, right no", RightOnly = "more tabs out of sight: left no, right yes";
        using var rig = ToolRig.Launch("notes-many", r => Seed(r, Enumerable.Range(1, 9).Select(i => $"Garden plan {i}\nBed {i}").ToArray()));
        var pad = OpenByButton(rig);
        Assert.AreEqual(9, Tabs(pad).Length, "not nine tabs: " + string.Join(" | ", TabNames(pad)));
        string Newest() => rig.Log.Split('\n').LastOrDefault(l => l.Contains("more tabs out of sight:", StringComparison.Ordinal))?.TrimEnd('\r') ?? "(no line)";
        void At(int tab, string want, string why)
        {
            Tabs(pad)[tab].AsButton().Invoke();
            Assert.IsTrue(Host.Until(() => Newest().EndsWith(want, StringComparison.Ordinal), 4000), $"{why}: {Newest()}\n{rig.Tail()}");
        }
        At(8, LeftOnly, "with the last tab in view the line is not on the left alone");
        Host.Screenshot("notes-more-left");
        At(0, RightOnly, "with the first tab in view the line is not on the right alone");
        Host.Screenshot("notes-more-right");
    }

    [TestMethod]
    public void Find_counts_over_every_note_and_steps_from_match_to_match()
    {
        using var rig = ToolRig.Launch("notes-find", r => Seed(r, "Garden\nbeans and more beans", "Kitchen\nbeans", "Workshop\nSharpen the saw"));
        var pad = OpenByButton(rig);
        rig.Press(pad, "notes.find");
        rig.Find(pad, "notes.find.field").AsTextBox().Text = "beans";
        rig.NameIs(pad, "notes.find.count", s => s == "3 in 2 notes", "the matches are not counted over every note");
        Host.Screenshot("notes-find");
        var at = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            string before = ToolRig.Peek(pad, "notes.find.count")!.Name;
            rig.Press(pad, "notes.find.next");
            Assert.IsTrue(Host.Until(() => ToolRig.Peek(pad, "notes.find.count")!.Name != before, 3000), "Next did not step from " + before);
            at.Add(ToolRig.Peek(pad, "notes.find.count")!.Name);
        }
        CollectionAssert.AreEquivalent(new[] { "1 of 3", "2 of 3", "3 of 3" }, at, "three presses on Next do not go through the three matches: " + string.Join(" | ", at));
        rig.Find(pad, "notes.find.field").AsTextBox().Text = "zebra";
        Assert.IsTrue(Host.Until(() => !rig.Find(pad, "notes.find.next").IsEnabled, 3000), "Next can be pressed with no match");
        rig.Press(pad, "notes.find.close");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(pad, "notes.find.field") == null, 3000), "the find row stayed after its close button");
    }

    [TestMethod]
    public void A_save_the_disk_refuses_is_said_in_the_foot_and_the_words_stay_until_it_works()
    {
        // a file where the run's notes folder should be: nothing can be saved until it is gone
        using var rig = ToolRig.Launch("notes-refused", r => File.WriteAllText(r.NotesDir, "in the way"));
        rig.Press(rig.Bar, "topbar.tool.notes");
        Assert.IsTrue(Host.Until(() => rig.Shown(ToolRig.PadTitle), 8000), "the pad did not open:\n" + rig.Tail());
        var pad = Host.Uia.FromHandle(rig.Window(ToolRig.PadTitle));
        rig.Find(pad, "notes.text");
        Thread.Sleep(500);   // the pad's first copy of the notes
        Write(rig, pad, "Keep these words");
        rig.NameIs(pad, "notes.status", s => s.StartsWith("Not saved: ", StringComparison.Ordinal) && s.Contains("in the way", StringComparison.Ordinal), "a refused save is not said in the foot", 10000);
        // a refused save is tried again by itself (every 5 s, and at the next key): "Try again" is only for notes that could
        // not be OPENED, and what it does is read the file, so it must not stand here beside words that are not saved
        Assert.IsNull(ToolRig.Peek(pad, "notes.retry"), "Try again (which reads the file) is offered for a refused save");
        rig.Find(pad, "notes.delete");   // the foot keeps its usual button
        Assert.AreEqual("Keep these words", Text(pad), "the words left the pad after a refused save");
        int warn = Warmth(rig, pad);
        Host.Screenshot("notes-not-saved");

        File.Delete(rig.NotesDir);
        Saved(rig, "Keep these words", "the words were not saved once the folder was free");
        rig.NameIs(pad, "notes.status", s => s.StartsWith("1 note · Saved ", StringComparison.Ordinal), "the foot still says not saved");
        Assert.AreEqual("Keep these words", Text(pad), "the words left the pad after the save worked");
        // NOTE-051: the refused save's line is drawn in the warning ink (red well over blue), the saved line in the quiet one
        int quiet = Warmth(rig, pad);
        Assert.IsTrue(warn - quiet >= 30, $"the refused save's line is not in a warning colour: red over blue is {warn} there and {quiet} once saved");
    }

    // ---- how it is drawn: measured on the screen ----

    static (byte[] Px, int W, int H) Grab(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        Assert.IsTrue(r.Width > 8 && r.Height > 8, "there is nothing to measure: " + r);
        return (Win32.Grab(r.Left, r.Top, r.Width, r.Height), r.Width, r.Height);
    }

    static int Lum(byte[] px, int i) => (114 * px[i] + 587 * px[i + 1] + 299 * px[i + 2]) / 1000;

    /// The pixel of a line of text that stands out most from the ground beside it: how far, and how much redder than blue it is.
    static (int Contrast, int Warm) Ink(AutomationElement e)
    {
        var (px, w, h) = Grab(e);
        int ground = Lum(px, (h / 2 * w + 2) * 4), most = -1, warm = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            int d = Math.Abs(Lum(px, i) - ground);
            if (d > most) { most = d; warm = px[i + 2] - px[i]; }
        }
        return (most, warm);
    }

    static int Warmth(ToolRig rig, AutomationElement pad) => Ink(rig.Find(pad, "notes.status")).Warm;

    /// The ground of a tab, left of its words.
    static int Ground(AutomationElement tab)
    {
        var (px, w, h) = Grab(tab);
        int x = Math.Max(4, h / 4);
        return (Lum(px, (h / 2 * w + x) * 4) + Lum(px, ((h / 2 + 1) * w + x) * 4)) / 2;
    }

    /// NOTE-033 and NOTE-085: which tab is open is seen from its fill, wide letters do not make a wide tab, and while a query
    /// is set the tabs of notes without a match step back.
    [TestMethod]
    public void The_open_tab_is_filled_a_tab_is_held_narrow_and_tabs_without_a_match_step_back()
    {
        using var rig = ToolRig.Launch("notes-look", r => Seed(r, "Den\nbeans", new string('W', 18) + "\nplums", "Shed\nbeans"));
        var pad = OpenByButton(rig);
        void Open(int tab, int other)
        {
            Tabs(pad)[tab].AsButton().Invoke();
            string said = "";
            Assert.IsTrue(Host.Until(() =>
            {
                int on = Ground(Tabs(pad)[tab]), off = Ground(Tabs(pad)[other]);
                said = $"its ground is {on}, the other's {off}";
                return off - on >= 8;                                       // the run's theme is light: the fill is darker
            }, 4000), $"tab {tab} is open and not filled: {said}");
        }
        Open(2, 0);
        Open(0, 2);
        Host.Screenshot("notes-open-tab");

        double scale = Win32.GetDpiForWindow(rig.Window(ToolRig.PadTitle)) / 96.0;
        int wide = Tabs(pad)[1].BoundingRectangle.Width;
        Assert.IsTrue(wide <= 150 * scale + 2, $"eighteen wide letters make a tab of {wide} px, more than 150 at scale {scale}");

        int plums = Ink(Tabs(pad)[1]).Contrast, beans = Ink(Tabs(pad)[2]).Contrast;
        Assert.IsTrue(plums >= 60 && beans >= 60, $"the tabs' words can hardly be read before a query: {plums} and {beans}");
        rig.Press(pad, "notes.find");
        rig.Find(pad, "notes.find.field").AsTextBox().Text = "beans";
        rig.NameIs(pad, "notes.find.count", s => s == "2 in 2 notes", "the matches are not counted");
        int p = 0, b = 0;
        Assert.IsTrue(Host.Until(() => (p = Ink(Tabs(pad)[1]).Contrast) <= plums * 0.65, 3000), $"the tab without a match did not step back: {plums} before, {p} now");
        Assert.IsTrue((b = Ink(Tabs(pad)[2]).Contrast) >= beans * 0.85, $"a tab with a match stepped back too: {beans} before, {b} now");
        Host.Screenshot("notes-find-dim");
        rig.Press(pad, "notes.find.close");
        Assert.IsTrue(Host.Until(() => (p = Ink(Tabs(pad)[1]).Contrast) >= plums * 0.85, 3000), $"the tab stayed dim after find was closed: {plums} before, {p} now");
    }

    /// NOTE-022: Windows can close the pad's window while the pad is closed (an open pad takes the close as its own, NotesKeysTests).
    [TestMethod]
    public void A_pad_window_that_was_closed_from_outside_is_made_again_on_the_next_open_with_its_words()
    {
        using var rig = ToolRig.Launch("notes-remade", r => Seed(r, "Garden\nPlant the beans"));
        OpenByButton(rig);
        IntPtr first = rig.Window(ToolRig.PadTitle);
        rig.Press(rig.Bar, "topbar.tool.notes");
        Closed(rig, "a second press on the notes button did not close the pad");
        Win32.PostMessageW(first, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        Assert.IsTrue(Host.Until(() => rig.Window(ToolRig.PadTitle) == IntPtr.Zero, 5000), "the hidden pad's window is still there after it was told to close:\n" + rig.Tail());
        rig.Says("the pad's window was closed from outside; it is made again on the next open", "the log does not say the window went");
        Assert.IsFalse(rig.Proc.HasExited, "Mantle ended with the pad's window");

        var pad = OpenByButton(rig);
        Assert.AreEqual("Garden\nPlant the beans", Text(pad), "the new window has other words");
        Write(rig, pad, "Garden\nPlant the peas");
        Saved(rig, "Plant the peas", "words typed in the new window were not saved");
    }
}
