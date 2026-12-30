using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager;

// "Get ready to game" when a game really starts and ends, on the real feature host: Electron's lib/features/taskmgr.test.js:320-380.
// Every process, close and start is a stand-in.
public sealed partial class TaskMgrFeatureTests
{
    const string DrawId = @"c:\apps\draw.exe", MailId = @"c:\apps\mail.exe", Playing = "VALORANT";
    static readonly string PDraw = ShellRig.Proc(20, "draw.exe", 300, windows: 1, desc: "Fabrikam Draw"), PMail = ShellRig.Proc(30, "mail.exe", 50, windows: 1, desc: "Contoso Mail"),
        PNotes = ShellRig.Proc(40, "notes.exe", 40, windows: 1, desc: "Contoso Notes"), PSelf = ShellRig.Proc(100, "MantleNative.exe", 70, windows: 1);

    sealed class G
    {
        public Rig R = null!;
        public readonly List<string> Ran = new();
        public string? RunFails;
        public Func<string, bool> There = _ => true;
        public Mantle.Core.Tests.Features.MemoryStore Store => R.Stores.Get("features\\taskmgr.json");
        public JsonElement Last => Store.TryGet("lastAuto", out var v) ? v : default;
        public JsonElement[] Rows => Last.GetProperty("results").EnumerateArray().ToArray();
        public JsonElement[] Back => Last.GetProperty("reopened").GetProperty("results").EnumerateArray().ToArray();
        public JsonElement[] Closes => R.Platform.Calls.Where(c => c.Verb == "taskmgr.close").Select(c => { using var d = JsonDocument.Parse(c.ArgsJson); return d.RootElement.Clone(); }).ToArray();
        public int Snaps => R.Platform.Calls.Count(c => c.Verb == "taskmgr.snapshot");
        public void Running(params string[] procs) => R.Platform.Answer("taskmgr.snapshot", ShellRig.Snap(1000, procs.Append(PSelf).ToArray()));
        public void Choose(bool auto, params (string Id, bool Reopen)[] ticks)
        {
            Store.Put("autoFree", JsonValue.Create(auto));
            var o = new JsonObject();
            foreach (var (id, reopen) in ticks) o[id] = new JsonObject { ["on"] = true, ["reopen"] = reopen, ["name"] = "x" };
            Store.Put("ticks", o);
        }
        public async Task Turn(double ms = 0) { if (ms > 0) R.Time.AdvanceMs(ms); for (int i = 0; i < 20; i++) await Task.Yield(); }
        public async Task Starts() { R.Host.GameWatch.Say(new GameNow(true, new[] { Playing }, Playing, false, GameList.Builtin)); await Turn(); }
        public async Task Ends() { R.Host.GameWatch.Say(GameNow.None); await Turn(); }
    }

