using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

// lib/features/unfold.test.js busChecks (_unfold-bus.js): the cover another feature asks for.
public class ScreenCoverTests
{
    [Fact]
    public void It_covers_with_a_picture_says_who_and_reveals() => Lab.Run(async l =>
    {
        var seen = new List<CoverState>();
        l.Cover.Changed += seen.Add;
        l.Locked = false;
        var a = await l.Cover.CoverAsync("lookaway");
        Assert.Equal(new CoverAnswer(true), a);
        Assert.Equal((true, "Cover"), (l.W.Up, l.W.Ops()));
        var told = l.W.Last(UnfoldOp.Cover);
        Assert.Equal((192, 120, false), (told.Picture!.Width, told.Grey, told.WasUp));   // it has the picture before it shows
        Assert.Equal(new CoverState(true, true, "lookaway"), l.Cover.State);
        Assert.Equal((16, "covered"), (l.Poll, await l.Phase()));
        Assert.True((await l.Cover.CoverAsync("other")).Already);
        Assert.Equal("lookaway", l.Cover.State.By);
        Assert.False(l.Reader.Made[0].Gone);

        Assert.True((await l.Cover.RevealAsync("lookaway")).Ok);
        await l.Settle();
        Assert.Equal(("Cover,Reveal,Park", false, "idle", 1), (l.W.Ops(), l.W.Up, await l.Phase(), await l.Count("covers")));
        Assert.Equal(new[] { true, false }, seen.Select(s => s.Covered));
        Assert.True(l.Reader.Made[0].Gone);
        Assert.True((await l.Cover.RevealAsync("lookaway")).Already);
        Assert.Equal(0, l.Token);
        Assert.Equal((0, 0), (await l.Count("plays"), await l.Count("skips")));
    }, test: false);

    [Fact]
    public void Every_display_is_covered_with_its_own_picture() => Lab.Run(async l =>
    {
        l.W.Change(l.W.Displays[0], new UnfoldDisplay("2", 192, -20, 256, 144));
        await l.Pass(400);
        l.Locked = false;
        Assert.True((await l.Cover.CoverAsync("lookaway")).Ok);
        var told = l.W.Orders.Where(o => o.Op == UnfoldOp.Cover).ToDictionary(o => o.Display, o => (o.Picture!.Width, o.Picture.Height));
        Assert.Equal(((192, 108), (256, 144), 2), (told["1"], told["2"], told.Count));
        Assert.True((await l.Cover.RevealAsync("lookaway")).Ok);
        await l.Settle();
        Assert.Equal(("Cover,Reveal,Park", "Cover,Reveal,Park", false), (l.W.Ops("1"), l.W.Ops("2"), l.W.Up));
    }, test: false);

