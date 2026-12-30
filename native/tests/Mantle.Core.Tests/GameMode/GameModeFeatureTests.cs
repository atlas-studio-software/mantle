using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.GameMode;

/// <summary>
/// [Feature("gamemode")]: which game is in front, applying its profile, and putting everything back, against a made-up PC: its
/// open programs, the window in front and its power mode. The restore file is in a temp folder, never a real profile.
/// </summary>
public class GameModeFeatureTests
{
    const string Racer = "RocketLeague.exe", Shooter = "cs2.exe";

    /// A made-up PC behind the helper's verbs.
    sealed class Pc
    {
        public Rig R = null!;
        public string Dir = "";
        public string Front = "explorer.exe", Title = "", Source = "ac";
        public readonly List<string> Open = ["explorer.exe"];
        public readonly Dictionary<string, string> Mode = new() { ["ac"] = "balanced", ["battery"] = "balanced" };
        public string? Refuse, ScanFails;
        /// Runs inside a write, before it changes anything: what is on disk at that moment.
        public Action? AtWrite;

        public string RestorePath => Path.Combine(Dir, GameModeFeature.RecordName);
        public MemoryStore Settings => R.Stores.Get(@"features\gamemode.json");
        public int Count(string verb) => R.Platform.Calls.Count(c => c.Verb == verb);
        /// Everything that was asked, except the looks and reads that change nothing.
        public string[] Writes => R.Platform.Calls.Where(c => c.Verb is not ("gamemode.scan" or "powermode.get" or "windows")).Select(c => c.Verb).ToArray();

        /// A window comes to the front; the bar's news says so, as in the app.
        public void Go(string exe, string title = "")
        {
            Front = exe; Title = title;
            if (!Open.Contains(exe)) Open.Add(exe);
            R.Platform.Raise("topbar", "{\"kind\":\"focus\"}");
            R.Time.AdvanceMs(400);
        }
        /// The game ends: its program is gone, the desktop is in front.
        public void End(string exe) { Open.Remove(exe); Go("explorer.exe"); }

        public async Task<JsonElement> Ask(string cmd, object? args = null)
        {
            var a = args is null ? null : JsonNode.Parse(JsonSerializer.Serialize(args)) as JsonObject;
            return (await R.Bus.CallAsync("gamemode." + cmd, a)).Result;
        }
        public async Task<string> Line() => (await Ask("state")).GetProperty("line").GetString()!;
        public async Task<string?> Warn() => (await Ask("state")).GetProperty("warn").GetString();
        public Task<JsonElement> Choose(string exe, string value) => Ask("profile", new { exe, kind = "power", value });
        public GameNow Now => R.Host.GameWatch.Now;
    }

    static void T(Func<Pc, Task> body, bool test = false, Action<Pc>? before = null, IReadOnlyList<string>? testGames = null) => HostLoop.Run(async (_, time) =>
    {
        var pc = new Pc { R = new Rig(time, test), Dir = Path.Combine(Path.GetTempPath(), "mantle-gm-test-" + Guid.NewGuid().ToString("N")[..8]) };
        Directory.CreateDirectory(pc.Dir);
        try
        {
            before?.Invoke(pc);
            await Start(pc, time, testGames);
            await body(pc);
        }
        finally { try { Directory.Delete(pc.Dir, true); } catch (IOException) { } }
    });

