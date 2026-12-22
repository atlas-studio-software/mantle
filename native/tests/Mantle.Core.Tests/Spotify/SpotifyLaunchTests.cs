using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>A pin or a launcher row that is Spotify (lib/spotify-launch.test.js): BAR-1006 to BAR-1009.</summary>
public sealed class SpotifyLaunchTests
{
    const string Exe = @"C:\Test\Roaming\Spotify\Spotify.exe";
    const string Lnk = @"C:\Test\Pins\Spotify.lnk";
    static readonly SpotifyItem Pin = new(Target: Exe, LnkPath: Lnk, TargetKnown: true);

    readonly FakeSpotify _proc = new();
    readonly SpotifyBus _bus = new();
    readonly List<string> _heard = new();
    readonly List<string> _read = new();
    (string? Target, string? Args)? _lnk = (Exe, "");

    SpotifyLauncher Make(ISpotifyProc? proc = null) => new(proc ?? _proc, Exe, _bus,
        n => n.Equals("APPDATA", StringComparison.OrdinalIgnoreCase) ? @"C:\Test\Roaming" : null,
        l => { _read.Add(l); return _lnk; });

    IDisposable Listen() => _bus.Listen((pid, from) => _heard.Add($"launched {pid} {from}"), from => _heard.Add("opening " + from));

    [Theory]
    [InlineData(@"C:\Test\Roaming\Spotify\Spotify.exe")]
    [InlineData(@"c:\test\roaming\spotify\SPOTIFY.EXE")]
    [InlineData("\"C:/Test/Roaming/Spotify/Spotify.exe\"")]
    [InlineData(@"%appdata%\Spotify\Spotify.exe")]
    [InlineData(@"C:\Test\Roaming\Other\..\Spotify\.\Spotify.exe")]
    public void The_exe_is_known_however_it_is_written(string target)
    {
        Assert.Equal("target", Make().Match(new SpotifyItem(Target: target, TargetKnown: true)));
        Assert.Equal("exe", Make().Match(new SpotifyItem(Exe: target)));
        Assert.Equal("path", Make().Match(new SpotifyItem(Path: target)));
    }

