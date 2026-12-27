using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Features;

/// <summary>During a rest (a game) a press on the bottom bar wakes the one feature it asks, which rests again when its panel
/// closes (changed for native only, the user, 2026-11-16). Everything else that asks keeps Electron's rule: refused.</summary>
public class FeatureHostGuestTests
{
    static void T(Func<Rig, Task> body, bool test = true) => HostLoop.Run(async (_, time) => await body(new Rig(time, test)));

    const string Game = "VALORANT runs";

    static JsonObject Press(string? panel)
    {
        var o = new JsonObject { [RestRule.PressField] = RestRule.PressBar };
        if (panel != null) o[RestRule.PanelField] = panel;
        return o;
    }

    static ValueTask<CommandResult> Bar(Rig r, string command, string? panel = null) => r.Bus.CallAsync(command, Press(panel), "bar");

    /// A feature that rests, answers "open" and replays its state.
    static Action<ScriptFeature> Opens(string name) => f => f.Install = c =>
    {
        c.Command("open", _ => new(CommandResult.Success()));
        c.Replay(name + ".state", () => 1);
        return ValueTask.CompletedTask;
    };

    static async Task Resting(Rig r, params FeatureDescriptor[] list)
    {
        r.Host.Load(list);
        await r.Host.Installed;
        await r.Host.RestAllAsync(Game);
    }

    [Fact]
    public void APress_WakesOnlyTheFeatureItAsks_AndItRestsAgainWhenThePanelCloses() => T(async r =>
    {
        await Resting(r, r.D("downloads", Opens("downloads"), rest: true), r.D("clip", Opens("clip"), rest: true));
        Assert.Empty(r.Host.Awake);
        Assert.True((await Bar(r, "downloads.open", "bar:dl")).Ok);
        Assert.Equal(new[] { "downloads" }, r.Host.Awake);
        Assert.Equal(2, r.Made["downloads"].Count);
        Assert.Single(r.Made["clip"]);
        Assert.True(r.Events.HasReplay("downloads.state"));
        r.Host.LetGo("bar:cal");   // another panel
        Assert.Equal(new[] { "downloads" }, r.Host.Awake);
        r.Host.LetGo("bar:dl");
        await Task.Yield();
        Assert.Empty(r.Host.Awake);
        Assert.True(r.Last("downloads").Stops.Single().Rest);
        Assert.False(r.Events.HasReplay("downloads.state"));
        Assert.True(r.Hub.Piece("downloads").Resting);
        Assert.Equal("resting while " + Game, r.Hub.Piece("downloads").Reason);
        // and once more: a second press works like the first
        Assert.True((await Bar(r, "downloads.open", "bar:dl")).Ok);
        Assert.Equal(3, r.Made["downloads"].Count);
    });

    [Theory]
    [InlineData("hotkey", false)]     // a chord
    [InlineData("bar", false)]        // the bar by itself: a hover, a poll of its own
    [InlineData("launcher", true)]    // another window that only says it is a press
    [InlineData("desktop", true)]
    public void WhateverIsNoPressOnTheBar_IsRefusedAsBefore(string caller, bool saysPress) => T(async r =>
    {
        await Resting(r, r.D("clip", Opens("clip"), rest: true));
        var ans = await r.Bus.CallAsync("clip.open", saysPress ? Press("clip") : null, caller);
        Assert.Equal("CLIP is resting while VALORANT runs; it is back when the game exits", ans.Error);
        Assert.Single(r.Made["clip"]);
        Assert.Empty(r.Host.Awake);
    });

