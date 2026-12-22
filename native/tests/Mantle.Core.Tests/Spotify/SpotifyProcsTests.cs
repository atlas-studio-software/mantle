using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>
/// What Mantle asks its helper about Spotify, and how it reads the answers, over a pretend helper and a pretend process
/// list. Nothing here looks at, starts, closes or trims a real process.
/// </summary>
public class SpotifyProcsTests
{
    const string Exe = @"C:\Test\Spotify\Spotify.exe";
    readonly FakePlatform _pf = new();
    List<SpotifyRow> _rows = new();
    string? _rowsFail;
    readonly SpotifyProcs _p;

    public SpotifyProcsTests()
    {
        _pf.Start();
        _p = new SpotifyProcs(_pf, Exe) { Rows = () => _rowsFail == null ? _rows : throw new InvalidOperationException(_rowsFail) };
    }

    JsonObject LastArgs => JsonNode.Parse(_pf.Calls[^1].ArgsJson)!.AsObject();
    const long Mb = 1048576;

    [Fact]
    public async Task Memory_is_the_private_working_set_in_MB_and_the_whole_one_only_where_that_is_missing()
    {
        _pf.Answer("spotify.mem", $$"""
            {"running":true,"created":"133700000000000000","visible":1,"pws":{{300 * Mb}},"ws":{{900 * Mb}},
             "procs":[{"pid":41,"pws":{{120 * Mb}},"ws":{{400 * Mb}}},{"pid":42,"pws":null,"ws":{{10 * Mb + Mb / 2}}},{"pid":"x"}]}
            """);
        var m = await _p.Mem(41, "133700000000000000");
        Assert.True(m.Running);
        Assert.Equal(300, m.Mb);
        Assert.Equal(1, m.Visible);
        Assert.Equal("133700000000000000", m.Created);
        Assert.Null(m.Exit);
        Assert.Equal(new[] { new SpotifyPart(41, 120), new SpotifyPart(42, 11), new SpotifyPart(0, 0) }, m.Procs!);
        Assert.Equal(41, LastArgs["root"]!.GetValue<int>());
        Assert.Equal("133700000000000000", LastArgs.S("created"));
        Assert.Equal(Exe, LastArgs.S("exe"));
        Assert.Equal(TimeSpan.FromSeconds(5), _pf.Calls[^1].Timeout);
    }

    [Fact]
    public async Task A_Spotify_that_ended_says_why_with_its_exit_code_and_time()
    {
        // 116444736000000000 is 1970 in Windows file time; 5 s later.
        _pf.Answer("spotify.mem", """{"running":false,"why":"pid 41 has exited","exitCode":3221225477,"exitedAt":"116444736050000000"}""");
        var m = await _p.Mem(41, null);
        Assert.False(m.Running);
        Assert.Equal("pid 41 has exited", m.Why);
        Assert.Equal(new SpotifyExit(3221225477, 5000), m.Exit);
        Assert.Equal("", LastArgs.S("created") ?? "");
    }

    [Fact]
    public async Task An_exit_that_a_trim_learnt_is_handed_over_once_and_only_for_that_Spotify()
    {
        _pf.Answer("spotify.trim", """{"running":false,"why":"pid 41 has exited","exitCode":0,"exitedAt":"116444736050000000"}""");
        _pf.Answer("spotify.mem", """{"running":false,"why":"pid 41 is not running"}""");
        await _p.TrimTree(41, "1", Array.Empty<int>());
        Assert.Null((await _p.Mem(99, "1")).Exit);
        Assert.Equal(new SpotifyExit(0, 5000), (await _p.Mem(41, "1")).Exit);
        Assert.Null((await _p.Mem(41, "1")).Exit);
    }

    [Fact]
    public async Task A_trim_names_what_to_leave_alone_and_what_Windows_refused()
    {
        _pf.Answer("spotify.trim", $$"""
            {"running":true,"trimmed":2,"before":{{500 * Mb}},"after":{{90 * Mb}},
             "results":[{"pid":41,"ok":true},{"pid":42,"ok":false,"skipped":true},{"pid":43,"ok":false,"why":"access denied"},{"pid":44,"ok":false}]}
            """);
        var t = await _p.TrimTree(41, "1", new[] { 42 });
        Assert.Equal((2, 500d, 90d), (t.Count, t.BeforeMb, t.AfterMb));
        Assert.Equal(new[] { (43, "access denied"), (44, "Windows refused") }, t.Refused!);
        Assert.Equal("[42]", LastArgs["skip"]!.ToJsonString());
        Assert.Equal(TimeSpan.FromSeconds(15), _pf.Calls[^1].Timeout);
    }

