using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.Core.Features.Notes;
using Mantle.Core.Features.TopBar;
using Mantle.UiTests.QuickSettings;
using Mantle.UiTests.Timer;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Mantle.UiTests.Notes.NotesTests;

namespace Mantle.UiTests.Notes;

/// <summary>
/// The quick notes pad with the keyboard really in it (NOTE-*): where the keyboard goes when the pad opens, closes, finds,
/// changes notes and deletes. MANTLE_TEST_NOTES_KEYS lets this run's own pad take the keyboard as the live one does; the
/// native fixture is the app the user came from. Every note is made up and lives in the run's own temp folder (ToolRig).
/// The last two tests leave the switch off: what a --test pad looks like and that it takes nothing.
/// </summary>
[TestClass]
public class NotesKeysTests
{
    static readonly Dictionary<string, string> TakesKeys = new() { ["MANTLE_TEST_NOTES_KEYS"] = "1" };

    [TestCleanup]
    public void Cleanup() => Host.KillAll();

    // ---- the keyboard ----

    static string FocusId()
    {
        try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; }
        catch (Exception e) when (e is COMException or TimeoutException) { return ""; }   // the focus moved while it was read
    }

    static string FocusName()
    {
        try { return Host.Uia.FocusedElement()?.Properties.Name.ValueOrDefault ?? ""; }
        catch (Exception e) when (e is COMException or TimeoutException) { return ""; }
    }

    /// What the control itself answers, in a pad that is in front: UIA's "focused element" can come back empty while the caret
    /// is where it should be.
    static bool Own(ToolRig rig, string id)
    {
        IntPtr h = rig.Window(ToolRig.PadTitle);
        if (h == IntPtr.Zero || Win32.GetForegroundWindow() != h) return false;
        try { return ToolRig.Peek(Host.Uia.FromHandle(h), id)?.Properties.HasKeyboardFocus.ValueOrDefault == true; }
        catch (Exception e) when (e is COMException or TimeoutException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThread { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public Win32.RECT CaretRect; }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThread info);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// The class of the window that has the keyboard, in the thread of the window in front.
    static string KeyboardWindow()
    {
        IntPtr front = Win32.GetForegroundWindow();
        if (front == IntPtr.Zero) return "no window in front";
        var g = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        if (!GetGUIThreadInfo(GetWindowThreadProcessId(front, out _), ref g)) return $"not told by {Win32.ClassOf(front)}";
        return g.Focus == IntPtr.Zero ? $"none in {Win32.ClassOf(front)}" : Win32.ClassOf(g.Focus);
    }

    static void Has(ToolRig rig, string id, string why)
    {
        if (Host.Until(() => FocusId() == id || Own(rig, id), 3000)) return;
        Assert.Fail($"{why}: the keyboard is on \"{FocusId()}\", not {id}, which itself says {(Own(rig, id) ? "it has it" : "it has it not")}; the window with the keyboard: {KeyboardWindow()}\n{rig.Tail()}");
    }

    /// One key press with its Ctrl, Shift or Alt, and a moment for the app to hear it.
    static void Chord(params VirtualKeyShort[] keys) { Keyboard.TypeSimultaneously(keys); Thread.Sleep(80); }

    /// Letters go where the keyboard is, so each case first checks that this is where it should be.
    static void TypeIn(ToolRig rig, AutomationElement pad, string words, Func<string, bool> ok, string why)
    {
        Has(rig, "notes.text", why);
        Keyboard.Type(words);
        Assert.IsTrue(Host.Until(() => ok(Text(pad)), 3000), $"{why}: after typing \"{words}\" the note holds \"{Text(pad)}\"");
    }

    static AutomationElement OpenByChord(ToolRig rig, ForegroundGuard guard)
    {
        rig.Second("--test-chord=Win+Alt+N");
        return InFront(rig, guard, "Win+Alt+N");
    }

    static AutomationElement OpenByClick(ToolRig rig, ForegroundGuard guard)
    {
        QsClick.Press(rig.Find(rig.Bar, "topbar.tool.notes"), "the notes button");
        return InFront(rig, guard, "the notes button");
    }

    static AutomationElement InFront(ToolRig rig, ForegroundGuard guard, string how)
    {
        var pad = Opened(rig);
        guard.Require(Host.Until(() => Win32.GetForegroundWindow() == rig.Window(ToolRig.PadTitle), 3000), $"the pad opened by {how} did not take the keyboard:\n{rig.Tail()}");
        Has(rig, "notes.text", $"the pad opened by {how} has no caret in its text");
        return pad;
    }

    static void BackIn(Host.Fixture app, ForegroundGuard guard, VirtualKeyShort key, string why)
    {
        guard.Require(Host.Until(() => Win32.GetForegroundWindow() == app.Hwnd, 3000), why + ": the app the pad was opened from is not in front");
        int before = app.Keys.Count(k => k == (int)key);
        Chord(key);
        guard.Require(Host.Until(() => app.Keys.Count(k => k == (int)key) > before, 3000), why + ": the next key did not reach the app");
    }

    // ---- 1. there and back ----

    [TestMethod]
    public void The_pad_takes_the_keyboard_and_gives_it_back_to_the_app_it_came_from()
    {
        // no made-up app here: the button hands the pad the window the top bar sees in use, and that must be the real one
        using var rig = ToolRig.Launch("notes-keys-round", r => Seed(r, "Garden\nPlant the beans"), new(TakesKeys) { ["MANTLE_TEST_TOPBAR"] = "" });
        using var app = new Host.Fixture("Notes keys app", 40, 260, Host.Fixture.Native);
        using var guard = new ForegroundGuard("notes-keys-round", rig.Proc.Id, app.Proc.Id);
        guard.Front(app.Hwnd, "the app to come back to is not in front");

        var pad = OpenByChord(rig, guard);
        TypeIn(rig, pad, " soon", t => t == "Garden\nPlant the beans soon", "opened by the shortcut");
        Chord(VirtualKeyShort.ESCAPE);
        Closed(rig, "Esc did not close the pad");
        BackIn(app, guard, VirtualKeyShort.KEY_K, "after Esc, opened by the shortcut");
        Saved(rig, "Plant the beans soon", "the words typed before Esc were not saved");

        OpenByClick(rig, guard);
        Chord(VirtualKeyShort.ESCAPE);
        Closed(rig, "Esc did not close the pad the button opened");
        BackIn(app, guard, VirtualKeyShort.KEY_L, "after Esc, opened by the button");

        // Alt+F4 is a close like Esc; the window is kept, so the next open works and Mantle runs on
        pad = OpenByChord(rig, guard);
        IntPtr window = rig.Window(ToolRig.PadTitle);
        Chord(VirtualKeyShort.ALT, VirtualKeyShort.F4);
        Closed(rig, "Alt+F4 did not close the pad");
        guard.Require(Host.Until(() => Win32.GetForegroundWindow() == app.Hwnd, 3000), "after Alt+F4 the app is not in front");
        Assert.IsFalse(rig.Proc.HasExited, "Alt+F4 in the pad ended Mantle");
        OpenByChord(rig, guard);
        Assert.AreEqual(window, rig.Window(ToolRig.PadTitle), "Alt+F4 destroyed the pad's window");

        // a click elsewhere closes it too, and the clicked app keeps the keyboard
        Assert.IsTrue(FrameProbe.GetWindowRect(app.Hwnd, out var r), "the app's window has no place");
        ZOrder.Click((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
        Closed(rig, "a click in another window did not close the pad");
        BackIn(app, guard, VirtualKeyShort.KEY_M, "after a click in the app");
    }

    // ---- find ----

    static string Picked(AutomationElement pad) => string.Concat(ToolRig.Peek(pad, "notes.text")!.Patterns.Text.Pattern.GetSelection().Select(x => x.GetText(100)));

    static int At(AutomationElement pad) => Regex.Match(ToolRig.Peek(pad, "notes.find.count")?.Name ?? "", @"^(\d+) of 4$") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

    [TestMethod]
    public void Find_steps_with_its_keys_marks_the_match_and_hands_the_caret_back()
    {
        string filler(int n) => string.Join("\n", Enumerable.Range(1, n).Select(i => "row " + i));
        using var rig = ToolRig.Launch("notes-keys-find", r => Seed(r, "Garden\n" + filler(60) + "\nthe Lantern stands here\n" + filler(60), "Kitchen\na lantern and a lantern", "Workshop\nlantern oil"), TakesKeys);
        using var app = new Host.Fixture("Notes find app", 40, 260, Host.Fixture.Native);
        using var guard = new ForegroundGuard("notes-keys-find", rig.Proc.Id, app.Proc.Id);
        guard.Front(app.Hwnd, "the app to come back to is not in front");
        var pad = OpenByChord(rig, guard);

        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_F);
        Has(rig, "notes.find.field", "Ctrl+F did not put the keyboard in the find box");
        Keyboard.Type("lantern");
        rig.NameIs(pad, "notes.find.count", s => s == "4 in 3 notes", "the matches are not counted over every note");

        void Step(VirtualKeyShort[] keys, int by, string why)
        {
            int from = At(pad);
            Chord(keys);
            int want = from == 0 ? 0 : (from - 1 + by + 4) % 4 + 1;
            Assert.IsTrue(Host.Until(() => At(pad) is var now && now != 0 && (want == 0 || now == want), 3000), $"{why}: from {from} of 4 to \"{ToolRig.Peek(pad, "notes.find.count")?.Name}\"");
            Assert.IsTrue(Host.Until(() => string.Equals(Picked(pad), "lantern", StringComparison.OrdinalIgnoreCase), 3000), $"{why}: match {At(pad)} is not the text's selection, \"{Picked(pad)}\" is");
            Has(rig, "notes.find.field", why + " took the keyboard out of the find box");
        }
        Step([VirtualKeyShort.ENTER], 1, "the first Enter");
        for (int i = 0; i < 4; i++) Step([VirtualKeyShort.ENTER], 1, "Enter");               // all the way round
        Step([VirtualKeyShort.SHIFT, VirtualKeyShort.ENTER], -1, "Shift+Enter");
        Step([VirtualKeyShort.F3], 1, "F3");
        for (int i = 0; i < 4 && At(pad) != 1; i++) Step([VirtualKeyShort.SHIFT, VirtualKeyShort.F3], -1, "Shift+F3");
        Assert.AreEqual(1, At(pad), "Shift+F3 never came to the first match");
        Assert.AreEqual("Garden", OpenTab(pad), "the first match's note did not open");

        // the match in the middle of the long note stands about a third of the way down
        double share = -1;
        bool third = Host.Until(() =>
        {
            var box = ToolRig.Peek(pad, "notes.text")!;
            var spot = box.Patterns.Text.Pattern.GetSelection().SelectMany(x => x.GetBoundingRectangles()).FirstOrDefault();
            var all = box.BoundingRectangle;
            share = spot.Height > 0 ? (spot.Top - all.Top) / (double)all.Height : -1;
            return share is > 0.2 and < 0.5;
        }, 3000);
        Host.Screenshot("notes-keys-find");
        Assert.IsTrue(third, $"the match is not about a third of the way down the text: {share:0.00}");

        // what is typed now still belongs to the find box, not to the note
        string note = Text(pad);
        Keyboard.Type(" stands");
        rig.NameIs(pad, "notes.find.count", s => s.StartsWith("1 ", StringComparison.Ordinal), "the find box did not go on taking letters");
        Assert.AreEqual(note, Text(pad), "letters for the find box landed in the note");

        // the magnifier closes find; Esc closes find first and the pad only at the second press
        QsClick.Press(rig.Find(pad, "notes.find"), "the magnifier");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(pad, "notes.find.field") == null, 3000), "the magnifier did not close the find row");
        Has(rig, "notes.text", "the magnifier closed find");
        QsClick.Press(rig.Find(pad, "notes.find"), "the magnifier");
        Has(rig, "notes.find.field", "the magnifier did not open find with the keyboard in it");
        Chord(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(pad, "notes.find.field") == null, 3000), "Esc did not close the find row");
        Assert.IsTrue(rig.Shown(ToolRig.PadTitle), "Esc in find closed the pad too");
        Has(rig, "notes.text", "Esc closed find");

        // Ctrl+N from the find box: a blank note right after the open one, the caret in it
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_F);
        Has(rig, "notes.find.field", "the second Ctrl+F");
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_N);
        Assert.IsTrue(Host.Until(() => Tabs(pad).Length == 4 && Text(pad) == "", 4000), "Ctrl+N did not open a blank note: " + string.Join(" | ", TabNames(pad)));
        TypeIn(rig, pad, "Shed", t => t == "Shed", "Ctrl+N from find");
        Assert.IsTrue(Host.Until(() => TabNames(pad).SequenceEqual(new[] { "Garden", "Shed", "Kitchen", "Workshop" }), 3000), "the new note is not right after the open one: " + string.Join(" | ", TabNames(pad)));

        if (ToolRig.Peek(pad, "notes.find.field") != null) Chord(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(pad, "notes.find.field") == null, 3000), "Esc in the text did not close the find row first");
        Assert.IsTrue(rig.Shown(ToolRig.PadTitle), "the first Esc closed the pad");
        Chord(VirtualKeyShort.ESCAPE);
        Closed(rig, "the second Esc did not close the pad");
        guard.Require(Host.Until(() => Win32.GetForegroundWindow() == app.Hwnd, 3000), "after the second Esc the app is not in front");
    }

    // ---- 2. tabs and caret ----

    [TestMethod]
    public void The_tabs_are_one_stop_walked_with_the_arrows_and_each_note_keeps_its_caret()
    {
        using var rig = ToolRig.Launch("notes-keys-tabs", r => Seed(r, "Garden\nbeans", "Kitchen\nflour", "Workshop\nsaw"), TakesKeys);
        using var app = new Host.Fixture("Notes tabs app", 40, 260, Host.Fixture.Native);
        using var guard = new ForegroundGuard("notes-keys-tabs", rig.Proc.Id, app.Proc.Id);
        guard.Front(app.Hwnd, "the app the pad opens over is not in front");
        var pad = OpenByChord(rig, guard);
        string[] names = TabNames(pad);
        CollectionAssert.AreEqual(new[] { "Garden", "Kitchen", "Workshop" }, names);

        void ToTabs()
        {
            for (int i = 0; i < 4 && FocusId() != "notes.tab"; i++) Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            Has(rig, "notes.tab", "Shift+Tab from the text never came to the tabs");
            Assert.AreEqual(OpenTab(pad), FocusName(), "Tab reaches a tab that is not the open note's");
        }
        void On(string name, string why)
        {
            Assert.IsTrue(Host.Until(() => OpenTab(pad) == name && Text(pad).StartsWith(name, StringComparison.Ordinal), 3000), $"{why} opened {OpenTab(pad)}, not {name}");
            Assert.IsTrue(Host.Until(() => FocusId() == "notes.tab" && FocusName() == name, 3000), $"{why}: the keyboard is on {FocusId()} \"{FocusName()}\", not on the tab {name}");
        }

        ToTabs();
        Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
        Assert.IsTrue(Host.Until(() => FocusId() != "notes.tab", 2000), "the tabs are more than one stop: one more Shift+Tab stays on them");
        Chord(VirtualKeyShort.TAB);
        Has(rig, "notes.tab", "Tab did not come back to the tabs");

        Chord(VirtualKeyShort.HOME); On("Garden", "Home");
        Chord(VirtualKeyShort.LEFT); On("Workshop", "Left on the first tab");
        Chord(VirtualKeyShort.RIGHT); On("Garden", "Right on the last tab");
        Chord(VirtualKeyShort.RIGHT); On("Kitchen", "Right");
        Chord(VirtualKeyShort.END); On("Workshop", "End");

        foreach (var key in new[] { VirtualKeyShort.ENTER, VirtualKeyShort.SPACE, VirtualKeyShort.DOWN })
        {
            ToTabs();
            Chord(key);
            Has(rig, "notes.text", key + " on a tab");
            Assert.AreEqual("Workshop\nsaw", Text(pad), key + " on a tab changed the note");
        }

        void Turn(bool back, string name)
        {
            if (back) Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.TAB); else Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.TAB);
            Assert.IsTrue(Host.Until(() => OpenTab(pad) == name && Text(pad).StartsWith(name, StringComparison.Ordinal), 3000), $"Ctrl+{(back ? "Shift+" : "")}Tab opened {OpenTab(pad)}, not {name}");
            Has(rig, "notes.text", "Ctrl+Tab");
        }
        Turn(false, "Garden"); Turn(true, "Workshop"); Turn(false, "Garden");

        // the caret of each note is its own: Garden's is put after its first two letters, Kitchen's was never moved from its end
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
        Chord(VirtualKeyShort.RIGHT); Chord(VirtualKeyShort.RIGHT);
        Turn(false, "Kitchen");
        TypeIn(rig, pad, "s", t => t == "Kitchen\nflours", "a note whose caret was never moved");
        Turn(true, "Garden");
        TypeIn(rig, pad, "z", t => t == "Gazrden\nbeans", "a note that was left with its caret in the middle");
        Saved(rig, "Gazrden", "the typed letter was not saved");
    }

    [TestMethod]
    public void A_click_on_a_tab_keeps_the_caret_in_the_text_and_a_double_click_deletes_one_note()
    {
        using var rig = ToolRig.Launch("notes-keys-click", r => Seed(r, "Garden\nbeans", "Kitchen\nflour", "Workshop\nsaw"), TakesKeys);
        using var app = new Host.Fixture("Notes click app", 40, 260, Host.Fixture.Native);
        using var guard = new ForegroundGuard("notes-keys-click", rig.Proc.Id, app.Proc.Id);
        guard.Front(app.Hwnd, "the app the pad opens over is not in front");
        var pad = OpenByChord(rig, guard);

        string other = OpenTab(pad) == "Kitchen" ? "Garden" : "Kitchen";
        QsClick.Press(Tabs(pad).First(t => t.Name == other), "another tab");
        Assert.IsTrue(Host.Until(() => OpenTab(pad) == other && Text(pad).StartsWith(other, StringComparison.Ordinal), 3000), $"a click on {other} left {OpenTab(pad)} open");
        TypeIn(rig, pad, "s", t => t.EndsWith("s", StringComparison.Ordinal) && t.StartsWith(other, StringComparison.Ordinal), "a click on another tab");
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_F);
        Has(rig, "notes.find.field", "Ctrl+F");
        QsClick.Press(Tabs(pad).First(t => t.Name == other), "the open tab");
        Has(rig, "notes.text", "a click on the open tab with the keyboard in the find box");
        Assert.AreEqual(other, OpenTab(pad), "a click on the open tab opened another");

        var at = rig.Find(pad, "notes.delete").BoundingRectangle;
        int x = at.Left + at.Width / 2, y = at.Top + at.Height / 2;
        QsClick.Press(rig.Find(pad, "notes.delete"), "Delete");
        ZOrder.Click(x, y);                                                   // the second click of a double click, at the same place
        rig.NameIs(pad, "notes.status", s => s == NotesPadLook.Deleted, "the foot does not say the note was deleted");
        Assert.IsTrue(Host.Until(() => Tabs(pad).Length == 2, 3000), "a double click on Delete did not leave two notes: " + string.Join(" | ", TabNames(pad)));
        Assert.IsFalse(Host.Until(() => Tabs(pad).Length != 2, 900), "the second click of the double click deleted or brought back a note: " + string.Join(" | ", TabNames(pad)));
        CollectionAssert.DoesNotContain(TabNames(pad), other, "another note than the open one was deleted");

        QsClick.Press(rig.Find(pad, "notes.undo"), "Undo");
        Assert.IsTrue(Host.Until(() => Tabs(pad).Length == 3 && OpenTab(pad) == other, 3000), "a click on Undo a second later did not bring the note back: " + string.Join(" | ", TabNames(pad)));
        rig.Press(pad, "notes.delete");
        rig.Find(pad, "notes.undo");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(pad, "notes.undo") == null, NotesPadLook.UndoMs + 3000), "Undo is still there after its 8 seconds");
        rig.Find(pad, "notes.delete");
        Assert.AreEqual(2, Tabs(pad).Length, "the note came back when Undo went");
    }

    // ---- 3. the window, with the switch off ----

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [TestMethod]
    public void The_window_sits_under_its_button_over_the_app_in_use_and_takes_nothing_in_a_test_run()
    {
        using var rig = ToolRig.Launch("notes-keys-look");
        using var app = new Host.Fixture("Notes look app", 40, 260, Host.Fixture.Native);
        using var guard = new ForegroundGuard("notes-keys-look", rig.Proc.Id, app.Proc.Id);
        guard.Front(app.Hwnd, "the app the pad opens over is not in front");
        var pad = OpenByButton(rig);
        IntPtr h = rig.Window(ToolRig.PadTitle);
        Host.Screenshot("notes-keys-look");

        long style = GetWindowLongPtr(h, -16).ToInt64(), ex = GetWindowLongPtr(h, -20).ToInt64();
        // both bits are a title bar; the presenter keeps WS_DLGFRAME alone, and the pad answers that it has no frame
        Assert.AreNotEqual(0x00C00000L, style & 0x00C00000, $"the pad has a title bar (style {style:x})");
        Assert.IsTrue(GetClientRect(h, out var inner) & FrameProbe.GetWindowRect(h, out var outer), "the pad has no place");
        Assert.AreEqual((outer.Right - outer.Left, outer.Bottom - outer.Top), (inner.Right, inner.Bottom), "Windows draws a frame round the pad");
        Assert.AreEqual(0L, style & 0x00040000, $"the pad can be resized (style {style:x})");
        Assert.AreNotEqual(0L, ex & 0x80, $"the pad is no tool window, so it stands on the taskbar (ex style {ex:x})");
        Assert.AreNotEqual(0L, ex & 0x08000000, $"a --test pad can be activated (ex style {ex:x})");

        // the island: the window without the room for its shadow (NotesSurface.Room 44, 12, 44, 88)
        double s = Win32.GetDpiForWindow(h) / 96.0;
        Assert.IsTrue(FrameProbe.GetWindowRect(h, out var w) & FrameProbe.GetWindowRect(rig.BarHwnd, out var bar), "a window has no place");
        double left = w.Left / s + 44, top = w.Top / s + 12, right = w.Right / s - 44, bottom = w.Bottom / s - 88;
        Assert.AreEqual(NotesPadPlace.PadW, right - left, 2, "the pad's width");
        Assert.AreEqual(NotesPadPlace.PadH, bottom - top, 2, "the pad's height");
        Assert.AreEqual(bar.Top / s + TopBarRules.BarDip + NotesPadPlace.Air, top, 2, "the pad does not hang 12 below the bar");
        var button = rig.Find(rig.Bar, "topbar.tool.notes").BoundingRectangle;
        double edge = Math.Min(button.Right / s, Win32.MonitorRect(h).Right / s - NotesPadPlace.Air);
        Assert.AreEqual(edge, right, 2, "the pad's right edge is not the notes button's");

        // what a screen reader is told
        Assert.AreEqual("Quick notes", rig.Find(pad, "notes.pad").Name, "the pad's landmark");
        Assert.AreEqual("Notes", rig.Find(pad, "notes.tabs").Name, "the row of tabs");
        Assert.AreEqual("Note text", rig.Find(pad, "notes.text").Name, "the text");
        foreach (var (id, name) in new[] { ("notes.new", NotesPadLook.NewNote), ("notes.find", NotesPadLook.Find), ("notes.delete", NotesPadLook.Delete) })
            Assert.AreEqual(name, rig.Find(pad, id).Name, id);
        Assert.AreEqual(1, Tabs(pad).Length, "an empty pad does not have one blank note");
        Assert.IsFalse(rig.Find(pad, "notes.delete").IsEnabled, "Delete is on with one blank note");

        // sunk by Windows, the next open lifts it again. That open is by the shortcut: a press on the top bar brings the top bar
        // itself to the front (it is a window that can be used by key, in the Electron app too), which says nothing about the pad.
        // By the shortcut nothing but the pad could take the front, so the app in use must keep it without a break.
        rig.Press(rig.Bar, "topbar.tool.notes");
        Closed(rig, "the notes button did not close the pad");
        SetWindowPos(h, new IntPtr(-2) /* NOTOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE | NOMOVE | NOACTIVATE */);
        Assert.IsFalse(ZOrder.IsTopmost(h), "the pad could not be sunk, so the next check would prove nothing");
        guard.Front(app.Hwnd, "the app the pad opens over is not in front again");
        int lost = app.LostFront;
        rig.Second("--test-chord=Win+Alt+N");
        Opened(rig);
        Assert.AreEqual(h, rig.Window(ToolRig.PadTitle), "the second open made another window");
        Assert.IsTrue(Host.Until(() => ZOrder.IsTopmost(h) && ZOrder.IsAbove(h, app.Hwnd), 3000), $"the pad was not lifted again: topmost {ZOrder.IsTopmost(h)}, above the app {ZOrder.IsAbove(h, app.Hwnd)}\n{rig.Tail()}");
        guard.Require(Win32.GetForegroundWindow() == app.Hwnd && app.LostFront == lost, $"a --test pad took the front (the app lost it {app.LostFront - lost} times)");

        // both opens are timed: the first made the window, the second found it kept
        Assert.IsTrue(Host.Until(() => Regex.IsMatch(rig.Log, @"opened \(cold\) via .*\(test: invisible\): shown \d"), 6000), "no timing line for the first open:\n" + rig.Tail());
        Assert.IsTrue(Host.Until(() => Regex.IsMatch(rig.Log, @"opened \(warm\) via .*\(test: invisible\): shown \d"), 6000), "no timing line for the second open:\n" + rig.Tail());
    }

    [TestMethod]
    public void Notes_that_cannot_be_opened_are_said_typing_is_off_and_Try_again_reads_them()
    {
        FileStream? held = null;
        try
        {
            // another program holds notes.md, so nobody can read it until it lets go
            using var rig = ToolRig.Launch("notes-keys-held", r => { Seed(r, "Garden\nbeans", "Kitchen\nflour"); held = new FileStream(r.NotesFile, FileMode.Open, FileAccess.Read, FileShare.None); });
            var pad = OpenByButton(rig);
            rig.NameIs(pad, "notes.status", s => s.StartsWith("Couldn't open your notes: ", StringComparison.Ordinal), "notes that cannot be read are not said in the foot", 10000);
            rig.Find(pad, "notes.retry");
            Host.Screenshot("notes-keys-held");
            Assert.IsTrue(rig.Find(pad, "notes.text").Patterns.Value.Pattern.IsReadOnly.Value, "the text takes typing while the notes could not be read");
            Assert.IsFalse(ToolRig.Peek(pad, "notes.delete") is { IsEnabled: true }, "Delete can be pressed while the notes could not be read");

            held!.Dispose();
            string before = ToolRig.Read(rig.NotesFile);
            rig.Press(pad, "notes.retry");
            Assert.IsTrue(Host.Until(() => TabNames(pad).SequenceEqual(new[] { "Garden", "Kitchen" }), 5000), "Try again did not bring the notes: " + string.Join(" | ", TabNames(pad)));
            Assert.IsTrue(Host.Until(() => !rig.Find(pad, "notes.text").Patterns.Value.Pattern.IsReadOnly.Value, 3000), "typing stayed off after the notes were read");
            StringAssert.Contains(before, "flour", "the notes file was changed while it could not be read");
            Assert.AreEqual(before, ToolRig.Read(rig.NotesFile), "Try again changed the notes file");
        }
        finally { held?.Dispose(); }
    }
}
