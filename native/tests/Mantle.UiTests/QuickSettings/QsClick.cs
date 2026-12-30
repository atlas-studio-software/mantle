using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.QuickSettings;

/// <summary>
/// The real click of the quick-settings tests (QuickSettingsTilesTests, CornersRowTests), with GlassTests.ClickEl's guard
/// (r3-all fix t_c24578, under the CEO's limits). The runner's own taskbar (auto-hidden) stays up while it holds the
/// foreground and then lies over Mantle's bar, so a click there reaches it and Mantle hears nothing (runs 43833241748,
/// 46519094348: "quick settings did not open", "More settings did not open", no press in the app's log).
/// <list type="bullet">
/// <item>Before every click: the point must be the app's own window (the element's process). If it is not, the runner's
/// taskbar is taken off the bar (Win32.TaskbarAutoHide) and the point waited for; still covered = a FAIL, by name.</item>
/// <item><see cref="Until"/>: when the click is not heard, the guard looks for the evidence that ANOTHER window took it
/// (the point was another process's window at the click, or is now; or the foreground moved to another process's
/// window). Only with that evidence logged does it retry, AT MOST ONCE. A click that landed on the app and did nothing
/// is never retried: it fails.</item>
/// </list>
/// Every decision is printed as a "qs click guard:" line in the test's output.
/// </summary>
internal static class QsClick
{
    /// A guarded real click on the element's centre (no outcome to wait for: the caller checks it).
    public static void Click(AutomationElement e, string? what = null)
    {
        Press(e, what);
        Thread.Sleep(350);
    }

    /// The same guarded real click with no settle after it, for callers that keep their own timing
    /// (OlderSurfacesThemeFlipTests' bar clicks, lane now-live).
    public static void Press(AutomationElement e, string? what = null)
    {
        var (at, pid, name) = Aim(e, what);
        Uncover(at, pid, name);
        ZOrder.Click(at.X, at.Y);
    }

    /// <summary>A guarded real click that must make <paramref name="heard"/> true within <paramref name="ms"/>: true once
    /// it is. Not heard: one retry only when the guard has logged that another window took the click; else false.</summary>
    public static bool Until(AutomationElement e, Func<bool> heard, int ms, string? what = null)
    {
        var (at, pid, name) = Aim(e, what);
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            Uncover(at, pid, name);
            var hitAt = Owner(WindowFromPoint(at));
            IntPtr fgBefore = GetForegroundWindow();
            ZOrder.Click(at.X, at.Y);
            if (Host.Until(heard, ms))
            {
                if (attempt > 1) Console.WriteLine($"qs click guard: {name}: heard on the retry");
                return true;
            }
            var hitNow = Owner(WindowFromPoint(at));
            IntPtr fgAfter = GetForegroundWindow();
            var front = Owner(fgAfter);
            bool hitOther = hitAt.Pid != (uint)pid || hitNow.Pid != (uint)pid;
            bool frontMoved = fgAfter != fgBefore && front.Pid != (uint)pid;
            string evidence = $"under {at} at the click: {hitAt.Say}; under it now: {hitNow.Say}; in front before: {Owner(fgBefore).Say}, after: {front.Say}";
            if (!(hitOther || frontMoved))
            {
                Console.WriteLine($"qs click guard: {name}: NOT heard in {ms} ms and the click landed on the app ({evidence}): no retry, this is a failure");
                return false;
            }
            if (attempt == 2)
            {
                Console.WriteLine($"qs click guard: {name}: NOT heard on the retry either; another window took it again ({evidence}): no more retries");
                return false;
            }
            Console.WriteLine($"qs click guard: {name}: NOT heard in {ms} ms; another window took the click ({(hitOther ? "the point was not the app's" : "the foreground moved to another app")}: {evidence}); taking the runner's taskbar off and retrying ONCE");
            Win32.TaskbarAutoHide(true);
        }
        return false;
    }

    static (Point At, int Pid, string Name) Aim(AutomationElement e, string? what)
    {
        int pid = e.Properties.ProcessId.ValueOrDefault;
        string name = what ?? (e.Properties.AutomationId.ValueOrDefault is { Length: > 0 } id ? id : e.Name);
        // something scrolled out of view has no place: its "centre" is the screen's top left corner, and a click there is
        // a click outside the panel
        Rectangle r = default;
        if (!Host.Until(() => (r = e.BoundingRectangle) is { Width: > 0, Height: > 0 }, 3000))
            Assert.Fail($"{name} has no place on the screen (is it scrolled out of view?): a click would land somewhere else");
        return (new Point(r.Left + r.Width / 2, r.Top + r.Height / 2), pid, name);
    }

    /// The guard alone, at a screen point (lane now-live, for clicks that are not an element's centre: the strip tests'
    /// right and middle clicks, a drag's press): the point must be the app's (<paramref name="pid"/>) window; if the
    /// runner's shell covers it, the shell is let go and the taskbar taken off the bar; still covered = a FAIL, by name.
    public static void Clear(Point at, int pid, string name) => Uncover(at, pid, name);

    /// GlassTests.ClickEl's guard: the click must land on the app's window, never the runner's taskbar over it.
    static void Uncover(Point at, int pid, string name)
    {
        var o = Owner(WindowFromPoint(at));
        if (o.Pid == (uint)pid) return;
        Console.WriteLine($"qs click guard: {name}: {at} is under {o.Say} before the click; taking the runner's taskbar off the bar");
        LetGo(name);
        Win32.TaskbarAutoHide(true);
        if (!Host.Until(() => Owner(WindowFromPoint(at)).Pid == (uint)pid, 3000, 100))
            Assert.Fail($"{name} at {at} is covered by {Owner(WindowFromPoint(at)).Say} (in front: {Owner(GetForegroundWindow()).Say}): the click would not reach the app");
        Console.WriteLine($"qs click guard: {name}: {at} is the app's now");
    }

