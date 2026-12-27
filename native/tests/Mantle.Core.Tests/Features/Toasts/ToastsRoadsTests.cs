using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Features.WindowList;
using Mantle.Core.Platform;
using Xunit;
using static Mantle.Core.Tests.Features.Toasts.ToastsFeatureTests;

namespace Mantle.Core.Tests.Features.Toasts;

// The roads out of the banners feature, on the same rig: who puts Windows' banners back on each way out, where a click
// goes, and the early window. Ported from Electron's toasts.test.js, toasts-incoming.test.js and toasts-safety.test.js.
public class ToastsRoadsTests
{
    const string D = ToastFixtures.D;

    static async Task<ToastsFeature> Up(Rig r, World w, params (long, string)[] first)
    {
        ToastsFeatureTests.Sidecar(r, w);
        ToastsFeature? f = null;
        r.Host.Load(new[] { Desc(w, x => f = x) });
        await r.Host.Installed;
        w.List = ListOf(first);
        r.Platform.Start();
        await Settle();
        return f!;
    }

    static async Task Lists(Rig r, World w, params (long, string)[] now)
    {
        w.List = ListOf(now);
        r.Platform.Raise("notifications");
        await Settle();
    }

    static int Coming(Rig r, bool on) => r.Events.Published.Count(p => p.Name == "toasts.coming" && ((ToastsComing)p.Payload!).On == on);

    static ToastsFeature.Hooks Doors(World w, string? window = null, string? focusFails = null, string? listFails = null) => new(
        WindowOf: a => a == D ? window : null,
        Focus: h => { w.Focused.Add(h); return Task.FromResult(focusFails); },
        OpenList: () => { if (listFails == null) w.Opened.Add("list"); return listFails; });

    static async Task<(bool Ok, string? Act, string? Reason)> Click(Rig r, JsonNode? id)
    {
        var a = await r.Bus.CallAsync("toasts.click", new JsonObject { ["id"] = id });
        string? S(string k) => a.Ok && a.Result.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return (a.Ok, S("act"), a.Ok ? S("reason") : a.Error);
    }

    // ---- the way out

    [Fact]
    public void Quitting_with_the_helper_down_leaves_the_put_back_to_the_crash_supervisor_and_says_so() => T(async (r, w) =>
    {
        w.Lent = new(Supervised: () => true, Quitting: () => true);
        await Up(r, w, (1, D));
        r.Platform.SetStatus(PlatformState.Down, "the sidecar exited (code 1)");
        await Settle();
        await r.Host.StopAllAsync("signing out");
        await Settle();
        Assert.Equal(0, w.Scripts);
        Assert.Single(r.Lines, l => l.Contains("the crash supervisor puts Windows' own pop-ups back"));
        w.Clock.Advance(BannerSafety.GraceMs * 2);                            // and nothing is left ticking
        await Settle();
        Assert.Equal(0, w.Scripts);
    }, test: false);

    public static IEnumerable<object[]> NobodyWatching() => new[]
    {
        new object[] { "nothing lent" }, new object[] { "no supervisor" }, new object[] { "Mantle stays" },
        new object[] { "the supervisor hook throws" }, new object[] { "the quitting hook throws" },
    };

    [Theory, MemberData(nameof(NobodyWatching))]
    public void With_nobody_watching_a_stop_with_the_helper_down_always_puts_Windows_banners_back(string what) => T(async (r, w) =>
    {
        static bool Boom() => throw new InvalidOperationException("gone");
        w.Lent = what switch
        {
            "nothing lent" => new(),
            "no supervisor" => new(Supervised: () => false, Quitting: () => true),
            "Mantle stays" => new(Supervised: () => true, Quitting: () => false),
            "the supervisor hook throws" => new(Supervised: Boom, Quitting: () => true),
            _ => new(Supervised: () => true, Quitting: Boom),
        };
        await Up(r, w, (1, D));
        r.Platform.SetStatus(PlatformState.Down, "the sidecar exited (code 1)");
        await Settle();
        await r.Host.StopAllAsync("the test is over");
        await Settle();
        Assert.Equal(1, w.Scripts);
    }, test: false);

    [Fact]
    public void Losing_the_right_to_read_notifications_puts_Windows_banners_back() => T(async (r, w) =>
    {
        var f = await Up(r, w, (1, D));
        Assert.True(f.Owner!.Owns(D));
        w.List = "{\"ok\":true,\"access\":\"Denied\",\"toasts\":[]}";
        r.Platform.Raise("notifications");
        await Settle();
        Assert.False(f.Owner.Owns(D));
        Assert.Contains(w.Reg.Writes, x => x.Aumid == D && x.Value == 1);
        Assert.False(r.Hub.Piece("toasts").Ok);
        // allowed again: taken again
        await Lists(r, w, (1, D));
        Assert.True(f.Owner.Owns(D));
        Assert.True(r.Hub.Piece("toasts").Ok);
    }, test: false);

