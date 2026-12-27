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
/// The game mode rows GameModeFeatureTests does not prove (BAR-763..817): the tray switch and quitting, the watch's
/// cadence and what it says when it cannot watch, every power and Energy saver sentence, sound and pending processes,
/// the boost's failures and mid-game switch, wallpaper and Lively, what is put back, and the tile's words. Every
/// helper answer, the wallpaper, Lively's command and the free memory are doubles: nothing on the machine is touched.
/// </summary>
public class GameModeRowsTests
{
    const string PlugState = "{\"ok\":true,\"available\":true,\"settable\":true,\"source\":\"ac\",\"saver\":false,\"configured\":{\"ac\":\"balanced\",\"battery\":\"balanced\"}}";
    const string Valorant = "{\"pid\":500,\"ppid\":4,\"file\":\"VALORANT-Win64-Shipping.exe\",\"session\":1}";
    const string FgGame = "{\"pid\":500,\"exe\":\"C:\\\\Games\\\\VALORANT-Win64-Shipping.exe\",\"title\":\"VALORANT\",\"fullscreen\":true,\"self\":false}";
    const string FgDesk = "{\"pid\":700,\"exe\":\"C:\\\\Windows\\\\explorer.exe\",\"title\":\"\",\"fullscreen\":false,\"self\":false}";
    const long Mb = 1048576;

    static string Proc(int pid, string file, long wsMb = 100, string extra = "") =>
        $"{{\"pid\":{pid},\"ppid\":4,\"file\":\"{file}\",\"session\":1,\"path\":\"C:\\\\Apps\\\\{file}\",\"created\":\"111\",\"cpuMs\":10,\"ws\":{wsMb * Mb},\"prio\":\"normal\"{extra}}}";

    sealed class RestDouble : IRestHost
    {
        public readonly List<(bool On, string Why)> Calls = new();
        public string? FailRest, FailWake;
        public string? RestingWhy { get; private set; }
        public Task<RestAnswer> RestAsync(bool on, string why)
        {
            Calls.Add((on, why));
            var fail = on ? FailRest : FailWake;
            if (fail == null) RestingWhy = on ? why : null;
            return Task.FromResult(fail != null ? new RestAnswer(false, Reason: fail) : on ? new RestAnswer(true, Text: "closed launcher") : new RestAnswer(true, Back: new[] { "launcher" }));
        }
    }

    sealed class G
    {
        public Rig R = null!; public string Dir = ""; public string Fg = FgDesk;
        public List<string> Procs = new() { Proc(600, "SomeApp.exe") };
        public readonly RestDouble Rest = new();
        public readonly List<string?> Holds = new(); public bool HoldPlays = true;
        public readonly List<string> Spawned = new();
        public long Free = 4L << 30; public int[] Own = Array.Empty<int>();
        public string? ApplyFails;
        public string RecordPath => Path.Combine(Dir, GameModeFeature.RecordName);
        public string ScanJson() => $"{{\"fg\":{Fg},\"procs\":[{string.Join(",", Procs)}],\"ownPid\":42,\"ownSession\":1}}";
        public List<FakePlatform.Call> Of(string verb) => R.Platform.Calls.Where(c => c.Verb == verb).ToList();
        public int Scans => Of("gamemode.scan").Count;
        public async Task<JsonObject> State() => (JsonObject)JsonNode.Parse((await R.Bus.CallAsync("gamemode.state")).Result.GetRawText())!;
        public async Task<JsonObject> Call(string cmd, bool on) => (JsonObject)JsonNode.Parse((await R.Bus.CallAsync("gamemode." + cmd, new JsonObject { ["on"] = on })).Result.GetRawText())!;
        public async Task<string> Row(string key) => Act(await State(), key);
        /// VALORANT comes to the front and the first look sees it.
        public void Play() { Fg = FgGame; Procs.Insert(0, Valorant); R.Time.AdvanceMs(10); }
        public void Exit() { Fg = FgDesk; Procs.Remove(Valorant); R.Time.AdvanceMs(5100); }
        public FeatureInfo Info => R.Host.List().Single(f => f.Name == "gamemode");
    }

    static string Act(JsonObject st, string key)
    {
        var a = ((JsonArray)st["actions"]!).OfType<JsonObject>().FirstOrDefault(x => (string?)x["key"] == key);
        return a == null ? "(none)" : (string?)a["status"] + ": " + (string?)a["text"];
    }

    static PlatformReply Reply(JsonObject o) => PlatformReply.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static PlatformReply Refuse(string why) => PlatformReply.Fail(PlatformOutcome.Failed, why);

