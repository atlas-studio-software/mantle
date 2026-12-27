using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The real road over a made-up sidecar and bus. Nothing here can reach Windows, so no prompt can appear.
public class SettingsRoadTests
{
    sealed class World
    {
        public readonly ManualTime Time = new();
        public readonly FakePlatform Side = new();
        public readonly TestBus Bus = new();
        public readonly EventHub Events;
        public readonly MemoryStore Store = new("settings");
        public readonly List<string> Log = new();
        public readonly SettingsRoad Road;
        public World(bool test = false, string? owner = null)
        {
            SynchronizationContext.SetSynchronizationContext(null);
            Events = new EventHub(Log.Add);
            Side.Start();
            Road = new SettingsRoad(Side, Bus, Events, Store, HostClock.Inline(Time), test, Log.Add, () => owner);
        }
        public void Command(string name, Func<JsonElement, CommandResult> f)
            => Bus.Register(new CommandRegistration(name, "test", c => ValueTask.FromResult(f(c.Args))));
        /// elevate.run gives ticket 7; the test pushes the end itself.
        public World Ticket(int timeoutMs = 1000) { Side.Answer("elevate.run", $$"""{"ticket":7,"timeoutMs":{{timeoutMs}}}"""); return this; }
        public Task<Reading> Rename(string name = "MADE-UP") => Road.ElevateAsync("system.renamePc", new JsonObject { ["name"] = name }, "system");
        public string[] Verbs => Side.Calls.Select(c => c.Verb).ToArray();
    }
    static JsonElement J(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }

    // ---- verbs and commands ----

    [Fact] public async Task A_verb_goes_to_the_sidecar_with_its_own_limit()
    {
        var w = new World(); w.Side.Answer("syspower.get", """{"ok":true,"n":4}""");
        var r = await w.Road.VerbAsync("syspower.get", null, 8000);
        Assert.True(r.Ok); Assert.Equal(4, r.Num("n"));
        Assert.Equal(TimeSpan.FromMilliseconds(8000), w.Side.Calls[0].Timeout);
    }
    [Fact] public async Task A_verb_that_says_no_keeps_its_reason()
    {
        var w = new World(); w.Side.Answer("a.get", """{"ok":false,"reason":"there is no battery"}""");
        Assert.Equal("there is no battery", (await w.Road.VerbAsync("a.get", null, 1)).Reason);
        Assert.Equal("unknown command: b.get", (await w.Road.VerbAsync("b.get", null, 1)).Reason);
    }
    [Fact] public async Task A_change_is_sent_as_asked_outside_a_test_run()
    {
        var w = new World(); w.Side.Answer("a.set", """{"ok":true}""");
        Assert.True((await w.Road.ChangeAsync("a.set", new() { ["v"] = 1 }, 1)).Ok);
        Assert.Equal("""{"v":1}""", w.Side.Calls[0].ArgsJson);
    }
    [Fact] public async Task A_test_run_sends_a_change_as_a_dry_run_and_leaves_the_callers_arguments_alone()
    {
        var w = new World(test: true); w.Side.Answer("a.set", """{"ok":true,"dryRun":true}""");
        var args = new JsonObject { ["v"] = 1 };
        Assert.True((await w.Road.ChangeAsync("a.set", args, 1)).Yes("dryRun"));
        Assert.Equal("""{"v":1,"dryRun":true}""", w.Side.Calls[0].ArgsJson);
        Assert.False(args.ContainsKey("dryRun"));
    }
    [Fact] public async Task A_test_runs_answer_that_is_not_a_dry_run_is_a_failure_and_is_logged()
    {
        var w = new World(test: true); w.Side.Answer("a.set", """{"ok":true}""");
        var r = await w.Road.ChangeAsync("a.set", new(), 1);
        Assert.False(r.Ok); Assert.Equal(SettingsRoad.NotDry, r.Reason);
        Assert.Contains(w.Log, l => l.Contains("a.set"));
        w.Side.Answer("a.set", """{"ok":false,"reason":"that is out of range"}""");
        Assert.Equal("that is out of range", (await w.Road.ChangeAsync("a.set", new(), 1)).Reason);
    }
    [Fact] public async Task A_command_is_called_as_settings_and_a_throw_is_a_reason()
    {
        var w = new World(); string? who = null;
        w.Bus.Register(new CommandRegistration("x.get", "test", c => { who = c.Caller; return ValueTask.FromResult(CommandResult.Success(J("""{"a":true}"""))); }));
        w.Command("x.broken", _ => throw new InvalidOperationException("secret words"));
        Assert.True((await w.Road.CommandAsync("x.get", null)).Yes("a"));
        Assert.Equal("settings", who);
        Assert.Equal(PlainWords.Broken, (await w.Road.CommandAsync("x.broken", null)).Reason);
        Assert.DoesNotContain(w.Log, l => l.Contains("secret words"));
    }

