using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// Windows' taskbar is an always-on-top window like the bar, and of two such windows the one raised last is above. The top bar
/// used to take the front once while Mantle started and hand it back; when the taskbar was the one in front, that raised it over
/// the bar that was already up, which then took no click (runs 20261230-012134-bec655 and 20261230-015018-36464e). Nothing does
/// that any more, but a click on the taskbar or Explorer itself can raise it too. So a bar that is up for good is watched for good (BarWindow.Frame.cs,
/// Mantle.Core BarCover): covered by the taskbar it goes back on top, and that never takes the front.
[TestClass]
public sealed class BarOnTopTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

    [TestCleanup]
    public void Cleanup()
    {
        Host.KillAll();
        ZOrder.Foreground(FindWindowW("Progman", null));   // the next test does not start with the taskbar in front
    }

    const string Covered = "covered by a Shell_TrayWnd window): the bar is on top again";

    [TestMethod]
    public void The_Windows_taskbar_in_front_does_not_stay_over_the_bar_and_the_bar_never_takes_the_front()
    {
        Host.Guard();   // it moves the Windows taskbar
        Win32.DpiAware();
        IntPtr tray = FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) Assert.Inconclusive("this PC has no Windows taskbar (Shell_TrayWnd), so nothing can cover the bar");
        FrameProbe.CursorAway();
        using var guard = new ForegroundGuard("bar-on-top", Win32.PidOf(tray));
        guard.Front(tray, "the Windows taskbar could not be put in front");
        // an auto-hidden taskbar (Win32.TaskbarAutoHide) comes up and stays up while it holds the front; when it
        // did not come up by itself (run 20261230-051108-d6ee1e) it is brought up: auto-hide off, and on again while it has the front
        if (!Host.Until(Win32.TaskbarUp, 3000)) BringUp("before the start");
        string dir = FrameProbe.NewDir("bar-on-top");
        using var app = BarApp.Launch("bar-on-top", extra: new[] { "--bench-out=" + dir });
        guard.Own(app.Proc.Id);
        var start = app.Find("bar.start").BoundingRectangle;
        int x = start.Left + start.Width / 2, y = start.Top + start.Height / 2;
        string Tail() => string.Join("\n", FrameProbe.Log(dir).Split('\n').TakeLast(30));
        int Raises() => FrameProbe.Count(dir, Covered);

        // whether the start alone puts the taskbar over the bar is said and not asked for
        bool itself = Host.Until(() => Raises() > 0 || ZOrder.IsAbove(tray, app.Hwnd), 3000);
        Console.WriteLine("bar on top: at the start the taskbar " + (itself ? "went over the bar by itself" : "stayed under the bar"));
        OnTop("after the start");
        Over("at the start");

        // and again later, whenever the taskbar comes to the front over a bar that has been up for a while
        guard.Front(FindWindowW("Progman", null), "the desktop could not be put in front");
        int before = Raises();
        guard.Front(tray, "the Windows taskbar could not be put in front a second time");
        bool again = Host.Until(() => Raises() > before || ZOrder.IsAbove(tray, app.Hwnd), 3000);
        Console.WriteLine("bar on top: the taskbar came to the front a second time and " + (again ? "went over the bar by itself" : "stayed under the bar"));
        OnTop("after the taskbar came to the front again");
        Over("in front again");
        Console.WriteLine("bar on top: raises: " + string.Join(" | ", FrameProbe.Log(dir).Split('\n').Where(l => l.Contains("bar raise (", StringComparison.Ordinal)).Select(l => l.Trim())));

        void BringUp(string when)
        {
            Win32.TaskbarAutoHide(false);
            bool shown = Host.Until(Win32.TaskbarUp, 5000);
            guard.Front(tray, $"{when}: the Windows taskbar could not be put in front after it came up");
            Win32.TaskbarAutoHide(true, handOff: false);
            Console.WriteLine($"bar on top: {when} the taskbar was not up by itself; with auto-hide off it " + (shown ? "came up" : "did not come up"));
            if (!Host.Until(Win32.TaskbarUp, 3000)) Assert.Inconclusive($"{when}: the Windows taskbar holds the front and stays off the screen, so it cannot cover the bar");
        }

        // The fault made on purpose: the taskbar raised in place, by its own thread as Explorer does it (ASYNCWINDOWPOS hands the
        // raise to the thread the window belongs to). It counts only when it was seen over the bar, or the bar says it was.
        // Windows slides an auto-hidden taskbar off the screen once the front goes elsewhere (run 20261230-105955-17b236); raised
        // there it is over nothing, so it is brought up first. What the bar does about that is not counted.
        void Over(string when)
        {
            if (!Win32.TaskbarUp()) BringUp(when);
            int had = Raises();
            guard.Require(SetWindowPos(tray, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x4013 /* NOSIZE | NOMOVE | NOACTIVATE | ASYNCWINDOWPOS */), $"{when}: the taskbar could not be raised (error {Marshal.GetLastWin32Error()})");
            if (!Host.Until(() => Win32.TaskbarUp() && ZOrder.IsAbove(tray, app.Hwnd) || Raises() > had, 5000)) Assert.Inconclusive($"{when}: the raised taskbar was never over the bar, so this test cannot see the fault. Log:\n" + Tail());
            OnTop($"{when}, after the taskbar was raised");
            Console.WriteLine($"bar on top: {when} the taskbar was raised over the bar; raises by the bar since: {Raises() - had}");
        }

        // steadily, not for a moment between two raises: two seconds without a break. A taskbar that is off the screen may be
        // above the bar in the window order: it covers nothing there, and the bar rightly leaves it.
        void OnTop(string when)
        {
            DateTime since = DateTime.UtcNow;
            string fault = "";   // the last one seen
            bool steady = Host.Until(() =>
            {
                IntPtr over = FrameProbe.TopAt(x, y);
                bool up = Win32.TaskbarUp();
                string now = over != app.Hwnd ? $"a click on Start goes to a {Win32.ClassOf(over)} window \"{Win32.Title(over)}\", not to the bar"
                    : up && !ZOrder.IsAbove(app.Hwnd, tray) ? "a click on Start goes to the bar, but the taskbar is above the bar in the window order" : "";
                if (now != "") { since = DateTime.UtcNow; fault = $"{now} (the taskbar was {(up ? "up" : "off the screen")})"; }
                return DateTime.UtcNow - since > TimeSpan.FromSeconds(2);
            }, 10000);
            guard.Require(steady, $"{when}: {fault}. Log:\n" + Tail());
            // Windows itself may give the front on, to its own desktop for one; what is promised is that Mantle never takes it
            IntPtr front = Win32.GetForegroundWindow();
            if (front != tray) Console.WriteLine($"bar on top: {when} the front is no longer the taskbar's but " + (front == IntPtr.Zero ? "nobody's" : $"a {Win32.ClassOf(front)} window's of process {Win32.PidOf(front)} (Mantle is {app.Proc.Id})"));
            guard.Require(Win32.PidOf(front) != app.Proc.Id, $"{when}: Mantle took the front, with a {Win32.ClassOf(front)} window. Log:\n" + Tail());
        }
    }
}
