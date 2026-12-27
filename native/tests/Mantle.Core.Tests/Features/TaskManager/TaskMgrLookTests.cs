using Mantle.Core.Features.TaskManager;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager;

// Round 3c, App half: what the task manager window says, from the Product Designer's TASK-MANAGER.md (spec over Electron).
public class TaskMgrLookTests
{
    const long GiB = 1024L * 1024 * 1024;

    [Fact]
    public void The_memory_reading_is_used_of_total_GB_and_turns_warn_from_85_percent()
    {
        var m = TaskMgrLook.Memory((long)(11.2 * GiB), 16 * GiB)!;
        Assert.Equal("11.2 of 16 GB in use", m.Words);
        Assert.False(m.Warn);
        Assert.Equal(0.7, m.Fill, 2);
        Assert.Equal("15.7 of 15.7 GB in use", TaskMgrLook.Memory((long)(15.7 * GiB), (long)(15.7 * GiB))!.Words);
        // at the warn line exactly: 85 of 100 GiB is 85.0/100.0, the same double as WarnShare (85*GiB/100 of 1 GiB rounded down below it)
        Assert.True(TaskMgrLook.Memory(85 * GiB, 100 * GiB)!.Warn);
        Assert.False(TaskMgrLook.Memory(84 * GiB, 100 * GiB)!.Warn);
        Assert.Null(TaskMgrLook.Memory(1, 0));
        Assert.Null(TaskMgrLook.Memory(-1, GiB));
    }

    [Fact]
    public void The_foot_says_the_rate_the_shell_reads_at_and_paused_when_it_does_not()
    {
        Assert.Equal("Updates every 1.5 s", TaskMgrLook.UpdatesLine(1500));
        Assert.Equal("Updates every 3 s", TaskMgrLook.UpdatesLine(3000));
        Assert.Equal("Updates paused", TaskMgrLook.UpdatesLine(0));
        Assert.Equal("3 of 120", TaskMgrLook.CountLine(3, 120, true));
        Assert.Equal("", TaskMgrLook.CountLine(120, 120, false));
    }

    [Fact]
    public void A_closed_row_says_what_it_freed_and_the_force_question_names_the_app()
    {
        Assert.Equal("Closed · freed 300 MB", TaskMgrLook.Closed(300L * 1024 * 1024));
        Assert.Equal("Force close Notes? Anything unsaved in it is lost.", TaskMgrLook.ForceLine("Notes"));
    }
}