    // ---- the section's own choices ----

    [Fact] public async Task Saved_choices_live_under_the_sections_name_and_keep_the_others()
    {
        var w = new World(); w.Store.Put("sections.system", new JsonObject { ["old"] = "x" });
        Assert.True((await w.Road.SetPrefAsync("system", "wide", true)).Ok);
        Assert.True(w.Road.Prefs("system").Yes("wide")); Assert.Equal("x", w.Road.Prefs("system").Text("old"));
        Assert.True(w.Road.Prefs("sound").Ok); Assert.False(w.Road.Prefs("sound").Has("wide"));
    }
    [Fact] public async Task A_choice_that_was_not_saved_says_why()
    {
        var w = new World(); w.Store.FailWrites = "the disk is full";
        Assert.Equal("the disk is full", (await w.Road.SetPrefAsync("system", "wide", true)).Reason);
    }

    // ---- pushes ----

    [Fact] public void Sidecar_and_Mantle_pushes_both_arrive_until_let_go()
    {
        var w = new World(); var got = new List<double?>();
        var on = w.Road.On("x", r => got.Add(r.Num("n")));
        w.Side.Raise("x", """{"n":1}"""); w.Events.Publish("x", J("""{"n":2}"""));
        on.Dispose();
        w.Side.Raise("x", """{"n":3}"""); w.Events.Publish("x", J("""{"n":4}"""));
        Assert.Equal(new double?[] { 1, 2 }, got);
        Assert.Equal(0, w.Side.Subscribers);
    }
    [Fact] public void Quick_settings_pushes_are_unwrapped_and_what_was_said_before_is_not_repeated()
    {
        var w = new World(); var got = new List<Reading>();
        w.Events.Replay("qs", () => new QsSnapshot(J("""{"n":1}""")));
        using var on = w.Road.On("qs", got.Add);
        Assert.Empty(got);
        w.Events.Publish("qs", new QsSnapshot(J("""{"n":2}""")));
        Assert.Equal(2, Assert.Single(got).Num("n"));
    }
    [Fact] public void A_look_push_only_says_that_the_look_moved()
    {
        var w = new World(); int n = 0;
        using var on = w.Road.On("look", _ => n++);
        w.Events.Publish("look", new { Any = 1 });
        Assert.Equal(1, n); Assert.Empty(w.Log);
    }

    [Fact] public void The_quick_settings_watch_is_shared_renewed_and_let_go_once()
    {
        var w = new World(); var asked = new List<string>();
        w.Command("qs.watch", a => { asked.Add($"{a.GetProperty("who").GetString()} {a.GetProperty("on").GetRawText()}"); return CommandResult.Success(J("{}")); });
        var a = w.Road.HoldQs(); var b = w.Road.HoldQs();
        Assert.Equal(new[] { "settings true" }, asked);
        a.Dispose(); a.Dispose();
        Assert.Single(asked);
        w.Time.AdvanceMs(30_000);
        Assert.Equal(new[] { "settings true", "settings true" }, asked);
        b.Dispose();
        Assert.Equal("settings false", asked[^1]);
        w.Time.AdvanceMs(120_000);
        Assert.Equal(3, asked.Count); Assert.Equal(0, w.Time.PendingTimers);
    }

    // ---- administrator steps (lib/elevate.test.js) ----

