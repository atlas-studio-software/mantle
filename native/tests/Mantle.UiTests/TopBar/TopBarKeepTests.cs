using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// The right side keeps its buttons (the CEO t_f742ea via the EM t_e3d0ea; run 20261130-013304-4447c2 lost a timer press
/// to UIA 0x8000000B): the timer, the notes button and the stat cells are the SAME UIA elements (AutomationId and runtime
/// id) after each redraw a test can drive here: a strip note set (only when the notes press is refused: the pad did not open), its
/// 8 s clear, and the timer's menu closing (CloseAll). And a press on the timer element found BEFORE all of them, sent while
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

    // ------------------------------------------------------------------ the left side (the EM t_c5c050)
    static readonly string[] KeptTitles = { "topbar.title.mantle", "topbar.title.app", "topbar.title.m0" };

    /// The titles always shown, and "»" when this display needs it (it is there only when the menus do not fit).
    static Dictionary<string, string> LeftRids(AutomationElement win)
    {
        var d = KeptTitles.ToDictionary(id => id, id => Rid(Find(win, id)));
        if (win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.more")) is { } more) d["topbar.more"] = Rid(more);
        return d;
    }

    /// The same elements as before: every title by its UIA runtime id. "»" is NOT compared by runtime id: Fit moves it by
    /// taking it out and putting it back (Core TopBarLeft.Steps, TopBarLeft.cs:70-73), and a runtime id is opaque and may
    /// change across that (UIA promises only comparison); a runtime-id check on it would be a false red. Its keep is the
    /// app's own witness instead: "» made" is logged once per run (MakeMore), so a second line is a new "»".
    static void SameLeft(App app, AutomationElement win, Dictionary<string, string> was, string after)
    {
        var now = LeftRids(win);
        foreach (var (id, rid) in was)
        {
            if (id == "topbar.more") continue;
            Assert.AreEqual(rid, now[id], $"{id} is a NEW element after {after}: the left side must keep its buttons\napp log, last 40 lines:\n{Tail(app.Log)}");
        }
        int made = Count(app.Log, "topbar: » made");
        Assert.IsTrue(made <= 1, $"» was made {made} times by {after}: the left side must keep it\napp log, last 40 lines:\n{Tail(app.Log)}");
        Console.WriteLine($"after {after}: {string.Join(", ", was.Keys.Where(now.ContainsKey))} are the same elements");
    }

    /// A look.json in the test's own LOOK_SYNC_DIR (never the owner's): a public stand-in still at Dim 0.20, or no picture.
    static void WriteLook(string dir, int rev, string? still)
    {
        string desktop = still == null
            ? "{\"rev\":" + rev + ",\"ok\":false,\"reason\":\"the keep test\",\"by\":\"mantle\"}"
            : "{\"rev\":" + rev + ",\"ok\":true,\"id\":\"test:keep" + rev + "\",\"type\":\"picture\",\"title\":\"keep\",\"still\":\"" + still.Replace("\\", "\\\\") + "\",\"by\":\"mantle\"}";
        string doc = "{\"schema\":1,\"rev\":" + rev + ",\"writer\":{\"app\":\"quartz\",\"pid\":1,\"at\":\"2026-11-29T00:00:0" + (rev % 10) + ".000Z\"},\"look\":{" +
            "\"glass\":{\"v\":{\"dark\":{\"dim\":0.2,\"panel\":0},\"light\":{\"dim\":0.2,\"panel\":0},\"render\":\"picture\"},\"rev\":2,\"by\":\"quartz\"}},\"desktop\":" + desktop + "}";
        File.WriteAllText(Path.Combine(dir, "look.json.tmp"), doc);
        File.Move(Path.Combine(dir, "look.json.tmp"), Path.Combine(dir, "look.json"), overwrite: true);
    }

    /// The left side keeps its buttons (the EM t_c5c050): the titles and "»" are the SAME UIA elements (runtime id) after a
    /// theme change (Render), a menu closing (CloseAll -> Fit), an ink side change over a new still (Ink.cs:115) and the
    /// picture going (Ink.cs:96), and a Fit-forcing resize; and a press on a title found BEFORE all of them, sent while a
    /// Render lands, opens its menu. CloseAll's _focusDirty branch (-> Render) and the relabel drop need a focus change the
    /// made-up app never makes (no UIA road): Core's TopBarLeftTests covers them.
    [TestMethod]
    public void The_left_sides_titles_and_more_stay_the_same_through_each_redraw_and_a_press_during_a_Render_opens_its_menu()
    {
        FrameProbe.CursorAway();
        string dark = Path.Combine(Host.RepoRoot, "assets", "backgrounds", "night-fjord.jpg"), bright = Path.Combine(Host.RepoRoot, "assets", "backgrounds", "fog-flow.jpg");
        Assert.IsTrue(File.Exists(dark) && File.Exists(bright), "the public stand-in stills are missing from assets/backgrounds");
        string lookDir = Path.Combine(Path.GetTempPath(), "mantle-keep-left-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(lookDir);
        WriteLook(lookDir, 3, dark);
        using var app = Launch("topbar-keep-left", env: p => { p.Environment["LOOK_SYNC_DIR"] = lookDir; p.Environment["MANTLE_TEST_GLASS"] = ""; });
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        Host.LogContains(() => app.Log, "topbar: fit: ", "the strip never fitted its titles", 4000);
        Host.LogContains(() => app.Log, "topbar: ink (", "the top bar never decided its items' ink over the stand-in still", 10000);
        Thread.Sleep(600);   // the re-draw after the first ink decision has landed
        var win = Host.Uia.FromHandle(bar);
        var was = LeftRids(win);
        var m0 = Find(win, "topbar.title.m0");   // held: pressed during a Render at the end
        Console.WriteLine("» " + (was.ContainsKey("topbar.more") ? "is" : "is not") + " on the bar at the start");

        // a theme change: SetTheme -> Render
        Second(app, "light", "--test-theme=dark");
        Host.LogContains(() => app.Log, "topbar: theme dark", "the strip did not repaint in dark", 6000);
        Thread.Sleep(300);
        SameLeft(app, win, was, "a theme change (Render)");

        // a menu opened and closed by its title: CloseAll -> Fit
        Press(app, win, "topbar.title.mantle", "topbar: title pressed: mantle (open;");
        Press(app, win, "topbar.title.mantle", "topbar: title pressed: mantle (closed;");
        Thread.Sleep(300);
        SameLeft(app, win, was, "a menu closing (CloseAll -> Fit)");

        // an ink decision over a bright still (Ink.cs:115 re-renders when a side changes), then no picture (Ink.cs:96)
        int inks = Count(app.Log, "topbar: ink (");
        WriteLook(lookDir, 4, bright);
        Host.LogContains(() => Count(app.Log, "topbar: ink (") > inks ? app.Log : "", "topbar: ink (", "the ink was not decided again over the bright still", 10000);
        Thread.Sleep(600);
        var last = System.Text.RegularExpressions.Regex.Matches(app.Log, @"topbar: ink \([^\r\n]*").Last().Value;
        Console.WriteLine("ink over the bright still: " + last);
        SameLeft(app, win, was, "an ink decision over a new still (Ink.cs:115)");
        WriteLook(lookDir, 5, null);
        Host.LogContains(() => app.Log, "no picture under the bar: every item wears the theme's ink", "the picture going did not reset the inks (Ink.cs:96)", 10000);
        Thread.Sleep(600);
        SameLeft(app, win, was, "the picture going (Ink.cs:96 -> Render)");

        // a Fit-forcing resize: something narrows the window; it is put back (SizeChanged -> Fit, twice)
        FrameProbe.GetWindowRect(bar, out var home);
        int fits = Count(app.Log, "topbar: fit: ");
        MoveWin(bar, IntPtr.Zero, home.Left, home.Top + 60, (home.Right - home.Left) / 3, home.Bottom - home.Top, 0x0004 | 0x0010);
        Host.LogContains(() => app.Log, "topbar: the window drifted to ", "a narrowed window was not put back", 4000);
        Assert.IsTrue(Host.Until(() => { FrameProbe.GetWindowRect(bar, out var r); return r.Left == home.Left && r.Top == home.Top && r.Right == home.Right; }, 3000),
            "the window is not back at the top, full width");
        Thread.Sleep(600);
        Console.WriteLine($"the resize logged {Count(app.Log, "topbar: fit: ") - fits} new fit line(s)");
        SameLeft(app, win, was, "a narrowing and the put-back (Fit)");

        // the held m0, pressed while a theme change's Render lands: it opens its menu, then it closes it
        int lights = Count(app.Log, "topbar: theme light");
        var theme = Task.Run(() => Second(app, "light", "--test-theme=light"));
        HeldPress(app, m0, "topbar.title.m0", "topbar: title pressed: m0 (open;");
        Assert.IsTrue(theme.Wait(20000), "the theme change did not finish");
        Assert.IsTrue(Host.Until(() => Count(app.Log, "topbar: theme light") > lights, 6000, 50), "the strip did not repaint in light:\n" + Tail(app.Log));
        HeldPress(app, m0, "topbar.title.m0", "topbar: title pressed: m0 (closed;");
        SameLeft(app, win, was, "a press during a Render");

        Assert.IsFalse(app.Log.Contains("left side: the panel holds", StringComparison.Ordinal), "the left panel was laid again from scratch:\n" + Tail(app.Log));
        Assert.IsFalse(app.Log.Contains("topbar: title press dropped:", StringComparison.Ordinal), "a title press was dropped though no title changed:\n" + Tail(app.Log));
        Assert.IsFalse(app.Proc.HasExited, "the app exited during the redraws");
        try { Directory.Delete(lookDir, true); } catch (IOException) { }
    }
}
