using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Desktop;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Desktop;

/// <summary>DESK-104..123: the desktop menu's feature against the made-up helper: what it arms, what it passes on, what a
/// game changes, and what each failure says. No hook, no window.</summary>
public class DeskMenuFeatureTests
{
    static Rig Load(ManualTime time, bool test = false)
    {
        var r = new Rig(time, test);
        r.Platform.Start();
        r.Platform.Answer("deskmenu.arm", "{\"ok\":true}");
        r.Platform.Answer("deskmenu.ack", "{\"ok\":true}");
        r.Platform.Answer("deskmenu.nack", "{\"ok\":true}");
        var a = typeof(DeskMenuFeature).GetCustomAttribute<FeatureAttribute>()!;
        r.Host.Load(new[] { FeatureDescriptor.Of(a, () => new DeskMenuFeature(time)) });
        return r;
    }

    static List<string> Arms(Rig r) => r.Platform.Calls.Where(c => c.Verb == "deskmenu.arm").Select(c => c.ArgsJson.Contains("true") ? "on" : "off").ToList();
    static IEnumerable<T> Told<T>(Rig r, string name) => r.Events.Published.Where(p => p.Name == name).Select(p => (T)p.Payload!);

    [Fact]
    public void Switched_off_gives_Windows_menu_back_says_so_and_on_arms_it_again() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time);
        await r.Host.Installed;
        await Task.Yield();
        r.Host.SetEnabled("deskmenu", false, "the tray");
        await Task.Yield();
        await Task.Yield();
        Assert.Equal(new[] { "on", "off" }, Arms(r));
        Assert.Equal("switched off: a right-click on the desktop gives Windows' menu", r.Hub.Piece("deskmenu").Reason);
        r.Host.SetEnabled("deskmenu", true, "the tray");
        await Task.Yield();
        await Task.Yield();
        Assert.Equal(new[] { "on", "off", "on" }, Arms(r));
        Assert.True(r.Hub.Piece("deskmenu").Ok);
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void The_hook_is_off_while_a_game_runs_and_armed_again_after_it() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time);
        await r.Host.Installed;
        await Task.Yield();
        Assert.Equal(new[] { "on" }, Arms(r));

        await r.Host.RestAllAsync("a game runs");
        Assert.Equal(new[] { "on", "off" }, Arms(r));                     // no mouse hook under a game
        Assert.Contains(Told<DeskMenuHide>(r, "deskmenu.hide"), h => h.Why.Length > 0);   // an open menu goes away with it

        await r.Host.WakeAllAsync("the game ended");
        await Task.Yield();
        await Task.Yield();
        Assert.Equal(new[] { "on", "off", "on" }, Arms(r));
        Assert.True(r.Hub.Piece("deskmenu").Ok);
        await r.Host.StopAllAsync("the test ended");
    });

    /// A real live start: the features are installed about 1.5 s before the helper is ready.
    static Rig LoadBeforeTheHelper(ManualTime time)
    {
        var r = new Rig(time, test: false);
        r.Platform.Answer("deskmenu.arm", "{\"ok\":true}");
        var a = typeof(DeskMenuFeature).GetCustomAttribute<FeatureAttribute>()!;
        r.Host.Load(new[] { FeatureDescriptor.Of(a, () => new DeskMenuFeature(time)) });
        return r;
    }

    static async Task Settle() { for (int i = 0; i < 4; i++) await Task.Yield(); }

    const string OffWords = "switched off: a right-click on the desktop gives Windows' menu";
    const string NoHelperWords = "a right-click on the desktop gives Windows' menu until Mantle's helper runs";

    [Fact]
    public void A_helper_that_is_ready_after_the_features_is_asked_then_and_nothing_is_called_broken_before_it() => HostLoop.Run(async (_, time) =>
    {
        var r = LoadBeforeTheHelper(time);
        await r.Host.Installed;
        await Settle();
        Assert.Empty(Arms(r));                                              // not asked of a helper that cannot hear it
        Assert.True(r.Hub.Piece("deskmenu").Ok, r.Hub.Piece("deskmenu").Reason);   // only still starting: no fault row

        r.Platform.Start();
        await Settle();
        Assert.Equal(new[] { "on" }, Arms(r));
        Assert.True(r.Hub.Piece("deskmenu").Ok, r.Hub.Piece("deskmenu").Reason);
        Assert.True(r.Logged("the desktop right-click hook is armed (the helper is ready)"));

        await r.Host.StopAllAsync("the test ended");
        Assert.Equal(new[] { "on", "off" }, Arms(r));
    });

    [Fact]
    public void A_helper_that_starts_again_is_asked_again_and_its_absence_is_said() => HostLoop.Run(async (_, time) =>
    {
        var r = LoadBeforeTheHelper(time);
        await r.Host.Installed;
        r.Platform.Start();
        await Settle();
        r.Platform.SetStatus(PlatformState.Down, "the helper ended");
        await Settle();
        Assert.False(r.Hub.Piece("deskmenu").Ok);
        Assert.Equal(NoHelperWords, r.Hub.Piece("deskmenu").Reason);
        Assert.Equal(new[] { "on" }, Arms(r));

        r.Platform.Start();
        await Settle();
        Assert.Equal(new[] { "on", "on" }, Arms(r));
        Assert.True(r.Hub.Piece("deskmenu").Ok, r.Hub.Piece("deskmenu").Reason);

        // one that ends while Mantle does: nothing is held any more, so nothing is asked back
        r.Platform.SetStatus(PlatformState.Down, "the helper ended");
        await r.Host.StopAllAsync("the test ended");
        Assert.Equal(new[] { "on", "on" }, Arms(r));
    });

    [Fact]
    public void Switched_off_before_the_helper_is_ready_it_stays_off_through_every_start_of_it() => HostLoop.Run(async (_, time) =>
    {
        var r = LoadBeforeTheHelper(time);
        await r.Host.Installed;
        r.Host.SetEnabled("deskmenu", false, "the tray");
        await Settle();
        r.Platform.Start();
        await Settle();
        r.Platform.SetStatus(PlatformState.Down, "the helper ended");
        await Settle();
        Assert.Equal(OffWords, r.Hub.Piece("deskmenu").Reason);             // off is not "until the helper runs"
        r.Platform.Start();
        await Settle();
        Assert.DoesNotContain("on", Arms(r));
        Assert.Equal(OffWords, r.Hub.Piece("deskmenu").Reason);

        r.Host.SetEnabled("deskmenu", true, "the tray");
        await Settle();
        Assert.Equal(new[] { "on" }, Arms(r));
        Assert.True(r.Hub.Piece("deskmenu").Ok);
        await r.Host.StopAllAsync("the test ended");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_arm_still_on_its_way_ends_off_when_it_is_switched_off_or_stopped(bool stop) => HostLoop.Run(async (_, time) =>
    {
        var r = LoadBeforeTheHelper(time);
        await r.Host.Installed;
        var release = r.Platform.Hold("deskmenu.arm");
        r.Platform.Start();
        await Settle();
        Assert.Equal(new[] { "on" }, Arms(r));
        r.Host.SetEnabled("deskmenu", true, "the tray");                    // on again: not asked twice at once
        await Settle();
        Assert.Equal(new[] { "on" }, Arms(r));

        var ended = Task.CompletedTask;
        if (stop) ended = r.Host.StopAllAsync("the test ended");
        else r.Host.SetEnabled("deskmenu", false, "the tray");
        await Settle();
        Assert.Equal(new[] { "on", "off" }, Arms(r));                       // the helper answers in order: the last word is off
        release();
        await Settle();
        await ended;
        Assert.Equal(new[] { "on", "off" }, Arms(r));
        if (stop) return;
        Assert.Equal(OffWords, r.Hub.Piece("deskmenu").Reason);             // the late "armed" does not write over it
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void A_new_helper_during_the_wait_after_a_stand_down_is_asked_once() => HostLoop.Run(async (_, time) =>
    {
        var r = LoadBeforeTheHelper(time);
        await r.Host.Installed;
        r.Platform.Start();
        await Settle();
        r.Platform.Raise("deskmenu", "{\"op\":\"fallback\",\"why\":\"Mantle did not answer within 1000 ms\",\"replayed\":true,\"standDown\":true,\"standWhy\":\"two misses in a row\"}");
        await Settle();
        r.Platform.SetStatus(PlatformState.Down, "the helper ended");
        r.Platform.Start();
        await Settle();
        Assert.Equal(new[] { "on", "on" }, Arms(r));
        time.AdvanceMs(60_000);
        await Settle();
        Assert.Equal(new[] { "on", "on" }, Arms(r));                        // the old wait asks nothing of the new helper
        Assert.True(r.Hub.Piece("deskmenu").Ok);
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void A_right_click_on_the_empty_desktop_opens_the_menu_at_its_point_and_the_answer_goes_back_to_the_helper() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time);
        await r.Host.Installed;
        await Task.Yield();
        r.Platform.Raise("deskmenu", "{\"op\":\"open\",\"seq\":7,\"x\":640,\"y\":-20,\"test\":false}");
        r.Platform.Raise("deskmenu", "{\"op\":\"open\",\"seq\":8,\"x\":50,\"y\":60,\"test\":false}");
        r.Platform.Raise("deskmenu", "{\"op\":\"down\",\"seq\":9,\"x\":1,\"y\":1}");   // the press alone opens nothing
        await Task.Yield();
        Assert.Equal(new[] { new DeskMenuShow(7, 640, -20, false), new DeskMenuShow(8, 50, 60, false) }, Told<DeskMenuShow>(r, "deskmenu.show").ToArray());

        Assert.True((await r.Bus.CallAsync("deskmenu.ack", new JsonObject { ["seq"] = 8 })).Ok);
        Assert.Contains(r.Platform.Calls, c => c.Verb == "deskmenu.ack" && c.ArgsJson.Contains("8"));
        Assert.True((await r.Bus.CallAsync("deskmenu.nack", new JsonObject { ["seq"] = 9, ["why"] = "it did not draw" })).Ok);
        Assert.Contains(r.Platform.Calls, c => c.Verb == "deskmenu.nack" && c.ArgsJson.Contains("it did not draw"));
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void A_helper_that_cannot_watch_the_click_is_said_and_Windows_menu_stays() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time, test: false);
        r.Platform.Start();
        r.Platform.Handle("deskmenu.arm", _ => PlatformReply.Fail(PlatformOutcome.Refused, "Windows refused the hook"));
        var a = typeof(DeskMenuFeature).GetCustomAttribute<FeatureAttribute>()!;
        r.Host.Load(new[] { FeatureDescriptor.Of(a, () => new DeskMenuFeature(time)) });
        await r.Host.Installed;
        await Task.Yield();
        var p = r.Hub.Piece("deskmenu");
        Assert.False(p.Ok);
        Assert.Contains("a right-click on the desktop gives Windows' menu: the helper could not watch it", p.Reason);
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void The_widgets_switch_is_kept_told_and_read_back() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time);
        await r.Host.Installed;
        await Task.Yield();
        var set = await r.Bus.CallAsync("deskmenu.setWidgets", new JsonObject { ["on"] = false });
        Assert.True(set.Ok);
        Assert.Equal(new[] { new DeskWidgets(false) }, Told<DeskWidgets>(r, "deskmenu.widgets").ToArray());
        Assert.Contains("\"on\":false", (await r.Bus.CallAsync("deskmenu.widgets")).Result.GetRawText());
        DeskWidgets? late = null;
        using (r.Events.Subscribe<DeskWidgets>("deskmenu.widgets", w => late = w)) { }
        Assert.Equal(new DeskWidgets(false), late);      // a desktop layer made later starts with the kept choice

        foreach (var store in r.Stores.All.Values) store.FailWrites = "the disk is full";
        var no = (await r.Bus.CallAsync("deskmenu.setWidgets", new JsonObject { ["on"] = true })).Result.GetRawText();
        Assert.Contains("the setting could not be saved (the disk is full)", no);
        Assert.Single(Told<DeskWidgets>(r, "deskmenu.widgets"));   // the widgets stay as they were
        await r.Host.StopAllAsync("the test ended");
    });

    const string FirstAnswer = "Mission Control answered for the first time on this PC: its card shows from now on";

    [Fact]
    public void The_first_answer_of_Mission_Control_is_kept_told_and_written_once() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time);
        await r.Host.Installed;
        await Task.Yield();
        DeskMcSeen? late = null;
        using (r.Events.Subscribe<DeskMcSeen>("deskmenu.mcseen", m => late = m)) { }
        Assert.Equal(new DeskMcSeen(false), late);   // nothing has answered here yet

        int before = r.Stores.All.Values.Sum(s => s.Writes);
        Assert.Contains("\"ok\":true", (await r.Bus.CallAsync("deskmenu.mcSeen")).Result.GetRawText());
        Assert.Contains("\"ok\":true", (await r.Bus.CallAsync("deskmenu.mcSeen")).Result.GetRawText());
        Assert.Equal(before + 1, r.Stores.All.Values.Sum(s => s.Writes));
        Assert.Equal(new[] { new DeskMcSeen(true) }, Told<DeskMcSeen>(r, "deskmenu.mcseen").ToArray());
        Assert.Single(r.Lines, l => l.Contains(FirstAnswer));
        await r.Host.StopAllAsync("the test ended");

        // the next Mantle, on the same settings: known at once, nothing said or written again
        var n = new Rig(time, test: true);
        foreach (var kv in r.Stores.All) n.Stores.All[kv.Key] = kv.Value;
        var a = typeof(DeskMenuFeature).GetCustomAttribute<FeatureAttribute>()!;
        n.Host.Load(new[] { FeatureDescriptor.Of(a, () => new DeskMenuFeature(time)) });
        await n.Host.Installed;
        using (n.Events.Subscribe<DeskMcSeen>("deskmenu.mcseen", m => late = m)) { }
        Assert.Equal(new DeskMcSeen(true), late);
        await n.Bus.CallAsync("deskmenu.mcSeen");
        Assert.Equal(before + 1, n.Stores.All.Values.Sum(s => s.Writes));
        Assert.False(n.Logged(FirstAnswer));
        await n.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void A_first_answer_that_cannot_be_saved_says_so_and_the_card_still_shows() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time);
        await r.Host.Installed;
        await Task.Yield();
        foreach (var store in r.Stores.All.Values) store.FailWrites = "the disk is full";
        var no = (await r.Bus.CallAsync("deskmenu.mcSeen")).Result.GetRawText();
        Assert.Contains("\"ok\":false", no);
        Assert.Contains("could not be saved (the disk is full)", no);
        Assert.True(r.Logged("could not be saved (the disk is full): its card shows until Mantle closes"));
        Assert.Equal(new[] { new DeskMcSeen(true) }, Told<DeskMcSeen>(r, "deskmenu.mcseen").ToArray());
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void A_test_run_never_arms_the_hook_and_never_answers_the_helper() => HostLoop.Run(async (_, time) =>
    {
        var r = Load(time, test: true);
        await r.Host.Installed;
        await Task.Yield();
        Assert.True((await r.Bus.CallAsync("deskmenu.ack", new JsonObject { ["seq"] = 1 })).Ok);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb.StartsWith("deskmenu."));
        Assert.True(r.Logged("dry run (--test): would arm the desktop right-click hook"));
        await r.Host.StopAllAsync("the test ended");
    });

    [Fact]
    public void Each_open_leaves_one_line_with_its_times_and_a_slow_one_says_so()
    {
        Assert.Equal("menu on screen after 18 ms, drawn after 31 ms", DeskMenu.OpenedLine(17.6, 31.2));
        Assert.Equal("menu on screen after 18 ms, drawn after 74 ms (over the 50 ms budget)", DeskMenu.OpenedLine(17.6, 74));
    }
}
