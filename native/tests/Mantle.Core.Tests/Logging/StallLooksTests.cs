using System.Linq;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Logging;

/// <summary>The start-up stall meter's arithmetic: which part of a stall is the PC's, which had no processor to give, and which is Mantle's.</summary>
public class StallLooksTests
{
    /// One look every 20 ms from 100 ms on, R ready, B blocked, ? unknown.
    static StallLook[] Looks(string s) => s.Select((c, i) => new StallLook(100 + 20 * i, c == 'R' ? StallThread.Ready : c == 'B' ? StallThread.Blocked : StallThread.Unknown, c == 'B' ? 6 : -1)).ToArray();
    static double None(double held, double cpu, string looks, double paused = 0) => StallLooks.NoProcessorMs(held, cpu, paused, Looks(looks));

    [Fact]
    public void A_blocked_thread_had_no_use_for_a_processor()
    {
        Assert.Equal(0, None(400, 5, new string('B', 15)));
        Assert.Equal(StallVerdict.Held, StallLooks.Judge(400, 0, 250));
    }

    [Fact]
    public void A_computing_thread_had_its_processor()
    {
        double none = None(400, 390, new string('R', 15));
        Assert.Equal(0, none);
        Assert.Equal(StallVerdict.Held, StallLooks.Judge(400, none, 250));
    }

    [Fact]
    public void A_starved_thread_is_not_judged_and_its_first_100_ms_stay_its_own()
    {
        double none = None(400, 20, new string('R', 15));                        // 300 ms ready, 20 of them run
        Assert.Equal(280, none);
        Assert.Equal(StallVerdict.NotJudged, StallLooks.Judge(400, none, 250));
    }

    [Fact]
    public void Only_the_time_between_two_ready_looks_counts()
    {
        Assert.Equal(80, None(220, 0, "RRBRRR"));                             // 100 to 120, then 160 to the end at 220
        Assert.Equal(0, None(200, 0, "RBRB?"));
        Assert.Equal(StallVerdict.Held, StallLooks.Judge(600, None(600, 0, new string('B', 12) + new string('R', 13)), 250));       // blocked for 240 ms after the first 100
        Assert.Equal(StallVerdict.Fine, StallLooks.Judge(249, 0, 250));
    }

    [Fact]
    public void With_no_look_nothing_is_known_and_the_stall_stays_Mantles()
    {
        Assert.Equal(0, None(400, 0, ""));
        Assert.Equal(0, None(400, 0, "???"));
        Assert.Equal(StallVerdict.Held, StallLooks.Judge(400, 0, 250));
    }

    [Fact]
    public void A_pause_of_the_runtime_is_Mantles_own()
    {
        var looks = new[] { new StallLook(100, StallThread.Ready), new StallLook(480, StallThread.Ready) };      // the looking thread stood still too
        Assert.Equal(50, StallLooks.NoProcessorMs(500, 20, 330, looks));
        Assert.Equal(0, StallLooks.NoProcessorMs(500, 20, 900, looks));
    }

    static StallSpan[] At(params double[] fromTo) => fromTo.Chunk(2).Select(p => new StallSpan(p[0], p[1])).ToArray();
    static StallVerdict Verdict(double held, double cpu, double paused, double queue, StallSpan[] ready, StallSpan[] meter, StallSpan[] witness) =>
        StallLooks.Judge(held, StallLooks.NotMantlesMs(held, cpu, paused, queue, ready, meter, witness), 250);

    [Fact]
    public void A_true_hold_of_300_ms_stays_red()
    {
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 0, 0, At(), At(), At()));                             // blocked, the meter looked on
        Assert.Equal(StallVerdict.Held, Verdict(300, 295, 0, 0, At(100, 300), At(), At()));                   // computing
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 0, 0, At(), At(0, 300), At()));                       // the whole process held: the witness ran on
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 0, 0, At(), At(0, 300), At(-400, -10, 300, 700)));    // the PC stood still at another time
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 290, 0, At(), At(0, 300), At(0, 300)));               // a collection
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 0, 0, At(), At(), At(0, 300)));                       // the meter's own thread ran, so the PC did
    }

    [Fact]
    public void A_whole_PC_that_stood_still_is_not_Mantles()
    {
        Assert.Equal(280, StallLooks.NotMantlesMs(348, 20, 0, 0, At(), At(5, 340), At(40, 400)));
        Assert.Equal(StallVerdict.NotJudged, Verdict(348, 20, 0, 0, At(), At(5, 340), At(40, 400)));
        Assert.Equal(StallVerdict.Held, Verdict(348, 20, 0, 0, At(), At(5, 340), At(5, 100)));                // 95 ms of it only
    }

    [Fact]
    public void No_stretch_counts_twice()
    {
        Assert.Equal(200, StallLooks.NotMantlesMs(600, 0, 0, 0, At(100, 300), At(100, 300), At(100, 300)));
        Assert.Equal(250, StallLooks.NotMantlesMs(600, 0, 0, 0, At(100, 300), At(250, 350), At(0, 350)));
        Assert.Equal(400, StallLooks.NotMantlesMs(400, 0, 0, 0, At(), At(-50, 900), At(-50, 900)));
    }

    [Fact]
    public void Slow_queueing_is_not_a_late_job_when_the_job_ran_at_once_after_it()
    {
        Assert.Equal(StallVerdict.NotJudged, Verdict(300, 5, 0, 290, At(), At(0, 290), At()));
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 280, 290, At(), At(0, 290), At()));                   // a collection held both
        Assert.Equal(StallVerdict.Held, Verdict(300, 295, 0, 290, At(), At(0, 290), At()));                   // the UI thread was computing all the while
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 0, 270, At(), At(0, 270), At()));                     // it ran 30 ms later: not free
        Assert.Equal(StallVerdict.Held, Verdict(300, 5, 0, 310, At(), At(0, 300), At()));                     // it ran before the queueing returned
    }

    [Fact]
    public void The_schedulers_states_and_the_words()
    {
        foreach (int s in new[] { 1, 2, 3, 7 }) Assert.Equal(StallThread.Ready, StallLooks.Of(s));
        Assert.Equal(StallThread.Blocked, StallLooks.Of(5));
        foreach (int s in new[] { -1, 0, 4, 6, 99 }) Assert.Equal(StallThread.Unknown, StallLooks.Of(s));
        Assert.Equal("5 look(s): 2 blocked (a wait it asked for 2), 2 ready, 1 unknown", StallLooks.Words(Looks("RBBR?")));
        Assert.Equal("1 look(s): 1 blocked (a lock inside Mantle 1), 0 ready, 0 unknown", StallLooks.Words(new[] { new StallLook(100, StallThread.Blocked, 37) }));
        Assert.Equal("0 look(s): 0 blocked, 0 ready, 0 unknown", StallLooks.Words(Looks("")));
    }
}
