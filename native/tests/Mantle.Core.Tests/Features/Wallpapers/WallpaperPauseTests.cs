using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperPauseTests
{
    static readonly WallpaperRules D = WallpaperRules.Defaults;
    static FrontWindow Win(string exe, string title = "A Window", int pid = 1, bool full = false, (int, int, int, int)? rect = null)
        => new(42, pid, exe, title, full, rect ?? (100, 100, 900, 700));
    static PauseInputs In(FrontWindow? f = null) => new() { Front = f, WorkArea = (0, 0, 1920, 1032), OwnPid = 7 };

    [Fact]
    public void Every_reason_in_its_order_and_its_words()
    {
        var all = new PauseInputs { PausedByUser = true, Resting = "a game runs", Locked = true, Asleep = true, OnBattery = true, Remote = true, Front = Win(@"C:\Games\play.exe", full: true) };
        var d = WallpaperPause.Decide(all, D with { Battery = "pause" });
        Assert.Equal("you paused it; Mantle is resting while a game runs; the screen is locked; the PC is going to sleep; the PC is on battery (your Lively rule); "
            + "this is a remote desktop session (your Lively rule); play.exe is full screen in front", d.Reason);
        Assert.Equal(new[] { "you", "rest", "locked", "sleep", "battery", "remote", "full screen" }, d.Kinds);
        Assert.True(d.Paused && d.Unload);
    }

    [Fact]
    public void Lively_rules_decide_battery_remote_and_the_window_in_front()
    {
        Assert.False(WallpaperPause.Decide(In() with { OnBattery = true }, D).Paused);
        Assert.False(WallpaperPause.Decide(In() with { Remote = true }, D with { Remote = "ignore" }).Paused);
        var kill = WallpaperPause.Decide(In() with { OnBattery = true }, D with { Battery = "kill" });
        Assert.True(kill.Paused && kill.Unload);
        Assert.False(WallpaperPause.Decide(In(Win("a.exe", full: true)), D with { Fullscreen = "ignore" }).Paused);
        Assert.Equal("a.exe has focus (your Lively rule)", WallpaperPause.Decide(In(Win("a.exe")), D with { Focus = "pause" }).Reason);
        var apps = D with { Apps = new KeyValuePair<string, string>[] { new("Player", "kill"), new("safe", "ignore") } };
        var p = WallpaperPause.Decide(In(Win(@"D:\x\player.EXE")), apps);
        Assert.Equal(("player.EXE is in front (your Lively rule for Player)", true), (p.Reason, p.Unload));
        Assert.False(WallpaperPause.Decide(In(Win("safe.exe", full: true)), apps).Paused);
    }

    [Fact]
    public void A_window_over_the_work_area_counts_as_full_with_four_pixels_to_spare()
    {
        Assert.Equal("a.exe fills the screen in front", WallpaperPause.Decide(In(Win("a.exe", rect: (-8, -8, 1928, 1040))), D).Reason);
        Assert.True(WallpaperPause.Decide(In(Win("a.exe", rect: (4, 4, 1916, 1028))), D).Paused);
        Assert.False(WallpaperPause.Decide(In(Win("a.exe", rect: (5, 0, 1920, 1032))), D).Paused);
        Assert.False(WallpaperPause.Decide(In(Win("a.exe", rect: (0, 0, 9, 9))) with { WorkArea = default }, D).Paused);
    }

    [Fact]
    public void Mantle_and_the_desktop_itself_never_pause_it()
    {
        Assert.Equal("playing", WallpaperPause.Decide(In(Win("Mantle.exe", pid: 7, full: true)), D).Reason);
        foreach (var t in new[] { "", "Program Manager" }) Assert.Equal("playing", WallpaperPause.Decide(In(Win("explorer.exe", t, full: true)), D).Reason);
        Assert.True(WallpaperPause.Decide(In(Win("explorer.exe", "Some folder", full: true)), D).Paused);
        Assert.Equal("playing", WallpaperPause.Decide(In(), D).Reason);
        Assert.Equal("playing (a.exe is in front, which does not pause it)", WallpaperPause.Decide(In(Win("a.exe")), D).Reason);
        Assert.Equal("an unnamed window is full screen in front", WallpaperPause.Decide(In(Win("", "", full: true)), D).Reason);
    }

    [Fact]
    public void Budget_remote_and_the_lines_of_the_picker()
    {
        Assert.Equal(new double[] { 4000, 4000, 1500, 1500 }, new[] { WallpaperPause.Budget(true, null), WallpaperPause.Budget(false, TimeSpan.FromSeconds(4.9)),
            WallpaperPause.Budget(false, TimeSpan.FromSeconds(5)), WallpaperPause.Budget(false, null) }.Select(t => t.TotalMilliseconds));
        Assert.True(WallpaperPause.IsRemote("RDP-Tcp#3"));
        Assert.False(WallpaperPause.IsRemote("Console") || WallpaperPause.IsRemote(null));
        var l = WallpaperPause.Lines(D with { Algorithm = "all", PowerSave = "pause", SoundVolume = 40, SoundOnlyOnDesktop = true, Apps = new KeyValuePair<string, string>[] { new("a", "kill") } }, false);
        Assert.Equal(10, l.Count);
        Assert.Equal(new[] { "Which windows count", "Battery saver" }, l.Where(x => !x.Honoured).Select(x => x.Label));
        Assert.Equal("a: unload the wallpaper", l.First(x => x.Label == "Per-app rules").Value);
        Assert.Equal("Lively played sound at 40% (only while the desktop was in view); Mantle plays every wallpaper muted.", l[^1].Note);
        Assert.Equal("on the processor", l[8].Value);
        Assert.All(WallpaperPause.Lines(D, null), x => Assert.True(x.Honoured));
    }

    static (WallpaperPauser P, List<string> Log) Pauser(WallpaperRules? r = null) { var log = new List<string>(); var p = new WallpaperPauser(r ?? D, 7, false, log.Add); p.Pick(true); return (p, log); }
    static readonly FrontWindow Game = Win(@"C:\Games\secretapp.exe", "Secret Window Title", full: true);

    [Fact]
    public void Rest_unloads_and_lets_go()
    {
        var (p, log) = Pauser();
        Assert.Equal((true, true), p.Rest("a game runs"));
        Assert.True(p.Now.Unload && !p.WantsChecks);
        Assert.Equal((false, true), p.Rest(null));
        Assert.False(p.Now.Paused);
        Assert.True(p.WantsChecks);
        Assert.Equal(new[] { "paused (rest)", "playing again" }, log);
    }

    /// <summary>The log has one line when it stops and one when it goes on, however many reasons come and go in between.</summary>
    [Fact]
    public void The_log_has_one_line_per_change_with_the_kinds_of_reasons_only()
    {
        var (p, log) = Pauser(D with { Battery = "pause" });
        p.OnBattery(true);
        p.OnBattery(false);
        p.Front(FrontCheck.Answered, Game, (0, 0, 1920, 1032));
        p.OnBattery(true);     // still paused: another reason, no other line
        p.Rest("VALORANT runs");
        p.Rest(null);
        p.Front(FrontCheck.Answered, null);
        p.OnBattery(false);
        Assert.Equal(new[] { "paused (battery)", "playing again", "paused (full screen)", "playing again" }, log);
        p.Locked(true);
        p.Rest("VALORANT runs");
        p.Locked(false);
        p.Rest(null);
        Assert.Equal(new[] { "paused (locked)", "playing again" }, log.GetRange(4, log.Count - 4));
        var (q, both) = Pauser(D with { Battery = "pause" });
        q.Pick(false);
        q.OnBattery(true);
        Assert.Equal(new[] { "paused (battery)" }, both);
    }

    [Fact]
    public void Sleep_ends_even_when_nothing_is_picked_and_the_log_names_no_window()
    {
        var (p, log) = Pauser();
        p.Front(FrontCheck.Answered, Game, (0, 0, 1920, 1032));
        Assert.Contains("full screen", p.Now.Reason);
        p.Pick(false);
        Assert.False(p.Now.Paused || p.WantsChecks);
        p.Asleep(true); p.Asleep(false);
        Assert.False(p.Now.Paused);
        Assert.DoesNotContain(log, l => l.Contains("secret", StringComparison.OrdinalIgnoreCase));
        p.NoPowerEvents(@"no C:\Users\someone\x.dll");
        Assert.DoesNotContain("someone", log[^1]);
    }

    [Fact]
    public void One_late_answer_changes_nothing_and_two_are_said_once()
    {
        var (p, log) = Pauser();
        int trouble = 0, changed = 0;
        p.TroubleChanged += () => trouble++;
        p.Changed += _ => changed++;
        p.Front(FrontCheck.Answered, Game, (0, 0, 1920, 1032));
        p.Front(FrontCheck.Late);
        Assert.True(p.Now.Paused);
        Assert.Equal((1, 0, ""), (changed, trouble, p.Trouble));
        p.Front(FrontCheck.Late); p.Front(FrontCheck.Late); p.Front(FrontCheck.Late);
        Assert.False(p.Now.Paused);
        Assert.Equal(("Mantle could not check which window is in front, so a full-screen app does not pause the wallpaper", 1), (p.Trouble, trouble));
        p.Front(FrontCheck.Answered, Game, (0, 0, 1920, 1032));
        Assert.Equal(("", 2), (p.Trouble, trouble));
        p.Front(FrontCheck.Late);
        Assert.Equal("", p.Trouble);
        Assert.Single(log, l => l.StartsWith("Mantle could not"));
    }

    [Theory]
    [InlineData(FrontCheck.NotRunning, "Mantle's helper is not running, so a full-screen app does not pause the wallpaper")]
    [InlineData(FrontCheck.NotAnswering, "Mantle's helper is not answering, so a full-screen app does not pause the wallpaper")]
    [InlineData(FrontCheck.Failed, "Mantle could not check which window is in front, so a full-screen app does not pause the wallpaper")]
    [InlineData(FrontCheck.OldHelper, "Mantle's helper is out of date, so a full-screen app does not pause the wallpaper. Updating Mantle fixes this")]
    [InlineData(FrontCheck.Starting, "")]
    public void Each_trouble_with_the_helper_is_said(FrontCheck what, string words)
    {
        var (p, _) = Pauser();
        p.Front(what);
        Assert.Equal(words, p.Trouble);
        Assert.False(p.Now.Paused);
    }

    [Fact]
    public void It_asks_at_once_when_something_lets_go_and_never_while_held()
    {
        var (p, _) = Pauser();
        int asks = 0;
        p.CheckNow += () => asks++;
        p.PausedByUser(true); p.Locked(true); p.PausedByUser(false);
        Assert.Equal(0, asks);
        p.Locked(false);
        Assert.Equal(1, asks);
        p.OnBattery(true);
        Assert.Equal(2, asks);
    }

    [Fact]
    public void The_rules_say_what_Mantle_cannot_do_and_only_then()
    {
        WallpaperRuleLine At(WallpaperRules r, string label, bool? card = true) => WallpaperPause.Lines(r, card).Single(l => l.Label == label);
        Assert.Equal(("pause", false, "Mantle cannot read battery saver, so this rule is not applied."),
            (At(D with { PowerSave = "pause" }, "Battery saver").Value, At(D with { PowerSave = "pause" }, "Battery saver").Honoured, At(D with { PowerSave = "pause" }, "Battery saver").Note));
        Assert.Equal((true, ""), (At(D, "Battery saver").Honoured, At(D, "Battery saver").Note));
        foreach (string a in new[] { "all", "gamemode", "grid" }) {
            var l = At(D with { Algorithm = a }, "Which windows count");
            Assert.Equal(("the window in front", false), (l.Value, l.Honoured));
            Assert.Contains($"\"{a}\"", l.Note);
            Assert.Contains("a small window over a maximised one keeps the wallpaper playing", l.Note);
        }
        Assert.Equal("", At(D, "Which windows count").Note);
        Assert.Equal(new[] { "An app is full screen or maximised", "Another app has focus", "Which windows count", "On battery", "Remote desktop", "Battery saver", "Per-app rules",
            "Mouse to web wallpapers", "Video decoding", "Sound" }, WallpaperPause.Lines(D, true).Select(l => l.Label));
        Assert.Equal("Checked when Mantle starts; a session that becomes remote later is not noticed.", At(D, "Remote desktop").Note);
        Assert.Equal(("keep playing", "none", "muted"), (At(D, "Another app has focus").Value, At(D, "Per-app rules").Value, At(D, "Sound").Value));
        Assert.Equal(("on the graphics card", "on the processor"), (At(D, "Video decoding").Value, At(D, "Video decoding", false).Value));
        Assert.Contains("costs more processor time", At(D, "Video decoding", false).Note);
        Assert.Equal(("off", "cursor position"), (At(D with { InputForward = 0 }, "Mouse to web wallpapers").Value, At(D, "Mouse to web wallpapers").Value));
    }

    [Fact]
    public void Without_power_events_it_says_what_will_not_pause()
    {
        var (p, log) = Pauser();
        p.NoPowerEvents("error 5");
        Assert.Equal("power events are not available (error 5); lock and sleep do not pause the wallpaper", Assert.Single(log));
        Assert.False(p.Now.Paused);
    }
}
