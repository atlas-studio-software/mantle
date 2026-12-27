using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Osd;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Osd;

// The brightness half of lib/features/osd.js against a fake sidecar: no window of Windows' is moved here.
public class BrightWatchTests
{
    sealed class B
    {
        public readonly FakePlatform P = new();
        public readonly List<string> Lines = new(), Hidden = new();
        public readonly List<VolumeState> Shown = new();
        public bool On = true;
        public string? Kind;
        public int Notes;
        public readonly BrightWatch W;
        public B(bool test = false)
        {
            P.Start();
            P.Answer("osd.qs", "{\"qsOpen\":false}");
            P.Answer("osd.bright", "{\"watching\":true}");
            W = new BrightWatch(P, test, () => On, () => Kind, s => Shown.Add(s), h => Hidden.Add(h), () => Notes++, Lines.Add);
        }
        public Task Ev(string json) { using var d = JsonDocument.Parse(json); return W.OnEventAsync(d.RootElement.Clone()); }
        public FakePlatform.Call[] Watches => P.Calls.Where(c => c.Verb == "osd.bright").ToArray();
    }

    [Fact]
    public async Task On_starts_the_watch_with_8_s_and_off_stops_it_with_2_s_and_says_what_was_put_back()
    {
        var b = new B();
        Assert.Contains("the watch has not started yet", b.W.Note);
        await b.W.SetAsync(true);
        Assert.True(b.W.Watching);
        Assert.Equal((8.0, true), (b.Watches[0].Timeout.TotalSeconds, b.Watches[0].ArgsJson.Contains("\"on\":true") && b.Watches[0].ArgsJson.Contains("\"op\":\"watch\"")));
        Assert.Equal("Brightness keys: Windows’ pop-up is moved off screen as it appears and Mantle’s shows instead", b.W.Note);
        b.P.Answer("osd.bright", "{\"watching\":false,\"restored\":2}");
        await b.W.SetAsync(false);
        Assert.Equal(2.0, b.Watches[1].Timeout.TotalSeconds);
        Assert.Contains(b.Lines, l => l.Contains("put 2 Windows pop-up window(s) back", StringComparison.Ordinal));
        Assert.Contains("Windows’ own pop-up, because switched off", b.W.Note);
    }

    [Theory]
    [InlineData("osd.bright: unknown command", "this sidecar exe predates osd.bright (run npm run build:sidecar)")]
    [InlineData("no answer", "the watch could not start (no answer)")]
    public async Task A_watch_that_cannot_start_says_why_in_the_note(string error, string note)
    {
        var b = new B();
        b.P.Handle("osd.bright", _ => PlatformReply.Fail(PlatformOutcome.Failed, error));
        await b.W.SetAsync(true);
        Assert.False(b.W.Watching);
        Assert.Contains(note, b.W.Note);
        Assert.Equal(1, b.Notes);
    }

    [Fact]
    public async Task A_screen_without_a_brightness_control_is_said_plainly_not_with_Windows_error()
    {
        var b = new B();
        b.P.Answer("osd.bright", "{\"watching\":false,\"reason\":\"WmiMonitorBrightness: Not supported\"}");
        await b.W.SetAsync(true);
        Assert.Contains(BrightWatch.NoControl, b.W.Note);
        Assert.DoesNotContain("Wmi", b.W.Note);
    }

    [Fact]
    public async Task The_newest_switch_wins_over_a_slower_older_answer()
    {
        var b = new B();
        var free = b.P.Hold("osd.bright");
        var first = b.W.SetAsync(true);
        b.P.Answer("osd.bright", "{\"watching\":false}");
        var second = b.W.SetAsync(false);
        free();
        await Task.WhenAll(first, second);
        Assert.False(b.W.Watching);
        Assert.Equal(1, b.Notes);
    }

