using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Usage;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// [Feature("usage")] in a host, over a fake helper, a made-up clock and a scratch folder (lib/features/usage.test.js, and the privacy
// rules). Made-up apps only. No Windows process, no real helper and no file outside the scratch folder is touched.
public class UsageFeatureTests
{
    const int Own = 900;
    const string Folder = @"C:\zz-secret-folder\", Secret = "zz-secret-app.exe", Product = "Zz Secret Product", Title = "zz-secret-title";
    const string ScreenFile = "screentime.json", PowerFile = "power-2026-11-07.jsonl";

    /// The made-up time, which a test can also set back or forward without a timer going off.
    sealed class Wall(ManualTime t) : TimeProvider
    {
        public TimeSpan Off;
        public override long TimestampFrequency => t.TimestampFrequency;
        public override long GetTimestamp() => t.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => t.GetUtcNow() + Off;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override ITimer CreateTimer(TimerCallback c, object? s, TimeSpan due, TimeSpan period) => t.CreateTimer(c, s, due, period);
    }

    sealed class U
    {
        public required HostLoop Loop;
        public required ManualTime Time;
        public required Wall Clock;
        public required Rig R;
        public required TestDir Dir;
        public Func<string, Task<UsageIcon>> Icon = _ => Task.FromResult(new UsageIcon(true, "data:image/png;base64,QUJD"));
        public readonly List<string> IconsAsked = [], Healths = [];
        public readonly Dictionary<string, UsageOwnWindow> Mine = [];
        /// What is in front, as usage.fg answers.
        public string Front = """{"kind":"shell","shell":true,"idleMs":0}""";

        public long Now => Clock.GetUtcNow().ToUnixTimeMilliseconds();
        public string UsageDir => Dir.File("usage");

        public U Ready()
        {
            R.Platform.Answer("usage.watch", """{"ok":true,"watching":true,"cpuMs":12,"reason":null}""");
            R.Platform.Handle("usage.fg", _ => Good(Front));
            R.Platform.Handle("usage.sample", _ => Good(Reading(Now)));
            return this;
        }

        public async Task<U> Start(bool helper = true, params (string Key, JsonNode Value)[] options)
        {
            foreach (var (k, v) in options) R.Stores.Get(@"features\usage.json").Put(k, v);
            R.Hub.OnChange(s => { if (s.Features.TryGetValue("usage", out var p)) Healths.Add(p.Ok + ": " + p.Reason); });
            var host = new UsageFeature.Host(Dir.Path, new SafeFile(WriteGate.Scratch(Dir.Path)), new HostClock(Clock, Loop),
                h => Mine.GetValueOrDefault(h), p => { IconsAsked.Add(p); return Icon(p); }, Loop, Own);
            R.Host.Load([FeatureDescriptor.Of(typeof(UsageFeature).GetCustomAttribute<FeatureAttribute>()!, () => new UsageFeature(host), UsageFeature.Options)]);
            await R.Host.Installed;
            if (helper) R.Platform.Start();
            Loop.Drain();
            return this;
        }

        public void Event(string json) { R.Platform.Raise("usage", json); Loop.Drain(); }
        public void Fg(string file = Secret, int pid = 200, string desc = Product) => Event(new JsonObject {
            ["kind"] = "fg", ["hwnd"] = 77, ["pid"] = pid, ["file"] = file, ["path"] = Folder + file, ["desc"] = desc, ["cls"] = Title, ["title"] = Title }.ToJsonString());
        public void Minutes(double m) => Time.AdvanceMs(m * 60_000);
        /// What the helper says is in front when it is asked, and since when nobody touched a key or the mouse.
        public void InFront(string file = Secret, int pid = 200, string desc = Product, double idleMin = 0) => Front = new JsonObject {
            ["kind"] = "fg", ["hwnd"] = 77, ["pid"] = pid, ["file"] = file, ["path"] = Folder + file, ["desc"] = desc, ["idleMs"] = idleMin * 60_000 }.ToJsonString();
        public void Helper(string verb, PlatformOutcome outcome, string error) => R.Platform.Handle(verb, _ => PlatformReply.Fail(outcome, error));

        public async Task Option(string key, JsonNode value)
        {
            Assert.True((await R.Host.SetOptionAsync("usage", key, FeatureOptions.Parse(value.ToJsonString()), "the test")).Ok);
            Loop.Drain();
        }

        public async Task<JsonObject> Do(string verb, string args = "{}", double wait = 0)
        {
            var t = R.Bus.CallAsync("usage." + verb, (JsonObject)JsonNode.Parse(args)!).AsTask();
            Loop.Drain();
            if (wait > 0) Time.AdvanceMs(wait);
            return (JsonObject)JsonNode.Parse((await t).Result.GetRawText())!;
        }

        public List<JsonObject> Sent(string verb) => R.Platform.Calls.Where(c => c.Verb == verb).Select(c => (JsonObject)JsonNode.Parse(c.ArgsJson)!).ToList();
        /// What the helper was told to watch, in order: "on:5", "off".
        public string[] Watches => Sent("usage.watch").Where(a => a["op"] == null).Select(a => (bool)a["on"]! ? "on:" + (long)a["idleMs"]! / 60_000 : "off").ToArray();

        public string[] Files => Directory.Exists(UsageDir) ? Directory.GetFiles(UsageDir).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToArray() : [];
        public string Disk => string.Concat(Directory.GetFiles(Dir.Path, "*", SearchOption.AllDirectories).Select(ReadShared));
        public FileStream Hold(string name) => new(Path.Combine(UsageDir, name), FileMode.Open, FileAccess.Read, FileShare.Read);
        static string ReadShared(string p) { using var r = new StreamReader(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return r.ReadToEnd(); }

        /// The log, the health words and every event: nothing in them may name an app, a file, a folder or a title.
        public void SaysNoApp()
        {
            foreach (string said in R.Lines.Concat(Healths).Concat(R.Events.Published.Select(e => e.Name + " " + e.Payload)).Append(R.Stores.Get(@"features\usage.json").Snapshot().GetRawText()))
                Clean(said);
        }
    }