    static void T(Func<G, Task> body, bool test = false, Action<G>? before = null, bool wallpaper = true) => HostLoop.Run(async (_, time) =>
    {
        var g = new G { R = new Rig(time, test), Dir = Path.Combine(Path.GetTempPath(), "mantle-gmr-test-" + Guid.NewGuid().ToString("N")[..8]) };
        Directory.CreateDirectory(g.Dir);
        try
        {
            var p = g.R.Platform;
            p.Start();
            p.Handle("gamemode.scan", _ => PlatformReply.Success(JsonDocument.Parse(g.ScanJson()).RootElement.Clone()));
            p.Answer("powermode.get", PlugState);
            p.Answer("audio", "{\"ok\":true,\"sessions\":[]}");
            p.Answer("gamemode.power", "{\"ok\":true,\"same\":false,\"before\":\"balanced\"}");
            p.Handle("gamemode.apply", a => Reply(new JsonObject
            {
                ["results"] = new JsonArray(a.GetProperty("items").EnumerateArray().Select(it => (JsonNode)new JsonObject
                {
                    ["pid"] = it.GetProperty("pid").GetInt32(), ["file"] = it.GetProperty("file").GetString(), ["created"] = "111",
                    ["ok"] = g.ApplyFails == null, ["why"] = g.ApplyFails,
                    ["eco"] = new JsonObject { ["wrote"] = g.ApplyFails == null, ["before"] = new JsonObject { ["control"] = 0, ["state"] = 0 } },
                    ["prio"] = new JsonObject { ["wrote"] = g.ApplyFails == null, ["before"] = "normal" },
                }).ToArray()),
            }));
            p.Handle("gamemode.trimbg", a =>
            {
                var items = a.GetProperty("items").EnumerateArray().Select(it => (JsonNode)new JsonObject { ["pid"] = it.GetProperty("pid").GetInt32(), ["file"] = it.GetProperty("file").GetString(), ["ok"] = true }).ToArray();
                return Reply(new JsonObject { ["results"] = new JsonArray(items), ["trimmed"] = items.Length, ["freed"] = items.Length * 50 * Mb });
            });
            before?.Invoke(g);
            var h = new GameModeFeature.Host(g.Dir, OwnPids: () => g.Own,
                WallpaperHold: wallpaper ? why => { g.Holds.Add(why); return g.HoldPlays; } : null,
                Clock: new HostClock(time), FreeMem: () => g.Free, Spawn: (exe, args) => g.Spawned.Add(exe + " " + args), MainPid: 1);
            var attr = typeof(GameModeFeature).GetCustomAttribute<FeatureAttribute>()!;
            g.R.Host.RestHost = g.Rest;
            g.R.Host.Load(new[] { FeatureDescriptor.Of(attr, () => new GameModeFeature(h), GameModeFeature.Options) });
            await g.R.Host.Installed;
            await body(g);
        }
        finally { try { Directory.Delete(g.Dir, true); } catch (IOException) { } }
    });

    // ------------------------------------------------------------------ the switch in the tray, quitting (763, 764)

    [Fact]
    public void Switching_it_off_in_the_tray_puts_everything_back_and_wakes_Mantle() => T(async g =>
    {
        g.Play();
        Assert.Equal((true, "VALORANT runs"), g.Rest.Calls.Single());
        Assert.Single(g.Of("gamemode.apply"));
        g.R.Host.SetEnabled("gamemode", false, "the tray");
        var st = await g.State();
        Assert.False((bool)st["on"]!);
        Assert.False((bool)st["enabled"]!);
        Assert.Equal("switched off in the tray", (string?)st["last"]!["why"]);
        Assert.StartsWith("1 apps back to normal; plugged in back to balanced", (string?)st["last"]!["text"]);
        Assert.Equal("normal", (string?)JsonNode.Parse(g.Of("gamemode.apply").Last().ArgsJson)!["items"]![0]!["prio"]);
        Assert.False(File.Exists(g.RecordPath));
        Assert.Equal((false, "game mode was switched off in Mantle's tray menu"), g.Rest.Calls.Last());
        st = await g.Call("set", true);
        Assert.Equal((false, "game mode is switched off in Mantle's tray menu"), ((bool)st["ok"]!, (string?)st["reason"]));
        // back on in the tray: the game still runs, so it starts again by itself
        g.R.Host.SetEnabled("gamemode", true, "the tray");
        g.R.Time.AdvanceMs(10);
        Assert.True((bool)(await g.State())["on"]!);
    });

    [Fact]
    public void Quitting_puts_everything_back_wakes_Mantle_and_gives_the_watch_back() => T(async g =>
    {
        g.Play();
        Assert.True(g.R.Host.GameWatch.Driven);
        await g.R.Host.StopAllAsync("quit");
        Assert.True(g.R.Logged("off: Mantle is closing (quit)"));
        Assert.Equal((false, "game mode stopped (quit)"), g.Rest.Calls.Last());
        Assert.Equal(2, g.Of("gamemode.apply").Count);
        Assert.Contains("\"onlyIf\":\"performance\"", g.Of("gamemode.power").Last().ArgsJson);
        Assert.False(File.Exists(g.RecordPath));
        Assert.False(g.R.Host.GameWatch.Driven);   // the top bar reads on its own again
        int n = g.Scans;
        g.R.Time.AdvanceMs(20_000);
        Assert.Equal(n, g.Scans);
    });

    // ------------------------------------------------------------------ the watch (765, 766, 767)

    sealed class Sub : IGameWatchSubscriber
    {
        public int? Ms; public bool FedByEvents; public readonly List<JsonObject> Got = new();
        public bool Wants() => true;
        public int? FastMs() => Ms;
        public bool Fed() => FedByEvents;
        public void Result(JsonObject r) => Got.Add(r);
    }

