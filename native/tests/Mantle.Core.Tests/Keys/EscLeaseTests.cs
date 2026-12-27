using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Keys;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Lifecycle;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Keys;

// KEY-029 (lib/popwatch.js): an open pop-up keeps a bare Esc from the app in front; in every way it can end, Esc is let go.
public class EscLeaseTests
{
    sealed class Kit
    {
        public readonly FakePlatform P = new();
        public readonly ManualScheduler Host = new();
        public readonly List<string> Lines = new();
        public long Front;
        public int Pressed;
        public readonly EscLease L;
        public Kit(bool ready = true)
        {
            P.Answer("hotkey", "{\"armed\":true,\"esc\":\"swallow\"}");
            if (ready) P.SetStatus(PlatformState.Ok, "running");
            L = new EscLease(P, Host, () => Front, Lines.Add);
            L.Esc += () => Pressed++;
        }
        /// What was asked so far, as "on" and "off", and forgotten.
        public string Asked()
        {
            var said = string.Join(" ", P.Calls.Select(c => {
                using var d = JsonDocument.Parse(c.ArgsJson);
                Assert.Equal("hotkey", c.Verb);
                Assert.Equal("popwatch", d.RootElement.GetProperty("op").GetString());
                return d.RootElement.GetProperty("on").GetBoolean() ? "on" : "off";
            }));
            P.Calls.Clear();
            return said;
        }
        /// Nothing is held and nothing is left that could ask again.
        public void Quiet() { Host.Advance(60_000); Assert.Equal("", Asked()); }
    }

    [Fact]
    public void KEY029_nothing_open_asks_for_nothing()
    {
        var k = new Kit();
        k.L.FrontChanged(); k.L.Game(true); k.L.Game(false); k.L.Close("never opened");
        k.P.SetStatus(PlatformState.Ok, "running again");
        k.P.Raise("popwatch", "{\"op\":\"esc\",\"swallowed\":true}");
        k.Quiet();
        Assert.Equal(0, k.Pressed);
    }

    [Fact]
    public void KEY029_an_open_popup_keeps_Esc_for_8_s_and_renews_every_2500_ms_until_it_closes()
    {
        var k = new Kit { Front = 77 };
        k.L.Open("bar");
        var c = Assert.Single(k.P.Calls);
        Assert.Equal("{\"op\":\"popwatch\",\"on\":true,\"leaseMs\":8000,\"hwnd\":77,\"nav\":false}", c.ArgsJson);
        Assert.Equal(TimeSpan.FromSeconds(4), c.Timeout);
        k.Asked();
        k.Host.Advance(2499); Assert.Equal("", k.Asked());
        k.Host.Advance(1); Assert.Equal("on", k.Asked());
        k.Host.Advance(5000); Assert.Equal("on on", k.Asked());
        k.P.Raise("popwatch", "{\"op\":\"click\"}");
        Assert.Equal(0, k.Pressed);
        k.P.Raise("popwatch", "{\"op\":\"esc\",\"swallowed\":true}");
        Assert.Equal(1, k.Pressed);
        k.L.Close("bar");
        Assert.Equal("off", k.Asked());
        k.Quiet();
        Assert.Empty(k.Lines);
    }

    [Fact]
    public void KEY029_two_popups_share_it_and_the_last_one_lets_go()
    {
        var k = new Kit();
        k.L.Open("bar"); k.L.Open("clips"); k.Asked();
        k.L.Close("bar"); Assert.DoesNotContain("off", k.Asked());
        k.L.Close("clips"); Assert.Equal("off", k.Asked());
        k.Quiet();
    }

    [Fact]
    public void KEY029_a_popup_that_died_without_closing_loses_the_key_at_the_next_renewal()
    {
        foreach (Func<bool> up in new Func<bool>[] { () => false, () => throw new InvalidOperationException("Alice's window") }) {
            var k = new Kit();
            k.L.Open("bar", up); Assert.Equal("on", k.Asked());
            k.Host.Advance(2500);
            Assert.Equal("off", k.Asked());
            k.Quiet();
            Assert.Equal("pop-up watch: a pop-up went away without closing, so Esc is no longer kept for it", Assert.Single(k.Lines));
        }
    }

