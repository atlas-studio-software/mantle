using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Layouts;
using Mantle.Core.Features.Run;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Features.Layouts;

// The [Feature("layouts")] half (lib/features/layouts.js) on the feature host's test rig: the commands the top bar, the
// launcher and the pop-up send, what they answer, what is saved, what is logged. The Windows is made up.
public class LayoutsFeatureTests
{
    const string File = @"features\layouts.json";
    const string Fixture = @"C:\fx\mantle-layouts-fixture.exe";

    /// The rig, a made-up Windows with one window of the "user" and one of the test, and the launcher's rows.
    sealed class Desk
    {
        public readonly Rig R;
        public readonly LauncherLayouts Launcher = new();
        public readonly List<string> Started = new();
        public string? PlaceFails, ReadFails;
        public string Windows = User + "," + Alpha;
        public Action? OnRead, OnPlace;
        public Func<(string? Kept, string? Error)>? Keep;
        public const string User = """{"hwnd":"11","pid":1,"exe":"C:\\Demo\\browser\\node_modules\\electron\\dist\\electron.exe","desc":"Electron","title":"Secret plan - Quartz","ours":false,"state":"normal","monitor":"1","frame":{"x":0,"y":44,"w":960,"h":1036},"normal":{"x":0,"y":44,"w":960,"h":1036}}""";
        public const string Alpha = """{"hwnd":"31","pid":5,"exe":"C:\\fx\\mantle-layouts-fixture.exe","desc":"Fixture","title":"Mantle layouts fixture Alpha","ours":true,"state":"normal","monitor":"1","frame":{"x":960,"y":44,"w":960,"h":1036},"normal":{"x":960,"y":44,"w":960,"h":1036}}""";
        public const string Elevated = """{"hwnd":"41","pid":6,"exe":"C:\\Demo\\Panel.exe","desc":"Secret Panel","title":"Panel","ours":true,"elevated":true,"state":"normal","monitor":"1","frame":{"x":0,"y":44,"w":400,"h":400},"normal":{"x":0,"y":44,"w":400,"h":400}}""";

        public Desk(Rig r)
        {
            R = r;
            r.Platform.Start();
            r.Platform.Handle("layouts.windows", _ => {
                OnRead?.Invoke();
                return ReadFails != null ? PlatformReply.Fail(PlatformOutcome.Failed, ReadFails) : PlatformReply.Success(Lay.J(
                    $$$"""{"monitors":[{"id":"1","device":"\\\\.\\DISPLAY1","primary":true,"dpi":120,"bounds":{"x":0,"y":0,"w":1920,"h":1080},"work":{"x":0,"y":44,"w":1920,"h":1036}}],"windows":[{{{Windows}}}]}"""));
            });
            r.Platform.Handle("layouts.place", a => { OnPlace?.Invoke(); return PlaceFails != null ? PlatformReply.Fail(PlatformOutcome.Failed, PlaceFails)
                : a.TryGetProperty("dryRun", out var dry) && dry.GetBoolean() ? PlatformReply.Success(Lay.J("""{"dryRun":true,"would":"put its frame at x"}"""))
                : PlatformReply.Success(Lay.J($$"""{"placed":true,"already":false,"exact":true,"frame":{{a.GetProperty("frame").GetRawText()}}}""")); });
        }

        public FeatureDescriptor D() => FeatureDescriptor.Of(typeof(LayoutsFeature).GetCustomAttribute<FeatureAttribute>()!, () => new LayoutsFeature(
            new LayoutsFeature.Host(new HostClock(R.Time), Launcher, _ => true, (exe, _) => { Started.Add(exe); return new((true, null)); }, Lay.Quartz, Keep)));

        public async Task Load() { R.Host.Load(new[] { D() }); await R.Host.Installed; }

