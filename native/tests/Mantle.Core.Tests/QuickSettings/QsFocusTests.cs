using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Timers;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>Focus on Mantle's timer with Do not disturb, its record across a restart and a quit, and the tiles' switch (lib/features/qstiles.js). Windows and the timer are doubles.</summary>
public class QsFocusTests
{
    const long Half = 30 * 60000L;

    static JsonElement El(string json) { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); }

    sealed class Kit
    {
        public readonly FakePlatform P = new();
        public readonly TestEvents E = new();
        public readonly TestBus Bus = new();
        public readonly ManualScheduler S = new();
        public readonly List<string> Lines = new();
        /// Everything that was asked for, in order.
        public readonly List<string> Did = new();
        public bool Dnd, Writable = true, On = true;
        public string? DndFails, TimerRefuses, Label;
        public Action? WhileSwitching;
        public JsonObject? Saved;
        public QsService Svc = null!;

        public Kit Make(bool timer = true, JsonObject? saved = null)
        {
            Windows(P, () => Dnd, () => Writable, on => {
                Did.Add("dnd " + (on ? "on" : "off"));
                if (DndFails != null) return DndFails;
                var hook = WhileSwitching;
                WhileSwitching = null;
                hook?.Invoke();
                Dnd = on;
                return null;
            });
            if (timer) {
                E.Replay("timer.state", View);
                Bus.Register(new CommandRegistration("timer.start", "timer", c => {
                    if (TimerRefuses != null) return ValueTask.FromResult(CommandResult.Fail(TimerRefuses));
                    Did.Add($"timer {c.Args.GetProperty("ms").GetInt64()} {c.Args.GetProperty("label").GetString()}");
                    Tell(c.Args.GetProperty("label").GetString());
                    return ValueTask.FromResult(CommandResult.Success());
                }));
                Bus.Register(new CommandRegistration("timer.cancel", "timer", _ => {
                    Did.Add("cancel");
                    Tell(null);
                    return ValueTask.FromResult(CommandResult.Success());
                }));
            }
            P.Start();
            Svc = new QsService(new QsOptions { Platform = P, Events = E, Host = S, Test = false, Log = Lines.Add, Commands = Bus, WallMs = () => 1_000_000 });
            Saved = saved;
            Svc.AttachTiles(() => On, (JsonObject?)saved?.DeepClone(), rec => {
                Did.Add("save " + (rec == null ? "nothing" : QsParts.IsTrue(rec["dndByFocus"]) ? "with Do not disturb" : "alone"));
                Saved = rec;
                return ValueTask.FromResult<string?>(null);
            });
            return this;
        }

        JsonElement View() => El(Label == null ? "{\"kind\":\"idle\",\"label\":null}" : $"{{\"kind\":\"timer\",\"label\":\"{Label}\"}}");

        /// The timer now runs with this label (null = it ended or was cancelled).
        public void Tell(string? label) { Label = label; E.Publish("timer.state", View()); }

        public async Task<JsonObject> Read() => await Svc.TilesRefreshAsync("the panel opened");
        public async Task<JsonObject> Set(string tile, bool on) { var r = await Svc.TilesSetAsync(tile, on); await Pass(0); return r; }
        public async Task Pass(double ms)
        {
            for (int i = 0; i < 6; i++) await Task.Yield();
            S.Advance(ms);
            for (int i = 0; i < 6; i++) await Task.Yield();
        }
        public bool Said(string text) => Lines.Any(l => l.Contains(text, StringComparison.Ordinal));
        public bool FocusOn => QsParts.IsTrue(Svc.TilesState()["focus"]?["on"]);
    }

    /// A Windows whose Do not disturb answers from its own state; <paramref name="set"/> returns why it refused, or null.
    static void Windows(FakePlatform p, Func<bool> dnd, Func<bool> writable, Func<bool, string?> set)
    {
        p.Handle("sysnotify.dndGet", _ => PlatformReply.Success(El("{\"ok\":true,\"on\":" + (dnd() ? "true" : "false") + ",\"writable\":" +
            (writable() ? "true,\"reason\":null}" : "false,\"reason\":\"Windows keeps it locked\"}"))));
        p.Handle("sysnotify.dnd", a => {
            bool on = a.GetProperty("on").GetBoolean();
            return set(on) is { } why ? PlatformReply.Fail(PlatformOutcome.Failed, why) : PlatformReply.Success(El("{\"ok\":true,\"on\":" + (on ? "true}" : "false}")));
        });
        p.Answer("netair.get", "{\"ok\":true,\"airplane\":false,\"canSet\":true,\"reason\":null}");
        p.Answer("toasts.quiet", "{\"dnd\":0}");
        p.Answer("sysdisplay.project", "{\"current\":\"internal\",\"connected\":1,\"available\":[\"internal\"]}");
    }

    static JsonObject Record(bool byFocus) => new() { ["on"] = true, ["endAt"] = 2_000_000L, ["minutes"] = 30, ["dndByFocus"] = byFocus, ["startedAt"] = 200_000L };

    static void T(Func<Kit, Task> body) => HostLoop.Run(async (_, _) => await body(new Kit()));

    static string? Why(JsonObject r) => QsParts.Str(r["reason"]);

    [Fact]
    public void Focus_runs_30_minutes_with_do_not_disturb_and_its_record_is_saved_before_windows_is_touched() => T(async k => {
        k.Make();
        await k.Read();
        var r = await k.Set("focus", true);
        Assert.True(QsParts.IsOk(r));
        Assert.Null(Why(r));
        Assert.Equal(new[] { $"timer {Half} Focus", "save with Do not disturb", "dnd on" }, k.Did);
        Assert.True(k.Dnd);
        Assert.Equal(1_000_000d + Half, QsParts.Num(k.Saved!["endAt"]));
        Assert.Equal(30d, QsParts.Num(k.Saved["minutes"]));
        Assert.Contains("qs: Focus started: 30 min, Do not disturb on", k.Lines);
        var tile = QsTiles.Focus(k.Svc.TilesState(), 1_000_000);
        Assert.True(tile.On);
        Assert.Equal("30 min left", tile.Sub);
    });

    [Theory]
    [InlineData(null)]    // it ended, or was cancelled on the bar
    [InlineData("Tea")]   // another timer took its place
    public void When_its_timer_goes_focus_ends_and_do_not_disturb_goes_back_off(string? next) => T(async k => {
        k.Make();
        await k.Read();
        await k.Set("focus", true);
        k.Tell("Focus");   // a tick changes nothing
        await k.Pass(0);
        Assert.True(k.FocusOn);
        k.Tell(next);
        await k.Pass(0);
        Assert.False(k.FocusOn);
        Assert.False(k.Dnd);
        Assert.Null(k.Saved);
        Assert.DoesNotContain("cancel", k.Did);   // the timer that took over is left alone
        Assert.Contains("qs: Focus ended (its timer is no longer running); Do not disturb put back off", k.Lines);
    });

    [Fact]
    public void A_second_click_cancels_the_timer_and_ends_focus_once() => T(async k => {
        k.Make();
        await k.Read();
        await k.Set("focus", true);
        k.Did.Clear();
        Assert.True(QsParts.IsOk(await k.Set("focus", false)));
        Assert.Equal(new[] { "cancel", "dnd off", "save nothing" }, k.Did);
        Assert.Null(k.Label);
        Assert.False(k.Dnd);
        Assert.False(k.FocusOn);
        Assert.Single(k.Lines, l => l.StartsWith("qs: Focus ended", StringComparison.Ordinal));
        Assert.True(k.Said("qs: Focus ended (its tile)"));
    });

    [Fact]
    public void Do_not_disturb_that_was_already_on_stays_on() => T(async k => {
        k.Dnd = true;
        k.Make();
        await k.Read();
        await k.Set("focus", true);
        Assert.Equal(new[] { $"timer {Half} Focus", "save alone" }, k.Did);
        k.Tell(null);
        await k.Pass(0);
        Assert.False(k.FocusOn);
        Assert.True(k.Dnd);
        Assert.DoesNotContain("dnd off", k.Did);
    });

    [Fact]
    public void Do_not_disturb_turned_off_by_hand_is_no_longer_focuss_to_put_back() => T(async k => {
        k.Make();
        await k.Read();
        await k.Set("focus", true);
        await k.Set("dnd", false);
        Assert.False(k.Dnd);
        Assert.True(k.FocusOn);
        Assert.True(QsParts.IsFalse(k.Saved!["dndByFocus"]));
        await k.Set("dnd", true);   // and on again, by hand
        k.Did.Clear();
        k.Tell(null);
        await k.Pass(0);
        Assert.True(k.Dnd);
        Assert.DoesNotContain("dnd off", k.Did);
    });

    [Fact]
    public void A_restart_without_its_timer_ends_focus_after_8_seconds() => T(async k => {
        k.Dnd = true;
        k.Make(saved: Record(byFocus: true));
        Assert.True(k.FocusOn);
        await k.Pass(QsService.FocusSettleMs - 1);
        Assert.True(k.Dnd);
        Assert.True(k.FocusOn);
        await k.Pass(1);
        Assert.False(k.Dnd);
        Assert.False(k.FocusOn);
        Assert.Null(k.Saved);
        Assert.True(k.Said("qs: Focus ended (its timer did not come back after Mantle restarted); Do not disturb put back off"));
    });

    [Fact]
    public void A_restart_whose_timer_comes_back_keeps_focus_until_that_timer_ends() => T(async k => {
        k.Dnd = true;
        k.Make(saved: Record(byFocus: true));
        await k.Pass(2000);
        k.Tell("Focus");
        await k.Pass(QsService.FocusSettleMs);
        Assert.True(k.FocusOn);
        Assert.True(k.Dnd);
        Assert.Empty(k.Did);
        k.Tell(null);
        await k.Pass(0);
        Assert.False(k.FocusOn);
        Assert.False(k.Dnd);
    });

    [Fact]
    public void Quitting_puts_do_not_disturb_back_off_and_a_failure_keeps_the_record_for_the_next_start() => T(async k => {
        k.Make();
        await k.Read();
        await k.Set("focus", true);
        k.DndFails = "access denied";
        await k.Svc.StopTilesAsync("Mantle is quitting");
        Assert.Equal(TimeSpan.FromMilliseconds(QsService.DndBackMs), k.P.Calls.Last(c => c.Verb == "sysnotify.dnd").Timeout);
        Assert.True(QsParts.IsTrue(k.Saved!["dndByFocus"]));
        Assert.Contains("qs: Do not disturb did not go back off (access denied); the next start tries again", k.Lines);

        var next = new Kit { Dnd = true };
        next.Make(saved: k.Saved);
        await next.Svc.StopTilesAsync("Mantle is quitting");
        Assert.False(next.Dnd);
        Assert.Null(next.Saved);
        Assert.Contains("qs: the tiles stopped (Mantle is quitting): putting Do not disturb back off (Focus had it on)", next.Lines);

        var byHand = new Kit { Dnd = true };
        byHand.Make(saved: Record(byFocus: false));
        await byHand.Svc.StopTilesAsync("Mantle is quitting");
        Assert.True(byHand.Dnd);
        Assert.Empty(byHand.Did);
    });

    [Fact]
    public void Focus_that_cannot_start_or_cannot_quiet_windows_says_why() => T(async k => {
        k.Make(timer: false);
        await k.Read();
        var r = await k.Set("focus", true);
        Assert.False(QsParts.IsOk(r));
        Assert.Equal("Focus did not start: " + QsService.NoTimer, Why(r));
        Assert.True(QsTiles.Focus(k.Svc.TilesState(), 0).Dead);
        Assert.Empty(k.Did);

        var busy = new Kit { TimerRefuses = "a stopwatch is running" }.Make();
        await busy.Read();
        Assert.Equal("Focus did not start: a stopwatch is running", Why(await busy.Set("focus", true)));
        Assert.False(busy.FocusOn);
        Assert.False(busy.Dnd);

        var denied = new Kit { DndFails = "access denied" }.Make();
        await denied.Read();
        r = await denied.Set("focus", true);
        Assert.True(QsParts.IsOk(r));
        Assert.Equal("Do not disturb did not change: access denied; Focus runs without it", Why(r));
        Assert.True(denied.FocusOn);
        Assert.True(QsParts.IsFalse(denied.Saved!["dndByFocus"]));

        var locked = new Kit { Writable = false }.Make();
        await locked.Read();
        Assert.Equal("Do not disturb could not be switched (Windows keeps it locked); Focus runs without it", Why(await locked.Set("focus", true)));
        Assert.DoesNotContain("dnd on", locked.Did);
    });

    [Fact]
    public void A_timer_cancelled_while_focus_is_still_starting_leaves_do_not_disturb_off() => T(async k => {
        k.Make();
        await k.Read();
        k.WhileSwitching = () => k.Tell(null);
        var r = await k.Set("focus", true);
        Assert.False(QsParts.IsOk(r));
        Assert.Equal("Focus stopped while it was starting: its timer was cancelled", Why(r));
        Assert.False(k.Dnd);
        Assert.False(k.FocusOn);
        Assert.Null(k.Saved);
    });

    [Fact]
    public void Tiles_switched_off_in_the_tray_say_so_and_refuse_a_click() => T(async k => {
        k.Make();
        await k.Read();
        k.On = false;
        k.Svc.TilesChanged();
        var st = JsonNode.Parse(((JsonElement)k.E.Published.Last(p => p.Name == QsService.TilesEvent).Payload!).GetRawText())!.AsObject();
        foreach (var (key, name) in new[] { ("dnd", "Do not disturb"), ("airplane", "Airplane mode"), ("focus", "Focus") }) {
            var tile = QsTiles.View(key, st, 0);
            Assert.True(tile.Dead);
            Assert.False(tile.On);
            Assert.Equal("Switched off", tile.Sub);
            Assert.Equal(name + ": this tile is switched off in Mantle’s tray menu (Quick settings tiles)", tile.Tip);
            var r = await k.Set(key, true);
            Assert.False(QsParts.IsOk(r));
            Assert.Equal(QsService.SwitchedOff, Why(r));
        }
        Assert.Empty(k.Did);
        k.On = true;
        k.Svc.TilesChanged();
        Assert.True(QsParts.IsOk(await k.Set("dnd", true)));
    });

    [Fact]
    public void The_feature_keeps_the_record_follows_the_real_timer_and_its_switch() => HostLoop.Run(async (_, time) => {
        var r = new Rig(time);
        bool dnd = false;
        Windows(r.Platform, () => dnd, () => true, on => { dnd = on; return null; });
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        var qs = new QsService(new QsOptions { Platform = r.Platform, Events = r.Events, Host = new ManualScheduler(), Test = false, Log = r.Lines.Add, Commands = r.Bus });
        var a = typeof(QsTilesFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal("qstiles", a.Name);
        Assert.True(a.DefaultOn);
        r.Host.Load(new[] {
            FeatureDescriptor.Of(a, () => new QsTilesFeature(qs)),
            FeatureDescriptor.Of(typeof(TimerFeature).GetCustomAttribute<FeatureAttribute>()!, () => new TimerFeature(new TimerFeature.Host(Clock: HostClock.Inline(r.Time)))),
        });
        await r.Host.Installed;
        async Task Until(Func<bool> done) { for (int i = 0; i < 200 && !done(); i++) { await Task.Yield(); r.Time.AdvanceMs(5); } }
        bool Kept() => r.Stores.Get("features\\qstiles.json").TryGet("focus", out var f) && f.ValueKind == JsonValueKind.Object && f.GetProperty("dndByFocus").GetBoolean();

        await qs.TilesRefreshAsync("the panel opened");
        Assert.True(QsParts.IsOk(await qs.TilesSetAsync("focus", true)));
        Assert.True(dnd);
        Assert.True(Kept());
        await r.Bus.CallAsync("timer.cancel");
        await Until(() => !dnd && !Kept());
        Assert.False(dnd);
        Assert.False(Kept());

        r.Host.SetEnabled("qstiles", false, "test");
        await Until(() => QsParts.IsFalse(qs.TilesState()["on"]));
        Assert.Equal(QsService.SwitchedOff, Why(await qs.TilesSetAsync("focus", true)));
        r.Host.SetEnabled("qstiles", true, "test");
        await Until(() => QsParts.IsTrue(qs.TilesState()["on"]));

        Assert.True(QsParts.IsOk(await qs.TilesSetAsync("focus", true)));
        Assert.True(dnd);
        var stop = r.Host.StopAllAsync("Mantle is quitting");
        await Until(() => stop.IsCompleted);
        Assert.False(dnd);
        Assert.False(Kept());
    });
}