    [Fact]
    public void The_watch_reads_every_3_s_12_s_when_fed_5_s_while_on_and_150_ms_after_a_focus_change() => T(async g =>
    {
        g.R.Time.AdvanceMs(10);
        int n = g.Scans;
        Assert.Equal(1, n);
        g.R.Time.AdvanceMs(2900); Assert.Equal(n, g.Scans);
        g.R.Time.AdvanceMs(200); Assert.Equal(++n, g.Scans);
        g.R.Platform.Raise("topbar", "{\"kind\":\"focus\"}");
        g.R.Time.AdvanceMs(100); Assert.Equal(n, g.Scans);
        g.R.Time.AdvanceMs(60); Assert.Equal(++n, g.Scans);
        g.R.Platform.Raise("topbar", "{\"kind\":\"other\"}");
        g.R.Time.AdvanceMs(200); Assert.Equal(n, g.Scans);
        using (g.R.Host.GameWatch.Join(new Sub { FedByEvents = true }))
        {
            g.R.Time.AdvanceMs(3000); n = g.Scans;   // the look that was already due
            g.R.Time.AdvanceMs(8900); Assert.Equal(n, g.Scans);
            g.R.Time.AdvanceMs(3200); Assert.Equal(++n, g.Scans);
        }
        g.Fg = FgGame; g.Procs.Insert(0, Valorant);
        g.R.Platform.Raise("topbar", "{\"kind\":\"focus\"}");
        g.R.Time.AdvanceMs(160);
        Assert.True((bool)(await g.State())["on"]!);
        n = g.Scans;
        g.R.Time.AdvanceMs(4900); Assert.Equal(n, g.Scans);
        g.R.Time.AdvanceMs(200); Assert.Equal(n + 1, g.Scans);
    });

    [Fact]
    public void A_helper_that_is_restarting_or_refuses_is_said_and_the_watch_comes_back() => T(async g =>
    {
        g.R.Time.AdvanceMs(10);
        Assert.True((bool)(await g.State())["watching"]!);
        g.R.Platform.SetStatus(PlatformState.Down, "restarting");
        g.R.Time.AdvanceMs(3000);
        var st = await g.State();
        Assert.False((bool)st["watching"]!);
        Assert.Equal("games are not being watched: Mantle's background helper is restarting", (string?)st["reason"]);
        g.R.Platform.Start();
        g.R.Time.AdvanceMs(3000);
        Assert.True((bool)(await g.State())["watching"]!);
        g.R.Platform.Handle("gamemode.scan", _ => Refuse("Access is denied"));
        g.R.Time.AdvanceMs(3000);
        Assert.Equal("games are not being watched: Access is denied", (string?)(await g.State())["reason"]);
        Assert.Equal((false, "games are not being watched: Access is denied"), (g.Info.Ok, g.Info.Reason));
        g.R.Platform.Handle("gamemode.scan", _ => PlatformReply.Success(JsonDocument.Parse(g.ScanJson()).RootElement.Clone()));
        g.R.Time.AdvanceMs(3000);
        Assert.True(g.Info.Ok);
        Assert.True((bool)(await g.State())["watching"]!);
    });

    [Fact]
    public void One_reader_feeds_every_follower_with_differences_only_at_their_pace_even_when_switched_off() => T(async g =>
    {
        bool lost = false;
        g.R.Platform.Handle("gamemode.scan", a =>
        {
            var o = (JsonObject)JsonNode.Parse(g.ScanJson())!;
            o["procsGen"] = 7;
            if (!a.TryGetProperty("since", out var since)) { lost = false; return Reply(o); }
            o.Remove("procs"); o["came"] = new JsonArray(); o["gone"] = new JsonArray();
            o["procsSince"] = lost ? 3 : since.GetInt64();
            return Reply(o);
        });
        g.R.Time.AdvanceMs(10);
        Assert.Contains("\"key\":\"gamemode-watch\"", g.Of("gamemode.scan")[0].ArgsJson);
        Assert.DoesNotContain("since", g.Of("gamemode.scan")[0].ArgsJson);
        g.R.Time.AdvanceMs(3000);
        Assert.Contains("\"since\":7", g.Of("gamemode.scan").Last().ArgsJson);
        // the base is lost: the whole list is asked for once
        lost = true;
        int n = g.Scans;
        g.R.Time.AdvanceMs(3000);
        Assert.Equal(n + 2, g.Scans);
        Assert.DoesNotContain("since", g.Of("gamemode.scan").Last().ArgsJson);
        // a follower that needs 1 s gets a whole answer each time, and goes on getting it with game mode switched off
        var top = new Sub { Ms = 1000 };
        using var _ = g.R.Host.GameWatch.Join(top);
        g.R.Time.AdvanceMs(4000);
        Assert.InRange(top.Got.Count, 3, 6);
        Assert.All(top.Got, r => Assert.Equal((true, 1), ((bool)r["ok"]!, ((JsonArray)r["procs"]!).Count)));
        g.R.Host.SetEnabled("gamemode", false, "the tray");
        n = top.Got.Count;
        g.R.Time.AdvanceMs(4000);
        Assert.InRange(top.Got.Count - n, 3, 5);
        Assert.False((bool)(await g.State())["on"]!);
    });

