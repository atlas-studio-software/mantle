using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// <summary>What a press on the bar opens during a rest (the user, 2026-11-16): that one surface, and it rests again when it closes.</summary>
public partial class SurfaceHostTests
{
    /// A surface with a way out: hidden at once, gone only when the test says the fold has landed.
    sealed class Folding : ISurfaceInstance
    {
        readonly List<string> _calls;
        public bool ThrowOnShow, NeverShown;
        public Folding(List<string> calls) { _calls = calls; }
        public bool Shown { get; private set; }
        public void Create() => _calls.Add("create");
        public void Show(string why) { _calls.Add($"show({why})"); if (ThrowOnShow) throw new SaidException("no glass"); Shown = !NeverShown; }
        public void Hide(string why) { _calls.Add($"hide({why})"); Shown = false; }
        public void Destroy(string why) { _calls.Add($"destroy({why})"); Shown = false; }
        public bool SaysGone => true;
        public Action? Gone { get; set; }
        public void Escape() { Shown = false; }
    }

    sealed class GameWorld
    {
        public readonly List<string> Calls = new();
        public readonly List<Folding> Made = new();
        public Action<Folding> Setup = _ => { };
        public readonly SurfaceSet Set;
        public GameWorld(bool rest = true)
        {
            Set = new SurfaceSet(new[] {
                new SurfaceSpec("launcher", true, () => { var f = new Folding(Calls); Setup(f); Made.Add(f); return f; }),
                new SurfaceSpec("osd", false, () => new Fake("osd", Calls)),
                new SurfaceSpec("deck", true, () => new Fake("deck", Calls)),
            }, new SurfaceSetOptions());
            Set.Start("start");
            if (rest) Set.Rest("game.exe is fullscreen");
            Calls.Clear();
        }
        public Folding Now => Made[^1];
        public SurfacePhase Phase(string n) => Set.List().Single(i => i.Name == n).Phase;
    }

    [Fact]
    public void During_a_rest_a_press_on_the_bar_opens_that_one_surface_and_a_key_with_the_same_words_does_not()
    {
        var w = new GameWorld();
        Assert.False(w.Set.Toggle("launcher", "the Start button").Ok);   // the words are only words
        Assert.Empty(w.Calls);
        var a = w.Set.Toggle("launcher", "the Start button", SurfaceAsk.BarPress);
        Assert.True(a.Ok); Assert.True(a.Shown);
        Assert.Equal(new[] { "create", "show(the Start button)" }, w.Calls);
        Assert.Equal(SurfacePhase.NotMade, w.Phase("deck"));             // nothing else wakes with it
        Assert.False(w.Set.Show("osd", "volume up").Ok);
        Assert.True(w.Set.Resting);
    }

    [Fact]
    public void It_rests_again_when_it_closes_by_a_second_press_once_its_way_out_is_drawn()
    {
        var w = new GameWorld();
        w.Set.Toggle("launcher", "Start", SurfaceAsk.BarPress);
        Assert.False(w.Set.Toggle("launcher", "Start", SurfaceAsk.BarPress).Shown);
        Assert.Equal(SurfacePhase.Made, w.Phase("launcher"));            // the fold is still being drawn
        w.Now.Gone!();
        Assert.Equal(SurfacePhase.NotMade, w.Phase("launcher"));
        Assert.Equal("destroy(it was closed and the rest goes on (game.exe is fullscreen))", w.Calls[^1]);
        Assert.False(w.Set.Show("launcher", "Win").Ok);
        Assert.True(w.Set.Show("launcher", "Start", SurfaceAsk.BarPress).Ok);   // and the next press opens it again
    }