    [Fact]
    public void Two_asks_at_once_are_one_cover_and_two_reveals_one_reveal() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Cover); l.W.Mute.Add(UnfoldOp.Reveal);
        var a = l.Cover.CoverAsync("one"); var b = l.Cover.CoverAsync("two");
        await l.Settle();
        l.W.Answer(UnfoldOp.Cover);
        Assert.True((await a).Ok && (await b).Ok);
        var c = l.Cover.RevealAsync("one"); var d = l.Cover.RevealAsync("two");
        await l.Settle();
        l.W.Answer(UnfoldOp.Reveal);
        Assert.True((await c).Ok && (await d).Ok);
        await l.Settle();
        Assert.Equal("Cover,Reveal,Park", l.W.Ops());
    });

    [Fact]
    public void Any_input_reveals_it() => Lab.Run(async l =>
    {
        await l.Cover.CoverAsync("lookaway");
        await l.Input();
        Assert.Equal((false, false), (l.W.Up, l.Cover.State.Covered));
    }, test: false, before: l => l.Locked = false);

    [Fact]
    public void After_15_minutes_it_reveals_itself() => Lab.Run(async l =>
    {
        await l.Cover.CoverAsync("lookaway");
        await l.Pass(UnfoldTimes.CoverMax - 100);
        Assert.True(l.W.Up);
        await l.Pass(100);
        Assert.Equal((false, 0), (l.W.Up, l.W.Vanishes));
        Assert.Single(l.Lines("the screen cover was up for 15 minutes and was revealed"));
    });

    [Fact]
    public void Its_asker_gone_it_is_revealed() => Lab.Run(async l =>
    {
        using var life = new CancellationTokenSource();
        Assert.True((await l.Cover.CoverAsync("lookaway", life.Token)).Ok);
        life.Cancel();
        await l.Settle();
        Assert.Equal((false, false), (l.W.Up, l.Cover.State.Covered));
        Assert.Contains("stopped", (await l.Cover.CoverAsync("lookaway", life.Token)).Reason);

        // Revealed before its asker stopped: the next one's cover is not touched.
        using var first = new CancellationTokenSource();
        await l.Cover.CoverAsync("lookaway", first.Token);
        await l.Cover.RevealAsync("lookaway");
        await l.Cover.CoverAsync("other");
        first.Cancel();
        await l.Settle();
        Assert.True(l.Cover.State.Covered);
    });

    [Fact]
    public void A_reveal_nobody_draws_still_hides_it() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Reveal);
        await l.Cover.CoverAsync("lookaway");
        var r = l.Cover.RevealAsync("lookaway");
        await l.Pass(UnfoldTokens.RevealMs + UnfoldTimes.RevealPad);
        Assert.Equal((new CoverAnswer(true, Note: "the overlay did not answer in time and was hidden"), false), (await r, l.W.Up));
    });

    [Fact]
    public void The_unfold_switched_off_still_covers() => Lab.Run(async l =>
    {
        l.R.Host.SetEnabled("unfold", false, "unit");
        await l.Settle();
        Assert.True((await l.Cover.CoverAsync("lookaway")).Ok);
    });

    [Fact]
    public void Locked_or_without_a_picture_or_a_window_it_says_why_and_shows_nothing() => Lab.Run(async l =>
    {
        await l.Lock();
        Assert.Equal("the screen is off or locked, so there is nothing to cover", (await l.Cover.CoverAsync("lookaway")).Reason);
        await l.Unlock();
        int shows = l.W.Shows;
        l.R.Platform.Handle("backdrop", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no screen"));
        Assert.Equal("the screen could not be covered: the picture of the screen failed (no screen)", (await l.Cover.CoverAsync("lookaway")).Reason);
        Assert.Single(l.Lines("the screen cover was not shown: the picture of the screen failed (no screen)"));
        l.W.Dead = true;
        int syncs = l.W.Syncs;
        Assert.Equal("the screen cover has no window to show (the overlay is being made again)", (await l.Cover.CoverAsync("lookaway")).Reason);
        Assert.Equal((shows, false, "idle", syncs + 1), (l.W.Shows, l.Cover.State.Covered, await l.Phase(), l.W.Syncs));
    });

    [Fact]
    public void Windows_that_fail_or_stay_silent_uncover_and_one_of_two_is_said() => Lab.Run(async l =>
    {
        l.W.Say = (_, o) => o.Op == UnfoldOp.Cover ? UnfoldAnswer.Failed("the picture could not be drawn") : UnfoldAnswer.Done;
        Assert.Equal("the screen could not be covered: the picture could not be drawn", (await l.Cover.CoverAsync("lookaway")).Reason);
        Assert.False(l.W.Up);
        l.W.Say = FakeWindows.Usual;
        l.W.Mute.Add(UnfoldOp.Cover);
        var a = l.Cover.CoverAsync("lookaway");
        await l.Pass(UnfoldTokens.FoldMs + UnfoldTimes.PlayPad);
        Assert.Equal(("the screen could not be covered: the overlay did not answer", false), ((await a).Reason, l.W.Up));
        l.W.Mute.Clear();
        l.W.Change(l.W.Displays[0], new UnfoldDisplay("2", 192, 0, 100, 100));
        await l.Pass(400);
        l.W.Say = (d, _) => d.Id == "2" ? UnfoldAnswer.Failed("no") : UnfoldAnswer.Done;
        Assert.Equal("1 of 2 displays could not be covered", (await l.Cover.CoverAsync("lookaway")).Partial);
    });

    [Fact]
    public void Revealed_before_it_sat_blurred_the_ask_is_told() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Cover);
        var a = l.Cover.CoverAsync("lookaway");
        await l.Settle();
        await l.Input();
        Assert.Equal((false, "it was revealed before it sat blurred (any key or mouse input reveals it)"), ((await Late(l, a)).Ok, (await a).Reason));
        Assert.False(l.W.Up);
    }, test: false, before: l => l.Locked = false);

    static async Task<CoverAnswer> Late(Lab l, Task<CoverAnswer> a) { l.W.Answer(UnfoldOp.Cover); await l.Settle(); return await a; }

    [Fact]
    public void A_lock_while_covered_drops_it_and_arms() => Lab.Run(async l =>
    {
        await l.Cover.CoverAsync("lookaway");
        await l.Lock();
        Assert.Equal(("armed", false, "Cover,Park,Arm"), (await l.Phase(), l.Cover.State.Covered, l.W.Ops()));
    });

    [Fact]
    public void A_window_dying_while_covered_drops_it_and_it_can_be_covered_again() => Lab.Run(async l =>
    {
        await l.Cover.CoverAsync("lookaway");
        l.W.Die("the unfold overlay's window died (gone)");
        await l.Settle();
        Assert.Equal((false, "idle"), (l.Cover.State.Covered, await l.Phase()));
        await l.Pass(1500);
        Assert.True((await l.Cover.CoverAsync("lookaway")).Ok);
    });

    [Fact]
    public void A_cover_ends_a_play_and_a_cover_during_a_reveal_covers_again() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Play); l.W.Mute.Add(UnfoldOp.Reveal);
        await l.Lock();
        await l.Unlock();
        Assert.True((await l.Cover.CoverAsync("lookaway")).Ok);
        Assert.Contains("ended early by a cover", Assert.Single(l.Lines("unfolded after")));
        _ = l.Cover.RevealAsync("lookaway");
        Assert.True((await l.Cover.CoverAsync("lookaway")).Ok);
        await l.Pass(2000);
        Assert.Equal((true, "covered"), (l.W.Up, await l.Phase()));
    });

    [Fact]
    public void Stopped_or_resting_it_is_uncovered_and_says_so_and_it_is_back_after() => Lab.Run(async l =>
    {
        await l.Cover.CoverAsync("lookaway");
        await l.R.Host.RestAllAsync("a game runs");
        await l.Settle();
        Assert.Equal((false, new CoverState(false, false, null, ScreenCover.None)), (l.W.Up, l.Cover.State));
        Assert.Equal(ScreenCover.None, (await l.Cover.CoverAsync("lookaway")).Reason);
        Assert.Equal(ScreenCover.None, (await l.Cover.RevealAsync("lookaway")).Reason);
        await l.R.Host.WakeAllAsync("the game ended");
        await l.Settle();
        Assert.True((await l.Cover.CoverAsync("lookaway")).Ok);
    });

    [Fact]
    public void A_dead_feature_does_not_keep_the_cover_up() => Lab.Run(async l =>
    {
        await l.Cover.CoverAsync("lookaway");
        l.W.Hung = true;
        l.W.Mute.Add(UnfoldOp.Reveal);
        _ = l.Cover.RevealAsync("lookaway");
        await l.Pass(UnfoldTokens.RevealMs + UnfoldTimes.RevealPad + 2 * UnfoldTimes.FusePad + 100);
        Assert.Equal((false, 1), (l.W.Up, l.W.Vanishes));
    });
}
