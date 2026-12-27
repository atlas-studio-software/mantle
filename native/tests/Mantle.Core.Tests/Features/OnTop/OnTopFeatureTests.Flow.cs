using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.OnTop;

// The feature's own flow on the host's test rig: the menu's command and its refusals, one closed or reused window, the
// saved pins, and every way out (quit, tray off, a game, a crash, a fault). Windows is made up; no real window is touched.
public partial class OnTopFeatureTests
{
    static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
    static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static int Sets(Rig r) => r.Platform.Calls.Count(c => c.Verb == "ontop.set");

    static async Task<JsonElement> Menu(Rig r, string argsJson)
    {
        var a = await r.Bus.CallAsync("ontop.set", (JsonObject)JsonNode.Parse(argsJson)!);
        Assert.True(a.Ok, a.Error);
        return a.Result;
    }

    static async Task<JsonElement> State(Rig r) => (await r.Bus.CallAsync("ontop.state")).Result;

    static async Task Installed(Rig r) { r.Host.Load(new[] { D() }); await r.Host.Installed; }

    /// The next facts Windows gives for any window named by its handle.
    static void Info(Rig r, string json) => r.Platform.Answer("ontop.info", json);

    [Fact]
    public void The_menu_pins_with_the_bars_name_says_when_nothing_changes_and_stops_again() => T(async r =>
    {
        var top = Windows(r); await Installed(r);
        string longName = new('N', 60);
        var on = await Menu(r, "{\"hwnd\":\"88\",\"on\":true,\"pid\":5,\"name\":\"" + longName + "\"}");
        Assert.Equal("pinned", Str(on, "did"));
        Assert.Equal("Kept on top: " + longName[..48], Str(on, "text"));   // the bar's name wins over the exe's "Notes", cut to 48
        Assert.Contains("88", top);
        Assert.Equal(1, Sets(r));
        var again = await Menu(r, "{\"hwnd\":\"88\",\"on\":true,\"pid\":5}");
        Assert.Equal(longName[..48] + " is already kept on top", Str(again, "text"));
        Assert.Equal(1, Sets(r));
        var off = await Menu(r, "{\"hwnd\":\"88\",\"on\":false,\"pid\":5}");
        Assert.Equal("No longer on top: " + longName[..48], Str(off, "text"));
        Assert.DoesNotContain("88", top);
        var none = await Menu(r, "{\"hwnd\":\"88\",\"on\":false,\"pid\":5,\"name\":\"Notes\"}");
        Assert.Equal("Notes is not kept on top", Str(none, "text"));
        Assert.Equal(2, Sets(r));
        var nameless = await Menu(r, "{\"on\":true}");
        Assert.Equal("Nothing to keep on top", Str(nameless, "text"));
        Assert.Equal("no window was named, so nothing changed", Str(nameless, "reason"));
        Assert.Equal(2, Sets(r));
        Assert.Equal(5, Toasts(r).Length);   // every answer is also the pop-up
        Assert.DoesNotContain(r.Lines, l => l.Contains("NNNN", StringComparison.Ordinal) || l.Contains("Notes", StringComparison.Ordinal));
    }, test: false);

    [Fact]
    public void A_menu_pid_must_be_the_windows_or_its_store_apps_own_and_no_pid_is_not_checked() => T(async r =>
    {
        Windows(r); await Installed(r);
        Info(r, "{\"hwnd\":\"90\",\"pid\":7,\"appPid\":70,\"name\":\"Sums\",\"topmost\":false}");
        var no = await Menu(r, "{\"hwnd\":\"90\",\"on\":true,\"pid\":5,\"name\":\"Sums\"}");
        Assert.Equal("That window has closed", Str(no, "text"));
        Assert.Equal("its handle now belongs to another program", Str(no, "reason"));
        Assert.Equal("That window has closed", Str(Toasts(r).Last(), "text"));
        Assert.Equal(0, Sets(r));
        Assert.Equal("pinned", Str(await Menu(r, "{\"hwnd\":\"90\",\"on\":true,\"pid\":70}"), "did"));   // the Store app's own pid
        Assert.Equal("unpinned", Str(await Menu(r, "{\"hwnd\":\"90\",\"on\":false,\"pid\":7}"), "did"));   // its frame host's pid
        Assert.Equal("pinned", Str(await Menu(r, "{\"hwnd\":\"90\",\"on\":true}"), "did"));
    }, test: false);

