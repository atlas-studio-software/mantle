using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager.Helper;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Helper;

// The administrator helper's client. Every program, file and pipe is made up (FakeAdminOs): nothing starts here.
public sealed class AdminHelperTests
{
    private const string Verb = "taskmgr.endpid";
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);

    private static (FakeAdminOs Os, AdminHelper Helper, List<string> Log) Make(ManualTime time, bool setUp = true)
    {
        var os = new FakeAdminOs();
        if (setUp) os.SetUp();
        var log = new List<string>();
        return (os, new AdminHelper(new HostClock(time), FakeAdminOs.Paths, os, log.Add), log);
    }

    private static JsonObject Args(int pid = 700) => new() { ["pid"] = pid, ["created"] = "77", ["force"] = true };
    private static async Task Wait(HostLoop loop, Func<bool> until) { for (var i = 0; i < 500 && !until(); i++) { await Task.Yield(); } Assert.True(until()); }

    // ------------------------------------------------------------------ how it stands

    [Fact]
    public void Status_says_each_state_in_words() => HostLoop.Run((loop, time) =>
    {
        void Is(bool exe, string? version, bool installed, bool stale, string reason)
        {
            var (os, h, _) = Make(time, setUp: false);
            if (exe) os.Files[Path.Combine(FakeAdminOs.Install, "mantle.elevated.exe")] = "";
            if (version is not null) os.Files[Path.Combine(FakeAdminOs.Install, "version.txt")] = version;
            var s = h.Status();
            Assert.Equal((installed, stale, installed && !stale, false, reason), (s.Installed, s.Stale, s.Ready, s.Running, s.Reason));
        }
        Is(false, null, false, false, "The administrator helper is not set up yet.");
        Is(false, "3", false, false, "The helper is registered but its program is missing; set it up again.");
        Is(true, null, false, false, "The helper program is present but not registered; set it up again.");
        Is(true, "2", true, true, "A newer administrator helper is available (installed 2, need 3); set it up again.");
        Is(true, "3\r\n", true, false, "Administrator access is set up.");
        return Task.CompletedTask;
    });

    [Fact]
    public void Its_state_is_looked_up_again_after_two_seconds_and_not_before() => HostLoop.Run((loop, time) =>
    {
        var (os, h, _) = Make(time, setUp: false);
        Assert.False(h.Status().Installed);
        os.Files[Path.Combine(FakeAdminOs.Install, "mantle.elevated.exe")] = "";
        os.Files[Path.Combine(FakeAdminOs.Install, "version.txt")] = AdminHelper.Expected;
        time.AdvanceMs(1900);
        Assert.False(h.Status().Installed);
        time.AdvanceMs(200);
        Assert.True(h.Status().Ready);
        Assert.Empty(os.Runs);      // looking never makes Windows ask
        return Task.CompletedTask;
    });

    [Fact]
    public void The_client_the_helper_and_the_set_up_script_agree()
    {
        var root = Root();
        string File(params string[] at) => System.IO.File.ReadAllText(Path.Combine(at.Prepend(root).ToArray()));
        var program = File("sidecar", "elevated", "Program.cs");
        var script = File("tools", "mantle-elevated-setup.ps1");
        Assert.Equal(AdminHelper.Expected, File("sidecar", "elevated", "VERSION").Trim());
        Assert.Contains($"public const string Version = \"{AdminHelper.Expected}\";", program);
        Assert.Contains($"public const string PipeName = \"{AdminHelper.PipeName}\";", program);
        Assert.Contains($"$TaskName = '{AdminHelper.TaskName}'", script);
        Assert.Contains($"$exeName = '{AdminHelper.ExeName}'", script);
        Assert.Contains(@"$InstallDir = ""$env:ProgramFiles\Mantle\Elevated""", script);
        Assert.Contains("'install','uninstall','status'", script);
        Assert.Equal(root, AdminHelperPaths.FindKit(AppContext.BaseDirectory, System.IO.File.Exists));
        Assert.Null(AdminHelperPaths.FindKit(@"C:\Somewhere\Else", _ => false));
    }

    // The published folder is no checkout: publish.ps1 has to put the set-up kit where this copy looks for it.
    [Fact]
    public void The_published_folder_gets_the_set_up_kit_where_it_is_looked_for()
    {
        var root = Root();
        var publish = File.ReadAllText(Path.Combine(root, "native", "tools", "publish.ps1"));
        var list = Regex.Match(publish, @"\$helperKit = @\(([^)]*)\)");
        Assert.True(list.Success);
        var kit = Regex.Matches(list.Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(new[] { AdminHelperPaths.Script, AdminHelperPaths.KitVersion, AdminHelperPaths.KitExe }, kit);
        // built from this checkout before anything is published, and a folder without it is no build to run
        var build = publish.IndexOf(@"& (Join-Path $repo 'sidecar\elevated\build.ps1')", StringComparison.Ordinal);
        Assert.InRange(build, 1, publish.IndexOf("& dotnet @cmd", StringComparison.Ordinal));
        Assert.Contains("FAILED (the administrator helper was not built: ", publish);

        // the set-up script looks for the other two from its own folder's parent, in a checkout and in a published folder
        var script = File.ReadAllText(Path.Combine(root, AdminHelperPaths.Script));
        Assert.Contains("$repo = Split-Path -Parent $here", script);
        Assert.Contains($"Join-Path $repo '{AdminHelperPaths.KitVersion}'", script);
        Assert.Contains($"Join-Path $repo '{AdminHelperPaths.KitExe}'", script);

        // only publishing builds it: an ordinary build or test run never needs it
        Assert.DoesNotContain("elevated", File.ReadAllText(Path.Combine(root, "native", "src", "Mantle.App", "Mantle.App.csproj")));
    }

    // ------------------------------------------------------------------ asking

    [Fact]
    public void A_question_starts_the_task_greets_with_the_files_token_and_brings_the_answer() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, log) = Make(time);
        JsonObject? file = null;
        os.Greet = _ => { file = JsonNode.Parse(os.Files[FakeAdminOs.Shake])!.AsObject(); return null; };
        os.Answer = o => $$"""{"id":{{o["id"]}},"ok":true,"result":{"ok":true,"pids":[700]} }""";
        var a = await h.RunAsync(Verb, Args(), Ten);
        Assert.True(a.Ok);
        Assert.Equal(700, a.Result.GetProperty("pids")[0].GetInt32());

        var run = Assert.Single(os.Runs);
        Assert.Equal(("schtasks", false), (run.File, run.Elevated));
        Assert.Equal(new[] { "/Run", "/TN", "Mantle Elevated Helper" }, run.Args);
        var token = file!["token"]!.GetValue<string>();
        Assert.Matches("^[0-9a-f]{64}$", token);
        Assert.Equal(4242, file["pid"]!.GetValue<int>());
        Assert.Equal(token, os.Last.Got[0]["hello"]!.GetValue<string>());
        var q = os.Last.Got[1];
        Assert.Equal((Verb, 700, "77", true), (q["cmd"]!.GetValue<string>(), q["pid"]!.GetValue<int>(), q["created"]!.GetValue<string>(), q["force"]!.GetValue<bool>()));
        Assert.True(h.Status().Running);
        Assert.DoesNotContain(log, l => l.Contains(token) || l.Contains("700") || l.Contains(@"C:\"));
    });

    [Fact]
    public void A_no_of_the_command_itself_stays_inside_the_answer() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.Answer = o => $$"""{"id":{{o["id"]}},"ok":true,"result":{"ok":false,"needsAdmin":true,"reason":"access denied"} }""";
        var a = await h.RunAsync(Verb, Args(), Ten);
        Assert.True(a.Ok);
        Assert.True(a.Result.GetProperty("needsAdmin").GetBoolean());
        os.Answer = o => $$"""{"id":{{o["id"]}},"ok":false,"error":"not allowed","reason":"not an elevated Task Manager command"}""";
        Assert.Equal((PlatformOutcome.Failed, "not an elevated Task Manager command"), Said(await h.RunAsync("shell.exec", new JsonObject(), Ten)));
        os.Answer = o => $$"""{"id":{{o["id"]}},"ok":false}""";
        Assert.Equal("the administrator helper said no and gave no reason", (await h.RunAsync(Verb, Args(), Ten)).Error);
        Assert.Single(os.Lines);   // one connection for all three
    });

    private static (PlatformOutcome, string?) Said(PlatformReply r) => (r.Outcome, r.Error);

    [Theory]
    [InlineData(null, "The administrator helper is not set up yet.")]
    [InlineData("2", "A newer administrator helper is available (installed 2, need 3); set it up again.")]
    public void Not_set_up_or_an_older_one_starts_nothing(string? version, string why) => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time, setUp: false);
        if (version is not null) os.SetUp(version);
        Assert.Equal((PlatformOutcome.Failed, why), Said(await h.RunAsync(Verb, Args(), Ten)));
        Assert.Empty(os.Runs);
        Assert.False(os.Files.ContainsKey(FakeAdminOs.Shake));
    });

    [Fact]
    public void Two_at_once_share_one_helper() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.Closed = 2;
        var both = new[] { h.RunAsync(Verb, Args(1), Ten).AsTask(), h.RunAsync("taskmgr.details", Args(2), Ten).AsTask() };
        await Wait(loop, () => time.PendingTimers > 0);
        time.AdvanceMs(120); time.AdvanceMs(120);
        var got = await Task.WhenAll(both);
        Assert.All(got, a => Assert.True(a.Ok));
        Assert.Equal((1, 1), (os.Starts, os.Lines.Count));
        Assert.Equal(3, os.Last.Got.Count);
    });

    [Fact]
    public void Answers_find_their_question_in_any_order() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.Answer = _ => null;
        var (a, b) = (h.RunAsync("taskmgr.details", Args(1), Ten).AsTask(), h.RunAsync(Verb, Args(2), Ten).AsTask());
        await Wait(loop, () => os.Lines.Count == 1 && os.Last.Got.Count == 3);
        string Reply(int at) => $$"""{"id":{{os.Last.Got[at]["id"]}},"ok":true,"result":{"for":{{os.Last.Got[at]["pid"]}} } }""";
        os.Last.Say("not json");
        os.Last.Say(Reply(2));
        os.Last.Say(Reply(1));
        Assert.Equal((1, 2), ((await a).Result.GetProperty("for").GetInt32(), (await b).Result.GetProperty("for").GetInt32()));
    });

    // ------------------------------------------------------------------ every way it can go wrong

    [Fact]
    public void A_file_that_cannot_be_written_or_a_task_that_does_not_start_says_so() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.NoWrite = "the disk is full";
        Assert.Equal((PlatformOutcome.Failed, "Could not write the handshake file: the disk is full"), Said(await h.RunAsync(Verb, Args(), Ten)));
        Assert.Empty(os.Runs);
        os.NoWrite = null;
        os.Run = _ => new(1);
        Assert.Equal("Could not start the administrator helper: schtasks /Run exited 1", (await h.RunAsync(Verb, Args(), Ten)).Error);
        os.Run = _ => new(null, "it did not finish in 6 seconds");
        Assert.Equal("Could not start the administrator helper: it did not finish in 6 seconds", (await h.RunAsync(Verb, Args(), Ten)).Error);
        Assert.False(os.Files.ContainsKey(FakeAdminOs.Shake));   // no token is left lying about
        os.Run = _ => new(0);
        Assert.True((await h.RunAsync(Verb, Args(), Ten)).Ok);
    });

    [Fact]
    public void Nobody_on_the_pipe_is_given_up_after_eight_seconds_with_one_more_start_on_the_way() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.Closed = -1;
        var asked = h.RunAsync(Verb, Args(), TimeSpan.FromSeconds(30)).AsTask();
        var ms = 0;
        for (; !asked.IsCompleted && ms < 20000; ms += 40) { time.AdvanceMs(40); if (ms < 2400) Assert.Equal(1, os.Starts); }
        Assert.InRange(ms, 7000, 8200);
        Assert.Equal((PlatformOutcome.Failed, "The administrator helper did not open its channel in time."), Said(await asked));
        Assert.Equal(2, os.Starts);
        Assert.False(os.Files.ContainsKey(FakeAdminOs.Shake));
        Assert.False(h.Status().Running);
    });

    [Theory]
    [InlineData("""{"id":null,"ok":false,"error":"refused","reason":"the connecting process is in a different session"}""", "the connecting process is in a different session")]
    [InlineData("""{"id":null,"ok":false}""", "The administrator helper refused the connection.")]
    public void A_helper_that_does_not_know_this_Mantle_says_why(string line, string why) => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        (os.Greet, os.Answer) = (_ => line, _ => null);
        Assert.Equal((PlatformOutcome.Failed, why), Said(await h.RunAsync(Verb, Args(), Ten)));
        Assert.True(os.Last.Gone);
    });

    [Fact]
    public void One_that_closes_fails_who_waits_and_the_next_question_starts_it_again() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.Answer = _ => null;
        var asked = h.RunAsync(Verb, Args(), Ten).AsTask();
        await Wait(loop, () => os.Lines.Count == 1 && os.Last.Got.Count == 2);
        var first = os.Last.Got[0]["hello"]!.GetValue<string>();
        os.Last.Say(null);
        Assert.Equal((PlatformOutcome.Failed, "The administrator helper closed the connection."), Said(await asked));
        os.Answer = o => $$"""{"id":{{o["id"]}},"ok":true,"result":{} }""";
        Assert.True((await h.RunAsync(Verb, Args(), Ten)).Ok);
        Assert.Equal((2, 2), (os.Starts, os.Lines.Count));
        Assert.NotEqual(first, os.Last.Got[0]["hello"]!.GetValue<string>());   // a token is for one connection
    });

    [Fact]
    public void A_line_that_cannot_be_sent_says_why() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        Assert.True((await h.RunAsync(Verb, Args(), Ten)).Ok);
        os.Last.NoSend = "the pipe is broken";
        Assert.Equal("Could not send to the administrator helper: the pipe is broken", (await h.RunAsync(Verb, Args(), Ten)).Error);
        Assert.False(h.Status().Running);
    });

    [Fact]
    public void A_silent_helper_times_out_and_its_late_answer_is_nobodys() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.Answer = _ => null;
        var asked = h.RunAsync(Verb, Args(), Ten).AsTask();
        await Wait(loop, () => os.Lines.Count == 1 && os.Last.Got.Count == 2);
        time.AdvanceMs(9999);
        Assert.False(asked.IsCompleted);
        time.AdvanceMs(1);
        Assert.Equal((PlatformOutcome.TimedOut, "The administrator helper did not answer \"taskmgr.endpid\" in time."), Said(await asked));
        os.Last.Say($$"""{"id":{{os.Last.Got[1]["id"]}},"ok":true,"result":{} }""");
        os.Answer = o => $$"""{"id":{{o["id"]}},"ok":true,"result":{"mine":1} }""";
        Assert.Equal(1, (await h.RunAsync(Verb, Args(), Ten)).Result.GetProperty("mine").GetInt32());
        Assert.Single(os.Lines);
    });

    [Fact]
    public void It_is_let_go_after_a_minute_and_a_half_without_a_question() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        await h.RunAsync(Verb, Args(), Ten);
        time.AdvanceMs(80_000);
        await h.RunAsync(Verb, Args(), Ten);
        time.AdvanceMs(80_000);
        Assert.False(os.Last.Gone);
        time.AdvanceMs(10_000);
        Assert.True(os.Last.Gone);
        Assert.False(h.Status().Running);
        Assert.Equal(0, time.PendingTimers);
    });

    // ------------------------------------------------------------------ set up and remove

    [Fact]
    public void Set_up_asks_Windows_once_and_is_ready_after() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time, setUp: false);
        os.PutKit();
        Assert.False(h.Status().Ready);
        os.Run = r => { if (r.Elevated) os.SetUp(); return new(0) { Output = "3\r\n" }; };
        Assert.True((await h.SetUpAsync()).Ok);
        var asked = Assert.Single(os.Asked);
        Assert.Equal("powershell", asked.File);
        Assert.Equal(new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(FakeAdminOs.Kit, "tools", "mantle-elevated-setup.ps1"), "-Mode", "install" }, asked.Args);
        Assert.True(h.Status().Ready);   // at once, not after the two seconds a look is good for
    });

    [Fact]
    public void A_no_to_Windows_is_quiet_and_every_other_end_has_words() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time, setUp: false);
        os.PutKit();
        var end = new ProgramEnd(null, null, Declined: true);
        os.Run = r => r.Elevated ? end : new(0) { Output = "3" };
        Assert.True((await h.SetUpAsync()).Cancelled);
        end = new(1);
        Assert.Equal("the set-up stopped (code 1)", (await h.SetUpAsync()).Reason);
        end = new(null, "it did not finish in 240 seconds");
        Assert.Equal("it did not finish in 240 seconds", (await h.SetUpAsync()).Reason);
        end = new(0);
        Assert.Equal("The administrator helper is not set up yet.", (await h.SetUpAsync()).Reason);   // it said yes and did nothing
    });

    [Fact]
    public void A_set_up_that_cannot_work_never_makes_Windows_ask() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time, setUp: false);
        Assert.Equal("this copy of Mantle came without the administrator helper", (await h.SetUpAsync()).Reason);
        os.PutKit("2");
        Assert.Equal("the administrator helper beside this Mantle is version 2, and it needs 3", (await h.SetUpAsync()).Reason);
        os.PutKit();
        os.Run = _ => new(0) { Output = "2\r\n" };   // the number was raised, the program not built again
        Assert.Equal("the administrator helper beside this Mantle is version 2, and it needs 3", (await h.SetUpAsync()).Reason);
        os.Run = _ => new(null, "Windows did not start it");
        Assert.Equal("the administrator helper beside this Mantle does not run (Windows did not start it)", (await h.SetUpAsync()).Reason);
        var none = new AdminHelper(new HostClock(time), FakeAdminOs.Paths with { Kit = null }, os);
        Assert.Equal("this copy of Mantle came without the administrator helper", (await none.SetUpAsync()).Reason);
        Assert.Empty(os.Asked);
    });

    [Fact]
    public void Remove_lets_go_first_and_says_when_it_is_still_there() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time);
        os.PutKit();
        await h.RunAsync(Verb, Args(), Ten);
        Assert.Equal("the helper is still there", (await h.RemoveAsync()).Reason);
        Assert.True(os.Last.Gone);
        os.Run = r => { os.Files.Remove(Path.Combine(FakeAdminOs.Install, "mantle.elevated.exe")); os.Files.Remove(Path.Combine(FakeAdminOs.Install, "version.txt")); return new(0); };
        Assert.True((await h.RemoveAsync()).Ok);
        Assert.Equal("uninstall", os.Asked.Last().Args[^1]);
        Assert.Equal("The administrator helper is not set up yet.", h.Status().Reason);
    });

    // ------------------------------------------------------------------ in the task manager

    private static TaskShellHost Host(ManualTime time, bool test, string answer) =>
        new((_, _, _) => new(PlatformReply.Success(System.Text.Json.JsonDocument.Parse(answer).RootElement.Clone())), new HostClock(time)) { Test = test };

    [Fact]
    public void A_refusal_offers_the_set_up_and_goes_through_the_helper_once_it_is_there() => HostLoop.Run(async (loop, time) =>
    {
        var (os, h, _) = Make(time, setUp: false);
        var calls = new TaskCalls(Host(time, false, """{"ok":false,"needsAdmin":true,"reason":"access denied"}""").WithAdminHelper(h));
        foreach (var version in new[] { null, "2" })
        {
            if (version is not null) os.SetUp(version);
            time.AdvanceMs(2000);
            var no = await calls.AskAsync(Verb, Args(), Ten);
            Assert.False(calls.HasAdmin);
            Assert.Equal((false, true, "needs administrator: access denied. " + TaskCalls.Hint), (no.Ok, no.Setup, no.Reason));
            Assert.True((await calls.AdminAsync(Verb, Args(), Ten)).Setup);
        }
        Assert.Empty(os.Runs);
        os.SetUp();
        time.AdvanceMs(2000);
        Assert.True((await calls.AskAsync(Verb, Args(), Ten)).Ok);
        Assert.Equal(1, os.Starts);
    });

    [Fact]
    public void A_test_Mantle_gets_no_helper() => HostLoop.Run((loop, time) =>
    {
        var (os, h, _) = Make(time);
        var host = Host(time, true, "{}").WithAdminHelper(h);
        Assert.Null(host.Admin); Assert.Null(host.SetUpAdmin); Assert.Null(host.AdminReady);
        Assert.Empty(os.Runs);
        return Task.CompletedTask;
    });

    internal static string Root([CallerFilePath] string here = "")
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "sidecar", "elevated", "VERSION"))) return d.FullName;
        throw new InvalidOperationException("no checkout above " + Path.GetFileName(here));
    }
}