    static void Game(Func<G, Task> body, bool test = false) => HostLoop.Run(async (_, time) =>
    {
        var g = new G { R = new Rig(time, test: test) };
        g.R.HookTakesAll();
        g.Running(PDraw, PMail, PNotes);
        g.R.Platform.Answer("taskmgr.close", """{"done":true,"how":"wm_close"}""");
        g.R.Platform.Handle("taskmgr.cmdline", a => PlatformReply.Success(FeatureOptions.Parse(a.GetProperty("pid").GetInt32() == 20
            ? """{"path":"C:\\Apps\\draw.exe","cmdline":"\"C:\\Apps\\draw.exe\" --open \"my plan\""}""" : """{"path":"C:\\Apps\\mail.exe","cmdline":"mail.exe"}""")));
        g.R.Platform.Start();
        var h = new TaskMgrFeature.Host(Window: true, Clock: new HostClock(time), Icon: p => new ValueTask<string?>("data:image/png;base64,AA"), MantlePid: 100, Spawn: _ => null);
        var a = typeof(TaskMgrFeature).GetCustomAttribute<FeatureAttribute>()!;
        g.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new TaskMgrFeature(h)
        {
            Exists = p => g.There(p),
            Run = (exe, args) => { g.Ran.Add(exe + "|" + string.Join("|", args)); return g.RunFails; },
        }) });
        await g.R.Host.Installed;
        await g.R.Host.ApplyLiveAsync();
        await body(g);
        // whatever happened: nothing ended by force, nothing as administrator, and no name, path or argument in a log line
        Assert.All(g.Closes, c => Assert.False(c.GetProperty("force").GetBoolean()));
        Assert.DoesNotContain(g.R.Platform.Calls, c => c.Verb.Contains("kill") || c.Verb.Contains("admin") || c.Verb.Contains("suspend"));
        Assert.DoesNotContain(g.R.Lines, l => new[] { "draw", "Fabrikam", "Contoso", "mail.exe", "my plan", @":\" }.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase)));
    });

    static JsonObject CarryArgs() => (JsonObject)JsonNode.Parse("""{"apps":[{"identity":"c:\\apps\\draw.exe","name":"Fabrikam Draw","exe":"C:\\Apps\\draw.exe","args":["--open","my plan"]}],"cannot":[{"identity":"c:\\apps\\mail.exe","name":"Contoso Mail","why":"A Store app"}]}""")!;
    static async Task Carried(G g) => Assert.True((await TaskMgrFeature.Current!.CallAsync(GameCore.CarryVerb, CarryArgs(), TimeSpan.FromSeconds(4))).Ok);

    [Fact]
    public void The_switch_is_a_setting_of_the_feature_and_is_off_until_it_is_turned_on()
    {
        var o = Assert.Single(TaskMgrFeature.Options, x => x.Key == "autoFree");
        Assert.Equal("Free up RAM when a game starts", o.Label);
        Game(async g =>
        {
            g.Store.Put("ticks", JsonNode.Parse("""{"c:\\apps\\draw.exe":{"on":true,"reopen":true,"name":"x"}}"""));
            await g.Starts();
            await g.Ends();
            Assert.Empty(g.Closes);
            Assert.Empty(g.Ran);
            Assert.Equal(JsonValueKind.Undefined, g.Last.ValueKind);
        });
    }

    [Fact]
    public void Switched_off_a_game_closes_nothing_but_what_was_closed_by_hand_comes_back_after_it() => Game(async g =>
    {
        g.Choose(false, (DrawId, true), (MailId, true));
        g.Running(PNotes);
        await Carried(g);
        await g.Starts();
        Assert.Empty(g.Closes);
        Assert.Empty(g.Ran);
        await g.Ends();
        Assert.Equal(new[] { @"C:\Apps\draw.exe|--open|my plan" }, g.Ran);
        Assert.Equal(new[] { ("Fabrikam Draw", true, null), ("Contoso Mail", false, (string?)"A Store app") }, g.Back.Select(b => (b.GetProperty("name").GetString()!, b.GetProperty("ok").GetBoolean(), b.GetProperty("why").GetString())));
        Assert.Empty(TaskMgrFeature.Current!.CarryForTest.Items);
        await g.Starts();
        await g.Ends();
        Assert.Single(g.Ran);                                   // once, never after the next game too
    });

    [Fact]
    public void Switched_on_a_game_closes_only_the_ticked_apps_and_its_end_says_what_became_of_them() => Game(async g =>
    {
        g.Choose(true, (DrawId, true), (MailId, false));
        await g.Starts();
        Assert.Equal(new[] { 20, 30 }, g.Closes.Select(c => c.GetProperty("root").GetInt32()).Order());
        Assert.Equal("VALORANT", g.Last.GetProperty("game").GetString());
        Assert.Equal(new[] { "closing", "closing" }, g.Rows.Select(r => r.GetProperty("state").GetString()));
        g.Running(PMail);                                       // one ended, one asks about unsaved work
        await g.Turn(60_000);
        await g.Ends();
        Assert.Equal(300L * 1048576, g.Last.GetProperty("freed").GetInt64());
        var mail = g.Rows.Single(r => r.GetProperty("name").GetString() == "Contoso Mail");
        Assert.Equal("still-running", mail.GetProperty("state").GetString());
        Assert.StartsWith("It did not close", mail.GetProperty("why").GetString());
        Assert.Equal(new[] { @"C:\Apps\draw.exe|--open|my plan" }, g.Ran);
        Assert.Equal("Fabrikam Draw", Assert.Single(g.Back).GetProperty("name").GetString());
    });

    [Fact]
    public void A_game_that_ends_at_once_waits_for_the_closes_before_it_starts_them_again() => Game(async g =>
    {
        g.Choose(true, (DrawId, true));
        await g.Starts();
        await g.Ends();
        Assert.Empty(g.Ran);
        g.Running(PNotes);
        await g.Turn(7000);
        Assert.Single(g.Ran);
        Assert.Equal("closed", Assert.Single(g.Rows).GetProperty("state").GetString());
    });

    [Fact]
    public void Nothing_ticked_running_and_a_list_that_cannot_be_read_are_both_said() => Game(async g =>
    {
        g.Choose(true, (@"c:\apps\gone.exe", true));
        await g.Starts();
        Assert.Equal(GameCore.NothingTicked, g.Last.GetProperty("none").GetString());
        await g.Ends();
        g.Choose(true, (DrawId, true));
        g.R.Platform.Handle("taskmgr.snapshot", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no"));
        await g.Starts();
        Assert.Equal("nothing was closed: the process list could not be read", g.Last.GetProperty("none").GetString());
        Assert.Empty(g.Closes);
    });

    [Fact]
    public void A_Windows_that_does_not_answer_holds_no_game_up() => Game(async g =>
    {
        g.Choose(true, (DrawId, true));
        var go = g.R.Platform.Hold("taskmgr.close");
        await g.Starts();
        Assert.Equal(JsonValueKind.Undefined, g.Last.ValueKind);
        await g.Turn(TaskMgrFeature.StartWaitMs);
        var row = Assert.Single(g.Rows);
        Assert.Equal((false, TaskMgrFeature.NotAnswered), (row.GetProperty("ok").GetBoolean(), row.GetProperty("why").GetString()));
        go();
        await g.Turn();
        await g.Ends();
        Assert.Empty(g.Ran);                                    // it was not told closed, so it is not started
    });

    [Fact]
    public void A_test_Mantle_only_tries_it_dry_and_starts_nothing() => Game(async g =>
    {
        g.Choose(true, (DrawId, true));
        g.R.Platform.Answer("taskmgr.close", """{"done":false,"how":"wm_close"}""");
        await Carried(g);
        await g.Starts();
        Assert.All(g.Closes, c => Assert.True(c.GetProperty("dryRun").GetBoolean()));
        Assert.True(g.Last.GetProperty("dryRun").GetBoolean());
        Assert.Equal("dry", Assert.Single(g.Rows).GetProperty("state").GetString());
        g.Running(PNotes);
        await g.Ends();
        Assert.Empty(g.Ran);
        Assert.All(g.Back, b => Assert.False(b.GetProperty("ok").GetBoolean()));
    }, test: true);

    [Fact]
    public void A_changed_mind_a_running_app_and_a_program_that_is_gone_are_not_started()
    {
        Game(async g =>
        {
            g.Choose(false, (DrawId, true));
            g.Running(PNotes);
            await Carried(g);
            await g.Starts();
            g.Choose(false, (DrawId, false));                   // Reopen it taken off meanwhile
            await g.Ends();
            Assert.Empty(g.Ran);
        });
        TaskMgrFeature.ResetModule();
        Game(async g =>
        {
            g.Choose(false, (DrawId, true));
            await Carried(g);                                   // it runs: he started it himself
            await g.Starts();
            await g.Ends();
            Assert.Empty(g.Ran);
        });
        TaskMgrFeature.ResetModule();
        Game(async g =>
        {
            g.Choose(false, (DrawId, true));
            g.Running(PNotes);
            g.There = _ => false;
            await Carried(g);
            await g.Starts();
            await g.Ends();
            Assert.Empty(g.Ran);
            Assert.Equal("its exe is gone (updated or moved)", Assert.Single(g.Back).GetProperty("why").GetString());
        });
    }

    [Fact]
    public void Switching_away_from_the_game_starts_nothing_and_a_second_game_closes_nothing_more() => Game(async g =>
    {
        g.Choose(true, (DrawId, true));
        await g.Starts();
        g.Running(PNotes);
        g.R.Host.GameWatch.Say(new GameNow(true, new[] { Playing }, null, false, GameList.Builtin));
        await g.Turn(7000);
        Assert.Empty(g.Ran);
        g.R.Host.GameWatch.Say(new GameNow(true, new[] { Playing, "Fortnite" }, "Fortnite", false, GameList.Builtin));
        await g.Turn();
        Assert.Single(g.Closes);
        await g.Ends();
        Assert.Single(g.Ran);
    });

    [Fact]
    public void A_game_changes_nothing_about_the_task_manager_itself() => Game(async g =>
    {
        var same = TaskMgrFeature.Current;
        same!.Open("a test");
        await g.Starts();
        Assert.Same(same, TaskMgrFeature.Current);
        Assert.True(same.IsOpen);
        Assert.Contains("Ctrl+Shift+Esc", g.R.Host.Wanted().Chords);
        await g.Ends();
        Assert.True(same.IsOpen);
    });

    [Fact]
    public void A_start_Windows_refuses_is_saved_with_its_reason() => Game(async g =>
    {
        g.Choose(false, (DrawId, true));
        g.Running(PNotes);
        g.RunFails = "Windows denied access";
        await Carried(g);
        await g.Starts();
        await g.Ends();
        Assert.Equal((false, "Windows denied access"), (Assert.Single(g.Back).GetProperty("ok").GetBoolean(), g.Back[0].GetProperty("why").GetString()));
    });

    [Fact]
    public void A_game_more_than_30_minutes_later_brings_nothing_back() => Game(async g =>
    {
        g.Choose(false, (DrawId, true));
        g.Running(PNotes);
        await Carried(g);
        await g.Turn(GameCore.ArmMs + 1000);
        await g.Starts();
        await g.Ends();
        Assert.Empty(g.Ran);
    });

    [Fact]
    public void A_list_that_cannot_be_read_after_the_game_is_tried_once_more_and_then_said() => Game(async g =>
    {
        g.Choose(false, (DrawId, true));
        await Carried(g);
        await g.Starts();
        g.R.Platform.Handle("taskmgr.snapshot", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no"));
        int before = g.Snaps;
        await g.Ends();
        await g.Turn(TaskMgrFeature.ListAgainMs);
        Assert.Equal(before + 2, g.Snaps);
        Assert.Empty(g.Ran);                                    // it may still run, and a second one is worse than none
        Assert.Equal(TaskMgrFeature.NoList, Assert.Single(g.Back).GetProperty("why").GetString());
    });
}
