using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Platform;
using Mantle.Core.Tests.Search;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>The power rows (LAU-201..210). The exe, the disk and the helper are all fakes: nothing here can touch the PC's power.</summary>
public sealed class LauncherPowerTests
{
    const string Sys = @"C:\Windows\System32";

    sealed class W
    {
        public readonly List<string> Ran = new(), Log = new();
        public readonly FakePlatform Platform = new();
        public PowerExit Exit = new(0);
        public SleepStates? States;
        public bool There = true, Dry;
        public string? Env;
        public LauncherPower P => new()
        {
            DryRun = Dry, Log = Log.Add, Platform = Platform, System32 = Sys, ReadSleep = () => new(States),
            Exists = _ => There, Env = k => k == LauncherPower.DryEnv ? Env : null,
            Start = (exe, args) => { Ran.Add(exe + " " + string.Join(" ", args)); return new(Exit); },
        };
        public async Task<string> Go(string action, bool confirmed = true) { var r = await P.RunAsync(action, confirmed); Assert.True(r.Ok, r.Reason); return Ran.LastOrDefault() ?? r.Reason; }
        public async Task<string> No(string action, bool confirmed = true) { var r = await P.RunAsync(action, confirmed); Assert.False(r.Ok); return r.Reason; }
    }

    static SleepStates States(bool fast) => new(true, "", true, "", true, "S0", "", fast);

    [Fact]
    public async Task LockRunsLockWorkStationWithoutAsking()      // LAU-201
        => Assert.Equal(Sys + @"\rundll32.exe user32.dll,LockWorkStation", await new W().Go("lock", confirmed: false));