    [Theory]
    [InlineData("Spotify.exe", "aumid")]
    [InlineData(@"{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}\Spotify\Spotify.exe", "aumid")]
    [InlineData(Exe, "aumid")]
    [InlineData("SpotifyAB.SpotifyMusic_abc123!Spotify", null)]
    [InlineData(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Spotify\Spotify.exe", null)]
    [InlineData("Other.exe", null)]
    public void The_app_id_matches_the_desktop_Spotify_and_never_the_Store_one(string aumid, string? via) =>
        Assert.Equal(via, Make().Match(new SpotifyItem(Aumid: aumid)));

    [Fact]
    public void A_shortcut_is_read_only_when_the_caller_has_not_done_so()
    {
        Assert.Equal("lnk", Make().Match(new SpotifyItem(LnkPath: Lnk)));
        Assert.Equal(new[] { Lnk }, _read);

        Assert.Null(Make().Match(new SpotifyItem(LnkPath: Lnk, TargetKnown: true)));
        Assert.Equal(new[] { Lnk }, _read);

        _lnk = (@"C:\Test\Other.exe", "");
        Assert.Null(Make().Match(new SpotifyItem(LnkPath: Lnk)));
        var broken = new SpotifyLauncher(_proc, Exe, _bus, _ => null, _ => throw new IOException("unreadable"));
        Assert.Null(broken.Match(new SpotifyItem(LnkPath: Lnk)));
    }

    [Fact]
    public void A_shortcut_with_its_own_arguments_keeps_them()
    {
        Assert.Null(Make().Match(new SpotifyItem(Target: Exe, Args: "--uri=x", TargetKnown: true)));
        _lnk = (Exe, "--uri=x");
        Assert.Null(Make().Match(new SpotifyItem(LnkPath: Lnk)));
    }

    [Fact]
    public async Task Spotify_that_is_not_running_starts_hidden_with_the_port()
    {
        using var on = Listen();
        var r = await Make().Launch(Pin, enabled: true, dryRun: false, "the pinned icon");

        Assert.True(r.Handled);
        Assert.Equal("launched", r.Action);
        Assert.Equal(FakeSpotify.NewPid, r.Pid);
        Assert.Equal("target", r.Via);
        Assert.Equal("the Spotify feature hides its window once its page is up", r.Hide);
        Assert.Equal(new[] { "launch --remote-debugging-port=47292 --minimized --disable-gpu" }, _proc.Did);
        Assert.Equal(new[] { "launched 500 the pinned icon" }, _heard);
    }

    [Fact]
    public async Task With_nothing_listening_the_answer_says_that_the_window_stays_minimized()
    {
        Listen().Dispose();
        var r = await Make().Launch(Pin, true, false, "the launcher");
        Assert.True(r.Handled);
        Assert.Equal("nothing was listening to hide the window, so Spotify stays minimized", r.Hide);

        _proc.Pids.Clear();
        using var bad = _bus.Listen((_, _) => throw new InvalidOperationException("x"), _ => { });
        r = await Make().Launch(Pin, true, false, "the launcher");
        Assert.Equal("launched", r.Action);
        Assert.StartsWith("nothing was listening", r.Hide, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anything_else_opens_as_before_and_nothing_is_asked()
    {
        var r = await Make().Launch(new SpotifyItem(Target: @"C:\Test\Other.exe", TargetKnown: true), true, false, "x");
        Assert.False(r.Handled);
        Assert.False(r.Spotify);
        Assert.Null(r.Why);
        r = await Make().Launch(null, true, false, "x");
        Assert.False(r.Spotify);
        Assert.Empty(_proc.Did);
    }

    [Fact]
    public async Task The_queue_being_off_or_a_running_Spotify_opens_the_normal_way_quietly()
    {
        using var on = Listen();
        var r = await Make().Launch(Pin, false, false, "the pinned icon");
        Assert.False(r.Handled);
        Assert.True(r.Quiet);
        Assert.Equal("the Spotify queue is off in Mantle’s tray menu, so Spotify opens the normal way", r.Why);
        Assert.Empty(_heard);

        _proc.Pids.Add(77);
        r = await Make().Launch(Pin, true, false, "the pinned icon");
        Assert.False(r.Handled);
        Assert.True(r.Quiet);
        Assert.True(r.Running);
        Assert.Equal("Spotify is already running, so opening it only brings it forward", r.Why);
        Assert.Equal(new[] { "opening the pinned icon" }, _heard);
        Assert.Empty(_proc.Did);
    }

    [Fact]
    public async Task What_went_wrong_is_said_without_a_path_and_Spotify_opens_the_normal_way()
    {
        _proc.Installed = false;
        var r = await Make().Launch(Pin, true, false, "x");
        Assert.False(r.Handled || r.Quiet);
        Assert.Equal("Spotify isn’t installed where Mantle starts it from (Spotify.exe in your AppData folder), so it opens the normal way, without Up next", r.Why);

        _proc.Installed = true;
        _proc.RunningFails = "boom";
        r = await Make().Launch(Pin, true, false, "x");
        Assert.False(r.Handled || r.Quiet);
        Assert.Equal("could not tell whether Spotify is running (boom), so it opens the normal way, without Up next", r.Why);
        Assert.Empty(_proc.Did);

        _proc.RunningFails = null;
        _proc.LaunchFails = @"start C:\Test\Roaming\Spotify\Spotify.exe ENOENT";
        r = await Make().Launch(Pin, true, false, "x");
        Assert.False(r.Handled || r.Quiet);
        Assert.Equal("Spotify would not start with Up next, so it opens the normal way", r.Why);
        Assert.Equal("start <path> ENOENT", r.Detail);

        // a failed start holds nothing back: the next click starts it
        _proc.LaunchFails = null;
        var l = Make();
        Assert.Equal("launched", (await l.Launch(Pin, true, false, "x")).Action);
    }

    [Fact]
    public async Task A_double_click_starts_one_Spotify()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<int>>();
        var l = Make(new Slow(_proc, gate.Task));
        var first = l.Launch(Pin, true, false, "the pinned icon");
        var second = await l.Launch(Pin, true, false, "the pinned icon");
        Assert.True(second.Handled);
        Assert.Equal("already-starting", second.Action);
        Assert.Equal("a click a moment ago is still starting Spotify, so this one started nothing", second.Hide);

        gate.SetResult(Array.Empty<int>());
        Assert.Equal("launched", (await first).Action);
        Assert.Equal(1, _proc.Did.Count(x => x.StartsWith("launch ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_test_run_only_says_what_it_would_start()
    {
        using var on = Listen();
        var r = await Make().Launch(Pin, true, dryRun: true, "the pinned icon");
        Assert.True(r.Handled);
        Assert.Equal("dry-run", r.Action);
        Assert.Equal("dry run: would start Spotify.exe --remote-debugging-port=47292 --minimized --disable-gpu", r.Why);
        Assert.Empty(_proc.Did);
        Assert.Empty(_heard);
    }

    /// The same pretend Spotify, whose "is it running" waits for the test.
    sealed class Slow : ISpotifyProc
    {
        readonly FakeSpotify _p;
        readonly Task<IReadOnlyList<int>> _running;
        public Slow(FakeSpotify p, Task<IReadOnlyList<int>> running) { _p = p; _running = running; }
        public bool Exists(string exe) => true;
        public Task<IReadOnlyList<int>> Running() => _running;
        public Task<IReadOnlyList<SpotifyProc>> List() => _p.List();
        public Task<SpotifyMem> Mem(int root, string? created) => _p.Mem(root, created);
        public Task<SpotifyTrimmed> TrimTree(int root, string? created, IReadOnlyList<int> skip) => _p.TrimTree(root, created, skip);
        public Task<SpotifyAudio> Audio() => _p.Audio();
        public Task<bool> Visible() => _p.Visible();
        public Task<SpotifySnapshot> Snapshot() => _p.Snapshot();
        public Task<IReadOnlyList<Mantle.Core.Features.GameMode.GameProc>> Games() => _p.Games();
        public Task<(int Pid, string? Reason)> Launch(string exe, IReadOnlyList<string> args) => _p.Launch(exe, args);
        public Task<string?> ClosePid(int pid) => _p.ClosePid(pid);
        public Task<string?> KillPid(int pid) => _p.KillPid(pid);
    }
}
