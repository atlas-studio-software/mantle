using FlaUI.Core.AutomationElements;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// The dropdowns (TOP-029..082) and their keys (TOP-083..087), on the made-up Notepad++ (MANTLE_TEST_TOPBAR): the Mantle
/// menu's rows, the window growing to the menu and back to the 28 DIP bar, a pick and its dry-run words on the strip,
/// Restart's second click, the app's File menu with its Recent Files submenu and a Win32 item's dry run, a lazy menu
/// that stays empty, and the keyboard after a real click (Down, Enter, Right, Escape). Every action is a --test dry run.
/// </summary>
public partial class TopBarSurfaceTests
{
    static int Height(IntPtr bar) { FrameProbe.GetWindowRect(bar, out var r); return r.Bottom - r.Top; }
    static void Invoke(AutomationElement win, string id) => Find(win, id).AsButton().Invoke();
    static string NameOf(AutomationElement win, string id) => Find(win, id).Name;

    [TestMethod]
    public void Menus_open_grow_the_window_pick_with_dry_runs_confirm_open_submenus_and_follow_the_keys()
    {
        using var app = Launch("topbar-menus");
        IntPtr bar = Up(app);
        int pct = FrameProbe.PrimaryScale();
        int barPx = (int)Math.Round(28 * pct / 100.0, MidpointRounding.AwayFromZero);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);

        // the Mantle menu: its rows in order, and the window grows to hold it (TOP-050, TOP-074/075)
        Invoke(win, "topbar.title.mantle");
        Host.LogContains(() => app.Log, "topbar: menu opened: mantle (13 rows)", "the Mantle menu did not open", 4000);
        Assert.AreEqual("About Mantle", NameOf(win, "topbar.menu.0.0"));
        Assert.AreEqual("Hide top bar", NameOf(win, "topbar.menu.0.4"));
        Assert.AreEqual("Layouts", NameOf(win, "topbar.menu.0.6"));
        Assert.AreEqual("Shut down…", NameOf(win, "topbar.menu.0.12"));
        Assert.IsTrue(Host.Until(() => Height(bar) > barPx * 5, 4000), $"the window did not grow to the menu: {Height(bar)} px");
        Host.Screenshot("topbar-menu-mantle");
        // a pick: the menu closes first, the window shrinks back, and the strip says what About said (TOP-031, TOP-077, TOP-081)
        Invoke(win, "topbar.menu.0.0");
        Host.LogContains(() => app.Log, "topbar: menu closed (a pick; refocus yes)", "a pick did not close the menu", 4000);
        Host.LogContains(() => app.Log, "topbar: menu pick: About Mantle -> topbar.about: ok", "About Mantle was not called", 4000);
        Assert.IsTrue(Host.Until(() => Height(bar) == barPx, 4000), $"the window did not shrink back to the bar: {Height(bar)} px, want {barPx}");
        Assert.IsTrue(Find(win, "topbar.note").Name.StartsWith("Mantle ", StringComparison.Ordinal), "About's line is not on the strip");

        // Restart… arms first, then the second click is the dry run (TOP-048, TOP-051)
        Invoke(win, "topbar.title.mantle");
        Host.LogContains(() => app.Log, "topbar: menu opened: mantle", "the Mantle menu did not open again", 4000);
        Invoke(win, "topbar.menu.0.11");
        Host.LogContains(() => app.Log, "topbar: armed: Restart… (\"Click again to restart\")", "Restart… did not arm", 4000);
        Assert.IsTrue(Host.Until(() => NameOf(win, "topbar.menu.0.11") == "Click again to restart", 3000), "the armed row does not read 'Click again to restart'");
        Thread.Sleep(400);
        Invoke(win, "topbar.menu.0.11");
        Host.LogContains(() => app.Log, "topbar: menu pick: Restart… -> topbar.power: dry run (--test): would have run ", "the confirmed Restart was not a dry run", 4000);
        StringAssert.Contains(app.Log, "shutdown.exe /r /t 0");

        // the app's File menu: a submenu opens beside its row; a Win32 leaf is a dry run (TOP-061/062/064, TOP-072)
        Invoke(win, "topbar.title.m0");
        Host.LogContains(() => app.Log, "topbar: menu opened: m0 (11 rows)", "File did not open", 4000);
        Assert.AreEqual("Recent Files", NameOf(win, "topbar.menu.0.2"));
        Assert.IsFalse(Find(win, "topbar.menu.0.6").IsEnabled, "'Save a Copy As…' is disabled in the app but not dimmed here");
        Invoke(win, "topbar.menu.0.2");
        Host.LogContains(() => app.Log, "topbar: submenu opened: Recent Files (level 1, 3 rows)", "Recent Files did not open", 4000);
        var sub = Find(win, "topbar.menu.1").BoundingRectangle; var row = Find(win, "topbar.menu.0.2").BoundingRectangle;
        Assert.IsTrue(sub.Left >= row.Right - 2, $"the submenu ({sub}) is not to the right of its row ({row})");
        Invoke(win, "topbar.menu.1.0");
        Host.LogContains(() => app.Log, "topbar: menu pick: notes.txt -> topbar.invoke: dry run (--test): would have sent menu item ", "notes.txt was not a dry run", 4000);
        Assert.IsTrue(Host.Until(() => Height(bar) == barPx, 4000), "the window did not shrink back after the submenu's pick");