    [Fact]
    public async Task SleepGoesThroughTheHelper()      // LAU-202
    {
        var w = new W();
        Assert.Equal("Sleep is unavailable right now: the Mantle helper is not connected", await w.No("sleep", false));
        w.Platform.Start();
        Assert.Equal("Sleep needs a newer Mantle helper: restart Mantle to update it", await w.No("sleep", false));
        w.Platform.Answer("session", """{"ok":true}""");
        Assert.Equal(new LaunchResult(true), await w.P.RunAsync("sleep", false));       // no confirm
        var call = w.Platform.Calls.Last();
        Assert.Equal("session", call.Verb);
        Assert.Equal("""{"action":"sleep","dryRun":false}""", call.ArgsJson);
        Assert.Equal(TimeSpan.FromSeconds(4), call.Timeout);
        w.Platform.Answer("session", """{"ok":false,"reason":"a program is keeping the PC awake"}""");
        Assert.Equal("Sleep did not happen: a program is keeping the PC awake", await w.No("sleep"));
        w.Platform.Answer("session", """{"ok":false}""");
        Assert.Equal("Sleep did not happen: Windows said no and gave no reason", await w.No("sleep"));
        w.Platform.Handle("session", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 4 s"));
        Assert.Equal("Sleep did not happen: no answer in 4 s", await w.No("sleep"));
        Assert.Empty(w.Ran);        // never rundll32: that form would hibernate
    }

    [Fact]
    public async Task RestartNeverForcesAppsClosed()      // LAU-203
        => Assert.Equal(Sys + @"\shutdown.exe /r /t 0", await new W().Go("restart"));

    [Fact]
    public async Task ShutDownKeepsFastStartupOnlyWhenWindowsHasIt()      // LAU-204
    {
        Assert.Equal(Sys + @"\shutdown.exe /s /hybrid /t 0", await new W { States = States(fast: true) }.Go("shutdown"));
        Assert.Equal(Sys + @"\shutdown.exe /s /t 0", await new W { States = States(fast: false) }.Go("shutdown"));
        Assert.Equal(Sys + @"\shutdown.exe /s /t 0", await new W { States = null }.Go("shutdown"));
    }

    [Fact]
    public async Task SignOutLogsOff()      // LAU-205
        => Assert.Equal(Sys + @"\shutdown.exe /l", await new W().Go("signout"));

    [Fact]
    public async Task HibernateRunsAndIsOnlyListedWhereWindowsHasIt()      // LAU-206
    {
        Assert.Equal(Sys + @"\shutdown.exe /h", await new W().Go("hibernate", confirmed: false));
        using var fx = new LauncherGoldenTests.Fixture();
        foreach (bool has in new[] { true, false })
        {
            var inputs = new IndexInputs
            {
                Clock = new Mantle.Core.Tests.Features.ManualTime(),   // the wait for the Store list ends with the list, not with 4 real seconds
                Roots = fx.Inputs.Roots, ProfileFiles = fx.Inputs.ProfileFiles, ReadStore = fx.Inputs.ReadStore,
                ReadSleep = _ => Task.FromResult(new SleepStates(true, "", has, has ? "" : "hibernation is off", true, "S3", "", false)),
            };
            var svc = new LauncherService(inputs, test: true);
            var snap = await svc.IndexAsync(refresh: true);
            Assert.Equal(has, snap.Items.Any(i => i.Kind == "power" && i.Path == "hibernate"));
        }
    }

    [Fact]
    public async Task ExactlyThreeAskFirst()      // LAU-207
    {
        var w = new W();
        Assert.Equal("Restart asks first: press Enter on it twice", await w.No("restart", false));
        Assert.Equal("Shut down asks first: press Enter on it twice", await w.No("shutdown", false));
        Assert.Equal("Sign out asks first: press Enter on it twice", await w.No("signout", false));
        Assert.Empty(w.Ran);
        Assert.Equal(["restart", "shutdown", "signout"], PowerRows.Power.Where(p => p.Confirm != null).Select(p => p.Action).Order(StringComparer.Ordinal));
        // the word "true" is not a yes
        using var fx = new LauncherGoldenTests.Fixture();
        var cmds = new LauncherCommands(new LauncherService(fx.Inputs, test: true) { Power = w.P });
        var r = await cmds.PowerCmd(Call(new JsonObject { ["action"] = "restart", ["confirmed"] = "true" }));
        Assert.Equal("Restart asks first: press Enter on it twice", r.Result.GetProperty("reason").GetString());
        Assert.Empty(w.Ran);
        r = await cmds.PowerCmd(Call(new JsonObject { ["action"] = "restart", ["confirmed"] = true }));
        Assert.True(r.Result.GetProperty("ok").GetBoolean());
        Assert.Single(w.Ran);
    }

    static CommandCall Call(JsonObject o) => new("launcher.power", JsonDocument.Parse(o.ToJsonString()).RootElement.Clone(), "launcher", CancellationToken.None);

    [Fact]
    public async Task AFailureSaysWhatWindowsSaid()      // LAU-208
    {
        var w = new W();
        Assert.Equal("there is no power action called \"explode\"", await w.No("explode"));
        w.There = false;
        Assert.Equal(@"Restart did not happen: C:\Windows\System32\shutdown.exe is missing", await w.No("restart"));
        Assert.Empty(w.Ran);
        w.There = true;
        w.Exit = new(1190, "\r\n A system shutdown has already been scheduled.(1190)\r\nmore\r\n");
        Assert.Equal("Restart did not happen: shutdown.exe exited 1190 — A system shutdown has already been scheduled.(1190)", await w.No("restart"));
        w.Exit = new(5);
        Assert.Equal("Restart did not happen: shutdown.exe exited 5", await w.No("restart"));
        w.Exit = new(null, "", "Access is denied");
        Assert.Equal("Restart did not happen: Access is denied", await w.No("restart"));
        w.Exit = new(null);     // still running after 1.5 s has not failed
        Assert.True((await w.P.RunAsync("restart", true)).Ok);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), LauncherPower.ExitWait);
    }

    /// The real starter, with programs that touch nothing: one that fails with a sentence, one that is not there.
    [Fact]
    public async Task TheRealStarterReadsTheCodeAndTheWords()      // LAU-208
    {
        string cmd = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var r = await LauncherPower.StartExe(cmd, ["/d", "/c", "echo", "no", "thanks&exit", "3"]);
        Assert.Null(r.StartError);
        Assert.True(r.Code is 3 or null, "exit " + r.Code);
        if (r.Code == 3) Assert.Equal("no thanks", r.Output.Trim());
        Assert.NotNull((await LauncherPower.StartExe(@"C:\nope\nothing.exe", [])).StartError);
    }

    [Fact]
    public async Task ADryRunSaysAndLogsTheCommandAndRunsNothing()      // LAU-209
    {
        foreach (var w in new[] { new W { Dry = true }, new W { Env = "1" } })
        {
            var r = await w.P.RunAsync("restart", true);
            string line = "\"" + Sys + "\\shutdown.exe\" /r /t 0";
            Assert.Equal(new LaunchResult(true, "dry run: would run " + line, true), r);
            Assert.Equal(["mantle: power dry run: would run: " + line], w.Log);
            Assert.False((await w.P.RunAsync("restart", false)).Ok);        // it asks first in a dry run too
            w.Platform.Start();
            w.Platform.Answer("session", """{"ok":true,"wouldCall":"SetSuspendState(FALSE,FALSE,FALSE)","afterMs":350,"mode":"S0 Low Power Idle"}""");
            r = await w.P.RunAsync("sleep", false);
            Assert.Equal("dry run: would call SetSuspendState(FALSE,FALSE,FALSE) in the sidecar after 350 ms (S0 Low Power Idle)", r.Reason);
            Assert.Contains("\"dryRun\":true", w.Platform.Calls.Last().ArgsJson);
            Assert.Empty(w.Ran);
        }
        Assert.Equal("1", new W { Env = "1" }.P.Env(LauncherPower.DryEnv));
    }

    [Fact]
    public async Task TheCommandTakesARowOrAnAction()      // LAU-210
    {
        using var fx = new LauncherGoldenTests.Fixture();
        var w = new W();
        w.Platform.Start();
        w.Platform.Answer("session", """{"ok":true}""");
        var log = new ListLog();
        var svc = new LauncherService(fx.Inputs, test: true, log) { Power = w.P };
        await svc.IndexAsync();
        var cmds = new LauncherCommands(svc);
        string id = svc.Current.Items.First(i => i.Kind == "power" && i.Path == "lock").Id;
        var r = await cmds.PowerCmd(Call(new JsonObject { ["id"] = id }));
        Assert.True(r.Ok && r.Result.GetProperty("ok").GetBoolean());
        Assert.Single(w.Ran, x => x.Contains("LockWorkStation"));
        r = await cmds.PowerCmd(Call(new JsonObject { ["action"] = "sleep" }));
        Assert.True(r.Result.GetProperty("ok").GetBoolean());
        r = await cmds.PowerCmd(Call(new JsonObject()));
        Assert.False(r.Result.GetProperty("ok").GetBoolean());
        Assert.Equal("launcher.power needs an action", r.Result.GetProperty("reason").GetString());
        Assert.Contains("launcher: power: ok", log.Lines);
        // the service a --test run makes for itself is dry
        var own = await new LauncherService(fx.Inputs, test: true).PowerAsync("lock", null, false);
        Assert.True(own.Ok && own.DryRun);
    }
}