    static void Clean(string? said)
    {
        foreach (string word in new[] { "zz-secret", "zz secret", ".exe", @"\" })
            Assert.DoesNotContain(word, said ?? "", StringComparison.OrdinalIgnoreCase);
    }

    static PlatformReply Good(string json) => PlatformReply.Success(FeatureOptions.Parse(json));

    /// The helper's reading at t: the chip draws 10 W; the made-up app, an unnamed Windows process and Mantle use the processor.
    static string Reading(long t)
    {
        double s = (t - 1_790_000_000_000) / 1000.0, pwh = s / 3.6e-9;
        long Cpu(double share) => (long)(s * share * 1e7);
        JsonObject P(int pid, int parent, string file, string? path, string? desc, double share, int session = 1) => new() {
            ["pid"] = pid, ["ppid"] = parent, ["file"] = file, ["created"] = pid.ToString(), ["session"] = session, ["path"] = path, ["desc"] = desc, ["windows"] = 1, ["cpu"] = Cpu(share) };
        return new JsonObject {
            ["t"] = t, ["cpus"] = 4, ["idle"] = 0, ["selfPid"] = 901, ["parentPid"] = Own,
            ["procs"] = new JsonArray(P(4, 0, "System", null, null, 0.1, 0), P(Own, 1, "MantleNative.exe", @"C:\mantle\MantleNative.exe", "Mantle", 0.1), P(200, 50, Secret, Folder + Secret, Product, 0.6)),
            ["energy"] = new JsonObject { ["ok"] = true, ["time"] = s * 1000, ["pkg"] = 10 * pwh, ["cores"] = 6 * pwh, ["gfx"] = 2 * pwh, ["reason"] = null },
            ["meter"] = new JsonObject { ["ok"] = true, ["mw"] = 0 },
            ["gpu"] = new JsonObject { ["ok"] = true, ["byPid"] = new JsonObject { ["200"] = s * 100 } },
            ["battery"] = new JsonObject { ["ok"] = true, ["present"] = true, ["percent"] = 80, ["ac"] = true, ["charging"] = true },
            ["ms"] = 20, ["cpuMs"] = 5,
        }.ToJsonString();
    }

    static void T(Func<U, Task> body) => HostLoop.Run(async (loop, time) =>
    {
        using var dir = new TestDir("usage-feature");
        var u = new U { Loop = loop, Time = time, Clock = new Wall(time), R = new Rig(time, false), Dir = dir }.Ready();
        await body(u);
        u.SaysNoApp();                                                              // every test, whatever it is about
    });

    static long Seconds(JsonObject get, string key) => (long?)get["today"]!["apps"]!.AsArray().FirstOrDefault(a => (string?)a!["key"] == key)?["seconds"] ?? 0;

    // ---- 1. privacy -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Off_by_default_no_app_is_counted_kept_or_asked_about() => T(async u =>
    {
        await u.Start();
        u.Fg();
        u.Minutes(61);
        Assert.Equal([PowerFile], u.Files);                                         // Power use is on by default: totals only
        Assert.Contains("\"perApp\":false", u.Disk);
        Clean(u.Disk);
        Assert.Empty(u.IconsAsked);
        Assert.Empty(u.Sent("usage.fg"));
        var get = await u.Do("screentime.get");
        Assert.Equal((false, "off", 0L), ((bool)get["on"]!, (string?)get["paused"], (long)get["today"]!["totalSec"]!));
        Assert.Null(get["current"]);
        Assert.Equal(["on:5"], u.Watches);                                          // for the sleep and wake-up Power use needs
    });

    [Fact]
    public void Both_switches_off_asks_the_helper_nothing_and_makes_no_folder() => T(async u =>
    {
        await u.Start(options: ("power", false));
        u.Fg();
        u.Minutes(60 * 25);
        Assert.Empty(u.R.Platform.Calls.Where(c => c.Verb.StartsWith("usage.", StringComparison.Ordinal)));
        Assert.False(Directory.Exists(u.UsageDir));
    });

    [Fact]
    public void The_file_holds_the_exe_name_and_the_product_name_never_a_folder_or_a_title() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(21);
        Assert.Equal([PowerFile, ScreenFile], u.Files);
        string disk = u.Disk;
        Assert.Contains(Secret, disk);
        Assert.Contains(Product, disk);
        Assert.DoesNotContain("zz-secret-folder", disk);
        Assert.DoesNotContain(Title, disk);
        Assert.DoesNotContain(@"\\", disk);
        Assert.Equal([Folder + Secret], u.IconsAsked);                              // once, not at every beat
    });