        public MemoryStore Store => R.Stores.Get(File);
        public IEnumerable<JsonElement> Places(bool dry) => R.Platform.Calls.Where(c => c.Verb == "layouts.place").Select(c => Lay.J(c.ArgsJson)).Where(a => a.TryGetProperty("dryRun", out _) == dry);
        public JsonElement State => (JsonElement)R.Events.ReplayValue(LayoutsFeature.StateEvent)!;
        public JsonElement Toast => (JsonElement)R.Events.Published.Last(p => p.Name == LayoutsFeature.ToastEvent).Payload!;
        public int Toasts => R.Events.Published.Count(p => p.Name == LayoutsFeature.ToastEvent);

        public async Task<JsonElement> Call(string verb, JsonObject? args = null)
        {
            var t = R.Bus.CallAsync("layouts." + verb, args).AsTask();
            for (int i = 0; i < 4000 && !t.IsCompleted; i++) { await Task.Yield(); R.Time.AdvanceMs(10); }
            CommandResult r = await t;
            return r.Ok ? r.Result : Lay.J(new JsonObject { ["ok"] = false, ["reason"] = r.Error }.ToJsonString());
        }
        public Task<JsonElement> Save(string name, bool replace = false) => Call("save", new JsonObject { ["name"] = name, ["replace"] = replace });
        public Task<JsonElement> Restore(string name, bool dry = false) => Call("restore", new JsonObject { ["name"] = name, ["wait"] = true, ["dryRun"] = dry });
    }

    static void T(Func<Desk, Task> body, bool test = true, Action<Desk>? before = null) => HostLoop.Run(async (_, time) => {
        var d = new Desk(new Rig(time, test));
        before?.Invoke(d);
        await d.Load();
        await body(d);
    });

    static bool Ok(JsonElement r) => r.GetProperty("ok").GetBoolean();
    static string S(JsonElement r, string key) => r.GetProperty(key).GetString() ?? "";
    static string Why(JsonElement r) { Assert.False(Ok(r), r.GetRawText()); return S(r, "reason"); }
    static JsonObject Rename(string from, string to) => new() { ["from"] = from, ["to"] = to };

