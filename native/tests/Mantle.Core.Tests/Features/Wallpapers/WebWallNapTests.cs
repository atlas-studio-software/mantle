using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Wallpapers.Web;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>A held web wallpaper goes to sleep behind a picture of itself, and nothing on the desktop changes.</summary>
public class WebWallNapTests
{
    sealed class Bed : IWebWallBed
    {
        public readonly List<string> Did = new();
        public Action<bool>? Then;
        public void Cover(Action<bool> then) { Did.Add("cover"); Then = then; }
        public void Sleep() => Did.Add("sleep");
        public void Wake() => Did.Add("wake");
        public void Uncover() => Did.Add("uncover");
    }

    sealed class Timers
    {
        readonly List<(TimeSpan Wait, Action Then, Off Off)> _all = new();
        sealed class Off : IDisposable { public bool Gone; public void Dispose() => Gone = true; }
        public IDisposable After(TimeSpan wait, Action then) { var o = new Off(); _all.Add((wait, then, o)); return o; }
        public int Count => _all.Count(t => !t.Off.Gone);
        public TimeSpan Fire() { var t = _all.Single(x => !x.Off.Gone); t.Off.Gone = true; t.Then(); return t.Wait; }
    }

    static (Bed, Timers, WebWallNap) New() { var (b, t) = (new Bed(), new Timers()); return (b, t, new WebWallNap(b, t.After)); }

    [Fact]
    public void A_held_page_sleeps_behind_its_picture_and_is_awake_before_the_picture_goes()
    {
        var (bed, time, nap) = New();
        nap.Rest(true); nap.Rest(true);
        Assert.Equal(WebWallNap.SleepAfter, time.Fire());
        Assert.False(nap.Asleep);
        bed.Then!(true);
        Assert.True(nap.Asleep);
        Assert.Equal(0, time.Count);   // asleep, nothing of Mantle's runs either
        nap.Rest(false);
        Assert.Equal(new[] { "cover", "sleep", "wake" }, bed.Did);
        Assert.Equal(WebWallNap.UncoverAfter, time.Fire());
        Assert.Equal("uncover", bed.Did.Last());
        Assert.Equal((false, 0), (nap.Asleep, time.Count));
    }

    [Fact]
    public void A_short_hold_costs_nothing()
    {
        var (bed, time, nap) = New();
        nap.Rest(true); nap.Rest(false);
        Assert.Equal((0, 0), (time.Count, bed.Did.Count));
    }

    [Fact]
    public void Without_a_picture_it_stays_awake_and_is_not_asked_again()
    {
        var (bed, time, nap) = New();
        nap.Rest(true); time.Fire(); bed.Then!(false);
        Assert.False(nap.Asleep);
        Assert.Equal((0, "cover"), (time.Count, bed.Did.Single()));
        nap.Rest(false);
        Assert.Single(bed.Did);
    }

    [Fact]
    public void A_picture_that_comes_too_late_is_taken_away_again()
    {
        var (bed, time, nap) = New();
        nap.Rest(true); time.Fire(); nap.Rest(false);
        bed.Then!(true);
        Assert.Equal(new[] { "cover", "uncover" }, bed.Did);
        Assert.False(nap.Asleep);
    }

    [Fact]
    public void A_setting_changed_in_its_sleep_is_seen_and_then_it_sleeps_again()
    {
        var (bed, time, nap) = New();
        nap.Touched();
        Assert.Equal(0, time.Count);   // one that runs shows it by itself
        nap.Rest(true); time.Fire(); bed.Then!(true);
        nap.Touched();
        Assert.Equal(new[] { "cover", "sleep", "wake" }, bed.Did);
        // the old picture goes first, or the change would not be seen
        Assert.Equal(WebWallNap.UncoverAfter, time.Fire());
        Assert.Equal(WebWallNap.SleepAfter, time.Fire());
        bed.Then!(true);
        Assert.Equal(new[] { "uncover", "cover", "sleep" }, bed.Did.Skip(3));
        Assert.True(nap.Asleep);
    }

    [Fact]
    public void Held_again_while_it_wakes_up_it_still_goes_to_sleep()
    {
        var (bed, time, nap) = New();
        nap.Rest(true); time.Fire(); bed.Then!(true);
        nap.Rest(false); nap.Rest(true);
        Assert.Equal(1, time.Count);
        time.Fire(); time.Fire(); bed.Then!(true);
        Assert.Equal(new[] { "cover", "sleep", "wake", "uncover", "cover", "sleep" }, bed.Did);
        Assert.Equal((true, 0), (nap.Asleep, time.Count));
    }

    [Fact]
    public void One_that_is_gone_does_nothing_more()
    {
        var (bed, time, nap) = New();
        nap.Rest(true); time.Fire(); nap.Dispose(); bed.Then!(true); nap.Rest(false); nap.Touched();
        Assert.Equal((0, "cover"), (time.Count, bed.Did.Single()));
        (bed, time, nap) = New();
        nap.Rest(true); nap.Dispose();
        Assert.Equal(0, time.Count);
    }

    [Fact]
    public void Its_card_says_why_in_plain_words()
    {
        Assert.Equal(WebWallWords.NoRuntime, WebWallWords.Start(unchecked((int)0x80070002)));
        Assert.Equal(WebWallWords.TooOld, WebWallWords.Start(unchecked((int)0x80004002)));
        Assert.Equal(WebWallWords.NotStarted, WebWallWords.Start(unchecked((int)0x80004005)));
        Assert.Equal("the desktop page stopped while drawing it (it ran out of memory); choosing it again restarts it", WebWallWords.Stopped("OutOfMemory"));
        foreach (string r in new[] { "Crashed", "Terminated", "LaunchFailed", "Unexpected", "", "7" })
            Assert.Matches(@"^the desktop page stopped while drawing it \([a-z ]+\); choosing it again restarts it$", WebWallWords.Stopped(r));
    }
}
