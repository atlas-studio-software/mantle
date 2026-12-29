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

/// <summary>A press in the first moments of a start, before the windows it opens are made (lane n-uifix1): it waits and then
/// opens, the newest one wins, a second press of the same toggle takes it back, and a start that failed opens nothing.</summary>
public class FeatureHostStartTests
{
    static void T(Func<Rig, Task> body) => HostLoop.Run(async (_, time) => await body(new Rig(time)));

    /// Two features whose keys open a window each, plus volume and snap keys that need none. `opened` gets every handled key.
    static async Task<List<string>> Starting(Rig r)
    {
        var opened = new List<string>();
        Action<ScriptFeature> takes(params string[] keys) => f => f.Install = c =>
        {
            foreach (var k in keys) c.OnChord(k, opened.Add);
            c.Command("open", _ => { opened.Add(c.Name + ".open"); return new(CommandResult.Success()); });
            return ValueTask.CompletedTask;
        };
        r.Host.HoldPresses();
        r.Host.Load(new[] {
            r.D("taskview", takes("Win+Tab"), chords: new[] { "Win+Tab" }),
            r.D("clip", takes("Win+V"), chords: new[] { "Win+V" }),
            r.D("files", takes("Win+E"), chords: new[] { "Win+E" }),
            r.D("osd", takes("VolumeUp"), chords: new[] { "VolumeUp" }),
            r.D("snap", takes("Win+Left"), chords: new[] { "Win+Left" }),
        });
        await r.Host.Installed;
        return opened;
    }

    static ValueTask<CommandResult> Bar(Rig r, string command, string? panel)
    {
        var o = new JsonObject { [RestRule.PressField] = RestRule.PressBar };
        if (panel != null) o[RestRule.PanelField] = panel;
        return r.Bus.CallAsync(command, o, "bar");
    }

    [Fact]
    public void AnEarlyPress_Waits_AndOpensOnceTheSurfacesAreMade() => T(async r =>
    {
        var opened = await Starting(r);
        Assert.True(r.Host.FireChord("Win+Tab").Delivered);   // taken, not handed to Windows
        Assert.Empty(opened);
        r.Host.SurfacesMade(null);
        Assert.Equal(new[] { "Win+Tab" }, opened);
        r.Host.FireChord("Win+Tab");   // from now on at once
        Assert.Equal(new[] { "Win+Tab", "Win+Tab" }, opened);
        r.Host.SurfacesMade("too late");   // only the first answer counts
        Assert.Single(r.Lines, l => l.Contains(FeatureHost.StartedLine, StringComparison.Ordinal));
        Assert.False(r.Logged(FeatureHost.NotStartedLine));
    });

    [Fact]
    public void TheNewestPressWins() => T(async r =>
    {
        var opened = await Starting(r);
        r.Host.FireChord("Win+Tab");
        r.Host.FireChord("Win+V");
        r.Host.SurfacesMade(null);
        Assert.Equal(new[] { "Win+V" }, opened);
    });

    [Fact]
    public void ASecondPressOfTheSameToggle_TakesItBack_AndAThirdAsksAgain() => T(async r =>
    {
        var opened = await Starting(r);
        r.Host.FireChord("Win+Tab");
        Assert.True(r.Host.FireChord("Win+Tab").Delivered);
        r.Host.FireChord("Win+V");
        r.Host.FireChord("Win+V");
        r.Host.FireChord("Win+V");
        r.Host.SurfacesMade(null);
        Assert.Equal(new[] { "Win+V" }, opened);
    });

    [Fact]
    public void AKeyThatIsNoToggle_PressedTwice_OpensOnce() => T(async r =>
    {
        var opened = await Starting(r);
        r.Host.FireChord("Win+E");
        r.Host.FireChord("Win+E");
        r.Host.SurfacesMade(null);
        Assert.Equal(new[] { "Win+E" }, opened);
    });

    [Fact]
    public void AStartThatFailed_OpensNothing_AndTheNextPressGoesTheUsualWay() => T(async r =>
    {
        var opened = await Starting(r);
        r.Host.FireChord("Win+Tab");
        r.Host.SurfacesMade("made up");
        Assert.Empty(opened);
        Assert.True(r.Logged(FeatureHost.NotStartedLine + ": made up"));
        Assert.False(r.Logged(FeatureHost.StartedLine));
        r.Host.FireChord("Win+V");
        Assert.Equal(new[] { "Win+V" }, opened);
    });

    [Fact]
    public void AKeyThatNeedsNoWindow_NeverWaits() => T(async r =>
    {
        var opened = await Starting(r);
        r.Host.FireChord("Win+Tab");
        r.Host.FireChord("VolumeUp");
        r.Host.FireChord("Win+Left");
        Assert.Equal(new[] { "VolumeUp", "Win+Left" }, opened);
        r.Host.SurfacesMade(null);   // and it did not push the waiting press out
        Assert.Equal(new[] { "VolumeUp", "Win+Left", "Win+Tab" }, opened);
    });

    [Fact]
    public void ATileForTheFeaturesOwnWindow_WaitsToo_AndAnyOtherCallDoesNot() => T(async r =>
    {
        var opened = await Starting(r);
        Assert.True((await Bar(r, "clip.open", "bar:x")).Ok);   // a panel of the bar itself, which is there already
        Assert.True((await r.Bus.CallAsync("clip.open", new JsonObject(), "pipe")).Ok);
        Assert.Equal(2, opened.Count);
        var tile = Bar(r, "files.open", "files").AsTask();
        await Task.Yield();
        Assert.False(tile.IsCompleted);
        r.Host.SurfacesMade(null);
        Assert.True((await tile).Ok);
        Assert.Equal("files.open", opened[^1]);
    });

    [Fact]
    public void ATileThatSomethingNewerReplaced_SaysSo() => T(async r =>
    {
        var opened = await Starting(r);
        var tile = Bar(r, "files.open", "files").AsTask();
        r.Host.FireChord("Win+Tab");
        var said = await tile;
        Assert.False(said.Ok);
        Assert.Contains("something newer", said.Error);
        r.Host.NewerPress("the launcher's key");   // the launcher has its own road to its window
        r.Host.SurfacesMade(null);
        Assert.Empty(opened);
    });

    [Fact]
    public void AHostThatWasNeverToldToHold_RunsEveryPressAtOnce() => T(async r =>
    {
        var opened = new List<string>();
        r.Host.Load(new[] { r.D("taskview", f => f.Install = c => { c.OnChord("Win+Tab", opened.Add); return ValueTask.CompletedTask; }, chords: new[] { "Win+Tab" }) });
        await r.Host.Installed;
        r.Host.FireChord("Win+Tab");
        Assert.Equal(new[] { "Win+Tab" }, opened);
        r.Host.SurfacesMade(null);   // no gate, no line
        Assert.False(r.Logged(FeatureHost.StartedLine));
    });
}
