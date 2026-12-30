using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskView;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskView;

// lane r9-switcher: the [Feature("taskview")] service (lib/features/taskview.js open/end, the page's commands and the
// close re-check) on the feature host's test rig with a fake surface and a fake sidecar. TV-002, TV-004, TV-005,
// TV-015 (the service half), TV-024 (the reason), TV-029, TV-032, and the hand-back with no surface.
public class TaskViewFeatureTests
{
    sealed class Surface : ITaskViewSurface
    {
        public bool Ready { get; set; } = true;
        public readonly List<string> Calls = new();
        public readonly List<(string Name, string Json)> Pushed = new();
        /// What making the window answers; null here: the seam's own (ready, or the words that it is not).
        public Func<Task<string?>>? Make;
        public Func<Task<string?>>? Open;
        public TaskViewSession? Seen;
        public async ValueTask<string?> MakeAsync(string via)
        {
            if (Make is null) return Ready ? null : TaskViewFeature.NotReady;
            Calls.Add("make " + via);
            var why = await Make();
            Ready = why is null;
            return why;
        }
        public async ValueTask<string?> OpenAsync(TaskViewSession s) { Seen = s; Calls.Add($"open #{s.Seq} {s.N}"); return Open is null ? null : await Open(); }
        public void End(TaskViewSession s, string why, bool giveBack) => Calls.Add($"end #{s.Seq} {why}{(giveBack ? " +keyboard" : "")}");
        public void Push(string name, object payload) => Pushed.Add((name, JsonSerializer.Serialize(payload)));
        public void Drop(string why) { Calls.Add("drop " + why); if (Make is not null) Ready = false; }
    }

    const string Desk1 = "11111111-2222-3333-4444-555555555555";
    const string List = "{\"list\":[{\"hwnd\":\"101\",\"title\":\"Notes\"},{\"hwnd\":\"202\",\"title\":\"Mail\"}],\"desktops\":{\"list\":[{\"id\":\"" + Desk1 + "\",\"name\":\"Desktop 1\"}]}}";

    static void T(Func<Rig, Task> body, bool test = false) => HostLoop.Run(async (_, time) => await body(new Rig(time, test)));

    static FeatureDescriptor D(TaskViewFeature.Host h, List<TaskViewFeature> made) =>
        FeatureDescriptor.Of(typeof(TaskViewFeature).GetCustomAttribute<FeatureAttribute>()!, () => { var f = new TaskViewFeature(h); made.Add(f); return f; });

    static async Task Settle(Rig r, Func<bool> done, int rounds = 200)
    {
        for (int i = 0; i < rounds && !done(); i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
    }

    // A test run is never live, so the host delivers no chord there: those tests open through the feature itself.
    static async Task<TaskViewFeature> Up(Rig r, Surface? s, Func<string?>? windowsOwn = null, Func<bool>? keep = null, Func<string, bool>? inFront = null)
    {
        var made = new List<TaskViewFeature>();
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Platform.Answer("taskview.list", List);
        r.Host.Load(new[] { D(new TaskViewFeature.Host(s, new HostClock(r.Time), keep, windowsOwn, InFront: inFront), made) });
        await r.Host.Installed;
        await Settle(r, () => false, 20);
        return made[^1];
    }

    static async Task WinTab(Rig r, Func<bool> done)
    {
        r.Platform.Raise("chord", "{\"chord\":\"Win+Tab\"}");
        await Settle(r, done);
    }

    static Task<Mantle.Core.Commands.CommandResult> Call(Rig r, string verb, string args) =>
        r.Bus.CallAsync("taskview." + verb, JsonNode.Parse(args) as JsonObject).AsTask();

    [Fact]
    public void The_feature_row_is_taskview_on_by_default_resting_with_Win_Tab()
    {
        var a = typeof(TaskViewFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(TaskViewGuards.FeatureName, a.Name);
        Assert.Equal(TaskViewGuards.FeatureLabel, a.Label);
        Assert.Equal(TaskViewGuards.DefaultOn, a.DefaultOn);
        Assert.Equal(TaskViewGuards.Rests, a.Rest);
        Assert.Equal(TaskViewGuards.Chords, a.Chords);
    }

    [Fact]
    public void The_lab_command_is_only_in_a_visible_test_run_and_gives_made_up_answers() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        Assert.False((await Call(r, "lab", "{\"press\":true}")).Ok);              // a test run that did not ask for it
        Assert.Null(s.Seen);
    }, test: true);

