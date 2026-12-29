using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Keys;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager;

// Round 3c, App half: [Feature("taskmgr")] on the feature host's test rig, ported for function from Electron master 6f5735bb
// lib/features/taskmgr.js (:1551-1556 the module: on by default, chords [Ctrl+Shift+Esc], rest; :15-16 the chord goes back to
// Windows' Task Manager for a game; :160-174 sampling only while on screen) and lib/features.js (:33 exactly Ctrl+Shift+Esc).
// The feature's module scope (Current, Configure) is static, so these run in one class.
public sealed partial class TaskMgrFeatureTests : IDisposable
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
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new TaskMgrFeature(h), TaskMgrFeature.Options) });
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
        // an open can name a page, and the window is told which
        await k.R.Bus.CallAsync("taskmgr.open", new JsonObject { ["via"] = "the launcher", ["view"] = "settings" });
        Assert.Equal("settings", ((JsonElement)k.R.Events.Published.Last(e => e.Name == TaskMgrFeature.OpenEvent).Payload!).GetProperty("view").GetString());
    });

    [Fact]
    public void The_launchers_get_ready_to_game_row_opens_the_window_on_the_game_page() => T(async k =>
    {
        string? View() => ((JsonElement)k.R.Events.Published.Last(e => e.Name == TaskMgrFeature.OpenEvent).Payload!).GetProperty("view").GetString();
        var open = Mantle.Core.Features.Run.LaunchSeams.Real.OpenWindow;
        Assert.Equal(Mantle.Core.Features.Run.WindowState.Opened, open("taskmgr:game", "the launcher").State);
        Assert.Equal("game", View());
        Assert.Equal("game", typeof(Mantle.Core.Features.TaskManager.Pages.GamePage).GetCustomAttribute<Mantle.Core.Features.TaskManager.Kit.TaskPageAttribute>()!.Id);
        Assert.Equal(Mantle.Core.Features.Run.WindowState.Opened, open("taskmgr", "the launcher").State);
        Assert.Null(View());
        await k.R.Host.RestAllAsync("a game runs");
        Assert.Equal(Mantle.Core.Features.Run.WindowState.Off, open("taskmgr:game", "the launcher").State);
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
    public void The_chord_with_no_word_from_the_window_in_1_s_opens_Windows_Task_Manager_by_its_exe_once() => T(async k =>
    {
        Assert.True(Hook(k).Delivered);
        k.R.Time.AdvanceMs(999);
        await Task.Yield();
        Assert.Equal(0, WindowsTaskMgrLaunches(k));
        Assert.True(k.F.IsOpen);
        k.R.Time.AdvanceMs(1);
        await Task.Yield();
        Assert.Equal(1, WindowsTaskMgrLaunches(k));                // a stuck window or UI thread: Windows' Task Manager instead
        Assert.Equal(TaskMgrFeature.WindowsTaskMgrExe, k.Spawned.Single());
        Assert.False(k.F.IsOpen);                                  // never both: Mantle's own is told to go, also when it still comes
        Assert.Single(k.R.Events.Published, e => e.Name == TaskMgrFeature.CloseEvent);
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = true });
        Assert.False(k.F.IsOpen);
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

    // the window's shell (Kit/TaskShell) samples on its own thread, through these

    [Fact]
    public void The_feature_itself_never_samples_and_says_what_the_window_is() => T(async k =>
    {
        Hook(k);
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["focused"] = true });
        k.R.Time.AdvanceMs(30_000);
        Assert.Equal(0, k.Snaps);
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["minimized"] = true });
        Assert.Contains(k.R.Lines, l => l.Contains("minimised; nothing is sampled"));
        await k.R.Bus.CallAsync("taskmgr.closed");
        Assert.False(k.F.IsOpen);
    });

    // ---- App history's own record goes on while its page is not open (TM-414)

    static double? Recorded(K k) => k.F.LoadChoice("appHistory") is JsonObject o ? o["lastAt"]!.GetValue<double>() : null;

    static async Task Minutes(K k, int n)
    {
        for (var i = 0; i < n; i++) { k.R.Time.AdvanceMs(60_000); for (var y = 0; y < 8; y++) await Task.Yield(); }
    }

    [Fact]
    public void App_history_is_recorded_with_no_window_every_five_minutes_and_every_minute_with_one() => T(async k =>
    {
        await Minutes(k, 1);
        Assert.Equal(1, k.Snaps);
        Assert.NotNull(Recorded(k));
        await Minutes(k, 4);
        Assert.Equal(1, k.Snaps);
        await Minutes(k, 1);
        Assert.Equal(2, k.Snaps);
        Hook(k);
        await k.R.Bus.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = true });
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true });
        await Minutes(k, 3);
        Assert.Equal(5, k.Snaps);
        // minimised is not on screen
        await k.R.Bus.CallAsync("taskmgr.view", new JsonObject { ["visible"] = true, ["minimized"] = true });
        await Minutes(k, 4);
        Assert.Equal(5, k.Snaps);
    });

    [Fact]
    public void App_history_reads_nothing_during_a_game_or_switched_off_and_goes_on_once_after() => T(async k =>
    {
        await Minutes(k, 1);
        Assert.Equal(1, k.Snaps);
        await k.R.Host.RestAllAsync("VALORANT runs");
        await Minutes(k, 30);
        Assert.Equal(1, k.Snaps);
        await k.R.Host.WakeAllAsync("VALORANT exited");
        await Minutes(k, 1);
        Assert.Equal(2, k.Snaps);                                  // one keeper, not two
        await Minutes(k, 5);
        Assert.Equal(3, k.Snaps);
        k.R.Host.SetEnabled("taskmgr", false, "the tray");
        await Minutes(k, 30);
        Assert.Equal(3, k.Snaps);
    });

    [Fact]
    public void The_window_reaches_the_sidecar_only_for_the_task_managers_own_verbs_and_not_once_stopped() => T(async k =>
    {
        var f = k.F;
        var wait = TimeSpan.FromSeconds(5);
        Assert.True((await f.CallAsync("taskmgr.snapshot", new JsonObject(), wait)).Ok);
        Assert.Equal(1, k.Snaps);
        // "Switch to" (TM-419, Processes): the three that list windows and bring one up, and Startup apps' two, by their whole names
        foreach (string v in new[] { "layouts.windows", "topbar.window", "taskview.activate", "startup.list", "startup.set" })
        {
            await f.CallAsync(v, new JsonObject(), wait);
            Assert.Single(k.R.Platform.Calls, c => c.Verb == v);
        }
        // whatever a page reads, the feature lets through: a page that asks for more must be let in here first
        var reads = Mantle.Generated.TaskPageCatalog.All.SelectMany(p => p.Make().Reads).Select(r => r.Verb).Distinct().ToList();
        Assert.Contains("startup.list", reads);
        foreach (string v in reads)
            Assert.NotEqual("that is not the task manager's to ask for", (await f.CallAsync(v, new JsonObject(), wait)).Error);
        foreach (string v in new[] { "files.list", "layouts.place", "layouts.windowsx", "topbar.windows", "taskview.close", "taskview.activate.now", "Layouts.windows", "startup.lists", "startup.remove", "startup.", "" })
        {
            var no = await f.CallAsync(v, new JsonObject(), wait);
            Assert.Equal((false, "that is not the task manager's to ask for"), (no.Ok, no.Error));
            Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb == v);
        }
        await k.R.Host.RestAllAsync("a game runs");                // a rest stops it
        var off = await f.CallAsync("taskmgr.snapshot", new JsonObject(), wait);
        Assert.Equal((false, TaskMgrFeature.StoppedWords), (off.Ok, off.Error));
        Assert.Equal(1, k.Snaps);
    });

    [Fact]
    public void The_windows_choices_are_kept_in_the_features_own_settings_and_icons_and_programs_go_through_the_host() => T(async k =>
    {
        Assert.Null(k.F.LoadChoice("rail"));
        Assert.Null(await k.F.SaveChoiceAsync("rail", JsonValue.Create("closed")!));
        Assert.Equal("closed", k.F.LoadChoice("rail")!.GetValue<string>());
        Assert.StartsWith("data:", await k.F.IconAsync(@"C:\Apps\one.exe"));
        Assert.Null(await k.F.StartAsync("one.exe"));
        Assert.Equal(new[] { "one.exe" }, k.Spawned);
        k.SpawnFails = "Windows said no";
        Assert.Equal("Windows said no", await k.F.StartAsync("one.exe"));
    });

    [Fact]
    public void The_free_up_switch_of_the_game_page_and_the_one_in_Settings_always_agree() => T(async k =>
    {
        var told = new List<string>();
        var ctx = (IFeatureHostAccess)typeof(TaskMgrFeature).GetField("_ctx", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(k.F)!;
        using var ear = ctx.Features.OnChange((what, feature) => told.Add(what + " " + feature));     // where Mantle Settings listens
        string? Mine() => k.F.LoadChoice("autoFree")?.ToJsonString();
        JsonElement Theirs() => k.R.Host.List().Single(f => f.Name == "taskmgr").Options.Single(o => o.Key == "autoFree").Value;

        Assert.Null(await k.F.SaveChoiceAsync("autoFree", JsonValue.Create(true)!));          // on the game page
        Assert.True(Theirs().GetBoolean());
        Assert.Equal(new[] { "option taskmgr" }, told);                                     // an open Settings window hears of it, once
        Assert.True((await k.R.Host.SetOptionAsync("taskmgr", "autoFree", JsonSerializer.SerializeToElement(false), "Mantle Settings")).Ok);
        Assert.Equal("false", Mine());                                                        // and the other way round
        Assert.NotNull(await k.F.SaveChoiceAsync("autoFree", JsonValue.Create("maybe")!));    // refused in words, nothing changed
        Assert.Equal("false", Mine());
    });

    [Fact]
    public void What_the_last_window_saw_is_one_copy_taken_once_and_gone_when_the_feature_stops() => T(async k =>
    {
        var f = k.F;
        static LastSeen Seen(int t) => new(new TaskSnapshot(t, 4, 0, 0, Array.Empty<TaskProc>()), new Dictionary<string, double>(), new MemUse(4, 16));
        f.KeepLastSeen(Seen(1));
        f.KeepLastSeen(Seen(2));
        Assert.Equal(2, f.TakeLastSeen()!.Snap.T);
        Assert.Null(f.TakeLastSeen());
        f.KeepLastSeen(Seen(3));
        await k.R.Host.RestAllAsync("a game runs");
        Assert.Null(f.TakeLastSeen());
        f.KeepLastSeen(Seen(4));                                   // a window that is let go after the stop
        Assert.Null(f.TakeLastSeen());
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
