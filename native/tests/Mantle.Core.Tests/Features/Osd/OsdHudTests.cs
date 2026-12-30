using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Tests.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Osd;

/// The pop-up's rules (ui/osd/osd.js) over a made-up window and a made-up Windows: no real level is read or set here.
public sealed class OsdHudTests
{
    sealed class Bench : IOsdHudView
    {
        public readonly FakeToastClock Clock = new(1000);
        public readonly List<string> Said = new();       // what the window was told, in order (Paint left out)
        public readonly List<(string Part, object Value)> Sets = new();
        public readonly Queue<TaskCompletionSource<(bool, VolumeState?, string?)>> Waiting = new();
        public Func<string, object, (bool, VolumeState?, string?)>? Answer;   // null: the set stays in flight
        public bool Reduced;
        public int Paints;
        public readonly OsdHud H;
        public Bench() => H = new OsdHud(Clock, this, (part, value) =>
        {
            Sets.Add((part, value));
            if (Answer != null) return Task.FromResult(Answer(part, value));
            var t = new TaskCompletionSource<(bool, VolumeState?, string?)>(); Waiting.Enqueue(t); return t.Task;
        }, () => Reduced);

        void IOsdHudView.Paint() => Paints++;
        void IOsdHudView.Level(int v) => Said.Add("level " + v);
        void IOsdHudView.Full() => Said.Add("full");
        void IOsdHudView.Out(int ms) => Said.Add("out " + ms);
        void IOsdHudView.Panel(bool open) => Said.Add(open ? "panel open" : "panel closed");
        void IOsdHudView.Gone(int seq, bool faded) => Said.Add($"gone {seq}{(faded ? " faded" : "")}");

        public bool Show(string kind = "volume", double level = 40, int seq = 1, bool open = false, bool muted = false) =>
            H.Show(new OsdShow(kind, new VolumeState(true, level, muted, null), open, false, "test", seq, false));
        public bool Changed(double level, string kind = "volume") => H.Changed(new OsdLevel(kind, new VolumeState(true, level, false, null)));
        public (bool, VolumeState?, string?) Took(double level, bool muted = false) => (true, new VolumeState(true, level, muted, null), null);
        public int[] Levels => Sets.Where(s => s.Part != "mute").Select(s => (int)s.Value).ToArray();
    }

    [Fact]
    public void It_comes_in_at_once_and_only_the_way_out_is_a_fade()
    {
        var b = new Bench();
        b.Show();
        Assert.Equal(new[] { "full" }, b.Said);
        b.Clock.Advance(1499); Assert.Equal(new[] { "full" }, b.Said);
        b.Clock.Advance(1); Assert.Equal(new[] { "full", "out 260" }, b.Said);
        Assert.True(b.H.Shown);
        b.Clock.Advance(259); Assert.True(b.H.Shown);
        b.Clock.Advance(1); Assert.False(b.H.Shown);
        Assert.Equal("gone 1 faded", b.Said[^1]);
    }

    [Fact]
    public void A_show_during_the_fade_brings_it_fully_back_and_the_old_fade_hides_nothing()
    {
        var b = new Bench();
        b.Show();
        b.Clock.Advance(1600);
        Assert.Equal("out 260", b.Said[^1]);
        b.Show(level: 42, seq: 2);
        Assert.Equal("full", b.Said[^1]);
        b.Clock.Advance(1499);
        Assert.True(b.H.Shown);
        Assert.DoesNotContain(b.Said, s => s.StartsWith("gone"));
        b.Clock.Advance(261);
        Assert.Equal(new[] { "gone 2 faded" }, b.Said.Where(s => s.StartsWith("gone")));
    }

    [Fact]
    public void A_brightness_key_does_not_take_the_open_panel_from_under_the_pointer()
    {
        var b = new Bench();
        b.Show(open: true);
        b.H.Fader.Hover(true);
        Assert.False(b.Show("brightness", 70, seq: 2));
        Assert.Equal("volume", b.H.Kind);
        Assert.True(b.H.Open);
        Assert.DoesNotContain("panel closed", b.Said);
        b.H.Fader.Hover(false);
        b.Clock.Advance(1760);
        Assert.Equal("gone 2 faded", b.Said[^1]);   // its number is the newest show's, or the feature would not believe it
    }

    [Fact]
    public void Another_kind_clears_the_line_of_why_and_brightness_closes_the_apps()
    {
        var b = new Bench { Answer = (_, _) => (false, null, "Windows said no") };
        b.Show(open: true);
        b.H.Step(50);
        Assert.Equal("Volume did not change: Windows said no.", b.H.Why);
        Assert.True(b.Show("brightness", 70, seq: 2));
        Assert.False(b.H.Open);
        Assert.Contains("panel closed", b.Said);
        Assert.Equal("", b.H.Why);
        b.H.SetOpen(true);
        Assert.False(b.H.Open);                       // brightness has no apps to open
        b.Show(seq: 3);
        Assert.Equal("", b.H.Why);
    }