    // ------------------------------------------------------------------ power (771-774)

    [Theory]
    [InlineData("{\"ok\":true,\"available\":false}", "blocked: Windows would not say")]
    [InlineData("{\"ok\":false,\"reason\":\"no power scheme\"}", "blocked: no power scheme")]
    [InlineData("{\"ok\":true,\"available\":true,\"settable\":false,\"source\":\"battery\",\"saver\":true}", "blocked: not changed while Energy saver is on")]
    [InlineData("{\"ok\":true,\"available\":true,\"settable\":false,\"source\":\"ac\",\"saver\":false}", "blocked: Windows will not take a power mode now")]
    [InlineData("{\"ok\":true,\"available\":true,\"settable\":true,\"source\":\"?\",\"saver\":false}", "blocked: the power source is unknown")]
    [InlineData("{\"ok\":true,\"available\":true,\"settable\":true,\"source\":\"battery\",\"saver\":false,\"configured\":{\"battery\":\"performance\"}}", "same: Best performance is already your choice on battery")]
    [InlineData(null, "failed: could not be read: Access is denied")]
    public void A_power_mode_that_cannot_be_set_says_why(string? state, string row) => T(async g =>
    {
        g.Play();
        Assert.Equal(row, await g.Row("power"));
        Assert.Empty(g.Of("gamemode.power"));
    }, before: g => { if (state != null) g.R.Platform.Answer("powermode.get", state); else g.R.Platform.Handle("powermode.get", _ => Refuse("Access is denied")); });

    [Theory]
    [InlineData("battery", true, "blocked: Energy saver is on, so Windows keeps Best power efficiency on battery. To lift it while you play, turn on \"Lift Energy saver while gaming on battery\" below")]
    [InlineData("ac", true, "blocked: Energy saver is on, so Windows keeps Best power efficiency plugged in")]
    [InlineData("ac", false, "same: off plugged in")]
    [InlineData("battery", false, "same: off on battery")]
    public void Energy_saver_without_the_option_is_only_said(string source, bool saver, string row) => T(async g =>
    {
        g.Play();
        Assert.Equal(row, await g.Row("saver"));
        Assert.Empty(g.Of("gamemode.saver"));
    }, before: g => g.R.Platform.Answer("powermode.get", $"{{\"ok\":true,\"available\":true,\"settable\":true,\"source\":\"{source}\",\"saver\":{(saver ? "true" : "false")},\"configured\":{{\"ac\":\"balanced\",\"battery\":\"balanced\"}}}}"));

    static void OnBatteryWithSaver(G g, int after)
    {
        bool lifted = false;
        g.R.Platform.Handle("powermode.get", _ => PlatformReply.Success(JsonDocument.Parse(lifted && after < 1
            ? "{\"ok\":true,\"available\":true,\"settable\":true,\"source\":\"battery\",\"saver\":false,\"configured\":{\"battery\":\"balanced\"}}"
            : "{\"ok\":true,\"available\":true,\"settable\":false,\"source\":\"battery\",\"saver\":true}").RootElement.Clone()));
        g.R.Platform.Handle("gamemode.saver", _ => { lifted = true; return Reply(new JsonObject { ["ok"] = true, ["same"] = false, ["before"] = 20, ["saver"] = after }); });
    }

    [Fact]
    public void The_option_lifts_Energy_saver_on_battery_and_puts_the_level_back() => T(async g =>
    {
        Assert.False((bool)(await g.State())["liftSaver"]!);
        Assert.True((bool)(await g.Call("liftSaver", true))["liftSaver"]!);
        g.Play();
        Assert.Equal("{\"at\":0}", g.Of("gamemode.saver").Single().ArgsJson);
        Assert.Equal("done: lifted for the game (turn-on level 20% → 0%, put back after)", await g.Row("saver"));
        Assert.StartsWith("done: Best performance on battery", await g.Row("power"));
        Assert.Equal(20, (int)JsonNode.Parse(File.ReadAllText(g.RecordPath))!["saver"]!["was"]!);
        var off = await g.Call("set", false);
        Assert.Equal("{\"at\":20,\"onlyIf\":0}", g.Of("gamemode.saver").Last().ArgsJson);
        Assert.Contains("; Energy saver level back to 20%", (string?)off["last"]!["text"]);
    }, before: g => OnBatteryWithSaver(g, 0));

    [Fact]
    public void A_saver_that_stays_on_says_where_to_turn_it_off() => T(async g =>
    {
        await g.Call("liftSaver", true);
        g.Play();
        Assert.Equal("failed: Energy saver stayed on (it may have been turned on by hand): turn it off in quick settings", await g.Row("saver"));
        Assert.Equal("blocked: not changed while Energy saver is on", await g.Row("power"));
    }, before: g => OnBatteryWithSaver(g, 1));

