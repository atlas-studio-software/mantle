using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>Which full-screen window is a video (lib/features/topbar.js videoFor), with made-up windows and media sessions.</summary>
public sealed class TopBarVideoTests
{
    static JsonObject Win(string exe, string desc = "Sample", bool full = true, string? appid = null, string hwnd = "1") =>
        new() { ["hwnd"] = hwnd, ["exe"] = exe, ["desc"] = desc, ["fullscreen"] = full, ["appid"] = appid };
    static JsonObject Ses(string id, bool playing = true) => new() { ["aumid"] = id, ["playing"] = playing, ["status"] = playing ? "playing" : "paused" };
    static TopBarVideoHit? For(JsonObject? f, params JsonObject[] s) => TopBarVideo.VideoFor(f, s, null);

    [Theory]
    [InlineData("vlc.exe")]
    [InlineData("mpv.exe")]
    [InlineData("mpvnet.exe")]
    [InlineData("PotPlayer.exe")]
    [InlineData("PotPlayer64.exe")]
    [InlineData("PotPlayerMini.exe")]
    [InlineData("PotPlayerMini64.exe")]
    [InlineData("mpc-hc.exe")]
    [InlineData("mpc-hc64.exe")]
    [InlineData("mpc-be.exe")]
    [InlineData("mpc-be64.exe")]
    [InlineData("Video.UI.exe")]
    [InlineData("Netflix.exe")]
    [InlineData("wmplayer.exe")]
    public void A_known_player_full_screen_needs_no_media_session_TOP_273(string exe)
    {
        var v = For(Win(@"C:\Apps\" + exe, "Player"));
        Assert.Equal(("Player", "player"), (v!.App, v.How));
        Assert.Null(For(Win(@"C:\Apps\" + exe, full: false)));
    }

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.ZuneVideo_1.0_x64__8wekyb3d8bbwe\host.exe", null, "Movies & TV")]
    [InlineData(@"C:\Windows\System32\ApplicationFrameHost.exe", "4DF9E0F8.Netflix_mcm4njqhnhss8!Netflix.App", "Netflix")]
    public void The_two_store_players_are_known_by_package_TOP_273(string exe, string? appid, string name) =>
        Assert.Equal((name, "player"), (For(Win(exe, appid: appid))!.App, For(Win(exe, appid: appid))!.How));

    [Theory]
    [InlineData(@"C:\x\ApplicationFrameHost.exe", "Sample.App_abc!Main", "Sample.App_abc!Main", "app id")]
    [InlineData(@"C:\x\sample.exe", null, @"D:\other\Sample.exe", "exe")]
    [InlineData(@"C:\Program Files\WindowsApps\Sample.Show_1.2_x64__abcdefghijklm\show.exe", null, "Sample.Show_abcdefghijklm!App", "package")]
    [InlineData(@"C:\Program Files\WindowsApps\Sample.Show_1.2_x64__abcdefghijklm\show.exe", null, "Sample.Show_abcdefghijklm", "package")]
    [InlineData(@"C:\x\chrome.exe", null, "Chrome.UserData.Profile1", "browser")]
    [InlineData(@"C:\x\msedge.exe", null, "MSEdge", "browser")]
    [InlineData(@"C:\x\brave.exe", null, "Brave.ABC", "browser")]
    [InlineData(@"C:\x\opera.exe", null, "OperaStable", "browser")]
    [InlineData(@"C:\x\vivaldi.exe", null, "Vivaldi.XYZ", "browser")]
    [InlineData(@"C:\x\firefox.exe", null, "308046B0AF4A39CB", "browser")]
    [InlineData(@"C:\x\librewolf.exe", null, "308046B0AF4A39CB", "browser")]
    [InlineData(@"C:\x\floorp.exe", null, "308046B0AF4A39CB", "browser")]
    [InlineData(@"C:\x\waterfox.exe", null, "308046B0AF4A39CB", "browser")]
    [InlineData(@"C:\x\sampletube.exe", null, "com.example.sampletube", "name")]
    // no match
    [InlineData(@"C:\x\chrome.exe", null, "Sample.Music", null)]
    [InlineData(@"C:\x\firefox.exe", null, "308046B0AF4A39C", null)]
    [InlineData(@"C:\x\sample.exe", null, "other.exe", null)]
    [InlineData(@"C:\x\player.exe", null, "com.example.player", null)]   // too common a word
    [InlineData(@"C:\x\ab.exe", null, "com.example.ab", null)]           // too short
    [InlineData(@"C:\x\sample.exe", null, "", null)]
    public void A_playing_session_counts_only_when_it_is_that_windows_own_TOP_274(string exe, string? appid, string id, string? how)
    {
        var f = Win(exe, appid: appid);
        Assert.Equal(how, TopBarVideo.SessionMatch(f, Ses(id)));
        Assert.Equal(how, For(f, Ses(id))?.How);
        Assert.Null(For(f, Ses(id, playing: false)));                 // a paused one starts nothing
        Assert.Null(For(Win(exe, full: false, appid: appid), Ses(id)));   // nor does a window that is not full screen (TOP-275)
    }

    [Fact]
    public void Music_in_another_app_never_makes_a_full_screen_browser_a_video_TOP_275()
    {
        var f = Win(@"C:\x\chrome.exe");
        Assert.Null(For(f, Ses("Sample.Music_abcdefghijklm!Music")));
        Assert.Equal("browser", For(f, Ses("Sample.Music_abcdefghijklm!Music"), Ses("Chrome"))!.How);
        Assert.Equal("Chrome", For(f, Ses("Sample.Music_abcdefghijklm!Music"), Ses("Chrome"))!.Aumid);
    }

    [Fact]
    public void A_held_video_stays_for_its_window_only_TOP_276()
    {
        var f = Win(@"C:\x\chrome.exe");
        var v = For(f, Ses("Chrome"));
        Assert.Same(v, TopBarVideo.VideoFor(f, new[] { Ses("Chrome", playing: false) }, v));
        Assert.Same(v, TopBarVideo.VideoFor(f, Array.Empty<JsonObject>(), v));
        Assert.Null(TopBarVideo.VideoFor(Win(@"C:\x\chrome.exe", full: false), new[] { Ses("Chrome") }, v));
        Assert.Null(TopBarVideo.VideoFor(Win(@"C:\x\sample.exe", hwnd: "2"), Array.Empty<JsonObject>(), v));
        Assert.Equal("left full screen", TopBarVideo.EndWord(Win(@"C:\x\chrome.exe", full: false), "1"));
        Assert.Equal("lost the foreground", TopBarVideo.EndWord(Win(@"C:\x\sample.exe", hwnd: "2"), "1"));
        Assert.Equal("lost the foreground", TopBarVideo.EndWord(null, "1"));
    }

    [Fact]
    public void Mantle_Players_own_full_screen_counts_while_a_window_of_Mantles_is_in_front()
    {
        Assert.Equal(("Mantle Player", TopBarVideo.OwnHow), (TopBarVideo.Own(full: true, selfInFront: true)!.App, TopBarVideo.Own(true, true)!.How));
        Assert.Null(TopBarVideo.Own(full: true, selfInFront: false));    // another app is in front: the bar is back
        Assert.Null(TopBarVideo.Own(full: false, selfInFront: true));    // Settings, the launcher and the rest never move it
        Assert.Same(TopBarVideo.Own(true, true), TopBarVideo.Own(true, true));
    }

    [Fact]
    public void Never_the_lock_screen_Mantle_itself_the_desktop_or_no_window_at_all_TOP_280()
    {
        Assert.Null(For(null));
        Assert.Null(For(Win(@"C:\Windows\SystemApps\LockApp.exe"), Ses("LockApp.exe")));
        Assert.Null(For(Win(@"C:\Windows\System32\LogonUI.exe"), Ses("LogonUI.exe")));
        foreach (var k in new[] { "self", "shell" })
        {
            var f = Win(@"C:\x\vlc.exe"); f[k] = true;
            Assert.Null(For(f, Ses("vlc.exe")));
            Assert.Null(TopBarVideo.FullFor(f, null));
        }
        // a held one ends the moment its window stops qualifying
        var lockWin = Win(@"C:\Windows\SystemApps\LockApp.exe");
        Assert.Null(TopBarVideo.VideoFor(lockWin, Array.Empty<JsonObject>(), new("1", "Sample", "exe", null, "")));
    }

    [Fact]
    public void The_stats_gate_holds_equal_samples_until_the_heartbeat_TOP_325()
    {
        var g = new TopBarStatsGate();
        Assert.True(g.Pass("a", 0));
        Assert.False(g.Pass("a", 1000));
        Assert.False(g.Pass("a", 4999));
        Assert.Equal((1, 2, 2), (g.Sent, g.Held, g.HeldSince));
        Assert.True(g.Pass("a", 5000));
        Assert.Equal(0, g.HeldSince);
        Assert.True(g.Pass("b", 5100));
        Assert.True(g.Pass(null, 5200));
        Assert.True(g.Pass(null, 5201));   // null is never compared
        Assert.True(g.Pass("b", 5300));    // and forgets the last
        Assert.False(g.Pass("b", 5400));
        g.Reset();
        Assert.True(g.Pass("b", 5500));
    }

    [Fact]
    public void Two_samples_that_draw_the_same_have_one_key_TOP_325()
    {
        static string Key(double cpu) => TopBarStatsGate.Shown(TopBarModel.StatCells(new JsonObject { ["cpu"] = new JsonObject { ["pct"] = cpu } }));
        Assert.Equal(Key(12.1), Key(12.2));
        Assert.NotEqual(TopBarStatsGate.Shown(new[] { new TopBarCell("cpu", "CPU", "12%", null) }), TopBarStatsGate.Shown(new[] { new TopBarCell("cpu", "CPU", "12%", null, true) }));
        Assert.NotEqual(TopBarStatsGate.Shown(new[] { new TopBarCell("cpu", "CPU", "12%", null) }), TopBarStatsGate.Shown(new[] { new TopBarCell("cpu", "CPU", "-", "no reading") }));
    }
}
