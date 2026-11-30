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
        var (at, pid, name) = Aim(e, what);
        Uncover(at, pid, name);
        ZOrder.Click(at.X, at.Y);
        Thread.Sleep(350);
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
        var r = e.BoundingRectangle;
        int pid = e.Properties.ProcessId.ValueOrDefault;
        string name = what ?? (e.Properties.AutomationId.ValueOrDefault is { Length: > 0 } id ? id : e.Name);
        return (new Point(r.Left + r.Width / 2, r.Top + r.Height / 2), pid, name);
    }

    /// GlassTests.ClickEl's guard: the click must land on the app's window, never the runner's taskbar over it.
    static void Uncover(Point at, int pid, string name)
    {
        var o = Owner(WindowFromPoint(at));
        if (o.Pid == (uint)pid) return;
        Console.WriteLine($"qs click guard: {name}: {at} is under {o.Say} before the click; taking the runner's taskbar off the bar");
        Win32.TaskbarAutoHide(true);
        if (!Host.Until(() => Owner(WindowFromPoint(at)).Pid == (uint)pid, 3000, 100))
            Assert.Fail($"{name} at {at} is covered by {Owner(WindowFromPoint(at)).Say}: the click would not reach the app");
        Console.WriteLine($"qs click guard: {name}: {at} is the app's now");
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
}
