using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager;

// Round 3c (TM-091..094, TM-156, TM-162..164): the task manager's rows, PURE, ported for function from Electron master 6f5735bb
// lib/features/_taskmgr-core.js and fed made-up process tables the way lib/features/taskmgr.test.js does.
public class TaskMgrCoreTests
{
    internal const long MB = TaskMgrCore.Mb;

    internal static TaskProc P(int pid, int ppid, string file, long created, long mb = 10, int windows = 0, int session = 1, string? path = "auto",
        string? desc = null, int hung = 0, long cpu = 0, string? title = null) =>
        new(pid, ppid, created.ToString(), file, path == "auto" ? @"C:\Apps\" + file : path, desc, session, mb * MB, cpu, windows, hung, title);

    internal static TaskSnapshot Snap(params TaskProc[] procs) => new(1000, 4, -1, 100, procs);

    /// Explorer (a launcher), Chrome and its three children, Mantle (100) with its own exe child and its sidecar, a notepad
    /// Mantle started, a service host in session 0.
    internal static TaskSnapshot Desk() => Snap(
        P(10, 1, "explorer.exe", 1, mb: 90, windows: 1, desc: "Windows Explorer"),
        P(20, 10, "chrome.exe", 5, mb: 300, windows: 2, desc: "Google Chrome", title: "Inbox"),
        P(21, 20, "chrome.exe", 6, mb: 200),
        P(22, 20, "chrome.exe", 7, mb: 100),
        P(23, 21, "chrome.exe", 8, mb: 50),
        P(100, 10, "MantleNative.exe", 3, mb: 80, windows: 1),
        P(101, 100, "MantleNative.exe", 4, mb: 20),
        P(102, 100, "Mantle.Sidecar.exe", 4, mb: 15),
        P(103, 100, "notepad.exe", 9, mb: 12, windows: 1, desc: "Notepad"),
        P(5, 2, "svchost.exe", 1, mb: 40, session: 0, path: null));

    [Fact]
    public void One_row_per_app_its_memory_the_sum_and_the_rows_biggest_first()
    {
        var b = TaskMgrCore.BuildGroups(Desk(), null);
        var chrome = b.Groups.Single(g => g.Name == "Google Chrome");
        Assert.Equal(4, chrome.Count);
        Assert.Equal(650 * MB, chrome.Mem);
        Assert.Equal("Inbox", chrome.Title);
        Assert.Equal("app", chrome.Kind);
        Assert.Equal("Google Chrome", b.Groups[0].Name);   // the biggest first
        Assert.Equal(b.Groups.Select(g => g.Mem).OrderByDescending(m => m), b.Groups.Select(g => g.Mem));
        Assert.Equal(new[] { 300 * MB, 200 * MB, 100 * MB, 50 * MB }, chrome.Members.Select(m => m.Mem));
        Assert.Single(b.Groups, g => g.File == "explorer.exe");   // a launcher adopts nothing: Chrome is not under Explorer
    }

    [Fact]
    public void Mantles_row_is_its_exe_that_exes_children_and_its_sidecar_and_what_it_started_is_its_own_app()
    {
        var b = TaskMgrCore.BuildGroups(Desk(), null);
        Assert.NotNull(b.Mantle);
        Assert.Equal("Mantle", b.Mantle!.Name);
        Assert.Equal("mantle", b.Mantle.Kind);
        Assert.Equal(new[] { 100, 101, 102 }, b.Mantle.Procs.Select(p => p.Pid).OrderBy(p => p));
        Assert.Equal("Mantle can't close itself here", b.Mantle.Protected);   // spec over Electron
        var np = b.Groups.Single(g => g.File == "notepad.exe");
        Assert.Null(np.Protected);
        Assert.Equal("app", np.Kind);
    }

    [Fact]
    public void A_younger_parent_adopts_nothing_and_a_game_is_its_own_row()
    {
        var b = TaskMgrCore.BuildGroups(Snap(
            P(30, 1, "steam.exe", 10, windows: 1), P(31, 30, "cs2.exe", 20, mb: 2000, windows: 1),
            P(40, 1, "host.exe", 50), P(41, 40, "old.exe", 5)), null);   // 41 is older than its "parent": a reused pid
        var cs2 = b.Groups.Single(g => g.File == "cs2.exe");
        Assert.True(cs2.Game);
        Assert.Equal(1, cs2.Count);
        Assert.Equal(new TaskActions(true, true, false, "A game: Mantle never trims a game (it would stutter)"), TaskMgrCore.ActionsFor(cs2));
        Assert.Single(b.Groups, g => g.File == "old.exe");
        Assert.Single(b.Groups, g => g.File == "host.exe");
    }

    [Fact]
    public void Protected_rows_say_why_in_the_specs_short_lines()
    {
        var b = TaskMgrCore.BuildGroups(Snap(
            P(10, 1, "explorer.exe", 1, windows: 1), P(5, 2, "svchost.exe", 1, session: 0, path: null),
            P(50, 1, "Lively.exe", 2), P(51, 1, "vgc.exe", 2), P(52, 1, "RiotClientServices.exe", 2), P(53, 1, "csrss.exe", 2)), null);
        string? Why(string f) => b.Groups.Single(g => g.File == f).Protected;
        // round 3c, spec over Electron (TASK-MANAGER.md "Protected"): Windows, Explorer and Windows' own parts share one line
        Assert.Equal("Windows needs this", Why("explorer.exe"));
        Assert.Equal("Windows needs this", Why("svchost.exe"));
        Assert.Equal("windows", b.Groups.Single(g => g.File == "svchost.exe").Kind);
        Assert.Equal("Your wallpaper app: Mantle leaves it running", Why("Lively.exe"));    // not in the spec: the same short form
        Assert.Equal("Anti-cheat: close the game first", Why("vgc.exe"));
        Assert.Equal("A game's client: Mantle leaves it running", Why("RiotClientServices.exe"));   // not in the spec
        Assert.Equal("Windows needs this", Why("csrss.exe"));
        Assert.All(b.Groups, g => Assert.False(TaskMgrCore.ActionsFor(g).Close));
    }

    [Fact]
    public void Not_responding_only_when_every_window_is_hung_and_no_path_means_elevated()
    {
        var b = TaskMgrCore.BuildGroups(Snap(
            P(60, 1, "a.exe", 1, windows: 2, hung: 2), P(61, 1, "b.exe", 1, windows: 2, hung: 1), P(62, 1, "c.exe", 1, path: null)), null);
        Assert.True(b.Groups.Single(g => g.File == "a.exe").Hung);
        Assert.False(b.Groups.Single(g => g.File == "b.exe").Hung);
        var c = b.Groups.Single(g => g.File == "c.exe");
        Assert.True(c.Elevated);
        Assert.Equal("background", c.Kind);
        Assert.Equal("file:c.exe", c.Identity);
    }

    [Fact]
    public void Cpu_is_time_over_interval_times_cores_and_a_new_process_has_none()
    {
        var a = new TaskSnapshot(1000, 4, 0, 0, new[] { P(70, 1, "x.exe", 1, cpu: 0) });
        var b = new TaskSnapshot(2000, 4, 30_000_000, 0, new[] { P(70, 1, "x.exe", 1, cpu: 10_000_000), P(71, 1, "y.exe", 1, cpu: 99) });
        var m = TaskMgrCore.CpuMap(a, b);
        Assert.Equal(25, m["70|1"], 6);
        Assert.False(m.ContainsKey("71|1"));
        Assert.Equal(25, TaskMgrCore.MachineCpu(a, b));   // idle grew 3 of 4 core-seconds
        Assert.Null(TaskMgrCore.MachineCpu(null, b));
        Assert.Equal(25, TaskMgrCore.BuildGroups(b, a).Groups.Single(g => g.File == "x.exe").Cpu);
    }

    [Fact]
    public void A_snapshot_parses_as_the_sidecar_writes_it_and_bad_fields_read_as_nothing()
    {
        using var d = JsonDocument.Parse("{\"t\":5.5,\"cpus\":8,\"idle\":12,\"parentPid\":100,\"procs\":[" +
            "{\"pid\":7,\"ppid\":1,\"file\":\"a.exe\",\"created\":\"133\",\"pws\":1048576,\"cpu\":3,\"session\":1,\"path\":null,\"desc\":\"A\",\"windows\":1,\"title\":\"t\",\"hung\":0}," +
            "{\"pid\":\"bad\"}]}");
        var s = TaskSnapshot.Parse(d.RootElement);
        Assert.Equal(5.5, s.T);
        Assert.Equal(8, s.Cpus);
        Assert.Equal(100, s.ParentPid);
        Assert.Equal("7|133", s.Procs[0].Key);
        Assert.Null(s.Procs[0].Path);
        Assert.Equal(0, s.Procs[1].Pid);   // dropped by BuildGroups (pid 0)
        Assert.Single(TaskMgrCore.BuildGroups(s, null).Groups);
        Assert.Equal(-1, TaskSnapshot.Parse(JsonDocument.Parse("{}").RootElement).Idle);
    }

    [Fact]
    public void Memory_reads_312_MB_under_1_GB_and_1_42_GB_from_it_and_filetimes_compare_as_numbers()
    {
        // round 3c, spec over Electron ("1,234 MB")
        Assert.Equal("312 MB", TaskMgrCore.MbText(312 * MB));
        Assert.Equal("1023 MB", TaskMgrCore.MbText(1023 * MB));
        Assert.Equal("1.00 GB", TaskMgrCore.MbText(1024 * MB));
        Assert.Equal("1.42 GB", TaskMgrCore.MbText((long)(1.42 * 1024 * MB)));
        Assert.Equal("1.21 GB", TaskMgrCore.MbText(1234 * MB));
        Assert.Equal("0 MB", TaskMgrCore.MbText(0));
        Assert.Equal("—", TaskMgrCore.MbText(-1));
        Assert.True(TaskMgrCore.Newer("10", "9"));
        Assert.False(TaskMgrCore.Newer("0009", "10"));
        Assert.False(TaskMgrCore.Newer("x", "1"));
    }

    [Theory]
    [InlineData("explorer.exe")] [InlineData("svchost.exe")] [InlineData("services.exe")] [InlineData("wininit.exe")]
    [InlineData("winlogon.exe")] [InlineData("userinit.exe")] [InlineData("sihost.exe")] [InlineData("smss.exe")]
    public void What_only_starts_other_programs_never_takes_them_under_its_row(string launcher)
    {
        // else End task on Windows' own row would take a person's apps with it
        var b = TaskMgrCore.BuildGroups(Snap(P(40, 1, launcher, 1), P(41, 40, "draw.exe", 5, windows: 1), P(42, 41, "drawtool.exe", 6)), null);
        Assert.Equal((41, 2), (b.Groups.Single(g => g.File == "draw.exe").Root, b.Groups.Single(g => g.File == "draw.exe").Count));
        Assert.Equal(1, b.Groups.Single(g => g.File == launcher).Count);
    }

    [Fact]
    public void A_parent_in_session_0_or_of_Windows_own_takes_nothing_under_its_row()
    {
        var b = TaskMgrCore.BuildGroups(Snap(
            P(50, 1, "agent.exe", 1, session: 0), P(51, 50, "draw.exe", 5, windows: 1),
            P(60, 1, "runtimebroker.exe", 1), P(61, 60, "notes.exe", 5, windows: 1)), null);
        foreach (var file in new[] { "agent.exe", "draw.exe", "runtimebroker.exe", "notes.exe" })
            Assert.Equal(1, b.Groups.Single(g => g.File == file).Count);
    }
}
