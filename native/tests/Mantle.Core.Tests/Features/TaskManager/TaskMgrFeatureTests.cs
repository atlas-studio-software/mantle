using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Keys;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager;

// Round 3c, App half: [Feature("taskmgr")] on the feature host's test rig, ported for function from Electron master 6f5735bb
// lib/features/taskmgr.js (:1551-1556 the module: on by default, chords [Ctrl+Shift+Esc], rest; :15-16 the chord goes back to
// Windows' Task Manager for a game; :160-174 sampling only while on screen) and lib/features.js (:33 exactly Ctrl+Shift+Esc).
// The feature's module scope (Current, Configure) is static, so these run in one class.
public sealed class TaskMgrFeatureTests : IDisposable
{
    public TaskMgrFeatureTests() => TaskMgrFeature.ResetModule();
    public void Dispose() => TaskMgrFeature.ResetModule();

    const string SnapJson = "{\"t\":1000,\"cpus\":4,\"idle\":-1,\"parentPid\":100,\"mem\":{\"total\":17179869184,\"used\":12025908428},\"procs\":[" +
        "{\"pid\":20,\"ppid\":10,\"created\":\"5\",\"file\":\"chrome.exe\",\"path\":\"C:\\\\Apps\\\\chrome.exe\",\"desc\":\"Google Chrome\",\"session\":1,\"pws\":314572800,\"cpu\":0,\"windows\":1,\"hung\":0}," +
        "{\"pid\":100,\"ppid\":10,\"created\":\"3\",\"file\":\"MantleNative.exe\",\"path\":\"C:\\\\Apps\\\\MantleNative.exe\",\"session\":1,\"pws\":83886080,\"cpu\":0,\"windows\":1,\"hung\":0}]}";

    sealed class K
    {
        public Rig R = null!;
        public TaskMgrFeature F => TaskMgrFeature.Current!;
        public int Snaps => R.Platform.Calls.Count(c => c.Verb == "taskmgr.snapshot");
        public readonly System.Collections.Generic.List<string> Spawned = new();   // the exes the fake shell was asked to start
        public string? SpawnFails;                                                 // non-null: the fake shell refuses with this
    }

