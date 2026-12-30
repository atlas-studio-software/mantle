using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// The stat dropdowns (TOP-100..108, TOP-138, TOP-090) on the made-up sample (MANTLE_TEST_TOPBAR stats=ok, Electron's
/// mock): a press on CPU opens its dropdown hung from the cell's right edge and asks for its details; Open Task Manager
/// closes it and Mantle's own task manager opens (R3c; the top bar logs the window's real outcome); PING's dropdown names its servers and asks for
/// nothing; a second press closes it; after a real click on CPU, Right walks to the app's first menu.
/// </summary>
public partial class TopBarSurfaceTests
{
    /// The app's visible "Mantle Task Manager" window (TaskMgrLook.WindowTitle), or zero.
    static IntPtr TaskMgrWindow(App app)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == app.Proc.Id && Win32.Title(h) == "Mantle Task Manager" && Win32.IsWindowVisible(h)) found = h;
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [TestMethod]
    public void Stat_dropdowns_hang_from_their_cell_ask_for_details_open_task_manager_and_walk_to_the_titles()
    {
        using var app = Launch("topbar-stats");
        IntPtr bar = Up(app);
        int pct = FrameProbe.PrimaryScale();
        int barPx = (int)Math.Round(28 * pct / 100.0, MidpointRounding.AwayFromZero);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);

        // CPU: the header, the 8 core bars, the top processes and Open Task Manager; the details are asked for (TOP-101, TOP-103)
        Invoke(win, "topbar.stat.cpu");
        Host.LogContains(() => app.Log, "topbar: stat pressed: cpu (open; 10 rows)", "the CPU dropdown did not open with its 10 rows", 4000);
        Host.LogContains(() => app.Log, "topbar: stats detail asked: cpu (ok)", "the CPU dropdown did not ask for its details", 4000);
        Assert.AreEqual("stat:cpu", NameOf(win, "topbar.menu.0"));
        Assert.AreEqual("CPU · 23%", NameOf(win, "topbar.menu.0.0"));
        Assert.AreEqual("8 cores", NameOf(win, "topbar.menu.0.1"));
        Assert.AreEqual("Top processes", NameOf(win, "topbar.menu.0.2"));
        Assert.AreEqual("Visual Studio Code 11%", NameOf(win, "topbar.menu.0.3"));
        Assert.AreEqual("Open Task Manager", NameOf(win, "topbar.menu.0.9"));
        Assert.IsTrue(Host.Until(() => Height(bar) > barPx * 5, 4000), $"the window did not grow to the dropdown: {Height(bar)} px");
        // hung from the cell's right edge (TOP-100): the dropdown's box is 6 DIP (padding + border) outside its list
        var cell = Find(win, "topbar.stat.cpu").BoundingRectangle; var list = Find(win, "topbar.menu.0").BoundingRectangle;
        double inset = 6 * pct / 100.0;
        Assert.IsTrue(Math.Abs(list.Right + inset - cell.Right) <= 3, $"the dropdown ({list}) does not hang from the CPU cell's right edge ({cell})");
        Assert.IsTrue(list.Top >= cell.Bottom, $"the dropdown ({list}) is not under the strip ({cell})");
        Host.Screenshot("topbar-stat-cpu");

        // Open Task Manager (R3c): the dropdown closes and MANTLE'S OWN task manager opens (TOP-108). The top bar waits for the
        // window's own word from its UI thread (taskmgr.open wait:true, answered by taskmgr.shown), so "Mantle's opened" is
        // the truth; a window that failed is "Mantle's did not open (<step>: <exception>)" and fails here, by design.
        Invoke(win, "topbar.menu.0.9");
        Host.LogContains(() => app.Log, "topbar: menu closed (Open Task Manager; refocus no)", "Open Task Manager did not close the dropdown", 4000);
        Host.LogContains(() => app.Log, "topbar: task manager: ", "Open Task Manager said nothing", 8000);
        string said = app.Log.Split('\n').Last(l => l.Contains("topbar: task manager: ", StringComparison.Ordinal)).Trim();
        StringAssert.Contains(said, "topbar: task manager: Mantle's opened", "Mantle's own task manager did not open; the top bar said: " + said);
        Host.LogContains(() => app.Log, "taskmgr: shown (the top bar)", "the task manager window never said it was shown", 4000);
        Assert.IsTrue(Host.Until(() => TaskMgrWindow(app) != IntPtr.Zero, 4000), "no visible 'Mantle Task Manager' window from the app");
        Assert.IsTrue(Host.Until(() => Height(bar) == barPx, 4000), $"the window did not shrink back: {Height(bar)} px");

        // PING: its server and the last pick, no Task Manager row, no details asked; a second press closes it (TOP-138)
        Invoke(win, "topbar.stat.ping");
        Host.LogContains(() => app.Log, "topbar: stat pressed: ping (open; 7 rows)", "the PING dropdown did not open with its 7 rows", 4000);
        Assert.AreEqual("Ping · 23 ms · Valorant US West (N. California)", NameOf(win, "topbar.menu.0.0"));
        Assert.AreEqual("Measured to dynamodb.us-west-1.amazonaws.com (AWS us-west-1)", NameOf(win, "topbar.menu.0.1"));
        Assert.AreEqual("US West (Oregon) 38 ms", NameOf(win, "topbar.menu.0.5"));
        Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.menu.0.7")), "the PING dropdown has an eighth row");
        Host.Screenshot("topbar-stat-ping");
        Invoke(win, "topbar.stat.ping");
        Host.LogContains(() => app.Log, "topbar: stat pressed: ping (closed; refocus)", "a second press on PING did not close it", 4000);
        Assert.IsFalse(app.Log.Contains("stats detail asked: ping"), "the PING dropdown asked for details");

        // the keyboard after a real click on CPU: Right walks to the app's first title (TOP-090), Escape closes
        // (an inactive bar is activated by the click or by Foreground: its keys work only once it says where they go,
        // after the island has put its own focus back; sending them sooner was the race of runs 43064259180 and others)
        bool wasFront = Win32.GetForegroundWindow() == bar;
        int acts = Count(app.Log, "topbar: window activated; keys go to ");
        // Only a bar already in front before the click is not activated again. ArrowRight was lost here once, with the bar in
        // front, and nothing said which of the two it was: so that, and what the pressed cell says about the focus, is printed.
        // CPU's dropdown was open earlier in this test, so only lines that are NEW since the click say that it was handled: a
        // key sent before that is handled first and walks nowhere (TopBarMenuTests).
        const string open = "topbar: stat pressed: cpu (open;", arm = "topbar: drag armed: topbar.stat.cpu (focus ", right = "topbar: key: ArrowRight", closed = "topbar: menu closed (Escape; refocus yes)";
        int opens = Count(app.Log, open), arms = Count(app.Log, arm), rights = Count(app.Log, right), escapes = Count(app.Log, closed);
        // lane flake-explain (step 2): a foreign window in front ends the case Inconclusive, naming it
        using var guard = new ForegroundGuard("topbar-stat", app.Proc.Id);
        ZOrder.Click(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
        Assert.IsTrue(Host.Until(() => Count(app.Log, open) > opens, 4000), "a real click on CPU did not open its dropdown. Log:\n" + Tail(app.Log));
        if (Win32.GetForegroundWindow() != bar) { wasFront = false; guard.Front(bar, "the bar never took the foreground, so it cannot get keys"); }
        if (!wasFront) guard.Require(Host.Until(() => Count(app.Log, "topbar: window activated; keys go to ") > acts, 4000), "the activated bar never said where its keys go");
        Assert.IsTrue(Host.Until(() => Count(app.Log, arm) > arms, 4000), "the pressed cell never said where the keyboard focus is. Log:\n" + Tail(app.Log));
        string armed = app.Log.Split('\n').Last(l => l.Contains(arm, StringComparison.Ordinal)).Trim();
        Console.WriteLine($"keys: the bar was {(wasFront ? "already in front" : "activated by the click")}; {armed}");
        FrameProbe.Tap(0x27);
        // the log's end says where the key went (the key trace, or a menu closed before it came)
        bool arrived = Host.Until(() => Count(app.Log, right) > rights, 4000);
        string end = app.Log;
        guard.Require(arrived, "ArrowRight never arrived; the log's end: " + end[Math.Max(0, end.Length - 2500)..]);
        Assert.IsTrue(Host.Until(() => win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.menu.0"))?.Name == "app", 3000), "ArrowRight from CPU did not walk to the app's menu");
        FrameProbe.Tap(0x1B);
        guard.Require(Host.Until(() => Count(app.Log, closed) > escapes, 4000), "Escape did not close the menu. Log:\n" + Tail(app.Log));
        Assert.IsFalse(app.Proc.HasExited, "the app exited while its stat dropdowns were used");
    }
}
