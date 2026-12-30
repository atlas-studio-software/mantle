using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Features.Project;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Project;

// lane n-winp-emoji: the service half of Win+P (lib/features/project.js), on a made-up helper. No display is read or
// switched here: every sysdisplay verb is answered by the fake.
public class ProjectFeatureTests
{
    const string Two = "{\"current\":\"extend\",\"connected\":2,\"available\":[\"internal\",\"clone\",\"extend\",\"external\"],\"unavailable\":{},\"pending\":null}";
    const string One = "{\"current\":\"internal\",\"connected\":1,\"available\":[\"internal\"],\"unavailable\":{},\"pending\":null}";
    const string Switched = "{\"changed\":true,\"mode\":\"clone\",\"before\":\"extend\",\"token\":\"t1\",\"keepWithinMs\":15000}";

    sealed class K
    {
        public required Rig R;
        public JsonElement St => (JsonElement)R.Events.Published.Last(e => e.Name == ProjectFeature.StateEvent).Payload!;
        public string? S(string k) => St.GetProperty(k).ValueKind == JsonValueKind.String ? St.GetProperty(k).GetString() : null;
        public bool B(string k) => St.GetProperty(k).ValueKind == JsonValueKind.True;
        public string Phase => S("phase")!;
        public string Row(string id, string k) => St.GetProperty("rows").EnumerateArray().First(x => x.GetProperty("id").GetString() == id).GetProperty(k).ToString();
        public ValueTask<CommandResult> Do(string verb, JsonObject? a = null) => R.Bus.CallAsync("project." + verb, a, "test");
        public ValueTask<CommandResult> Pick(string m) => Do("pick", new JsonObject { ["mode"] = m });
        public string[] Sent(string verb) => R.Platform.Calls.Where(c => c.Verb == verb).Select(c => c.ArgsJson).ToArray();
        public void Chord() => R.Platform.Raise("chord", "{\"chord\":\"Win+P\"}");
        public (bool Ok, string? Why) Health { get { R.Hub.Current.Features.TryGetValue("project", out var p); return (p!.Ok, p.Reason); } }
        public void Pass(int ms) { for (int i = 0; i < ms; i += 50) R.Time.AdvanceMs(50); }
        public async Task Open() { Assert.True((await Do("open", new JsonObject { ["via"] = "tile" })).Ok); await Do("painted", new JsonObject { ["shownMs"] = 100, ["paintedMs"] = 120, ["keyboard"] = true }); await Yield(); }
    }

    static async Task Yield() { for (int i = 0; i < 20; i++) await Task.Yield(); }

