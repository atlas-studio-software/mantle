using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.GameMode;

/// The table of kinds of setting: how each is read, written and put back, against a made-up road.
public class GameKindsTests
{
    sealed class Road : IGameRoad
    {
        public JsonObject State = new() { ["ok"] = true, ["available"] = true, ["source"] = "ac", ["settable"] = true, ["saver"] = false, ["configured"] = new JsonObject { ["ac"] = "balanced", ["battery"] = "efficiency" } };
        public JsonObject? Reply = new() { ["ok"] = true, ["skipped"] = false, ["before"] = "balanced" };
        public readonly List<string> Sent = [];
        public Task<JsonObject> AskAsync(string verb) { Sent.Add(verb); return Task.FromResult(State); }
        public Task<JsonObject?> WriteAsync(string verb, JsonObject args) { Sent.Add(verb + " " + args.ToJsonString()); return Task.FromResult(Reply); }
        public bool HoldPopups { get; set; }
    }

    [Fact]
    public void Every_kind_has_its_own_key_words_and_choices_and_none_offers_nothing_as_a_value()
    {
        Assert.Equal(GameKinds.All.Count, GameKinds.All.Select(k => k.Key).Distinct().Count());
        foreach (var k in GameKinds.All)
        {
            Assert.Same(k, GameKinds.Find(k.Key));
            Assert.NotEmpty(k.Label); Assert.NotEmpty(k.Help); Assert.NotEmpty(k.Choices);
            Assert.False(k.Takes(GameKinds.None)); Assert.False(k.Takes(null));
            Assert.All(k.Choices, c => Assert.NotEmpty(k.Say(c.Value)));
        }
        Assert.False(GameKinds.Power.Takes("efficiency"));   // the slowest one is not offered while playing
    }

    [Fact]
    public async Task Power_reads_the_mode_of_the_source_in_use_and_writes_only_over_what_it_read()
    {
        var road = new Road();
        Assert.Equal(new GameRead(true, "ac", "balanced"), await GameKinds.Power.Read(road));
        var w = await GameKinds.Power.Write(road, "ac", "performance", "balanced");
        Assert.True(w is { Ok: true, Skipped: false, Sent: true });
        Assert.Equal(["powermode.get", """gamemode.power {"source":"ac","mode":"performance","onlyIf":"balanced"}"""], road.Sent);
        road.State["source"] = "battery";
        Assert.Equal(new GameRead(true, "battery", "efficiency"), await GameKinds.Power.Read(road));
    }

    [Fact]
    public async Task Power_says_why_it_cannot_and_a_test_run_sends_nothing()
    {
        var road = new Road { State = new() { ["ok"] = true, ["available"] = false, ["reason"] = "this PC has no power modes" } };
        Assert.Equal("this PC has no power modes", (await GameKinds.Power.Read(road)).Reason);
        road = new Road(); road.State["saver"] = true;
        Assert.Contains("Energy saver", (await GameKinds.Power.Read(road)).Reason);
        road = new Road(); road.State["configured"]!["ac"] = "custom";
        Assert.False((await GameKinds.Power.Read(road)).Ok);   // a mode that could not be put back is never replaced
        road.Reply = new() { ["ok"] = false, ["reason"] = "Windows said no" };
        Assert.Equal(new GameWrite(false, Reason: "Windows said no"), await GameKinds.Power.Write(road, "ac", "performance", "balanced"));
        road.Reply = null;
        Assert.False((await GameKinds.Power.Write(road, "ac", "performance", "balanced")).Sent);
    }

    [Fact]
    public async Task Holding_pop_ups_is_in_memory_only()
    {
        var road = new Road();
        var now = await GameKinds.Hold.Read(road);
        Assert.Equal("off", now.Value);
        await GameKinds.Hold.Write(road, now.Slot, "on", now.Value);
        Assert.True(road.HoldPopups);
        Assert.True((await GameKinds.Hold.Write(road, now.Slot, "off", "off")).Skipped);
        await GameKinds.Hold.Write(road, now.Slot, "off", "on");
        Assert.False(road.HoldPopups);
        Assert.Empty(road.Sent);
    }
}