    [Fact]
    public void It_is_on_by_default_named_in_the_tray_and_rests_while_a_game_runs()
    {
        var a = typeof(LayoutsFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("layouts", "Window layouts (Mantle menu > Layouts)", true, true), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.True(a.Chords is null or { Length: 0 });
    }

    [Fact]
    public void A_save_in_a_test_run_keeps_only_the_tests_window_and_never_a_title() => T(async d => {
        var r = await d.Save("Work");
        Assert.True(Ok(r), r.GetRawText());
        Assert.Equal(1, r.GetProperty("count").GetInt32());
        Assert.Contains(r.GetProperty("lines").EnumerateArray(), l => l.GetString()!.Contains("test run: fixtures only"));
        Assert.StartsWith("Saved Work: 1 window (", S(r, "text"));
        string saved = d.Store.Snapshot().GetRawText();
        Assert.DoesNotContain("Alpha", saved);
        Assert.DoesNotContain("Secret", saved);
        Assert.Contains("mantle-layouts-fixture.exe", saved);
        Assert.Equal("Work", S(d.State.GetProperty("layouts")[0], "name"));
        Assert.Equal(S(r, "text"), S(d.Toast, "text"));
    });

    [Fact]
    public void A_name_in_use_needs_Replace_which_keeps_its_place_and_spelling() => T(async d => {
        await d.Save("Work");
        await d.Save("Play");
        Assert.Contains("already a layout with that name", Why(await d.Save("work")));
        Assert.Equal(2, d.Store.Writes);
        var r = await d.Save("work", true);
        Assert.True(Ok(r));
        Assert.True(r.GetProperty("replaced").GetBoolean());
        Assert.StartsWith("Replaced Work: 1 window", S(r, "text"));
        Assert.Equal(new[] { "Work", "Play" }, d.State.GetProperty("layouts").EnumerateArray().Select(l => S(l, "name")));
        Assert.Contains("needs a name", Why(await d.Save("  ")));
    });

    [Fact]
    public void The_twenty_fifth_layout_is_refused_and_a_replace_still_works() => T(async d => {
        for (int i = 1; i <= 24; i++) Assert.True(Ok(await d.Save("L" + i)));
        Assert.Equal("Mantle keeps 24 layouts: delete one first", Why(await d.Save("L25")));
        Assert.True(Ok(await d.Save("L3", true)));
    });

    [Fact]
    public void Nothing_to_save_a_helper_that_fails_and_a_file_that_cannot_be_written_are_all_said() => T(async d => {
        d.Windows = Desk.User;
        Assert.StartsWith("there are no windows on screen to save (", Why(await d.Save("Work")));
        Assert.Equal(("Work: not saved", "warn"), (S(d.Toast, "text"), S(d.Toast, "tone")));
        d.Windows = Desk.Alpha;
        d.ReadFails = "sidecar not running";
        string why = Why(await d.Save("Work"));
        Assert.StartsWith("could not read the open windows (", why);
        Assert.DoesNotContain("sidecar", why);
        d.ReadFails = null;
        d.Store.FailWrites = "the disk is full";
        Assert.Equal("could not save it (the disk is full)", Why(await d.Save("Work")));
        Assert.Equal(0, d.State.GetProperty("layouts").GetArrayLength());
        d.Store.FailWrites = null;
        Assert.True(Ok(await d.Save("Work")));
    });

    [Fact]
    public void Each_layout_is_a_launcher_row_that_runs_it() => T(async d => {
        await d.Save("Work");
        var row = Assert.Single(d.Launcher.Rows());
        Assert.Contains("Work", JsonSerializer.Serialize(row.ToString()));
        var dry = await d.Launcher.RunAsync(LauncherLayouts.Prefix + "Work", true);
        Assert.True(dry.Ok, dry.Reason);
        Assert.StartsWith("dry run: Work", dry.Reason);
        d.Windows = Desk.User;   // the saved app is not open: this one waits for it, the launcher does not
        var asked = d.Launcher.RunAsync(LauncherLayouts.Prefix + "Work", false);
        Assert.True(asked.IsCompleted);
        Assert.True((await asked).Ok);
        for (int i = 0; i < 3000 && d.State.GetProperty("busy").ValueKind == JsonValueKind.String; i++) { await Task.Yield(); d.R.Time.AdvanceMs(10); }
        Assert.StartsWith("Work", S(d.Toast, "text"));
        await d.Call("rename", Rename("Work", "Desk"));
        Assert.Equal("Layout: Desk", Assert.Single(d.Launcher.Rows()).Name);
        await d.Call("rename", Rename("Desk", "Work"));
        await d.Call("delete", new JsonObject { ["name"] = "Work" });
        Assert.Empty(d.Launcher.Rows());
        Assert.False((await d.Launcher.RunAsync(LauncherLayouts.Prefix + "Work", false)).Ok);
    });

    [Fact]
    public void A_restore_moves_the_window_then_undo_puts_it_back_once() => T(async d => {
        await d.Save("Work");
        d.Windows = Desk.User + "," + Desk.Alpha.Replace("\"x\":960", "\"x\":200", StringComparison.Ordinal);
        var r = await d.Restore("work");
        Assert.True(Ok(r), r.GetRawText());
        var a = Assert.Single(d.Places(false));
        Assert.Equal("31", S(a, "hwnd"));
        Assert.Equal(960, a.GetProperty("frame").GetProperty("x").GetDouble());
        Assert.Equal(("Work", 1), (S(d.State.GetProperty("canUndo"), "name"), d.State.GetProperty("canUndo").GetProperty("count").GetInt32()));
        Assert.True(d.Toast.GetProperty("undo").GetBoolean());
        Assert.Equal(S(r, "text"), S(await d.Call("last"), "text"));
        var u = await d.Call("undo");
        Assert.True(Ok(u), u.GetRawText());
        Assert.Equal("Work: 1 window back where it was", S(u, "text"));
        Assert.Equal(200, d.Places(false).Last().GetProperty("frame").GetProperty("x").GetDouble());
        Assert.Equal(JsonValueKind.Null, d.State.GetProperty("canUndo").ValueKind);
        Assert.Contains("nothing to undo", Why(await d.Call("undo")));
        Assert.Empty(d.Started);
    });

    /// SNAP-118: a game that starts while windows are being placed gets the one in hand, no further one, and no program
    /// opened over it.
    [Fact]
    public void A_game_starting_in_the_middle_of_a_restore_moves_no_further_window_and_starts_no_program() => T(async d => {
        static string Fx(string hwnd, string title, string exe) => Desk.Alpha.Replace("\"hwnd\":\"31\"", $"\"hwnd\":\"{hwnd}\"", StringComparison.Ordinal)
            .Replace("fixture Alpha", "fixture " + title, StringComparison.Ordinal).Replace("mantle-layouts-fixture.exe", exe, StringComparison.Ordinal);
        d.Windows = Fx("31", "Alpha", "one.exe") + "," + Fx("32", "Beta", "two.exe") + "," + Fx("33", "Gamma", "three.exe");
        Assert.Equal(3, (await d.Save("Work")).GetProperty("count").GetInt32());
        d.Windows = Fx("31", "Alpha", "one.exe") + "," + Fx("32", "Beta", "two.exe");   // the third program is closed
        Task? rest = null;
        d.OnPlace = () => rest ??= d.R.Host.RestAllAsync("a game runs");
        await d.Restore("Work");
        Assert.NotNull(rest);
        await rest!;
        Assert.Single(d.Places(false));
        Assert.Empty(d.Started);
    }, test: false);

    [Fact]
    public void Undo_takes_back_only_the_last_restore() => T(async d => {
        await d.Save("Work");
        foreach (int x in new[] { 200, 300 }) {
            d.Windows = Desk.Alpha.Replace("\"x\":960", $"\"x\":{x}", StringComparison.Ordinal);
            Assert.True(Ok(await d.Restore("Work")));
        }
        Assert.True(Ok(await d.Call("undo")));
        Assert.Equal(300, d.Places(false).Last().GetProperty("frame").GetProperty("x").GetDouble());
        Assert.Contains("nothing to undo", Why(await d.Call("undo")));
    });

    [Fact]
    public void List_state_and_last_answer_what_is_saved_and_what_happened() => T(async d => {
        Assert.True((await d.Call("last")).GetProperty("none").GetBoolean());
        await d.Save("Work");
        Assert.Contains("\"name\":\"Work\"", (await d.Call("list")).GetRawText());
        var s = await d.Call("state");
        Assert.True(s.GetProperty("enabled").GetBoolean());
        foreach (string key in new[] { "layouts", "test", "busy", "problem", "canUndo" }) Assert.True(s.TryGetProperty(key, out _), key);
        await d.Restore("Work");
        Assert.Equal(JsonValueKind.Object, (await d.Call("state")).GetProperty("last").ValueKind);
        var last = await d.Call("last");
        foreach (string key in new[] { "text", "lines", "counts", "via" }) Assert.True(last.TryGetProperty(key, out _), key);
    });

    [Fact]
    public void Undo_is_offered_for_ten_minutes() => T(async d => {
        await d.Save("Work");
        d.Windows = Desk.Alpha.Replace("\"x\":960", "\"x\":200", StringComparison.Ordinal);
        await d.Restore("Work");
        d.R.Time.AdvanceMs(LayoutsFeature.UndoForMs + 1);
        Assert.Equal(JsonValueKind.Null, d.State.GetProperty("canUndo").ValueKind);
        Assert.Contains("for 10 minutes", Why(await d.Call("undo")));
    });

    [Fact]
    public void An_undo_that_could_not_start_can_be_tried_again() => T(async d => {
        await d.Save("Work");
        d.Windows = Desk.Alpha.Replace("\"x\":960", "\"x\":200", StringComparison.Ordinal);
        await d.Restore("Work");
        d.ReadFails = "sidecar not running";
        var no = await d.Call("undo");
        Why(no);
        Assert.True(no.GetProperty("told").GetBoolean());
        Assert.Equal(("Work: not undone", true), (S(d.Toast, "text"), d.Toast.GetProperty("undo").GetBoolean()));
        d.ReadFails = null;
        Assert.True(Ok(await d.Call("undo")));
    });

    [Fact]
    public void A_dry_run_restore_moves_nothing_and_offers_no_undo() => T(async d => {
        await d.Save("Work");
        var r = await d.Restore("Work", true);
        Assert.True(Ok(r));
        Assert.StartsWith("dry run: Work", S(r, "reason"));
        Assert.Empty(d.Places(false));
        Assert.Equal(JsonValueKind.Null, d.State.GetProperty("canUndo").ValueKind);
    });

    [Fact]
    public void A_restore_from_the_menu_answers_at_once_and_a_second_one_waits_its_turn() => T(async d => {
        await d.Save("Work");
        d.Windows = Desk.User;   // the saved app is not open: the restore waits for it
        var first = await d.R.Bus.CallAsync("layouts.restore", new JsonObject { ["name"] = "Work" });
        Assert.True(first.Result.GetProperty("ok").GetBoolean());
        Assert.True(first.Result.GetProperty("started").GetBoolean());
        if (d.State.GetProperty("busy").ValueKind == JsonValueKind.String) {
            var second = await d.R.Bus.CallAsync("layouts.restore", new JsonObject { ["name"] = "Work" });
            Assert.Equal("another layout is being put back right now", second.Result.GetProperty("reason").GetString());
        }
        for (int i = 0; i < 3000 && d.State.GetProperty("busy").ValueKind == JsonValueKind.String; i++) { await Task.Yield(); d.R.Time.AdvanceMs(10); }
        Assert.Equal(JsonValueKind.Null, d.State.GetProperty("busy").ValueKind);
        Assert.StartsWith("Work", S(d.Toast, "text"));
    });

    [Fact]
    public void Two_at_once_a_restore_refuses_a_second_restore_an_undo_and_deleting_it() => T(async d => {
        await d.Save("Work");
        d.Windows = Desk.Alpha.Replace("\"x\":960", "\"x\":200", StringComparison.Ordinal);
        await d.Restore("Work");
        var during = new List<string>();
        d.OnRead = () => {
            d.OnRead = null;
            foreach (var (verb, args) in new[] { ("restore", new JsonObject { ["name"] = "Work" }), ("undo", new JsonObject()), ("delete", new JsonObject { ["name"] = "Work" }) }) {
                var t = d.R.Bus.CallAsync("layouts." + verb, args);
                during.Add(t.IsCompleted ? t.Result.Result.GetProperty("reason").GetString()! : "still running");
            }
        };
        Assert.True(Ok(await d.Restore("Work")));
        Assert.Equal(new[] { "another layout is being put back right now", "a layout is being put back right now: try again when it is done", "that layout is being put back right now" }, during);
    });

    [Fact]
    public void Rename_and_delete_work_and_say_why_not() => T(async d => {
        await d.Save("Work");
        await d.Save("Play");
        Assert.Equal("there is already a layout with that name", Why(await d.Call("rename", Rename("Work", "PLAY"))));
        Assert.True(Ok(await d.Call("rename", Rename("Work", "WORK"))));   // only its spelling
        Assert.True(Ok(await d.Call("rename", Rename("work", "Deep  work"))));
        Assert.Equal("Renamed WORK to Deep work", S(d.Toast, "text"));
        Assert.Contains("needs a name", Why(await d.Call("rename", Rename("Play", " "))));
        Assert.Contains("no layout with that name", Why(await d.Call("rename", Rename("Gone", "X"))));
        Assert.Contains("no layout with that name", Why(await d.Restore("Work")));
        d.Store.FailWrites = "the disk is full";
        Assert.Equal("could not rename it (the disk is full)", Why(await d.Call("rename", Rename("Play", "X"))));
        Assert.Equal("could not delete it (the disk is full)", Why(await d.Call("delete", new JsonObject { ["name"] = "Play" })));
        d.Store.FailWrites = null;
        Assert.True(Ok(await d.Call("delete", new JsonObject { ["name"] = "play" })));
        Assert.Equal("Deleted the layout Play", S(d.Toast, "text"));
        Assert.Contains("no layout with that name", Why(await d.Call("delete", new JsonObject { ["name"] = "Play" })));
        Assert.Equal(new[] { "Deep work" }, d.State.GetProperty("layouts").EnumerateArray().Select(l => S(l, "name")));
    });

    [Fact]
    public void Names_are_said_on_screen_and_never_in_the_log() => T(async d => {
        d.Windows = Desk.Alpha + "," + Desk.Elevated;
        await d.Save("Quiet name");
        Assert.Contains(d.Toast.GetProperty("lines").EnumerateArray(), l => l.GetString()!.StartsWith("Secret Panel left out", StringComparison.Ordinal));
        d.Windows = Desk.Alpha.Replace("\"x\":960", "\"x\":200", StringComparison.Ordinal);
        await d.Restore("Quiet name");
        d.PlaceFails = "that window has closed";
        await d.Call("undo");
        await d.Call("rename", Rename("Quiet name", "Other name"));
        Assert.True(d.R.Logged("an app left out"));
        Assert.True(d.R.Logged("undid a layout restore: 0 of 1 window(s) back; an app: "));
        foreach (string word in new[] { "Secret", "Quiet", "Other name", "Alpha", ".exe", "Fixture:" })
            Assert.DoesNotContain(d.R.Lines, l => l.Contains(word, StringComparison.Ordinal));
    });

    [Fact]
    public void Switched_off_every_command_says_so_and_the_launcher_has_no_rows() => T(async d => {
        await d.Save("Work");
        d.R.Host.SetEnabled("layouts", false, "the tray");
        foreach (var (verb, args) in new[] { ("save", new JsonObject { ["name"] = "X" }), ("restore", new JsonObject { ["name"] = "Work" }), ("undo", null), ("rename", Rename("Work", "X")), ("delete", new JsonObject { ["name"] = "Work" }) })
            Assert.Contains("switched off", Why(await d.Call(verb, args)));
        Assert.False(d.State.GetProperty("enabled").GetBoolean());
        Assert.Empty(d.Launcher.Rows());
        Assert.Contains("switched off in the tray", (await d.Launcher.RunAsync(LauncherLayouts.Prefix + "Work", false)).Reason);
        d.R.Host.SetEnabled("layouts", true, "the tray");
        await Task.Yield();
        Assert.Single(d.Launcher.Rows());
        Assert.True(d.State.GetProperty("enabled").GetBoolean());
    });

    [Fact]
    public void With_the_helper_down_save_and_restore_say_try_again_and_rename_still_works() => T(async d => {
        await d.Save("Work");
        d.R.Platform.SetStatus(PlatformState.Down, "it stopped");
        Assert.Contains("window helper isn’t running", Why(await d.Save("X")));
        Assert.Contains("try again in a moment", Why(await d.Restore("Work")));
        Assert.True(Ok(await d.Call("rename", Rename("Work", "Desk"))));
    });

    // ---- the saved file ----

    [Fact]
    public void A_file_that_could_not_be_read_is_kept_and_said() => T(async d => {
        Assert.Contains("kept as layouts.json.unreadable", S(d.State, "problem"));
        Assert.True(d.R.Logged("the saved layouts: "));
        Assert.True(Ok(await d.Save("Work")));
        Assert.Equal(JsonValueKind.Null, d.State.GetProperty("problem").ValueKind);
    }, before: d => { d.Store.State = ReadState.Corrupt; d.Store.Reason = "the saved settings were not used: layouts.json is not valid JSON; kept as layouts.json.unreadable, starting from defaults"; });

    [Fact]
    public void A_partly_bad_file_keeps_its_good_layouts_and_a_copy_before_anything_is_saved()
    {
        int copies = 0;
        T(async d => {
            Assert.Equal(1, copies);
            Assert.Equal("layouts.json: 1 saved layout and 1 saved window in it could not be read and are left out; a copy is kept as layouts.json.unreadable", S(d.State, "problem"));
            Assert.Equal("Good", S(Assert.Single(d.State.GetProperty("layouts").EnumerateArray()), "name"));
            Assert.True(Ok(await d.Save("Work")));
            Assert.Equal(1, copies);
        }, before: d => { Partly(d); d.Keep = () => { copies++; return ("layouts.json.unreadable", null); }; });
    }

    [Fact]
    public void Without_that_copy_nothing_is_saved_until_it_can_be_made()
    {
        string? error = JsonStore.CopyWhy("ENOSPC", false);
        T(async d => {
            Assert.Contains("nothing is saved over it until it can be", S(d.State, "problem"));
            string why = Why(await d.Save("Work"));
            Assert.Contains("could not save it (", why);
            foreach (string said in new[] { S(d.State, "problem"), why }) {
                Assert.Contains("the disk is full", said);
                Assert.DoesNotMatch(@"\bE[A-Z]{3,}\b", said);
            }
            Assert.Equal(0, d.Store.Writes);
            error = null;
            Assert.True(Ok(await d.Save("Work")));
        }, before: d => { Partly(d); d.Keep = () => error == null ? ("layouts.json.unreadable", null) : (null, error); });
    }

    static void Partly(Desk d)
    {
        d.Store.State = ReadState.Ok;
        d.Store.Put("layouts", JsonNode.Parse($"[{new SavedLayout("Good", null, [Lay.E()]).ToJson().ToJsonString().Replace("\"entries\":[", "\"entries\":[{\"exe\":42},", StringComparison.Ordinal)},7]"));
    }

