using System.Diagnostics;
using Mantle.UiTests.QuickSettings;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.GameMode;

/// <summary>
/// Game mode as a person meets it: the row in quick settings (Surfaces/Bar/GameMode/GameModeRow.cs) and its page in Settings,
/// over the real [Feature("gamemode")] in a --test run, which asks Windows for nothing to change. What it does for a game is
/// proven in Mantle.Core.Tests (GameMode/).
/// </summary>
[TestClass]
public class GameModeTests
{
    const string TestRun = "Test run: everything is planned and shown, nothing on this PC is changed";

    [TestMethod]
    public void It_is_on_and_quiet_by_itself_and_the_switch_in_quick_settings_turns_it_off_and_on()
    {
        string dir = FrameProbe.NewDir("gamemode");
        var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture };
        using var app = BarApp.Launch(Fresh("gamemode"), "light", env: env, extra: new[] { "--bench-out=" + dir });
        var q = new GameModeQs(app, dir);
        q.Says("qs.gamemode.switch", "Game mode: Turn off");
        q.Says("qs.gamemode.sub", "No game open");
        q.Says("qs.gamemode.why", TestRun);

        q.Click("qs.gamemode.more");
        q.Has("qs: game mode row: details open", "Details did not open");
        Assert.AreEqual("info", q.Status("qs.gamemode.row.none"), "Details does not say that nothing is changed");
        Host.Screenshot("gamemode-light");

