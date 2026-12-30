// THROWAWAY (lane n-keys): the first press on a bar that was never activated. Prints, never fails. Never merged.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

public partial class LauncherTests
{
    [TestMethod]
    [DataRow("asis", 1)] [DataRow("asis", 2)] [DataRow("asis", 3)] [DataRow("uncover", 1)] [DataRow("uncover", 2)] [DataRow("uncover", 3)] [DataRow("taskbar", 1)] [DataRow("taskbar", 2)]
    [DataRow("old", 1)] [DataRow("old", 2)] [DataRow("ztray", 1)] [DataRow("zdesk", 1)]
    public void Probe_the_first_press_on_the_bar(string how, int turn)
    {
        void P(string s) => Console.WriteLine($"press {how}{turn}: {s}");
        P("before the start: in front " + Win32.ClassOf(Win32.GetForegroundWindow()));
        if (how is "ztray" or "zdesk") P("put in front before the start: " + ZOrder.Foreground(FindWindowW(how == "ztray" ? "Shell_TrayWnd" : "Progman", null)));
        using var r = Rig.Up("uitest-press-probe", open: false, env: new() { ["MANTLE_TEST_KEYPROBE"] = how[0] == 'z' ? "z" : "x", ["MANTLE_TEST_OLDSHOW"] = how == "old" ? "1" : "" });
        if (how[0] == 'z') Thread.Sleep(7000);
        else try
        {
            IntPtr barH = Win32.WindowsOf(r.App.Proc.Id, BarApp.WindowTitle)[0], tb = FindWindowW("Shell_TrayWnd", null);
            var at = Mid(Host.Until(() => Host.Uia.FromHandle(barH).FindFirstDescendant(cf => cf.ByAutomationId("bar.start")), 8000)!);
            string Say()
            {
                IntPtr u = GetAncestor(WindowFromPoint(at), 2), f = Win32.GetForegroundWindow();
                return $"under Start: {(u == barH ? "THE BAR" : Win32.ClassOf(u) + " '" + Win32.Title(u) + "'")}; in front: {(f == barH ? "THE BAR" : Win32.ClassOf(f) + " '" + Win32.Title(f) + "'")}; bar above the taskbar: {ZOrder.IsAbove(barH, tb)}; bar topmost {ZOrder.IsTopmost(barH)}, taskbar topmost {ZOrder.IsTopmost(tb)}";
            }
            P("at the start: " + Say());
            if (how == "taskbar") { P("the taskbar put in front: " + ZOrder.Foreground(tb)); Thread.Sleep(500); P(Say()); }
            if (how == "uncover") { Uncover(r, at); P("uncovered: " + Say()); }
            for (int i = 1; i <= 3 && !r.Up_; i++)
            {
                int heard = r.Times("bar: probe: XAML heard a press");
                PointTo(at); ZOrder.Click(at.X, at.Y);
                bool up = Host.Until(() => r.Up_, 3000);
                P($"click {i}: heard by the bar's XAML: {r.Times("bar: probe: XAML heard a press") - heard}; launcher up: {up}; {Say()}");
                if (!up) { Uncover(r, at); P("uncovered: " + Say()); }
            }
        }
        catch (Exception e) { P("stopped: " + e.GetType().Name + " " + e.Message.Split('\n')[0]); }
        foreach (var l in r.Log.Split('\n').Where(l => l.Contains("keyprobe:") || l.Contains("zprobe:") || l.Contains("old show") || l.Contains("bar: probe") || l.Contains("pressed before") || l.Contains("launcher: shown") || l.Contains("frame:")).Take(60)) Console.WriteLine("  app: " + l.Trim());
    }
}