        // the keyboard after a real click on the glyph: Down x3, Enter runs "Windows Settings…" (TOP-083, TOP-087)
        // A click and a key reach WinUI by two queues, so keys sent right behind a click can be handled before it (run
        // 20261230-015018-36464e: three Downs 100 ms ahead of the press they were for, all lost to a menu not open yet). The
        // glyph's menu was open earlier in this test, so only a line that is NEW since the click says the press was handled.
        // (as TopBarStatTests: a bar handed the foreground takes keys only once it says where they go; run 43825704178
        // sent them straight after Foreground and none arrived)
        // r3-all fix (t_c24578): the "keys go to" count is taken BEFORE the click, and after it the test ALWAYS waits for a
        // fresh line, whether the click itself activated the bar or the test handed it the foreground (run 46513358930
        // sent the Downs while the click's own activation was still putting the focus back). Only a bar already in front
        // before the click is not activated again, so it says nothing new; that case is printed and needs no wait.
        var glyph = Find(win, "topbar.title.mantle").BoundingRectangle;
        bool frontBefore = Win32.GetForegroundWindow() == bar;
        int acts = Count(app.Log, "topbar: window activated; keys go to ");
        int pressed = Count(app.Log, "topbar: title pressed: mantle (open;"), downs = Count(app.Log, "topbar: key: ArrowDown");
        // lane flake-explain (step 2): a foreign window in front ends the case Inconclusive, naming it
        using var guard = new ForegroundGuard("topbar-menus", app.Proc.Id);
        ZOrder.Click(glyph.Left + glyph.Width / 2, glyph.Top + glyph.Height / 2);
        Assert.IsTrue(Host.Until(() => Count(app.Log, "topbar: title pressed: mantle (open;") > pressed, 4000), "a real click on the glyph did not open its menu. Log:\n" + Tail(app.Log));
        if (Win32.GetForegroundWindow() != bar)
        {
            Console.WriteLine("the click did not give the bar the foreground; asking for it");
            guard.Front(bar, "the bar never took the foreground, so it cannot get keys");
        }
        if (frontBefore) Console.WriteLine("keys: the bar was already in front before the click, so no new activation and no fresh 'keys go to' line");
        else
        {
            guard.Require(Host.Until(() => Count(app.Log, "topbar: window activated; keys go to ") > acts, 4000), "the activated bar never said where its keys go (no fresh 'keys go to' line after the click)");
            Console.WriteLine("keys: " + app.Log.Split('\n').Last(l => l.Contains("topbar: window activated; keys go to ", StringComparison.Ordinal)).Trim());
        }
        // diagnosis (r3-all run 46513358930: no key arrived): what SendInput took and which window was in front around the taps;
        // the app's side is its "key trace:" and hook lines (--test)
        IntPtr fgBefore = Win32.GetForegroundWindow();
        uint sent = FrameProbe.Tap(0x28) + FrameProbe.Tap(0x28) + FrameProbe.Tap(0x28);
        IntPtr fgAfter = Win32.GetForegroundWindow();
        string keysSaid = $"SendInput took {sent} of 6 key events; in front before: {(fgBefore == bar ? "the top bar" : "'" + Win32.Title(fgBefore) + "'")} 0x{fgBefore.ToInt64():X}, " +
                          $"after: {(fgAfter == bar ? "the top bar" : "'" + Win32.Title(fgAfter) + "'")} 0x{fgAfter.ToInt64():X}";
        Console.WriteLine("keys: " + keysSaid);
        guard.Require(Host.Until(() => Count(app.Log, "topbar: key: ArrowDown") >= downs + 3, 4000), "the bar's menu did not get the three keys (" + keysSaid + "). Log:\n" + Tail(app.Log));
        FrameProbe.Tap(0x0D);
        Host.LogContains(() => app.Log, "topbar: menu pick: Windows Settings… -> topbar.winSettings: dry run (--test): would have opened Windows Settings (ms-settings:)", "Enter did not run the second row", 4000);
        // Right walks to the next title; Escape closes and hands the keyboard back (TOP-084, TOP-086)
        // (a bar that lost the front at Enter is activated again by this click: the same wait as above)
        var appT = Find(win, "topbar.title.app").BoundingRectangle;
        frontBefore = Win32.GetForegroundWindow() == bar;
        acts = Count(app.Log, "topbar: window activated; keys go to ");
        pressed = Count(app.Log, "topbar: title pressed: app (open;");
        int rights = Count(app.Log, "topbar: key: ArrowRight"), escapes = Count(app.Log, "topbar: menu closed (Escape; refocus yes)");
        ZOrder.Click(appT.Left + appT.Width / 2, appT.Top + appT.Height / 2);
        Assert.IsTrue(Host.Until(() => Count(app.Log, "topbar: title pressed: app (open;") > pressed, 4000), "a real click on the app's name did not open its menu. Log:\n" + Tail(app.Log));
        if (!frontBefore) guard.Require(Host.Until(() => Count(app.Log, "topbar: window activated; keys go to ") > acts, 4000), "the bar never said where its keys go after the click on the app's name");
        FrameProbe.Tap(0x27);
        guard.Require(Host.Until(() => Count(app.Log, "topbar: key: ArrowRight") > rights, 4000), "ArrowRight never arrived. Log:\n" + Tail(app.Log));
        Assert.IsTrue(Host.Until(() => win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.menu.0"))?.Name == "m0", 3000), "ArrowRight did not walk to File");
        Assert.AreEqual("New", NameOf(win, "topbar.menu.0.0"));
        FrameProbe.Tap(0x1B);
        guard.Require(Host.Until(() => Count(app.Log, "topbar: menu closed (Escape; refocus yes)") > escapes, 4000), "Escape did not close the menu. Log:\n" + Tail(app.Log));
        Assert.IsTrue(Host.Until(() => Height(bar) == barPx, 4000), "the window did not shrink back after Escape");
        Assert.IsFalse(app.Proc.HasExited, "the app exited while its menus were used");
    }
}