        q.Click("qs.gamemode.switch");
        q.Has("gamemode: turned off", "game mode did not turn off");
        q.Has("qs: game mode row: switched off (on=false)", "the row did not hear the switch");
        q.Says("qs.gamemode.switch", "Game mode: Turn on");
        q.Says("qs.gamemode.sub", "Off");
        Thread.Sleep(700);                                                 // past the gap in which a second click is the same decision
        q.Click("qs.gamemode.switch");
        q.Has("gamemode: turned on", "game mode did not turn on again");
        q.Says("qs.gamemode.switch", "Game mode: Turn off");
        q.Says("qs.gamemode.sub", "No game open");
    }

    [TestMethod]
    public void A_game_that_opens_shows_in_the_row_with_what_would_change_and_no_window_comes_over_it()
    {
        // a stand-in that does nothing for a while, under a made-up name
        string at = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-standin-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(at);
        string exe = Path.Combine(at, "standin-game.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
        Process? game = null;
        try
        {
            string profile = Fresh("gamemode-game"), ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
            File.WriteAllText(Path.Combine(ud, "features", "gamemode.json"), "{\"profiles\":{\"standin-game.exe\":{\"power\":\"performance\"}}}");
            string dir = FrameProbe.NewDir("gamemode-game");
            var env = new Dictionary<string, string> { ["MANTLE_TEST_QS"] = QuickSettingsTests.Fixture, ["MANTLE_GAMEMODE_TEST_GAME"] = "standin-game.exe" };
            using var app = BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir });
            var q = new GameModeQs(app, dir);
            q.Says("qs.gamemode.sub", "No game open");

            game = Host.Track(Process.Start(new ProcessStartInfo(exe, "-n 90 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!);
            Assert.IsTrue(Host.Until(() => q.El("qs.gamemode.sub").Name.Contains("standin", StringComparison.OrdinalIgnoreCase), 20000), $"the row says \"{q.El("qs.gamemode.sub").Name}\" with the game open");
            q.Click("qs.gamemode.more");
            q.El("qs.gamemode.row.power", 8000);
            // Windows takes a power mode only on the Balanced plan. There a runner's own mode can be the one asked for
            // already, and either way nothing is sent; on any other plan the row says so, with that plan's name.
            var (balanced, plan) = PowerPlan();
            string status = q.Status("qs.gamemode.row.power"), says = q.El("qs.gamemode.row.power").Properties.HelpText.ValueOrDefault ?? "";
            Console.WriteLine($"GAMEMODE-POWER plan \"{plan}\", status {status}: {says}");
            if (balanced) Assert.IsTrue(status is "dry" or "already", $"the power row's status is {status}: {says}");
            else
            {
                Assert.AreEqual("failed", status, $"this PC is on the plan \"{plan}\", where Windows takes no power mode, and the row says: {says}");
                Assert.AreEqual($"Power mode was not changed: Power mode works only on the Balanced power plan, and this PC is on \"{plan}\". Choose the Balanced plan to use it.", says, "the reason in the power row");
            }
            Host.Screenshot("gamemode-game-light");
            Assert.IsFalse(File.Exists(Path.Combine(ud, "gamemode-restore.json")), "a test run saved a value to put back");
            Assert.IsTrue(FrameProbe.Showing(q.H), "quick settings closed when a game opened");

            game.Kill(); game.WaitForExit(5000);
            q.Says("qs.gamemode.sub", "No game open", 25000);
            q.El("qs.gamemode.row.none", 8000);
        }
        finally
        {
            try { if (game is { HasExited: false }) { game.Kill(); game.WaitForExit(5000); } } catch (InvalidOperationException) { }
            try { Directory.Delete(at, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public void The_Settings_page_has_the_switch_and_a_choice_for_each_game_and_saves_both()
    {
        const string P = "gaming.game-mode", Row = "settings.row." + P + ".";
        using var k = new SettingsRig("gamemode-settings", "light", madeUp: false);
        k.Open();
        k.Press("settings.side.gaming");
        k.Press("settings.page." + P);
        k.Heading("Game Mode");
        k.Turns(Row + "mantle", true, "Game mode by itself");
        Assert.IsFalse(k.On(Row + "hold"), "notifications wait for a game without being asked to");

        k.Press(Row + "mantle");
        k.Turns(Row + "mantle", false, "Game mode");
        k.Is(() => k.Saved("gamemode", "on"), "false", "the switch");
        k.Press(Row + "mantle");
        k.Is(() => k.Saved("gamemode", "on"), "true", "the switch");

        // the first game of the list: its choices open under it and start at Change nothing
        string item = "settings.item." + P + ".games.", choose = k.Ids().First(i => i.StartsWith(item, StringComparison.Ordinal) && i.EndsWith(".choose", StringComparison.Ordinal));
        string key = choose[item.Length..^".choose".Length], power = P + ".game." + key + ".power";
        k.Press(choose);
        k.Is(() => k.El("settings.row." + power).Properties.FullDescription.ValueOrDefault ?? "", "Change nothing", "a game's power mode");
        k.Press("settings.row." + power);
        k.Press("settings.opt." + power + ".performance");
        k.Is(() => k.El("settings.row." + power).Properties.FullDescription.ValueOrDefault ?? "", "Best performance", "a game's power mode");
        Assert.IsTrue(Host.Until(() => k.Saved("gamemode", "profiles").Contains("\"performance\"", StringComparison.Ordinal), 5000), "the game's choice was not saved: " + k.Saved("gamemode", "profiles"));
        Host.Screenshot("gamemode-settings-light");

        // removed, then put back with its choice
        k.Press(item + key + ".remove");
        Assert.IsTrue(Host.Until(() => k.Try(item + key + ".choose") is null, 5000), "the removed game is still on the list");
        k.Press(Row + "restore");
        k.El(item + key + ".choose", 5000);
        Assert.IsTrue(k.Saved("gamemode", "profiles").Contains("\"performance\"", StringComparison.Ordinal), "putting a game back lost its choice");
    }

    /// The power plan this PC is on, asked of Windows itself (the sidecar's words are what is under test).
    static (bool Balanced, string Name) PowerPlan()
    {
        Assert.AreEqual(0u, PowerGetActiveScheme(IntPtr.Zero, out IntPtr p), "Windows did not say which power plan is active");
        try
        {
            var plan = System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(p);
            var name = new byte[1024];
            uint size = (uint)name.Length;
            Assert.AreEqual(0u, PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, name, ref size), "Windows did not say what the power plan is called");
            return (plan == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), System.Text.Encoding.Unicode.GetString(name, 0, (int)size).TrimEnd('\0'));
        }
        finally { LocalFree(p); }
    }

    [System.Runtime.InteropServices.DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr plan);
    [System.Runtime.InteropServices.DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, ref Guid plan, IntPtr sub, IntPtr setting, byte[] name, ref uint size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    /// The profile's name, with nothing left in it of an earlier run.
    static string Fresh(string profile)
    {
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        if (Directory.Exists(ud)) Directory.Delete(ud, true);
        Directory.CreateDirectory(Path.Combine(ud, "features"));
        return profile;
    }
}