    [Fact]
    public void A_power_change_pushed_by_Windows_mid_game_applies_the_power_step_again() => T(async g =>
    {
        g.R.Time.AdvanceMs(10);
        g.R.Platform.Raise("powermode", "{}");   // no game: nothing is applied
        Assert.Empty(g.Of("gamemode.power"));
        g.Fg = FgGame; g.Procs.Insert(0, Valorant); g.R.Time.AdvanceMs(3100);
        Assert.Equal("{\"source\":\"ac\",\"mode\":\"performance\"}", g.Of("gamemode.power").Single().ArgsJson);
        g.R.Platform.Answer("powermode.get", PlugState.Replace("\"source\":\"ac\"", "\"source\":\"battery\""));
        g.R.Platform.Raise("powermode", "{}");
        Assert.StartsWith("done: Best performance on battery", await g.Row("power"));
        Assert.Equal("{\"source\":\"battery\",\"mode\":\"performance\"}", g.Of("gamemode.power").Last().ArgsJson);
        var off = await g.Call("set", false);
        Assert.Contains("plugged in back to balanced; on battery back to balanced", (string?)off["last"]!["text"]);   // both are put back
    });

    [Fact]
    public void A_mode_the_user_chose_mid_game_is_left() => T(async g =>
    {
        g.Play();
        g.R.Platform.Answer("gamemode.power", "{\"ok\":true,\"skipped\":true}");
        var off = await g.Call("set", false);
        Assert.Contains("\"onlyIf\":\"performance\"", g.Of("gamemode.power").Last().ArgsJson);
        Assert.Contains("; plugged in left as it is", (string?)off["last"]!["text"]);
        Assert.True((bool)off["last"]!["ok"]!);
        Assert.False(File.Exists(g.RecordPath));
    });

    // ------------------------------------------------------------------ processes (778, 779, 780)

    [Fact]
    public void An_app_playing_sound_is_left_with_every_process_of_its_exe() => T(async g =>
    {
        g.Procs.Add(Proc(601, "SomeApp.exe"));   // the same exe, silent itself
        g.R.Platform.Answer("audio", "{\"ok\":true,\"sessions\":[{\"pid\":600,\"active\":true}]}");
        g.Play();
        string row = await g.Row("background");   // the game itself is in the list too
        Assert.StartsWith("same: nothing to slow down. Left alone: ", row);
        Assert.Contains("SomeApp ×2 (playing sound)", row);
        Assert.Empty(g.Of("gamemode.apply"));
    });

    [Fact]
    public void Unknown_sound_means_no_app_is_changed() => T(async g =>
    {
        g.Play();
        Assert.Equal("blocked: not changed: which apps play sound could not be read (no audio device), and a call or music must never be slowed", await g.Row("background"));
        Assert.Empty(g.Of("gamemode.apply"));
        g.R.Time.AdvanceMs(66_000);
        var st = await g.State();
        Assert.Equal("blocked", (string?)st["boostNow"]!["state"]);
        Assert.Contains("NOT handed back: which apps play sound could not be read", (string?)st["boostNow"]!["text"]);
        Assert.Empty(g.Of("gamemode.trimbg"));
    }, before: g => g.R.Platform.Answer("audio", "{\"ok\":false,\"reason\":\"no audio device\"}"));

    [Fact]
    public void Mantles_own_processes_are_eased_and_its_main_one_never() => T(async g =>
    {
        g.Own = new[] { 1, 601 };
        g.Procs = new() { Proc(1, "Mantle.exe"), Proc(601, "Mantle.exe") };
        g.Play();
        var items = (JsonArray)JsonNode.Parse(g.Of("gamemode.apply").Single().ArgsJson)!["items"]!;
        Assert.Equal(601, (int)items.Single()!["pid"]!);
        Assert.Equal("done: 1 Mantle process in Efficiency mode at below-normal priority (its keyboard helper keeps normal speed, so keys never lag)", await g.Row("mantle"));
    });

    [Fact]
    public void A_process_still_being_read_is_looked_at_again_at_the_next_check() => T(async g =>
    {
        g.Procs.Add(Proc(602, "Late.exe", extra: ",\"pending\":true"));
        g.Play();
        Assert.True(g.R.Logged("1 background process(es) were still being read; looking again at the next check"));
        Assert.Equal(600, (int)((JsonArray)JsonNode.Parse(g.Of("gamemode.apply").Single().ArgsJson)!["items"]!).Single()!["pid"]!);
        g.Procs[^1] = Proc(602, "Late.exe");
        g.R.Time.AdvanceMs(5100);   // the next look, not the 30 s replan
        Assert.Equal(602, (int)((JsonArray)JsonNode.Parse(g.Of("gamemode.apply").Last().ArgsJson)!["items"]!).Single()!["pid"]!);
    });

    // ------------------------------------------------------------------ the boost (785, 787-790)

    [Fact]
    public void A_trim_call_that_fails_stops_there_and_names_the_rest() => T(async g =>
    {
        g.Procs = Enumerable.Range(1, 9).Select(i => Proc(600 + i, $"App{i}.exe")).ToList();
        int calls = 0;
        g.R.Platform.Handle("gamemode.trimbg", a => ++calls > 1 ? Refuse("Windows refused") : Reply(new JsonObject { ["results"] = new JsonArray(), ["trimmed"] = 4, ["freed"] = 200 * Mb }));
        g.Play();
        g.R.Time.AdvanceMs(66_000);
        Assert.Equal(2, calls);   // three were planned: 4, 4 and 1
        Assert.Equal(4, ((JsonArray)JsonNode.Parse(g.Of("gamemode.trimbg")[0].ArgsJson)!["items"]!).Count);
        var row = await g.Row("boost");
        Assert.StartsWith("done: Freed 200 MB and eased 9 background apps (4 idle processes handed their unused memory back once)", row);
        Assert.Contains(". Not trimmed: ", row);
        Assert.Contains("(Windows refused)", row);
    });