    [Fact]
    public void A_press_on_the_pill_starts_the_clock_again()
    {
        var b = new Bench();
        b.Show();
        b.Clock.Advance(1400);
        b.H.Fader.Poke();                             // what the pane's press does (OsdSurface: PointerPressed)
        b.Clock.Advance(1400);
        Assert.DoesNotContain("out 260", b.Said);
        b.Clock.Advance(100);
        Assert.Contains("out 260", b.Said);
    }

    [Fact]
    public void With_animations_off_it_goes_at_the_mark_with_no_fade_to_wait_for()
    {
        var b = new Bench { Reduced = true };
        b.Show();
        b.Clock.Advance(1499); Assert.True(b.H.Shown);
        b.Clock.Advance(1);
        Assert.False(b.H.Shown);
        Assert.Equal(new[] { "full", "out 0", "gone 1 faded" }, b.Said);
    }

    [Fact]
    public void A_level_that_changes_while_it_is_hidden_does_not_bring_it_back()
    {
        var b = new Bench();
        Assert.False(b.Changed(30));
        Assert.False(b.H.Shown);
        Assert.Empty(b.Said);
        Assert.Equal(0, b.Clock.Pending);
        b.Show(); b.H.Hide(); b.Said.Clear();
        Assert.False(b.Changed(31));
        Assert.False(b.H.Shown);
        Assert.Empty(b.Said);
        Assert.Equal(0, b.Clock.Pending);
    }

    [Fact]
    public void Hidden_it_lets_go_of_everything_it_held()
    {
        var b = new Bench();
        b.Show(open: true);
        b.H.Fader.Hover(true);
        b.H.Drag(true);
        b.H.Hide();
        Assert.False(b.H.Shown || b.H.Open || b.H.Dragging || b.H.Sending);
        Assert.Equal((false, false, false, false), b.H.Fader.State);
        Assert.Equal(0, b.Clock.Pending);
        Assert.Contains("panel closed", b.Said);
        Assert.Contains("gone 1", b.Said);            // hidden, not faded: the feature asked for it
    }

    [Fact]
    public void Muted_keeps_the_number_and_names_the_speaker_for_what_a_click_does()
    {
        var b = new Bench();
        b.Show(level: 40, muted: true);
        Assert.Equal(("40", "Muted", "Muted (volume 40%)", 40, true), (b.H.Reading.Value, b.H.Reading.Label, b.H.Reading.Aria, b.H.Level, b.H.Reading.Muted));
        Assert.Equal("Unmute (mute key)", b.H.GlyphName);
        b.Show(level: 40, seq: 2);
        Assert.Equal("Mute (mute key)", b.H.GlyphName);
        Assert.True(b.H.GlyphLive);
        b.Show("brightness", 70, seq: 3);
        Assert.Equal("Brightness 70%", b.H.GlyphName);
        Assert.False(b.H.GlyphLive);
    }

    [Theory]
    [InlineData("volume", "Volume is unavailable: ")]
    [InlineData("brightness", "Brightness is unavailable: ")]
    public void A_level_that_cannot_be_read_says_why_and_takes_no_click_drag_or_wheel(string kind, string start)
    {
        var b = new Bench();
        b.H.Show(new OsdShow(kind, new VolumeState(false, null, false, "the sidecar did not answer (0x80070005)"), false, false, "test", 1, false));
        Assert.Equal("—", b.H.Reading.Value);
        Assert.StartsWith(start, b.H.Why);
        Assert.EndsWith(".", b.H.Why);
        Assert.DoesNotContain("0x", b.H.Why);
        Assert.False(b.H.GlyphLive);
        b.H.Glyph(); b.H.Step(20); b.H.Wheel(120);
        Assert.Empty(b.Sets);
        Assert.DoesNotContain(b.Said, s => s.StartsWith("level"));
    }

    [Fact]
    public async Task A_drag_sends_one_level_at_a_time_16_ms_apart_and_always_the_last()
    {
        var b = new Bench();
        b.Show();
        b.H.Drag(true);
        b.H.Step(41); b.H.Step(42); b.H.Step(43);
        Assert.Equal(new[] { 41 }, b.Levels);         // one in flight
        Assert.Equal(new[] { "level 41", "level 42", "level 43" }, b.Said.Where(s => s.StartsWith("level")));   // each drawn at once
        b.Waiting.Dequeue().SetResult(b.Took(41));
        await Task.Yield();
        Assert.Equal(new[] { 41 }, b.Levels);         // answered at once, but not 16 ms ago
        Assert.Equal(43, b.H.Level);
        b.Clock.Advance(15); Assert.Equal(new[] { 41 }, b.Levels);
        b.Clock.Advance(1); Assert.Equal(new[] { 41, 43 }, b.Levels);
        b.H.Drag(false);
        Assert.Equal(43, b.H.Level);                  // still on its way
        b.Clock.Advance(5000); Assert.True(b.H.Shown); // and it does not fade under it
        b.Waiting.Dequeue().SetResult(b.Took(44));
        await Task.Yield();
        b.Clock.Advance(16);
        Assert.False(b.H.Sending);
        Assert.Equal(44, b.H.Level);                  // what Windows says it is now
    }