    [Fact]
    public async Task A_hidden_flyout_shows_the_level_a_missing_level_is_said_and_none_shows_nothing()
    {
        var b = new B();
        await b.W.SetAsync(true);
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"show\",\"flyout\":\"hidden\",\"level\":70}");
        Assert.Equal(new VolumeState(true, 70, false, null), b.Shown.Single());
        Assert.Equal(150, b.P.Calls.Last(c => c.Verb == "osd.qs").Timeout.TotalMilliseconds);
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"show\",\"flyout\":\"hidden\"}");
        Assert.Equal((false, "Windows reported a brightness change without a level"), (b.Shown[1].Ok, b.Shown[1].Reason));
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"show\",\"flyout\":\"none\",\"level\":20}");
        await b.Ev("{\"kind\":\"volume\",\"flyout\":\"hidden\",\"level\":20}");
        Assert.Equal(2, b.Shown.Count);
        Assert.Equal(20, b.W.Level);
    }

    [Fact]
    public async Task A_flyout_that_could_not_be_moved_shows_no_second_popup_and_the_next_good_one_clears_it()
    {
        var b = new B { Kind = "brightness" };
        await b.W.SetAsync(true);
        const string failed = "{\"kind\":\"brightness\",\"flyout\":\"failed\",\"level\":50,\"reason\":\"the window did not move\"}";
        await b.Ev(failed);
        await b.Ev(failed);
        Assert.Empty(b.Shown);
        Assert.Contains("Windows' brightness pop-up could not be hidden", b.Hidden);
        Assert.Contains("because the window did not move", b.W.Note);
        Assert.Single(b.Lines, l => l.Contains("never two pop-ups", StringComparison.Ordinal));   // once per reason, not per step
        b.Kind = "volume"; b.Hidden.Clear();
        await b.Ev(failed);
        Assert.Empty(b.Hidden);                                                                   // the volume pop-up stays
        await b.Ev("{\"kind\":\"brightness\",\"flyout\":\"hidden\",\"level\":52}");
        Assert.Null(b.W.Failed);
        Assert.Single(b.Shown);
    }

    [Fact]
    public async Task Nothing_shows_while_quick_settings_is_open_or_the_feature_is_off()
    {
        var b = new B();
        b.P.Answer("osd.qs", "{\"qsOpen\":true}");
        await b.Ev("{\"kind\":\"brightness\",\"flyout\":\"hidden\",\"level\":50}");
        Assert.Empty(b.Shown);
        Assert.Contains(b.Lines, l => l.Contains("quick-settings panel is open", StringComparison.Ordinal));
        b.P.Answer("osd.qs", "{\"qsOpen\":false}");
        b.On = false;
        await b.Ev("{\"kind\":\"brightness\",\"flyout\":\"hidden\",\"level\":50}");
        Assert.Empty(b.Shown);
        // a check that does not answer never hides the pop-up
        b.On = true;
        b.P.Handle("osd.qs", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer"));
        await b.Ev("{\"kind\":\"brightness\",\"flyout\":\"hidden\",\"level\":50}");
        Assert.Single(b.Shown);
    }

    [Fact]
    public async Task Another_popup_of_that_host_is_counted_by_size_and_a_burst_ends_with_one_line()
    {
        var b = new B();
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"other\",\"w\":300,\"h\":80}");
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"other\",\"w\":300,\"h\":80}");
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"other\"}");
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"end\",\"flyout\":\"hidden\",\"summary\":\"6 shows, all hidden\"}");
        await b.Ev("{\"kind\":\"brightness\",\"phase\":\"end\",\"flyout\":\"none\"}");
        Assert.Empty(b.Shown);
        var s = b.W.StateJson();
        Assert.Equal((3, 2, 2), ((int)s["others"]!, (int)s["otherSizes"]!["300x80"]!, (int)s["sessions"]!));
        Assert.Single(b.Lines, l => l.StartsWith("brightness pop-up: ", StringComparison.Ordinal));
        Assert.Contains("brightness pop-up: 6 shows, all hidden", b.Lines);
    }

    [Fact]
    public async Task A_test_run_says_the_dry_run_and_still_draws()
    {
        var b = new B(test: true);
        await b.W.SetAsync(true);
        await b.Ev("{\"kind\":\"brightness\",\"flyout\":\"dry\",\"level\":33,\"simulated\":true}");
        Assert.Equal(33, b.Shown.Single().Level);
        Assert.Contains(b.Lines, l => l.Contains("would have been moved off screen (simulated)", StringComparison.Ordinal));
        Assert.Contains("dry run", b.W.Note);
    }

    [Fact]
    public async Task Stopping_puts_Windows_popups_back_and_says_when_it_could_not()
    {
        var b = new B();
        await b.W.SetAsync(true);
        b.P.Answer("osd.bright", "{\"watching\":false,\"restored\":1}");
        await b.W.StopAsync();
        await b.W.StopAsync();
        Assert.Equal(2, b.Watches.Length);
        Assert.Contains("\"on\":false", b.Watches[1].ArgsJson);
        Assert.Contains("stop: brightness watch off, 1 window(s) put back", b.Lines);
        await b.Ev("{\"kind\":\"brightness\",\"flyout\":\"hidden\",\"level\":50}");
        await b.W.SetAsync(true);
        Assert.Empty(b.Shown);
        Assert.Equal(2, b.Watches.Length);

        var c = new B();
        c.P.Handle("osd.bright", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 2 s"));
        await c.W.StopAsync();
        Assert.Contains(c.Lines, l => l.Contains("FAILED (no answer in 2 s); the sidecar puts them back", StringComparison.Ordinal));

        var d = new B();
        d.P.SetStatus(PlatformState.Down, "it exited");
        await d.W.StopAsync();
        Assert.Empty(d.Watches);
    }
}
