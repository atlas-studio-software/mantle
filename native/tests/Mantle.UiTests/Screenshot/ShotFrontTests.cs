using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.WindowClose;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Screenshot;

/// <summary>
/// The capture overlay over an app that is slow to let go of the front, as a full-screen game is that first gives the screen
/// back. The bar and everything else of Mantle's stood still for as long as that took, because the front was asked for on the
/// UI thread. The one class whose --test overlay takes the keyboard (MANTLE_SHOT_TEST_KEYS).
/// </summary>
[TestClass]
public sealed class ShotFrontTests
{
    const int SlowMs = 600;

    [TestCleanup]
    public void Cleanup() { ShotCardApp.Away(); Host.KillAll(); }

    [TestMethod]
    public void An_app_that_is_slow_to_give_the_front_away_holds_nothing_of_Mantles_up_and_the_overlay_gets_the_keys()
    {
        using var app = new ShotApp("shot-front", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_KEYS"] = "1" });
        var s = app.Screen;
        using var slow = new PlainWindow(Color.DarkSlateBlue, new Rectangle(s.X + 200, s.Y + 200, 600, 400));
        slow.Show();
        var mid = new Point(s.X + 500, s.Y + 400);
        ShotApp.MoveTo(mid);
        for (int round = 1; round <= 2; round++)
        {
            Mouse.Click(mid);
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == slow.Hwnd, 3000), $"round {round}: the slow app is in front before the chord");
            int from = app.Log.Length;
            slow.OnLeft = () => Thread.Sleep(SlowMs);
            app.Open();
            Assert.AreEqual(app.Shown(), Win32.GetForegroundWindow(), $"round {round}: the overlay is in front");
            string log = app.Log[from..];
            var came = Regex.Match(log, @"came up in (\d+) ms: .*the UI thread was held (\d+) ms.*");
            Console.WriteLine($"SHOT-FRONT round {round}: {came.Value.Trim()}");
            var held = Regex.Matches(log, @"its ""[^""]*reveal"" handler held the UI thread (\d+) ms").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            Assert.IsTrue(Host.Until(() => slow.OnLeft == null, 3000), $"round {round}: the slow app was told that it lost the front; the log's end:\n{app.Tail()}");
            Assert.IsTrue(came.Success, $"round {round}: a slow opening is written down part by part; the log's end:\n{app.Tail()}");
            Assert.IsTrue(held.All(ms => ms < SlowMs / 3), $"round {round}: showing the overlay never waits for the app in front (held {string.Join(", ", held)} ms); the log's end:\n{app.Tail()}");
            Keyboard.Type(VirtualKeyShort.ESCAPE);                 // no click first: the keys are the overlay's by themselves
            app.Gone($"round {round}: Esc");
        }
    }
}