    static async Task Start(Pc pc, ManualTime time, IReadOnlyList<string>? testGames = null)
    {
        var p = pc.R.Platform;
        p.Handle("gamemode.scan", _ =>
        {
            if (pc.ScanFails is { } why) return PlatformReply.Fail(PlatformOutcome.Failed, why);
            var procs = pc.Open.Select((e, i) => (JsonNode?)new JsonObject { ["pid"] = 100 + i, ["ppid"] = 4, ["file"] = e, ["session"] = 1 }).ToArray();
            int at = pc.Open.IndexOf(pc.Front);
            return Json(new JsonObject
            {
                ["fg"] = new JsonObject { ["pid"] = at < 0 ? 99 : 100 + at, ["exe"] = @"C:\Made\Up\" + pc.Front, ["title"] = pc.Title, ["fullscreen"] = false, ["self"] = false },
                ["procs"] = new JsonArray(procs), ["ownPid"] = 42, ["ownSession"] = 1,
            });
        });
        p.Handle("powermode.get", _ => Json(new JsonObject
        {
            ["ok"] = true, ["available"] = true, ["settable"] = true, ["source"] = pc.Source, ["saver"] = false,
            ["configured"] = new JsonObject { ["ac"] = pc.Mode["ac"], ["battery"] = pc.Mode["battery"] },
        }));
        p.Handle("gamemode.power", a =>
        {
            pc.AtWrite?.Invoke();
            if (pc.Refuse is { } why) return Json(new JsonObject { ["ok"] = false, ["reason"] = why });
            var source = a.GetProperty("source").GetString()!;
            var was = pc.Mode[source];
            bool skip = a.TryGetProperty("onlyIf", out var o) && o.GetString() is { } only && only != was;
            if (!skip) pc.Mode[source] = a.GetProperty("mode").GetString()!;
            return Json(new JsonObject { ["ok"] = true, ["same"] = false, ["skipped"] = skip, ["before"] = was, ["after"] = pc.Mode[source] });
        });
        p.Start();
        var h = new GameModeFeature.Host(pc.Dir, Clock: new HostClock(time), TestGames: testGames);
        var a = typeof(GameModeFeature).GetCustomAttribute<FeatureAttribute>()!;
        pc.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new GameModeFeature(h)) });
        await pc.R.Host.Installed;
        time.AdvanceMs(400);
    }

    static PlatformReply Json(JsonObject o) => PlatformReply.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static JsonObject PowerFor(string exe, string value) => new() { [exe] = new JsonObject { ["power"] = value } };
    static Action<Pc> With(string exe, string value) => pc => pc.Settings.Put("profiles", PowerFor(exe, value));

    // ------------------------------------------------------------------ rule: nothing by default

    [Fact]
    public void A_fresh_install_with_a_game_in_front_for_ten_minutes_writes_nothing_at_all() => T(async pc =>
    {
        pc.Go(Racer);
        pc.R.Time.AdvanceMs(10 * 60_000);
        Assert.Equal("Rocket League is open. Nothing changed.", await pc.Line());
        Assert.Empty(pc.Writes);
        Assert.Equal(0, pc.Count("powermode.get"));   // it does not even read what it was not asked to change
        Assert.False(File.Exists(pc.RestorePath));
        Assert.Equal(0, pc.Settings.Writes);
        Assert.Equal(("Rocket League", false), (pc.Now.Front, pc.Now.HoldPopups));
        pc.End(Racer);
        Assert.Equal("No game open.", await pc.Line());
        Assert.Empty(pc.Writes);
    });

    [Fact]
    public void Every_game_starts_with_change_nothing() => T(async pc =>
    {
        var s = await pc.Ask("state");
        Assert.True(s.GetProperty("on").GetBoolean());
        Assert.False(s.GetProperty("hold").GetBoolean());
        Assert.NotEmpty(s.GetProperty("games").EnumerateArray());
        Assert.All(s.GetProperty("games").EnumerateArray(), g => Assert.Equal("", g.GetProperty("power").GetString()));
    });

    // ------------------------------------------------------------------ apply, away, back, end

    [Fact]
    public void The_profile_holds_only_while_the_game_is_in_front() => T(async pc =>
    {
        pc.Go(Racer);
        Assert.Equal("performance", pc.Mode["ac"]);
        Assert.Equal("Rocket League is open. Power mode: Best performance (was Balanced).", await pc.Line());
        pc.Go("notepad.exe");
        pc.R.Time.AdvanceMs(2000);
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.Equal("Rocket League is open, not in front. Nothing is changed.", await pc.Line());
        Assert.False(File.Exists(pc.RestorePath));
        pc.Go(Racer);
        Assert.Equal("performance", pc.Mode["ac"]);
        pc.End(Racer);
        Assert.Equal("balanced", pc.Mode["ac"]);
        var s = await pc.Ask("state");
        Assert.Equal("Power mode: Balanced again.", s.GetProperty("last").GetProperty("text").GetString());
        Assert.Equal("No game open.", s.GetProperty("line").GetString());
        Assert.Equal("balanced", pc.Mode["battery"]);
        Assert.False(File.Exists(pc.RestorePath));
        Assert.All(pc.Writes, w => Assert.Equal("gamemode.power", w));   // the only thing it ever asks Windows to change
    }, before: With(Racer, "performance"));

    [Fact]
    public void A_switch_away_shorter_than_a_second_and_a_half_changes_nothing() => T(async pc =>
    {
        pc.Go(Racer);
        int writes = pc.Count("gamemode.power");
        pc.Go("notepad.exe");
        pc.R.Time.AdvanceMs(600);
        pc.Go(Racer);
        pc.R.Time.AdvanceMs(5000);
        Assert.Equal(writes, pc.Count("gamemode.power"));
        Assert.Equal("performance", pc.Mode["ac"]);
        Assert.StartsWith("Rocket League is open. Power mode", await pc.Line());
    }, before: With(Racer, "performance"));

    [Fact]
    public void Two_games_open_follow_the_one_in_front() => T(async pc =>
    {
        pc.Go(Racer);
        pc.Go(Shooter);
        pc.R.Time.AdvanceMs(2000);
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.Equal("Counter-Strike 2 is open. Nothing changed.", await pc.Line());
        Assert.Equal(2, pc.Now.Open.Count);
        pc.Go("notepad.exe");
        pc.R.Time.AdvanceMs(2000);
        Assert.Equal("2 games are open, none in front. Nothing is changed.", await pc.Line());
        pc.Go(Racer);
        Assert.Equal("performance", pc.Mode["ac"]);
    }, before: With(Racer, "performance"));

    [Theory]
    [InlineData("RiotClientServices.exe")]
    [InlineData("vgc.exe")]
    [InlineData("steam.exe")]
    [InlineData("made-up-launcher.exe")]
    public void A_launcher_or_an_anti_cheat_in_front_is_never_a_game(string exe) => T(async pc =>
    {
        pc.Go(exe);
        pc.R.Time.AdvanceMs(20_000);
        Assert.Equal("No game open.", await pc.Line());
        Assert.Null(pc.Now.Front);
        Assert.Empty(pc.Writes);
        var r = await pc.Ask("add", new { exe });
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.StartsWith(exe, r.GetProperty("error").GetString());
    }, before: pc =>
    {
        // even a settings file edited by hand does not make it one
        pc.Settings.Put("games", new JsonArray((JsonNode?)new JsonObject { ["exe"] = exe, ["name"] = "Sample" }));
        pc.Settings.Put("profiles", PowerFor(exe, "performance"));
    });

    [Fact]
    public void Java_is_a_game_only_with_a_Minecraft_window() => T(async pc =>
    {
        pc.Go("javaw.exe", "Sample editor");
        Assert.Null(pc.Now.Front);
        Assert.Empty(pc.Writes);
        pc.Go("javaw.exe", "Minecraft 1.21");
        Assert.Equal("performance", pc.Mode["ac"]);
        Assert.StartsWith("Minecraft (Java) is open.", await pc.Line());
    }, before: With("javaw.exe", "performance"));

    // ------------------------------------------------------------------ the user's own change, and what is there already

    [Fact]
    public void A_mode_the_user_set_while_playing_stays() => T(async pc =>
    {
        pc.Go(Racer);
        pc.Mode["ac"] = "efficiency";
        pc.R.Platform.Raise("powermode");
        pc.R.Time.AdvanceMs(100);
        Assert.Equal("efficiency", pc.Mode["ac"]);
        Assert.EndsWith("as you set it.", await pc.Line());
        pc.End(Racer);
        Assert.Equal("efficiency", pc.Mode["ac"]);
    }, before: With(Racer, "performance"));

    [Fact]
    public void A_mode_the_user_set_that_Mantle_did_not_hear_of_stays_too() => T(async pc =>
    {
        pc.Go(Racer);
        pc.Mode["ac"] = "efficiency";
        pc.End(Racer);
        Assert.Equal("efficiency", pc.Mode["ac"]);
        Assert.EndsWith("as you set it.", (await pc.Ask("state")).GetProperty("last").GetProperty("text").GetString());
        Assert.False(File.Exists(pc.RestorePath));
    }, before: With(Racer, "performance"));

    [Fact]
    public void What_is_there_already_is_said_and_never_written() => T(async pc =>
    {
        pc.Go(Racer);
        Assert.Equal("Rocket League is open. Power mode: Balanced, as it already was.", await pc.Line());
        pc.End(Racer);
        Assert.Empty(pc.Writes);
    }, before: With(Racer, "balanced"));

    [Fact]
    public void Unplugging_while_playing_sets_the_battery_too_and_both_go_back() => T(async pc =>
    {
        pc.Go(Racer);
        pc.Source = "battery";
        pc.R.Platform.Raise("powermode");
        pc.R.Time.AdvanceMs(100);
        Assert.Equal(("performance", "performance"), (pc.Mode["ac"], pc.Mode["battery"]));
        pc.End(Racer);
        Assert.Equal(("balanced", "balanced"), (pc.Mode["ac"], pc.Mode["battery"]));
        await Task.CompletedTask;
    }, before: With(Racer, "performance"));

    // ------------------------------------------------------------------ crash-safe

    [Fact]
    public void The_value_from_before_is_on_disk_before_the_change() => T(async pc =>
    {
        string? held = null;
        pc.AtWrite = () => held ??= File.Exists(pc.RestorePath) ? File.ReadAllText(pc.RestorePath) : "nothing";
        pc.Go(Racer);
        Assert.Contains("\"was\":\"balanced\"", held);
        Assert.Contains("\"set\":\"performance\"", held);
        Assert.DoesNotContain("Rocket", held, StringComparison.OrdinalIgnoreCase);
        await Task.CompletedTask;
    }, before: With(Racer, "performance"));

    [Theory]
    [InlineData("performance", "balanced")]   // it had been set: back
    [InlineData("balanced", "balanced")]      // the crash came between the save and the change: nothing to do
    [InlineData("efficiency", "efficiency")]  // the user changed it since: theirs stays
    public void After_a_crash_the_next_start_puts_back_only_what_is_still_Mantles(string found, string left)
    {
        string saved = "";
        T(async pc => { pc.Go(Racer); saved = File.ReadAllText(pc.RestorePath); await Task.CompletedTask; }, before: With(Racer, "performance"));
        T(async pc =>
        {
            Assert.Equal(left, pc.Mode["ac"]);
            Assert.False(File.Exists(pc.RestorePath));
            Assert.Null(await pc.Warn());
        }, before: pc => { pc.Mode["ac"] = found; File.WriteAllText(pc.RestorePath, saved); });
    }

    [Fact]
    public void An_unreadable_restore_file_is_kept_aside_and_said() => T(async pc =>
    {
        var warn = await pc.Warn();
        Assert.StartsWith("The values from before your last game could not be read", warn);
        Assert.Contains("check the power mode", warn);
        Assert.Contains(Directory.GetFiles(pc.Dir), f => File.ReadAllText(f) == "{ not json");
        Assert.Empty(pc.Writes);
    }, before: pc => File.WriteAllText(pc.RestorePath, "{ not json"));

    [Fact]
    public void Quitting_and_switching_off_put_everything_back() => T(async pc =>
    {
        pc.Go(Racer);
        Assert.Equal("performance", pc.Mode["ac"]);
        var off = await pc.Ask("set", new { on = false });
        Assert.Equal((true, false, "Off. Games change nothing."), (off.GetProperty("ok").GetBoolean(), off.GetProperty("on").GetBoolean(), off.GetProperty("line").GetString()));
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.Equal((false, null), (pc.Now.Known, pc.Now.Front));
        int looks = pc.Count("gamemode.scan");
        pc.R.Time.AdvanceMs(60_000);
        Assert.Equal(looks, pc.Count("gamemode.scan"));   // switched off, it does not look either
        await pc.Ask("set", new { on = true });
        pc.R.Time.AdvanceMs(400);
        Assert.Equal("performance", pc.Mode["ac"]);
        await pc.R.Host.StopAllAsync("quit");
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.False(File.Exists(pc.RestorePath));
    }, before: With(Racer, "performance"));

    // ------------------------------------------------------------------ failures are said

    [Fact]
    public void A_refusal_is_said_with_its_reason_and_tried_again_after_a_wait() => T(async pc =>
    {
        pc.Go(Racer);
        Assert.Equal("Rocket League is open. Power mode was not changed: Windows said no.", await pc.Line());
        Assert.Equal("failed", (await pc.Ask("state")).GetProperty("changes")[0].GetProperty("status").GetString());
        Assert.False(File.Exists(pc.RestorePath));
        int asked = pc.Count("gamemode.power");
        pc.R.Time.AdvanceMs(10_000);
        Assert.Equal(asked, pc.Count("gamemode.power"));   // no hammering
        pc.Refuse = null;
        pc.R.Time.AdvanceMs(GameModeFeature.RetryMs);
        Assert.Equal("performance", pc.Mode["ac"]);
        Assert.Equal("Rocket League is open. Power mode: Best performance (was Balanced).", await pc.Line());
    }, before: pc => { With(Racer, "performance")(pc); pc.Refuse = "Windows said no"; });

    [Fact]
    public void A_put_back_that_fails_is_said_kept_on_disk_and_tried_again() => T(async pc =>
    {
        pc.Go(Racer);
        pc.Refuse = "Windows said no";
        pc.End(Racer);
        Assert.StartsWith("Power mode is not back to Balanced yet: Windows said no.", await pc.Warn());
        Assert.True(File.Exists(pc.RestorePath));
        pc.Refuse = null;
        pc.R.Time.AdvanceMs(GameModeFeature.RetryMs + 100);
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.Null(await pc.Warn());
        Assert.False(File.Exists(pc.RestorePath));
    }, before: With(Racer, "performance"));

    [Fact]
    public void While_the_helper_cannot_look_the_page_says_so_and_what_is_applied_stays() => T(async pc =>
    {
        pc.Go(Racer);
        pc.ScanFails = "gamemode.scan broke";
        pc.R.Time.AdvanceMs(GameModeFeature.BackstopMs + 500);
        Assert.StartsWith("Games are not being watched: ", await pc.Line());
        Assert.False(pc.R.Hub.Piece("gamemode").Ok);
        Assert.Equal("performance", pc.Mode["ac"]);
        pc.ScanFails = null;
        pc.R.Time.AdvanceMs(GameModeFeature.BackstopMs + 500);
        Assert.StartsWith("Rocket League is open. Power mode", await pc.Line());
        Assert.True(pc.R.Hub.Piece("gamemode").Ok);
    }, before: With(Racer, "performance"));

    [Fact]
    public void A_setting_that_was_not_saved_says_so_and_changes_nothing() => T(async pc =>
    {
        pc.Settings.FailWrites = "the disk is full";
        var r = await pc.Choose(Racer, "performance");
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Equal("It was not saved: the disk is full", r.GetProperty("error").GetString());
        pc.Go(Racer);
        Assert.Equal("balanced", pc.Mode["ac"]);
    });

    // ------------------------------------------------------------------ the list and the choices

    [Fact]
    public void A_choice_made_while_the_game_is_in_front_counts_at_once_and_so_does_taking_it_back() => T(async pc =>
    {
        pc.Go(Racer);
        await pc.Choose(Racer, "performance");
        Assert.Equal("performance", pc.Mode["ac"]);
        await pc.Choose(Racer, "");
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.Equal("Rocket League is open. Nothing changed.", await pc.Line());
        Assert.False((await pc.Choose(Racer, "efficiency")).GetProperty("ok").GetBoolean());
        Assert.False((await pc.Choose("notepad.exe", "balanced")).GetProperty("ok").GetBoolean());
    });

    [Fact]
    public void A_game_is_added_played_and_removed_and_a_built_in_one_can_be_put_back() => T(async pc =>
    {
        JsonElement[] Games(JsonElement s) => s.GetProperty("games").EnumerateArray().ToArray();
        string[] Exes(JsonElement s) => Games(s).Select(g => g.GetProperty("exe").GetString()!).ToArray();
        int start = Games(await pc.Ask("state")).Length;

        var added = await pc.Ask("add", new { exe = "made-up-game.exe", name = "Made Up" });
        Assert.True(added.GetProperty("ok").GetBoolean());
        Assert.Contains("made-up-game.exe", Exes(added));
        Assert.Contains("already", (await pc.Ask("add", new { exe = "MADE-UP-GAME.exe" })).GetProperty("error").GetString());
        Assert.Contains("already", (await pc.Ask("add", new { exe = Racer })).GetProperty("error").GetString());
        Assert.False((await pc.Ask("add", new { exe = "" })).GetProperty("ok").GetBoolean());
        await pc.Choose("made-up-game.exe", "performance");
        pc.Go("made-up-game.exe");
        Assert.Equal("performance", pc.Mode["ac"]);
        Assert.False(pc.R.Lines.Any(l => l.Contains("made-up", StringComparison.OrdinalIgnoreCase) || l.Contains("Made Up", StringComparison.Ordinal)), "the log names a game the user added");
        Assert.DoesNotContain("made-up-game.exe", Exes(await pc.Ask("remove", new { exe = "made-up-game.exe" })));
        pc.R.Time.AdvanceMs(2000);
        Assert.Equal("balanced", pc.Mode["ac"]);

        var hidden = await pc.Ask("remove", new { exe = Racer });
        Assert.DoesNotContain(Racer, Exes(hidden));
        Assert.Equal(1, hidden.GetProperty("hiddenGames").GetInt32());
        pc.Go(Racer);
        Assert.Null(pc.Now.Front);
        var back = await pc.Ask("restore");
        Assert.Equal((start, 0), (Games(back).Length, back.GetProperty("hiddenGames").GetInt32()));
        pc.R.Time.AdvanceMs(400);
        Assert.Equal("Rocket League", pc.Now.Front);
    });

    [Fact]
    public void Open_programs_are_offered_once_without_games_launchers_and_Mantle() => T(async pc =>
    {
        pc.R.Platform.Answer("windows", """
            [{"pid":1,"exe":"C:\\a\\sample.exe","title":"Sample"},{"pid":2,"exe":"C:\\a\\sample.exe","title":"Second"},
             {"pid":3,"exe":"C:\\g\\RocketLeague.exe","title":"Rocket League"},{"pid":4,"exe":"C:\\s\\steam.exe","title":"Store"}]
            """);
        var p = await pc.Ask("programs");
        Assert.Equal(["sample.exe"], p.GetProperty("programs").EnumerateArray().Select(x => x.GetProperty("exe").GetString()));
        pc.R.Platform.Handle("windows", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no"));
        var bad = await pc.Ask("programs");
        Assert.False(bad.GetProperty("ok").GetBoolean());
        Assert.NotEmpty(bad.GetProperty("reason").GetString()!);
    });

    [Fact]
    public void Holding_Mantles_pop_ups_is_off_until_chosen_and_only_while_in_front() => T(async pc =>
    {
        Assert.True((await pc.Ask("hold", new { on = true })).GetProperty("hold").GetBoolean());
        Assert.False(pc.Now.HoldPopups);
        pc.Go(Racer);
        Assert.True(pc.Now.HoldPopups);
        pc.Go("notepad.exe");
        pc.R.Time.AdvanceMs(2000);
        Assert.False(pc.Now.HoldPopups);
        pc.Go(Racer);
        await pc.Ask("hold", new { on = false });
        Assert.False(pc.Now.HoldPopups);
        Assert.Empty(pc.Writes);   // no Windows setting is written for it
    });

    // ------------------------------------------------------------------ old settings, the tray, a test run

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_old_switch_is_read_once_and_the_old_file_keeps_its_values(bool auto) => T(async pc =>
    {
        Assert.Equal(auto, (await pc.Ask("state")).GetProperty("on").GetBoolean());
        Assert.Equal(0, pc.Settings.Writes);
        await pc.Ask("set", new { on = !auto });
        Assert.Equal(!auto, (await pc.Ask("state")).GetProperty("on").GetBoolean());
        var file = pc.Settings.Snapshot();
        Assert.Equal((auto, true, true, "kept"), (file.GetProperty("auto").GetBoolean(), file.GetProperty("liftSaver").GetBoolean(), file.GetProperty("boost").GetBoolean(), file.GetProperty("trimList")[0].GetString()));
    }, before: pc =>
    {
        pc.Settings.Put("auto", auto); pc.Settings.Put("liftSaver", true); pc.Settings.Put("boost", true); pc.Settings.Put("trimList", new JsonArray((JsonNode?)"kept"));
    });

    [Fact]
    public void Turned_off_in_the_list_of_features_it_puts_back_and_the_switch_says_why() => T(async pc =>
    {
        pc.Go(Racer);
        pc.R.Host.SetEnabled("gamemode", false, "test");
        pc.R.Time.AdvanceMs(400);
        Assert.Equal("balanced", pc.Mode["ac"]);
        Assert.Null(pc.Now.Front);
    }, before: With(Racer, "performance"));

    [Fact]
    public void A_test_run_says_what_it_would_do_and_touches_neither_Windows_nor_the_file() => T(async pc =>
    {
        pc.Go(Racer);
        var s = await pc.Ask("state");
        Assert.True(s.GetProperty("dry").GetBoolean());
        Assert.Equal("dry", s.GetProperty("changes")[0].GetProperty("status").GetString());
        Assert.Contains("nothing sent", s.GetProperty("line").GetString());
        pc.End(Racer);
        Assert.Empty(pc.Writes);
        Assert.False(File.Exists(pc.RestorePath));
        Assert.True(pc.R.Logged("dry run (--test): would ask the sidecar gamemode.power"));
    }, test: true, before: With(Racer, "performance"));

    [Fact]
    public void A_stand_in_counts_as_in_front_while_it_is_open_in_a_test_run_only()
    {
        T(async pc => { pc.Open.Add("standin-game.exe"); pc.R.Time.AdvanceMs(4000); Assert.NotNull(pc.Now.Front); await Task.CompletedTask; }, test: true, testGames: ["standin-game.exe"]);
        T(async pc => { pc.Open.Add("standin-game.exe"); pc.R.Time.AdvanceMs(4000); Assert.Null(pc.Now.Front); await Task.CompletedTask; }, testGames: ["standin-game.exe"]);
    }

    [Fact]
    public void The_module_keeps_its_name_and_takes_no_key_and_no_options()
    {
        var a = typeof(GameModeFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("gamemode", "Game mode (quick settings)", true), (a.Name, a.Label, a.DefaultOn));
        Assert.Empty(a.Chords);
        Assert.Null(typeof(GameModeFeature).GetMember("Options").FirstOrDefault());
    }
}