    [Fact]
    public void WhileItIsAwakeForAPanel_AnybodyElseIsStillRefused_AndTheKeysStayWithWindows() => T(async r =>
    {
        r.HookTakesAll();
        r.Platform.Start();
        r.Host.Load(new[] { r.D("clip", Opens("clip"), chords: new[] { "Win+V" }, rest: true) });
        await r.Host.Installed;
        await r.Host.ApplyLiveAsync();
        r.Time.AdvanceMs(31);
        Assert.True(r.Hub.Piece("clip").Keys);
        await r.Host.RestAllAsync(Game);
        r.Time.AdvanceMs(31);
        Assert.True((await Bar(r, "clip.open", "bar:clip")).Ok);
        r.Time.AdvanceMs(31);
        Assert.DoesNotContain("Win+V", r.LastHotkeyJson);
        Assert.False(r.Hub.Piece("clip").Keys);
        Assert.Contains("resting while", (await r.Bus.CallAsync("clip.open", null, "hotkey")).Error);
        // the game ends with the panel open: the same instance goes on, and its keys come back
        await r.Host.WakeAllAsync("VALORANT exited");
        r.Time.AdvanceMs(31);
        Assert.Equal(2, r.Made["clip"].Count);
        Assert.Empty(r.Last("clip").Stops);
        Assert.Contains("Win+V", r.LastHotkeyJson);
        Assert.True(r.Hub.Piece("clip").Keys);
        r.Host.LetGo("bar:clip");
        await Task.Yield();
        Assert.Empty(r.Last("clip").Stops);
        Assert.True((await r.Bus.CallAsync("clip.open", null, "hotkey")).Ok);
    }, test: false);

    [Fact]
    public void APressWithNoPanel_WakesItForThatOneCall() => T(async r =>
    {
        await Resting(r, r.D("clip", Opens("clip"), rest: true));
        Assert.True((await Bar(r, "clip.open")).Ok);
        await Task.Yield();
        Assert.Empty(r.Host.Awake);
        Assert.True(r.Last("clip").Stops.Single().Rest);
    });

    [Fact]
    public void ASecondGameWhileThePanelIsOpen_ClosesNothing_AndItRestsForTheNewReasonAfterwards() => T(async r =>
    {
        await Resting(r, r.D("clip", Opens("clip"), rest: true));
        await Bar(r, "clip.open", "bar:clip");
        await r.Host.WakeAllAsync("VALORANT exited");
        await r.Host.RestAllAsync("FC 26 runs");
        Assert.Equal(2, r.Made["clip"].Count);
        Assert.Empty(r.Last("clip").Stops);
        Assert.Equal(new[] { "clip" }, r.Host.Awake);
        Assert.True((await Bar(r, "clip.open", "bar:clip")).Ok);
        r.Host.LetGo("bar:clip");
        await Task.Yield();
        Assert.Equal("resting while FC 26 runs", r.Hub.Piece("clip").Reason);
        Assert.Empty(r.Host.Awake);
    });

    [Fact]
    public void AnotherReasonForTheSameRest_LeavesThePanelAlone() => T(async r =>
    {
        await Resting(r, r.D("clip", Opens("clip"), rest: true));
        await Bar(r, "clip.open", "bar:clip");
        await r.Host.RestAllAsync("Game Mode is on");
        Assert.Empty(r.Last("clip").Stops);
        Assert.Equal(new[] { "clip" }, r.Host.Awake);
        r.Host.LetGo("bar:clip");
        await Task.Yield();
        Assert.Equal("resting while Game Mode is on", r.Hub.Piece("clip").Reason);
    });

    [Fact]
    public void APressWhileItIsStillGoingToRest_WaitsForThat_ThenOpens() => T(async r =>
    {
        var stopped = new TaskCompletionSource();
        bool first = true;
        r.Host.Load(new[] { r.D("clip", f => { Opens("clip")(f); if (first) f.Stop = _ => new ValueTask(stopped.Task); first = false; }, rest: true) });
        await r.Host.Installed;
        var rest = r.Host.RestAllAsync(Game);
        var press = Bar(r, "clip.open", "bar:clip").AsTask();
        Assert.False(press.IsCompleted);
        stopped.SetResult();
        await rest;
        Assert.True((await press).Ok);
        Assert.Equal(2, r.Made["clip"].Count);
        Assert.Equal(new[] { "clip" }, r.Host.Awake);
    });

