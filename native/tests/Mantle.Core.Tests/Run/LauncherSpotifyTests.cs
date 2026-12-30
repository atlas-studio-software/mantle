using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Search;
using Mantle.Core.Tests.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>A launcher row that is the Win32 Spotify takes the pin's road (SPOT-058). The rows come from a real index over
/// fixture shortcuts, the "is this Spotify" test is the pin's own, and every process is made up: nothing opens.</summary>
public sealed class LauncherSpotifyTests : IDisposable
{
    const string Exe = @"C:\Test\Roaming\Spotify\Spotify.exe";
    const string StoreId = "SpotifyAB.SpotifyMusic_abc123def456!Spotify";

    readonly LauncherGoldenTests.Fixture _fx = new();
    readonly FakeSpotify _proc = new();
    readonly SpotifyBus _bus = new();
    readonly ListLog _log = new();
    readonly List<string> _heard = new(), _opened = new(), _asked = new();
    readonly HashSet<string> _missing = new();
    string _args = "";
    bool _enabled = true;
    LauncherItem _spotify = null!, _other = null!, _store = null!, _byId = null!;

    public void Dispose() => _fx.Dispose();

    /// A service whose first shortcut leads to Spotify.exe.
    async Task<LauncherService> Make(bool withBus = true, bool test = false)
    {
        var svc = new LauncherService(new IndexInputs
        {
            Clock = new Mantle.Core.Tests.Features.ManualTime(),   // the wait for the Store list ends with the list, not with 4 real seconds
            Roots = _fx.Inputs.Roots, ProfileFiles = _fx.Inputs.ProfileFiles, ReadSleep = _fx.Inputs.ReadSleep,
            ReadStore = _ => Task.FromResult(new StoreRead(true, [new StoreApp("Spotify Store", StoreId), new StoreApp("Spotify By Id", "Spotify.exe")], "")),
        }, test, _log)
        { Seams = new LaunchSeams { Exists = p => !_missing.Contains(p), Start = p => { _opened.Add(p.FileName); return (1, null); } } };
        var items = (await svc.IndexAsync()).Items;
        var links = items.Where(i => i.Kind == "app" && string.IsNullOrEmpty(i.MantleApp) && string.IsNullOrEmpty(i.Aumid) && i.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ToList();
        (_spotify, _other) = (links[0], links[1]);
        _store = items.Single(i => i.Aumid == StoreId);
        _byId = items.Single(i => i.Aumid == "Spotify.exe");
        if (!withBus) return svc;
        var launcher = new SpotifyLauncher(_proc, Exe, _bus, _ => null, l => l == _spotify.Path ? (Exe, _args) : (@"C:\Test\Other.exe", ""));
        var bus = new TestBus();
        bus.Register(new CommandRegistration(SpotifyOpen.Command, "spotify", async c =>
        {
            string? A(string k) => c.Args.TryGetProperty(k, out var v) ? v.GetString() : null;
            _asked.Add(c.Caller);
            var item = new SpotifyItem(A("exe"), A("target"), A("args"), A("lnk"), A("path"), A("aumid"));
            bool dry = c.Args.TryGetProperty("dryRun", out var d) && d.GetBoolean();
            return CommandResult.Success(JsonSerializer.SerializeToElement(SpotifyOpen.Answer(await launcher.Launch(item, _enabled, dry, A("source") ?? ""))));
        }));
        _bus.Listen((pid, from) => _heard.Add($"launched {pid} {from}"), from => _heard.Add("opening " + from));
        LauncherCommands.Register(bus, new LauncherCommands(svc));   // as the app does it: this is what gives the service the bus
        return svc;
    }

    [Fact]
    public async Task A_shortcut_or_an_app_id_that_is_Spotify_is_started_hidden_and_announced_and_Windows_opens_nothing()
    {
        var svc = await Make();
        Assert.Equal(new LaunchResult(true, "", false), await svc.LaunchAsync(_spotify.Id));
        Assert.Equal("launch " + string.Join(' ', SpotifyLauncher.Arguments), Assert.Single(_proc.Did));
        Assert.Equal(new[] { $"launched {FakeSpotify.NewPid} the launcher" }, _heard);
        Assert.Empty(_opened);
        Assert.Equal("launcher", Assert.Single(_asked));
        Assert.DoesNotContain(_spotify.Path, _log.All);
        Assert.DoesNotContain(Exe, _log.All);

        _proc.Pids.Clear(); _proc.Did.Clear();
        svc = await Make();
        Assert.True((await svc.LaunchAsync(_byId.Id)).Ok);
        Assert.Single(_proc.Did);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task Any_other_row_the_Store_Spotify_and_a_shortcut_with_its_own_arguments_open_as_before()
    {
        var svc = await Make();
        _args = "--uri=x";
        foreach (var row in new[] { _other, _store, _spotify })
        {
            _opened.Clear();
            Assert.Equal(new LaunchResult(true, "", false, 1), await svc.LaunchAsync(row.Id));
            Assert.Single(_opened);
        }
        Assert.Empty(_proc.Did);
        Assert.Empty(_heard);
    }

    [Fact]
    public async Task A_running_Spotify_and_the_feature_switched_off_open_as_before_with_nothing_added_to_the_row()
    {
        var svc = await Make();
        _proc.Pids.Add(77);
        Assert.Equal(new LaunchResult(true, "", false, 1), await svc.LaunchAsync(_spotify.Id));
        Assert.Equal(new[] { "opening the launcher" }, _heard);
        _proc.Pids.Clear(); _heard.Clear();
        _enabled = false;
        Assert.Equal(new LaunchResult(true, "", false, 1), await svc.LaunchAsync(_spotify.Id));
        Assert.Empty(_heard);
        Assert.Equal(new[] { _spotify.Path, _spotify.Path }, _opened);
        Assert.Empty(_proc.Did);
    }

    [Fact]
    public async Task With_no_Spotify_feature_to_ask_the_row_opens_as_before()
    {
        var svc = await Make(withBus: false);
        Assert.Equal(new LaunchResult(true, "", false, 1), await svc.LaunchAsync(_spotify.Id));
        svc.Bus = new TestBus();   // a bus where nobody answers
        Assert.Equal(new LaunchResult(true, "", false, 1), await svc.LaunchAsync(_spotify.Id));
        Assert.Equal(2, _opened.Count);
    }

    [Fact]
    public async Task A_start_that_fails_opens_the_normal_way_and_the_row_says_why()
    {
        var svc = await Make();
        _proc.LaunchFails = "start " + Exe + " ENOENT";
        Assert.Equal(new LaunchResult(true, "Spotify would not start with Up next, so it opens the normal way", false, 1), await svc.LaunchAsync(_spotify.Id));
        Assert.Equal(_spotify.Path, Assert.Single(_opened));
        Assert.Empty(_heard);
        Assert.DoesNotContain(Exe, _log.All);
    }

    [Fact]
    public async Task A_dry_run_says_what_would_start_and_starts_nothing()
    {
        foreach (bool test in new[] { true, false })
        {
            var svc = await Make(test: test);
            var r = await svc.LaunchAsync(_spotify.Id, test ? null : true);
            Assert.True(r is { Ok: true, DryRun: true }, r.Reason);
            Assert.StartsWith("dry run: would start Spotify.exe ", r.Reason, StringComparison.Ordinal);
        }
        Assert.Empty(_proc.Did);
        Assert.Empty(_heard);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task A_shortcut_that_is_gone_says_so_and_Spotify_is_not_started()
    {
        var svc = await Make();
        _missing.Add(_spotify.Path);
        Assert.Equal(new LaunchResult(false, "the shortcut is gone from disk: " + _spotify.Path), await svc.LaunchAsync(_spotify.Id));
        Assert.Empty(_asked);
        Assert.Empty(_proc.Did);
        Assert.Empty(_opened);
    }
}