    [Fact]
    public void The_lab_list_is_what_opens_and_nothing_goes_to_Windows() => T(async r =>
    {
        var s = new Surface();
        var made = new List<TaskViewFeature>();
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Host.Load(new[] { D(new TaskViewFeature.Host(s, new HostClock(r.Time), Lab: true), made) });
        await r.Host.Installed;
        Assert.True((await Call(r, "lab", "{\"list\":" + List + ",\"press\":true}")).Ok);
        await Settle(r, () => s.Seen is not null);
        Assert.Equal(2, s.Seen!.N);
        var a = await Call(r, "lab", "{}");
        Assert.True(a.Result.GetProperty("open").GetBoolean());
        Assert.True(a.Result.GetProperty("asked").GetProperty("taskview.list").GetInt32() >= 1);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb.StartsWith("taskview.", StringComparison.Ordinal) || c.Verb.StartsWith("desktops.", StringComparison.Ordinal));
        Assert.True((await Call(r, "desk", "{\"seq\":1,\"op\":\"switch\",\"desktop\":\"" + Desk1 + "\"}")).Ok);
        Assert.Contains(s.Calls, c => c.StartsWith("end #1 switched desktop", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb.StartsWith("desktops.", StringComparison.Ordinal));
    }, test: true);

    [Fact]
    public void With_no_surface_the_feature_is_unhealthy_so_Win_Tab_stays_Windows_own() => T(async r =>
    {
        await Up(r, null);
        Assert.True(r.Hub.Current.Features.TryGetValue("taskview", out var p));
        Assert.False(p!.Ok);
        Assert.Contains("not drawn in native Mantle yet", p.Reason, StringComparison.Ordinal);
        await WinTab(r, () => false);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "taskview.list");
    });

    [Fact]
    public void Win_Tab_opens_and_Win_Tab_again_closes_with_the_keyboard_given_back() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Any(c => c.StartsWith("open ", StringComparison.Ordinal)));
        Assert.Equal("open #1 2", s.Calls.Single());
        await WinTab(r, () => s.Calls.Count > 1);
        Assert.Equal("end #1 Win+Tab again +keyboard", s.Calls[1]);
        Assert.True(r.Logged("#1 (Win+Tab): 2 windows; ended: Win+Tab again"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Notes", StringComparison.Ordinal));
    });

    [Fact]
    public void Win_Tab_with_a_window_that_cannot_be_made_opens_Windows_own_and_gives_the_key_back_for_a_minute() => T(async r =>
    {
        var s = new Surface { Ready = false };
        int own = 0;
        await Up(r, s, () => { own++; return null; });
        await WinTab(r, () => own > 0);
        Assert.True(r.Logged(TaskViewFeature.NotReady));
        Assert.Equal(1, own);
        Assert.Equal(new[] { "drop open failed" }, s.Calls);
        var p = r.Hub.Current.Features["taskview"];
        Assert.False(p.Ok);
        Assert.Contains("Windows' own", p.Reason, StringComparison.Ordinal);
        await WinTab(r, () => false);                              // Windows' key now: Mantle does not open a second one
        Assert.Equal(1, own);
        r.Time.AdvanceMs(TaskViewGuards.RetryMs);
        await Settle(r, () => r.Hub.Current.Features["taskview"].Ok);
        Assert.True(r.Hub.Current.Features["taskview"].Ok);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "taskview.list");
    });

    [Fact]
    public void A_switch_to_a_window_checks_the_session_and_keeps_the_keyboard_where_the_user_went() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        r.Platform.Answer("taskview.activate", "{\"how\":\"direct\"}");
        await WinTab(r, () => s.Calls.Count == 1);
        var stale = await Call(r, "activate", "{\"seq\":9,\"hwnd\":\"101\"}");
        Assert.True(stale.Result.GetProperty("stale").GetBoolean());
        var bad = await Call(r, "activate", "{\"seq\":1,\"hwnd\":\"999\"}");
        Assert.False(bad.Ok);
        Assert.Equal(TaskViewGuards.NoWindow, bad.Error);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "taskview.activate");
        var ok = await Call(r, "activate", "{\"seq\":1,\"hwnd\":\"101\"}");
        Assert.True(ok.Ok);
        Assert.Contains(r.Platform.Calls, c => c.Verb == "taskview.activate" && c.ArgsJson.Contains("\"hwnd\":\"101\"", StringComparison.Ordinal) && c.ArgsJson.Contains("\"dry\":false", StringComparison.Ordinal));
        Assert.Equal("end #1 switched to a window (direct)", s.Calls.Last());   // no +keyboard
    });

    const string KeptFront = "Windows kept another window in front";

    /// The helper refuses; <paramref name="front"/> gets the ms since the first look and says whether the window (or its dialog)
    /// is in front. What the page hears, what the surface was told, and how long and how often it was looked at.
    static async Task<(Mantle.Core.Commands.CommandResult Said, Surface S, int Looks, long Ms)> Refused(Rig r, string words, Func<long, bool> front, PlatformOutcome how = PlatformOutcome.Failed)
    {
        var s = new Surface();
        int looks = 0;
        long first = 0;
        var clock = new HostClock(r.Time);
        var f = await Up(r, s, inFront: h => { Assert.Equal("101", h); if (looks++ == 0) first = clock.NowMs; return front(clock.NowMs - first); });
        r.Platform.Handle("taskview.activate", _ => PlatformReply.Fail(how, words));
        await f.Open("test");
        long from = clock.NowMs;
        var asked = Call(r, "activate", "{\"seq\":1,\"hwnd\":\"101\"}");
        await Settle(r, () => asked.IsCompleted);
        Assert.True(asked.IsCompleted, "the page never got its answer");
        return (await asked, s, looks, clock.NowMs - from);
    }

    [Fact]
    public void A_refused_switch_whose_dialog_is_in_front_worked() => T(async r =>
    {
        var (said, s, looks, _) = await Refused(r, KeptFront, _ => true);
        Assert.True(said.Ok, said.Error);
        Assert.Equal(1, looks);
        Assert.StartsWith("end #1 switched to a window (", s.Calls.Last());
        Assert.DoesNotContain("+keyboard", s.Calls.Last());
    });

    [Fact]
    public void A_refused_switch_whose_window_comes_to_the_front_150_ms_later_worked() => T(async r =>
    {
        var (said, s, looks, _) = await Refused(r, KeptFront, ms => ms >= 150);
        Assert.True(said.Ok, said.Error);
        Assert.InRange(looks, 2, 7);
        Assert.StartsWith("end #1 switched to a window (", s.Calls.Last());
    });

    [Theory]
    [InlineData(KeptFront)]
    [InlineData(KeptFront + ", and this window is not responding")]
    public void A_refused_switch_with_another_app_in_front_is_said_and_the_page_stays(string words) => T(async r =>
    {
        var (said, s, looks, ms) = await Refused(r, words, _ => false);
        Assert.False(said.Ok);
        Assert.Equal(words, said.Error);
        Assert.InRange(looks, 2, 7);
        Assert.InRange(ms, LateSwitch.WaitMs, LateSwitch.WaitMs + 200);
        Assert.StartsWith("open #1", s.Calls.Last());   // not ended
    });

    const string NoAnswer = "the sidecar did not answer \"taskview.activate\" within 3s";

    [Theory]
    [InlineData(0)]
    [InlineData(150)]
    public void A_switch_with_no_answer_in_time_whose_window_is_in_front_worked(int late) => T(async r =>
    {
        var (said, s, looks, _) = await Refused(r, NoAnswer, ms => ms >= late, PlatformOutcome.TimedOut);
        Assert.True(said.Ok, said.Error);
        Assert.InRange(looks, late == 0 ? 1 : 2, late == 0 ? 1 : 7);
        Assert.StartsWith("end #1 switched to a window (", s.Calls.Last());
        Assert.DoesNotContain("+keyboard", s.Calls.Last());
    });

    [Fact]
    public void A_switch_with_no_answer_in_time_and_another_app_in_front_is_said_and_the_page_stays() => T(async r =>
    {
        var (said, s, looks, ms) = await Refused(r, NoAnswer, _ => false, PlatformOutcome.TimedOut);
        Assert.Equal((false, TaskViewGuards.HelperRestarting), (said.Ok, said.Error));
        Assert.InRange(looks, 2, 7);
        Assert.InRange(ms, LateSwitch.WaitMs, LateSwitch.WaitMs + 200);
        Assert.StartsWith("open #1", s.Calls.Last());   // not ended
    });

    [Fact]
    public void Another_refusal_is_said_at_once_and_the_front_window_is_not_looked_at() => T(async r =>
    {
        const string closed = "that window closed before Mantle could switch to it";
        var (said, s, looks, _) = await Refused(r, closed, _ => true);
        Assert.Equal((false, closed, 0), (said.Ok, said.Error, looks));
        Assert.StartsWith("open #1", s.Calls.Last());
    });

    [Fact]
    public void A_dry_run_never_looks_at_the_front_window() => T(async r =>
    {
        var (said, s, looks, _) = await Refused(r, KeptFront, _ => true);
        Assert.Equal((false, KeptFront, 0), (said.Ok, said.Error, looks));
        Assert.StartsWith("open #1", s.Calls.Last());
    }, test: true);

    [Fact]
    public void Desktop_actions_are_checked_before_the_sidecar_and_are_dry_runs_in_a_test_run() => T(async r =>
    {
        var s = new Surface();
        var f = await Up(r, s);
        r.Platform.Answer("desktops.rename", "{\"ok\":true}");
        r.Platform.Answer("desktops.create", "{\"id\":\"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\"}");
        r.Platform.Answer("desktops.switch", "{\"already\":false}");
        await f.Open("test");
        Assert.Equal(TaskViewGuards.NameNotText, (await Call(r, "desk", "{\"seq\":1,\"op\":\"rename\",\"desktop\":\"" + Desk1 + "\",\"name\":5}")).Error);
        Assert.Equal(TaskViewGuards.NoDesktop, (await Call(r, "desk", "{\"seq\":1,\"op\":\"remove\",\"desktop\":\"nope\"}")).Error);
        Assert.Equal(TaskViewGuards.UnknownAction, (await Call(r, "desk", "{\"seq\":1,\"op\":\"format\"}")).Error);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb.StartsWith("desktops.", StringComparison.Ordinal));
        var made = await Call(r, "desk", "{\"seq\":1,\"op\":\"create\"}");
        Assert.True(made.Ok);
        Assert.Equal("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", made.Result.GetProperty("created").GetString());
        Assert.Contains(r.Platform.Calls, c => c.Verb == "desktops.create" && c.ArgsJson.Contains("\"dry\":true", StringComparison.Ordinal));
        var sw = await Call(r, "desk", "{\"seq\":1,\"op\":\"switch\",\"desktop\":\"" + Desk1 + "\"}");
        Assert.True(sw.Ok);                                     // a test run never switches, so the session stays
        Assert.Contains(r.Platform.Calls, c => c.Verb == "desktops.switch" && c.ArgsJson.Contains("\"dry\":true", StringComparison.Ordinal));
        Assert.Single(s.Calls);
    }, test: true);

    [Fact]
    public void Esc_and_a_click_away_close_with_their_reasons_and_a_stale_dismiss_does_nothing() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        await Call(r, "dismiss", "{\"seq\":7,\"why\":\"esc\"}");
        Assert.Single(s.Calls);
        await Call(r, "dismiss", "{\"seq\":1,\"why\":\"esc\"}");
        Assert.Equal("end #1 Esc +keyboard", s.Calls.Last());
        await WinTab(r, () => s.Calls.Count == 3);
        await Call(r, "dismiss", "{\"seq\":2,\"why\":\"click-away\"}");
        Assert.Equal("end #2 clicked away +keyboard", s.Calls.Last());
    });

    [Fact]
    public void A_switch_that_lands_late_ends_it_and_the_keyboard_stays_with_that_window() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        await Call(r, "dismiss", "{\"seq\":1,\"why\":\"" + TaskViewRules.EndSwitchedWhy + "\"}");
        Assert.StartsWith("end #1 switched to a window (it came to the front after all)", s.Calls.Last());
        Assert.DoesNotContain("+keyboard", s.Calls.Last());
        await WinTab(r, () => s.Calls.Count == 3);
        await Call(r, "dismiss", "{\"seq\":2,\"why\":\"esc\"}");
        Assert.Contains("+keyboard", s.Calls.Last());
    });

    [Fact]
    public void A_window_still_there_after_a_close_is_said_on_screen_and_a_test_run_never_closes() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        r.Platform.Answer("close", "{\"ok\":true}");
        await WinTab(r, () => s.Calls.Count == 1);
        var c = await Call(r, "close", "{\"seq\":1,\"hwnd\":\"101\"}");
        Assert.True(c.Ok);
        int ms = 0;                                                // the window gets a moment to go before the list is read again
        for (; ms < 1000 && !s.Pushed.Any(p => p.Name == "taskview.update"); ms += 5) { await Task.Yield(); r.Time.AdvanceMs(5); }
        Assert.InRange(ms, 350, 600);
        Assert.Single(s.Calls);                                    // and Task View stays open
        await Settle(r, () => s.Pushed.Any(p => p.Name == "taskview.notice"), 600);
        Assert.Equal(2, s.Pushed.Count(p => p.Name == "taskview.update"));
        Assert.Contains("\\u0022Notes\\u0022 is still open", s.Pushed.Single(p => p.Name == "taskview.notice").Json);
    });

    [Fact]
    public void A_test_run_refuses_to_close_a_window() => T(async r =>
    {
        var s = new Surface();
        var f = await Up(r, s);
        await f.Open("test");
        Assert.Single(s.Calls);
        var c = await Call(r, "close", "{\"seq\":1,\"hwnd\":\"101\"}");
        Assert.False(c.Ok);
        Assert.Equal("this is a test run, and a test run never closes your windows", c.Error);
        Assert.DoesNotContain(r.Platform.Calls, x => x.Verb == "close");
    }, test: true);

    [Fact]
    public void Turning_it_off_ends_the_session_and_stopping_drops_the_window() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        Assert.True(r.Host.TrySetEnabled("taskview", false, "the tray menu").Ok);
        await Settle(r, () => s.Calls.Count == 2);
        Assert.Equal(new[] { "end #1 Task View was turned off +keyboard", "drop Task View was turned off" }, s.Calls.Skip(1));
        await r.Host.StopAllAsync("Mantle is quitting");
        Assert.StartsWith("drop ", s.Calls.Last(), StringComparison.Ordinal);
    });

    [Fact]
    public void A_game_rest_closes_Task_View_and_drops_its_window() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        await r.Host.RestAllAsync("VALORANT runs");
        await Settle(r, () => s.Calls.Any(c => c.StartsWith("drop ", StringComparison.Ordinal)));
        Assert.StartsWith("end #1 ", s.Calls[1], StringComparison.Ordinal);
        Assert.StartsWith("drop ", s.Calls.Last(), StringComparison.Ordinal);
    });

    /* ---- a window made on demand, and the way out to Windows' own -------------------------------- */

    static async Task Pass(Rig r, int ms) { for (int i = 0; i < ms; i += 5) { r.Time.AdvanceMs(5); await Task.Yield(); await Task.Yield(); } }

    [Fact]
    public void The_window_is_made_on_the_first_Win_Tab_kept_three_minutes_and_dropped_with_the_list() => T(async r =>
    {
        var s = new Surface { Ready = false, Make = () => Task.FromResult<string?>(null) };
        await Up(r, s);
        Assert.Empty(s.Calls);                                     // nothing is made before it is asked for
        await WinTab(r, () => s.Calls.Count == 2);
        Assert.Equal(new[] { "make Win+Tab", "open #1 2" }, s.Calls);
        Assert.True(r.Logged("#1: opened (cold) via Win+Tab"));
        await WinTab(r, () => s.Calls.Count == 3);
        await WinTab(r, () => s.Calls.Count == 4);
        await Settle(r, () => r.Logged("#2: opened (warm) via Win+Tab"));
        Assert.True(r.Logged("#2: opened (warm) via Win+Tab"));
        await WinTab(r, () => s.Calls.Count == 5);
        r.Time.AdvanceMs(TaskViewGuards.LingerMs - 2000);
        await Settle(r, () => false, 20);
        Assert.Equal(5, s.Calls.Count);
        r.Time.AdvanceMs(2000);
        await Settle(r, () => s.Calls.Count == 6);
        Assert.Equal("drop not used for 3 minutes", s.Calls.Last());
    });

    [Fact]
    public void Keep_ready_makes_the_window_after_the_start_without_a_list_and_keeps_it() => T(async r =>
    {
        var s = new Surface { Ready = false, Make = () => Task.FromResult<string?>(null) };
        await Up(r, s, keep: () => true);
        r.Time.AdvanceMs(TaskViewGuards.WarmDelayMs);
        await Settle(r, () => s.Calls.Count == 1);
        Assert.Equal(new[] { "make keep ready" }, s.Calls);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "taskview.list");
        await WinTab(r, () => s.Calls.Count == 2);
        await WinTab(r, () => s.Calls.Count == 3);
        r.Time.AdvanceMs(TaskViewGuards.LingerMs + 1000);
        await Settle(r, () => false, 20);
        Assert.Equal(3, s.Calls.Count);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_window_that_takes_too_long_to_make_or_to_open_ends_in_Windows_own(bool making) => T(async r =>
    {
        var never = new TaskCompletionSource<string?>();
        var s = making ? new Surface { Ready = false, Make = () => never.Task } : new Surface { Open = () => never.Task };
        int own = 0;
        await Up(r, s, () => { own++; return null; });
        await WinTab(r, () => s.Calls.Count == 1);
        await Pass(r, TaskViewGuards.ColdCapMs - 1300);
        Assert.Equal(0, own);
        await Pass(r, 1500);
        Assert.Equal(1, own);
        Assert.StartsWith("drop ", s.Calls.Last(), StringComparison.Ordinal);
        never.SetResult(null);                                     // too late: nothing comes up behind Windows' own
        await Settle(r, () => false, 20);
        Assert.StartsWith("drop ", s.Calls.Last(), StringComparison.Ordinal);
    });

    [Fact]
    public void An_open_that_throws_ends_in_Windows_own_and_logs_only_its_kind() => T(async r =>
    {
        var s = new Surface { Open = () => throw new InvalidOperationException("Notes is here") };
        int own = 0;
        await Up(r, s, () => { own++; return "it would not start"; });
        await WinTab(r, () => own == 1);
        Assert.Equal(1, own);
        Assert.True(r.Logged("InvalidOperationException"));
        Assert.True(r.Logged("could not be opened either: it would not start"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Notes", StringComparison.Ordinal));
        Assert.Contains("end #1 open failed +keyboard", s.Calls);
    });

    [Fact]
    public void A_test_run_never_opens_Windows_own() => T(async r =>
    {
        int own = 0;
        var f = await Up(r, new Surface { Ready = false }, () => { own++; return null; });
        await f.Open("test");
        Assert.Equal(0, own);
        Assert.False(r.Hub.Current.Features["taskview"].Ok);
    }, test: true);

    [Fact]
    public void A_second_Win_Tab_while_the_window_is_being_made_cancels_the_first() => T(async r =>
    {
        var gate = new TaskCompletionSource<string?>();
        var s = new Surface { Ready = false, Make = () => gate.Task };
        int own = 0;
        await Up(r, s, () => { own++; return null; });
        await WinTab(r, () => s.Calls.Count == 1);
        await WinTab(r, () => r.Logged("ended: Win+Tab again"));
        gate.SetResult(null);
        await Settle(r, () => false, 20);
        Assert.Equal(new[] { "make Win+Tab" }, s.Calls);
        Assert.Equal(0, own);
    });

    /* ---- the list ------------------------------------------------------------------------------ */

    static void NoList(Rig r) => r.Platform.Handle("taskview.list", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the sidecar is not running"));

    [Fact]
    public void A_list_that_cannot_be_read_opens_the_page_with_the_reason_in_plain_words() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        NoList(r);
        await WinTab(r, () => s.Calls.Count == 1);
        Assert.Equal("open #1 0", s.Calls.Single());
        Assert.Equal(TaskViewGuards.HelperRestarting, s.Seen!.ListReason);
        Assert.False(s.Seen.List.Desktops!.Ok);
        Assert.Equal(TaskViewGuards.HelperRestarting, s.Seen.List.Desktops.Reason);
        Assert.True(r.Logged("the sidecar is not running"));       // the technical reason: the log only
    });

    [Fact]
    public void A_slow_list_draws_the_last_known_one_and_the_fresh_one_replaces_it_only_when_it_differs() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        await WinTab(r, () => s.Calls.Count == 2);
        var let = r.Platform.Hold("taskview.list");
        r.Platform.Answer("taskview.list", "{\"list\":[{\"hwnd\":\"202\",\"title\":\"Mail\"}]}");
        await WinTab(r, () => s.Calls.Count == 3);
        Assert.Equal("open #2 2", s.Calls.Last());
        await Settle(r, () => r.Logged("last known ("));
        Assert.True(r.Logged("last known ("));
        Assert.Empty(s.Pushed);
        let();
        await Settle(r, () => s.Pushed.Count > 0);
        Assert.Equal("taskview.update", s.Pushed.Single().Name);
        Assert.Equal(TaskViewGuards.NoWindow, (await Call(r, "activate", "{\"seq\":2,\"hwnd\":\"101\"}")).Error);   // it closed meanwhile

        await WinTab(r, () => s.Calls.Count == 4);                 // the same list again: nothing is redrawn
        let = r.Platform.Hold("taskview.list");
        await WinTab(r, () => s.Calls.Count == 5);
        await Settle(r, () => false, 10);
        let();
        await Settle(r, () => false, 40);
        Assert.Single(s.Pushed);
    });

    [Fact]
    public void A_failed_fresh_list_keeps_the_last_known_one_and_says_how_old_it_is_and_why() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        await WinTab(r, () => s.Calls.Count == 2);
        r.Time.AdvanceMs(8000);
        NoList(r);
        await WinTab(r, () => s.Pushed.Count > 0);
        Assert.Equal("open #2 2", s.Calls.Last());
        Assert.Contains("the current list could not be read (" , s.Pushed.Single().Json);
        Assert.Contains("restarting", s.Pushed.Single().Json);
        Assert.Matches("from (8|9|10) s ago", s.Pushed.Single().Json);
    });

    [Fact]
    public void The_last_known_list_goes_with_the_window() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        await WinTab(r, () => s.Calls.Count == 2);
        r.Time.AdvanceMs(TaskViewGuards.LingerMs + 10);
        await Settle(r, () => s.Calls.Count == 3);
        NoList(r);
        await WinTab(r, () => s.Calls.Count == 4);
        Assert.Equal("open #2 0", s.Calls.Last());                 // nothing was kept to draw
    });

    [Fact]
    public void A_close_re_check_stops_with_its_session() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        r.Platform.Answer("close", "{\"ok\":true}");
        await WinTab(r, () => s.Calls.Count == 1);
        await Call(r, "close", "{\"seq\":1,\"hwnd\":\"101\"}");
        await WinTab(r, () => s.Calls.Count == 2);
        int reads = r.Platform.Calls.Count(c => c.Verb == "taskview.list");
        await Settle(r, () => false, 400);
        Assert.Equal(reads, r.Platform.Calls.Count(c => c.Verb == "taskview.list"));
        Assert.Empty(s.Pushed);
    });

    /* ---- live desktop actions (a made-up sidecar) ----------------------------------------------- */

    const string Desk2 = "22222222-2222-3333-4444-555555555555";
    static readonly string AfterMove = "{\"list\":[{\"hwnd\":\"202\",\"title\":\"Mail\"}],\"desktops\":{\"list\":[{\"id\":\"" + Desk1 + "\"},{\"id\":\"" + Desk2 + "\"}]}}";
    static string Op(string op, string rest = "") => "{\"seq\":1,\"op\":\"" + op + "\"" + rest + "}";
    static readonly string OnDesk1 = ",\"desktop\":\"" + Desk1 + "\"";

    [Fact]
    public void A_live_switch_closes_Task_View_and_leaves_the_keyboard_and_the_desktop_in_use_only_refreshes() => T(async r =>
    {
        var s = new Surface();
        var f = await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        r.Platform.Answer("desktops.switch", "{\"already\":true}");
        r.Platform.Answer("taskview.list", AfterMove);
        var same = await Call(r, "desk", Op("switch", OnDesk1));
        Assert.True(same.Ok);
        Assert.False(same.Result.TryGetProperty("ended", out _));
        Assert.Equal("202", same.Result.GetProperty("list").EnumerateArray().Single().GetProperty("hwnd").GetString());
        Assert.NotNull(f.Current);
        Assert.Single(s.Calls);
        r.Platform.Answer("desktops.switch", "{\"already\":false}");
        var gone = await Call(r, "desk", Op("switch", OnDesk1));
        Assert.True(gone.Result.GetProperty("ended").GetBoolean());
        Assert.Equal("end #1 switched desktop", s.Calls.Last());       // no +keyboard: it belongs where the user went
        Assert.Contains("\"dry\":false", r.Platform.Calls.Last(c => c.Verb == "desktops.switch").ArgsJson);
    });

    [Fact]
    public void After_a_live_move_or_a_new_desktop_Task_View_stays_with_the_list_as_it_is_now() => T(async r =>
    {
        var s = new Surface();
        var f = await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        r.Platform.Answer("desktops.move", "{\"already\":false}");
        r.Platform.Answer("taskview.list", AfterMove);
        var moved = await Call(r, "desk", Op("move", OnDesk1 + ",\"hwnd\":\"101\""));
        Assert.Equal(new[] { "202" }, moved.Result.GetProperty("list").EnumerateArray().Select(w => w.GetProperty("hwnd").GetString()).ToArray());
        Assert.Equal(TaskViewGuards.NoWindow, (await Call(r, "activate", "{\"seq\":1,\"hwnd\":\"101\"}")).Error);     // the moved one is not here any more
        r.Platform.Answer("desktops.create", "{\"id\":\"" + Desk2 + "\"}");
        var made = await Call(r, "desk", Op("create"));
        Assert.Equal(Desk2, made.Result.GetProperty("created").GetString());
        Assert.Equal(2, made.Result.GetProperty("desktops").GetProperty("list").GetArrayLength());
        r.Platform.Answer("desktops.rename", "{\"name\":\"Trip\"}");
        Assert.True((await Call(r, "desk", Op("rename", ",\"desktop\":\"" + Desk2 + "\",\"name\":\"Trip\""))).Ok);   // and it can be named at once
        Assert.NotNull(f.Current);
        Assert.Single(s.Calls);
    });

    [Fact]
    public void A_desktop_change_whose_new_list_cannot_be_read_says_so() => T(async r =>
    {
        var s = new Surface();
        await Up(r, s);
        await WinTab(r, () => s.Calls.Count == 1);
        r.Platform.Answer("desktops.create", "{\"id\":\"" + Desk2 + "\"}");
        NoList(r);
        var made = await Call(r, "desk", Op("create"));
        Assert.False(made.Ok);
        Assert.StartsWith("the window list could not be read again: ", made.Error);
        Assert.DoesNotContain("sidecar", made.Error);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), r.Platform.Calls.Last(c => c.Verb == "taskview.list").Timeout);
        Assert.Single(s.Calls);                                          // still open
    });

    [Fact]
    public void Learn_takes_the_windows_and_desktops_a_session_may_name()
    {
        var t = new TaskViewSession(1, "Win+Tab");
        TaskViewFeature.Learn(t, JsonDocument.Parse("{\"list\":[{\"hwnd\":5},{\"hwnd\":\"6\"},{\"title\":\"x\"}],\"desktops\":{\"list\":[{\"id\":\"" + Desk1 + "\"}]}}").RootElement);
        Assert.Equal(new[] { "5", "6" }, t.Hwnds.OrderBy(x => x).ToArray());
        Assert.Equal(new[] { Desk1 }, t.Desks.ToArray());
        TaskViewFeature.Learn(t, JsonDocument.Parse("[]").RootElement);
        Assert.Empty(t.Hwnds);
    }
}