    [Fact]
    public void ThePanelClosesWhileTheFeatureIsStillWaking_ItRestsAgainAsSoonAsItIsUp() => T(async r =>
    {
        var up = new TaskCompletionSource();
        int made = 0;
        r.Host.Load(new[] { r.D("clip", f => { bool slow = ++made == 2; f.Install = async c => { c.Command("open", _ => new(CommandResult.Success())); if (slow) await up.Task; }; }, rest: true) });
        await r.Host.Installed;
        await r.Host.RestAllAsync(Game);
        var one = Bar(r, "clip.open", "bar:clip").AsTask();
        var two = Bar(r, "clip.open", "bar:clip").AsTask();
        Assert.False(one.IsCompleted);
        r.Host.LetGo("bar:clip");
        up.SetResult();
        Assert.True((await one).Ok);
        Assert.True((await two).Ok);
        await Task.Yield();
        Assert.Equal(2, r.Made["clip"].Count);   // the two presses shared one wake
        Assert.Empty(r.Host.Awake);
        Assert.True(r.Last("clip").Stops.Single().Rest);
    });

    [Fact]
    public void ItCannotStart_SaysWhy_GoesOnResting_AndTheNextPressTriesAgain() => T(async r =>
    {
        int made = 0;
        r.Host.Load(new[] { r.D("clip", f => { bool broken = ++made == 2; f.Install = c => { if (broken) throw new SaidException("the list is locked"); c.Command("open", _ => new(CommandResult.Success())); return ValueTask.CompletedTask; }; }, rest: true) });
        await r.Host.Installed;
        await r.Host.RestAllAsync(Game);
        var no = await Bar(r, "clip.open", "bar:clip");
        Assert.False(no.Ok);
        Assert.StartsWith("CLIP could not open: ", no.Error);
        Assert.Contains("the list is locked", no.Error);
        Assert.Empty(r.Host.Awake);
        Assert.True(r.Hub.Piece("clip").Resting);
        Assert.True((await Bar(r, "clip.open", "bar:clip")).Ok);
        Assert.Equal(3, r.Made["clip"].Count);
    });

    [Fact]
    public void QuitWithAPanelOpen_StopsItLikeTheRest_AndNothingWakesAgain() => T(async r =>
    {
        await Resting(r, r.D("clip", Opens("clip"), rest: true));
        await Bar(r, "clip.open", "bar:clip");
        await r.Host.StopAllAsync("quit");
        Assert.Single(r.Last("clip").Stops);
        r.Host.LetGo("bar:clip");
        Assert.Empty(await r.Host.WakeAllAsync("it exited"));
        Assert.False((await Bar(r, "clip.open", "bar:clip")).Ok);
        Assert.Equal(2, r.Made["clip"].Count);
    });

    [Fact]
    public void TwoPanelsOneAfterTheOther_EachWakesItsOwn_AndEachRestsAgain() => T(async r =>
    {
        await Resting(r, r.D("downloads", Opens("downloads"), rest: true), r.D("gcal", Opens("gcal"), rest: true));
        await Bar(r, "downloads.open", "bar:dl");
        await Bar(r, "gcal.open", "bar:cal");
        Assert.Equal(new[] { "downloads", "gcal" }, r.Host.Awake.OrderBy(n => n, StringComparer.Ordinal));
        r.Host.LetGo("bar:dl");
        await Task.Yield();
        Assert.Equal(new[] { "gcal" }, r.Host.Awake);
        r.Host.LetGo("bar:cal");
        await Task.Yield();
        Assert.Empty(r.Host.Awake);
    });

    [Fact]
    public void ALauncherOpenedFromTheBar_WakesWhatItAsks_UntilItIsGone() => T(async r =>
    {
        await Resting(r, r.D("search", Opens("search"), rest: true), r.D("clip", Opens("clip"), rest: true));
        Assert.False((await r.Bus.CallAsync("search.open", null, "launcher")).Ok);
        r.Host.PressedOpen("launcher", true);
        Assert.True(r.Host.IsPressed("launcher"));
        Assert.True((await r.Bus.CallAsync("search.open", null, "launcher")).Ok);
        Assert.Equal(new[] { "search" }, r.Host.Awake);
        r.Host.PressedOpen("launcher", false);
        await Task.Yield();
        Assert.Empty(r.Host.Awake);
        Assert.False((await r.Bus.CallAsync("search.open", null, "launcher")).Ok);
    });

