using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Desktop;

/// <summary>Windows' taskbar goes back to what it was before Mantle, also when the helper program was ended meanwhile and a new one
/// took over: the new one finds the taskbar on auto-hide and has to know who put it there. Only on the throwaway cloud PC.</summary>
[TestClass]
public class TaskbarBackLiveTests
{
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? name);
    [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr h, IntPtr region);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint what, uint n, out Win32.RECT r, uint how);

    static string Tail(LiveShell m) { var l = m.Log; return l.Length > 1200 ? l[^1200..] : l; }
    static int Hidings(LiveShell m) => Regex.Matches(m.Log, "mantle: taskbar hiding (in|NOT in) force").Count;
    static string Note(LiveShell m)
    {
        try { return File.ReadAllText(Path.Combine(m.Data, "shell-state.json")).Trim(); }
        catch (IOException) { return "(no note)"; }
    }
    static void Say(string when)
    {
        SystemParametersInfoW(0x30, 0, out var w, 0);
        Console.WriteLine($"TASKBAR {when}: auto-hide {(Win32.TaskbarOnAutoHide() ? "on" : "off")}, {(Win32.TaskbarUp() ? "up" : "down")}, work area {w.Left},{w.Top},{w.Right},{w.Bottom} of {FrameProbe.ScreenW}x{FrameProbe.ScreenH}");
    }

    /// The PC as its owner has it before Mantle comes.
    static void Before(bool autoHide)
    {
        LiveShell.CloudOnly();
        Win32.DpiAware();
        Win32.TaskbarAutoHide(autoHide);
        Assert.IsTrue(Host.Until(() => Win32.TaskbarOnAutoHide() == autoHide, 5000), "the cloud PC's taskbar did not take the setting this test starts from");
        if (!autoHide) Assert.IsTrue(Host.Until(Win32.TaskbarUp, 8000), "the cloud PC's taskbar is not up before Mantle");
        Say("before Mantle");
    }

    /// Mantle is the shell and its helper has done its part with the taskbar.
    static LiveShell Shell(string tag)
    {
        var m = new LiveShell(tag);
        try
        {
            Assert.IsTrue(Host.Until(() => Hidings(m) > 0, 40000), "the helper never got to the taskbar: " + Tail(m));
            Assert.IsTrue(Host.Until(Win32.TaskbarOnAutoHide, 5000), "with Mantle as the shell the taskbar is not on auto-hide: " + Tail(m));
            Say("with Mantle");
            return m;
        }
        catch { m.Dispose(); throw; }
    }

    static void EndHelper(LiveShell m)
    {
        var mine = m.Helpers();
        Assert.IsTrue(mine.Count > 0, "this Mantle has no helper program running");
        foreach (var p in mine) { p.Kill(); p.WaitForExit(5000); }
        int had = Hidings(m);
        Assert.IsTrue(Host.Until(() => m.Helpers().Count > 0, 40000), "the helper did not come back by itself");
        Assert.IsTrue(Host.Until(() => Hidings(m) > had, 40000), "the new helper never got to the taskbar: " + Tail(m));
        Say("with the new helper");
        Console.WriteLine("NOTE of the new helper: " + Note(m));
        foreach (Match x in Regex.Matches(m.Log, @"[^\r\n]*the helper before this one[^\r\n]*")) Console.WriteLine("LOG " + x.Value);
    }

    static int WorkBottom() { SystemParametersInfoW(0x30, 0, out var w, 0); return w.Bottom; }

    /// The window region of Windows' taskbar, only read: 1 is the empty one Mantle gives it, 0 is none at all.
    static int Region()
    {
        IntPtr bar = FindWindowW("Shell_TrayWnd", null), r = CreateRectRgn(0, 0, 0, 0);
        try { return bar == IntPtr.Zero ? -1 : GetWindowRgn(bar, r); }
        finally { DeleteObject(r); }
    }

    const string PutBackRow = "Put Windows back (keep Mantle open)";

    static void PutBack(LiveShell m)
    {
        m.PickInTray(PutBackRow);
        Restored(m);
    }

    static void Restored(LiveShell m)
    {
        Host.LogContains(() => m.Log, "mantle: restored: ", "Windows was not put back", 15000);
        Console.WriteLine("LOG " + Regex.Match(m.Log, @"mantle: restored: [^\r\n]*").Value);
    }

    static void EndExplorer(LiveShell m)
    {
        int old = Win32.PidOf(GetShellWindow());
        using (var p = Process.GetProcessById(old)) { p.Kill(); p.WaitForExit(5000); }
        if (!Host.Until(() => GetShellWindow() != IntPtr.Zero, 20000)) Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
        Assert.IsTrue(Host.Until(() => GetShellWindow() is var s && s != IntPtr.Zero && Win32.PidOf(s) != old, 30000), "Windows Explorer did not come back");
        bool again = Host.Until(() => Win32.TaskbarOnAutoHide() && WorkBottom() == FrameProbe.ScreenH, 10000);
        Say("when Windows Explorer came back");
        foreach (Match x in Regex.Matches(m.Log, @"[^\r\n]*(Explorer is back|taskbar hiding|tbhide)[^\r\n]*")) Console.WriteLine("LOG " + x.Value);
        Assert.IsTrue(again, "10 s after Windows Explorer came back its taskbar is not on auto-hide again, or a maximised window stops short of the bottom: " + Tail(m));
        bool empty = Host.Until(() => Region() == 1, 5000);
        Thread.Sleep(5000);
        Say("5 s later");
        int region = Region();
        Console.WriteLine($"REGION of the new taskbar: {(empty ? "empty" : "NOT empty")} within 5 s, 5 s later {region} (1 empty, 0 none)");
        foreach (Match x in Regex.Matches(m.Log, @"[^\r\n]*(taskbar hiding|tbhide|window region)[^\r\n]*")) Console.WriteLine("LOG 5 s later " + x.Value);
        Assert.IsTrue(Win32.TaskbarOnAutoHide() && WorkBottom() == FrameProbe.ScreenH, "the taskbar did not stay on auto-hide after Windows Explorer came back: " + Tail(m));
        Assert.IsTrue(empty && region == 1, $"the new taskbar does not have Mantle's empty window region ({(empty ? "it had it and lost it" : "not within 5 s")}, now {region}), so it can slide up at the screen's edge: " + Tail(m));
    }

    static void IsBack(LiveShell m, string after)
    {
        bool back = Host.Until(() => !Win32.TaskbarOnAutoHide() && Win32.TaskbarUp(), 8000);
        Say(after);
        Host.Screenshot("taskbar-back");
        Assert.IsTrue(back, $"{after}: Windows' taskbar was always visible before Mantle and is {(Win32.TaskbarOnAutoHide() ? "left on auto-hide" : "not up")}. The note: {Note(m)}; the log's end: {Tail(m)}");
        StringAssert.Contains(Note(m), "\"autohide\":false", after + ": the recovery note still says the taskbar is changed");
        Thread.Sleep(3000);
        Say("3 s later");
    }

    [TestMethod, Timeout(300000)]
    public void Put_Windows_back_brings_the_taskbar_up_also_after_the_helper_was_ended()
    {
        Before(false);
        using var m = Shell("tb-back");
        EndHelper(m);
        PutBack(m);
        IsBack(m, "after Put Windows back");
        Assert.IsFalse(m.Proc.HasExited, "Mantle was to stay open");
    }

    /// The rows of the tray menu come and go with the helper: a menu that was open all the while still does what its row says.
    [TestMethod, Timeout(300000)]
    public void Put_Windows_back_works_from_a_tray_menu_that_was_open_while_the_helper_was_ended()
    {
        Before(false);
        using var m = Shell("tb-menu");
        var row = m.OpenTray(PutBackRow);
        EndHelper(m);
        m.ClickInTray(row, PutBackRow);
        Restored(m);
        IsBack(m, "after Put Windows back from the menu that was open");
        Assert.IsFalse(m.Proc.HasExited, "Mantle was to stay open");
    }

    [TestMethod, Timeout(300000)]
    public void Quit_brings_the_taskbar_up_also_after_the_helper_was_ended_twice()
    {
        Before(false);
        using var m = Shell("tb-quit");
        EndHelper(m);
        EndHelper(m);
        m.Quit();
        Assert.IsTrue(m.Proc.HasExited, "Mantle still runs after --quit");
        IsBack(m, "after Quit");
    }

    [TestMethod, Timeout(300000)]
    public void A_taskbar_its_owner_keeps_on_auto_hide_stays_there()
    {
        Before(true);
        using var m = Shell("tb-owner");
        EndHelper(m);
        PutBack(m);
        bool changed = Host.Until(() => !Win32.TaskbarOnAutoHide(), 4000);
        Say("after Put Windows back");
        Assert.IsFalse(changed, "the owner's auto-hide was turned off by Put Windows back. The note: " + Note(m));
        m.Quit();
        Assert.IsTrue(m.Proc.HasExited, "Mantle still runs after --quit");
        changed = Host.Until(() => !Win32.TaskbarOnAutoHide(), 4000);
        Say("after Quit");
        Assert.IsFalse(changed, "the owner's auto-hide was turned off by Quit. The note: " + Note(m));
    }

    [TestMethod, Timeout(300000)]
    public void The_taskbar_comes_up_also_when_Windows_Explorer_was_ended_after_the_helper()
    {
        Before(false);
        using var m = Shell("tb-explorer");
        EndHelper(m);
        EndExplorer(m);
        PutBack(m);
        IsBack(m, "after Put Windows back");
    }
}
