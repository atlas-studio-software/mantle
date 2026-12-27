using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// settings.about and settings.openLogs (settings.js:762-789). The log path is made up; no folder is opened.
public class SettingsAboutTests
{
    static readonly string Log = Path.Combine("X:\\", "made", "up", "mantle.log");

    static void T(Func<Func<string, Task<CommandResult>>, Task> body, string? log, Func<string, Task<string?>>? open, bool test = false) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time, test);
        if (!test) { r.HookTakesAll(); r.Platform.Start(); }
        r.Host.Load(new[] { SettingsFeature.Descriptor(new SettingsFeature.Host(Clock: new HostClock(time), LogFile: log, OpenFolder: open)) });
        await r.Host.Installed;
        await body(async name => await r.Bus.CallAsync(name, null, "settings page"));
    });

    [Fact]
    public void About_says_the_build_the_uptime_and_the_log_folder() => T(async call =>
    {
        var a = await call("settings.about");
        Assert.True(a.Ok, a.Error);
        var r = a.Result;
        Assert.Equal(("live", Log, Path.GetDirectoryName(Log)), (r.GetProperty("mode").GetString(), r.GetProperty("logFile").GetString(), r.GetProperty("logDir").GetString()));
        Assert.True(r.GetProperty("startedAt").GetInt64() > 0);
        Assert.True(r.GetProperty("uptimeMs").GetInt64() >= 0);
        Assert.NotEmpty(r.GetProperty("dotnet").GetString()!);
        Assert.Matches(@"^\d+\.\d+\.\d+$", r.GetProperty("windows").GetString());
        Assert.True(r.GetProperty("welcome").GetBoolean());
        // a commit, or why there is none: never neither
        Assert.NotEqual(r.GetProperty("commit").ValueKind, r.GetProperty("commitReason").ValueKind);
    }, Log, null);

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("not shown yet", "waiting", null)]
    [InlineData("frost light", "frost", null)]
    [InlineData("frost soft", "frost", null)]
    [InlineData("fallback: the window's monitor could not be read", "solid", "the window's monitor could not be read")]
    [InlineData(@"fallback: the desktop still is missing: X:\made\up.png", "solid", "the copy of your wallpaper is missing")]
    [InlineData(@"fallback: the desktop still could not be read (Access to 'X:\made\up.png' is denied): X:\made\up.png", "solid", "the copy of your wallpaper could not be read")]
    [InlineData("fallback: the frosted still could not be made (boom)", "solid", "the blurred copy of your wallpaper could not be made")]
    [InlineData("fallback: no desktop still", "solid", "there is no copy of your wallpaper yet")]
    [InlineData("fallback: ", "solid", "Mantle gave no reason")]
    public void The_windows_glass_is_said_without_a_path_or_an_errors_text(string? state, string? glass, string? why)
        => Assert.Equal((glass, why), SettingsFeature.GlassOf(state));

    [Fact]
    public void About_asks_what_the_window_is_painted_with_every_time() => HostLoop.Run(async (_, time) =>
    {
        var state = "not shown yet";
        var r = new Rig(time, false);
        r.HookTakesAll(); r.Platform.Start();
        r.Host.Load(new[] { SettingsFeature.Descriptor(new SettingsFeature.Host(Clock: new HostClock(time), Glass: () => state)) });
        await r.Host.Installed;
        async Task<string?> Ask() => (await r.Bus.CallAsync("settings.about", null, "settings page")).Result.GetProperty("glass").GetString();
        Assert.Equal("waiting", await Ask());
        state = "frost light";
        Assert.Equal("frost", await Ask());
    });

    [Fact]
    public void Without_a_log_path_it_says_that() => T(async call =>
    {
        var r = (await call("settings.about")).Result;
        Assert.Equal(SettingsFeature.NoLogFile, r.GetProperty("logReason").GetString());
        Assert.Contains(SettingsFeature.NoLogFile, Say(await call("settings.openLogs")));
    }, null, _ => throw new InvalidOperationException("nothing to open"));

    [Fact]
    public void The_log_files_folder_is_what_opens()
    {
        var opened = new List<string>();
        T(async call => Assert.True((await call("settings.openLogs")).Ok), Log, d => { opened.Add(d); return Task.FromResult<string?>(null); });
        Assert.Equal([Path.GetDirectoryName(Log)!], opened);
    }

    [Fact]
    public void A_refused_folder_says_why() => T(async call =>
        Assert.Contains("Windows would not open the log folder (Win32Exception)", Say(await call("settings.openLogs"))), Log, _ => Task.FromResult<string?>("Win32Exception"));

    [Fact]
    public void A_folder_that_is_gone_says_so_and_nothing_is_started() => T(async call =>
        // the real opener, on a folder that cannot be there
        Assert.Contains("(it is not there)", Say(await call("settings.openLogs"))), Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "mantle.log"), null);

    [Fact]
    public void A_test_run_opens_nothing()
    {
        var opened = 0;
        T(async call =>
        {
            Assert.Equal("test", (await call("settings.about")).Result.GetProperty("mode").GetString());
            var a = await call("settings.openLogs");
            Assert.True(a.Ok, a.Error);
            Assert.True(a.Result.GetProperty("dryRun").GetBoolean());
        }, Log, _ => { opened++; return Task.FromResult<string?>(null); }, test: true);
        Assert.Equal(0, opened);
    }

    [Theory]
    [InlineData("0.1.1+21c3e905aabbccddeeff00112233445566778899", "0.1.1", "21c3e905aabbccddeeff00112233445566778899")]
    [InlineData("0.1.1", "0.1.1", null)]
    [InlineData("0.1.1+local", "0.1.1", null)]
    [InlineData("0.1.1+abc", "0.1.1", null)]
    [InlineData("", null, null)]
    [InlineData(null, null, null)]
    public void The_version_and_the_commit_come_apart(string? said, string? version, string? commit) => Assert.Equal((version, commit), SettingsFeature.Build.Split(said));

    static string Say(CommandResult a) => a.Error ?? (a.Result.ValueKind == System.Text.Json.JsonValueKind.Undefined ? "" : a.Result.GetRawText());
}