    [Fact]
    public void KEY029_a_popup_is_not_asked_for_before_it_had_time_to_appear()
    {
        var k = new Kit();
        k.L.Open("first", () => true);
        k.Host.Advance(2400);
        k.L.Close("first");
        bool up = false;
        k.L.Open("second", () => up);
        k.Host.Advance(900); up = true;
        k.Host.Advance(6000);
        Assert.DoesNotContain("went away", string.Join("\n", k.Lines));
        Assert.EndsWith("on", k.Asked());
    }

    [Fact]
    public void KEY029_a_game_gets_its_Esc_back_and_an_open_popup_keeps_it_again_afterwards()
    {
        var k = new Kit();
        k.L.Open("alarm"); k.Asked();
        k.L.Game(true); Assert.Equal("off", k.Asked());
        k.Quiet();
        k.L.Open("bar"); k.Quiet();   // opened during the game: not kept either
        k.L.Game(false); Assert.Equal("on", k.Asked());
        k.L.Close("alarm"); k.L.Close("bar");
        Assert.EndsWith("off", k.Asked());
        k.Quiet();
    }

    [Fact]
    public void KEY029_with_the_sidecar_gone_nothing_is_asked_and_a_new_one_is_asked_only_if_a_popup_is_still_open()
    {
        var k = new Kit();
        k.L.Open("bar"); k.Asked();
        k.P.SetStatus(PlatformState.Down, "sidecar stopped");
        k.Host.Advance(10_000); Assert.Equal("", k.Asked());
        k.P.SetStatus(PlatformState.Ok, "running"); Assert.Equal("on", k.Asked());
        k.P.SetStatus(PlatformState.Down, "sidecar stopped");
        k.L.Close("bar"); Assert.Equal("", k.Asked());
        k.P.SetStatus(PlatformState.Ok, "running");
        k.Quiet();
    }

    [Fact]
    public void KEY029_a_popup_that_closed_while_the_sidecar_was_still_arming_lets_go_right_after()
    {
        var k = new Kit();
        var answer = k.P.Hold("hotkey");
        k.L.Open("bar"); k.L.Close("bar");
        Assert.Equal("on", k.Asked());   // "off" does not overtake it
        answer();
        Assert.Equal("off", k.Asked());
        k.Quiet();
    }

    [Fact]
    public void KEY029_an_arm_that_failed_is_said_once_and_still_let_go()
    {
        var k = new Kit();
        k.P.Handle("hotkey", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no hook"));
        k.L.Open("bar"); k.Host.Advance(10_000);
        Assert.Single(k.Lines);
        k.Asked();
        k.L.Close("bar"); Assert.Equal("off", k.Asked());   // it may have armed after all
        k.Quiet();
    }

    [Fact]
    public void KEY029_a_hook_that_keeps_failing_is_asked_again_only_at_the_next_renewal()
    {
        var k = new Kit();
        k.L.Open("bar"); k.Asked();
        for (int i = 0; i < 5; i++) k.P.Raise("popwatch", "{\"op\":\"off\",\"why\":\"the lease ran out\"}");
        Assert.Equal("", k.Asked());
        k.Host.Advance(2500); Assert.Equal("on", k.Asked());
        Assert.Single(k.Lines);
    }

    [Fact]
    public void KEY029_a_window_of_Mantles_that_takes_the_keyboard_keeps_its_own_Esc_at_once()
    {
        var k = new Kit();
        k.L.Open("bar"); k.Asked();
        k.L.FrontChanged(); Assert.Equal("", k.Asked());
        k.Front = 5; k.L.FrontChanged();
        Assert.Contains("\"hwnd\":5,", Assert.Single(k.P.Calls).ArgsJson);
    }

    [Fact]
    public void KEY029_one_press_on_two_roads_counts_once_and_a_second_press_counts_again()
    {
        var p = new OnePress();
        Assert.True(p.Take("hook", 0));
        Assert.False(p.Take("sidecar", 20));
        Assert.True(p.Take("hook", 120));       // pressed again quickly: the same road says so
        Assert.False(p.Take("sidecar", 140));
        Assert.True(p.Take("sidecar", 1000));   // later only the sidecar sees it
        Assert.True(p.Take("sidecar", 1100));
    }
}
