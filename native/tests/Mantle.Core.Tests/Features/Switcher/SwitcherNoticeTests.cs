using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.WindowList;
using Xunit;

namespace Mantle.Core.Tests.Features.Switcher;

// The "could not switch" notice: lib/switcher.js notice, hideNotice, onActivated (SWI-113, SWI-118, SWI-119, SWI-121).
public class SwitcherNoticeTests
{
    sealed class Fake : ISwitcherOverlay
    {
        public bool Alive { get; set; } = true;
        public double Scale = 1;
        public string? PlaceFails;
        public double Room => 0;
        public readonly List<string> Calls = new();
        public readonly List<object> Sent = new();
        public string? Place(int x, int y, int w, int h, bool show) { Calls.Add($"place {x},{y} {w}x{h}{(show ? " show" : "")}"); return PlaceFails; }
        public void Send(string name, object payload) { Calls.Add("send " + name); Sent.Add(payload); }
        public ThumbResult SyncThumbs(IReadOnlyList<PreviewBox> boxes, double dpr, int x, int y) => new(true, null, boxes.Count);
        public void ClearThumbs(string why) { }
        public double ScaleFor(PhysRect mon) => Scale;
        public IReadOnlyList<PhysRect> Displays => new[] { new PhysRect(0, 0, 1920, 1080), new PhysRect(1920, 0, 2560, 1440) };
        public PhysRect PrimaryMon => new(0, 0, 1920, 1080);
        public PhysRect PrimaryWork => new(0, 0, 1920, 1040);
    }

    static (Fake W, SwitcherSessions S, List<string> Log) Make(bool test = false)
    {
        var w = new Fake();
        var log = new List<string>();
        return (w, new SwitcherSessions(w, test, (_, _) => { }, log.Add), log);
    }

    static JsonElement Open(long seq, string mon = "{\"x\":0,\"y\":0,\"w\":1920,\"h\":1080}") => JsonDocument.Parse(
        $"{{\"op\":\"open\",\"seq\":{seq},\"sel\":0,\"list\":[{{\"hwnd\":7,\"title\":\"One\",\"pid\":3}}],\"mon\":{mon},\"work\":{mon}}}").RootElement.Clone();

    static readonly NoticeText Text = new("Windows wouldn't bring Editor to the front.", "Click it on the taskbar to switch to it.");

    [Fact]
    public void It_is_drawn_parked_first_and_comes_on_screen_only_once_drawn()
    {
        var (w, s, log) = Make();
        Assert.Null(s.ShowNotice(Text, null, 1000, true, null));
        Assert.DoesNotContain(w.Calls, c => c.Contains("show"));
        var m = Assert.IsType<SwitcherNoticeMsg>(Assert.Single(w.Sent));
        Assert.Equal((Text.Title, Text.Text, 496.0, 140.0), (m.Title, m.Text, m.WinW, m.WinH));
        Assert.Equal(new PhysRect(712, 820, 496, 140), m.Rect);                      // centred; 120 above the bottom
        Assert.StartsWith("waiting: ", s.NoticePainted(m.Id, 300, 140));             // not that size yet
        Assert.False(s.Notice.Shown);
        Assert.Null(s.NoticePainted(m.Id, 496, 140));
        Assert.Equal("place 712,820 0x0 show", w.Calls.Last());
        Assert.Equal((m.Id, true), s.Notice);
        Assert.Empty(log);
    }

    [Fact]
    public void It_goes_on_the_monitor_the_failed_Alt_Tab_was_on_at_that_monitors_scale()
    {
        var (w, s, _) = Make();
        w.Scale = 1.5;
        s.Open(Open(4, "{\"x\":1920,\"y\":0,\"w\":2560,\"h\":1440}"), 0, true, null);
        s.Commit(4, "altUp", 50);
        Assert.True(s.Activated(new ActivatedEvent(4, false, "altUp", Cause: "refused"), out var on));
        Assert.Equal(new PhysRect(1920, 0, 2560, 1440), on);
        s.ShowNotice(Text, on, 60, true, null);
        var m = w.Sent.OfType<SwitcherNoticeMsg>().Single();
        Assert.Equal(new PhysRect(1920 + (2560 - 744) / 2, 1440 - 210 - 180, 744, 210), m.Rect);
    }