    [Fact]
    public void Still_short_of_memory_names_the_biggest_app_and_never_closes_it() => T(async g =>
    {
        g.Free = 1L << 30;
        g.Procs.Add(Proc(610, "BigApp.exe", 900));
        g.Play();
        g.R.Time.AdvanceMs(66_000);
        Assert.Contains(". Still only 1.0 GB free: closing BigApp would free up to 900 MB (Mantle never closes apps)", await g.Row("boost"));
    });

    [Fact]
    public void A_boost_that_failed_is_said_in_warning() => T(async g =>
    {
        g.R.Platform.Handle("gamemode.trimbg", _ => Refuse("Windows refused"));
        g.Play();
        g.R.Time.AdvanceMs(66_000);
        var st = await g.State();
        Assert.Equal("Boost: eased 1 background app, but idle memory was NOT handed back: Windows refused", (string?)st["boostNow"]!["text"]);
        Assert.True((bool)st["boostNow"]!["warn"]!);
        var v = GameModeView.Of(st);
        Assert.Equal((true, (string?)st["boostNow"]!["text"]), (v.Warn, v.Why));
        Assert.Equal("failed: Eased 1 background app. Idle memory was NOT handed back: Windows refused", await g.Row("boost"));
    });

    [Fact]
    public void Switched_on_mid_game_it_eases_at_the_next_check_and_off_puts_the_apps_back_at_once() => T(async g =>
    {
        await g.Call("boost", false);
        g.Play();
        Assert.StartsWith("skipped: left as they are: the boost is off", await g.Row("background"));
        Assert.Empty(g.Of("gamemode.apply"));
        await g.Call("boost", true);
        Assert.Empty(g.Of("gamemode.apply"));
        g.R.Time.AdvanceMs(5100);
        Assert.Contains("\"belownormal\"", g.Of("gamemode.apply").Single().ArgsJson);
        // off, from Settings this time: the same way, at once
        await g.R.Host.SetOptionAsync("gamemode", "boost", JsonDocument.Parse("false").RootElement.Clone(), "Settings");
        Assert.True(g.R.Logged("boost: switched off (Settings)"));
        Assert.Equal("normal", (string?)JsonNode.Parse(g.Of("gamemode.apply").Last().ArgsJson)!["items"]![0]!["prio"]);
        var st = await g.State();
        Assert.True((bool)st["on"]!);
        Assert.Equal("Boost is off: background apps are left as they are", (string?)st["boostNow"]!["text"]);
        Assert.Empty((JsonArray)JsonNode.Parse(File.ReadAllText(g.RecordPath))!["procs"]!);
    });

    [Fact]
    public void Apps_that_do_not_go_back_when_the_boost_is_switched_off_are_said() => T(async g =>
    {
        g.Play();
        g.ApplyFails = "Windows refused";
        var st = await g.Call("boost", false);
        Assert.Equal("Boost is off, but not every background app was put back yet (SomeApp.exe: Windows refused); they are put back when game mode ends", (string?)st["boostNow"]!["text"]);
        Assert.True((bool)st["boostNow"]!["warn"]!);
        Assert.Single((JsonArray)JsonNode.Parse(File.ReadAllText(g.RecordPath))!["procs"]!);   // still owed
        g.ApplyFails = null;
        var off = await g.Call("set", false);
        Assert.StartsWith("1 apps back to normal", (string?)off["last"]!["text"]);
    });

    [Fact]
    public void A_test_runs_boost_says_what_it_would_free() => T(async g =>
    {
        g.Play();
        g.R.Time.AdvanceMs(66_000);
        Assert.Equal("Test run: the boost would free about 100 MB from 1 idle process and ease 1 background app", (string?)(await g.State())["boostNow"]!["text"]);
        Assert.Empty(g.Of("gamemode.trimbg"));
        Assert.Empty(g.Holds);
    }, test: true);

    // ------------------------------------------------------------------ wallpaper, Lively, info rows (791-793)

    [Theory]
    [InlineData(true, "done: held paused until game mode ends")]
    [InlineData(false, "done: held paused until game mode ends (no wallpaper is playing)")]
    public void The_wallpaper_is_held_until_game_mode_ends(bool plays, string row) => T(async g =>
    {
        g.HoldPlays = plays;
        g.Play();
        Assert.Equal(new[] { "game mode: VALORANT-Win64-Shipping.exe" }, g.Holds);
        Assert.Equal(row, await g.Row("wallpaper"));
        g.Exit();
        var st = await g.State();
        Assert.False((bool)st["on"]!);
        Assert.Equal(2, g.Holds.Count);
        Assert.Null(g.Holds[1]);
        Assert.Contains("; wallpaper let go", (string?)st["last"]!["text"]);
    });