    [Fact]
    public void What_Windows_reads_back_wins_and_a_refusal_springs_back_with_a_reason()
    {
        var b = new Bench();
        b.Show(level: 40);
        b.Answer = (_, _) => b.Took(48);
        b.H.Step(50);
        b.Clock.Advance(16);
        Assert.Equal(48, b.H.Level);
        Assert.Equal("", b.H.Why);
        b.Answer = (_, _) => (false, null, "the sound device went away");
        b.H.Step(90);
        b.Clock.Advance(16);
        Assert.Equal(48, b.H.Level);
        Assert.Equal("Volume did not change: the sound device went away.", b.H.Why);
        b.Answer = (_, _) => b.Took(52);
        b.H.Step(52);
        b.Clock.Advance(16);
        Assert.Equal("", b.H.Why);                    // it took this time: the line goes
    }

    [Theory]
    [InlineData(false, "Mute did not take: Windows said no.")]
    [InlineData(true, "Unmute did not take: Windows said no.")]
    public async Task The_speaker_mutes_at_once_once_and_springs_back_when_refused(bool muted, string why)
    {
        var b = new Bench();
        b.Show(level: 40, muted: muted);
        b.H.Glyph();
        Assert.Equal(!muted, b.H.Reading.Muted);
        Assert.True(b.H.MutePending);
        b.H.Glyph();                                  // a second click while the first is on its way
        Assert.Equal(new[] { ("mute", (object)!muted) }, b.Sets);
        b.Waiting.Dequeue().SetResult((false, null, "Windows said no"));
        await Task.Yield();
        Assert.False(b.H.MutePending);
        Assert.Equal(muted, b.H.Reading.Muted);
        Assert.Equal(why, b.H.Why);
        b.H.Glyph();
        b.Waiting.Dequeue().SetResult(b.Took(40, !muted));
        await Task.Yield();
        Assert.Equal(!muted, b.H.Reading.Muted);
        Assert.Equal("", b.H.Why);
    }

    [Fact]
    public void The_sun_is_no_button()
    {
        var b = new Bench();
        b.Show("brightness", 70);
        b.H.Glyph();
        Assert.Empty(b.Sets);
    }

    [Theory]
    [InlineData("volume", 33, 120, 34)]
    [InlineData("volume", 33, -120, 32)]
    [InlineData("volume", 40, 120, 42)]
    [InlineData("brightness", 40, -120, 38)]
    [InlineData("volume", 99, 120, 100)]
    [InlineData("volume", 1, -120, 0)]
    public void One_notch_is_one_even_step_of_what_it_shows(string kind, int from, int delta, int to)
    {
        var b = new Bench();
        b.Show(kind, from);
        b.H.Wheel(delta);
        Assert.Equal(new[] { (kind, (object)to) }, b.Sets);
        Assert.Contains("level " + to, b.Said);
    }

    [Fact]
    public void The_wheel_at_the_end_sends_nothing_and_a_turning_wheel_keeps_it_up()
    {
        var b = new Bench { Answer = (_, v) => (true, new VolumeState(true, (int)v, false, null), null) };
        b.Show(level: 100);
        b.Clock.Advance(1400);
        b.H.Wheel(120);
        Assert.Empty(b.Sets);
        b.Clock.Advance(1400);
        Assert.DoesNotContain("out 260", b.Said);     // it was turned: the clock began again
        b.H.Wheel(-120);
        b.Clock.Advance(1400);
        Assert.DoesNotContain("out 260", b.Said);
        Assert.Equal(new[] { 98 }, b.Levels);
        b.Clock.Advance(500);
        Assert.Contains("out 260", b.Said);
    }

    [Fact]
    public void A_level_changed_elsewhere_is_drawn_and_starts_the_clock_again_unless_the_pointer_is_on_it()
    {
        var b = new Bench();
        b.Show(level: 40);
        b.Clock.Advance(1400);
        int paints = b.Paints;
        Assert.True(b.Changed(55));
        Assert.Equal(55, b.H.Level);
        Assert.Equal(paints + 1, b.Paints);
        b.Clock.Advance(1400); Assert.DoesNotContain("out 260", b.Said);
        b.H.Fader.Hover(true);
        Assert.True(b.Changed(56));
        Assert.False(b.H.Fader.State.Armed);
        Assert.False(b.Changed(10, "brightness"));    // the other kind is not what is on screen
        Assert.Equal(56, b.H.Level);
    }

    [Fact]
    public void A_reading_never_takes_the_level_from_the_pointer()
    {
        var b = new Bench();
        b.Show(level: 40);
        b.H.Drag(true);
        b.H.Step(60);
        b.Changed(41);
        Assert.Equal(60, b.H.Level);
    }
}
