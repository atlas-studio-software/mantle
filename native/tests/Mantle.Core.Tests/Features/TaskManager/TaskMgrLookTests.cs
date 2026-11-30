using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.TaskMgrCoreTests;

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
        var snap = JsonDocument.Parse("{\"mem\":{\"total\":17179869184,\"used\":12025908428,\"avail\":5153960756}}").RootElement;
        Assert.Equal("11.2 of 16 GB in use", TaskMgrLook.MemoryOf(snap)!.Words);
        Assert.Null(TaskMgrLook.MemoryOf(JsonDocument.Parse("{}").RootElement));
    }

    [Fact]
    public void Each_outcome_has_its_line_its_ink_and_whether_Close_and_Force_show()
    {
        var b = TaskMgrCore.BuildGroups(Desk(), null, 100);
        var chrome = b.Groups.Single(g => g.File == "chrome.exe");
        Assert.Equal(("", TaskMgrLook.Tone.Quiet, true), TaskMgrLook.Outcome(chrome, null));
        Assert.Equal((TaskMgrLook.Closing, TaskMgrLook.Tone.Quiet, false), TaskMgrLook.Outcome(chrome, new TaskRowState("closing")));
        Assert.Equal(("Closed · freed 310 MB", TaskMgrLook.Tone.Ok, false), TaskMgrLook.Outcome(chrome, new TaskRowState("closed", Freed: 310 * MB)));
        Assert.Equal((TaskMgrLook.StillRunning, TaskMgrLook.Tone.Warn, true), TaskMgrLook.Outcome(chrome, new TaskRowState("still-running", "it ignored the close")));
        Assert.Equal(("Refused · access denied", TaskMgrLook.Tone.Warn, true), TaskMgrLook.Outcome(chrome, new TaskRowState("failed", "access denied")));
        Assert.Equal(("Refused", TaskMgrLook.Tone.Warn, true), TaskMgrLook.Outcome(chrome, new TaskRowState("failed", " ")));   // no reason: no " · "
        var mantle = b.Mantle!;
        Assert.Equal(("Mantle can't close itself here", TaskMgrLook.Tone.Quiet, false), TaskMgrLook.Outcome(mantle, null));
        Assert.Equal("Force close Google Chrome? Anything unsaved in it is lost.", TaskMgrLook.ForceLine("Google Chrome"));
    }

    [Fact]
    public void A_row_reads_its_process_count_or_its_file_and_its_UIA_name_is_name_and_memory()
    {
        var b = TaskMgrCore.BuildGroups(Desk(), null, 100);
        var chrome = b.Groups.Single(g => g.File == "chrome.exe");
        Assert.Equal("4 processes", TaskMgrLook.Sub(chrome));
        Assert.Equal("notepad.exe", TaskMgrLook.Sub(b.Groups.Single(g => g.File == "notepad.exe")));   // no publisher in the snapshot
        Assert.Equal("Google Chrome, 650 MB", TaskMgrLook.Label(chrome));
    }

    [Fact]
    public void Find_matches_the_name_the_file_or_one_of_its_pids()
    {
        var b = TaskMgrCore.BuildGroups(Desk(), null, 100);
        var chrome = b.Groups.Single(g => g.File == "chrome.exe");
        Assert.True(TaskMgrLook.Matches(chrome, ""));
        Assert.True(TaskMgrLook.Matches(chrome, " GOOGLE "));
        Assert.True(TaskMgrLook.Matches(chrome, "chrome.exe"));
        Assert.True(TaskMgrLook.Matches(chrome, "22"));                 // a child's pid
        Assert.False(TaskMgrLook.Matches(chrome, "2"));                 // a pid matches whole, not a digit of one
        Assert.False(TaskMgrLook.Matches(chrome, "notepad"));
        Assert.Equal("No app matches “zz”", TaskMgrLook.NoMatch(" zz "));
    }

    [Fact]
    public void A_closed_row_stays_4_s_after_its_processes_are_gone_then_leaves_and_the_rows_stay_biggest_first()
    {
        var b = TaskMgrCore.BuildGroups(Desk(), null, 100);
        var chrome = b.Groups.Single(g => g.File == "chrome.exe");
        var after = TaskMgrCore.BuildGroups(TaskMgrCoreTests.Snap(Desk().Procs.Where(p => p.File != "chrome.exe").ToArray()), null, 100);
        var states = new Dictionary<string, TaskRowState> { [chrome.Key] = new("closed", Freed: chrome.Mem, At: 1000) };
        var kept = new Dictionary<string, TaskGroup> { [chrome.Key] = chrome };
        var rows = TaskMgrLook.Rows(after, k => states.TryGetValue(k, out var s) ? s : null, kept, 4999);
        Assert.Equal("Closed · freed 650 MB", rows.Single(r => r.Key == chrome.Key).Outcome);
        Assert.Equal(rows.OrderByDescending(r => r.Mem).Select(r => r.Key), rows.Select(r => r.Key));
        Assert.DoesNotContain(TaskMgrLook.Rows(after, k => states.TryGetValue(k, out var s) ? s : null, kept, 5000), r => r.Key == chrome.Key);
        // a kept row that is not closed (it came back, or was never closed) is not drawn from the kept copy
        Assert.DoesNotContain(TaskMgrLook.Rows(after, _ => null, kept, 2000), r => r.Key == chrome.Key);
    }

    // ---- the Product Designer's fixes t_420e84

    [Fact]
    public void The_foot_says_the_real_rate_1_5_s_focused_and_3_s_behind()
    {
        Assert.Equal("Updates every 1.5 s", TaskMgrLook.UpdatesLine(focused: true));
        Assert.Equal("Updates every 3 s", TaskMgrLook.UpdatesLine(focused: false));
        // the words follow the feature's own rates, not a second copy of them
        Assert.Equal(TaskMgrFeature.EveryMs(true, true, false), TaskMgrFeature.FocusedMs);
        Assert.Equal(TaskMgrFeature.EveryMs(true, false, false), TaskMgrFeature.BehindMs);
    }

    [Fact]
    public void Line_two_is_the_outcome_in_place_of_the_sub_line_else_the_sub_line()
    {
        Assert.Equal(("12 processes", false), TaskMgrLook.SecondLine("12 processes", ""));
        Assert.Equal(("12 processes", false), TaskMgrLook.SecondLine("12 processes", null));
        Assert.Equal(("", false), TaskMgrLook.SecondLine(null, null));
        Assert.Equal((TaskMgrLook.StillRunning, true), TaskMgrLook.SecondLine("12 processes", TaskMgrLook.StillRunning));
        Assert.Equal((TaskMgrLook.Closing, true), TaskMgrLook.SecondLine(null, TaskMgrLook.Closing));
    }
}