    [Fact]
    public void Lively_is_paused_with_its_own_command_and_resumed_only_if_it_still_runs() => T(async g =>
    {
        var lively = Proc(620, "Lively.exe");
        g.Procs.Add(lively);
        g.Play();
        Assert.Equal(new[] { "C:\\Apps\\Lively.exe app --play false" }, g.Spawned);
        Assert.Equal("done: paused with its own pause command; resumed after", await g.Row("lively"));
        g.Exit();
        Assert.Equal("C:\\Apps\\Lively.exe app --play true", g.Spawned.Last());
        Assert.Equal(2, g.Spawned.Count);
        // the next game: Lively exits meanwhile, and is never started again
        g.Play(); g.R.Time.AdvanceMs(3100);
        Assert.Equal(3, g.Spawned.Count);
        g.Procs.Remove(lively);
        g.Exit();
        Assert.False((bool)(await g.State())["on"]!);
        Assert.Equal(3, g.Spawned.Count);
    });

    [Fact]
    public void Lively_not_running_and_the_three_things_left_alone_are_said() => T(async g =>
    {
        g.Play();
        Assert.Equal("same: not running (Mantle plays the wallpaper itself)", await g.Row("lively"));
        Assert.Empty(g.Spawned);
        var st = await g.State();
        Assert.StartsWith("info: Windows' own rule does this: Settings > System > Notifications > Turn on do not disturb automatically > When playing a game", Act(st, "notify"));
        Assert.StartsWith("info: left alone on purpose", Act(st, "game"));
        Assert.EndsWith("priority untouched (anti-cheat)", Act(st, "game"));
        Assert.StartsWith("info: gives its strip back the moment a known game starts", Act(st, "topbar"));
    });

    // ------------------------------------------------------------------ after a crash, the last game (798, 800)

    [Theory]
    [InlineData(500, 0)]   // the same run of the game: trimmed once is trimmed
    [InlineData(499, 1)]   // another run: this one gets its own trim
    public void Back_after_a_crash_mid_game_it_comes_on_again_and_trims_no_process_twice(int recordedPid, int trims) => T(async g =>
    {
        g.Play();
        var st = await g.State();
        Assert.True((bool)st["on"]!);
        Assert.Equal("auto", (string?)st["how"]);
        Assert.True((bool)st["fromCrash"]!["ok"]!);
        g.R.Time.AdvanceMs(66_000);
        Assert.Equal(trims, g.Of("gamemode.trimbg").Count);
        Assert.Equal("done", (string?)(await g.State())["boostNow"]!["state"]);
    }, before: g => File.WriteAllText(g.RecordPath, "{\"v\":1,\"since\":1,\"how\":\"auto\",\"game\":{\"file\":\"VALORANT-Win64-Shipping.exe\",\"pid\":" + recordedPid
        + "},\"power\":{},\"saver\":null,\"procs\":[],\"wallpaper\":false,\"lively\":null,\"trim\":{\"pids\":[600]}}"));

    [Fact]
    public void The_last_game_line_has_its_name_its_minutes_and_what_the_boost_freed() => T(async g =>
    {
        g.Play();
        g.R.Time.AdvanceMs(12 * 60_000);
        g.Exit();
        var last = GameModeView.Of(await g.State()).Last;
        Assert.StartsWith("Last game: VALORANT, 12 min. 1 apps back to normal; plugged in back to balanced", last);
        Assert.Contains("; the boost had freed 50 MB.", last);
        static string Line(string? game, double min) => GameModeView.Of(new JsonObject { ["last"] = new JsonObject { ["game"] = game, ["minutes"] = min, ["text"] = "x" } }).Last;
        Assert.Equal("Last game: turned on by hand, under a minute. X.", Line(null, 0));
        Assert.Equal("Last game: turned on by hand, 1 min. X.", Line("", 1));
    });

    // ------------------------------------------------------------------ resting (802, 803)

    [Fact]
    public void Off_by_hand_mid_game_wakes_Mantle_for_that_run_and_the_next_run_rests_again() => T(async g =>
    {
        g.Play();
        await g.Call("set", false);
        Assert.Equal((false, "game mode was turned off by hand for this game"), g.Rest.Calls.Last());
        g.R.Time.AdvanceMs(20_000);
        Assert.Equal(2, g.Rest.Calls.Count);
        g.Exit();
        g.Fg = FgGame.Replace("500", "501"); g.Procs.Insert(0, Valorant.Replace("500", "501"));
        g.R.Time.AdvanceMs(5100);
        Assert.Equal((true, "VALORANT runs"), g.Rest.Calls.Last());
        Assert.True((bool)(await g.State())["on"]!);
    });