    [Fact]
    public void It_rests_again_when_it_closes_itself_and_a_press_during_the_way_out_keeps_it()
    {
        var w = new GameWorld();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        w.Now.Escape();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);            // reopened before the fold landed
        w.Now.Gone!();                                                   // the old fold's word
        Assert.Equal(SurfacePhase.Made, w.Phase("launcher"));
        Assert.Equal(2, w.Made.Count);                                   // start's and the press's: never made twice for one opening
        w.Now.Escape(); w.Now.Gone!();
        Assert.Equal(SurfacePhase.NotMade, w.Phase("launcher"));
    }

    [Fact]
    public void A_surface_that_cannot_say_it_is_gone_rests_again_as_soon_as_it_is_hidden()
    {
        var w = new GameWorld();
        Assert.True(w.Set.Show("deck", "the bar", SurfaceAsk.BarPress).Ok);
        Assert.True(w.Set.Hide("deck", "closed").Ok);
        Assert.Equal(SurfacePhase.NotMade, w.Phase("deck"));
    }

    [Fact]
    public void The_rest_ends_while_it_is_open_and_nothing_closes_or_is_made_twice()
    {
        var w = new GameWorld();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        Assert.Equal(new[] { "deck" }, w.Set.Wake("the game ended"));    // the launcher is there already
        Assert.True(w.Now.Shown);
        Assert.Equal(2, w.Made.Count);
        w.Now.Escape(); w.Now.Gone!();
        Assert.Equal(SurfacePhase.Made, w.Phase("launcher"));            // no rest: parked, as always
    }

    [Fact]
    public void A_new_reason_or_a_second_game_while_it_is_open_closes_nothing_and_it_rests_when_it_closes()
    {
        var w = new GameWorld();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        Assert.Empty(w.Set.Rest("other.exe is fullscreen"));
        Assert.True(w.Now.Shown);
        w.Set.Wake("the game ended");
        Assert.Equal(new[] { "deck" }, w.Set.Rest("third.exe is fullscreen"));
        Assert.True(w.Now.Shown);
        w.Now.Escape(); w.Now.Gone!();
        Assert.Equal("destroy(it was closed and the rest goes on (third.exe is fullscreen))", w.Calls[^1]);
    }

    [Fact]
    public void One_opened_before_the_game_is_still_destroyed_by_the_rest()
    {
        var w = new GameWorld(rest: false);
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        Assert.Equal(new[] { "launcher", "deck" }, w.Set.Rest("game.exe is fullscreen"));
    }

    [Fact]
    public void Quit_while_it_is_open_destroys_it_once()
    {
        var w = new GameWorld();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        var f = w.Now;
        Assert.Equal(new[] { "launcher" }, w.Set.Close("quit"));
        f.Gone!();                                                       // a late word from its way out
        Assert.Single(w.Calls, c => c.StartsWith("destroy", StringComparison.Ordinal));
        Assert.False(w.Set.Show("launcher", "Start", SurfaceAsk.BarPress).Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_that_cannot_be_shown_is_destroyed_again_and_says_why(bool throws)
    {
        var w = new GameWorld();
        w.Setup = f => { f.ThrowOnShow = throws; f.NeverShown = !throws; };
        var a = w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        Assert.Equal(throws ? "launcher could not be shown (Start): no glass" : "launcher was asked to show but says it is not on screen", a.Said);
        Assert.Equal(SurfacePhase.NotMade, w.Phase("launcher"));
    }

    [Fact]
    public void One_made_for_a_press_before_it_shows_tells_the_app_and_goes_back_when_it_never_did()
    {
        var calls = new List<string>();
        var said = new List<string>();
        var set = new SurfaceSet(new[] { new SurfaceSpec("osd", false, () => new Fake("osd", calls)) }, new SurfaceSetOptions { Pressed = (n, up) => said.Add($"{n} {up}") });
        set.Rest("game.exe");
        Assert.True(set.Ready("osd", "a press on the bar").Ok);
        Assert.Equal(new[] { "osd True" }, said);
        Assert.Equal(SurfacePhase.Made, set.List().Single().Phase);
        Assert.True(set.Resting);
        set.Gone("osd");                                      // it never came on screen
        Assert.Equal(new[] { "osd True", "osd False" }, said);
        Assert.Equal(SurfacePhase.NotMade, set.List().Single().Phase);
    }

    [Fact]
    public void The_rests_own_hide_spares_only_what_a_press_opened()
    {
        var w = new GameWorld();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        w.Set.HideForRest("launcher", "a game runs");
        Assert.True(w.Now.Shown);
        var before = new GameWorld(rest: false);
        before.Set.Show("launcher", "Win");
        before.Set.HideForRest("launcher", "a game runs");
        Assert.False(before.Now.Shown);
    }

    [Fact]
    public void One_that_cannot_be_made_says_why_and_the_next_press_tries_again()
    {
        bool bad = true;
        var calls = new List<string>();
        var set = new SurfaceSet(new[] { new SurfaceSpec("osd", false, () => new Fake("osd", calls) { ThrowOnCreate = bad }) }, new SurfaceSetOptions());
        set.Rest("game.exe");
        Assert.Equal("could not be made (on first use (Start)): no window today", set.Show("osd", "Start", SurfaceAsk.BarPress).Said);
        bad = false;
        Assert.True(set.Show("osd", "Start", SurfaceAsk.BarPress).Ok);
    }

    [Fact]
    public void Two_different_ones_one_after_the_other_each_go_back_on_their_own()
    {
        var w = new GameWorld();
        w.Set.Show("launcher", "Start", SurfaceAsk.BarPress);
        w.Set.Show("deck", "the bar", SurfaceAsk.BarPress);
        w.Now.Escape(); w.Now.Gone!();
        Assert.Equal(SurfacePhase.NotMade, w.Phase("launcher"));
        Assert.Equal(SurfacePhase.Made, w.Phase("deck"));
        w.Set.Hide("deck", "closed");
        Assert.Equal(SurfacePhase.NotMade, w.Phase("deck"));
    }

    [Theory]
    [InlineData(false, false, SurfaceAsk.Other, true)]
    [InlineData(true, false, SurfaceAsk.Other, false)]
    [InlineData(true, true, SurfaceAsk.Other, true)]
    [InlineData(true, false, SurfaceAsk.BarPress, true)]
    public void The_rule(bool resting, bool keep, SurfaceAsk ask, bool may) => Assert.Equal(may, RestRule.MayShow(resting, keep, ask));

    [Fact]
    public async Task Only_the_bars_own_press_field_counts_as_a_press_on_the_command_road()
    {
        var t = new Threads();
        var w = new GameWorld();
        var bus = new CommandBus();
        using var reg = Catalogs.Register(bus, new SurfaceCommands(new SurfaceControl(() => w.Set, t.PostUi)));
        async Task<CommandResult> Call(string caller, JsonObject a) { var p = bus.CallAsync("surface.toggle", a, caller).AsTask(); t.Pump(); return await p; }
        var words = new JsonObject { ["name"] = "launcher", ["why"] = "bar press" };
        Assert.StartsWith("Mantle is resting while a game runs", (await Call("bar", words)).Error);
        JsonObject Press() => new() { ["name"] = "launcher", ["why"] = "Start", [RestRule.PressField] = RestRule.PressBar };
        Assert.False((await Call("launcher", Press())).Ok);
        Assert.True((await Call("bar", Press())).Ok);
        Assert.True(w.Now.Shown);
    }
}
