using System;
using System.Collections.Generic;
using System.Diagnostics;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Logging;

// NOTE-906..911 (lib/features/_open-timing.js): one truthful line per open of Settings or Task Manager.
public class OpenTimingTests
{
    sealed class Kit
    {
        public double Now;
        public bool OnScreen = true;
        public readonly List<string> Lines = new();
        public readonly OpenTiming T;
        public Kit() => T = new OpenTiming(Lines.Add, Ticks);
        public long Ticks() => (long)Math.Round(Now * Stopwatch.Frequency / 1000);
        public void Start(bool warm = false, string where = "", bool loading = false, bool test = false) => T.Start(Ticks(), warm, "Win+I", where, loading, test);
        public void Shown(double at) { Now = at; T.Shown(); }
        public void Frame(double at) { Now = at; T.Frame(() => OnScreen); }
        public void Rows(double at) { Now = at; T.Rows(); }
        public void TimedOut(double at) { Now = at; T.TimedOut(() => OnScreen); }
    }

    [Fact]
    public void NOTE906_one_line_per_open_written_only_when_the_frame_and_the_rows_are_there()
    {
        var k = new Kit();
        k.Start(where: " at power");
        k.Shown(120); k.Frame(130); k.Frame(146);
        Assert.Empty(k.Lines);
        k.Rows(210);
        Assert.Equal("opened (cold) via Win+I at power: shown 120, painted 146, interactive 210 ms", Assert.Single(k.Lines));
        k.Rows(300); k.Frame(310); k.TimedOut(5000); k.T.Gone();
        Assert.Single(k.Lines);
    }

    [Fact]
    public void NOTE906_a_failed_open_leaves_the_word_to_its_own_line()
    {
        var k = new Kit();
        k.Start(); k.T.Failed(); k.T.Gone(); k.TimedOut(6000);
        Assert.Empty(k.Lines);
        Assert.False(k.T.Open);
    }

    [Fact]
    public void NOTE907_the_times_count_from_the_trigger_and_interactive_is_never_before_painted()
    {
        var k = new Kit { Now = 1000 };
        long trigger = k.Ticks();
        k.Now = 1040;                                    // the UI thread was busy for 40 ms first
        k.T.Start(trigger, false, "the launcher");
        k.Rows(1050); k.Shown(1060); k.Shown(1500);
        k.Now = 1070; k.T.Frame(() => throw new InvalidOperationException("asked before the window's own frame was through"));
        Assert.Empty(k.Lines);                           // one frame is not yet a drawn one
        k.Frame(1086);
        Assert.Equal("opened (cold) via the launcher: shown 60, painted 86, interactive 86 ms", Assert.Single(k.Lines));
    }

    [Theory]
    [InlineData(false, false, "opened (cold) via Win+I: ")]
    [InlineData(true, false, "opened (warm) via Win+I: ")]
    [InlineData(true, true, "opened (warm, still loading) via Win+I: ")]
    public void NOTE908_a_window_made_now_is_cold_and_a_kept_one_warm(bool warm, bool loading, string head)
    {
        var k = new Kit();
        k.Start(warm, loading: loading); k.Shown(5); k.Rows(6); k.Frame(7); k.Frame(8);
        Assert.StartsWith(head, Assert.Single(k.Lines));
    }

    [Fact]
    public void NOTE909_a_window_that_is_not_on_screen_by_its_first_frame_is_said_so()
    {
        const string not = "opened (cold) via Win+I, but it is NOT on screen (hidden, minimised or closed before its first frame): shown ";
        var k = new Kit { OnScreen = false };
        k.Start(); k.Shown(50); k.Frame(60); k.Frame(70);
        k.Now = 100; k.Start(); k.Shown(130); k.T.Gone();          // closed before a frame
        k.Now = 200; k.Start(); k.Shown(210); k.TimedOut(5210);
        k.Now = 9000; k.Start(); k.T.Gone();                       // never shown
        Assert.Equal(new[] { not + "50 ms", not + "30 ms", not + "10 ms", not + "never" }, k.Lines);
    }

    [Fact]
    public void NOTE910_what_did_not_come_is_unknown_never_a_number()
    {
        var k = new Kit();
        k.Start(); k.Shown(10); k.Frame(20); k.Frame(30); k.TimedOut(3030);
        k.Now = 0; k.Start(); k.Shown(10); k.TimedOut(5010);
        k.Now = 0; k.Start(); k.Shown(10); k.Frame(20); k.Frame(30); k.T.Gone();
        Assert.Equal(new[] {
            "opened (cold) via Win+I: shown 10, painted 30, interactive unknown (rows not drawn within 3 s) ms",
            "opened (cold) via Win+I: shown 10 ms, painted unknown (no frame within 5000 ms)",
            "opened (cold) via Win+I: shown 10, painted 30, interactive unknown (closed before its rows were drawn) ms",
        }, k.Lines);
    }

    [Fact]
    public void NOTE911_a_test_run_is_timed_whole_and_says_that_nobody_saw_it()
    {
        var k = new Kit();
        k.Start(test: true); k.Shown(10); k.Rows(11); k.Frame(20); k.Frame(30);
        Assert.Equal("opened (cold) via Win+I (test: invisible): shown 10, painted 30, interactive 30 ms", Assert.Single(k.Lines));
    }
}