    [Fact]
    public void How_long_it_rested_and_a_rest_or_wake_that_failed_are_said() => T(async g =>
    {
        g.Play();
        g.R.Time.AdvanceMs(23 * 60_000);
        g.Exit();
        Assert.Equal("Mantle rested 23 min (VALORANT runs) and is back: VALORANT exited", (string?)(await g.State())["rest"]!["last"]!["text"]);
        g.Rest.FailRest = "the launcher is busy";
        g.Fg = FgGame; g.Procs.Insert(0, Valorant); g.R.Time.AdvanceMs(3100);
        var st = await g.State();
        Assert.False((bool)st["rest"]!["on"]!);
        Assert.Equal("Mantle could not rest while VALORANT runs: the launcher is busy", (string?)st["rest"]!["text"]);
        var v = GameModeView.Of(st);
        Assert.Equal((true, "Mantle could not rest while VALORANT runs: the launcher is busy"), (v.Warn, v.Why));
        g.Rest.FailRest = null; g.Rest.FailWake = "Explorer did not answer";
        g.R.Time.AdvanceMs(5100);   // tried again at the next look
        Assert.True((bool)(await g.State())["rest"]!["on"]!);
        g.Exit();
        Assert.Equal("Mantle could not come back after the game: Explorer did not answer", (string?)(await g.State())["rest"]!["last"]!["text"]);
    });

    // ------------------------------------------------------------------ the tile's words (806, 809, 810, 817)

    static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;

    [Theory]
    [InlineData("{\"on\":true,\"how\":\"auto\",\"game\":{\"file\":\"VALORANT-Win64-Shipping.exe\"}}", "On for VALORANT")]
    [InlineData("{\"on\":true,\"how\":\"manual\",\"game\":{\"file\":\"notes.exe\"}}", "On")]
    [InlineData("{\"on\":true,\"busy\":\"on\"}", "Turning on…")]
    [InlineData("{\"on\":true,\"busy\":\"off\"}", "Putting things back…")]
    [InlineData("{\"on\":false,\"rest\":{\"on\":true}}", "Off · Mantle is resting")]
    [InlineData("{\"on\":false,\"auto\":false}", "Off · starts only by hand")]
    [InlineData("{\"on\":false,\"watching\":false}", "Off · not watching")]
    [InlineData("{\"on\":false,\"watching\":true}", "Off · starts with your games")]
    public void The_tiles_status(string st, string sub) => Assert.Equal(sub, GameModeView.Of(J(st)).Sub);

    [Fact]
    public void The_line_under_the_switch_goes_by_priority()
    {
        var st = J("{\"on\":false,\"dry\":true,\"watching\":false,\"reason\":\"games are not being watched: x\",\"rest\":{\"on\":false,\"text\":\"Mantle could not rest\"},"
            + "\"leftover\":{\"text\":\"Not put back yet: y\"},\"boostNow\":{\"text\":\"Boost: z\",\"warn\":false},\"fromCrash\":{\"text\":\"1 apps back to normal\",\"ok\":true}}");
        (string, bool) Line() { var v = GameModeView.Of(st); return (v.Why, v.Warn); }
        Assert.Equal(("Mantle could not rest", true), Line());
        st["rest"] = new JsonObject { ["on"] = false };
        Assert.Equal(("Not put back yet: y", true), Line());
        st["leftover"] = null;
        Assert.Equal(("Games are not being watched: x", true), Line());
        st["on"] = true;
        Assert.Equal(("Boost: z", false), Line());
        st["boostNow"] = null;
        Assert.Equal(("After Mantle restarted: 1 apps back to normal", false), Line());
        st["fromCrash"]!["ok"] = false;
        Assert.True(Line().Item2);
        st["fromCrash"] = null;
        Assert.Equal(("Test run: everything is planned and shown, nothing on this PC is changed", false), Line());
    }

    [Fact]
    public void No_answer_and_switched_off_in_the_tray_are_dead_tiles_with_the_way_out()
    {
        foreach (var st in new[] { null, J("{\"error\":\"no answer\"}") })
        {
            var v = GameModeView.Of(st);
            Assert.Equal((true, "Unavailable", "Game mode didn't answer. Close and reopen quick settings to try again"), (v.Dead, v.Sub, v.Why));
        }
        var off = GameModeView.Of(J("{\"enabled\":false,\"on\":false}"));
        Assert.Equal((true, "Switched off", "Game mode is switched off in Mantle's tray menu. Turn it back on there to use it"), (off.Dead, off.Sub, off.Why));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sidecar gone")]
    [InlineData("ipc closed")]
    [InlineData("the call timed out")]
    [InlineData("connect ECONNREFUSED")]
    public void Plumbing_words_never_reach_the_tile(string? raw) => Assert.Equal("Mantle didn't answer. Try again in a moment", GameModeView.PlainWords(raw));

    [Fact]
    public void A_plain_sentence_is_kept_and_the_helper_is_called_the_background_helper()
    {
        Assert.Equal("Windows refused the switch", GameModeView.PlainWords("Windows refused the switch"));
        const string silent = "Mantle's background helper did not answer (it restarts by itself)";
        foreach (var raw in new[] { null, "", "the sidecar is not running", "sidecar restarting", "timed out after 6000 ms", "write EPIPE", "cannot run \"audio\": starting" })
            Assert.Equal(silent, GameModeJson.PlainHelper(raw));
        Assert.Equal("the background helper cannot open it", GameModeJson.PlainHelper("the sidecar cannot open it"));
        Assert.Equal("Access is denied.", GameModeJson.PlainHelper("Win32Exception: Access is denied. (0x80070005)"));
    }
}
