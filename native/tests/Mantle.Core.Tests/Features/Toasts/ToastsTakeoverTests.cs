using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Platform;
using Xunit;
using static Mantle.Core.Tests.Features.Toasts.ToastsFeatureTests;

namespace Mantle.Core.Tests.Features.Toasts;

// Whose banner shows and when Windows' own ones go or come back: a brand-new app, a game, the switch, access, a failed
// take. Every registry and record here is a fake.
public class ToastsTakeoverTests
{
    const string D = ToastFixtures.D;

    static async Task Up(Rig r, World w, params (long, string)[] first)
    {
        ToastsFeatureTests.Sidecar(r, w);
        r.Host.Load(new[] { Desc(w) });
        await r.Host.Installed;
        w.List = ListOf(first);
        r.Platform.Start();
        await Settle();
    }

    static async Task Lists(Rig r, World w, params (long, string)[] now)
    {
        w.List = ListOf(now);
        r.Platform.Raise("notifications");
        await Settle();
    }

    static async Task<JsonElement> State(Rig r) => (await r.Bus.CallAsync("toasts.state")).Result;

    [Fact]
    public void A_brand_new_apps_first_toast_is_Windows_own_and_every_later_one_is_Mantles() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        int passes = 0;
        w.Reg.OnWrite = _ => passes++;
        w.Reg.Add("New.App.One", null).Add("New.App.Two", null);              // Windows makes the key on the first toast
        await Lists(r, w, (1, D), (2, "New.App.One"));
        await Lists(r, w, (1, D), (2, "New.App.One"), (3, "New.App.Two"));
        Assert.Empty(Shows(r));                                             // Windows showed those two itself
        w.Clock.Advance(ToastsFeature.ApplyDebounceMs - 1);
        await Settle();
        Assert.Equal(0, passes);
        w.Clock.Advance(1);
        await Settle();
        Assert.Equal(1, passes);                                            // a burst of new apps is one pass
        Assert.Equal(0, w.Reg.Apps["New.App.One"].Banner);
        Assert.Equal(0, w.Reg.Apps["New.App.Two"].Banner);
        await Lists(r, w, (1, D), (2, "New.App.One"), (3, "New.App.Two"), (4, "New.App.One"));
        Assert.Equal(4, Assert.Single(Assert.Single(Shows(r)).Banners).Id);
    }, test: false);

    [Fact]
    public void When_Windows_cannot_say_whether_it_is_quiet_the_banner_shows_and_the_log_says_so() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        r.Platform.Handle("toasts.quiet", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the check broke"));
        await Lists(r, w, (1, D), (2, D));
        Assert.Equal(2, Assert.Single(Assert.Single(Shows(r)).Banners).Id);
        Assert.Contains(r.Lines, l => l.Contains("quiet check failed") && l.Contains("the check broke"));
    }, test: false);

    [Fact]
    public void The_quiet_reason_is_logged_once_and_told_to_Settings() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        w.Quiet = "{\"dnd\":1,\"quns\":5}";
        await Lists(r, w, (1, D), (2, D));
        await Lists(r, w, (1, D), (2, D), (3, D));
        Assert.Empty(Shows(r));
        Assert.Single(r.Lines, l => l.Contains("no banner while Do not disturb is on"));
        Assert.Equal("Do not disturb is on", (await State(r)).GetProperty("quiet").GetString());
    }, test: false);

    [Fact]
    public void Switched_on_again_the_list_is_remembered_anew_and_every_app_is_offered_again() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        w.Reg.Apps[ToastFixtures.H].Banner = 1;                                           // never set before, so this 1 is the user's own
        w.Reg.Add("New.App.One", null);
        await Lists(r, w, (1, D), (2, "New.App.One"));
        w.Clock.Advance(ToastsFeature.ApplyDebounceMs);
        await Settle();
        Assert.Equal(1, w.Reg.Apps[ToastFixtures.H].Banner);                                // so the app is let go
        Assert.Equal(1, (await State(r)).GetProperty("released").GetInt32());

        r.Host.SetEnabled("toasts", false, "the test");
        await Settle();
        Assert.NotEqual(0, w.Reg.Apps["New.App.One"].Banner);
        await Lists(r, w, (1, D), (2, "New.App.One"), (3, D));
        Assert.Empty(Shows(r));                                             // off: nothing of Mantle's

        r.Host.SetEnabled("toasts", true, "the test");
        await Settle();
        w.Clock.Advance(ToastsFeature.ApplyDebounceMs);
        await Settle();
        Assert.Equal(0, w.Reg.Apps[ToastFixtures.H].Banner);
        Assert.Equal(0, (await State(r)).GetProperty("released").GetInt32());
        Assert.Empty(Shows(r));                                             // what came while it was off is not shown late
        await Lists(r, w, (1, D), (2, "New.App.One"), (3, D), (4, D));
        Assert.Equal(4, Assert.Single(Assert.Single(Shows(r)).Banners).Id);
    }, test: false);

    [Fact]
    public void A_game_rest_closes_the_banners_keeps_Windows_ones_off_and_waking_shows_only_what_is_new() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        await Lists(r, w, (1, D), (2, D));
        Assert.Single(Shows(r));
        await r.Host.RestAllAsync("a game runs");
        await Settle();
        Assert.Empty(((ToastsIds)r.Events.Published.Last(p => p.Name == "toasts.ids").Payload!).Ids);
        Assert.Equal(0, w.Reg.Apps[D].Banner);
        Assert.DoesNotContain(w.Reg.Writes, x => x.Aumid == D && x.Value != 0);
        await Lists(r, w, (1, D), (2, D), (3, D));                              // it waits in the list
        Assert.Single(Shows(r));
        await r.Host.WakeAllAsync("the game ended");
        await Settle();
        Assert.Single(Shows(r));
        Assert.Equal(0, w.Reg.Apps[D].Banner);
        await Lists(r, w, (1, D), (2, D), (3, D), (4, D));
        Assert.Equal(4, Assert.Single(Shows(r).Last().Banners).Id);
        await r.Host.StopAllAsync("the test is over");
        await Settle();
        Assert.Equal(1, w.Reg.Apps[D].Banner);                                // and the original still comes back
    }, test: false);

    [Fact]
    public void A_list_that_cannot_be_read_and_an_app_that_would_not_let_go_are_both_said_in_health() => T(async (r, w) =>
    {
        w.List = "{\"ok\":false,\"available\":false,\"access\":\"unknown\",\"reason\":\"the list broke\",\"toasts\":[]}";
        ToastsFeatureTests.Sidecar(r, w);
        r.Host.Load(new[] { Desc(w) });
        await r.Host.Installed;
        r.Platform.Start();
        await Settle();
        Assert.Equal((false, ToastsFeature.NotRead), (r.Hub.Piece("toasts").Ok, r.Hub.Piece("toasts").Reason));
        Assert.Empty(w.Reg.Writes);
        w.Reg.FailFor.Add(D);
        await Lists(r, w, (1, D));
        Assert.False(r.Hub.Piece("toasts").Ok);
        Assert.StartsWith("Windows' own pop-ups could not be turned off for every app: ", r.Hub.Piece("toasts").Reason);
    }, test: false);

    [Fact]
    public void Mantles_own_banner_needs_neither_the_switch_nor_notification_access_and_the_state_counts_it() => T(async (r, w) =>
    {
        ToastsFeatureTests.Sidecar(r, w);
        r.Host.Load(new[] { Desc(w) });
        await r.Host.Installed;
        w.List = "{\"ok\":true,\"access\":\"Denied\",\"toasts\":[]}";
        r.Platform.Start();
        await Settle();
        r.Host.SetEnabled("toasts", false, "the test");
        await Settle();
        w.Quiet = "{\"dnd\":0,\"quns\":3}";                                     // a full-screen game
        long id = w.Own.Post("k", new OwnBannerPost("A title", "Some words."));
        await Settle();
        Assert.Empty(Shows(r));
        var own = (await State(r)).GetProperty("own");
        Assert.Equal((1, 0), (own.GetProperty("posted").GetInt32(), own.GetProperty("onPage").GetInt32()));
        Assert.False(string.IsNullOrEmpty(own.GetProperty("heldWhy").GetString()));
        w.Own.Post("k", new OwnBannerPost("A newer title", "Some words."));      // a post while held waits for the retry
        await Settle();
        Assert.Empty(Shows(r));
        w.Quiet = "{\"dnd\":0,\"quns\":5}";
        w.Clock.Advance(ToastsFeature.OwnRetryMs);
        await Settle();
        var card = Assert.Single(Assert.Single(Shows(r)).Banners);
        Assert.Equal((id, "A newer title"), (card.Id, card.Title));
        own = (await State(r)).GetProperty("own");
        Assert.Equal((1, JsonValueKind.Null), (own.GetProperty("onPage").GetInt32(), own.GetProperty("heldWhy").ValueKind));
        await Lists(r, w);                                                  // a list read leaves it standing
        Assert.Contains(id, ((ToastsIds)r.Events.Published.Last(p => p.Name == "toasts.ids").Payload!).Ids);
    }, test: false);

    [Fact]
    public void No_banner_action_ever_takes_a_toast_out_of_the_list() => T(async (r, w) =>
    {
        await Up(r, w, (1, D));
        await Lists(r, w, (1, D), (2, D));
        await r.Bus.CallAsync("toasts.click", new System.Text.Json.Nodes.JsonObject { ["id"] = 2 });
        await r.Bus.CallAsync("toasts.more");
        await r.Host.StopAllAsync("the test is over");
        await Settle();
        var ops = r.Platform.Calls.Where(c => c.Verb == "notifications").Select(c => JsonDocument.Parse(c.ArgsJson).RootElement.GetProperty("op").GetString()).Distinct().ToArray();
        Assert.Contains("list", ops);
        Assert.All(ops, o => Assert.Contains(o, new[] { "list", "watch", "open" }));
    }, test: false);

    [Fact]
    public void While_the_helper_is_down_the_status_says_whether_Windows_banners_are_back()
    {
        ToastsStatusLine Of(SafetyRun? last, bool running = false, bool starting = false) =>
            ToastsStatus.Of(true, null, null, false, new SafetyState(new SafetyDown("x", 100, starting), last == null && !running, running, last, BannerSafety.GraceMs), null, 200, _ => "12:00");
        SafetyRun Ran(bool ok, string? why = null, bool nothing = false) => new(150, "script", ok, 1, 0, why, nothing);
        Assert.Equal(("windows", "Mantle's notification helper stopped; restored at 12:00"), (Of(Ran(true)).Mode, Of(Ran(true)).Why));
        Assert.Equal("Mantle's notification helper stopped; Windows shows its own pop-ups", Of(Ran(true, nothing: true)).Why);
        Assert.Equal(("none", "Mantle's notification helper stopped at 12:00; Windows' own pop-ups are being put back now"), (Of(null, running: true).Mode, Of(null, running: true).Why));
        Assert.Equal(("none", "Mantle's notification helper stopped and Windows' pop-ups could not be put back: access denied"), (Of(Ran(false, "Access denied.")).Mode, Of(Ran(false, "Access denied.")).Why));
        Assert.StartsWith("Mantle's notification helper has not started yet (since 12:00)", Of(null, starting: true).Why);
        Assert.All(new[] { Of(null), Of(Ran(true)), Of(null, running: true), Of(Ran(false)) }, s => Assert.Equal("warn", s.Tone));
        Assert.Equal(("Banners: Windows' own", "Mantle's style is off"), (ToastsStatus.Of(false, null, null, true, null, null, 0, _ => "").Line, ToastsStatus.Of(false, null, null, true, null, null, 0, _ => "").Why));
        var blocked = ToastsStatus.Of(true, ToastsFeature.NoAccess, null, true, null, null, 0, _ => "");
        Assert.Equal(("windows", "warn"), (blocked.Mode, blocked.Tone));
    }
}