    [Fact]
    public void The_copy_never_replaces_an_older_one_and_a_restart_makes_no_second_copy()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-layouts-keep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string at = Path.Combine(dir, "layouts.json");
            JsonStore Open() => new(dir, new DataFileSpec("layouts.json", 2, false, 0, false, "test"), new SafeFile(WriteGate.Scratch(dir)), new ListLog());
            Assert.Equal((null, null), Open().KeepCopy());
            System.IO.File.WriteAllText(at, "{\"layouts\":[7]}", new UTF8Encoding(false));
            Assert.Equal(("layouts.json.unreadable", null), Open().KeepCopy());
            Assert.Equal(("layouts.json.unreadable", null), Open().KeepCopy());
            System.IO.File.WriteAllText(at, "{\"layouts\":[8]}", new UTF8Encoding(false));
            var (kept, error) = Open().KeepCopy();
            Assert.Null(error);
            Assert.StartsWith("layouts.json.unreadable-", kept);
            Assert.Equal("{\"layouts\":[7]}", System.IO.File.ReadAllText(at + ".unreadable"));
            Assert.Equal("{\"layouts\":[8]}", System.IO.File.ReadAllText(Path.Combine(dir, kept!)));
            Assert.Equal(3, Directory.GetFiles(dir).Length);
        } finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("EPERM", false, "Windows did not allow it")]
    [InlineData("EPERM", true, "Windows did not allow it")]
    [InlineData("EACCES", false, "Windows did not allow it")]
    [InlineData("ENOSPC", false, "the disk is full")]
    [InlineData("EIO", true, "the disk could not be read")]
    [InlineData("EIO", false, "it could not be copied")]
    [InlineData("EBUSY", true, "it could not be copied")]
    [InlineData("anything else", false, "it could not be copied")]
    public void Why_there_is_no_copy_is_said_in_plain_words(string code, bool reading, string words) => Assert.Equal(words, JsonStore.CopyWhy(code, reading));

    [Theory]
    [InlineData("blocked", "Windows did not allow it", "EPERM")]
    [InlineData("in use", "it could not be copied", "EBUSY")]
    [InlineData("refused", "it could not be copied", "refused")]
    public void A_copy_that_fails_gives_words_to_the_screen_and_the_code_to_the_log_and_no_path_to_either(string how, string words, string code)
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-layouts-keep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string at = Path.Combine(dir, "layouts.json");
            System.IO.File.WriteAllText(at, "{\"layouts\":[\"Zebra Sofa\"]}", new UTF8Encoding(false));
            if (how == "blocked") Directory.CreateDirectory(at + ".unreadable.tmp");   // a folder where the copy is written first
            using var held = how == "in use" ? new FileStream(at, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            var log = new ListLog();
            var gate = how == "refused" ? WriteGate.Never("a gate that says no to " + dir) : WriteGate.Scratch(dir);
            var (kept, error) = new JsonStore(dir, new DataFileSpec("layouts.json", 2, false, 0, false, "test"), new SafeFile(gate), log).KeepCopy();
            Assert.Null(kept);
            Assert.Equal(words, error);
            string line = Assert.Single(log.Lines, l => l.Contains("the copy aside failed", StringComparison.Ordinal));
            Assert.Contains("(" + code, line);
            Assert.DoesNotContain(dir, log.All, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Zebra", log.All);
            Assert.False(System.IO.File.Exists(at + ".unreadable"));
        } finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_layouts_name_never_reaches_the_log(bool test) => T(async d => {
        const string first = "Zebra Sofa", second = "Velvet Kettle";
        Assert.True(Ok(await d.Save(first)));
        Assert.False(Ok(await d.Save(first)));                       // the name is taken
        Assert.True(Ok(await d.Save(first, replace: true)));
        Assert.True(Ok(await d.Restore(first, dry: true)));
        Assert.True(Ok(await d.Restore(first)));
        await d.Call("undo");
        d.PlaceFails = "Windows said no";
        await d.Restore(first);
        d.PlaceFails = null;
        d.ReadFails = "the windows could not be read";
        Assert.False(Ok(await d.Restore(first)));
        Assert.False(Ok(await d.Save(second)));
        d.ReadFails = null;
        Assert.True(Ok(await d.Call("rename", Rename(first, second))));
        Assert.False(Ok(await d.Call("rename", Rename(first, second))));   // it is gone
        Assert.False(Ok(await d.Restore(first)));
        Assert.True(Ok(await d.Restore(second)));
        Assert.Contains(d.R.Events.Published, p => p.Payload is JsonElement e && e.GetRawText().Contains(second, StringComparison.Ordinal));   // the screen does say it
        Assert.True(Ok(await d.Call("delete", new JsonObject { ["name"] = second })));

        Assert.True(d.R.Logged("saved a layout of "));
        Assert.True(d.R.Logged("replaced a layout of "));
        Assert.True(d.R.Logged("put a layout back"));
        foreach (string word in new[] { "Zebra", "Sofa", "Velvet", "Kettle" })
            Assert.DoesNotContain(d.R.Lines, l => l.Contains(word, StringComparison.OrdinalIgnoreCase));
    }, test);

    /// The bus writes every refused command down: the name in its arguments is not in that line.
    [Fact]
    public void A_refused_layout_command_is_logged_without_the_name()
    {
        var lines = new List<string>();
        var log = new CallLog(lines.Add);
        log.Result("layouts.save", new JsonObject { ["name"] = "Zebra Sofa", ["replace"] = false }, CommandResult.Fail("not now"));
        log.Result("layouts.restore", new JsonObject { ["name"] = "Zebra Sofa", ["via"] = "the Mantle menu" }, CommandResult.Fail("not now"));
        log.Result("layouts.rename", Rename("Zebra Sofa", "Velvet Kettle"), CommandResult.Fail("not now"));
        Assert.Equal(3, lines.Count);
        Assert.DoesNotContain(lines, l => l.Contains("Zebra", StringComparison.Ordinal) || l.Contains("Velvet", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2, "the program is not there")]
    [InlineData(5, "Windows did not allow it")]
    [InlineData(32, "the program is busy (being updated?)")]
    [InlineData(740, "it only runs as administrator: open it yourself")]
    [InlineData(1, "Windows could not start it")]
    public void A_program_that_does_not_start_says_why_without_a_number(int code, string words) =>
        Assert.Equal(words, LayoutsFeature.StartWhy(new System.ComponentModel.Win32Exception(code)));
}
