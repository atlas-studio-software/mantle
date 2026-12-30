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
        Assert.Equal(StallVerdict.NoProcessor, StallLooks.Judge(400, none, 250));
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

    [Fact]
    public void The_schedulers_states_and_the_words()
    {
        foreach (int s in new[] { 1, 2, 3, 7 }) Assert.Equal(StallThread.Ready, StallLooks.Of(s));
        Assert.Equal(StallThread.Blocked, StallLooks.Of(5));
        foreach (int s in new[] { -1, 0, 4, 6, 99 }) Assert.Equal(StallThread.Unknown, StallLooks.Of(s));
        Assert.Equal("5 look(s): 2 blocked (a wait it asked for 2), 2 ready, 1 unknown", StallLooks.Words(Looks("RBBR?")));
        Assert.Equal("0 look(s): 0 blocked, 0 ready, 0 unknown", StallLooks.Words(Looks("")));
    }
}