    static void T(Func<K, Task> body, bool test = false, bool ready = true, string read = Two, string? madeUp = null, int wait = 2600) => HostLoop.Run(async (_, time) => {
        var r = new Rig(time, test);
        var k = new K { R = r };
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}").Answer("sysdisplay.project", read).Answer("sysdisplay.topology", Switched)
            .Answer("sysdisplay.keep", "{\"kept\":true}").Answer("sysdisplay.revert", "{\"reverted\":true}").Answer("keys", "{}");
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(ProjectFeature).GetCustomAttribute<FeatureAttribute>()!, () => new ProjectFeature(new ProjectFeature.Host(new HostClock(time), madeUp))) });
        await r.Host.Installed;
        k.Pass(wait);
        await Yield();
        if (ready) await k.Do("ready", new JsonObject { ["ok"] = true });
        await body(k);
    });

    [Fact]
    public void The_chord_is_Windows_own_until_the_window_is_there_and_after_it_fails() => T(async k => {
        Assert.Equal((false, ProjectFeature.NoPopup), k.Health);
        Assert.False((await k.Do("open")).Ok);
        await k.Do("ready", new JsonObject { ["ok"] = true });
        Assert.Equal((true, ProjectFeature.ReadyWords), k.Health);
        k.Chord();
        Assert.True(k.B("open"));
        await k.Do("failed", new JsonObject { ["why"] = "crashed" });
        Assert.False(k.B("open"));
        Assert.Equal((false, "the Project pop-up crashed, so Win+P is Windows' again"), k.Health);
        Assert.Empty(k.Sent("keys"));
        k.Pass(300);
        Assert.Equal(new[] { "{\"combo\":\"win\\u002Bp\"}" }, k.Sent("keys"));   // it never painted, so the press still opens Windows' own
        Assert.True(k.R.Logged("the pop-up failed: crashed"));
    }, ready: false);

    [Fact]
    public void A_window_that_dies_once_seen_presses_nothing_and_off_and_on_again_tries_again() => T(async k => {
        await k.Open();
        await k.Do("failed", new JsonObject { ["why"] = "stopped" });
        k.Pass(1000);
        Assert.Empty(k.Sent("keys"));
        Assert.False(k.Health.Ok);
        k.R.Host.SetEnabled("project", false, "test");
        await Yield();
        Assert.False(k.B("on"));
        k.R.Host.SetEnabled("project", true, "test");
        await Yield();
        if (!k.Health.Ok) await k.Do("ready", new JsonObject { ["ok"] = true });
        Assert.True(k.Health.Ok);
    });

    [Fact]
    public void A_window_that_never_paints_is_given_up_and_Windows_own_opens() => T(async k => {
        k.Chord();
        k.Pass(ProjectFeature.PaintMs + ProjectFeature.HandoverMs + 100);
        await Yield();
        Assert.False(k.B("open"));
        Assert.Single(k.Sent("keys"));
        Assert.Contains("did not come up in time", k.Health.Why);
        Assert.Equal(1000, ProjectFeature.PaintMs);                 // PKG-048: nothing is waited for longer than this
        // late once is no lasting fault: a little later Win+P is Mantle's again
        k.Pass(ProjectFeature.SlowBackMs);
        await Yield();
        Assert.True(k.Health.Ok);
        Assert.DoesNotContain("in time", k.Health.Why ?? "");
        k.Chord();
        Assert.True(k.B("open"));
        Assert.Single(k.Sent("keys"));
    });

    [Fact]
    public void A_pop_up_that_failed_for_good_does_not_come_back_by_itself() => T(async k => {
        k.Chord();
        await k.Do("failed", new JsonObject { ["why"] = "did not load" });
        k.Pass(ProjectFeature.SlowBackMs * 2);
        await Yield();
        Assert.Contains("did not load", k.Health.Why);
    });

    [Fact]
    public void It_opens_on_the_last_read_logs_how_long_it_took_and_reads_again_after_the_paint() => T(async k => {
        int reads = k.Sent("sysdisplay.project").Length;
        Assert.True(reads >= 1);
        k.Chord();
        Assert.Equal(("choose", "extend", 1), (k.Phase, k.S("sel"), k.St.GetProperty("id").GetInt32()));
        Assert.Equal("True", k.Row("extend", "current"));
        Assert.Equal(reads, k.Sent("sysdisplay.project").Length);   // never waited for
        await k.Do("painted", new JsonObject { ["shownMs"] = 90.4, ["paintedMs"] = 130 });
        await Yield();
        Assert.Equal(reads + 1, k.Sent("sysdisplay.project").Length);
        Assert.True(k.R.Logged("opened (cold) via Win+P: shown 90, painted 130, interactive"));
        await k.Do("close", new JsonObject { ["why"] = "esc" });
        Assert.Equal(("closed", false), (k.Phase, k.B("open")));
        k.Chord();
        Assert.Equal(2, k.St.GetProperty("id").GetInt32());   // a new window each time
    });

    [Fact]
    public void A_reading_fault_is_said_and_every_row_stays() => T(async k => {
        k.R.Platform.Handle("sysdisplay.project", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "timed out"));
        await k.Open();
        Assert.Equal("Mantle's helper did not answer. Try again in a moment", k.S("readError"));
        Assert.Equal("False", k.Row("clone", "disabled"));   // the last read still stands
        Assert.True(k.R.Logged("the display read failed (after the paint; TimedOut)"));
    });

    [Fact]
    public void Keys_and_pressing_Win_P_again_step_through_the_choices() => T(async k => {
        await k.Open();
        k.Chord();
        Assert.Equal("external", k.S("sel"));
        Assert.Equal(1, k.St.GetProperty("id").GetInt32());
        await k.Do("move", new JsonObject { ["step"] = 1 });
        Assert.Equal("internal", k.S("sel"));
        await k.Do("move", new JsonObject { ["step"] = -1 });
        Assert.Equal("external", k.S("sel"));
        await k.Do("move", new JsonObject { ["to"] = "home" });
        Assert.Equal("internal", k.S("sel"));
        await k.Do("move", new JsonObject { ["to"] = "end" });
        Assert.Equal("external", k.S("sel"));
        await k.Do("move", new JsonObject { ["to"] = "clone" });
        Assert.Equal("clone", k.S("sel"));
    });

    [Fact]
    public void With_one_display_the_others_are_greyed_and_a_pick_of_one_says_why() => T(async k => {
        await k.Open();
        Assert.Equal(ProjectCore.OneDisplay, k.S("note"));
        var r = await k.Pick("clone");
        Assert.Equal((false, "Only one display is connected"), (r.Ok, r.Error));
        Assert.Equal(("Only one display is connected", true, "choose"), (k.S("note"), k.B("noteWarn"), k.Phase));
        Assert.Empty(k.Sent("sysdisplay.topology"));
        await k.Do("move", new JsonObject { ["to"] = "clone" });
        Assert.Equal("internal", k.S("sel"));   // hover on a greyed row moves nothing
        Assert.Equal("That is not one of the four choices", (await k.Pick("sideways")).Error);
    }, read: One);

    [Fact]
    public void Picking_the_layout_that_is_on_now_just_closes() => T(async k => {
        await k.Open();
        Assert.True((await k.Pick("extend")).Ok);
        Assert.False(k.B("open"));
        Assert.Empty(k.Sent("sysdisplay.topology"));
    });

    [Fact]
    public void A_switch_is_armed_in_the_helper_and_asks_on_the_main_screen() => T(async k => {
        await k.Open();
        Assert.True((await k.Pick("clone")).Ok);
        Assert.Equal(new[] { "{\"mode\":\"clone\",\"keepWithinMs\":15000,\"dryRun\":false}" }, k.Sent("sysdisplay.topology"));
        Assert.Equal(("confirm", 15, true), (k.Phase, k.St.GetProperty("left").GetInt32(), k.B("primary")));
        Assert.Equal("Switching back to Extend in 15 s", k.S("text"));
        Assert.Equal("Keep or put back the last change first", (await k.Pick("internal")).Error);
        await k.Do("close", new JsonObject { ["why"] = "blur" });
        Assert.Equal("confirm", k.Phase);   // clicking away answers nothing
        k.Pass(3000);
        Assert.Equal(12, k.St.GetProperty("left").GetInt32());
        Assert.True((await k.Do("keep")).Ok);
        Assert.Equal(new[] { "{\"token\":\"t1\"}" }, k.Sent("sysdisplay.keep"));
        Assert.Equal(("done", "Kept"), (k.Phase, k.S("note")));
        k.Pass(ProjectFeature.DoneMs + 100);
        Assert.False(k.B("open"));
        Assert.False((await k.Do("keep")).Ok);
        Assert.Empty(k.Sent("sysdisplay.revert"));
    });

    [Theory]
    [InlineData("revert")]
    [InlineData("close")]   // Esc on the question
    public void Putting_back_says_the_layout_it_went_back_to(string verb) => T(async k => {
        await k.Open();
        await k.Pick("clone");
        Assert.True((await k.Do(verb, new JsonObject { ["why"] = "esc" })).Ok);
        Assert.Equal(new[] { "{\"token\":\"t1\"}" }, k.Sent("sysdisplay.revert"));
        Assert.Equal("Put back to Extend", k.S("note"));
    });

    [Fact]
    public void No_answer_is_the_helpers_own_word_and_Mantle_never_puts_back_a_second_time() => T(async k => {
        await k.Open();
        await k.Pick("clone");
        k.Pass(15100);
        Assert.Equal("confirm", k.Phase);
        k.R.Platform.Raise("sysdisplay", "{\"what\":\"reverted\",\"token\":\"other\",\"ok\":true}");
        Assert.Equal("confirm", k.Phase);   // someone else's change
        k.R.Platform.Raise("sysdisplay", "{\"what\":\"reverted\",\"token\":\"t1\",\"ok\":true}");
        Assert.Equal(("done", "No answer, so your display settings were put back"), (k.Phase, k.S("note")));
        k.Pass(6000);
        Assert.Empty(k.Sent("sysdisplay.revert"));
    });

    [Theory]
    [InlineData("{\"what\":\"reverted\",\"token\":\"t1\",\"ok\":false,\"reason\":\"no such mode\"}", "Mantle could not switch back: no such mode", true)]
    [InlineData("{\"what\":\"kept\",\"token\":\"t1\"}", "Kept", false)]   // kept from Settings
    public void The_helpers_other_words_are_said_too(string ev, string note, bool warn) => T(async k => {
        await k.Open();
        await k.Pick("clone");
        k.R.Platform.Raise("sysdisplay", ev);
        Assert.Equal((note, warn), (k.S("note"), k.B("noteWarn")));
    });

    [Theory]
    [InlineData("extend", "No answer, so your display settings were put back", false)]
    [InlineData("clone", "Mantle could not check that your displays switched back. Press Win+P to choose again", true)]
    public void With_no_word_from_the_helper_it_looks_and_says_what_is_so(string now, string note, bool warn) => T(async k => {
        await k.Open();
        await k.Pick("clone");
        k.R.Platform.Answer("sysdisplay.project", Two.Replace("\"current\":\"extend\"", $"\"current\":\"{now}\""));
        k.Pass(15000 + 1000 + ProjectFeature.SettleMs + 50);
        await Yield();
        Assert.Equal((note, warn), (k.S("note"), k.B("noteWarn")));
        Assert.Empty(k.Sent("sysdisplay.revert"));
    });

    [Fact]
    public void A_refused_switch_says_so_in_plain_words_and_lets_him_choose_again() => T(async k => {
        k.R.Platform.Handle("sysdisplay.topology", _ => PlatformReply.Fail(PlatformOutcome.Failed, "Windows refused the layout\nmore"));
        await k.Open();
        k.Pass(1000);
        await Yield();
        int reads = k.Sent("sysdisplay.project").Length;
        var r = await k.Pick("clone");
        await Yield();
        Assert.Equal(reads + 1, k.Sent("sysdisplay.project").Length);   // the displays are read again after a refusal
        Assert.Equal("The layout did not change: Windows refused the layout", r.Error);
        Assert.Equal(("choose", r.Error, true), (k.Phase, k.S("note"), k.B("noteWarn")));
        await k.Do("move", new JsonObject { ["step"] = 1 });
        Assert.Null(k.S("note"));
    });

    [Fact]
    public void A_switch_whose_answer_was_lost_still_asks_its_question() => T(async k => {
        k.R.Platform.Handle("sysdisplay.topology", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "timed out"));
        await k.Open();
        k.R.Platform.Answer("sysdisplay.project", Two.Replace("extend\",\"connected", "clone\",\"connected").Replace("\"pending\":null", "\"pending\":{\"token\":\"t9\",\"kind\":\"topology\",\"revertsInMs\":8000}"));
        await k.Pick("clone");
        await Yield();
        Assert.Equal(("confirm", 8, "Switching back to Extend in 8 s"), (k.Phase, k.St.GetProperty("left").GetInt32(), k.S("text")));
        await k.Do("keep");
        Assert.Equal(new[] { "{\"token\":\"t9\"}" }, k.Sent("sysdisplay.keep"));
    });

    [Fact]
    public void A_keep_that_fails_is_said() => T(async k => {
        k.R.Platform.Handle("sysdisplay.keep", _ => PlatformReply.Fail(PlatformOutcome.Failed, "too late"));
        await k.Open();
        await k.Pick("clone");
        Assert.False((await k.Do("keep")).Ok);
        Assert.Equal(("It could not be kept: too late", true), (k.S("note"), k.B("noteWarn")));
    });

    [Fact]
    public void A_window_that_dies_on_the_question_leaves_the_way_back_running_and_a_new_one_asks_again() => T(async k => {
        await k.Open();
        await k.Pick("clone");
        await k.Do("failed", new JsonObject { ["why"] = "crashed" });
        Assert.False(k.B("open"));
        Assert.Empty(k.Sent("sysdisplay.keep"));
        Assert.Empty(k.Sent("sysdisplay.revert"));
        await k.Do("ready", new JsonObject { ["ok"] = true });
        k.Pass(2000);
        k.Chord();
        Assert.Equal(("confirm", true), (k.Phase, k.B("primary")));
        Assert.InRange(k.St.GetProperty("left").GetInt32(), 12, 13);
        await k.Do("revert");
        Assert.Equal(new[] { "{\"token\":\"t1\"}" }, k.Sent("sysdisplay.revert"));
    });

    [Fact]
    public void Switching_it_off_on_the_question_puts_the_old_layout_back() => T(async k => {
        await k.Open();
        await k.Pick("clone");
        k.R.Host.SetEnabled("project", false, "test");
        await Yield();
        Assert.Equal(ProjectFeature.OffWords, (await k.Do("open", new JsonObject { ["via"] = "tile" })).Error);
        Assert.NotEmpty(k.Sent("sysdisplay.revert"));
        Assert.All(k.Sent("sysdisplay.revert"), a => Assert.Equal("{\"token\":\"t1\"}", a));
        Assert.Empty(k.Sent("sysdisplay.keep"));
    });

    [Fact]
    public void Quitting_on_the_question_puts_it_back_and_says_the_chord_is_Windows_again() => T(async k => {
        await k.Open();
        await k.Pick("clone");
        await k.R.Host.StopAllAsync("quit");
        Assert.Equal(new[] { "{\"token\":\"t1\"}" }, k.Sent("sysdisplay.revert"));
        Assert.True(k.R.Logged("Win+P is Windows' own again"));
    });

    [Fact]
    public void Cast_closes_the_pop_up_and_opens_Windows_own_panel() => T(async k => {
        await k.Open();
        Assert.True((await k.Do("cast")).Ok);
        Assert.False(k.B("open"));
        Assert.Equal(new[] { "{\"combo\":\"win\\u002Bk\"}" }, k.Sent("keys"));
        k.R.Platform.Handle("keys", _ => PlatformReply.Fail(PlatformOutcome.Failed, "blocked"));
        Assert.Equal("Windows' Cast panel did not open (blocked); press Win+K", (await k.Do("cast")).Error);
        k.R.Platform.SetStatus(PlatformState.Down, "it crashed");
        Assert.Equal("Mantle's helper is starting; press Win+K for Windows' Cast panel", (await k.Do("cast")).Error);
    });

    static JsonElement[] Notices(K k) => k.R.Events.Published.Where(e => e.Name == ProjectFeature.NoticeEvent).Select(e => (JsonElement)e.Payload!).ToArray();

    /// The pop-up is gone by then, so the result pop-up says it, read here as that pop-up reads it.
    static void SaidOnce(K k, string reason)
    {
        var said = OnTopToast.Read(Assert.Single(Notices(k)))!;
        Assert.Equal(("The Cast panel did not open", reason, false, "warn", OnTopToast.LookDid), (said.Text, said.Line, said.LineIsHint, said.Tone, said.Did));
    }

    [Theory]
    [InlineData(PlatformOutcome.Failed, "Windows accepted only 0 of the 4 keystrokes for win+k (Win32 error 5)", "Windows did not take the key press. Press Win+K yourself")]
    [InlineData(PlatformOutcome.TimedOut, "no answer in 3000 ms", "Mantle's helper did not answer. Press Win+K yourself")]
    [InlineData(PlatformOutcome.Refused, "the helper is down", "Mantle's helper did not answer. Press Win+K yourself")]
    public void A_Cast_that_opened_nothing_is_said_once_in_plain_words(PlatformOutcome outcome, string error, string reason) => T(async k => {
        k.R.Platform.Handle("keys", _ => PlatformReply.Fail(outcome, error));
        await k.Open();
        Assert.False((await k.Do("cast")).Ok);
        k.Pass(5000); await Yield();
        Assert.Single(k.Sent("keys"));                                    // never tried again
        SaidOnce(k, reason);
        Assert.True(k.R.Logged($"Windows' Cast panel did not open ({outcome}: {error})"));   // the helper's own words are for the log
        Assert.False(k.R.Logged("Cast panel was opened"));
    });

    [Fact]
    public void A_Cast_while_the_helper_is_starting_is_said_once_and_presses_nothing() => T(async k => {
        await k.Open();
        k.R.Platform.SetStatus(PlatformState.Down, "it crashed");
        Assert.False((await k.Do("cast")).Ok);
        Assert.False(k.B("open"));
        Assert.Empty(k.Sent("keys"));
        SaidOnce(k, "Mantle's helper is starting. Press Win+K yourself");
    });

    [Fact]
    public void A_Cast_that_opened_is_only_logged() => T(async k => {
        await k.Open();
        Assert.True((await k.Do("cast")).Ok);
        await Yield();
        Assert.True(k.R.Logged("Windows' Cast panel was opened"));
        Assert.Empty(Notices(k));
    });

    [Fact]
    public void A_Cast_asked_without_the_pop_up_answers_the_one_who_asked_and_shows_no_notice() => T(async k => {
        k.R.Platform.Handle("keys", _ => PlatformReply.Fail(PlatformOutcome.Failed, "blocked"));
        Assert.False((await k.Do("cast")).Ok);
        Assert.True(k.R.Logged("Windows' Cast panel did not open (Failed: blocked)"));
        k.R.Platform.SetStatus(PlatformState.Down, "it crashed");
        Assert.False((await k.Do("cast")).Ok);
        await Yield();
        Assert.Empty(Notices(k));
    });

    [Fact]
    public void Stopped_before_the_Cast_answer_it_says_nothing_more() => T(async k => {
        k.R.Platform.Handle("keys", _ => PlatformReply.Fail(PlatformOutcome.Failed, "blocked"));   // it would be told, had it not stopped
        var answer = k.R.Platform.Hold("keys");
        await k.Open();
        var cast = k.Do("cast").AsTask();
        await Yield();
        Assert.Single(k.Sent("keys"));
        await k.R.Host.StopAllAsync("quit");
        answer();
        await cast; await Yield();
        Assert.False(k.R.Logged("Windows' Cast panel"));
        Assert.Empty(Notices(k));
    });

    /// The screen test waits for this line.
    [Fact]
    public void A_test_run_logs_the_Cast_and_presses_nothing() => T(async k => {
        await k.Open();
        Assert.True((await k.Do("cast")).Ok);
        Assert.True(k.R.Logged("test run: would open Windows' Cast panel (Win+K)"));
        Assert.Empty(k.Sent("keys"));
        Assert.Empty(Notices(k));
    }, test: true, madeUp: Two);

    [Fact]
    public void Clicking_away_closes_only_a_pop_up_that_was_seen() => T(async k => {
        k.Chord();
        await k.Do("close", new JsonObject { ["why"] = "blur" });
        Assert.True(k.B("open"));
        await k.Do("painted");
        await k.Do("close", new JsonObject { ["why"] = "blur" });
        Assert.False(k.B("open"));
    });

    [Fact]
    public void A_display_that_comes_or_goes_is_read_again() => T(async k => {
        await k.Open();
        await k.Do("move", new JsonObject { ["to"] = "clone" });
        k.R.Platform.Answer("sysdisplay.project", One);
        await k.Do("displays");
        await Yield();
        Assert.Equal(("internal", ProjectCore.OneDisplay), (k.S("sel"), k.S("note")));
    });

    [Fact]
    public void A_test_run_changes_nothing_and_says_so() => T(async k => {
        await k.Open();
        Assert.True((await k.Pick("clone")).Ok);
        Assert.Contains("\"dryRun\":true", k.Sent("sysdisplay.topology").Single());
        Assert.StartsWith("Test run: nothing on this PC changed.", k.S("text"));
        Assert.False(k.B("primary"));
        k.Pass(16000);
        Assert.Equal("Test run: it would have switched back now", k.S("note"));
        k.Pass(2000);
        await k.Open();
        await k.Pick("clone");
        await k.Do("keep");
        Assert.Equal("Test run: kept (nothing changed)", k.S("note"));
        k.Pass(2000);
        await k.Open();
        await k.Pick("clone");
        await k.Do("revert");
        Assert.Equal("Test run: put back (nothing changed)", k.S("note"));
        Assert.Equal("test run: would open Windows' Cast panel (Win+K)", (await k.Do("cast")).Result.GetProperty("say").GetString());
        Assert.Empty(k.Sent("sysdisplay.keep").Concat(k.Sent("sysdisplay.revert")).Concat(k.Sent("keys")));
        k.R.Platform.Answer("sysdisplay.topology", "{\"dryRun\":true,\"wouldRefuse\":\"the screens share no size\"}");
        k.Pass(2000);
        await k.Open();
        Assert.Equal("Windows would not take Duplicate: the screens share no size", (await k.Pick("clone")).Error);
        Assert.Equal("choose", k.Phase);
    }, test: true);

    [Fact]
    public void Made_up_displays_stand_in_for_the_helper_in_a_test_run() => T(async k => {
        await k.Open();
        Assert.Equal("True", k.Row("external", "disabled"));
        Assert.True((await k.Do("move", new JsonObject { ["to"] = "home" })).Ok);
        Assert.Empty(k.Sent("sysdisplay.project"));
        Assert.Empty(k.Sent("sysdisplay.topology"));
    }, test: true, madeUp: One);

    [Fact]
    public void Made_up_displays_answer_a_pick_with_the_question_and_send_nothing() => T(async k => {
        await k.Open();
        await k.Pick("clone");
        Assert.Equal("confirm", k.Phase);
        await k.Do("revert");
        Assert.Empty(k.R.Platform.Calls.Where(c => c.Verb.StartsWith("sysdisplay.")));
    }, test: true, read: One, madeUp: Two);

    [Fact]
    public void Made_up_displays_are_ignored_in_a_real_run() => T(async k => {
        await k.Open();
        Assert.NotEmpty(k.Sent("sysdisplay.project"));
        Assert.Equal("False", k.Row("external", "disabled"));
    }, madeUp: One);

    [Fact]
    public void The_displays_are_read_two_and_a_half_seconds_in_one_read_at_a_time_and_after_each_answer_PROJ_014_015() => T(async k => {
        int Reads() => k.Sent("sysdisplay.project").Length;
        Assert.Equal(0, Reads());
        k.Pass(2400);
        Assert.Equal(0, Reads());
        k.Pass(200);
        await Yield();
        Assert.Equal(1, Reads());

        var letGo = k.R.Platform.Hold("sysdisplay.project");
        var one = k.Do("refresh").AsTask();
        var two = k.Do("displays").AsTask();
        var three = k.Do("refresh").AsTask();
        await Yield();
        Assert.Equal(2, Reads());   // the others wait for the one that runs
        letGo();
        await Task.WhenAll(one, two, three);
        k.R.Platform.Answer("sysdisplay.project", Two);

        await k.Open();
        await Yield();
        int before = Reads();
        await k.Pick("clone");
        await k.Do("keep");
        await Yield();
        Assert.Equal(before + 1, Reads());
        k.Pass(ProjectFeature.DoneMs + 100);
        await k.Open();
        await k.Pick("clone");
        before = Reads();
        await k.Do("revert");
        await Yield();
        Assert.Equal(before + 1, Reads());
        Assert.All(k.R.Platform.Calls.Where(c => c.Verb == "sysdisplay.project"), c => Assert.Equal(TimeSpan.FromSeconds(3), c.Timeout));
    }, wait: 0);

    [Fact]
    public void Before_the_first_read_it_says_it_is_reading_and_a_read_that_fails_says_why_PROJ_025() => T(async k => {
        k.R.Platform.Handle("sysdisplay.project", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the display driver is busy"));
        Assert.True((await k.Do("open")).Ok);
        Assert.Equal(("Reading your displays…", false), (k.S("note"), k.B("noteWarn")));
        await k.Do("painted");
        await Yield();
        Assert.Equal(("Mantle could not read your displays just now: the display driver is busy", true), (k.S("note"), k.B("noteWarn")));
    }, wait: 0);

    [Fact]
    public void A_choice_that_goes_away_while_it_is_selected_hands_the_selection_back_PROJ_017() => T(async k => {
        await k.Open();
        await k.Do("move", new JsonObject { ["to"] = "external" });
        Assert.Equal("external", k.S("sel"));
        k.R.Platform.Answer("sysdisplay.project", Two.Replace(",\"external\"]", "]"));
        await k.Do("refresh");
        Assert.Equal(("extend", "True"), (k.S("sel"), k.Row("external", "disabled")));
        await k.Do("move", new JsonObject { ["to"] = "clone" });
        await k.Do("refresh");
        Assert.Equal("clone", k.S("sel"));   // one that can still be picked stays
    });

    [Fact]
    public void While_a_switch_is_on_its_way_or_waiting_nothing_else_moves_PROJ_027_037_038() => T(async k => {
        await k.Open();
        var letGo = k.R.Platform.Hold("sysdisplay.topology");
        var pick = k.Pick("clone").AsTask();
        await Yield();
        Assert.Equal(("applying", "Switching…", "clone"), (k.Phase, k.S("title"), k.S("sel")));
        Assert.Equal("A change is already on its way", (await k.Pick("internal")).Error);
        k.Chord();
        await k.Do("move", new JsonObject { ["step"] = 1 });
        await k.Do("close", new JsonObject { ["why"] = "esc" });
        Assert.Equal(("applying", "clone", true), (k.Phase, k.S("sel"), k.B("open")));
        k.R.Platform.Answer("sysdisplay.topology", Switched);
        letGo();
        await pick;
        Assert.Equal(TimeSpan.FromSeconds(10), k.R.Platform.Calls.Single(c => c.Verb == "sysdisplay.topology").Timeout);
        await Yield();
        string phase = k.Phase;
        k.Chord();
        Assert.Equal((phase, "clone", 1), (k.Phase, k.S("sel"), k.St.GetProperty("id").GetInt32()));
    });

    [Fact]
    public void A_switch_that_changed_nothing_closes_the_pop_up_and_reads_again_PROJ_040() => T(async k => {
        k.R.Platform.Answer("sysdisplay.topology", "{\"changed\":false,\"mode\":\"clone\"}");
        await k.Open();
        await Yield();
        int reads = k.Sent("sysdisplay.project").Length;
        Assert.True((await k.Pick("clone")).Ok);
        await Yield();
        Assert.Equal(("closed", false), (k.Phase, k.B("open")));
        Assert.Equal(reads + 1, k.Sent("sysdisplay.project").Length);
        Assert.False((await k.Do("keep")).Ok);   // there is nothing to keep
    });

    [Theory]
    [InlineData("keep", "It could not be kept: too late")]
    [InlineData("revert", "It could not be put back: too late")]
    public void An_answer_Windows_no_longer_takes_is_said_and_the_pop_up_goes_PROJ_045(string verb, string note) => T(async k => {
        k.R.Platform.Handle("sysdisplay." + verb, _ => PlatformReply.Fail(PlatformOutcome.Failed, "too late"));
        await k.Open();
        await k.Pick("clone");
        Assert.False((await k.Do(verb)).Ok);
        Assert.Equal((note, true, "done"), (k.S("note"), k.B("noteWarn"), k.Phase));
        Assert.Equal(1600, ProjectFeature.DoneMs);
        k.Pass(1500);
        Assert.True(k.B("open"));
        k.Pass(200);
        Assert.False(k.B("open"));
    });

    [Fact]
    public void Switched_off_while_choosing_it_just_closes_and_Cast_still_works_PROJ_048_052() => T(async k => {
        await k.Open();
        k.R.Host.SetEnabled("project", false, "test");
        await Yield();
        Assert.Equal(("closed", false), (k.Phase, k.B("open")));
        Assert.Empty(k.Sent("sysdisplay.revert"));
        Assert.True((await k.Do("cast")).Ok);
        Assert.Equal(new[] { "{\"combo\":\"win\\u002Bk\"}" }, k.Sent("keys"));
    });

    [Fact]
    public void Stopping_waits_two_seconds_at_most_for_the_way_back_PROJ_049() => T(async k => {
        await k.Open();
        await k.Pick("clone");
        await k.R.Host.StopAllAsync("quit");
        Assert.Equal(TimeSpan.FromSeconds(2), k.R.Platform.Calls.Single(c => c.Verb == "sysdisplay.revert").Timeout);
        Assert.False(k.B("open"));
    });

    [Fact]
    public void It_is_on_until_it_is_switched_off_and_its_words_are_the_ones_he_reads_PROJ_001_004()
    {
        var a = typeof(ProjectFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("project", "Project (Win+P)", true), (a.Name, a.Label, a.DefaultOn));
        Assert.Equal("Win+P opens Mantle's Project pop-up", ProjectFeature.ReadyWords);
        T(async k => {
            Assert.Equal((true, "Win+P opens Mantle's Project pop-up"), k.Health);
            Assert.Contains("Win+P", k.R.Host.Wanted().Chords);
            k.R.Host.SetEnabled("project", false, "test");
            await Yield();
            Assert.False(k.B("on"));
            Assert.DoesNotContain("Win+P", k.R.Host.Wanted().Chords);   // Windows gets the keys, and shows its own
            k.Chord();
            Assert.False(k.B("open"));
        });
    }

    [Fact]
    public void A_game_that_starts_on_the_question_puts_it_back_and_Win_P_is_Windows_own_until_it_ends_PROJ_002_003_049() => T(async k => {
        Assert.Contains("Win+P", k.R.Host.Wanted().Chords);
        await k.Open();
        await k.Pick("clone");
        await k.R.Host.RestAllAsync("a made-up game runs");
        Assert.Equal(TimeSpan.FromSeconds(2), k.R.Platform.Calls.Single(c => c.Verb == "sysdisplay.revert").Timeout);
        Assert.DoesNotContain("Win+P", k.R.Host.Wanted().Chords);
        Assert.True(k.R.Logged("Win+P is Windows' own again"));
        Assert.Equal((true, "resting while a made-up game runs"), k.Health);
        k.Chord();                                                          // a press the helper still had on its way opens nothing over the game
        await Yield();
        Assert.False(k.B("open"));

        await k.R.Host.WakeAllAsync("the made-up game ended");
        Assert.DoesNotContain("Win+P", k.R.Host.Wanted().Chords);           // not before the pop-up is there again
        await k.Do("ready", new JsonObject { ["ok"] = true });
        Assert.Contains("Win+P", k.R.Host.Wanted().Chords);
        k.Chord();
        Assert.True(k.B("open"));
    });

    [Fact]
    public void After_a_stop_opening_it_says_so_and_that_Windows_is_back_PROJ_050() => T(async k => {
        await k.R.Host.StopAllAsync("quit");
        var a = await k.Do("open");
        Assert.False(a.Ok);
        Assert.Equal("Project (Win+P) is stopped (Mantle put Windows back)", a.Error);
        Assert.False(k.B("open"));
    });
}
