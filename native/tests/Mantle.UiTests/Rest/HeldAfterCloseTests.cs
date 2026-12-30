using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.Files;
using Mantle.UiTests.Settings;
using Mantle.UiTests.TaskManager;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Rest;

/// <summary>
/// A screen reader still holds pieces of a window when that window closes, and lets go of them a moment later: Mantle stays. It
/// ended there, because the hidden caption buttons of the window were freed while they were still held (CaptionWatch.cs).
/// </summary>
[TestClass]
public class HeldAfterCloseTests
{
    const int Rounds = 4;

    [TestMethod]
    public void Mantle_outlives_held_pieces_of_a_closed_Task_Manager()
    {
        using var r = new TaskRun("held");
        Go(r.App, r.Open, () => r.Win, () => r.Click("taskmgr.close"), r.Log);
    }

    [TestMethod]
    public void Mantle_outlives_held_pieces_of_a_closed_Settings()
    {
        using var k = new SettingsRig("settings-held", "dark");
        k.Open();
        Go(k.App, k.Open, () => k.W, () => k.Press("settings.close", scroll: false), () => k.Log);
    }

    [TestMethod]
    public void Mantle_outlives_held_pieces_of_a_closed_Files()
    {
        using var r = new FilesRun("held");
        Go(r.App, r.Open, () => r.Win, () => r.Click("files-close"), r.AppLog);
    }

    /// The first round's window is open already.
    static void Go(BarApp app, Action open, Func<AutomationElement> win, Action close, Func<string> log)
    {
        for (int n = 1; n <= Rounds; n++)
        {
            if (n > 1) open();
            IntPtr h = win().Properties.NativeWindowHandle.Value;
            var held = new List<object>();
            Collect();
            Hold(win(), held);
            Assert.IsTrue(held.Count > 1, "nothing of the window could be held");
            close();
            Assert.IsTrue(Host.Until(() => !Win32.IsWindow(h), 8000), $"round {n}: the closed window was not taken down");
            held.Clear();
            Collect();
            Assert.IsTrue(Lives(app), $"round {n}: Mantle ended when pieces of its closed window were let go of; its log ends with:\n{string.Join('\n', log().Split('\n').TakeLast(12))}");
        }
    }

    /// Not inlined, so nothing but the list holds them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Hold(AutomationElement win, List<object> held)
    {
        held.AddRange(win.FindAllChildren());                               // the caption buttons are one of these
        held.AddRange(win.FindAllDescendants());
    }

    static void Collect() { for (int i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } }

    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint ms, out IntPtr result);
    /// A process that crashed is still there while its dump is written, so its bar is asked for an answer too.
    static bool Lives(BarApp app)
    {
        if (Host.Until(() => app.Proc.HasExited, 800)) return false;
        var bar = Win32.WindowsOf(app.Proc.Id, "Mantle top bar");
        return bar.Count > 0 && SendMessageTimeoutW(bar[0], 0, 0, 0, 0, 6000, out _) != 0;
    }
}