    static void T(Func<K, Task> body, bool window = true, bool test = false) => HostLoop.Run(async (_, time) =>
    {
        var k = new K { R = new Rig(time, test: test) };
        k.R.HookTakesAll();
        k.R.Platform.Answer("taskmgr.snapshot", SnapJson);
        k.R.Platform.Start();
        var h = new TaskMgrFeature.Host(Window: window, Clock: new HostClock(time), Icon: p => new ValueTask<string?>("data:image/png;base64,AA"), MantlePid: 100,
            Spawn: exe => { k.Spawned.Add(exe); return k.SpawnFails; });
        var a = typeof(TaskMgrFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new TaskMgrFeature(h)) });
        await k.R.Host.Installed;
        await k.R.Host.ApplyLiveAsync();
        await body(k);
    });

    static KeyDelivery Hook(K k) => k.R.Host.RouteChord("Ctrl+Shift+Esc", "hook");

    [Fact]
    public void The_feature_is_taskmgr_on_by_default_rests_for_games_and_claims_exactly_Ctrl_Shift_Esc()
    {
        var a = typeof(TaskMgrFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("taskmgr", true, true), (a.Name, a.DefaultOn, a.Rest));
        Assert.Equal(new[] { "Ctrl+Shift+Esc" }, a.Chords);
        Assert.True(ChordTable.IsChord("Ctrl+Shift+Esc"));
        Assert.False(ChordTable.IsChord("Esc"));                 // Esc, Ctrl+Esc and Alt+Esc stay Windows'
        Assert.False(ChordTable.IsChord("Ctrl+Esc"));
        Assert.False(ChordTable.IsChord("Alt+Esc"));
    }

    [Fact]
    public void Ctrl_Shift_Esc_opens_the_window_and_again_brings_it_to_the_front() => T(async k =>
    {
        Assert.True(k.R.Hub.Piece("taskmgr").Ok);
        Assert.Contains("Ctrl+Shift+Esc", k.R.Host.Wanted().Chords);
        Assert.True(Hook(k).Delivered);
        Assert.True(k.F.IsOpen);
        Assert.Contains(k.R.Events.Published, e => e.Name == TaskMgrFeature.OpenEvent);
        var again = await k.R.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the launcher" });
        Assert.True(again.Ok);
        Assert.True(again.Result.GetProperty("again").GetBoolean());
    });

    [Fact]
    public void A_waiting_open_answers_with_the_windows_own_outcome_so_a_failed_window_is_never_called_opened() => T(async k =>
    {
        // the top bar's Open Task Manager waits for the window's word from its UI thread (taskmgr.shown)
        var good = k.R.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the top bar", ["wait"] = true });
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = true });
        var ok = await good;
        Assert.True(ok.Ok);
        Assert.True(ok.Result.GetProperty("shown").GetBoolean());

        var bad = k.R.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the top bar", ["wait"] = true });
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = false, ["error"] = "at Make: COMException 0x80004005" });
        var no = await bad;
        Assert.False(no.Ok);
        Assert.Equal("the window did not open: at Make: COMException 0x80004005", no.Error);
        Assert.False(k.F.IsOpen);

        // no word from the window: the wait runs out and says so
        var mute = k.R.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the top bar", ["wait"] = true });
        k.R.Time.AdvanceMs(TaskMgrFeature.ShownWaitMs);
        var none = await mute;
        Assert.False(none.Ok);
        Assert.Equal(TaskMgrFeature.NoAnswerWords, none.Error);
    });

    // ---- lane taskmgr-fallback (t_768282 item c): the chord never leaves the user with nothing. Windows' Task Manager is
    // its exe through the shell (Host.Spawn), never the shell's Apps folder: "{FOLDERID_System}\Taskmgr.exe" is not an
    // Apps-folder id on Windows 11 build 26300 (0x80070002), so the first version (6f678a84, sidecar "launch") opened nothing.
    static int WindowsTaskMgrLaunches(K k) => k.Spawned.Count(e => e.EndsWith(@"\System32\Taskmgr.exe", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void The_chord_with_no_word_from_the_window_in_1_5_s_opens_Windows_Task_Manager_by_its_exe_once() => T(async k =>
    {
        Assert.True(Hook(k).Delivered);
        k.R.Time.AdvanceMs(1499);
        await Task.Yield();
        Assert.Equal(0, WindowsTaskMgrLaunches(k));
        k.R.Time.AdvanceMs(1);
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));                // a stuck window or UI thread: Windows' Task Manager instead
        Assert.Equal(TaskMgrFeature.WindowsTaskMgrExe, k.Spawned.Single());
        Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb == "launch");   // not the Apps folder (no such id there)
        k.R.Time.AdvanceMs(10000);
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));                // once per chord
    });

    [Fact]
    public void A_fallback_whose_exe_will_not_start_is_tried_once_and_nothing_throws() => T(async k =>
    {
        k.SpawnFails = "The system cannot find the file specified.";
        Hook(k);
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = false, ["error"] = "at Make: COMException 0x80004005" });
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));
        k.R.Time.AdvanceMs(5000);
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));
        Assert.False(k.F.IsOpen);
    });

    [Fact]
    public void In_test_mode_the_fallback_is_a_dry_run_and_starts_nothing() => T(async k =>
    {
        Assert.True(k.R.Host.FireChord("Ctrl+Shift+Esc", "a test").Delivered);   // --test: the chord as --test-chord sends it
        k.R.Time.AdvanceMs(TaskMgrFeature.FallbackMs + 10);
        await Task.Yield();
        Assert.Empty(k.Spawned);
        Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb == "launch");
    }, test: true);

    [Fact]
    public void The_chord_whose_window_says_shown_in_time_opens_nothing_else() => T(async k =>
    {
        Hook(k);
        k.R.Time.AdvanceMs(800);
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = true });
        k.R.Time.AdvanceMs(5000);
        await Task.Yield();
        Assert.Equal(0, WindowsTaskMgrLaunches(k));
    });

    [Fact]
    public void The_chord_whose_window_did_not_open_opens_Windows_Task_Manager_at_once() => T(async k =>
    {
        Hook(k);
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = false, ["error"] = "at Make: COMException 0x80004005" });
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));
        k.R.Time.AdvanceMs(5000);
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));
    });

    [Fact]
    public void An_open_from_the_launcher_row_never_opens_Windows_Task_Manager() => T(async k =>
    {
        await k.R.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the launcher" });
        k.R.Time.AdvanceMs(5000);
        await Task.Yield();
        Assert.Equal(0, WindowsTaskMgrLaunches(k));
    });

    [Fact]
    public void During_a_game_the_chord_goes_back_to_Windows_Task_Manager_and_the_window_closes() => T(async k =>
    {
        Hook(k);
        Assert.True(k.F.IsOpen);
        Assert.Equal(new[] { "taskmgr" }, await k.R.Host.RestAllAsync("VALORANT runs"));
        Assert.Contains(k.R.Events.Published, e => e.Name == TaskMgrFeature.CloseEvent);
        Assert.DoesNotContain("Ctrl+Shift+Esc", k.R.Host.Wanted().Chords);
        Assert.False(Hook(k).Delivered);                           // Windows' Task Manager opens
        await k.R.Host.WakeAllAsync("VALORANT exited");
        Assert.Contains("Ctrl+Shift+Esc", k.R.Host.Wanted().Chords);
    });

    [Fact]
    public void Without_a_window_the_feature_is_unhealthy_and_the_chord_stays_Windows_own() => T(async k =>
    {
        var p = k.R.Hub.Piece("taskmgr");
        Assert.Equal((false, TaskMgrFeature.NoWindow), (p.Ok, p.Reason));
        Assert.DoesNotContain("Ctrl+Shift+Esc", k.R.Host.Wanted().Chords);
        Assert.False(Hook(k).Delivered);
        await Task.Yield();
    }, window: false);

    [Fact]
    public void It_samples_only_while_visible_every_1_5_s_focused_and_3_s_behind_and_never_minimised() => T(async k =>
    {
        Assert.Equal((0, 1500, 3000, 0), (TaskMgrFeature.EveryMs(false, true, false), TaskMgrFeature.EveryMs(true, true, false),
            TaskMgrFeature.EveryMs(true, false, false), TaskMgrFeature.EveryMs(true, true, true)));
        Hook(k);
        k.R.Time.AdvanceMs(10_000);
        Assert.Equal(0, k.Snaps);                                  // open but not on screen yet: nothing sampled
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["focused"] = true });
        Assert.Equal(1, k.Snaps);                                  // at once when it comes on screen
        k.R.Time.AdvanceMs(1500);
        Assert.Equal(2, k.Snaps);
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["focused"] = false });
        k.R.Time.AdvanceMs(1500);
        Assert.Equal(2, k.Snaps);                                  // behind: 3 s
        k.R.Time.AdvanceMs(1500);
        Assert.Equal(3, k.Snaps);
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["minimized"] = true });
        k.R.Time.AdvanceMs(30_000);
        Assert.Equal(3, k.Snaps);                                  // minimised: none
        Assert.False(k.F.Ticking);
        await k.R.Bus.CallAsync("taskmgr.closed");
        Assert.False(k.F.IsOpen);
    });

    [Fact]
    public void A_sample_publishes_the_rows_biggest_first_the_memory_reading_and_icons_and_logs_no_names() => T(async k =>
    {
        Hook(k);
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["focused"] = true });
        var m = k.F.Model();
        Assert.True(m.Ok);
        Assert.Equal("11.2 of 16 GB in use", m.Mem!.Words);
        Assert.Equal(new[] { "Google Chrome", "Mantle" }, m.Rows.Select(r => r.Name));   // Mantle's own row is named "Mantle" (TaskMgrCore)
        Assert.Equal("300 MB", m.Rows[0].MemText);
        Assert.Equal(("Mantle can't close itself here", false), (m.Rows[1].Outcome, m.Rows[1].Buttons));
        var json = TaskMgrFeature.ModelJson(m);
        Assert.Equal("Quiet", json["rows"]![0]!["tone"]!.GetValue<string>());
        Assert.Contains(k.R.Events.Published, e => e.Name == TaskMgrFeature.IconsEvent);
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("Chrome", StringComparison.OrdinalIgnoreCase) || l.Contains(@"C:\Apps", StringComparison.Ordinal));
    });

    [Fact]
    public void Switched_off_an_open_window_closes_open_is_refused_in_the_specs_words_and_the_chord_is_Windows() => T(async k =>
    {
        Hook(k);
        Assert.True(k.F.IsOpen);
        k.R.Host.SetEnabled("taskmgr", false, "the tray");
        Assert.False(k.F.IsOpen);                                  // an open window closes
        Assert.Contains(k.R.Events.Published, e => e.Name == TaskMgrFeature.CloseEvent);
        var r = await k.R.Bus.CallAsync("taskmgr.open");
        Assert.False(r.Ok);
        Assert.Equal(TaskMgrFeature.OffWords, r.Error);
        Assert.False(Hook(k).Delivered);
    });
}
