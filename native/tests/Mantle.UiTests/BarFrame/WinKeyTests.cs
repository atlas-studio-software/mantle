using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// Win+N and Win+A in the real app, from the event the sidecar's hook ends in (App.xaml.cs OnWinKey). A test run never puts
/// up that hook, so a second start's --test-chord stands in for the key.
[TestClass]
public sealed class WinKeyTests
{
    [TestCleanup]
    public void Cleanup() { FrameProbe.CursorAway(); Host.KillAll(); }

    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 25))); }

    static (BarApp App, string Dir) Launch(string tag, bool hover = false)
    {
        string dir = FrameProbe.NewDir(tag);
        var env = new Dictionary<string, string>
        {
            ["MANTLE_TEST_NOTIFS"] = Notifications.NotificationsTests.Toasts(),
            ["MANTLE_TEST_QS"] = QuickSettings.QuickSettingsTests.Fixture,
        };
        if (hover) env["MANTLE_TEST_HOVER"] = "1";
        var app = BarApp.Launch(tag, "light", wait: !hover, env: env, extra: new[] { "--bench-out=" + dir });
        // the window is up before the host is: a key asked for sooner has nobody to hear it
        Assert.IsTrue(FrameProbe.LogHas(dir, "notifs: the bar listens for Win+N and Win+A", 15000), "the bar never listened for the two keys. Log:\n" + Tail(dir));
        return (app, dir);
    }

    static void Press(BarApp app, string chord)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", "--test-chord=" + chord }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = System.Diagnostics.Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + chord + ") did not exit in 15 s");
        Assert.AreEqual(0, p.ExitCode, "the second start (" + chord + ") was not handed on to the first");
    }

    static bool Up(BarApp app, string popup) => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: " + popup));

    [TestMethod]
    public void Win_N_opens_the_notification_centre_and_closes_it()
    {
        var (app, dir) = Launch("winkey-n");
        using var _ = app;
        Press(app, "Win+N");
        Assert.IsTrue(Host.Until(() => Up(app, "Notifications"), 5000), "Win+N did not open the notification centre. Log:\n" + Tail(dir));
        Press(app, "Win+N");
        Assert.IsTrue(Host.Until(() => !Up(app, "Notifications"), 5000), "a second Win+N did not close it. Log:\n" + Tail(dir));
    }

    [TestMethod]
    public void Win_A_opens_quick_settings_over_an_open_centre_and_closes_it()
    {
        var (app, dir) = Launch("winkey-a");
        using var _ = app;
        Press(app, "Win+N");
        Assert.IsTrue(Host.Until(() => Up(app, "Notifications"), 5000), "Win+N did not open the notification centre. Log:\n" + Tail(dir));
        Press(app, "Win+A");
        Assert.IsTrue(Host.Until(() => Up(app, "Quick settings") && !Up(app, "Notifications"), 5000), "Win+A did not swap the centre for quick settings. Log:\n" + Tail(dir));
        Press(app, "Win+A");
        Assert.IsTrue(Host.Until(() => !Up(app, "Quick settings"), 5000), "a second Win+A did not close quick settings. Log:\n" + Tail(dir));
    }

    /// BAR-406: the bar is down in hover mode; a pop-up asked for by its key brings the bar up with it, and it goes down with it.
    [TestMethod]
    public void Win_A_on_a_hidden_bar_brings_the_bar_up_with_quick_settings()
    {
        FrameProbe.CursorAway();
        var (app, dir) = Launch("winkey-hidden", hover: true);
        using var _ = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "bar hidden: at rest", 15000), "the hover bar never said it was hidden at rest. Log:\n" + Tail(dir));
        IntPtr bar = FrameProbe.Find(app.Proc.Id, BarApp.WindowTitle);
        Assert.IsTrue(bar != IntPtr.Zero && !Win32.IsWindowVisible(bar), "the bar is up before the key");
        Press(app, "Win+A");
        Assert.IsTrue(Host.Until(() => Up(app, "Quick settings") && Win32.IsWindowVisible(bar), 5000), "Win+A did not bring up the hidden bar with quick settings. Log:\n" + Tail(dir));
        Press(app, "Win+A");
        Assert.IsTrue(Host.Until(() => !Up(app, "Quick settings") && !Win32.IsWindowVisible(bar), 5000), "the bar did not go down again with quick settings. Log:\n" + Tail(dir));
    }
}