    [Fact] public async Task A_test_run_never_asks_for_an_administrator()
    {
        var w = new World(test: true).Ticket();
        var r = await w.Rename();
        Assert.True(r.Ok); Assert.True(r.Yes("dryRun")); Assert.Equal(Words.TestRun, r.Text("reason"));
        Assert.Empty(w.Side.Calls);
    }
    [Fact] public async Task A_yes_gives_the_steps_own_result()
    {
        var w = new World(owner: "4242").Ticket(); var t = w.Rename();
        Assert.False(t.IsCompleted);
        w.Side.Raise("elevate", """{"ticket":99,"ok":true,"kind":"ok"}""");
        Assert.False(t.IsCompleted);
        w.Side.Raise("elevate", """{"ticket":7,"ok":true,"kind":"ok","result":{"note":"after a restart"}}""");
        Assert.Equal("after a restart", (await t).Text("note"));
        Assert.Equal("""{"action":"system.renamePc","args":{"name":"MADE-UP"},"owner":"4242"}""", w.Side.Calls[0].ArgsJson);
        Assert.Equal(0, w.Side.Subscribers); Assert.Equal(0, w.Time.PendingTimers);
    }
    [Fact] public async Task An_end_that_comes_before_the_ticket_is_not_lost()
    {
        var w = new World();
        w.Side.Handle("elevate.run", _ => { w.Side.Raise("elevate", """{"ticket":7,"ok":true,"kind":"ok","result":{"n":1}}"""); return PlatformReply.Success(J("""{"ticket":7}""")); });
        Assert.Equal(1, (await w.Rename()).Num("n"));
    }
    [Fact] public async Task A_no_from_the_person_is_cancelled_and_not_an_error()
    {
        var w = new World().Ticket(); var t = w.Rename();
        w.Side.Raise("elevate", """{"ticket":7,"ok":false,"kind":"cancelled","reason":"you said no to the administrator prompt"}""");
        var r = await t;
        Assert.False(r.Ok); Assert.True(r.Yes("cancelled")); Assert.Contains("you said no", r.Reason);
    }
    [Fact] public async Task A_failure_without_words_gets_some()
    {
        var w = new World().Ticket(); var t = w.Rename();
        w.Side.Raise("elevate", """{"ticket":7,"ok":false,"kind":"failed"}""");
        Assert.Equal("the administrator step said no without saying why", (await t).Reason);
    }
    [Theory]
    [InlineData("rm -rf")] [InlineData("System.renamePc")] [InlineData("system")] [InlineData("system.renamePc\n")]
    public async Task A_name_that_is_not_an_action_is_never_sent(string name)
    {
        var w = new World().Ticket();
        Assert.Contains("is not an administrator action name", (await w.Road.ElevateAsync(name, new(), "system")).Reason);
        Assert.Empty(w.Side.Calls);
    }
    [Theory]
    [InlineData("another administrator prompt is already open (to rename this PC); answer that one first", "busy")]
    [InlineData("you said no a moment ago, so Mantle waits 3 s before asking again", "busy")]
    [InlineData("a PC name cannot contain spaces", "refused")]
    [InlineData("cannot run \"elevate.run\": the sidecar is not running", "error")]
    public async Task The_sidecars_own_refusal_keeps_its_words_and_gets_its_kind(string words, string kind)
    {
        var w = new World(); w.Side.Handle("elevate.run", _ => PlatformReply.Fail(PlatformOutcome.Failed, words));
        Assert.Equal(words, (await w.Rename()).Reason);
        Assert.Equal($"elevate: system.renamePc -> {kind}", w.Log[^1]);
    }
    [Fact] public async Task No_ticket_is_an_error_in_words()
    {
        var w = new World(); w.Side.Answer("elevate.run", "{}");
        Assert.Contains("no ticket", (await w.Rename()).Reason);
    }
    [Fact] public async Task A_lost_end_is_asked_for_once()
    {
        var w = new World().Ticket();
        w.Side.Answer("elevate.status", """{"ticket":7,"state":"done","ok":true,"kind":"ok","result":{"via":"status"}}""");
        var t = w.Rename();
        w.Time.AdvanceMs(5999); Assert.False(t.IsCompleted);
        w.Time.AdvanceMs(1);
        Assert.Equal("status", (await t).Text("via"));
        Assert.Equal(new[] { "elevate.run", "elevate.status" }, w.Verbs);
    }
    [Fact] public async Task Not_knowing_says_to_check_first()
    {
        var w = new World().Ticket(90000); w.Side.Handle("elevate.status", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no step has ticket 7"));
        var t = w.Rename(); w.Time.AdvanceMs(95000);
        Assert.Equal("Mantle stopped waiting for the administrator step after 95 s (no step has ticket 7); check whether system.renamePc happened before trying again", (await t).Reason);
    }
    [Fact] public async Task The_log_names_the_action_and_never_an_argument_or_a_reason()
    {
        var w = new World().Ticket(); var t = w.Rename("SECRET-NAME");
        w.Side.Raise("elevate", """{"ticket":7,"ok":false,"kind":"failed","reason":"SECRET-NAME is taken"}"""); await t;
        Assert.Equal(new[] { "elevate: system.renamePc asked by settings.system", "elevate: system.renamePc (ticket 7) -> failed" }, w.Log);
    }
    [Fact] public async Task A_log_that_breaks_does_not_break_the_step()
    {
        var w = new World().Ticket();
        var t = Elevation.AskAsync(w.Side, "system.renamePc", new(), "x", HostClock.Inline(w.Time), _ => throw new InvalidOperationException());
        w.Side.Raise("elevate", """{"ticket":7,"ok":true,"kind":"ok"}""");
        Assert.True((await t).Ok);
    }
}
