using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// The right side keeps its buttons (the CEO t_f742ea via the EM t_e3d0ea; run 20261130-013304-4447c2 lost a timer press
/// to UIA 0x8000000B): the timer, the notes button and the stat cells are the SAME UIA elements (AutomationId and runtime
/// id) after each redraw a test can drive here: a strip note set (a refused notes press: native has no pad yet), its 8 s
/// clear, and the timer's menu closing (CloseAll). And a press on the timer element found BEFORE all of them, sent while
/// the note's redraw lands, still lands (its log line). timer.state, TickCell's width change and stats paused / back have
/// no UIA road; Core's TopBarRightTests covers them. Press (TopBarSurfaceTests) is not used for the held element: it
/// would forgive a gone element; this test must not.
/// </summary>
public partial class TopBarSurfaceTests
{
    static readonly string[] KeptIds = { "topbar.tool.timer", "topbar.tool.notes", "topbar.stat.cpu", "topbar.stat.ping" };

    static string Rid(AutomationElement e) => string.Join(".", e.Properties.RuntimeId.Value);

    static Dictionary<string, string> Rids(AutomationElement win) => KeptIds.ToDictionary(id => id, id => Rid(Find(win, id)));

    static void Same(App app, AutomationElement win, Dictionary<string, string> was, string after)
    {
        foreach (var (id, rid) in was)
            Assert.AreEqual(rid, Rid(Find(win, id)), $"{id} is a NEW element after {after}: the right side must keep its buttons\napp log, last 40 lines:\n{Tail(app.Log)}");
        Console.WriteLine($"after {after}: the timer, notes, cpu and ping are the same elements");
    }

    /// Invoke an element found earlier; a gone element fails (no retry, no forgiveness), and the line must come once more.
    static void HeldPress(App app, AutomationElement el, string id, string line)
    {
        int before = Count(app.Log, line);
        try { el.AsButton().Invoke(); }
        catch (Exception e) when (e is not AssertFailedException)
        {
            throw new AssertFailedException($"{id}: the element found before the redraws could not be pressed ({e.GetType().Name}: {e.Message}), so a redraw made a new button\napp log, last 40 lines:\n{Tail(app.Log)}", e);
        }
        if (!Host.Until(() => Count(app.Log, line) > before, 4000, 50))
            Assert.Fail($"{id}: the press on the element found before the redraws logged nothing (\"{line}\")\napp log, last 40 lines:\n{Tail(app.Log)}");
    }

    [TestMethod]
    public void The_right_sides_buttons_stay_the_same_through_each_redraw_and_a_press_during_one_lands()
    {
        using var app = Launch("topbar-keep");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        var was = Rids(win);
        var timer = Find(win, "topbar.tool.timer");   // held: pressed after every redraw below
        const string TimerLine = "topbar: tool pressed: timer";

        // (b) the notes press, and at once a press on the held timer while the note's redraw lands
        int notesBefore = Count(app.Log, "topbar: tool pressed: notes");
        Find(win, "topbar.tool.notes").AsButton().Invoke();
        HeldPress(app, timer, "topbar.tool.timer", TimerLine);
        Assert.IsTrue(Host.Until(() => Count(app.Log, "topbar: tool pressed: notes") > notesBefore, 4000, 50), "the notes press logged nothing:\n" + Tail(app.Log));
        bool refused = app.Log.Contains("topbar: tool pressed: notes (refused: ", StringComparison.Ordinal);
        if (refused)
        {
            Host.LogContains(() => app.Log, "topbar: note: Quick notes: ", "the refused notes press put no note on the strip", 4000);
            Same(app, win, was, "a strip note (SetNote)");
        }
        else Console.WriteLine("the notes press was not refused here (a pad exists), so no strip note was set");

        // the timer's menu: pressed open or closed by the held element until a close (CloseAll) has run
        for (int i = 0; i < 2 && !app.Log.Contains("topbar: tool pressed: timer (closed; refocus)", StringComparison.Ordinal); i++)
            HeldPress(app, timer, "topbar.tool.timer", TimerLine);
        Host.LogContains(() => app.Log, "topbar: tool pressed: timer (closed; refocus)", "the timer's menu never closed by a press", 2000);
        Same(app, win, was, "the timer's menu closing (CloseAll)");

        if (refused)
        {
            bool cleared = Host.Until(() => app.Log is var l && l.LastIndexOf("topbar: note: Quick notes: ", StringComparison.Ordinal) is var at && at >= 0
                && l.IndexOf("topbar: note cleared", at, StringComparison.Ordinal) > at, 10000, 50);
            Assert.IsTrue(cleared, "the strip note did not clear itself in 10 s:\n" + Tail(app.Log));
            Same(app, win, was, "the note's 8 s clear");
        }

        // and the element found before all of that still takes a press
        HeldPress(app, timer, "topbar.tool.timer", TimerLine);
        Assert.IsFalse(app.Log.Contains("right side: the panel holds", StringComparison.Ordinal), "a panel was laid again from scratch:\n" + Tail(app.Log));
        Assert.IsFalse(app.Proc.HasExited, "the app exited during the presses");
    }
}
