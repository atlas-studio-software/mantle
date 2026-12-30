using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>
/// [Feature("run")] and its road to the helper: the cases of lib/features/run.test.js on a fake helper, plus what is
/// remembered, what is logged, and when Win+R goes back to Windows. Nothing is opened or started by a test.
/// </summary>
[Collection("RunOpenLauncher")]   // OpenLauncher is process-wide
public sealed class RunFeatureTests
{
    sealed class W
    {
        public Rig R = null!;
        public ManualTime Time = null!;
        public readonly List<ProcessStartInfo> Started = new();
        public readonly List<string> Settings = new();
        public readonly List<int> Granted = new();
        public string? StartError;
        public WindowState Files = WindowState.NotBuilt;
        public Func<string, IReadOnlyList<RunEntry>> List = _ => throw new IOException("nothing here");
        public Func<string, bool?> Stat = p => p is @"C:\Users\tester\AppData\Roaming" or @"C:\Users\tester\Documents" ? true : null;
        public MemoryStore Store => R.Stores.Get(@"features\run.json");

        public async Task<JsonElement> Call(string verb, JsonObject args)
        {
            var r = await R.Bus.CallAsync("run." + verb, args);
            Assert.True(r.Ok, r.Error);
            return r.Result;
        }
        public Task<JsonElement> Exec(string line, bool admin = false) => Call("exec", new JsonObject { ["line"] = line, ["admin"] = admin });
        public async Task<string[]> History() => Strings((await Call("history", new JsonObject())).GetProperty("items"));
        public string[] Saved() => Store.TryGet("history", out var v) ? Strings(v) : [];
        public JsonElement LastExec() => JsonDocument.Parse(R.Platform.Calls.Last(c => c.Verb == "run.exec").ArgsJson).RootElement;
        public int Execs => R.Platform.Calls.Count(c => c.Verb == "run.exec");
    }

    static string[] Strings(JsonElement a) => a.EnumerateArray().Select(x => x.GetString()!).ToArray();
    static string? Reason(JsonElement r) => r.TryGetProperty("reason", out var v) ? v.GetString() : null;
    static string? How(JsonElement r) => r.TryGetProperty("how", out var v) ? v.GetString() : null;
    static bool Ok(JsonElement r) => r.GetProperty("ok").GetBoolean();
    static bool Dry(JsonElement r) => r.TryGetProperty("dryRun", out var v) && v.GetBoolean();
    static int? Pid(JsonElement r) => r.TryGetProperty("pid", out var v) ? v.GetInt32() : null;

