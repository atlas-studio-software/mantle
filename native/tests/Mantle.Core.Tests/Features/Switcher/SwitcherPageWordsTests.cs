using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.WindowList;
using Xunit;

namespace Mantle.Core.Tests.Features.Switcher;

// What the Alt+Tab panel says by itself (SWI-081, SWI-084, SWI-090, SWI-091; ui/switcher/switcher.js WORDS, plainThumb, setFoot).
public class SwitcherPageWordsTests
{
    const string Closed = "This window has closed", Refused = "Windows doesn't let Mantle preview this window", Out = "Windows is keeping this window out of sight, so there is no preview",
        NoSize = "This window has no size right now, so there is no preview", Else = "Windows didn't give Mantle a preview of this window";

    /// Every reason the preview code gives (Thumbs.Sync), with what the tile says for it.
    public static TheoryData<string?, string> Reasons() => new() {
        { "this window has closed", Closed },
        { "no picture: " + Previews.HrWords(unchecked((int)0x80070006)), Closed },
        { "no picture: " + Previews.HrWords(unchecked((int)0x80070005)), Refused },
        { "no picture: " + Previews.CloakWho(1), Out },
        { "no picture: " + Previews.CloakWho(2), Out },
        { "no picture: " + Previews.CloakWho(4), Out },
        { "no picture: " + Previews.CloakWho(8), Out },
        { "the card measured no room for a picture", NoSize },
        { "no picture: DWM reports the window as 0 x 0, so there is nothing to draw", NoSize },
        { "no picture: " + Previews.HrWords(unchecked((int)0x80070057)), Else },
        { "no picture: " + Previews.HrWords(unchecked((int)0x80263001)), Else },
        { "no picture: " + Previews.HrWords(unchecked((int)0x8000FFFF)), Else },
        { "the card has no window handle", Else },
        { "no live picture: the switcher has no window to draw previews into", Else },
        { "", Else }, { null, Else },
    };

    [Theory, MemberData(nameof(Reasons))]
    public void A_window_without_a_picture_says_why_in_plain_words(string? reason, string says) => Assert.Equal(says, SwitcherPageWords.Thumb(reason));

    static SwitcherThumbsMsg Thumbs(bool ok, string? reason, params bool[] each) =>
        new(1, ok, reason, each.Count(x => x), each.Select((x, i) => new ThumbState("" + (i + 1), x, x ? null : "this window has closed")).ToList());

    [Fact]
    public void The_foot_speaks_of_previews_only_when_none_came_or_they_sit_off_their_tiles()
    {
        Assert.Equal("Previews aren't available right now", SwitcherPageWords.ThumbsFoot(Thumbs(false, "there is no switcher window")));
        Assert.Equal("Previews aren't available right now", SwitcherPageWords.ThumbsFoot(Thumbs(true, null, false, false)));
        Assert.Equal("Previews may sit a little off their tiles", SwitcherPageWords.ThumbsFoot(Thumbs(true, "the panel moved while they were placed", true, true)));
        Assert.Null(SwitcherPageWords.ThumbsFoot(Thumbs(true, null, true, false)));   // one is missing: its own tile says so
        Assert.Null(SwitcherPageWords.ThumbsFoot(Thumbs(true, null, true, true)));
        Assert.Null(SwitcherPageWords.ThumbsFoot(Thumbs(true, null)));
        Assert.Null(SwitcherPageWords.ThumbsFoot(new SwitcherThumbsMsg(1, true, null, 2)));
    }

    [Fact]
    public void The_foot_joins_what_is_not_as_it_should_be_in_one_order_and_forgets_it_when_it_is_over()
    {
        var foot = new SwitcherFoot();
        Assert.Equal("", foot.Line);
        foot.Set("rows", "3 more below"); foot.Set("order", SwitcherPageWords.ScreenOrder); foot.Set("thumbs", SwitcherPageWords.NoPreviews); foot.Set("click", SwitcherPageWords.ClickFailed);
        Assert.Equal("That click didn't switch. Let go of Alt to switch instead. · Previews aren't available right now · Shown in screen order, not most recent first · 3 more below", foot.Line);
        foot.Set("thumbs", null); foot.Set("rows", "3 more above");   // the previews came back, the rows moved on
        Assert.Equal("That click didn't switch. Let go of Alt to switch instead. · Shown in screen order, not most recent first · 3 more above", foot.Line);
        foot.Clear();
        Assert.Equal("", foot.Line);
    }

    [Fact]
    public void Rows_that_do_not_fit_are_counted_above_and_below()
    {
        const int n = 40;
        var lay = SwitcherLayout.Layout(n, 1366, 728);
        Assert.True(lay.Scroll);
        int hidden = lay.Rows - lay.VisibleRows, below = n - lay.VisibleRows * lay.Cols;
        Assert.Equal($"{below} more below", SwitcherPageWords.More(lay, 0, n));
        Assert.Equal($"{hidden * lay.Cols} more above", SwitcherPageWords.More(lay, hidden, n));
        if (hidden > 1) Assert.Equal($"{lay.Cols} more above, {below - lay.Cols} more below", SwitcherPageWords.More(lay, 1, n));
        Assert.Null(SwitcherPageWords.More(SwitcherLayout.Layout(3, 1366, 728), 0, 3));
    }

    [Fact]
    public void Nothing_the_panel_can_say_is_jargon()
    {
        var banned = new Regex(@"sidecar|hwnd|\bDWM|HRESULT|0x[0-9a-f]|E_[A-Z]|undefined|\bnull\b|NaN|cloak|handle|\berror\b|\d{4,}", RegexOptions.IgnoreCase);
        Assert.Matches(banned, Previews.HrWords(unchecked((int)0x80070006)));   // the reasons themselves are: they are for the log
        var all = new List<string> { SwitcherPageWords.Empty, SwitcherPageWords.Untitled, SwitcherPageWords.Hung, SwitcherPageWords.Minimized, SwitcherPageWords.NoPreviews, SwitcherPageWords.Offset, SwitcherPageWords.ScreenOrder, SwitcherPageWords.ClickFailed };
        all.AddRange(Reasons().Select(r => SwitcherPageWords.Thumb((string?)((object?[])r)[0])));
        foreach (var words in all) Assert.DoesNotMatch(banned, words);
    }
}