    /// Lane now-live (run g_e5f4c2): an auto-hidden taskbar stays up while the shell holds the foreground, and that
    /// includes its own flyouts ("Show hidden icons" was open in that run's picture). Win32.TaskbarAutoHide hands the
    /// foreground to the desktop only when the taskbar window itself holds it, so with a flyout in front it did nothing.
    /// When the shell (the taskbar's process) holds the foreground: Esc closes its flyout, then the desktop (Progman) is
    /// given the foreground. The desktop is given it through ZOrder.Foreground, not a click on the screen: in a --test run
    /// Mantle's desktop layer is an ordinary window, so a click "on the desktop" could land on the app.
    /// EM t_123888 (the WDE's run 47014222279): the shell is more than explorer. Windows' own Quick settings
    /// ('Quick settings' [ControlCenterWindow]) runs in ShellHost, Search in SearchHost; with either in front the taskbar
    /// stayed up and the panel lay over the bar. The shell's windows are known by process name or by window class.
    /// Nothing is ever closed or ended here: only Esc to the shell's own window in front, then the desktop's foreground.
    static void LetGo(string name)
    {
        IntPtr fg = GetForegroundWindow();
        IntPtr desk = FindWindowW("Progman", null);
        if (fg == IntPtr.Zero || GetAncestor(fg, 2) == desk || !IsShell(fg)) return;   // not the shell's, or already the desktop
        var f = Owner(fg);
        Console.WriteLine($"qs click guard: {name}: the shell holds the foreground ({f.Say} {ProcName(f.Pid)}): Esc, then the desktop");
        FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
        Thread.Sleep(150);
        if (desk != IntPtr.Zero) ZOrder.Foreground(desk);
    }

    /// <summary>
    /// Before each test (TestClassAttribute): Windows' notification centre that a click of an earlier test opened stands over
    /// the screen's bottom right corner until something closes it, and took the clicks of 25 tests in one run. It is found by its
    /// process, in front or not, and closed: Esc in it, then, if it still stands, its process is ended (Windows starts it again
    /// by itself). Only on a cloud runner: never on a PC somebody uses, and Mantle itself has nothing like it. Says what it did.
    /// True = none stands open now.
    /// </summary>
    public static bool CloseStanding(string test)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) return true;
        IntPtr h = Standing();
        if (h == IntPtr.Zero) return true;
        var o = Owner(h);
        ZOrder.Foreground(h);
        if (GetAncestor(GetForegroundWindow(), 2) == h) FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
        string how = "Esc";
        if (!Host.Until(() => Standing() == IntPtr.Zero, 1500, 50))
        {
            how = "its process ended";
            try { using var p = System.Diagnostics.Process.GetProcessById((int)o.Pid); if (ProcName(o.Pid) == StandingProc) p.Kill(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { how = "its process could not be ended: " + e.GetType().Name; }
            Host.Until(() => Standing() == IntPtr.Zero, 3000, 50);
        }
        bool gone = Standing() == IntPtr.Zero;
        Console.WriteLine($"SHELL-STOOD-OPEN before {test}: {o.Say}, left by an earlier test: {(gone ? "closed" : "STILL OPEN")} ({how})");
        return gone;
    }

    const string StandingProc = "ShellExperienceHost";

    /// A window of the notification centre's process that is really on the screen (a closed one stays, cloaked). FindWindowEx,
    /// because EnumWindows leaves the shell's own windows out.
    internal static IntPtr Standing()
    {
        for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero;)
        {
            if (!Win32.IsWindowVisible(h) || (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0)) continue;
            GetWindowThreadProcessId(h, out uint pid);
            if (ProcName(pid) == StandingProc) return h;
        }
        return IntPtr.Zero;
    }

    /// The Windows shell's processes (explorer: the taskbar and its flyouts; ShellHost: Quick settings on Windows 11 24H2;
    /// SearchHost: Search; StartMenuExperienceHost: Start; ShellExperienceHost: the notification centre and, before 24H2,
    /// Quick settings) and its window classes (the taskbars, Quick settings, the hidden-icons flyout on 11 and 10).
    static readonly string[] ShellProcs = { "explorer", "ShellHost", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost" };
    static readonly string[] ShellClasses = { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "ControlCenterWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow" };

    static bool IsShell(IntPtr h)
    {
        IntPtr top = GetAncestor(h, 2);
        if (top == IntPtr.Zero) return false;
        var cls = new StringBuilder(128);
        GetClassNameW(top, cls, cls.Capacity);
        if (ShellClasses.Contains(cls.ToString())) return true;
        GetWindowThreadProcessId(top, out uint pid);
        return ShellProcs.Contains(ProcName(pid), StringComparer.OrdinalIgnoreCase);
    }

    static string ProcName(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (ArgumentException) { return "?"; }
        catch (InvalidOperationException) { return "?"; }
    }

    /// The top-level window of <paramref name="h"/>: its process, and words for the log (title, class, pid).
    static (uint Pid, string Say) Owner(IntPtr h)
    {
        IntPtr top = h == IntPtr.Zero ? IntPtr.Zero : GetAncestor(h, 2);
        if (top == IntPtr.Zero) return (0, "no window");
        GetWindowThreadProcessId(top, out uint pid);
        var cls = new StringBuilder(128);
        GetClassNameW(top, cls, cls.Capacity);
        return (pid, $"'{Win32.Title(top)}' [{cls}] (pid {pid})");
    }

    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out int value, int size);
}
