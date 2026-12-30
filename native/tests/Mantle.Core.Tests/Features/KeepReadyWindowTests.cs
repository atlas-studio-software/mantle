using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Xunit;

namespace Mantle.Core.Tests.Features;

// lib/features/settings.js#prewarmSoon and taskmgr.js#prewarmSoon, ported as the spec, on a clock moved by hand.
public class KeepReadyWindowTests
{
    sealed class Pc
    {
        public readonly ManualTime Time = new();
        public readonly List<string> Did = new(), Log = new();
        public readonly KeepReady Switches;
        public readonly KeepReadyWindow Window;
        public double Cpu;
        public string? No;
        public bool Tight;
        /// What Windows' low-memory signal would call, while somebody waits for it.
        public Action? Low;

        sealed class Off(Action a) : IDisposable { public void Dispose() => a(); }

        public Pc(bool on, string surface = "settings")
        {
            var store = new MemoryStore(KeepReady.FileName);
            if (on) store.Put(KeepReady.KeyOf(surface), JsonValue.Create(true));
            Switches = new KeepReady(store);
            Window = new KeepReadyWindow(surface, Switches, HostClock.Inline(Time), new(k => Did.Add(k ? "keep" : "fresh"),
                () => { Did.Add("make"); return No; }, why => Did.Add("drop: " + why), () => Cpu,
                () => Tight, low => { Low = low; return new Off(() => Low = null); }), Log.Add);
        }

        public void Seconds(double s) => Time.AdvanceMs(s * 1000);
        public int Made => Did.Count(d => d == "make");
    }

    [Fact]
    public void Off_nothing_is_made_and_no_timer_runs()
    {
        var pc = new Pc(false);
        Assert.Equal(0, pc.Time.PendingTimers);
        pc.Seconds(3600);
        Assert.Equal(new[] { "fresh" }, pc.Did);
    }

    [Fact]
    public void On_at_the_start_one_is_made_after_a_minute_and_then_nothing_runs()
    {
        var pc = new Pc(true);
        pc.Seconds(59);
        Assert.Equal(0, pc.Made);
        pc.Seconds(3);
        Assert.Equal(new[] { "keep", "make" }, pc.Did);
        Assert.Equal(0, pc.Time.PendingTimers);
        pc.Seconds(3600);
        Assert.Equal(1, pc.Made);
    }

    [Fact]
    public void Switched_on_it_is_made_two_seconds_later_and_switched_off_it_goes_at_once() => HostLoop.Run(async (_, _) =>
    {
        var pc = new Pc(false);
        await pc.Switches.SetAsync("settings", true);
        pc.Seconds(1);
        Assert.Equal(0, pc.Made);
        pc.Seconds(3);
        await pc.Switches.SetAsync("settings", false);
        Assert.Equal(new[] { "fresh", "keep", "make", "fresh", "drop: keep ready is off" }, pc.Did);
    });

    [Fact]
    public void Switched_off_before_it_was_made_it_is_never_made_and_another_windows_switch_does_nothing() => HostLoop.Run(async (_, _) =>
    {
        var pc = new Pc(true);
        await pc.Switches.SetAsync("taskmgr", true);
        Assert.Equal(new[] { "keep" }, pc.Did);
        await pc.Switches.SetAsync("settings", false);
        pc.Seconds(600);
        Assert.Equal(0, pc.Made);
        Assert.Equal(0, pc.Time.PendingTimers);
    });

    [Fact]
    public void A_busy_PC_is_asked_again_every_half_minute_and_after_six_times_it_is_made_anyway()
    {
        var pc = new Pc(true) { Cpu = 90 };
        pc.Seconds(62);
        Assert.Equal(0, pc.Made);
        pc.Seconds(5 * 31);
        Assert.Equal(0, pc.Made);
        pc.Seconds(32);
        Assert.Equal(1, pc.Made);

        var calm = new Pc(true) { Cpu = 90 };
        calm.Seconds(62);
        calm.Cpu = 10;
        calm.Seconds(32);
        Assert.Equal(1, calm.Made);
    }

    [Fact]
    public void A_game_stops_the_wait_and_it_is_made_a_minute_after_the_game()
    {
        var pc = new Pc(true);
        pc.Seconds(62);
        pc.Window.Rest(true);
        pc.Seconds(3600);
        Assert.Equal(1, pc.Made);
        pc.Window.Rest(false);
        pc.Seconds(50);
        Assert.Equal(1, pc.Made);
        pc.Seconds(12);
        Assert.Equal(2, pc.Made);
    }

