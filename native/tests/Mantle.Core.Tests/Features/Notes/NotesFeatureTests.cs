using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Notes;
using Mantle.Core.Keys;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// lane r10-notes: [Feature("notes")] (lib/features/notes.js) on the feature host's test rig: a fake sidecar, a manual
// clock, the notes folder under a fresh temp root and a scratch write gate. Nothing here touches Documents.
// The LOSS rows (saved on close, on quit, on session end, on blur; at most one debounce of typing at risk) are each
// their own test, named Loss_...
[Collection("notes feature")]
public sealed partial class NotesFeatureTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "mantle-notesf-test-" + Guid.NewGuid().ToString("N")[..8]);
    const string Secret = "my bank PIN is 4321";

    public NotesFeatureTests()
    {
        NotesFeature.ResetModule();
        Directory.CreateDirectory(Path.Combine(_root, "data"));
    }

    public void Dispose()
    {
        NotesFeature.ResetModule();
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string Data => Path.Combine(_root, "data");
    string Dir => Path.Combine(Data, "Mantle Notes");
    string NotesMd => Path.Combine(Dir, "notes.md");
    string OnDisk() => File.Exists(NotesMd) ? File.ReadAllText(NotesMd) : "";

    sealed class K { public Rig R = null!; public NotesFeature F => NotesFeature.Current!; }

    void T(Func<K, Task> body, bool surface = true, string? dir = null, Action? dropPad = null, SafeFile? safe = null) => HostLoop.Run(async (_, time) =>
    {
        var k = new K { R = new Rig(time, test: false) };
        k.R.HookTakesAll();
        k.R.Platform.Start();
        var h = new NotesFeature.Host(Dir: dir ?? Dir, Safe: safe ?? new SafeFile(WriteGate.Scratch(Data)), Clock: new HostClock(time),
            LocalNow: () => new DateTime(2026, 11, 24, 15, 0, 0), RescueDir: Data, Sleep: _ => { }, Surface: surface, DropPad: dropPad);
        var a = typeof(NotesFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new NotesFeature(h)) });
        await k.R.Host.Installed;
        await k.R.Host.ApplyLiveAsync();
        await body(k);
    });

    // A live run (test: false): the chord comes from the hook, never FireChord (that one is --test only).
    static KeyDelivery Hook(K k) => k.R.Host.RouteChord("Win+Alt+N", "hook");

    static async Task<JsonElement> Call(K k, string verb, JsonObject? args = null)
    {
        var r = await k.R.Bus.CallAsync("notes." + verb, args);
        Assert.True(r.Ok, r.Error);
        return r.Result;
    }

    static string Type(K k, string text) { string id = k.F.Pad.Active.Id; Assert.True(k.F.Edit(id, text)); return id; }

    [Fact]
    public void The_feature_is_notes_on_by_default_rests_for_games_and_claims_Win_Alt_N()
    {
        var a = typeof(NotesFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("notes", "Quick notes (Win+Alt+N)", true, true), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.Equal(new[] { "Win+Alt+N" }, a.Chords);
        Assert.True(ChordTable.IsChord("Win+Alt+N"));
    }

    [Fact]
    public void Win_Alt_N_opens_the_closed_pad_with_the_caret_in_the_text_and_closes_the_open_one() => T(async k =>
    {
        Assert.True(k.R.Hub.Piece("notes").Ok);
        Assert.Equal(NotesFeature.Healthy, k.R.Hub.Piece("notes").Reason);
        Assert.Equal("Win+Alt+N or the notes icon on the top bar opens the pad", NotesFeature.Healthy);
        Assert.Contains("Win+Alt+N", k.R.Host.Wanted().Chords);
        Assert.True(Hook(k).Delivered);
        Assert.True(k.F.IsOpen);
        Assert.Contains(k.R.Events.Published, p => p.Name == NotesFeature.OpenEvent && ((JsonElement)p.Payload!).GetProperty("focus").GetBoolean());
        Hook(k);
        Assert.False(k.F.IsOpen);
        await Task.Yield();
    });

    [Fact]
    public void Switched_off_the_chord_goes_back_to_Windows_an_open_pad_closes_and_open_is_refused_in_words() => T(async k =>
    {
        await Call(k, "open");
        Assert.True(k.F.IsOpen);
        k.R.Host.SetEnabled("notes", false, "the tray");
        Assert.False(k.F.IsOpen);
        Assert.DoesNotContain("Win+Alt+N", k.R.Host.Wanted().Chords);
        Assert.False(Hook(k).Delivered);
        var r = await k.R.Bus.CallAsync("notes.open");
        Assert.False(r.Ok);
        Assert.Equal(NotesFeature.OffWords, r.Error);
    });

    [Fact]
    public void Without_a_pad_surface_the_feature_is_unhealthy_and_Win_Alt_N_stays_Windows_own() => T(async k =>
    {
        var p = k.R.Hub.Piece("notes");
        Assert.False(p.Ok);
        Assert.Equal(NotesFeature.NoSurface, p.Reason);
        Assert.DoesNotContain("Win+Alt+N", k.R.Host.Wanted().Chords);
        Assert.False(Hook(k).Delivered);
        await Task.Yield();
    }, surface: false);

    [Fact]
    public void While_resting_the_chord_is_Windows_own() => T(async k =>
    {
        Assert.Equal(new[] { "notes" }, await k.R.Host.RestAllAsync("VALORANT runs"));
        Assert.DoesNotContain("Win+Alt+N", k.R.Host.Wanted().Chords);
        Assert.False(Hook(k).Delivered);
        await k.R.Host.WakeAllAsync("VALORANT exited");
        Assert.Contains("Win+Alt+N", k.R.Host.Wanted().Chords);
    });

    [Fact]
    public void A_toggle_from_a_click_that_already_closed_the_pad_stays_closed_and_the_chord_is_exempt_from_the_grace() => T(async k =>
    {
        Assert.Equal("already closed by the click that pressed the icon", (await Call(k, "toggle", new JsonObject { ["wasOpen"] = true })).GetProperty("why").GetString());
        await Call(k, "toggle");
        k.F.Blurred(closes: true);
        Assert.False(k.F.IsOpen);
        Assert.Equal("closed by the same click", (await Call(k, "toggle", new JsonObject { ["via"] = "icon" })).GetProperty("why").GetString());
        Hook(k);
        Assert.True(k.F.IsOpen);
    });

    [Fact]
    public void Loss_typing_is_saved_400_ms_after_it_stops() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "first words");
        k.R.Time.AdvanceMs(300);
        Assert.DoesNotContain("first words", OnDisk(), StringComparison.Ordinal);
        k.R.Time.AdvanceMs(150);
        Assert.Equal("<!-- mantle:note -->\nfirst words\n", OnDisk());
        Assert.False(k.F.Pad.Dirty);
    });

    [Fact]
    public void Loss_a_long_burst_is_on_disk_3_s_after_its_first_key_so_a_crash_costs_at_most_that() => T(async k =>
    {
        await Call(k, "open");
        string id = k.F.Pad.Active.Id;
        string text = "";
        for (int i = 0; i < 30; i++) { text += "x"; k.F.Edit(id, text); k.R.Time.AdvanceMs(100); }
        Assert.Contains("<!-- mantle:note -->\nxxx", OnDisk(), StringComparison.Ordinal);   // saved mid-burst, by the 3 s cap
    });

    // lane r11-notes-gate: the app hands the pad no folder and no profile of its own (App.xaml.cs passes Host.Gate.NotesProfile),
    // so a live run's pad saves where the gate's notes rule points: <the gate's profile>\Documents\Mantle Notes\notes.md.
    [Fact]
    public void A_live_pad_given_only_the_gate_saves_in_the_gates_own_Mantle_Notes_folder() => HostLoop.Run(async (_, time) =>
    {
        string profile = Path.Combine(_root, "profile");
        var args = LaunchArgs.Parse(new[] { "--live" });
        var paths = DataPaths.Resolve(args, n => n == "APPDATA" ? Path.Combine(_root, "appdata") : null, Path.GetTempPath());
        var gate = WriteGate.For(paths, args, () => null, profile, NotesPaths.DocsRoot(profile));
        var k = new K { R = new Rig(time, test: false) };
        k.R.HookTakesAll();
        k.R.Platform.Start();
        var h = new NotesFeature.Host(Safe: new SafeFile(gate), Clock: new HostClock(time), LocalNow: () => new DateTime(2026, 11, 25, 3, 0, 0),
            RescueDir: Data, Sleep: _ => { }, UserProfile: gate.NotesProfile, Surface: true);
        var a = typeof(NotesFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new NotesFeature(h)) });
        await k.R.Host.Installed;
        await k.R.Host.ApplyLiveAsync();
        await Call(k, "open");
        Type(k, "saved through the notes rule");
        await Call(k, "close");
        string saved = Path.Combine(NotesPaths.LiveDir(profile), "notes.md");
        Assert.Equal("<!-- mantle:note -->\nsaved through the notes rule\n", File.ReadAllText(saved));
        Assert.True(k.F.Saved["ok"]!.GetValue<bool>());
        Assert.Equal(new[] { saved }, Directory.GetFileSystemEntries(NotesPaths.LiveDir(profile)));   // no tmp left behind
    });

    // stage 11: the app configures the notes feature (NotesFeature.Configure, as App.xaml.cs does) with the host's own clock,
    // so the pad's timers run on it, not on a clock of its own: the 400 ms autosave fires when THAT clock moves.
    [Fact]
    public void A_configured_pad_runs_its_timers_on_the_host_clock_it_was_given() => HostLoop.Run(async (_, time) =>
    {
        var hostClock = new HostClock(time);
        var k = new K { R = new Rig(time, test: false) };
        k.R.HookTakesAll();
        k.R.Platform.Start();
        NotesFeature.Configure(new NotesFeature.Host(Dir: Dir, Safe: new SafeFile(WriteGate.Scratch(Data)), Clock: hostClock,
            LocalNow: () => new DateTime(2026, 11, 25, 4, 0, 0), RescueDir: Data, Sleep: _ => { }, Surface: true));
        var a = typeof(NotesFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new NotesFeature()) });   // no Host given: the configured one
        await k.R.Host.Installed;
        await k.R.Host.ApplyLiveAsync();
        Assert.Same(hostClock, k.F.Clock);
        await Call(k, "open");
        Type(k, "on the host clock");
        time.AdvanceMs(300);
        Assert.DoesNotContain("on the host clock", OnDisk(), StringComparison.Ordinal);
        time.AdvanceMs(150);
        Assert.Equal("<!-- mantle:note -->\non the host clock\n", OnDisk());
    });

    [Fact]
    public void Loss_closing_the_pad_saves_at_once() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "typed then closed");
        await Call(k, "close");
        Assert.Equal("<!-- mantle:note -->\ntyped then closed\n", OnDisk());
    });

    [Fact]
    public void Loss_losing_focus_saves_at_once() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "typed then clicked away");
        k.F.Blurred(closes: false);
        Assert.Equal("<!-- mantle:note -->\ntyped then clicked away\n", OnDisk());
    });

    [Fact]
    public void Loss_quitting_saves_text_typed_inside_the_debounce() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "typed just before quit");
        await k.R.Host.StopAllAsync("quit");
        Assert.Equal("<!-- mantle:note -->\ntyped just before quit\n", OnDisk());
    });

    [Fact]
    public void Loss_a_session_end_saves_text_typed_inside_the_debounce() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "typed as Windows signs out");
        await k.R.Host.StopAllAsync("Windows is ending the session");
        Assert.Equal("<!-- mantle:note -->\ntyped as Windows signs out\n", OnDisk());
    });

    [Fact]
    public void Loss_a_quit_that_cannot_save_writes_a_rescue_file_beside_the_settings() => T(async k =>
    {
        await Call(k, "open");
        Type(k, Secret);
        await k.R.Host.StopAllAsync("quit");
        var rescue = NotesStore.ListRescue(Data);
        Assert.Single(rescue);
        Assert.Equal("<!-- mantle:note -->\n" + Secret + "\n", File.ReadAllText(rescue[0]));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }, dir: Path.Combine(Path.GetTempPath(), "mantle-notesf-outside-" + Guid.NewGuid().ToString("N")[..8]));   // outside the gate: every save refused

    [Fact]
    public void Loss_unsaved_notes_at_a_rest_are_carried_and_saved_at_wake() => T(async k =>
    {
        await Call(k, "open");
        File.WriteAllText(Dir, "a file in the way of the folder");   // the save at rest fails
        Type(k, "typed as the game started");
        await k.R.Host.RestAllAsync("VALORANT runs");
        Assert.True(NotesFeature.Carrying);
        File.Delete(Dir);
        await k.R.Host.WakeAllAsync("VALORANT exited");
        Assert.False(NotesFeature.Carrying);
        Assert.Equal("<!-- mantle:note -->\ntyped as the game started\n", OnDisk());
    });

    [Fact]
    public void A_failed_save_keeps_the_text_says_why_once_and_tries_again_every_5_s() => T(async k =>
    {
        await Call(k, "open");
        File.WriteAllText(Dir, "a file in the way of the folder");
        Type(k, "kept in the pad");
        k.R.Time.AdvanceMs(450);
        Assert.False(k.F.Saved["ok"]!.GetValue<bool>());
        Assert.True(k.F.Pad.Dirty);
        k.R.Time.AdvanceMs(NotesAutosave.RetryMs * 2);
        Assert.Single(k.R.Lines, l => l.Contains("could not save", StringComparison.Ordinal));
        File.Delete(Dir);
        k.R.Time.AdvanceMs(NotesAutosave.RetryMs);
        Assert.Equal("<!-- mantle:note -->\nkept in the pad\n", OnDisk());
        Assert.True(k.F.Saved["ok"]!.GetValue<bool>());
    });

    [Fact]
    public void Privacy_no_log_line_or_state_push_carries_note_text_and_logs_name_no_path() => T(async k =>
    {
        await Call(k, "open");
        Type(k, Secret);
        k.R.Time.AdvanceMs(450);
        await Call(k, "close");
        Assert.DoesNotContain(k.R.Lines, l => l.Contains(Secret, StringComparison.Ordinal) || l.Contains(Dir, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(k.R.Lines, l => l.Contains("1 note, " + Secret.Length + " characters", StringComparison.Ordinal));
        foreach (var p in k.R.Events.Published.Where(p => p.Name.StartsWith("notes.", StringComparison.Ordinal)))
            Assert.DoesNotContain(Secret, ((JsonElement)p.Payload!).GetRawText(), StringComparison.Ordinal);
    });

    [Fact]
    public void A_deleted_note_is_in_deleted_md_before_it_leaves_notes_md() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "keep me");
        await Call(k, "new");
        Type(k, "delete me");
        k.R.Time.AdvanceMs(450);
        var r = k.F.DeleteNote(k.F.Pad.Active.Id);
        Assert.True(r.Ok, r.Reason);
        Assert.Contains("delete me", File.ReadAllText(Path.Combine(Dir, "deleted.md")), StringComparison.Ordinal);
        Assert.Equal("<!-- mantle:note -->\nkeep me\n", OnDisk());
    });

    [Fact]
    public void Opening_reads_the_users_existing_notes_without_writing_them() => T(async k =>
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(NotesMd, "<!-- mantle:note -->\nfrom Electron\n<!-- mantle:note -->\nsecond\n");
        var before = File.GetLastWriteTimeUtc(NotesMd);
        await Call(k, "open");
        Assert.Equal(new[] { "from Electron", "second" }, k.F.Pad.Texts());
        await Call(k, "close");
        Assert.Equal(before, File.GetLastWriteTimeUtc(NotesMd));   // nothing typed, nothing written
        Assert.Equal(2, (await Call(k, "state")).GetProperty("count").GetInt32());
    });

    // ---- round 3b: the pad's window life (NOTE-019, NOTE-021, NOTE-022), Electron master 6f5735bb lib/features/notes.js ----

    [Fact]
    public void After_10_min_closed_the_pads_window_is_dropped_and_the_next_open_makes_it_again() => T(async k =>
    {
        await Call(k, "open");
        Assert.True((await Call(k, "state")).GetProperty("windowUp").GetBoolean());
        await Call(k, "close");
        k.R.Time.AdvanceMs(NotesFeature.IdleMs - 1);
        Assert.Equal(0, _drops);
        k.R.Time.AdvanceMs(1);
        Assert.Equal(1, _drops);
        Assert.False((await Call(k, "state")).GetProperty("windowUp").GetBoolean());
        Assert.True(k.R.Logged("the notes pad's window was closed after 10 min unused"));
        await Call(k, "open");   // an open in between cancels the wait
        k.R.Time.AdvanceMs(NotesFeature.IdleMs * 2);
        Assert.Equal(1, _drops);
    }, dropPad: () => _drops++);

    [Fact]
    public void Unsaved_notes_keep_the_pads_window_after_10_min_and_the_wait_starts_again() => T(async k =>
    {
        await Call(k, "open");
        Type(k, Secret);
        await Call(k, "close");   // the gate refuses every write, so the note stays unsaved
        Assert.True(k.F.Pad.Dirty);
        k.R.Time.AdvanceMs(NotesFeature.IdleMs);
        Assert.Equal(0, _drops);
        Assert.True(k.R.Logged("kept the notes pad's window after 10 min closed: its notes are not saved yet"));
        Assert.True((await Call(k, "state")).GetProperty("windowUp").GetBoolean());
        k.R.Time.AdvanceMs(NotesFeature.IdleMs);   // the wait started again, and the notes are still not saved
        Assert.Equal(0, _drops);
        Assert.DoesNotContain(k.R.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }, dropPad: () => _drops++, safe: new SafeFile(WriteGate.Never("the disk is full")));

    [Fact]
    public void A_broken_pad_window_is_said_in_health_keeps_the_notes_and_the_next_open_is_healthy_again() => T(async k =>
    {
        await Call(k, "open");
        var id = Type(k, "kept through a crash");
        k.F.SurfaceBroke("the notes pad's window crashed");
        Assert.False(k.R.Hub.Piece("notes").Ok);
        Assert.Equal("the notes pad's window crashed" + NotesFeature.BrokeTail, k.R.Hub.Piece("notes").Reason);
        Assert.False(k.F.IsOpen);
        Assert.Equal("kept through a crash", k.F.Pad.Notes.Single(n => n.Id == id).Text);
        await Call(k, "open");
        Assert.True(k.R.Hub.Piece("notes").Ok);
        Assert.Equal(NotesFeature.Healthy, k.R.Hub.Piece("notes").Reason);
    });

    [Fact]
    public void A_hung_pad_window_is_unhealthy_until_it_answers_again() => T(async k =>
    {
        await Call(k, "open");
        k.F.SurfaceHung(true);
        Assert.False(k.R.Hub.Piece("notes").Ok);
        Assert.Equal(NotesFeature.HungWords, k.R.Hub.Piece("notes").Reason);
        k.F.SurfaceHung(true);   // said once
        Assert.Single(k.R.Lines, l => l == "notes: " + NotesFeature.HungWords);
        k.F.SurfaceHung(false);
        Assert.True(k.R.Hub.Piece("notes").Ok);
        Assert.True(k.R.Logged("the notes pad responds again"));
    });

    /// NOTE-040: everything Mantle does with a paste between the key and the drawing, the quickest of five so a busy PC does
    /// not decide it. The text box's own part is Windows'.
    [Fact]
    public void A_paste_of_3_8_MB_is_taken_and_its_copy_made_in_under_150_ms() => T(async k =>
    {
        await Call(k, "open");
        string line = "a line of a long made-up text, about as long as lines are\n";
        string big = string.Concat(System.Linq.Enumerable.Repeat(line, 3_800_000 / line.Length + 1));
        string id = k.F.Pad.Active.Id;
        double best = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            string text = "take " + i + "\n" + big;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(k.F.Edit(id, text));
            var v = k.F.View();
            var tab = NotesPadLook.TabOf(v.Notes.Single(n => n.Id == id).Text);
            var foot = NotesPadLook.FootOf(v, v.NowMs, undoShown: false);
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
            Assert.Equal("take " + i, tab.Words);
            Assert.False(foot.Warn);
            Assert.Equal(text.Length, k.F.Pad.Active.Text.Length);
        }
        Assert.True(best < 150, "the quickest of five took " + best + " ms");
    });

    int _drops;

    // ---- round 3b, App half: the copy the pad surface reads, the slow-save clock, Try again ----

    [Fact]
    public void The_pads_copy_carries_the_text_and_the_save_due_400_ms_after_a_key_on_the_features_own_clock() => T(async k =>
    {
        await Call(k, "open");
        var before = k.F.View();
        string id = Type(k, Secret);
        var v = k.F.View();
        Assert.True(v.Dirty);
        Assert.Equal(v.NowMs + NotesAutosave.QuietMs, v.SaveDueAt);
        Assert.Equal(k.F.NowMs, v.NowMs);
        Assert.Equal(Secret, Assert.Single(v.Notes, n => n.Id == id).Text);
        Assert.Equal(before.Generation, v.Generation);                    // typing never replaces what the pad shows
        Assert.False(NotesPadLook.Slow(v.Dirty, v.SavedOk, v.SaveDueAt, v.NowMs + NotesAutosave.QuietMs + NotesPadLook.SlowMs - 1));
        Assert.True(NotesPadLook.Slow(v.Dirty, v.SavedOk, v.SaveDueAt, v.NowMs + NotesAutosave.QuietMs + NotesPadLook.SlowMs));
        k.R.Time.AdvanceMs(450);
        var after = k.F.View();
        Assert.False(after.Dirty);
        Assert.Null(after.SaveDueAt);
        Assert.True(after.SavedOk);
        Assert.NotNull(after.SavedAt);
        Assert.Equal("1 note · Saved 3:00 PM", NotesPadLook.FootOf(after, after.NowMs, false, _ => "3:00 PM").Words);
        Assert.DoesNotContain(k.R.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    });

    [Fact]
    public void A_file_that_cannot_be_read_opens_read_only_and_Try_again_reads_it_once_it_can_writing_nothing_over_it() => T(async k =>
    {
        Directory.CreateDirectory(NotesMd);                               // a folder where notes.md should be: not readable as notes
        await Call(k, "open");
        var v = k.F.View();
        Assert.False(v.Loaded);
        Assert.True(v.ReadOnly);
        Assert.Contains("is a folder, not a file", v.LoadError);
        var foot = NotesPadLook.FootOf(v, v.NowMs, false);
        Assert.True(foot.Warn && foot.TryAgain);
        Assert.StartsWith("Couldn't open your notes: ", foot.Words);
        Assert.False(k.F.TryLoadAgain());                                 // still a folder
        Assert.True(Directory.Exists(NotesMd));                           // nothing was written over it
        Directory.Delete(NotesMd);
        Assert.True(k.F.TryLoadAgain());
        var w = k.F.View();
        Assert.True(w.Loaded);
        Assert.Null(w.LoadError);
        Assert.True(w.Generation > v.Generation);                         // the pad replaces its shown text
        Assert.False(k.F.TryLoadAgain());                                 // already open: nothing read again
    });

    // ---- the notice line (the Product Designer's N4): the copy carries FILE NAMES only, Electron master 6f5735bb ui/notes/notes.js:135-139

    [Fact]
    public void The_pads_copy_names_the_outside_change_copy_and_the_newest_rescue_file_by_name_only()
    {
        File.WriteAllText(Path.Combine(Data, "notes-rescue 2026-11-20 101500.md"), "<!-- mantle:note -->\nolder run\n");
        File.WriteAllText(Path.Combine(Data, "notes-rescue 2026-11-22 090000.md"), "<!-- mantle:note -->\n" + Secret + "\n");
        Directory.CreateDirectory(Dir);
        File.WriteAllText(NotesMd, "<!-- mantle:note -->\nfrom Electron\n");
        T(async k =>
        {
            await Call(k, "open");
            var v = k.F.View();
            Assert.Null(v.OutsideName);
            Assert.Equal("notes-rescue 2026-11-22 090000.md", v.RescuedName);          // the newest, its name only
            Type(k, "typed here");
            File.WriteAllText(NotesMd, "<!-- mantle:note -->\nchanged in another editor, and longer\n");   // an outside change
            await Call(k, "close");                                                     // closing saves at once
            var w = k.F.View();
            Assert.Equal("notes (changed outside Mantle 2026-11-24 150000).md", w.OutsideName);
            var words = NotesPadLook.Notice(w)!;
            Assert.Equal("notes.md was changed outside Mantle: that version was kept as “notes (changed outside Mantle 2026-11-24 150000).md” · "
                + "Notes an earlier run could not save were kept in “notes-rescue 2026-11-22 090000.md”", words);
            Assert.DoesNotContain(Secret, words, StringComparison.Ordinal);            // never a note's text
            Assert.DoesNotContain(_root, words, StringComparison.OrdinalIgnoreCase);    // no folder, names only
        });
    }

    [Fact]
    public void Opening_after_an_outside_change_reads_the_file_again_on_the_same_tab_and_unsaved_text_wins_NOTE_060()
    {
        const string M = "<!-- mantle:note -->\n";
        Directory.CreateDirectory(Dir);
        File.WriteAllText(NotesMd, M + "one\n" + M + "two\n" + M + "three\n");
        T(async k =>
        {
            await Call(k, "open");
            k.F.Activated(k.F.Pad.Notes[1].Id);
            await Call(k, "close");
            File.WriteAllText(NotesMd, M + "one\n" + M + "two, changed in another editor\n" + M + "three\n");
            await Call(k, "open");
            Assert.Equal("two, changed in another editor", k.F.Pad.Active.Text);       // read again, the same tab open
            Assert.Equal(new[] { "one", "two, changed in another editor", "three" }, k.F.Pad.Notes.Select(n => n.Text));
            Assert.Null(k.F.View().OutsideName);                                        // nothing was at risk, so no copy
            Type(k, "typed here");
            File.WriteAllText(NotesMd, M + "someone else's, and rather longer than before\n");
            await Call(k, "open");                                                      // open again with unsaved text: it stays
            Assert.Equal("typed here", k.F.Pad.Active.Text);
            await Call(k, "close");
            Assert.Equal(M + "one\n" + M + "typed here\n" + M + "three\n", OnDisk());
            Assert.Equal(M + "someone else's, and rather longer than before\n",
                File.ReadAllText(Path.Combine(Dir, k.F.View().OutsideName!)));           // and the other version is kept
        });
    }

    static int Count(K k, string ev) => k.R.Events.Published.Count(p => p.Name == ev);
    static JsonElement Newest(K k, string ev) => (JsonElement)k.R.Events.Published.Last(p => p.Name == ev).Payload!;

    [Fact]
    public void Opening_the_open_pad_again_only_asks_for_the_caret_and_keeps_where_the_keyboard_goes_back_to_NOTE_010() => T(async k =>
    {
        await Call(k, "open", new JsonObject { ["app"] = "4242" });
        Assert.Equal("4242", k.F.RefocusTarget);
        string id = Type(k, "half a line");
        await Call(k, "open", new JsonObject { ["app"] = "777" });
        Assert.Equal(2, Count(k, NotesFeature.OpenEvent));
        Assert.True(Newest(k, NotesFeature.OpenEvent).GetProperty("focus").GetBoolean());
        Assert.True(k.F.IsOpen);
        Assert.Equal((id, "half a line"), (k.F.Pad.Active.Id, k.F.Pad.Active.Text));   // the same pad, its words untouched
        Assert.Equal("4242", k.F.RefocusTarget);                                       // the app it was opened over
        await Call(k, "close");                                                        // a close that is not Esc gives it to nobody
        Assert.Null(k.F.RefocusTarget);
        await Call(k, "open", new JsonObject { ["app"] = "0" });
        Assert.Null(k.F.RefocusTarget);                                                // "0" = no app was in front (NOTE-009)
    });

    [Fact]
    public void Notes_new_opens_a_closed_pad_and_adds_one_note_after_the_open_one_and_notes_open_adds_none_NOTE_013()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(NotesMd, "<!-- mantle:note -->\none\n<!-- mantle:note -->\ntwo\n");
        T(async k =>
        {
            Assert.False(k.F.IsOpen);
            await Call(k, "new");
            Assert.True(k.F.IsOpen);
            Assert.Equal(new[] { "one", "", "two" }, k.F.Pad.Notes.Select(n => n.Text));
            Assert.Equal(1, k.F.Pad.ActiveIndex);
            Assert.Equal(1, Count(k, NotesFeature.NewEvent));
            Assert.Equal(k.F.Pad.Active.Id, Newest(k, NotesFeature.NewEvent).GetProperty("id").GetString());
            await Call(k, "close");
            await Call(k, "open");
            Assert.Equal(new[] { "one", "two" }, k.F.Pad.Notes.Select(n => n.Text));   // the blank one went with the close
            Assert.Equal(1, Count(k, NotesFeature.NewEvent));
        });
    }

    [Fact]
    public void The_state_says_open_count_file_saved_outside_rescued_and_the_window_and_a_late_listener_gets_it_NOTE_014()
    {
        foreach (int day in new[] { 20, 21, 22, 23 })
            File.WriteAllText(Path.Combine(Data, $"notes-rescue 2026-11-{day} 090000.md"), "<!-- mantle:note -->\nkept\n");
        T(async k =>
        {
            var s = await Call(k, "state");
            Assert.False(s.GetProperty("open").GetBoolean());
            Assert.False(s.GetProperty("windowUp").GetBoolean());
            Assert.False(s.GetProperty("test").GetBoolean());
            Assert.Equal(JsonValueKind.Null, s.GetProperty("outside").ValueKind);
            Assert.Equal(JsonValueKind.Null, s.GetProperty("loadError").ValueKind);
            Assert.Equal(new[] { "notes-rescue 2026-11-21 090000.md", "notes-rescue 2026-11-22 090000.md", "notes-rescue 2026-11-23 090000.md" },
                s.GetProperty("rescued").EnumerateArray().Select(f => Path.GetFileName(f.GetString())));   // the last three
            await Call(k, "new");
            Type(k, "first words");
            k.R.Time.AdvanceMs(400);
            File.WriteAllText(NotesMd, "<!-- mantle:note -->\nsomeone else's, and rather longer\n");
            Type(k, "second words");
            await Call(k, "close");
            s = await Call(k, "state");
            Assert.Equal((false, true), (s.GetProperty("open").GetBoolean(), s.GetProperty("windowUp").GetBoolean()));
            Assert.Equal(k.F.Pad.Notes.Count, s.GetProperty("count").GetInt32());
            Assert.Equal((NotesMd, Dir), (s.GetProperty("file").GetString(), s.GetProperty("folder").GetString()));
            var saved = s.GetProperty("saved");
            Assert.True(saved.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Number, saved.GetProperty("at").ValueKind);
            Assert.Equal(JsonValueKind.Null, saved.GetProperty("reason").ValueKind);
            Assert.True(saved.GetProperty("rev").GetInt64() > 0);
            Assert.Equal("notes (changed outside Mantle 2026-11-24 150000).md", s.GetProperty("outside").GetProperty("name").GetString());
            Assert.Equal(s.GetRawText(), Newest(k, NotesFeature.StateEvent).GetRawText());   // the push says the same
            JsonElement late = default;   // a window that starts listening now is told the same at once
            using var sub = k.R.Events.Subscribe<JsonElement>(NotesFeature.StateEvent, v => late = v);
            Assert.Equal(s.GetRawText(), late.GetRawText());
        });
    }

    [Fact]
    public void The_open_note_is_remembered_in_active_and_written_only_when_it_changes_NOTE_035()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(NotesMd, "<!-- mantle:note -->\none\n<!-- mantle:note -->\ntwo\n<!-- mantle:note -->\nthree\n");
        T(async k =>
        {
            var store = k.R.Stores.Get("features\\notes.json");
            await Call(k, "open");
            Assert.Equal(0, k.F.Pad.ActiveIndex);
            await Call(k, "close");
            Assert.Equal(0, store.Writes);                       // still the first note: nothing to write
            await Call(k, "open");
            k.F.Activated(k.F.Pad.Notes[2].Id);
            Assert.True(store.TryGet("active", out var a));
            Assert.Equal(2, a.GetInt32());
            int once = store.Writes;
            Assert.Equal(1, once);
            k.F.Activated(k.F.Pad.Notes[2].Id);
            await Call(k, "close");
            await Call(k, "open");
            Assert.Equal(2, k.F.Pad.ActiveIndex);
            Assert.Equal(once, store.Writes);
        });
    }

    [Fact]
    public void A_delete_deleted_md_refuses_leaves_the_note_and_the_log_says_so_once_without_its_text_NOTE_074() => T(async k =>
    {
        await Call(k, "open");
        string id = Type(k, Secret);
        k.R.Time.AdvanceMs(400);
        Directory.CreateDirectory(Path.Combine(Dir, "deleted.md"));   // a folder where the file should be
        for (int i = 0; i < 3; i++)
        {
            var r = k.F.DeleteNote(id);
            Assert.False(r.Ok);
            Assert.False(string.IsNullOrWhiteSpace(r.Reason));
            k.R.Time.AdvanceMs(1000);
        }
        Assert.Equal(Secret, k.F.Pad.Active.Text);
        Assert.Contains(Secret, OnDisk(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, Assert.Single(k.R.Lines, l => l.Contains("a delete was refused", StringComparison.Ordinal)), StringComparison.Ordinal);
    });

    [Fact]
    public void Loss_notes_that_still_cannot_be_saved_at_wake_are_back_in_the_pad_unsaved_with_the_reason_NOTE_091() => T(async k =>
    {
        await Call(k, "open");
        File.WriteAllText(Dir, "a file in the way of the folder");
        Type(k, "typed as the game started");
        await k.R.Host.RestAllAsync("a game runs");
        await k.R.Host.WakeAllAsync("the game exited");               // the file is still in the way
        Assert.False(NotesFeature.Carrying);
        var v = k.F.View();
        Assert.Equal("typed as the game started", Assert.Single(v.Notes).Text);
        Assert.True(k.F.Pad.Dirty);
        Assert.False(k.F.Saved["ok"]!.GetValue<bool>());
        Assert.Contains("a file is in the way of the folder", k.F.Saved["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        File.Delete(Dir);
        k.R.Time.AdvanceMs(NotesAutosave.RetryMs);                    // and it is tried again by itself
        Assert.Equal("<!-- mantle:note -->\ntyped as the game started\n", OnDisk());
        Assert.True(k.F.Saved["ok"]!.GetValue<bool>());
    });

    [Fact]
    public void A_notes_md_over_8_MB_is_not_read_again_on_the_next_open_NOTE_063()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(NotesMd, "<!-- mantle:note -->\n" + new string('b', (int)NotesFormat.MaxBytes) + "\n");
        T(async k =>
        {
            await Call(k, "open");
            Assert.Contains("over the 8.0 MB the pad opens", k.F.Pad.LoadError, StringComparison.Ordinal);
            await Call(k, "close");
            using (new FileStream(NotesMd, FileMode.Open, FileAccess.Read, FileShare.None))   // a read would fail and give another reason
                await Call(k, "open");
            Assert.True(k.F.IsOpen);
            Assert.Contains("over the 8.0 MB the pad opens", k.F.Pad.LoadError, StringComparison.Ordinal);
            Assert.True(k.F.Pad.ReadOnly);
        });
    }
}