    static readonly Dictionary<string, string> Vars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["APPDATA"] = @"C:\Users\tester\AppData\Roaming", ["USERPROFILE"] = @"C:\Users\tester",
    };

    static PlatformReply Json(string s) => PlatformReply.Success(JsonDocument.Parse(s).RootElement.Clone());

    /// The helper in a dry run: it finds everything but notarealprogram.
    static PlatformReply Finds(JsonElement a)
    {
        string f = a.GetProperty("file").GetString()!;
        string found = f.StartsWith("notarealprogram", StringComparison.Ordinal) ? "null" : JsonSerializer.Serialize(@"C:\Windows\System32\" + f + (f.Contains('.') ? "" : ".exe"));
        return Json("{\"ok\":true,\"dryRun\":true,\"found\":{\"found\":" + found + "}}");
    }

    static void T(bool test, Func<W, Task> body, Action<W>? before = null) => HostLoop.Run(async (_, time) =>
    {
        var w = new W { R = new Rig(time, test), Time = time };
        w.R.HookTakesAll();
        w.R.Platform.Answer("run.resolve", "{\"found\":\"C:\\\\Windows\\\\System32\\\\cmd.exe\"}").Handle("run.exec", Finds)
            .Answer("run.mru", "{\"items\":[\"git\",\"PERFMON /report\",\"SystemPropertiesPerformance.exe\"]}");
        before?.Invoke(w);
        w.R.Platform.Start();
        var a = typeof(RunFeature).GetCustomAttribute<FeatureAttribute>()!;
        w.R.Host.Load(new[]
        {
            FeatureDescriptor.Of(a, () => new RunFeature
            {
                Time = time, Env = () => Vars, Known = () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["documents"] = @"C:\Users\tester\Documents" },
                Stat = p => w.Stat(p), List = d => w.List(d), Grant = w.Granted.Add,
                Seams = new LaunchSeams
                {
                    Exists = _ => true,
                    Browser = () => new UserBrowser(@"C:\b", @"C:\b\Quartz.exe", true),
                    Start = p => { w.Started.Add(p); return (1, w.StartError); },
                    OpenSettings = (to, _) => { w.Settings.Add(to?.Section ?? ""); return null; },
                    OpenWindow = (_, _) => new(w.Files),
                },
            }),
        });
        await w.R.Host.Installed;
        await body(w);
    });

    // ---------------------------------------------------------------- a --test run

    [Fact]
    public void A_dry_run_sends_the_file_and_its_arguments_apart_and_starts_nothing() => T(true, async w =>
    {
        var r = await w.Exec("perfmon /report");
        Assert.Equal((true, true, "exec"), (Ok(r), Dry(r), How(r)));
        Assert.Equal(@"dry run: would open C:\Windows\System32\perfmon.exe with /report", Reason(r));
        var sent = w.LastExec();
        Assert.Equal(("perfmon", "/report", "open", true),
            (sent.GetProperty("file").GetString(), sent.GetProperty("params").GetString(), sent.GetProperty("verb").GetString(), sent.GetProperty("dryRun").GetBoolean()));
        r = await w.Exec("perfmon /report", admin: true);
        Assert.Equal("runas", w.LastExec().GetProperty("verb").GetString());
        Assert.StartsWith("dry run: would run as administrator ", Reason(r));
        Assert.Empty(w.Started);
        Assert.Empty(w.Granted);
    });

    [Fact]
    public void An_unknown_program_gets_Windows_words_and_is_not_remembered() => T(true, async w =>
    {
        var r = await w.Exec("notarealprogram");
        Assert.False(Ok(r));
        Assert.Equal("Windows can't find \"notarealprogram\". Check the spelling, then try again.", Reason(r));
        Assert.Empty(w.Saved());
        Assert.Empty(await w.History());
    });

    [Fact]
    public void Folders_addresses_and_Settings_pages_take_their_own_road() => T(true, async w =>
    {
        var r = await w.Exec("%appdata%");
        Assert.Equal((true, "folder", @"dry run: would open Mantle's files:C:\Users\tester\AppData\Roaming window"), (Ok(r), How(r), Reason(r)));
        r = await w.Exec("ms-settings:display");
        Assert.Equal((true, "settings"), (Ok(r), How(r)));
        Assert.StartsWith("dry run: would open Mantle Settings", Reason(r));
        r = await w.Exec("www.example.com");
        Assert.Equal((true, "url"), (Ok(r), How(r)));
        Assert.Contains("example.com", Reason(r));
        Assert.Equal(0, w.Execs);
    });

    [Fact]
    public void Nothing_a_line_break_and_a_line_that_is_no_text_answer_in_words() => T(true, async w =>
    {
        var r = await w.Exec("  ");
        Assert.Equal((false, RunLine.Nothing, null), (Ok(r), Reason(r), How(r)));
        r = await w.Exec("calc\nnotepad");
        Assert.Equal((false, RunLine.LineBreak), (Ok(r), Reason(r)));
        r = await w.Call("exec", new JsonObject { ["line"] = 42 });
        Assert.Equal((false, RunLine.Nothing), (Ok(r), Reason(r)));
        Assert.Equal(0, w.Execs);
    });

    // ---------------------------------------------------------------- history

    [Fact]
    public void History_is_what_ran_here_newest_first_then_Windows_own_without_repeats() => T(false, async w =>
    {
        w.R.Platform.Answer("run.exec", "{\"ok\":true,\"pid\":9}");
        await w.Exec("perfmon /report");
        await w.Exec("%appdata%");
        await w.Exec("ms-settings:display");
        Assert.Equal(["ms-settings:display", "%appdata%", "perfmon /report", "git", "SystemPropertiesPerformance.exe"], await w.History());
        Assert.Equal(["ms-settings:display", "%appdata%", "perfmon /report"], w.Saved());
    });

    [Fact]
    public void Saved_history_is_read_back_and_a_test_run_never_reads_Windows_own() => T(true, async w =>
    {
        Assert.Equal(["regedit", "calc"], await w.History());
        Assert.DoesNotContain(w.R.Platform.Calls, c => c.Verb == "run.mru");
    }, w => w.Store.Put("history", new JsonArray("regedit", 7, "calc", "REGEDIT")));

    [Fact]
    public void A_history_that_cannot_be_saved_still_runs_the_line_and_says_so_in_the_log() => T(true, async w =>
    {
        w.Store.FailWrites = "the disk is full";
        Assert.True(Ok(await w.Exec("perfmon /report")));
        Assert.Equal(["perfmon /report"], await w.History());
        Assert.True(w.R.Logged("history could not be saved"));
    });

    [Fact]
    public void The_folder_being_typed_is_listed_folders_first() => T(true, async w =>
    {
        w.List = d => d.TrimEnd('\\') == @"C:\made" ? [new("alpine.txt", false), new("beta.txt", false), new("alpha", true)] : throw new IOException();
        var r = await w.Call("complete", new JsonObject { ["typed"] = @"C:\made\al" });
        Assert.Equal(@"C:\made\al", r.GetProperty("typed").GetString());
        Assert.Equal([@"C:\made\alpha\", @"C:\made\alpine.txt"], r.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("text").GetString()!));
        r = await w.Call("complete", new JsonObject { ["typed"] = @"C:\gone\al" });
        Assert.Equal(0, r.GetProperty("items").GetArrayLength());
    });

    // ---------------------------------------------------------------- a live run, on a fake helper

    [Fact]
    public void Live_an_answer_within_the_wait_started_it() => T(false, async w =>
    {
        w.R.Platform.SetStatus(PlatformState.Ok, "up", new PlatformInfo(4242, false, "fake"));
        w.R.Platform.Answer("run.exec", "{\"ok\":true,\"code\":0,\"pid\":99,\"ticket\":\"r1\"}");
        var r = await w.Exec("git");
        Assert.Equal((true, 99, false), (Ok(r), Pid(r), Dry(r)));
        Assert.False(w.LastExec().TryGetProperty("dryRun", out _));
        Assert.Equal([4242], w.Granted);
    });

    [Fact]
    public void Live_the_administrator_prompt_ends_as_the_run_event_early_or_late() => T(false, async w =>
    {
        w.R.Platform.Answer("run.exec", "{\"pending\":true,\"ticket\":\"r2\"}");
        var t = w.Exec("regedit", admin: true);
        w.R.Platform.Raise("run", "{\"ticket\":\"other\",\"ok\":true,\"pid\":1}");
        w.R.Platform.Raise("run", "{\"ticket\":\"r2\",\"ok\":true,\"pid\":77}");
        Assert.Equal(77, Pid(await t));

        w.R.Platform.Handle("run.exec", _ => { w.R.Platform.Raise("run", "{\"ticket\":\"r3\",\"ok\":true,\"pid\":55}"); return Json("{\"pending\":true,\"ticket\":\"r3\"}"); });
        Assert.Equal(55, Pid(await w.Exec("regedit", admin: true)));

        w.R.Platform.Answer("run.exec", "{\"pending\":true,\"ticket\":\"r4\"}");
        t = w.Exec("regedit", admin: true);
        w.R.Platform.Raise("run", "{\"ticket\":\"r4\",\"ok\":false,\"code\":1223}");
        var r = await t;
        Assert.Equal((false, "You said no to the administrator prompt, so \"regedit\" didn't run."), (Ok(r), Reason(r)));
    });

    [Theory]
    [InlineData(true, 180, RunExec.AdminTimedOut)]
    [InlineData(false, 30, "Windows hasn't said whether \"git\" started. It may still open.")]
    public void Live_no_outcome_in_time_says_it_may_still_run(bool admin, int seconds, string words) => T(false, async w =>
    {
        w.R.Platform.Answer("run.exec", "{\"pending\":true,\"ticket\":\"r5\"}");
        var t = w.Exec("git", admin);
        for (int i = 0; i < 400 && (w.Execs == 0 || w.Time.PendingTimers == 0); i++) await Task.Delay(5);   // the path check has a timer of its own, before run.exec
        w.Time.AdvanceMs(seconds * 1000 - 100);
        await Task.Delay(20);
        Assert.False(t.IsCompleted);
        w.Time.AdvanceMs(200);
        var r = await t;
        Assert.Equal((false, words), (Ok(r), Reason(r)));
    });

    [Fact]
    public void Live_a_folder_opens_File_Explorer_while_Mantle_Files_is_not_built_and_says_so() => T(false, async w =>
    {
        var r = await w.Exec("%appdata%", admin: true);
        Assert.Equal((true, "folder", "opened File Explorer: Mantle's files window is not in the native build yet"), (Ok(r), How(r), Reason(r)));
        Assert.Equal(@"C:\Users\tester\AppData\Roaming", Assert.Single(w.Started).FileName);
    });

    [Fact]
    public void Live_a_folder_opens_in_Mantle_Files_and_as_administrator_is_told_it_is_the_same() => T(false, async w =>
    {
        w.Files = WindowState.Opened;
        var r = await w.Exec("%appdata%", admin: true);
        Assert.Equal((true, "folder", "A folder opens the same way as administrator or not."), (Ok(r), How(r), Reason(r)));
        r = await w.Exec("%appdata%");
        Assert.Equal((true, "folder", true), (Ok(r), How(r), string.IsNullOrEmpty(Reason(r))));
        Assert.Empty(w.Started);
        w.Files = WindowState.Off;
        r = await w.Exec("%appdata%");
        Assert.Equal((true, "opened File Explorer: Mantle Files is switched off (Settings > Mantle)"), (Ok(r), Reason(r)));
        Assert.Single(w.Started);
    });

    [Fact]
    public void A_sleeping_share_is_left_after_its_wait_and_Windows_decides() => T(true, async w =>
    {
        using var asleep = new System.Threading.ManualResetEventSlim();
        try
        {
            w.Stat = _ => { asleep.Wait(TimeSpan.FromSeconds(20)); return true; };
            w.List = _ => { asleep.Wait(TimeSpan.FromSeconds(20)); return [new RunEntry("films", true)]; };
            var t = w.Exec(@"\\sleepy\share");
            for (int i = 0; i < 400 && !t.IsCompleted; i++) { await Task.Delay(5); if (w.Time.PendingTimers > 0) w.Time.AdvanceMs(1500); }
            Assert.Equal((true, "exec"), (Ok(await t), How(await t)));
            Assert.Equal(@"\\sleepy\share", w.LastExec().GetProperty("file").GetString());

            var c = w.Call("complete", new JsonObject { ["typed"] = @"\\sleepy\share\f" });
            for (int i = 0; i < 400 && !c.IsCompleted; i++) { await Task.Delay(5); if (w.Time.PendingTimers > 0) w.Time.AdvanceMs(800); }
            Assert.Equal(0, (await c).GetProperty("items").GetArrayLength());
        }
        finally { asleep.Set(); }
    });

    [Fact]
    public void A_share_gets_a_second_and_a_half_to_say_what_it_is_and_800_ms_to_list_a_folder() => T(true, async w =>
    {
        using var asleep = new System.Threading.ManualResetEventSlim();
        try
        {
            w.Stat = _ => { asleep.Wait(TimeSpan.FromSeconds(60)); return true; };
            w.List = _ => { asleep.Wait(TimeSpan.FromSeconds(60)); return []; };
            async Task GivenUpAfter(Func<Task> ask, int ms)
            {
                // the call's own timer, not any timer: one left from the start could end in the first call, and the second
                // then waited for a count that never came, until the share itself woke up
                int others = w.Time.DueIn(ms);
                var since = System.Diagnostics.Stopwatch.StartNew();
                var asked = ask();
                while (w.Time.DueIn(ms) <= others && !asked.IsCompleted && since.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(5);
                Assert.True(w.Time.DueIn(ms) > others, $"nothing was set to give up in {ms} ms (asked {since.ElapsedMilliseconds} ms ago, answered: {asked.IsCompleted})");
                w.Time.AdvanceMs(ms - 1);
                await Task.Delay(20);
                Assert.False(asked.IsCompleted, "given up before " + ms + " ms");
                w.Time.AdvanceMs(1);
                await asked;
            }
            await GivenUpAfter(() => w.Call("complete", new JsonObject { ["typed"] = @"\\sleepy\share\f" }), 800);
            // "Documents" is asked of the disk once (from the profile), then it is a name for Windows
            await GivenUpAfter(() => w.Exec("Documents"), 1500);
        }
        finally { asleep.Set(); }
    });

    [Fact]
    public void Live_an_address_goes_to_the_browser_ftp_to_Windows_and_a_page_Mantle_Settings_has_not_got_to_Windows_Settings() => T(false, async w =>
    {
        w.R.Platform.Answer("run.exec", "{\"ok\":true,\"pid\":9}");
        Assert.True(Ok(await w.Exec("https://example.com/a")));
        var p = Assert.Single(w.Started);
        Assert.Equal((@"C:\b\Quartz.exe", @"C:\b|https://example.com/a"), (p.FileName, string.Join("|", p.ArgumentList)));

        Assert.True(Ok(await w.Exec("ftp://files.example.com/pub")));
        Assert.Equal("ftp://files.example.com/pub", w.LastExec().GetProperty("file").GetString());
        Assert.Single(w.Started);

        Assert.Equal((true, "settings"), (Ok(await w.Exec("ms-settings:display")), w.Settings.Count == 1 ? "settings" : "not Mantle's"));
        Assert.Single(w.Started);
        var r = await w.Exec("ms-settings:made-up-page");
        Assert.Equal((true, "settings"), (Ok(r), How(r)));
        Assert.Single(w.Settings);
        Assert.Equal(("ms-settings:made-up-page", true), (w.Started[^1].FileName, w.Started[^1].UseShellExecute));
    });

    [Fact]
    public void Live_an_outcome_nobody_waited_for_is_kept_a_minute_and_no_longer() => T(false, async w =>
    {
        void Early(string ticket, int pid) => w.R.Platform.Raise("run", "{\"ticket\":\"" + ticket + "\",\"ok\":true,\"pid\":" + pid + "}");
        async Task Dropped(Task t, string why)
        {
            for (int i = 0; i < 400 && w.Time.PendingTimers == 0 && !t.IsCompleted; i++) await Task.Delay(5);
            Assert.False(t.IsCompleted, why);
        }
        Early("a", 11);
        w.Time.AdvanceMs(60_000);
        Early("b", 12);                                                      // the clearing out runs as a new one comes in
        w.R.Platform.Answer("run.exec", "{\"pending\":true,\"ticket\":\"a\"}");
        Assert.Equal(11, Pid(await w.Exec("regedit")));
        w.Time.AdvanceMs(60_001);
        Early("c", 13);
        w.R.Platform.Answer("run.exec", "{\"pending\":true,\"ticket\":\"b\"}");
        var t = w.Exec("regedit");
        await Dropped(t, "an outcome from over a minute ago was used");
        Early("b", 14);
        Assert.Equal(14, Pid(await t));
    });

    [Fact]
    public void Windows_own_history_is_read_once_for_each_start_of_the_helper_with_four_seconds_to_answer() => T(false, async w =>
    {
        int Reads() => w.R.Platform.Calls.Count(c => c.Verb == "run.mru");
        Assert.Equal(1, Reads());
        for (int i = 0; i < 3; i++) await w.History();
        w.R.Platform.Answer("run.exec", "{\"ok\":true}");
        await w.Exec("calc");
        Assert.Equal(1, Reads());                                            // the open path answers from memory
        w.R.Platform.Answer("run.mru", "{\"items\":[\"winver\"]}");
        w.R.Platform.Start();
        Assert.Equal(2, Reads());
        Assert.Equal(["calc", "winver"], await w.History());
        Assert.All(w.R.Platform.Calls.Where(c => c.Verb == "run.mru"), c => Assert.Equal((TimeSpan.FromSeconds(4), "{}"), (c.Timeout, c.ArgsJson)));
    });

    [Theory]
    [InlineData(false, false, "exec: started")]
    [InlineData(false, true, "admin exec: started")]
    [InlineData(true, false, "exec: dry run")]
    [InlineData(true, true, "admin exec: dry run")]
    public void The_log_tells_started_from_a_dry_run(bool test, bool admin, string line) => T(test, async w =>
    {
        if (!test) w.R.Platform.Answer("run.exec", "{\"ok\":true}");
        Assert.True(Ok(await w.Exec("zephyrine --token quux", admin)));
        Assert.EndsWith(line, Assert.Single(w.R.Lines, l => l.Contains("exec:", StringComparison.Ordinal)));
        Assert.DoesNotContain(w.R.Lines, l => l.Contains("zephyrine", StringComparison.Ordinal));
    });

    [Fact]
    public void Live_not_found_an_old_helper_and_no_helper_each_have_their_words() => T(false, async w =>
    {
        w.R.Platform.Answer("run.exec", "{\"ok\":false,\"code\":2,\"message\":\"The system cannot find the file specified.\"}");
        var r = await w.Exec("notarealprogram");
        Assert.Equal("Windows can't find \"notarealprogram\". Check the spelling, then try again.", Reason(r));
        w.R.Platform.Handle("run.exec", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: run.exec"));
        Assert.Equal(RunExec.HelperOld, Reason(await w.Exec("git")));
        w.R.Platform.SetStatus(PlatformState.Down, "it stopped");
        int before = w.Execs;
        Assert.Equal(RunExec.HelperDown, Reason(await w.Exec("git")));
        Assert.Equal(before, w.Execs);
        Assert.Empty(w.Saved());
    });

    [Fact]
    public void The_helpers_own_refusal_reads_as_a_sentence()
    {
        Assert.Equal("Test mode: nothing was started.", RunExec.HelperProblem("refused: sidecar is passive (--test)"));
        Assert.Equal("Mantle's helper did not say why it refused.", RunExec.HelperProblem(" "));
        Assert.Equal("No answer in 3 s.", RunExec.HelperProblem("no answer in 3 s"));
        Assert.Equal(RunExec.HelperOld, RunExec.HelperProblem("Unknown command: run.exec"));
    }

    // ---------------------------------------------------------------- nothing typed reaches the log

    [Fact]
    public void The_log_says_what_kind_of_line_ran_and_never_the_line() => T(false, async w =>
    {
        w.R.Platform.Handle("run.exec", _ => PlatformReply.Fail(PlatformOutcome.Failed, "cannot start zephyrine --token quux"));
        await w.Exec("zephyrine --token quux", admin: true);
        w.R.Platform.Answer("run.exec", "{\"ok\":false,\"code\":5,\"message\":\"zephyrine is blocked\"}");
        await w.Exec("zephyrine");
        w.StartError = "zephyrine";
        await w.Exec("www.zephyrine.example/quux");
        await w.Exec("%appdata%");
        Assert.True(w.R.Logged("admin exec: refused"));
        Assert.True(w.R.Logged("url: refused"));
        Assert.True(w.R.Logged("folder: refused"));
        Assert.DoesNotContain(w.R.Lines, l => l.Contains("zephyrine", StringComparison.OrdinalIgnoreCase) || l.Contains("quux", StringComparison.Ordinal) || l.Contains("AppData", StringComparison.Ordinal));
    }, w => w.R.Platform.Handle("run.mru", _ => PlatformReply.Fail(PlatformOutcome.Failed, "zephyrine is not readable")));

    // ---------------------------------------------------------------- Win+R

    [Fact]
    public void The_module_fields_are_Electrons()
    {
        var a = typeof(RunFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("run", "Run (Win+R)", true, true), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.Equal(["Win+R"], a.Chords);
    }

    [Fact]
    public void Win_R_opens_the_launcher_in_Run_mode_and_a_launcher_that_cannot_open_gives_the_chord_back() => T(false, async w =>
    {
        var was = RunFeature.OpenLauncher;
        try
        {
            string? no = null; var asked = new List<string>();
            RunFeature.OpenLauncher = (mode, why) => { asked.Add(mode + " " + why); return no; };
            Assert.Equal((true, RunFeature.Ready), (w.R.Hub.Piece("run").Ok, w.R.Hub.Piece("run").Reason));
            await w.R.Host.ApplyLiveAsync();                                 // live: only then is the hook told anything (a --test host never asks it)
            Assert.Contains("Win+R", w.R.LastHotkeyJson);
            w.R.Platform.Raise("chord", "{\"chord\":\"Win+R\"}");
            Assert.Equal(["run Win+R"], asked);
            Assert.True(w.R.Hub.Piece("run").Ok);
            no = "its window could not be made";
            w.R.Platform.Raise("chord", "{\"chord\":\"Win+R\"}");
            Assert.Equal((false, "Win+R cannot open the launcher: its window could not be made"), (w.R.Hub.Piece("run").Ok, w.R.Hub.Piece("run").Reason));
            int calls = w.R.HotkeyCalls;
            w.Time.AdvanceMs(31);
            Assert.Equal(calls + 1, w.R.HotkeyCalls);                        // the hook is told again, now without Win+R: Windows' own Run box opens
            Assert.DoesNotContain("Win+R", w.R.LastHotkeyJson);
        }
        finally { RunFeature.OpenLauncher = was; }
    });

    [Fact]
    public void An_old_helper_hands_Win_R_back_to_Windows_and_says_why() => T(false, async w =>
    {
        Assert.Equal((false, RunExec.HelperOld), (w.R.Hub.Piece("run").Ok, w.R.Hub.Piece("run").Reason));
        await w.R.Host.ApplyLiveAsync();
        w.Time.AdvanceMs(31);
        Assert.Equal(0, w.R.HotkeyCalls);                                    // nothing is left to take: the hook is never told of Win+R
        Assert.Equal("Win+R: Windows' own until it is healthy again", w.R.Hub.Piece("run").KeysReason);
    }, w => w.R.Platform.Handle("run.resolve", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: run.resolve")));

    [Fact]
    public void Each_start_of_the_helper_asks_again_whether_it_knows_Run() => T(true, w =>
    {
        w.R.Platform.Handle("run.resolve", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: run.resolve"));
        Assert.True(w.R.Hub.Piece("run").Ok);
        w.R.Platform.Start();                                                // an older exe came up in its place
        Assert.Equal((false, RunExec.HelperOld), (w.R.Hub.Piece("run").Ok, w.R.Hub.Piece("run").Reason));
        w.R.Platform.Answer("run.resolve", "{}");
        w.R.Platform.Start();
        Assert.Equal((true, RunFeature.Ready), (w.R.Hub.Piece("run").Ok, w.R.Hub.Piece("run").Reason));
        Assert.All(w.R.Platform.Calls.Where(c => c.Verb == "run.resolve"), c => Assert.Contains("cmd.exe", c.ArgsJson));
        return Task.CompletedTask;
    });

    [Fact]
    public void Passing_trouble_with_the_probe_keeps_Win_R() => T(true, w =>
    {
        Assert.True(w.R.Hub.Piece("run").Ok);
        Assert.True(w.R.Logged("run.resolve probe failed"));
        return Task.CompletedTask;
    }, w => w.R.Platform.Handle("run.resolve", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 4 s")));
}
