using System.Diagnostics;
using System.Drawing;
using Mantle.UiTests.Clips;
using Mantle.UiTests.Files;
using Mantle.UiTests.Player;
using Mantle.UiTests.Settings;
using Mantle.UiTests.TaskManager;
using Mantle.UiTests.Wallpapers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.WindowClose;

/// <summary>A window of Mantle's that closes leaves nothing of itself on the screen: no white rectangle, no black one, only what
/// is behind it (WindowFrame.cs). Read off the composed screen by <see cref="CloseProbe"/>, with Windows' animation effects on, since the
/// hosted runners have them off and the fault was in the way out.</summary>
[TestClass]
public class WindowCloseTests : ClipsKit
{
    /// The rule the others are judged by, on windows of the test's own: one that turns into what is behind it and goes is let
    /// through, one that is white for a tenth of a second on its way out is not.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void A_white_moment_on_the_way_out_is_caught_and_a_clean_way_out_is_not(bool flash)
    {
        Host.Guard();
        using var moving = new WindowsAnimations(true);
        var at = new Rectangle(200, 160, 640, 420);
        if (!flash) PlainWindow.SayWhatMovingDoes();                       // printed, never judged
        // always-on-top, each over the one before
        using var window = new PlainWindow(Color.FromArgb(70, 74, 90), at, topmost: true);
        using var white = new PlainWindow(Color.White, at, topmost: true);
        using var clear = new PlainWindow(CloseProbe.Backdrop, at, topmost: true);
        window.Show();
        using var p = new CloseProbe(window.Hwnd, flash ? "control-white" : "control-clean");
        void Close()
        {
            if (flash) { white.Show(); Thread.Sleep(CloseProbe.Flash); }
            clear.Show();
            Thread.Sleep(150);
            white.Hide();
            window.Hide();
            clear.Hide();                                                  // from here on it is the probe's own colour that is read
        }
        if (!flash)
        {
            p.Closes(Close);
            Assert.IsFalse(p.Faded, "a window that went in one step was taken for one that fades");
            return;
        }
        string? said = null;
        try { p.Closes(Close); }
        catch (AssertFailedException e) { said = e.Message; }              // Inconclusive is not caught: it stays what it is
        StringAssert.Contains(said ?? "(it was let through)", "a white block at the", "a window that was white for a moment as it closed was not caught");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void Task_Manager_leaves_nothing_behind_and_opens_without_a_bare_frame(string theme)
    {
        using var moving = new WindowsAnimations(true);
        using var r = new TaskRun("leaves-" + theme, theme);
        Thread.Sleep(700);                                                 // the open motion ends
        using var p = new CloseProbe(r.Hwnd, "task-manager-" + theme);
        p.Closes(() => r.Click("taskmgr.close"));
        p.OpensAgain(r.Open, () => Win32.WindowsOf(r.App.Proc.Id, TaskRun.Title).FirstOrDefault());
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void Settings_leaves_nothing_behind_and_opens_without_a_bare_frame(string theme)
    {
        using var moving = new WindowsAnimations(true);
        using var k = new SettingsRig("settings-leaves-" + theme, theme);
        k.Open();
        using var p = new CloseProbe(k.Hwnd, "settings-" + theme);
        p.Closes(() => k.Press("settings.close", scroll: false));
        Assert.IsTrue(p.Faded, "Settings went off the screen in one step, without its fade");
        p.OpensAgain(k.Open, () => Win32.WindowsOf(k.App.Proc.Id, SettingsRig.Title).FirstOrDefault());
    }

    /// Alt+F4 twice: the second one ends the window in the middle of its fade.
    [TestMethod]
    public void A_window_closed_twice_shows_no_bare_frame_and_opens_again()
    {
        using var moving = new WindowsAnimations(true);
        using var k = new SettingsRig("settings-twice", "dark");
        k.Open();
        using var p = new CloseProbe(k.Hwnd, "settings-twice");
        IntPtr h = k.Hwnd;
        p.Closes(() =>
        {
            Win32.PostMessageW(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(80);
            Win32.PostMessageW(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }, cutShort: true);
        p.OpensAgain(k.Open, () => Win32.WindowsOf(k.App.Proc.Id, SettingsRig.Title).FirstOrDefault());
    }

    [TestMethod]
    public void The_player_leaves_nothing_behind_and_opens_without_a_bare_frame()
    {
        using var moving = new WindowsAnimations(true);
        using var r = new PlayerRun("leaves", x => x.Song("Zephyr one.m4a"));
        r.Open();
        Thread.Sleep(700);
        using var p = new CloseProbe(r.Hwnd, "player");
        p.Closes(() => r.Click("player.close"));
        Assert.IsTrue(p.Faded, "the player went off the screen in one step, without its fade");
        p.OpensAgain(() => r.Open(), () => r.Windows().FirstOrDefault());
    }

    /// The fade is waited for when the window closes; when Mantle itself quits nobody waits, and the window is still let go of properly.
    [TestMethod]
    public void Mantle_quits_with_the_player_open_and_does_not_wait_for_its_fade()
    {
        using var moving = new WindowsAnimations(true);
        using var r = new PlayerRun("quits", x => x.Song("Zephyr one.m4a"));
        r.Open();
        Thread.Sleep(700);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + r.App.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={r.App.Profile}", $"--user-data={ud}", "--quit" }) psi.ArgumentList.Add(a);
        var clock = Stopwatch.StartNew();
        using var ask = Host.Track(Process.Start(psi)!);
        Assert.IsTrue(r.App.Proc.WaitForExit(20000), "Mantle did not quit with its player open; log:\n" + r.Log());
        string log = r.Log();
        Console.WriteLine($"player at quit: Mantle was gone {clock.ElapsedMilliseconds} ms after it was asked");
        foreach (var l in log.Split('\n').Where(l => l.Contains("player", StringComparison.OrdinalIgnoreCase) || l.Contains("exit:", StringComparison.Ordinal)).TakeLast(25)) Console.WriteLine(l.Trim());
        int closed = log.LastIndexOf("closed: Mantle was asked to quit", StringComparison.Ordinal), gate = log.LastIndexOf("the UI gate is closed", StringComparison.Ordinal);
        Assert.IsTrue(closed >= 0, "the player's window was never let go of");
        Assert.IsTrue(gate > closed, "the player's window was still closing when the exit began");
        Assert.IsFalse(log.Contains("took too long", StringComparison.Ordinal), "something of the player's was waited for in vain");
    }

    [TestMethod]
    public void Files_leaves_nothing_behind_and_opens_without_a_bare_frame()
    {
        using var moving = new WindowsAnimations(true);
        using var r = new FilesRun("leaves", make: f => f.File("a.txt"));
        Thread.Sleep(700);
        using var p = new CloseProbe(r.Hwnd, "files");
        p.Closes(() => r.Click("files-close"));
        Assert.IsTrue(p.Faded, "Files went off the screen in one step, without its fade");
        p.OpensAgain(r.Open, () => Win32.WindowsOf(r.App.Proc.Id, FilesRun.Title).FirstOrDefault());
    }

    [TestMethod]
    public void Wallpapers_leaves_nothing_behind_and_opens_without_a_bare_frame()
    {
        using var moving = new WindowsAnimations(true);
        using var r = new WallsWindow("leaves", items: WallsWindow.Pictures(3));
        Thread.Sleep(700);
        r.Up.LayerAway();
        using var p = new CloseProbe(r.Hwnd, "wallpapers");
        p.Closes(() => r.Click("walls.close"));
        p.OpensAgain(r.Open, () => Win32.WindowsOf(r.Up.Proc.Id, WallsWindow.Title).FirstOrDefault());
    }

    [TestMethod]
    public void The_clips_gallery_leaves_nothing_behind_and_opens_without_a_bare_frame()
    {
        using var moving = new WindowsAnimations(true);
        using BarApp app = Launch("clips-leaves");
        OpenGallery(app);
        Thread.Sleep(700);
        using var p = new CloseProbe(Handle(app, GalleryTitle), "clips-gallery");
        p.Closes(() => Press(app, GalleryTitle, "clips.gal.close"));
        p.OpensAgain(() => OpenGallery(app), () => Win32.WindowsOf(app.Proc.Id, GalleryTitle).FirstOrDefault());
    }
}
