using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>HintKeptLog: the "kept, not painted" line at most once per app per minute and on each change of kind
/// (look-sync CONTRACT "v2 Mantle (native, 2026-11-27)"), never per message.</summary>
public sealed class HintKeptLogTests
{
    [Fact]
    public void The_first_hint_of_an_app_is_said_and_the_same_kind_waits_a_minute()
    {
        var l = new HintKeptLog();
        Assert.True(l.Say("quartz", "wash", 0));
        for (long t = 1; t < HintKeptLog.EveryMs; t += 997) Assert.False(l.Say("quartz", "wash", t));
        Assert.False(l.Say("quartz", "wash", HintKeptLog.EveryMs - 1));
        Assert.True(l.Say("quartz", "wash", HintKeptLog.EveryMs));
        Assert.False(l.Say("quartz", "wash", HintKeptLog.EveryMs + 1));
    }

    [Fact]
    public void A_change_of_kind_is_said_but_never_sooner_than_the_floor()
    {
        var l = new HintKeptLog();
        Assert.True(l.Say("helm", "cols", 0));
        Assert.False(l.Say("helm", "wash", HintKeptLog.KindFloorMs - 1));   // a flip inside the floor: held
        Assert.True(l.Say("helm", "wash", HintKeptLog.KindFloorMs));        // said once the floor passed
        Assert.False(l.Say("helm", "wash", HintKeptLog.KindFloorMs + 5));
        Assert.True(l.Say("helm", "cols", 3 * HintKeptLog.KindFloorMs));
    }

    [Fact]
    public void Apps_are_counted_apart()
    {
        var l = new HintKeptLog();
        Assert.True(l.Say("helm", "wash", 0));
        Assert.True(l.Say("quartz", "wash", 0));
        Assert.False(l.Say("helm", "wash", 10));
        Assert.False(l.Say("quartz", "wash", 10));
    }

    [Fact]
    public void A_sender_flipping_kind_on_every_message_gets_at_most_one_line_a_second()
    {
        var l = new HintKeptLog();
        int said = 0;
        for (long t = 0; t < 10_000; t += 16) if (l.Say("helm", (t / 16) % 2 == 0 ? "cols" : "wash", t)) said++;   // 625 messages over 10 s
        Assert.InRange(said, 1, 10);
    }
}
