using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// The bar's window and the keyboard. It is shown without ever being put in front, also when something full screen is there at
/// the start, and it still hears its keys once it is clicked: never having been in front does not make a window deaf. Should its
/// keyboard focus ever lie on its frame or on nothing, it is brought back (Shell/Windows/KeysHome.cs).
public partial class TopBarSurfaceTests
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool AllowSetForegroundWindow(int pid);

    [TestMethod]
    public void Started_under_a_full_screen_window_the_bar_leaves_it_in_front_and_still_takes_keys_later()
    {
        const string keysGo = "topbar: window activated; keys go to ";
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
            Host.LogContains(() => app.Log, "topbar: shown (", "the feature never showed the bar", 15000);
            Thread.Sleep(1000);
            using var guard = new ForegroundGuard("topbar-held", app.Proc.Id, fx.Proc.Id);
            guard.Require(fx.LostFront == lost, $"the start took the front from the full-screen window {fx.LostFront - lost} times. Log:\n" + Tail(app.Log));
            Assert.AreEqual(0, Count(app.Log, keysGo), "the bar was activated under the full-screen window. Log:\n" + Tail(app.Log));

            fx.Dispose();
            IntPtr bar = Bar(app);
            Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(bar), 8000), "the bar is not up after the full-screen window went. Log:\n" + Tail(app.Log));
            Thread.Sleep(1000);
            bool frontBefore = Win32.GetForegroundWindow() == bar;
            int acts = Count(app.Log, keysGo);
            var cell = Find(Host.Uia.FromHandle(bar), "topbar.stat.cpu").BoundingRectangle;
            ZOrder.Click(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
            Host.LogContains(() => app.Log, "topbar: stat pressed: cpu (open;", "a real click on CPU did not open its dropdown", 4000);
            if (!frontBefore) guard.Require(Host.Until(() => Count(app.Log, keysGo) > acts, 4000), "the clicked bar never said where its keys go. Log:\n" + Tail(app.Log));
            FrameProbe.Tap(0x27);
            guard.Require(Host.Until(() => app.Log.Contains("topbar: key: ArrowRight", StringComparison.Ordinal), 4000), "ArrowRight never arrived. Log:\n" + Tail(app.Log));
            FrameProbe.Tap(0x1B);
            Host.LogContains(() => app.Log, "topbar: menu closed (Escape;", "Escape did not close the menu", 4000);
        }
        finally { fx.Dispose(); }
    }

    /// The bar is in front and its keyboard focus is taken off the window XAML reads from, on purpose. Then both roads home:
    /// Mantle puts the window in front (a pop-up, the launcher, a restored window), and a person presses in it. Each time the
    /// next key is heard; the output says whether Mantle's rule brought the keys back or WinUI had done it by then.
    [TestMethod]
    public void With_its_keyboard_focus_taken_away_the_bar_still_hears_its_keys_once_it_is_put_in_front_or_pressed()
    {
        const string home = "topbar: the keys now go to its content;", away = "mantle: test-surface keysaway:" + Title + ": ", raised = "mantle: test-surface raise:" + Title + ": ";
        Win32.DpiAware();
        using var app = Launch("topbar-keys-home");
        IntPtr bar = Up(app);
        var win = Host.Uia.FromHandle(bar);
        using var guard = new ForegroundGuard("topbar-keys-home", app.Proc.Id);
        bool Hears() { int had = Count(app.Log, "topbar: key trace: KeyDown Down "); FrameProbe.Tap(0x28); return Host.Until(() => Count(app.Log, "topbar: key trace: KeyDown Down ") > had, 4000); }
        void Press(string id, string says)
        {
            int had = Count(app.Log, says);
            var at = Find(win, id).BoundingRectangle;
            ZOrder.Click(at.Left + at.Width / 2, at.Top + at.Height / 2);
            Assert.IsTrue(Host.Until(() => Count(app.Log, says) > had, 4000), $"a real click on {id} did nothing. Log:\n" + Tail(app.Log));
        }
        void Verb(string verb, string says)
        {
            int had = Count(app.Log, says);
            Second(app, "light", "--test-surface=" + verb + ":" + Title);
            Assert.IsTrue(Host.Until(() => Count(app.Log, says) > had, 4000), $"\"{verb}\" was never done. Log:\n" + Tail(app.Log));
            Console.WriteLine(app.Log.Split('\n').Last(l => l.Contains(says, StringComparison.Ordinal)).Trim());
        }
        void TakenAway()
        {
            Verb("keysaway", away);
            string said = app.Log.Split('\n').Last(l => l.Contains(away, StringComparison.Ordinal));
            Assert.IsTrue(said.Contains("the keys go to no window", StringComparison.Ordinal) || said.Contains("the keys go to its frame", StringComparison.Ordinal), "the focus was not taken away: " + said.Trim());
            guard.Require(Win32.GetForegroundWindow() == bar, "the bar is not in front any more, so its keys prove nothing");
        }
        void Who(string road, int before) => Console.WriteLine($"{road}: the keys were brought home by " + (Count(app.Log, home) > before ? "Mantle's rule" : "WinUI itself, before the rule looked"));

        Press("topbar.stat.cpu", "topbar: stat pressed: cpu (open;");
        guard.Require(Host.Until(() => Win32.GetForegroundWindow() == bar, 3000), "the click did not put the bar in front");
        guard.Require(Hears(), "the clicked bar does not hear a key. Log:\n" + Tail(app.Log));

        TakenAway();
        Console.WriteLine("nothing done about it: the key " + (Hears() ? "still arrived" : "did NOT arrive"));

        TakenAway();
        int n = Count(app.Log, home);
        Verb("raise", raised);
        guard.Require(Hears(), "put in front, the bar hears no key. Log:\n" + Tail(app.Log));
        Who("raise", n);

        TakenAway();
        n = Count(app.Log, home);
        Press("topbar.title.app", "topbar: title pressed: app (open;");
        guard.Require(Hears(), "pressed, the bar hears no key. Log:\n" + Tail(app.Log));
        Who("press", n);
        Assert.IsFalse(app.Proc.HasExited, "the app exited");
    }
}
