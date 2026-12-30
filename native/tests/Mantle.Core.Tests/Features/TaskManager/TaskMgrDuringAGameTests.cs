using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager;

/// The feature's module scope is static, and TaskMgrFeatureTests uses it too: this class never runs beside another.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TaskMgrAlone { public const string Name = "taskmgr alone"; }

/// <summary>TM-015, the native part (the user, 2026-11-16): a press on the bar's icon opens the task manager while Mantle rests too,
/// and it rests again when it closes. Game mode never makes Mantle rest; only --test-rest does. The keys stay Windows' the whole time.</summary>
[Collection(TaskMgrAlone.Name)]
public sealed class TaskMgrDuringAGameTests : IDisposable
{
    public TaskMgrDuringAGameTests() => TaskMgrFeature.ResetModule();
    public void Dispose() => TaskMgrFeature.ResetModule();

    const string Chord = "Ctrl+Shift+Esc";

    static void T(Func<Rig, List<string>, Task> body) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time);
        r.HookTakesAll();
        r.Platform.Start();
        var windows = new List<string>();
        // as the App does it: SurfaceSet.Ready marks the window as opened by the press, so what it says is let through
        r.Host.ReadyWindow = n => { windows.Add("made " + n); r.Host.PressedOpen(n, true); return Task.FromResult<string?>(null); };
        r.Host.DropWindow = n => { windows.Add("dropped " + n); r.Host.PressedOpen(n, false); };
        var h = new TaskMgrFeature.Host(Window: true, Clock: new HostClock(time), MantlePid: 100, Spawn: _ => null);
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(TaskMgrFeature).GetCustomAttribute<FeatureAttribute>()!, () => new TaskMgrFeature(h)) });
        await r.Host.Installed;
        await r.Host.ApplyLiveAsync();
        await r.Host.RestAllAsync("VALORANT runs");
        await body(r, windows);
    });

    /// What the bar sends for its icon (BarTasksHost.OpenMantleAsync).
    static ValueTask<Mantle.Core.Commands.CommandResult> Press(Rig r) => r.Bus.CallAsync("taskmgr.open", new JsonObject
    {
        [RestRule.PressField] = RestRule.PressBar, [RestRule.PanelField] = "taskmgr", ["view"] = "apps", ["via"] = "the bar", ["wait"] = true,
    }, "bar");

    [Fact]
    public void The_bars_icon_opens_it_over_the_game_and_it_rests_again_when_it_closes() => T(async (r, windows) =>
    {
        Assert.Null(TaskMgrFeature.Current);
        var asked = Press(r);
        for (int i = 0; i < 20 && TaskMgrFeature.Current is not { IsOpen: true }; i++) await Task.Yield();
        await r.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = true }, "taskmgr");
        Assert.True((await asked).Ok);
        Assert.Equal(new[] { "made taskmgr" }, windows);
        Assert.True(TaskMgrFeature.Current!.IsOpen);
        Assert.Equal(new[] { "taskmgr" }, r.Host.Awake);
        Assert.DoesNotContain(Chord, r.Host.Wanted().Chords);              // the keys are Windows' until the game ends
        Assert.False(r.Host.RouteChord(Chord, "hook").Delivered);

        await r.Bus.CallAsync("taskmgr.closed", new JsonObject(), "taskmgr");
        r.Host.PressedOpen("taskmgr", false);                             // App: the window is gone
        for (int i = 0; i < 20 && TaskMgrFeature.Current is not null; i++) await Task.Yield();
        Assert.Empty(r.Host.Awake);
        Assert.Null(TaskMgrFeature.Current);

        await r.Host.WakeAllAsync("VALORANT exited");
        Assert.Contains(Chord, r.Host.Wanted().Chords);
    });

    [Fact]
    public void Still_open_when_the_game_ends_it_stays_and_the_keys_come_back() => T(async (r, _) =>
    {
        var asked = Press(r);
        for (int i = 0; i < 20 && TaskMgrFeature.Current is not { IsOpen: true }; i++) await Task.Yield();
        await r.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = true }, "taskmgr");
        Assert.True((await asked).Ok);
        var same = TaskMgrFeature.Current;
        await r.Host.WakeAllAsync("VALORANT exited");
        Assert.Same(same, TaskMgrFeature.Current);
        Assert.True(same!.IsOpen);
        Assert.Contains(Chord, r.Host.Wanted().Chords);
    });

    [Fact]
    public void Anything_but_a_press_on_the_bar_is_told_it_rests() => T(async (r, windows) =>
    {
        var no = await r.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the launcher" }, "launcher");
        Assert.False(no.Ok);
        Assert.Contains("VALORANT runs", no.Error);
        Assert.Empty(windows);
        Assert.Null(TaskMgrFeature.Current);
    });
}