    [Fact]
    public void Switched_on_during_a_game_it_waits_for_the_end_of_the_game() => HostLoop.Run(async (_, _) =>
    {
        var pc = new Pc(false);
        pc.Window.Rest(true);
        await pc.Switches.SetAsync("settings", true);
        pc.Seconds(600);
        Assert.Equal(0, pc.Made);
        pc.Window.Rest(false);
        pc.Seconds(62);
        Assert.Equal(1, pc.Made);
    });

    [Fact]
    public void Switched_off_while_the_processor_is_being_measured_makes_no_window() => HostLoop.Run(async (_, _) =>
    {
        var pc = new Pc(true);
        pc.Seconds(60.5);   // the minute is over, the one second of measuring is not
        Assert.Equal((0, 1), (pc.Made, pc.Time.PendingTimers));
        await pc.Switches.SetAsync("settings", false);
        Assert.Equal(0, pc.Time.PendingTimers);
        pc.Seconds(600);
        Assert.Equal(0, pc.Made);
    });

    [Fact]
    public void A_game_that_starts_while_the_processor_is_being_measured_makes_no_window()
    {
        var pc = new Pc(true);
        pc.Seconds(60.5);
        Assert.Equal((0, 1), (pc.Made, pc.Time.PendingTimers));
        pc.Window.Rest(true);
        Assert.Equal(0, pc.Time.PendingTimers);
        pc.Seconds(600);
        Assert.Equal(0, pc.Made);
        pc.Window.Rest(false);
        pc.Seconds(62);
        Assert.Equal(1, pc.Made);
    }

    [Fact]
    public void With_a_game_in_front_none_is_made_and_it_is_made_a_minute_after() => HostLoop.Run(async (_, _) =>
    {
        var pc = new Pc(true);
        pc.Seconds(60.5);                                                   // caught while the processor is being measured
        pc.Window.Game(true);
        Assert.Equal(0, pc.Time.PendingTimers);
        pc.Seconds(3600);
        Assert.Equal(0, pc.Made);
        pc.Window.Game(false);
        pc.Seconds(50);
        Assert.Equal(0, pc.Made);
        pc.Seconds(12);
        Assert.Equal(1, pc.Made);

        var off = new Pc(false);
        off.Window.Game(true);
        await off.Switches.SetAsync("settings", true);                      // switched on over the game
        off.Seconds(600);
        Assert.Equal(0, off.Made);
        await off.Switches.SetAsync("settings", false);                     // and off again: nothing is due after it
        off.Window.Game(false);
        off.Seconds(600);
        Assert.Equal((0, 0), (off.Made, off.Time.PendingTimers));
    });

    [Fact]
    public void A_game_leaves_the_window_that_is_there_and_the_next_one_waits_for_its_end()
    {
        var pc = new Pc(true, "files");
        pc.Seconds(62);
        pc.Window.Game(true);
        Assert.DoesNotContain(pc.Did, d => d.StartsWith("drop", StringComparison.Ordinal));
        Assert.NotNull(pc.Low);                                             // memory is still watched
        pc.Window.Game(false);
        pc.Seconds(600);
        Assert.Equal(1, pc.Made);                                           // it is still there: no second one

        pc.Window.Game(true);
        pc.Window.Used();                                                   // its key took it over the game
        pc.Seconds(600);
        Assert.Equal(1, pc.Made);
        pc.Window.Game(false);
        pc.Seconds(62);
        Assert.Equal((2, 0), (pc.Made, pc.Time.PendingTimers));
    }

    [Fact]
    public void A_rest_and_a_game_together_make_one_window_after_both()
    {
        var pc = new Pc(true);
        pc.Window.Game(true);
        pc.Window.Rest(true);
        pc.Window.Game(false);
        pc.Seconds(600);
        Assert.Equal(0, pc.Made);
        pc.Window.Game(true);
        pc.Window.Rest(false);
        pc.Seconds(600);
        Assert.Equal(0, pc.Made);
        pc.Window.Game(false);
        pc.Seconds(62);
        pc.Seconds(600);
        Assert.Equal(1, pc.Made);
    }