    [Fact]
    public void ALauncherRowForAFeaturesOwnWindow_WakesItForThatWindow_NotForTheLauncher() => T(async r =>
    {
        var log = new List<string>();
        r.Host.ReadyWindow = n => { log.Add("ready " + n); return Task.FromResult<string?>(null); };
        await Resting(r, r.D("taskmgr", Opens("taskmgr"), rest: true));
        Assert.Null(r.Host.OpenPressed("taskmgr", new JsonObject(), "launcher"));   // Alt+Space during the game: no press on the bar
        r.Host.PressedOpen("launcher", true);
        Assert.Null(r.Host.OpenPressed("nothing", new JsonObject(), "launcher"));
        Assert.True((await r.Host.OpenPressed("taskmgr", new JsonObject(), "launcher")!.Value).Ok);
        Assert.Equal(new[] { "ready taskmgr" }, log);
        r.Host.PressedOpen("launcher", false);   // the launcher closes as soon as the row opened
        await Task.Yield();
        Assert.Equal(new[] { "taskmgr" }, r.Host.Awake);
        r.Host.PressedOpen("taskmgr", false);
        await Task.Yield();
        Assert.Empty(r.Host.Awake);
        await r.Host.WakeAllAsync("the game ended");
        r.Host.PressedOpen("launcher", true);
        Assert.Null(r.Host.OpenPressed("taskmgr", new JsonObject(), "launcher"));   // no rest: the row opens it the usual way
    });

    [Fact]
    public void AFeatureWithItsOwnWindow_GetsTheWindowFirst_AndLetsGoOfItWhenItDidNotOpen() => T(async r =>
    {
        var log = new List<string>();
        r.Host.ReadyWindow = n => { log.Add("ready " + n); return Task.FromResult<string?>(null); };
        r.Host.DropWindow = n => { log.Add("drop " + n); r.Host.LetGo(n); };
        var answer = CommandResult.Success();
        await Resting(r, r.D("settings", f => f.Install = c => { log.Add("install"); c.Command("open", _ => new(answer)); return ValueTask.CompletedTask; }, rest: true));
        log.Clear();
        Assert.True((await Bar(r, "settings.open", "settings")).Ok);
        Assert.Equal(new[] { "ready settings", "install" }, log);
        r.Host.PressedOpen("settings", false);
        await Task.Yield();
        Assert.Empty(r.Host.Awake);
        log.Clear();
        answer = CommandResult.Fail("no such page");
        Assert.Equal("no such page", (await Bar(r, "settings.open", "settings")).Error);
        await Task.Yield();
        Assert.Equal(new[] { "ready settings", "install", "drop settings" }, log);
        Assert.Empty(r.Host.Awake);
    });

    [Fact]
    public void ItsWindowCannotBeMade_SaysWhy_AndTheFeatureNeverWakes() => T(async r =>
    {
        r.Host.ReadyWindow = _ => Task.FromResult<string?>("the window broke");
        await Resting(r, r.D("settings", Opens("settings"), rest: true));
        Assert.Equal("SETTINGS could not open: the window broke", (await Bar(r, "settings.open", "settings")).Error);
        Assert.Single(r.Made["settings"]);
        Assert.Empty(r.Host.Awake);
    });

    [Fact]
    public void WithNothingOpen_ARestStartsNoTimer() => T(async r =>
    {
        await Resting(r, r.D("clip", Opens("clip"), rest: true));
        int before = r.Time.PendingTimers;
        await Bar(r, "clip.open", "bar:clip");
        r.Host.LetGo("bar:clip");
        await Task.Yield();
        r.Time.AdvanceMs(60_000);
        Assert.True(r.Time.PendingTimers <= before, $"{r.Time.PendingTimers} timers wait, {before} before the press");
    });
}
