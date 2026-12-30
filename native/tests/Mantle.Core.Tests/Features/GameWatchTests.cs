using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.Features;

// The one place that says which listed game is open and in front (Game mode says it, the rest of Mantle listens), and Whole(),
// which puts the helper's list of programs together from its changes (lib/features/_game-watch.js).
public class GameWatchTests
{
    static JsonObject J(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Whole_AppliesTheChangesInOrder_KeepsNoDetail_AndAsksAgainRatherThanGuess()
    {
        var mem = new GameWatchMemory();
        Assert.Null(GameWatch.Whole(mem, J("{\"came\":[],\"gone\":[],\"procsSince\":3,\"procsGen\":4}")));
        GameWatch.Whole(mem, J("{\"procs\":[{\"pid\":1,\"file\":\"a.exe\",\"cpuMs\":5},{\"pid\":2,\"file\":\"b.exe\"}],\"procsGen\":7}"));
        Assert.Equal(7, mem.Gen);
        var w = GameWatch.Whole(mem, J("{\"came\":[{\"pid\":3,\"file\":\"c.exe\"},{\"pid\":1,\"file\":\"z.exe\"}],\"gone\":[2],\"procsSince\":7,\"procsGen\":8,\"fg\":{\"pid\":3}}"))!;
        Assert.Equal("[{\"pid\":3,\"file\":\"c.exe\"},{\"pid\":1,\"file\":\"z.exe\"}]", w["procs"]!.ToJsonString());
        Assert.Equal(3, (int)w["fg"]!["pid"]!);
        Assert.False(w.ContainsKey("came") || w.ContainsKey("gone") || w.ContainsKey("procsSince"));
        Assert.Null(GameWatch.Whole(mem, J("{\"came\":[],\"gone\":[],\"procsSince\":7,\"procsGen\":9}")));   // stale since
        Assert.Null(mem.Count);
        var old = GameWatch.Whole(mem, J("{\"procs\":[{\"pid\":9}]}"))!;   // an old sidecar: no procsGen
        Assert.Single(old["procs"]!.AsArray());
        Assert.Null(mem.Gen);
        GameWatch.Whole(mem, J("{\"procs\":[{\"pid\":1}],\"procsGen\":2,\"procsReason\":\"the list was cut short\"}"));
        Assert.Null(mem.Gen);   // a list with a reason is not kept
    }

    static GameNow Front(string? name, bool hold = false) =>
        new(true, name is null ? [] : [name], name, hold, [new GameEntry("sample.exe", "Sample", false), new GameEntry("javaw.exe", "Minecraft (Java)", true)]);

    [Fact]
    public void TheHub_TellsEveryListenerOnce_AndOneThrowingListenerNeverStopsTheRest()
    {
        var hub = new GameWatch();
        var got = new List<string?>();
        Assert.False(hub.Now.Known);
        hub.OnChange(_ => throw new InvalidOperationException("boom"));
        var off = hub.OnChange(n => got.Add(n.Front));
        hub.Say(Front("Sample"));
        hub.Say(Front("Sample"));   // the same news is no news
        Assert.Equal(["Sample"], got);
        Assert.Equal("Sample", hub.Now.Front);
        hub.Say(Front("Sample", hold: true));
        hub.Say(Front(null));
        Assert.Equal(["Sample", "Sample", null], got);
        off.Dispose();
        hub.Say(Front("Sample"));
        Assert.Equal(3, got.Count);
        Assert.Equal("Sample runs", hub.Now.PlayingWhy);
    }

    [Fact]
    public void AGameIsAProgramOnTheList_ByItsExactName_AndJavaOnlyAsMinecraft()
    {
        var n = Front(null);
        Assert.True(n.IsGame("SAMPLE.exe", ""));
        Assert.True(n.IsGame(@"C:\Made\Up\sample.exe", null));
        Assert.False(n.IsGame("sample2.exe", "Sample"));
        Assert.False(n.IsGame("javaw.exe", "Sample editor"));
        Assert.True(n.IsGame("javaw.exe", "Minecraft 1.21"));
        Assert.False(n.IsGame(null, null));
        Assert.False(GameNow.None.IsGame("sample.exe", ""));
    }

    [Fact]
    public void AFeatureReachesTheOneWatchAndTheRest_ThroughItsContext() => HostLoop.Run(async (loop, t) =>
    {
        var rig = new Rig(t);
        IFeatureContext? ctx = null;
        rig.Host.Load(new[] { rig.D("gamemode", f => f.Install = c => { ctx = c; return ValueTask.CompletedTask; }) });
        await rig.Host.Installed;
        var s = Assert.IsAssignableFrom<IFeatureHostServices>(ctx);
        Assert.Same(rig.Host.GameWatch, s.GameWatch);
        var a = await s.RestAsync(true, "VALORANT runs");
        Assert.False(a.Ok);
        Assert.Equal("resting for a game is not part of this build yet", a.Reason);
    });
}