    [Fact]
    public void Files_its_key_takes_the_window_and_another_is_made_four_seconds_after_the_last_open()
    {
        var pc = new Pc(true, "files");
        pc.Seconds(62);
        pc.Window.Used();
        pc.Seconds(3);
        pc.Window.Used();                                                   // two opens close together: one new window, later
        pc.Seconds(3);
        Assert.Equal(1, pc.Made);
        pc.Seconds(3);
        Assert.Equal((2, 0), (pc.Made, pc.Time.PendingTimers));

        var off = new Pc(false, "files");
        off.Window.Used();
        Assert.Equal(0, off.Time.PendingTimers);
        pc.Window.Rest(true);
        pc.Window.Used();
        pc.Seconds(600);
        Assert.Equal(2, pc.Made);
    }

    [Fact]
    public void A_game_lets_the_window_go_and_so_does_the_end_of_Mantle_stop_the_wait_for_low_memory()
    {
        var pc = new Pc(true, "files");
        pc.Seconds(62);
        Assert.NotNull(pc.Low);
        pc.Window.Rest(true);
        Assert.Equal("drop: a game runs", pc.Did[^1]);
        Assert.Null(pc.Low);
        pc.Window.Rest(false);
        pc.Seconds(62);
        Assert.Equal(2, pc.Made);
        pc.Window.Dispose();
        Assert.Null(pc.Low);
        Assert.Equal(0, pc.Time.PendingTimers);
    }

    [Fact]
    public void Low_memory_lets_the_window_go_and_it_is_made_again_once_there_is_room()
    {
        var pc = new Pc(true, "files");
        pc.Seconds(62);
        var late = pc.Low!;
        late();
        Assert.Equal("drop: this PC is short of memory", pc.Did[^1]);
        Assert.Null(pc.Low);                                                // Windows' signal stays on while memory is short: nobody listens
        late();                                                             // one that was already on its way does nothing
        Assert.Equal(1, pc.Did.Count(d => d.StartsWith("drop")));
        pc.Tight = true;
        pc.Seconds(603);
        Assert.Equal(1, pc.Made);
        Assert.Contains(pc.Log, l => l.Contains("was not made ahead (this PC is short of memory)"));
        pc.Tight = false;
        pc.Seconds(603);
        Assert.Equal(2, pc.Made);
        Assert.NotNull(pc.Low);
    }

    [Theory]
    [InlineData(0, 0, false)]                                               // Windows did not say
    [InlineData(511, 4096, true)]
    [InlineData(512, 4096, false)]
    [InlineData(800, 32768, true)]
    [InlineData(1700, 32768, false)]
    public void Short_of_memory_is_under_half_a_gigabyte_or_a_twentieth(int free, int total, bool is_short) =>
        Assert.Equal(is_short, Mantle.Core.Features.Desktop.LowMemory.Short(((ulong)free << 20, (ulong)total << 20)));

    [Fact]
    public void Waiting_for_Windows_low_memory_signal_starts_and_ends_without_a_word()
    {
        using var w = Mantle.Core.Features.Desktop.LowMemory.When(() => { });
        Assert.NotNull(w);
    }

    [Fact]
    public void One_that_could_not_be_made_is_said_and_nothing_is_left_running()
    {
        var pc = new Pc(true) { No = "Mantle is closing" };
        pc.Seconds(62);
        Assert.Contains(pc.Log, l => l.Contains("was not made ahead (Mantle is closing)"));
        Assert.Equal(0, pc.Time.PendingTimers);
        pc.Window.Dispose();
        pc.Window.Rest(true); pc.Window.Rest(false);
        Assert.Equal(0, pc.Time.PendingTimers);
    }

    [Fact]
    public void Only_the_windows_that_can_really_be_kept_are_offered() => HostLoop.Run(async (_, _) =>
    {
        var k = new KeepReady(new MemoryStore(KeepReady.FileName), null, "settings", "taskmgr");
        Assert.Equal(new[] { "settings", "taskmgr" }, k.View().Select(r => r.Surface));
        var no = await k.SetAsync("files", true);
        Assert.False(no.Ok);
        Assert.Contains("Files always opens fresh", no.Reason);
        Assert.True((await k.SetAsync("taskmgr", true)).Ok);
    });
}
