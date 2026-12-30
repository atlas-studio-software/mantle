using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// Mantle starts while something full screen is in front: the bar's window is not made ready for keys then (that takes the
/// front for a moment, enough to throw a game out). Once the full-screen window is gone and the bar is clicked, its keys work
/// all the same.
public partial class TopBarSurfaceTests
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool AllowSetForegroundWindow(int pid);

    [TestMethod]
    public void Started_under_a_full_screen_window_the_bar_leaves_it_in_front_and_still_takes_keys_later()
    {
        const string held = "topbar: not made ready for keys yet: a full-screen app is in front", keysGo = "topbar: window activated; keys go to ";
        Win32.DpiAware();
        var fx = new Host.Fixture("Mantle full-screen fixture", 200, 200, Host.Fixture.Native);
        try
        {
            FrameProbe.MakeFullscreen(fx.Hwnd);
            FrameProbe.CursorAway();
            using (var before = new ForegroundGuard("topbar-held", fx.Proc.Id)) before.Front(fx.Hwnd, "the full-screen fixture could not take the foreground");
            int lost = fx.LostFront;
            AllowSetForegroundWindow(-1);   // whoever asks may have the front: a refusal by Windows would hide the fault
            using var app = Launch("topbar-held");
            Host.LogContains(() => app.Log, held, "the bar did not wait for the full-screen window to go", 15000);
            Host.LogContains(() => app.Log, "topbar: shown (", "the feature never showed the bar", 15000);
            Thread.Sleep(1000);
            using var guard = new ForegroundGuard("topbar-held", app.Proc.Id, fx.Proc.Id);
            guard.Require(fx.LostFront == lost, $"the start took the front from the full-screen window {fx.LostFront - lost} times. Log:\n" + Tail(app.Log));
            Assert.IsFalse(app.Log.Contains("topbar: primed:", StringComparison.Ordinal), "the bar was made ready for keys under the full-screen window. Log:\n" + Tail(app.Log));

            fx.Dispose();
            IntPtr bar = Bar(app);
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(bar), 8000), "the bar is not up after the full-screen window went. Log:\n" + Tail(app.Log));
            Thread.Sleep(1000);
            bool frontBefore = Win32.GetForegroundWindow() == bar;
            int acts = Count(app.Log, keysGo);
            var cell = Find(Host.Uia.FromHandle(bar), "topbar.stat.cpu").BoundingRectangle;
            ZOrder.Click(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
            Host.LogContains(() => app.Log, "topbar: stat pressed: cpu (open;", "a real click on CPU did not open its dropdown", 4000);
            Assert.IsTrue(app.Log.Contains("topbar: made ready for keys as it was pressed", StringComparison.Ordinal) || app.Log.Contains("topbar: primed:", StringComparison.Ordinal),
                "the bar was never made ready for keys. Log:\n" + Tail(app.Log));
            if (!frontBefore) guard.Require(Host.Until(() => Count(app.Log, keysGo) > acts, 4000), "the clicked bar never said where its keys go. Log:\n" + Tail(app.Log));
            FrameProbe.Tap(0x27);
            guard.Require(Host.Until(() => app.Log.Contains("topbar: key: ArrowRight", StringComparison.Ordinal), 4000), "ArrowRight never arrived. Log:\n" + Tail(app.Log));
            FrameProbe.Tap(0x1B);
            Host.LogContains(() => app.Log, "topbar: menu closed (Escape;", "Escape did not close the menu", 4000);
        }
        finally { fx.Dispose(); }
    }
}