    [Fact]
    public void A_helper_that_comes_back_in_time_costs_no_put_back_and_the_takeover_is_checked_again() => T(async (r, w) =>
    {
        var f = await Up(r, w, (1, D));
        r.Platform.SetStatus(PlatformState.Down, "the sidecar exited (code 1)");
        await Settle();
        w.Clock.Advance(BannerSafety.GraceMs / 2);
        await Settle();
        r.Platform.SetStatus(PlatformState.Ok, "up");
        await Settle();
        w.Clock.Advance(BannerSafety.GraceMs * 2);
        await Settle();
        Assert.Equal(0, w.Scripts);
        Assert.True(f.Owner!.Owns(D));
        Assert.True(r.Hub.Piece("toasts").Ok);
        await Lists(r, w, (1, D), (2, D));                                    // and banners go on, once each
        Assert.Equal(2, Assert.Single(Assert.Single(Shows(r)).Banners).Id);
    }, test: false);

    // ---- where a click goes

    [Fact]
    public void A_click_brings_the_apps_window_forward_and_else_opens_the_list() => T(async (r, w) =>
    {
        w.Lent = Doors(w, window: "4242");
        await Up(r, w, (1, D));
        await Lists(r, w, (1, D), (2, D));
        Assert.Equal((true, "window", null), await Click(r, 2));
        Assert.Equal(new[] { "4242" }, w.Focused);
        Assert.Empty(w.Opened);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "notifications" && c.ArgsJson.Contains("\"open\""));
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "notifications" && (c.ArgsJson.Contains("dismiss") || c.ArgsJson.Contains("clear")));   // the notification stays in every list
    }, test: false);

    [Fact]
    public void With_no_window_or_one_that_will_not_come_the_click_opens_the_list() => T(async (r, w) =>
    {
        w.Lent = Doors(w);
        await Up(r, w, (1, D));
        await Lists(r, w, (1, D), (2, D));
        Assert.Equal((true, "list", null), await Click(r, 2));
        Assert.Single(w.Opened);
    }, test: false);

    [Fact]
    public void A_window_that_will_not_come_forward_is_logged_and_the_list_opens() => T(async (r, w) =>
    {
        w.Lent = Doors(w, window: "4242", focusFails: "it is gone");
        await Up(r, w, (1, D));
        await Lists(r, w, (1, D), (2, D));
        Assert.Equal((true, "list", "its window did not come forward"), await Click(r, 2));
        Assert.Single(w.Opened);
        Assert.Contains(r.Lines, l => l.Contains("did not come forward (it is gone); opening the list instead"));
    }, test: false);

    [Fact]
    public void A_link_banner_opens_its_link_and_the_list_when_that_fails() => T(async (r, w) =>
    {
        w.Lent = Doors(w, window: "4242");
        await Up(r, w, (1, D));
        w.List = "{\"ok\":true,\"access\":\"Allowed\",\"toasts\":[{\"id\":1,\"aumid\":\"" + D.Replace("\\", "\\\\") + "\"},{\"id\":2,\"aumid\":\"" + D.Replace("\\", "\\\\") + "\",\"title\":\"a link\",\"opens\":\"protocol\"}]}";
        r.Platform.Raise("notifications");
        await Settle();
        Assert.Equal((true, "link", null), await Click(r, 2));
        Assert.Empty(w.Focused); Assert.Empty(w.Opened);
        w.Open = "{\"ok\":false,\"reason\":\"no app opens it\"}";
        Assert.Equal((true, "list", "its link did not open"), await Click(r, 2));
        Assert.Single(w.Opened);
        Assert.Contains(r.Lines, l => l.Contains("the link did not open"));
    }, test: false);

    [Fact]
    public void A_click_on_a_banner_nobody_showed_is_refused_and_Mantles_own_opens_nothing() => T(async (r, w) =>
    {
        w.Lent = Doors(w, window: "4242");
        await Up(r, w, (1, D));
        foreach (JsonNode? id in new JsonNode?[] { 1, 77, 0, "x", 1.5, null, -3 })
        {
            var a = await Click(r, id);
            Assert.False(a.Ok);
            Assert.False(string.IsNullOrWhiteSpace(a.Reason));
        }
        Assert.Empty(w.Focused); Assert.Empty(w.Opened);
    }, test: false);

    [Fact]
    public void The_more_card_opens_the_list_and_a_list_that_cannot_open_says_where_they_are() => T(async (r, w) =>
    {
        w.Lent = Doors(w);
        await Up(r, w);
        var a = await r.Bus.CallAsync("toasts.more", new JsonObject());
        Assert.Equal("list", a.Result.GetProperty("act").GetString());
        Assert.Single(w.Opened);
    }, test: false);

    [Fact]
    public void A_list_that_cannot_open_is_said_in_plain_words() => T(async (r, w) =>
    {
        w.Lent = Doors(w, listFails: "the bar is not up");
        await Up(r, w);
        var a = await r.Bus.CallAsync("toasts.more", new JsonObject());
        Assert.False(a.Ok);
        Assert.Equal("Mantle could not open your notifications. They are still in the bell on the bar.", a.Error);
        Assert.Contains(r.Lines, l => l.Contains("the notification list did not open (the bar is not up)"));
    }, test: false);

    [Fact]
    public void The_window_a_click_brings_is_the_apps_own_and_not_a_minimised_one_when_there_is_another()
    {
        static TaskItem It(string? aumid, params TaskWindow[] ws) => new("k", "App", "running", null, aumid, null, null, ws);
        static TaskWindow Win(string h, bool min) => new(h, 1, "", false, min);
        var l = new TaskList(true, null, new[] { It("Other.App", Win("1", false)), It(D), It(D.ToUpperInvariant(), Win("2", true), Win("3", false)), It("Down.App", Win("4", true)) });
        Assert.Equal("3", RunningWindows.WindowOf(l, D));
        Assert.Equal("4", RunningWindows.WindowOf(l, "Down.App"));
        Assert.Null(RunningWindows.WindowOf(l, "None.App"));
        Assert.Null(RunningWindows.WindowOf(l, null));
        Assert.Null(RunningWindows.WindowOf(null, D));
    }

    // ---- the early window

    static void Hint(Rig r, string? aumid) => r.Platform.Raise("notifications.coming", aumid == null ? "{\"rev\":5}" : "{\"aumid\":\"" + aumid + "\",\"rev\":5}");

    [Fact]
    public void A_toast_on_its_way_makes_the_window_early_and_its_banner_uses_it() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        Hint(r, D);
        await Settle();
        Assert.Equal(1, Coming(r, true));
        Hint(r, D);                                                           // a second hint makes no second window
        await Settle();
        Assert.Equal(1, Coming(r, true));
        await Lists(r, w, (1, D), (2, D));
        Assert.Single(Shows(r));
        w.Clock.Advance(ToastsFeature.PrewarmMs * 2);
        await Settle();
        Assert.Equal(0, Coming(r, false));                                    // used: never taken away under its banner
        var st = await r.Bus.CallAsync("toasts.state");
        Assert.Equal(1, st.Result.GetProperty("prewarms").GetInt32());
        Assert.Equal(0, st.Result.GetProperty("prewarmsUnused").GetInt32());
    }, test: false);

    [Fact]
    public void An_early_window_no_banner_came_for_goes_after_five_seconds() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        Hint(r, null);                                                        // the helper could not say whose: still started
        await Settle();
        Assert.Equal(1, Coming(r, true));
        w.Clock.Advance(ToastsFeature.PrewarmMs - 1);
        Assert.Equal(0, Coming(r, false));
        w.Clock.Advance(1);
        Assert.Equal(1, Coming(r, false));
        var st = await r.Bus.CallAsync("toasts.state");
        Assert.Equal(1, st.Result.GetProperty("prewarmsUnused").GetInt32());
    }, test: false);

    [Fact]
    public void No_early_window_when_no_banner_of_Mantles_can_come() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        Hint(r, "Not.Covered.App");
        await Settle();
        w.Quiet = "{\"dnd\":1,\"quns\":5}";
        Hint(r, D);
        await Settle();
        w.Quiet = "{\"dnd\":0,\"quns\":5}";
        w.List = "{\"ok\":true,\"access\":\"Denied\",\"toasts\":[]}";
        r.Platform.Raise("notifications");
        await Settle();
        Hint(r, D);
        await Settle();
        await Lists(r, w, (1, D));
        r.Host.SetEnabled("toasts", false, "the test");
        await Settle();
        Hint(r, D);
        await Settle();
        Assert.Equal(0, Coming(r, true));
    }, test: false);

    [Fact]
    public void No_early_window_while_banners_are_already_up() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        await r.Bus.CallAsync("toasts.layout", new JsonObject { ["h"] = 100, ["count"] = 1 });
        Hint(r, D);
        await Settle();
        Assert.Equal(0, Coming(r, true));
    }, test: false);

    // ---- the one list

    [Fact]
    public void A_burst_is_read_once_for_the_bell_and_the_banners_together() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        int before = r.Platform.Calls.Count(c => c.Verb == "notifications" && c.ArgsJson.Contains("\"list\""));
        await Lists(r, w, (1, D), (2, D));
        Assert.Equal(before + 1, r.Platform.Calls.Count(c => c.Verb == "notifications" && c.ArgsJson.Contains("\"list\"")));
        Assert.Equal(new long[] { 1, 2 }, w.Centre!.LastList!.Toasts.Select(t => t.Id));
        Assert.Single(Shows(r));
        // the same list again (a removal, a re-read): nothing shown twice
        await Lists(r, w, (2, D));
        await Lists(r, w, (2, D));
        Assert.Single(Shows(r));
    }, test: false);

    [Fact]
    public void Without_a_notification_list_the_piece_says_so_and_takes_nothing() => T(async (r, w) =>
    {
        w.NoList = true;
        await Up(r, w);
        w.Clock.Advance(ToastsFeature.NoListMs);
        await Settle();
        Assert.False(r.Hub.Piece("toasts").Ok);
        Assert.Contains(ToastsFeature.NoList, r.Hub.Piece("toasts").Reason);
        Assert.Empty(w.Reg.Writes);
    }, test: false);

    // ---- the early signal, heard by everyone

    [Fact]
    public void Every_listener_hears_a_toast_coming_and_one_that_fails_is_logged()
    {
        var logs = new List<string>(); double now = 1000;
        var s = new NotificationSignal(() => now, logs.Add);
        int heard = 0;
        s.OnComing(_ => throw new InvalidOperationException("no"));
        using (s.OnComing(t => { heard++; Assert.Equal("Some.App", t.Aumid); }))
            s.Heard(JsonDocument.Parse("{\"aumid\":\"Some.App\",\"rev\":7}").RootElement);
        s.Heard(JsonDocument.Parse("{\"aumid\":\"Some.App\"}").RootElement);
        Assert.Equal(1, heard);
        Assert.Equal(2, logs.Count(l => l.Contains("an early-signal listener failed")));
        Assert.DoesNotContain(logs, l => l.Contains("Some.App"));
    }

    [Fact]
    public void A_new_toast_with_no_early_signal_is_counted_and_said()
    {
        var logs = new List<string>(); double now = 100_000;
        var s = new NotificationSignal(() => now, logs.Add);
        s.Learn(JsonDocument.Parse("{\"ok\":true,\"coming\":true,\"changes\":\"event\"}").RootElement);
        NotificationList L(params long[] ids) => new(true, true, "Allowed", null, ids.Select(i => IncomingToast.FromJson(JsonDocument.Parse($"{{\"id\":{i}}}").RootElement)!).ToList());
        s.Check(L(1));                                                        // the first list is only remembered
        s.ListChanged(); s.Check(L(1, 2));
        Assert.Equal(1, s.Missed);
        s.Heard(JsonDocument.Parse("{}").RootElement); now += 200;
        s.ListChanged(); s.Check(L(1, 2, 3));
        Assert.Equal(1, s.Missed);                                            // announced in time
        now += NotificationSignal.FreshMs * 2;
        s.Check(L(1, 2, 3, 4));                                               // a poll's find is not a miss
        Assert.Equal(1, s.Missed);
        Assert.Contains("1 arrived without it", s.Words());
    }

    [Fact]
    public void The_status_says_how_new_notifications_reach_Mantle()
    {
        string? Why(WatchState w) => ToastsStatus.Of(true, null, null, true, null, w, 0, _ => "12:00").Why;
        Assert.Equal("Windows tells Mantle about each new notification", Why(new WatchState(true, Coming: true, Changes: "event")));
        Assert.StartsWith("checking every 0.1 s, because Windows won't send change events", Why(new WatchState(true, Coming: true, Changes: "poll", PollMs: 100)));
        Assert.Contains("older build that sends no early signal", Why(new WatchState(true, Coming: false, Why: "this helper is older than the early signal")));
        Assert.Contains("2 new notifications came without the early signal and showed late", Why(new WatchState(true, Coming: true, Changes: "event", Missed: 2)));
        Assert.StartsWith("checking every 10 s, because", Why(new WatchState(false, "The watch threw")));
        Assert.Contains("each check reads the whole list, because the quick check missed a change",
            Why(new WatchState(true, Coming: true, Changes: "poll", PollMs: 100, Looks: "full signature", LooksWhy: "the header did not move")));
    }
}