    [Fact]
    public void Switched_off_what_is_open_closes_the_app_rows_go_and_nothing_counts_after() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(11);
        Assert.Contains("\"perApp\":true", File.ReadAllText(Path.Combine(u.UsageDir, PowerFile)));
        await u.Option("screentime", false);
        Assert.Equal(660, Seconds(await u.Do("screentime.get"), Secret));           // to the very second of the switch
        string power = File.ReadAllText(Path.Combine(u.UsageDir, PowerFile)), screen = File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile));
        Clean(power);
        Assert.DoesNotContain("\"perApp\":true", power);
        Assert.Contains("660", screen);                                             // saved at once
        int icons = u.IconsAsked.Count;
        u.Fg("zz-secret-other.exe", 300);
        u.Minutes(30);
        Assert.Equal(screen, File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile)));
        Clean(File.ReadAllText(Path.Combine(u.UsageDir, PowerFile)));
        Assert.Equal(icons, u.IconsAsked.Count);
        await u.Option("power", false);
        Assert.Equal(["on:5", "off"], u.Watches);
    });

    [Fact]
    public void Off_in_the_tray_menu_stops_everything_too() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(6);
        u.R.Host.SetEnabled("usage", false, "the test");
        u.Loop.Drain();
        Assert.Equal(["on:5", "off"], u.Watches);
        string disk = u.Disk;
        int calls = u.R.Platform.Calls.Count;
        u.Fg("zz-secret-other.exe", 300);
        u.Minutes(60);
        Assert.Equal(disk, u.Disk);
        Assert.Equal(calls, u.R.Platform.Calls.Count);
    });

    [Fact]
    public void The_start_and_every_switch_tell_who_shows_its_state_to_ask_again() => T(async u =>
    {
        int Told() => u.R.Events.Published.Count(e => e.Name == UsageFeature.ChangedEvent);
        await u.Start();
        Assert.Equal(1, Told());                                                    // a panel that asked before it was up asks again
        await u.Option("power", false);
        Assert.Equal(2, Told());
        await u.Option("screentime", true);
        Assert.Equal(3, Told());
        u.R.Host.SetEnabled("usage", false, "the test");
        u.Loop.Drain();
        Assert.Equal(4, Told());
    });

    [Fact]
    public void Power_use_off_deletes_its_history() => T(async u =>
    {
        await u.Start();
        u.Minutes(11);
        Assert.Equal([PowerFile], u.Files);
        await u.Option("power", false);
        Assert.Empty(u.Files);
        Assert.True(u.R.Logged("usage: power use is off: power history deleted"));
        u.Minutes(60);
        Assert.Empty(u.Files);
    });

    [Fact]
    public void A_strip_that_fails_is_said_and_done_at_the_daily_pass() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Minutes(11);
        using (u.Hold(PowerFile)) {
            await u.Option("screentime", false);
            Assert.Contains("\"perApp\":true", u.Disk);
            Assert.True(u.R.Logged("screen time is off, but the power history still has app rows"));
            Assert.Contains((await u.Do("power.history", """{"range":"24h"}"""))["notes"]!.AsArray(), n => ((string)n!).StartsWith("Power history still names apps", StringComparison.Ordinal));
        }
        u.Minutes(60 * 24);
        Assert.DoesNotContain("\"perApp\":true", u.Disk);
        Assert.DoesNotContain("zz-secret", u.Disk);
        Assert.Empty((await u.Do("power.history", """{"range":"24h"}"""))["notes"]!.AsArray());
    });

    [Fact]
    public void A_delete_that_fails_is_said_and_done_at_the_next_change() => T(async u =>
    {
        await u.Start();
        u.Minutes(11);
        using (u.Hold(PowerFile)) {
            await u.Option("power", false);
            Assert.Equal([PowerFile], u.Files);
            Assert.True(u.R.Logged("power use is off, but its history is not deleted yet"));
        }
        await u.Option("idleMin", 7);
        Assert.Empty(u.Files);
    });

    [Theory]
    [InlineData(@"cannot open C:\zz-secret-folder\zz-secret-app.exe")]
    [InlineData(@"cannot open \\zz-secret-server\zz-secret-folder\zz-secret-title.txt")]
    [InlineData(@"cannot open \\?\C:\zz-secret-folder\zz-secret-title.txt")]
    [InlineData("zz-secret-app.exe did not answer")]
    public void A_failure_that_names_an_app_or_a_path_is_said_without_it(string error) => T(async u =>
    {
        foreach (string v in new[] { "usage.watch", "usage.fg", "usage.sample" }) u.Helper(v, PlatformOutcome.Failed, error);
        u.Icon = _ => throw new IOException(error);
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(11);
        Clean((string?)(await u.Do("power.now"))["reason"]);
        foreach (var n in (await u.Do("screentime.get"))["notes"]!.AsArray()) Clean((string?)n);
        foreach (var w in (await u.Do("icons", new JsonObject { ["paths"] = new JsonArray(Folder + Secret) }.ToJsonString()))["why"]!.AsObject()) Clean((string?)w.Value);
        Assert.True(u.R.Logged("usage.watch failed: "));
        Assert.True(u.R.Logged("an icon could not be read"));
        // and the same words as the reason in an answer
        u.R.Platform.Handle("usage.watch", _ => Good(new JsonObject { ["ok"] = false, ["reason"] = error }.ToJsonString()));
        u.Minutes(5);
        Assert.StartsWith("False: screen time cannot watch the window in front", u.Healths[^1]);
        foreach (var n in (await u.Do("screentime.get"))["notes"]!.AsArray()) Clean((string?)n);
    });

    [Fact]
    public void Switched_off_while_the_helper_is_still_answering_nothing_of_it_is_kept() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(6);
        var picture = new TaskCompletionSource<UsageIcon>();
        u.Icon = _ => picture.Task;
        u.Fg("zz-secret-other.exe", 300);
        var go = u.R.Platform.Hold("usage.sample");
        u.Minutes(5);
        await u.Option("screentime", false);
        await u.Option("power", false);
        string disk = u.Disk;
        go();
        picture.SetResult(new(true, "data:image/png;base64,TEFURQ=="));
        u.Loop.Drain();
        u.Minutes(1);
        Assert.Equal(disk, u.Disk);
        Assert.Equal([ScreenFile], u.Files);
    });

    [Fact]
    public void A_watch_that_may_have_begun_though_its_answer_never_came_is_ended_at_the_switch() => T(async u =>
    {
        u.Helper("usage.watch", PlatformOutcome.TimedOut, "no reply to \"usage.watch\" within 4000ms");
        await u.Start(options: [("screentime", true), ("power", false)]);
        await u.Option("screentime", false);
        Assert.Equal("off", u.Watches[^1]);
        int n = u.Watches.Length;
        u.Ready();
        u.Minutes(60 * 24);
        Assert.Equal(n + 1, u.Watches.Length);                                      // the "off" was not answered either: once more, daily
        Assert.Equal("off", u.Watches[^1]);
        u.Minutes(60 * 24);
        Assert.Equal(n + 1, u.Watches.Length);
    });

    // ---- 2. counting ------------------------------------------------------------------------------------------------------------

    const string Other = "zz-secret-other.exe";
    static long Total(JsonObject get) => (long)get["today"]!["totalSec"]!;
    static string? Current(JsonObject get) => (string?)get["current"]?["key"];
    static string? Paused(JsonObject get) => (string?)get["paused"];

    [Fact]
    public void The_app_in_front_counts_and_the_one_after_it_takes_over() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(4);
        u.Fg(Other, 300, "Zz Secret Other");
        u.Minutes(6);
        var get = await u.Do("screentime.get");
        Assert.Equal((240L, 360L, 600L, Other), (Seconds(get, Secret), Seconds(get, Other), Total(get), Current(get)));
        u.Fg();
        u.Minutes(1);
        u.Event("""{"kind":"shell"}""");                                           // the desktop: nobody's time
        u.Minutes(9);
        get = await u.Do("screentime.get");
        Assert.Equal((300L, 360L, 660L, null), (Seconds(get, Secret), Seconds(get, Other), Total(get), Current(get)));
        Assert.Equal([Other, Secret], get["today"]!["apps"]!.AsArray().Select(a => (string)a!["key"]!));
    });

    [Fact]
    public void What_is_in_front_when_it_is_switched_on_counts_from_that_moment() => T(async u =>
    {
        u.InFront();
        await u.Start();
        u.Minutes(20);
        await u.Option("screentime", true);
        u.Minutes(3);
        Assert.Equal(180, Seconds(await u.Do("screentime.get"), Secret));
    });

    [Fact]
    public void Locked_nothing_counts_and_the_unlock_goes_on_with_what_is_in_front_then() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(4);
        u.Event("""{"kind":"lock"}""");
        u.Fg(Other, 300);                                                           // a window that comes up behind the lock screen
        u.Minutes(45);
        var get = await u.Do("screentime.get");
        Assert.Equal(("locked", 240L, 240L), (Paused(get), Seconds(get, Secret), Total(get)));
        u.InFront(Other, 300);
        u.Event("""{"kind":"unlock"}""");
        u.Minutes(2);
        get = await u.Do("screentime.get");
        Assert.Equal((null, 240L, 120L), (Paused(get), Seconds(get, Secret), Seconds(get, Other)));
    });

    [Fact]
    public void Asleep_nothing_counts_and_the_wake_up_goes_on() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.InFront();
        u.Fg();
        u.Minutes(7);
        u.Event("""{"kind":"suspend"}""");
        u.Clock.Off += TimeSpan.FromHours(3);
        Assert.Equal("asleep", Paused(await u.Do("screentime.get")));
        u.Event("""{"kind":"resume"}""");
        Assert.Equal(420, Total(await u.Do("screentime.get")));
        u.Minutes(5);
        var get = await u.Do("screentime.get");
        Assert.Equal((null, 720L, 720L), (Paused(get), Seconds(get, Secret), Total(get)));
    });

    [Fact]
    public void Away_from_the_keys_the_wait_itself_is_taken_back_and_a_key_goes_on() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(12);
        u.Event("""{"kind":"idle","idleMs":300000}""");
        u.Minutes(30);
        var get = await u.Do("screentime.get");
        Assert.Equal(("idle", 420L), (Paused(get), Total(get)));
        u.Event("""{"kind":"active","agoMs":0}""");
        u.Minutes(3);
        get = await u.Do("screentime.get");
        Assert.Equal((null, 600L), (Paused(get), Seconds(get, Secret)));
    });

    [Fact]
    public void A_video_without_a_key_goes_on_counting() => T(async u =>
    {
        // the helper says "idle" only when nothing keeps the screen on, so here it says nothing at all
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(90);
        var get = await u.Do("screentime.get");
        Assert.Equal((null, 5400L), (Paused(get), Seconds(get, Secret)));
        u.Event("""{"kind":"idle","idleMs":300000}""");                            // the video ended, and five minutes later nobody is there
        Assert.Equal(5100, Seconds(await u.Do("screentime.get"), Secret));
    });

    [Fact]
    public void Nobody_there_when_it_asks_counts_nothing() => T(async u =>
    {
        u.InFront(idleMin: 25);
        await u.Start(options: ("screentime", true));
        u.Minutes(10);
        var get = await u.Do("screentime.get");
        Assert.Equal(("idle", 0L), (Paused(get), Total(get)));
    });

    [Theory]
    [InlineData(true, false, 180)]                                                  // Settings, Files: a window one works in
    [InlineData(false, true, 0)]                                                    // the bar
    [InlineData(true, true, 0)]                                                     // a pop-up: it lies over the app and takes the keys
    [InlineData(null, null, 0)]                                                     // a window of Mantle's nobody knows
    public void Mantles_own_windows_count_as_Mantle_its_bar_and_pop_ups_as_the_shell(bool? focusable, bool? onTop, int seconds) => T(async u =>
    {
        if (focusable is { } f && onTop is { } t) u.Mine["77"] = new("77", f, t);
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(2);
        u.Fg("MantleNative.exe", Own, "Mantle");
        u.Minutes(3);
        var get = await u.Do("screentime.get");
        Assert.Equal((120L, 120L + seconds), (Seconds(get, Secret), Total(get)));
        Assert.Equal(seconds > 0 ? "Mantle" : null, (string?)get["current"]?["name"]);
    });

    [Fact]
    public void At_midnight_the_time_is_split_over_the_two_days() => T(async u =>
    {
        var now = u.Clock.GetUtcNow();
        u.Clock.Off = new DateTimeOffset(2026, 11, 7, 23, 50, 0, TimeSpan.Zero) - now;
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(25);
        var get = await u.Do("screentime.get");
        Assert.Equal(("2026-11-08", 900L), ((string?)get["today"]!["date"], Seconds(get, Secret)));
        var before = get["days"]!.AsArray().Single(d => (string?)d!["date"] == "2026-11-07")!;
        Assert.Equal(600, (long)before["totalSec"]!);
    });

    // ---- 3. the helper ----------------------------------------------------------------------------------------------------------

    const string Restarting = "Mantle's helper program is restarting; try again in a moment";
    static string[] Notes(JsonObject get) => get["notes"]!.AsArray().Select(n => (string)n!).ToArray();
    static void Gone(U u) { u.R.Platform.SetStatus(PlatformState.Down, "the helper stopped"); u.Loop.Drain(); }
    static void Back(U u) { u.R.Platform.Start(); u.Loop.Drain(); }

    [Fact]
    public void While_the_helper_is_away_nothing_counts_and_the_watch_is_sent_again() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(4);
        Gone(u);
        u.Minutes(20);
        var get = await u.Do("screentime.get");
        Assert.Equal((240L, null), (Total(get), Current(get)));                     // to the moment it went: nobody saw what came after
        Assert.Equal([Restarting], Notes(get));
        u.InFront();
        Back(u);
        Assert.Equal(["on:5", "on:5"], u.Watches);
        u.Minutes(3);
        get = await u.Do("screentime.get");
        Assert.Equal((420L, 420L, Secret), (Total(get), Seconds(get, Secret), Current(get)));
        Assert.Empty(Notes(get));
    });

    [Fact]
    public void Another_app_in_front_when_the_helper_is_back_counts_from_then_on() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(4);
        Gone(u);
        u.Minutes(20);
        u.InFront(Other, 300);
        Back(u);
        u.Minutes(2);
        var get = await u.Do("screentime.get");
        Assert.Equal((240L, 120L), (Seconds(get, Secret), Seconds(get, Other)));
    });

    [Fact]
    public void Switched_on_while_the_helper_is_away_the_app_it_saw_last_is_not_counted() => T(async u =>
    {
        await u.Start();
        u.Fg();
        u.Minutes(4);
        Gone(u);
        await u.Option("screentime", true);
        u.Minutes(20);
        var get = await u.Do("screentime.get");
        Assert.Equal((0L, null), (Total(get), Current(get)));
        u.InFront(Other, 300);
        Back(u);
        u.Minutes(1);
        get = await u.Do("screentime.get");
        Assert.Equal((0L, 60L), (Seconds(get, Secret), Seconds(get, Other)));
    });

    [Fact]
    public void Switched_off_while_the_helper_is_away_the_new_one_is_asked_nothing() => T(async u =>
    {
        await u.Start(options: [("screentime", true), ("power", false)]);
        Gone(u);
        await u.Option("screentime", false);
        int calls = u.R.Platform.Calls.Count;
        Back(u);
        u.Minutes(60 * 25);
        Assert.Equal(calls, u.R.Platform.Calls.Count);
    });

    [Theory]
    [InlineData("lock", "locked", Secret, null)]                                    // a real app in front: the unlock was missed
    [InlineData("lock", "locked", "LockApp.exe", "locked")]                         // still the lock screen
    [InlineData("lock", "locked", "", "locked")]                                    // nothing to be seen: it may still be locked
    [InlineData("suspend", "asleep", Secret, null)]                                 // it answers, so the PC is awake
    [InlineData("suspend", "asleep", "", null)]
    public void A_missed_unlock_or_wake_up_is_made_up_for_when_the_helper_is_back(string kind, string paused, string front, string? after) => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(4);
        u.Event($$"""{"kind":"{{kind}}"}""");
        Gone(u);
        u.Minutes(10);
        Assert.Equal(paused, Paused(await u.Do("screentime.get")));
        if (front != "") u.InFront(front, 300, front == Secret ? Product : "Lock");
        Back(u);
        u.Minutes(2);
        var get = await u.Do("screentime.get");
        Assert.Equal((after, 240L + (front == Secret ? 120 : 0)), (Paused(get), Total(get)));
    });

    [Fact]
    public void An_answer_that_was_on_its_way_when_the_helper_went_starts_no_count() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.InFront();
        var go = u.R.Platform.Hold("usage.fg");
        u.Event("""{"kind":"unlock"}""");
        Gone(u);
        go();
        u.Loop.Drain();
        u.Minutes(10);
        Assert.Equal(0, Total(await u.Do("screentime.get")));
    });

    [Fact]
    public void An_old_helper_is_said_in_words_and_the_card_is_right_again_with_a_new_one() => T(async u =>
    {
        const string old = "Mantle's helper program is older than this feature; restart Mantle";
        foreach (string v in new[] { "usage.watch", "usage.fg", "usage.sample" }) u.Helper(v, PlatformOutcome.Failed, "unknown command: " + v);
        await u.Start(options: ("screentime", true));
        Assert.Equal("False: " + old, u.Healths[^1]);
        Assert.Equal(old, (string?)(await u.Do("state"))["reason"]);
        Assert.Equal(old, (string?)(await u.Do("power.now"))["reason"]);
        Assert.Equal([old], Notes(await u.Do("screentime.get")));
        Gone(u);
        u.Ready();
        Back(u);
        Assert.Equal("True: working", u.Healths[^1]);
        Assert.Null((await u.Do("state"))["reason"]);
        Assert.Empty(Notes(await u.Do("screentime.get")));
    });

    [Fact]
    public void A_passive_helper_is_a_test_run_and_no_fault_of_the_feature() => T(async u =>
    {
        const string test = "This is a test run: the helper program does not watch Windows";
        foreach (string v in new[] { "usage.watch", "usage.fg", "usage.sample" }) u.Helper(v, PlatformOutcome.Failed, v + " is refused in passive mode");
        await u.Start(options: ("screentime", true));
        Assert.Equal(test, (string?)(await u.Do("power.now"))["reason"]);
        Assert.Equal([test], Notes(await u.Do("screentime.get")));
        Assert.DoesNotContain(u.Healths, h => h.StartsWith("False", StringComparison.Ordinal));
    });

    [Fact]
    public void A_late_answer_has_its_own_words_and_the_same_failure_is_logged_once() => T(async u =>
    {
        int Logged() => u.R.Lines.Count(l => l.Contains("usage.sample failed", StringComparison.Ordinal));
        await u.Start();
        u.Helper("usage.sample", PlatformOutcome.TimedOut, "no reply to \"usage.sample\" within 8000ms");
        Assert.Equal("Windows did not answer in time; try again in a moment", (string?)(await u.Do("power.now"))["reason"]);
        u.Minutes(60);
        Assert.Equal(1, Logged());
        u.Helper("usage.sample", PlatformOutcome.Failed, "access is denied");         // another failure is news
        Assert.Equal("Windows did not hand over the reading; try again in a moment", (string?)(await u.Do("power.now"))["reason"]);
        Assert.Equal(2, Logged());
        u.Ready();
        u.Minutes(5);
        u.Helper("usage.sample", PlatformOutcome.Failed, "access is denied");         // and so is the same one after it had gone
        u.Minutes(30);
        Assert.Equal(3, Logged());
        Gone(u);
        Assert.Equal(Restarting, (string?)(await u.Do("power.now"))["reason"]);
        Assert.Equal(3, Logged());
    });

    [Fact]
    public void A_watch_that_failed_is_asked_again_at_the_next_beat() => T(async u =>
    {
        u.Helper("usage.watch", PlatformOutcome.TimedOut, "no reply to \"usage.watch\" within 4000ms");
        await u.Start(options: ("screentime", true));
        Assert.Equal(["Windows did not answer in time; try again in a moment"], Notes(await u.Do("screentime.get")));
        u.Ready();
        u.Minutes(6);
        Assert.Equal(["on:5", "on:5"], u.Watches);
        Assert.Empty(Notes(await u.Do("screentime.get")));
        await u.Option("idleMin", 9);
        Assert.Equal("on:9", u.Watches[^1]);
    });

    // ---- 4. the beat ------------------------------------------------------------------------------------------------------------

    /// The readings kept on the disk, oldest first ("dur" in seconds).
    static List<JsonObject> Kept(U u) => u.Files.Where(f => f.StartsWith("power-", StringComparison.Ordinal))
        .SelectMany(f => File.ReadAllLines(Path.Combine(u.UsageDir, f))).Where(l => l.Contains("\"perApp\"", StringComparison.Ordinal)).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();
    static double Covered(U u) => Kept(u).Sum(b => (double)b["dur"]!);

    [Fact]
    public void The_first_reading_is_after_15_seconds_and_then_one_every_5_minutes() => T(async u =>
    {
        await u.Start();
        u.Time.AdvanceMs(14_000);
        Assert.Empty(u.Sent("usage.sample"));
        u.Time.AdvanceMs(2_000);
        Assert.Single(u.Sent("usage.sample"));
        Assert.Empty(Kept(u));                                                      // one reading says nothing about a stretch of time
        u.Minutes(5);
        Assert.Equal(2, u.Sent("usage.sample").Count);
        Assert.Equal([300d], Kept(u).Select(b => (double)b["dur"]!));
        u.Minutes(60);
        Assert.Equal(14, u.Sent("usage.sample").Count);
        Assert.Equal(13 * 300d, Covered(u));
    });

    [Fact]
    public void A_sleep_nobody_told_of_counts_nothing_after_the_last_beat() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(12);                                                              // beats at 0:15, 5:15 and 10:15
        u.Clock.Off += TimeSpan.FromHours(8);
        Assert.Equal(615, Total(await u.Do("screentime.get")));
        u.Minutes(5);
        var get = await u.Do("screentime.get");
        Assert.Equal((915L, 915L, Secret), (Total(get), Seconds(get, Secret), Current(get)));
        Assert.Equal(2 * 300d, Covered(u));                                     // the night is no stretch of power use
        u.Minutes(10);
        Assert.InRange(Covered(u), 3 * 300d, 4 * 300d);
    });

    [Fact]
    public void The_clock_set_back_counts_nothing_twice_and_nothing_below_zero() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(12);
        u.Clock.Off -= TimeSpan.FromHours(1);
        foreach (int m in new[] { 0, 1, 5, 20, 34 }) {                              // the hour that comes a second time
            u.Minutes(m);
            var get = await u.Do("screentime.get");
            Assert.InRange(Total(get), 0, 720);
            Assert.All(get["today"]!["hours"]!.AsArray(), h => Assert.InRange((double)h!, 0, 720));
        }
        Assert.Equal(720, Total(await u.Do("screentime.get")));                     // as it was when the clock went back
        u.Minutes(10);
        Assert.Equal(1320, Total(await u.Do("screentime.get")));
        Assert.All(Kept(u), b => Assert.InRange((double)b["dur"]!, 1, 300));
        var h = await u.Do("power.history", """{"range":"24h"}""");
        Assert.InRange((double)h["totals"]!["coveredMs"]!, 60_000, 82 * 60_000);
        Assert.True((bool)(await u.Do("power.now", wait: 1000))["ok"]!);
    });

    [Fact]
    public void Two_who_ask_at_once_share_one_reading() => T(async u =>
    {
        await u.Start();
        var a = u.R.Bus.CallAsync("usage.power.now", new JsonObject()).AsTask();
        u.Loop.Drain();
        var b = u.R.Bus.CallAsync("usage.power.now", new JsonObject()).AsTask();
        u.Loop.Drain();
        u.Time.AdvanceMs(1000);
        Assert.Equal((await a).Result.GetRawText(), (await b).Result.GetRawText());
        Assert.Equal(2, u.Sent("usage.sample").Count);
        Assert.True((bool)(await u.Do("power.now", wait: 1000))["ok"]!);            // and one that asks right after uses the last of them
        Assert.Equal(3, u.Sent("usage.sample").Count);
    });

    [Fact]
    public void Never_two_readings_at_the_same_time_however_slow_the_helper_is() => T(async u =>
    {
        await u.Start();
        var go = u.R.Platform.Hold("usage.sample");
        u.Minutes(0.5);
        var asked = u.R.Bus.CallAsync("usage.power.now", new JsonObject()).AsTask();
        u.Loop.Drain();
        u.Minutes(20);
        Assert.Single(u.Sent("usage.sample"));
        go();
        u.Loop.Drain();
        Assert.Equal(2, u.Sent("usage.sample").Count);
        u.Time.AdvanceMs(1000);
        Assert.True((bool)JsonNode.Parse((await asked).Result.GetRawText())!["ok"]!);
    });

    [Fact]
    public void Every_day_what_is_too_old_goes_also_with_both_switches_off() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(11);
        u.Event("""{"kind":"shell"}""");
        u.Minutes(60 * 24 * 4);
        Assert.InRange(u.Files.Count(f => f.StartsWith("power-", StringComparison.Ordinal)), 1, 3);
        Assert.DoesNotContain(PowerFile, u.Files);
        await u.Option("screentime", false);
        await u.Option("power", false);
        u.Minutes(60 * 24 * 20);
        Assert.Contains(Secret, u.Disk);
        u.Minutes(60 * 24 * 8);
        Clean(u.Disk);
    });

    [Fact]
    public void A_file_that_refuses_is_written_at_the_next_beat() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(6);
        string was = File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile));
        using (u.Hold(ScreenFile)) {
            u.Minutes(5);
            Assert.NotEmpty(Notes(await u.Do("screentime.get")));
        }
        Assert.Equal(was, File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile)));
        u.Minutes(5);
        Assert.NotEqual(was, File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile)));
        Assert.Empty(Notes(await u.Do("screentime.get")));
    });

    [Fact]
    public void Quitting_saves_to_the_second_and_does_not_wait_for_a_slow_helper() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(8);
        var go = u.R.Platform.Hold("usage.watch");
        var stop = u.R.Host.StopAllAsync("the test");
        u.Loop.Drain();
        Assert.True(stop.IsCompleted);
        Assert.Equal(["on:5", "off"], u.Watches);
        string disk = u.Disk;
        Assert.Contains("480", File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile)));
        int calls = u.R.Platform.Calls.Count;
        go();
        u.Fg(Other, 300);
        u.Minutes(60 * 25);
        Assert.Equal((disk, calls), (u.Disk, u.R.Platform.Calls.Count));
        await stop;
    });

    // ---- 5. the commands --------------------------------------------------------------------------------------------------------

    static string Fields(JsonNode? o) => string.Join(' ', o!.AsObject().Select(p => p.Key));
    static string? Why(JsonObject r) { Assert.False((bool)r["ok"]!); return (string?)r["reason"]; }

    [Fact]
    public void State_gives_the_switches() => T(async u =>
    {
        await u.Start();
        Assert.Equal("""{"ok":true,"on":true,"power":true,"screentime":false,"idleMin":5,"reason":null}""", (await u.Do("state")).ToJsonString());
        await u.Option("screentime", true);
        await u.Option("power", false);
        await u.Option("idleMin", 12);
        Assert.Equal("""{"ok":true,"on":true,"power":false,"screentime":true,"idleMin":12,"reason":null}""", (await u.Do("state")).ToJsonString());
    });

    [Fact]
    public void Off_in_the_tray_menu_every_command_says_so() => T(async u =>
    {
        const string off = "Power use and screen time is off: turn it on in Mantle's tray menu";
        await u.Start(options: ("screentime", true));
        u.R.Host.SetEnabled("usage", false, "the test");
        u.Loop.Drain();
        int calls = u.R.Platform.Calls.Count;
        foreach (string verb in new[] { "power.now", "power.history", "power.clear", "screentime.get", "screentime.set", "screentime.clear", "icons", "cost" }) {
            var r = await u.Do(verb, """{"range":"today","on":false,"paths":[]}""");
            Assert.Equal((verb, off, true), (verb, Why(r), (bool?)r["off"] ?? false));
        }
        var state = await u.Do("state");
        Assert.Equal((true, false, true, off), ((bool)state["ok"]!, (bool)state["on"]!, (bool)state["off"]!, (string?)state["reason"]));
        Assert.True((bool)state["screentime"]!);                                    // the switch itself is as it was
        Assert.Equal(calls, u.R.Platform.Calls.Count);
    });

    [Fact]
    public void Power_now_gives_the_chip_and_each_apps_share() => T(async u =>
    {
        await u.Start();
        var r = await u.Do("power.now", wait: 1000);
        Assert.Equal("ok at windowMs source battery total chip shareOf rows caption notes", Fields(r));
        Assert.Equal("percent charging chargeMw secondsLeft why", Fields(r["battery"]));
        Assert.Equal("mw why", Fields(r["total"]));
        Assert.Equal("pkgMw coresMw gfxMw why", Fields(r["chip"]));
        Assert.Equal((1000L, 80L, true), ((long)r["windowMs"]!, (long)r["battery"]!["percent"]!, (bool)r["battery"]!["charging"]!));
        Assert.Equal((10_000d, 6_000d, 2_000d), (Math.Round((double)r["chip"]!["pkgMw"]!), Math.Round((double)r["chip"]!["coresMw"]!), Math.Round((double)r["chip"]!["gfxMw"]!)));
        var rows = r["rows"]!.AsArray();
        Assert.All(rows, x => Assert.Equal("key kind name path share mw why", Fields(x)));
        var app = rows.Single(x => (string?)x!["key"] == Secret)!;
        Assert.Equal((Product, Folder + Secret), ((string?)app["name"], (string?)app["path"]));
        Assert.True((double)app["mw"]! > rows.Where(x => x != app).Max(x => (double?)x!["mw"] ?? 0));
        Assert.DoesNotContain("zz-secret", u.Disk);                                 // shown live, never kept: Screen time is off
        await u.Option("power", false);
        Assert.Equal("Power use is off in Mantle Settings (Power use and screen time)", Why(await u.Do("power.now")));
    });

    [Fact]
    public void Power_history_gives_the_hours_and_says_when_there_is_nothing_yet() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        var none = await u.Do("power.history", """{"range":"today"}""");
        Assert.True((bool)none["empty"]!);
        Assert.False(string.IsNullOrEmpty((string?)none["emptyWhy"]));
        u.Minutes(11);
        foreach (string range in new[] { "today", "24h" }) {
            var r = await u.Do("power.history", $$"""{"range":"{{range}}"}""");
            Assert.Equal("ok range from to shareOf hours perApp perAppWhy rows totals empty emptyWhy caption notes", Fields(r));
            Assert.Equal("chipWh totalWh totalWhy coveredMs spanMs", Fields(r["totals"]));
            Assert.All(r["hours"]!.AsArray(), h => Assert.Equal("t chipWh totalWh power covered", Fields(h)));
            Assert.Equal((range, false, null, "all"), ((string?)r["range"], (bool)r["empty"]!, (string?)r["emptyWhy"], (string?)r["perApp"]));
            Assert.Equal(u.Now - 11 * 60_000 - (range == "24h" ? 23 : 12) * 3_600_000, (long)r["from"]!);   // whole hours: 23 and the running one
            Assert.Equal(u.Now, (long)r["to"]!);
            Assert.Equal(600_000, (double)r["totals"]!["coveredMs"]!);
            Assert.Equal(10 / 6.0, (double)r["totals"]!["chipWh"]!, 2);             // 10 W for 10 minutes
            var app = r["rows"]!.AsArray().Single(x => (string?)x!["key"] == Secret)!;
            Assert.Equal("key kind name path share wh why", Fields(app));
            Assert.Equal((Product, Folder + Secret), ((string?)app["name"], (string?)app["path"]));
        }
        foreach (string wrong in new[] { "{}", """{"range":"7d"}""", """{"range":7}""", """{"range":null}""" })
            Assert.Equal("Pick a range: today or the last 24 hours", Why(await u.Do("power.history", wrong)));
        await u.Option("power", false);
        var off = await u.Do("power.history", """{"range":"24h"}""");
        Assert.Equal("Power use is off in Mantle Settings, so nothing was measured", (string?)off["emptyWhy"]);
        Assert.Equal(["Power use is off in Mantle Settings, so nothing new is measured"], Notes(off));
    });

    [Fact]
    public void Power_clear_deletes_the_readings_and_measuring_goes_on() => T(async u =>
    {
        await u.Start();
        u.Minutes(11);
        Assert.Equal("""{"ok":true,"cleared":2}""", (await u.Do("power.clear")).ToJsonString());
        Assert.Empty(u.Files);
        u.Minutes(5);
        Assert.Empty(Kept(u));                                                      // nothing of the time before it comes back
        u.Minutes(5);
        Assert.Single(Kept(u));
        using (u.Hold(PowerFile)) {
            Assert.StartsWith("Power history was not fully deleted", Why(await u.Do("power.clear")));
            var r = await u.Do("power.history", """{"range":"24h"}""");
            Assert.True((bool)r["empty"]!);                                         // not shown any more, and the page says what is left
            Assert.Contains(Notes(r), n => n.StartsWith("Power history was not fully deleted", StringComparison.Ordinal));
        }
        Assert.Equal("""{"ok":true,"cleared":0}""", (await u.Do("power.clear")).ToJsonString());
        Assert.Empty(u.Files);
        Assert.Empty(Notes(await u.Do("power.history", """{"range":"24h"}""")));
    });

    [Fact]
    public void Screentime_get_gives_today_the_week_and_what_counts_now() => T(async u =>
    {
        await u.Start(options: [("screentime", true), ("idleMin", 8)]);
        long began = u.Now;
        u.Fg();
        u.Minutes(6);
        var r = await u.Do("screentime.get");
        Assert.Equal("ok on idleMin keptDays today days since current paused notes", Fields(r));
        Assert.Equal((true, 8L, 30L, began), ((bool)r["on"]!, (long)r["idleMin"]!, (long)r["keptDays"]!, (long)r["since"]!));
        Assert.Equal("date totalSec hours apps", Fields(r["today"]));
        Assert.Equal("2026-11-07", (string?)r["today"]!["date"]);
        var hours = r["today"]!["hours"]!.AsArray();
        Assert.Equal((24, 360d, 360d), (hours.Count, (double)hours[12]!, hours.Sum(h => (double)h!)));
        Assert.Equal($$"""{"key":"{{Secret}}","name":"{{Product}}","icon":"data:image/png;base64,QUJD","seconds":360}""", r["today"]!["apps"]!.AsArray().Single()!.ToJsonString());
        Assert.Equal(Enumerable.Range(1, 7).Select(d => $"2026-11-0{d}"), r["days"]!.AsArray().Select(d => (string)d!["date"]!));
        Assert.All(r["days"]!.AsArray(), d => Assert.Equal("date totalSec apps", Fields(d)));
        Assert.Equal($$"""{"key":"{{Secret}}","name":"{{Product}}"}""", r["current"]!.ToJsonString());
    });

    [Fact]
    public void Screentime_set_keeps_the_switch_and_takes_only_true_or_false() => T(async u =>
    {
        u.InFront();
        await u.Start();
        foreach (string wrong in new[] { "{}", """{"on":"true"}""", """{"on":1}""", """{"on":null}""" })
            Assert.Equal("Say whether screen time should be on or off", Why(await u.Do("screentime.set", wrong)));
        Assert.False((bool)(await u.Do("state"))["screentime"]!);
        Assert.Equal("""{"ok":true,"on":true}""", (await u.Do("screentime.set", """{"on":true}""")).ToJsonString());
        Assert.True(u.R.Stores.Get(@"features\usage.json").Snapshot().GetProperty("screentime").GetBoolean());
        u.Minutes(2);
        Assert.Equal(120, Seconds(await u.Do("screentime.get"), Secret));
        Assert.Equal("""{"ok":true,"on":false}""", (await u.Do("screentime.set", """{"on":false}""")).ToJsonString());
        u.Minutes(2);
        var r = await u.Do("screentime.get");
        Assert.Equal((false, "off", 120L), ((bool)r["on"]!, Paused(r), Total(r)));  // the history stays until it is cleared
    });

    [Fact]
    public void Screentime_set_says_why_the_switch_was_not_saved_and_counts_nothing() => T(async u =>
    {
        u.InFront();
        await u.Start();
        u.R.Stores.Get(@"features\usage.json").FailWrites = "the disk is full";
        Assert.Contains("the disk is full", Why(await u.Do("screentime.set", """{"on":true}""")));
        u.Minutes(2);
        var r = await u.Do("screentime.get");
        Assert.Equal((false, 0L), ((bool)r["on"]!, Total(r)));
        u.R.Stores.Get(@"features\usage.json").FailWrites = null;
        Assert.Equal("""{"ok":true,"on":true}""", (await u.Do("screentime.set", """{"on":true}""")).ToJsonString());
    });

    [Fact]
    public void Screentime_clear_empties_the_file_and_the_app_in_front_starts_from_nothing() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(6);
        using (u.Hold(ScreenFile)) Assert.False(string.IsNullOrEmpty(Why(await u.Do("screentime.clear"))));
        Assert.Equal(0, Total(await u.Do("screentime.get")));
        u.Minutes(11);                                                              // the file that would not go is written over
        Assert.DoesNotContain("360", File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile)));
        Assert.Equal("""{"ok":true,"cleared":1}""", (await u.Do("screentime.clear")).ToJsonString());
        Assert.DoesNotContain(ScreenFile, u.Files);
        u.Minutes(1);
        var r = await u.Do("screentime.get");
        Assert.Equal((60L, Secret), (Total(r), Current(r)));
    });

    [Fact]
    public void Screentime_clear_says_why_a_held_file_stayed_and_the_next_beats_empty_it_with_nothing_in_front() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        u.Fg();
        u.Minutes(6);
        u.Event(u.Front);                                                           // the desktop: nothing is counted from here on
        string Kept() => u.Files.Contains(ScreenFile) ? File.ReadAllText(Path.Combine(u.UsageDir, ScreenFile)) : "";
        Assert.Contains(Secret, Kept());
        using (u.Hold(ScreenFile)) {
            string why = Why(await u.Do("screentime.clear"))!;
            Assert.StartsWith("Screen time history was not fully deleted: " + ScreenFile + " (", why);
            Assert.EndsWith("could not be removed; try Clear history again", why);
            u.Minutes(6);                                                           // a beat while it is still held
            Assert.Contains(Secret, Kept());
            Assert.NotEmpty(Notes(await u.Do("screentime.get")));                   // and the page says it
        }
        u.Minutes(6);
        Assert.DoesNotContain(Secret, Kept());
        var r = await u.Do("screentime.get");
        Assert.Equal(0, Total(r));
        Assert.Empty(Notes(r));
    });

    [Fact]
    public void Icons_are_given_by_path_and_every_one_missing_has_its_reason() => T(async u =>
    {
        await u.Start();
        foreach (string wrong in new[] { "{}", """{"paths":"C:\\made-up\\a"}""", """{"paths":null}""" })
            Assert.Equal("No program paths were given", Why(await u.Do("icons", wrong)));
        u.Icon = p => p.EndsWith('n') ? Task.FromResult(new UsageIcon(true, null)) : p.EndsWith('l') ? Task.FromResult(new UsageIcon(false, null))
            : Task.FromResult(new UsageIcon(true, "data:image/png;base64,QUJD"));
        string yes = @"C:\made-up\yes", none = @"C:\made-up\n", later = @"C:\made-up\l";
        string[] no = ["app", "", @"..\app", "https://made.up/app", @"C:\" + new string('a', 1100)];
        var r = await u.Do("icons", new JsonObject { ["paths"] = new JsonArray([yes, yes, none, later, 7, .. no.Select(x => (JsonNode)x)]) }.ToJsonString());
        Assert.Equal([yes, none, later], u.IconsAsked);                             // each once, and only programs on this PC
        Assert.Equal("data:image/png;base64,QUJD", (string?)r["icons"]![yes]);
        Assert.Equal(3 + no.Length, r["icons"]!.AsObject().Count);
        Assert.Equal((null, "Windows had no icon for it", Restarting), ((string?)r["why"]![yes], (string?)r["why"]![none], (string?)r["why"]![later]));
        Assert.All(no, x => Assert.Equal("This is not a program on this PC", (string?)r["why"]![x]));
        r = await u.Do("icons", new JsonObject { ["paths"] = new JsonArray(Enumerable.Range(0, 70).Select(i => (JsonNode)$@"C:\made-up\{i}").ToArray()) }.ToJsonString());
        Assert.Equal((64, 6, 67), (r["icons"]!.AsObject().Count, r["why"]!.AsObject().Count, u.IconsAsked.Count));
        Assert.All(r["why"]!.AsObject(), w => Assert.Equal("Only 64 icons are handed over at a time", (string?)w.Value));
    });

    [Fact]
    public void Cost_says_what_measuring_itself_uses() => T(async u =>
    {
        await u.Start(options: ("screentime", true));
        long began = u.Now;
        u.Fg();
        u.Minutes(11);
        var r = await u.Do("cost");
        Assert.Equal("ok since samples sampleMsAvg sidecarCpuMs nodeCpuMs watchCpuMs fgEvents avgCpuPct", Fields(r));
        Assert.Equal((began, 3L, 20d, 15d, 12d, 1L), ((long)r["since"]!, (long)r["samples"]!, (double)r["sampleMsAvg"]!, (double)r["sidecarCpuMs"]!, (double)r["watchCpuMs"]!, (long)r["fgEvents"]!));
        Assert.InRange((double)r["avgCpuPct"]!, 0, 1);
        Gone(u);
        int calls = u.R.Platform.Calls.Count;
        Assert.True((bool)(await u.Do("cost"))["ok"]!);                             // without the helper: no question to it
        Assert.Equal(calls, u.R.Platform.Calls.Count);
    });
}