    [Fact]
    public async Task A_trim_of_a_Spotify_that_is_gone_trims_nothing_and_says_so()
    {
        _pf.Answer("spotify.trim", """{"running":false}""");
        var t = await _p.TrimTree(41, "1", Array.Empty<int>());
        Assert.Equal(0, t.Count);
        Assert.Equal(new[] { (41, "Spotify is not running") }, t.Refused!);
    }

    [Fact]
    public async Task Only_a_process_that_makes_sound_now_counts_as_playing()
    {
        _pf.Answer("audio", """{"ok":true,"sessions":[{"pid":41,"active":true},{"pid":42,"active":false},{"pid":0,"active":true}]}""");
        var a = await _p.Audio();
        Assert.Equal(new[] { 41 }, a.Pids!);
        Assert.Equal("sessions", LastArgs.S("op"));
    }

    [Theory]
    [InlineData("""{"ok":false,"reason":"no audio device"}""", "no audio device")]
    [InlineData("""{"ok":false}""", "the audio sessions could not be read")]
    public async Task Sound_that_cannot_be_read_is_unknown_with_the_reason_never_silence(string answer, string why)
    {
        _pf.Answer("audio", answer);
        var a = await _p.Audio();
        Assert.Null(a.Pids);
        Assert.Equal(why, a.Reason);
    }

    [Fact]
    public async Task Games_come_from_the_game_scan()
    {
        _pf.Answer("gamemode.scan", """
            {"ownSession":1,"procs":[{"pid":7,"file":"VALORANT.exe","session":1},{"pid":8,"file":"VALORANT.exe","session":2},{"pid":9,"file":"notepad.exe","session":1}]}
            """);
        Assert.Equal(new[] { 7 }, (await _p.Games()).Select(g => g.Pid));
        Assert.True(LastArgs.Is("procs"));
    }

    [Fact]
    public async Task Without_the_helper_a_game_is_still_told_by_its_name()
    {
        await _pf.StopAsync("stopped");
        _rows = new() { new(7, 1, "VALORANT.exe"), new(9, 1, "notepad.exe") };
        Assert.Equal(new[] { 7 }, (await _p.Games()).Select(g => g.Pid));
        _rowsFail = "Windows error 5";
        var e = await Assert.ThrowsAsync<SpotifyException>(_p.Games);
        Assert.Equal("the process list could not be read (Windows error 5)", e.Message);
    }

    [Fact]
    public async Task A_helper_that_is_away_too_old_or_failing_is_told_apart()
    {
        var old = await Assert.ThrowsAsync<SpotifyException>(() => _p.Mem(41, null));
        Assert.Equal("old", old.Code);
        _pf.Handle("spotify.mem", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the snapshot failed"));
        var failed = await Assert.ThrowsAsync<SpotifyException>(() => _p.Mem(41, null));
        Assert.Null(failed.Code);
        Assert.Equal("the snapshot failed", failed.Message);
        await _pf.StopAsync("stopped");
        var away = await Assert.ThrowsAsync<SpotifyException>(() => _p.Mem(41, null));
        Assert.Equal("nosidecar", away.Code);
        Assert.Equal("Mantle’s helper (the sidecar) is not connected here", away.Message);
    }

    [Fact]
    public async Task Running_finds_every_Spotify_whatever_the_case_and_a_failed_list_says_why()
    {
        _rows = new() { new(41, 1, "Spotify.exe"), new(42, 41, "SPOTIFY.EXE"), new(43, 1, "SpotifyHelper.exe"), new(44, 1, "notepad.exe") };
        Assert.Equal(new[] { 41, 42 }, await _p.Running());
        _rowsFail = "Windows error 5";
        var e = await Assert.ThrowsAsync<SpotifyException>(_p.Running);
        Assert.Equal("Spotify’s processes could not be listed (Windows error 5)", e.Message);
        Assert.Equal(e.Message, (await Assert.ThrowsAsync<SpotifyException>(_p.List)).Message);
    }

    [Fact]
    public async Task Nothing_is_closed_or_killed_without_a_real_process_id()
    {
        Assert.Equal("not a process id (0)", await _p.ClosePid(0));
        Assert.Equal("not a process id (-1)", await _p.KillPid(-1));
    }

    [Theory]
    [InlineData("ELECTRON_RUN_AS_NODE", true)]
    [InlineData("electron_no_asar", true)]
    [InlineData("NODE_OPTIONS", true)]
    [InlineData("Path", false)]
    [InlineData("NODE_ENV", false)]
    public void Another_programs_switches_never_reach_Spotify(string key, bool kept) => Assert.Equal(kept, SpotifyProcs.NotForSpotify(key));
}