    [Fact]
    public void A_window_on_top_by_its_own_choice_is_left_alone_by_the_chord_the_menu_and_quit() => T(async r =>
    {
        var top = Windows(r); top.Add("77");
        await Installed(r);
        r.Host.RouteChord(OnTopFeature.Chord, "hook");
        await Settle(r, () => Toasts(r).Length >= 1);
        Assert.Equal("Notes is already on top", Str(Toasts(r).Last(), "text"));
        Assert.Equal("it keeps itself on top (its own setting), so Mantle leaves it exactly as it is", Str(Toasts(r).Last(), "reason"));
        var off = await Menu(r, "{\"hwnd\":\"77\",\"on\":false,\"pid\":5}");
        Assert.Equal("Notes keeps itself on top", Str(off, "text"));
        Assert.Equal("Mantle did not put it there, so Mantle does not take it away", Str(off, "reason"));
        await r.Host.StopAllAsync("Mantle is quitting");
        Assert.Contains("77", top);
        Assert.Equal(0, Sets(r));
    }, test: false);

    [Fact]
    public void A_window_that_put_itself_on_top_just_now_is_not_recorded_as_Mantles() => T(async r =>
    {
        Windows(r); await Installed(r);
        r.Platform.Answer("ontop.set", "{\"hwnd\":\"77\",\"was\":true,\"topmost\":true,\"changed\":false,\"tries\":1}");
        var a = await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        Assert.Equal("Notes is already on top", Str(a, "text"));
        Assert.Equal("it put itself on top just now, so Mantle leaves it as it is", Str(a, "reason"));
        Assert.Equal(0, (await State(r)).GetProperty("pinned").GetArrayLength());
        await r.Host.StopAllAsync("Mantle is quitting");
        Assert.Equal(1, Sets(r));
    }, test: false);

