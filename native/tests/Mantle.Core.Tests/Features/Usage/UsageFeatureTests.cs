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
}