    [Fact]
    public void It_goes_by_itself_after_four_and_a_half_seconds()
    {
        var (w, s, _) = Make();
        s.ShowNotice(Text, null, 1000, true, null);
        s.NoticePainted(s.Notice.Id, 496, 140);
        Assert.Equal(5500, s.NoticeHideAt);
        s.Tick(5499, () => null);
        Assert.True(s.NoticeUp);
        s.Tick(5500, () => null);
        Assert.False(s.NoticeUp);
        Assert.Equal("send switcher.notice.end", w.Calls.Last());
        Assert.DoesNotContain("show", w.Calls[^2]);                                  // off screen before it empties
        Assert.Equal("it has been up long enough", w.Sent.OfType<SwitcherNoticeEndMsg>().Single().Why);
    }

    [Fact]
    public void A_newer_one_replaces_it_and_a_late_drawing_of_the_old_one_shows_nothing()
    {
        var (w, s, _) = Make();
        s.ShowNotice(Text, null, 0, true, null);
        long first = s.Notice.Id;
        s.ShowNotice(new NoticeText("second", null), null, 10, true, null);
        Assert.NotEqual(first, s.Notice.Id);
        Assert.Equal("a newer notice", w.Sent.OfType<SwitcherNoticeEndMsg>().Single().Why);
        Assert.Equal("stale", s.NoticePainted(first, 496, 140));
        Assert.DoesNotContain(w.Calls, c => c.Contains("show"));
    }

    [Fact]
    public void An_Alt_Tab_takes_it_down_at_once_and_is_drawn_in_its_place()
    {
        var (w, s, _) = Make();
        s.ShowNotice(Text, null, 0, true, null);
        s.NoticePainted(s.Notice.Id, 496, 140);
        s.Open(Open(2), 100, true, null);
        Assert.False(s.NoticeUp);
        int end = w.Calls.IndexOf("send switcher.notice.end"), open = w.Calls.IndexOf("send switcher.session");
        Assert.True(end >= 0 && end < open);
    }

    [Theory]
    [InlineData("dead", "there is no switcher window")]
    [InlineData("test", "test mode")]
    [InlineData("open", "an Alt+Tab is open")]
    [InlineData("page", "the window is loading")]
    public void When_it_cannot_be_shown_one_line_says_why_and_never_the_title(string how, string why)
    {
        var (w, s, log) = Make(test: how == "test");
        if (how == "dead") w.Alive = false;
        if (how == "open") s.Open(Open(1), 0, true, null);
        Assert.Equal(why, s.ShowNotice(Text, null, 0, how != "page", how == "page" ? "the window is loading" : null));
        Assert.False(s.NoticeUp);
        Assert.Equal($"a \"could not switch\" notice was not shown ({why})", Assert.Single(log));
        Assert.Empty(w.Sent.OfType<SwitcherNoticeMsg>());
    }

    [Fact]
    public void A_window_that_will_not_be_placed_leaves_no_notice_behind()
    {
        var (w, s, log) = Make();
        w.PlaceFails = "Windows refused";
        Assert.NotNull(s.ShowNotice(Text, null, 0, true, null));
        Assert.False(s.NoticeUp);
        w.PlaceFails = null;
        s.ShowNotice(Text, null, 0, true, null);
        w.PlaceFails = "Windows refused";
        s.NoticePainted(s.Notice.Id, 496, 140);
        Assert.False(s.NoticeUp);
        Assert.Contains(log, l => l.Contains("not shown (Windows refused)"));
        Assert.DoesNotContain(log, l => l.Contains("Editor"));
    }

    [Fact]
    public void Putting_everything_away_takes_it_too_and_hiding_twice_is_nothing()
    {
        var (_, s, _) = Make();
        s.ShowNotice(Text, null, 0, true, null);
        s.EndAll("quitting", 5);
        Assert.False(s.NoticeUp);
        Assert.False(s.HideNotice("again"));
    }

    [Fact]
    public void A_pinned_app_is_called_what_the_bar_calls_it_and_any_other_app_is_not()
    {
        TaskItem It(string name, string kind, string hwnd) => new(name, name, kind, null, null, null, null, new[] { new TaskWindow(hwnd, 1, "a title", false, false) });
        var bar = new TaskList(true, null, new[] { It("Editor", "pinned", "7"), It("Other", "running", "8") });
        Assert.Equal("Editor", SwitcherWords.PinnedName(bar, "7"));
        Assert.Null(SwitcherWords.PinnedName(bar, "8"));
        Assert.Null(SwitcherWords.PinnedName(TaskList.Empty, "7"));
    }
}