    [Fact]
    public void Nothing_in_front_and_a_refused_or_failed_change_say_why_and_a_failed_stop_stays_recorded() => T(async r =>
    {
        Windows(r); await Installed(r);
        const string locked = "nothing is in front right now (the lock screen, or a switch in flight)";
        r.Platform.Handle("ontop.front", _ => PlatformReply.Success(J("{\"hwnd\":\"0\",\"refuse\":\"" + locked + "\"}")));
        r.Host.RouteChord(OnTopFeature.Chord, "hook");
        await Settle(r, () => Toasts(r).Length >= 1);
        Assert.Equal("Nothing to keep on top", Str(Toasts(r).Last(), "text"));
        Assert.Equal(locked, Str(Toasts(r).Last(), "reason"));

        Info(r, "{\"hwnd\":\"77\",\"pid\":5,\"name\":\"Notes\",\"topmost\":false,\"refuse\":\"that is one of Mantle's own windows\"}");
        var refused = await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        Assert.Equal("Can’t keep Notes on top", Str(refused, "text"));
        Assert.Equal("that is one of Mantle's own windows", Str(refused, "reason"));
        Assert.Equal("warn", Str(refused, "tone"));
        Assert.Equal(0, Sets(r));

        Info(r, "{\"hwnd\":\"77\",\"pid\":5,\"name\":\"Notes\",\"topmost\":false}");
        const string still = "Windows accepted the change, but Notes is still not on top after 3 tries (the app may put its own z-order back)";
        r.Platform.Handle("ontop.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, still));
        var failed = await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        Assert.Equal("Couldn’t keep Notes on top", Str(failed, "text"));
        Assert.Equal(still, Str(failed, "reason"));

        r.Platform.Answer("ontop.set", "{\"hwnd\":\"77\",\"changed\":true,\"tries\":2}");
        await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        r.Platform.Handle("ontop.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "Windows refused to change Notes (it may be closing, or protected)"));
        var stop = await Menu(r, "{\"hwnd\":\"77\",\"on\":false,\"pid\":5}");
        Assert.Equal("Couldn’t stop keeping Notes on top", Str(stop, "text"));
        Assert.Equal(1, (await State(r)).GetProperty("pinned").GetArrayLength());   // it IS still on top, and quit tries again
        int before = Sets(r);
        await r.Host.StopAllAsync("Mantle is quitting");
        Assert.Equal(before + 1, Sets(r));
        Assert.True(r.Logged("COULD NOT put back an app window (pid 5, window 77)"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Notes", StringComparison.Ordinal));
    }, test: false);

    [Fact]
    public void A_closed_window_is_forgotten_and_the_set_waits_6_seconds_the_reads_4() => T(async r =>
    {
        Windows(r); await Installed(r);
        r.Host.RouteChord(OnTopFeature.Chord, "hook");
        await Settle(r, () => Pinned(r) == 1);
        r.Platform.Handle("ontop.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "that window has closed"));
        var off = await Menu(r, "{\"hwnd\":\"77\",\"on\":false,\"pid\":5}");
        Assert.Equal("No longer on top: Notes", Str(off, "text"));
        Assert.Equal("its window had closed", Str(off, "reason"));
        Assert.Equal(0, (await State(r)).GetProperty("pinned").GetArrayLength());
        Assert.All(r.Platform.Calls.Where(c => c.Verb == "ontop.set"), c => Assert.Equal(TimeSpan.FromSeconds(6), c.Timeout));
        Assert.Contains(r.Platform.Calls, c => c.Verb == "ontop.info");
        Assert.All(r.Platform.Calls.Where(c => c.Verb is "ontop.front" or "ontop.info" or "ontop.check"), c => Assert.Equal(TimeSpan.FromSeconds(4), c.Timeout));
    }, test: false);

    [Fact]
    public void The_state_is_pushed_replayed_and_answered_with_what_waits_and_why_the_pop_up_broke() => T(async r =>
    {
        Windows(r); await Installed(r);
        Assert.Equal("Win+Ctrl+T or right-click an app on the bar keeps its window on top", r.Host.List().Single(x => x.Name == "ontop").Reason);
        await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        var pin = LastState(r)!.Value.GetProperty("pinned")[0];
        Assert.Equal("77", Str(pin, "hwnd")); Assert.Equal("Notes", Str(pin, "name"));
        var s = await State(r);
        Assert.False(s.GetProperty("test").GetBoolean());
        Assert.Equal(0, s.GetProperty("suspended").GetInt32());
        Assert.Equal(JsonValueKind.Null, s.GetProperty("toastError").ValueKind);
        await r.Bus.CallAsync("ontop.toastBroke", new JsonObject { ["why"] = "could not be drawn (made up)" });
        Assert.Equal("could not be drawn (made up)", Str(await State(r), "toastError"));
        Assert.True(r.Logged("the pop-up could not be drawn (made up); results still go to the log"));
        Assert.Equal("unpinned", Str(await Menu(r, "{\"hwnd\":\"77\",\"on\":false,\"pid\":5}"), "did"));   // the pin itself never needs the pop-up
        await r.Bus.CallAsync("ontop.toastBroke", new JsonObject { ["why"] = "" });
        Assert.Equal(JsonValueKind.Null, (await State(r)).GetProperty("toastError").ValueKind);
    }, test: false);

    [Fact]
    public void Quit_puts_every_pin_back_takes_the_pop_up_down_and_saves_an_empty_list() => T(async r =>
    {
        var top = Windows(r); top.Add("5");   // on top by itself
        await Installed(r);
        await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        await Menu(r, "{\"hwnd\":\"78\",\"on\":true,\"pid\":5}");
        Assert.Equal(new[] { "77:5:Notes", "78:5:Notes" }, SavedPins(r));
        await r.Host.StopAllAsync("Mantle is quitting");
        Assert.Equal(new[] { "5" }, top);
        Assert.Empty(SavedPins(r));
        Assert.Contains(r.Events.Published, p => p.Name == OnTopFeature.ToastGoneEvent);
        Assert.True(r.Logged("put back 2 window(s) kept on top"));
    }, test: false);

    static string[] SavedPins(Rig r)
    {
        var text = r.Stores.All.Values.Select(s => s.TryGet("pins", out var p) ? (JsonElement?)p : null).FirstOrDefault(p => p != null);
        return text is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(p => $"{p.GetProperty("hwnd")}:{p.GetProperty("pid")}:{p.GetProperty("name")}").ToArray() : Array.Empty<string>();
    }

    [Fact]
    public void Switched_off_the_menu_says_so_and_on_again_it_pins_as_before() => T(async r =>
    {
        var top = Windows(r); await Installed(r);
        r.Host.SetEnabled("ontop", false, "the tray");
        var off = await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        Assert.Equal("Keep on top is off", Str(off, "text"));
        Assert.Equal("keep on top is switched off in the tray", Str(off, "reason"));
        Assert.Equal(0, Sets(r));
        r.Host.SetEnabled("ontop", true, "the tray");
        Assert.Equal("pinned", Str(await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}"), "did"));
        Assert.Contains("77", top);
    }, test: false);

    [Fact]
    public void A_pin_that_lands_while_the_feature_is_switched_off_comes_straight_off() => T(async r =>
    {
        var top = Windows(r); await Installed(r);
        var letGo = r.Platform.Hold("ontop.set");
        r.Host.RouteChord(OnTopFeature.Chord, "hook");
        await Settle(r, () => Sets(r) == 1);
        r.Host.SetEnabled("ontop", false, "the tray");
        letGo();
        await Settle(r, () => Sets(r) == 2);
        Assert.DoesNotContain("77", top);
        Assert.True(r.Logged("it was switched off meanwhile"));
    }, test: false);

    [Fact]
    public void A_game_takes_every_pin_off_and_the_wake_puts_back_only_the_same_windows() => T(async r =>
    {
        var top = Windows(r); await Installed(r);
        foreach (var h in new[] { "77", "78", "79", "80" }) await Menu(r, "{\"hwnd\":\"" + h + "\",\"on\":true,\"pid\":5}");
        await r.Host.RestAllAsync("a game runs");
        Assert.Empty(top);
        int asked = r.Platform.Calls.Count, toasts = Toasts(r).Length;
        r.Platform.Raise("chord", "{\"chord\":\"Win+Ctrl+T\"}");
        await Settle(r, () => false);
        Assert.DoesNotContain(r.Platform.Calls.Skip(asked), c => c.Verb.StartsWith("ontop.", StringComparison.Ordinal));   // the chord is Windows' meanwhile
        top.Add("80");   // on top by its own choice now
        r.Platform.Handle("ontop.info", a => a.GetProperty("hwnd").ToString() switch {
            "77" => PlatformReply.Success(J("{\"hwnd\":\"77\",\"pid\":5,\"name\":\"Notes\",\"topmost\":false}")),
            "78" => PlatformReply.Success(J("{\"hwnd\":\"78\",\"pid\":6,\"name\":\"Other\",\"topmost\":false}")),
            "79" => PlatformReply.Success(J("{\"hwnd\":\"79\",\"pid\":5,\"name\":\"Notes\",\"topmost\":false,\"refuse\":\"Notes is not responding, so Windows cannot move it right now\"}")),
            _ => PlatformReply.Success(J("{\"hwnd\":\"80\",\"pid\":5,\"name\":\"Notes\",\"topmost\":true}")),
        });
        await r.Host.WakeAllAsync("the game ended");
        await Settle(r, () => Toasts(r).Length > toasts);
        Assert.Equal(new[] { "77", "80" }, top.OrderBy(h => h));
        Assert.Equal("77", Str((await State(r)).GetProperty("pinned")[0], "hwnd"));
        Assert.Equal(1, (await State(r)).GetProperty("pinned").GetArrayLength());
        Assert.Equal(toasts + 1, Toasts(r).Length);   // closed and already-on-top are not worth a word
        Assert.Equal("Not back on top", Str(Toasts(r).Last(), "text"));
        Assert.Equal("Notes: Notes is not responding, so Windows cannot move it right now", Str(Toasts(r).Last(), "reason"));
    }, test: false);

    [Fact]
    public void After_a_crash_the_pins_still_on_top_are_Mantles_again_and_a_helper_restart_changes_nothing() => T(async r =>
    {
        var top = Windows(r); await Installed(r);
        await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        await Menu(r, "{\"hwnd\":\"78\",\"on\":true,\"pid\":5}");
        // the next Mantle, on the same settings and the same Windows: one window was taken off top meanwhile
        top.Remove("78");
        var n = new Rig(r.Time, false);
        foreach (var kv in r.Stores.All) n.Stores.All[kv.Key] = kv.Value;
        var top2 = Windows(n); top2.UnionWith(top);
        await Installed(n);
        await Settle(n, () => Pinned(n) == 1);
        Assert.Equal("77", Str((await State(n)).GetProperty("pinned")[0], "hwnd"));
        Assert.Equal(0, Sets(n));
        int asked = n.Platform.Calls.Count(c => c.Verb.StartsWith("ontop.", StringComparison.Ordinal));
        n.Platform.Start();   // its helper came back
        await Settle(n, () => false);
        Assert.Equal(0, Sets(n));
        Assert.Equal(1, (await State(n)).GetProperty("pinned").GetArrayLength());
        Assert.InRange(n.Platform.Calls.Count(c => c.Verb.StartsWith("ontop.", StringComparison.Ordinal)), asked, asked);
        await n.Host.StopAllAsync("Mantle is quitting");
        Assert.Empty(top2);   // and quit puts it back
    }, test: false);

    [Fact]
    public void A_fault_in_the_helper_call_is_said_and_the_next_one_works() => T(async r =>
    {
        Windows(r); await Installed(r);
        r.Platform.Handle("ontop.set", _ => throw new InvalidOperationException("made up for Notes"));
        r.Host.RouteChord(OnTopFeature.Chord, "hook");
        await Settle(r, () => Toasts(r).Length >= 1);
        Assert.Equal("Couldn’t keep Notes on top", Str(Toasts(r).Last(), "text"));
        Assert.Equal("something went wrong in Mantle: try again in a moment", Str(Toasts(r).Last(), "reason"));
        Assert.True(r.Logged("ontop.set threw in Mantle"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Notes", StringComparison.Ordinal));
        r.Platform.Answer("ontop.set", "{\"hwnd\":\"77\",\"changed\":true,\"tries\":1}");
        Assert.Equal("pinned", Str(await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}"), "did"));
    }, test: false);

    [Fact]
    public void The_check_runs_every_2_seconds_only_while_something_is_pinned_and_says_a_fault_once() => T(async r =>
    {
        var top = Windows(r);
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(OnTopFeature).GetCustomAttribute<FeatureAttribute>()!, () => new OnTopFeature(r.Time)) });
        await r.Host.Installed;
        int Checks() => r.Platform.Calls.Count(c => c.Verb == "ontop.check");
        int Faults() => r.Lines.Count(l => l.Contains("could not check the windows kept on top", StringComparison.Ordinal));
        async Task Wait(double ms) { r.Time.AdvanceMs(ms); for (int i = 0; i < 20; i++) await Task.Yield(); }

        await Wait(20_000);
        Assert.Equal(0, Checks());   // nothing pinned: nothing runs
        await Menu(r, "{\"hwnd\":\"77\",\"on\":true,\"pid\":5}");
        await Menu(r, "{\"hwnd\":\"78\",\"on\":true,\"pid\":5}");
        int from = Checks(), sets = Sets(r);
        await Wait(1_900);
        Assert.Equal(from, Checks());
        await Wait(200);
        Assert.Equal(from + 1, Checks());   // one call for both windows
        await Wait(2_000);
        Assert.Equal(from + 2, Checks());

        top.Remove("78");   // the app took itself off top: forgotten, and left as it is
        await Wait(2_000);
        Assert.Equal(1, Pinned(r));

        var good = r.Platform.Calls.Count;
        r.Platform.Handle("ontop.check", _ => PlatformReply.Fail(PlatformOutcome.Failed, "made up"));
        await Wait(2_000); await Wait(2_000); await Wait(2_000);
        Assert.Equal(good + 3, r.Platform.Calls.Count);
        Assert.Equal(1, Faults());   // the same reason is logged once
        Assert.Equal(1, Pinned(r));   // and a failed check forgets nothing
        Assert.Equal(sets, Sets(r));   // a check never pins or un-pins

        await Menu(r, "{\"hwnd\":\"77\",\"on\":false,\"pid\":5}");
        int last = Checks();
        await Wait(20_000);
        Assert.Equal(last, Checks());   // the last pin is gone: it stops
    }, test: false);
}
