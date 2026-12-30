using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.AppPower;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.AppPower;

/// <summary>[Feature("apppower")] over a fake helper, every check of the old build's lib/features/apppower.test.js and
/// what native adds: who may write at all, the retries, and a graphics preference that goes back when the rest is
/// refused. No Windows process and no registry value is touched here.</summary>
public class AppPowerFeatureTests
{
    static readonly Regex Jargon = new("sidecar|within \\d+ms|no reply|undefined|\\bnull\\b|apppower\\.\\w+|dryRun|ecoqos|job object|working set", RegexOptions.IgnoreCase);
    const long MB = 1024 * 1024;
    const string Own = @"C:\Users\user\apps\MantleNative.exe";
    const string Quartz = @"C:\Users\user\browser\node_modules\electron\dist\electron.exe";
    const string Chrome = @"C:\c\chrome.exe";
    static readonly string QKey = "electron|" + Quartz.ToLowerInvariant();

    static JsonObject Saved(string exe, string? path, string label, string set) => new() { ["key"] = AppPowerRules.KeyFor(exe, path), ["exe"] = exe, ["path"] = path, ["label"] = label, ["set"] = JsonNode.Parse(set) };
    static JsonObject SavedQuartz(string set = "{\"eco\":true,\"cpuCap\":25}") => Saved("electron", Quartz, "Quartz", set);
    static JsonObject SavedChrome(string set = "{\"memCap\":1073741824}") => Saved("chrome", Chrome, "Google Chrome", set);
    static JsonObject Top(string name, string exe, long n, string path, string access) => new() { ["name"] = name, ["exe"] = exe, ["n"] = n, ["path"] = path, ["access"] = access };
    static readonly JsonObject Sample = new()
    {
        ["cpu"] = new JsonObject { ["top"] = new JsonArray(Top("electron (6)", "electron", 6, Quartz, "ok"), Top("svchost (43)", "svchost", 43, @"C:\Windows\System32\svchost.exe", "system"),
            Top("mpburn-x1", "mpburn-x1", 1, @"C:\Temp\mantle-apppower-test\mpburn-x1.exe", "ok"), Top("MantleNative", "MantleNative", 1, Own, "ok")) },
        ["mem"] = new JsonObject { ["top"] = new JsonArray(Top("chrome (12)", "chrome", 12, Chrome, "ok")) },
    };

    /// The feature in a host, its own state, and a helper that answers as the real one does.
    sealed class F
    {
        public readonly Rig Rig;
        public readonly AppPowerLive Live = new() { OwnExe = Own };
        public Func<string, JsonElement, bool> Refuse = (_, _) => false;
        public string Denied = "[]", Caps = "{\"ok\":true,\"gpus\":1,\"gpuLow\":true,\"gpuLowWhy\":null,\"gpuPref\":false}";
        public string? Trim;
        readonly FeatureHost? _host;
        readonly string? _burner;

        public F(ManualTime time, bool test = false, string? burner = null, bool? live = null, params JsonNode?[] saved)
        {
            Rig = new Rig(time, test);
            _burner = burner;
            if (live is { } l) _host = new FeatureHost(new FeatureHostOptions
            {
                Flags = new FeatureFlags(test, l), Platform = Rig.Platform, Commands = Rig.Bus, Events = Rig.Events, Stores = Rig.Stores, State = Rig.Hub, Log = Rig.Lines.Add, Clock = new HostClock(time),
            });
            Store.Put("rules", new JsonArray(saved.Select(s => s?.DeepClone()).ToArray()));
            foreach (var v in new[] { "apppower.caps", "apppower.rules", "apppower.trim", "apppower.gpupref" }) Rig.Platform.Handle(v, a => Reply(v, a));
        }

        public FeatureHost Host => _host ?? Rig.Host;
        public MemoryStore Store => Rig.Stores.Get(@"features\apppower.json");
        public JsonArray Stored => Store.TryGet("rules", out var v) ? (JsonArray)JsonNode.Parse(v.GetRawText())! : new();

        PlatformReply Reply(string verb, JsonElement a)
        {
            if (Refuse(verb, a)) return PlatformReply.Fail(PlatformOutcome.TimedOut, $"no reply to \"{verb}\" within 5000ms");
            var dry = a.TryGetProperty("dryRun", out var d) && d.GetBoolean() ? ",\"dryRun\":true" : "";
            var json = verb switch
            {
                "apppower.caps" => Caps,
                "apppower.trim" => Trim ?? $"{{\"ok\":true,\"n\":3,\"before\":{600 * MB},\"after\":{188 * MB},\"denied\":[]{dry}}}",
                "apppower.rules" => "{\"ok\":true,\"status\":[" + string.Join(",", a.GetProperty("rules").EnumerateArray().Select(r => $"{{\"key\":{r.GetProperty("key").GetRawText()},\"applied\":2,\"denied\":{Denied},\"shared\":true}}")) + "]" + dry + "}",
                _ => "{\"ok\":true" + dry + "}",
            };
            return PlatformReply.Success(JsonDocument.Parse(json).RootElement.Clone());
        }

        public async Task<F> Install(bool ready = true)
        {
            Host.Load(new[] { FeatureDescriptor.Of(typeof(AppPowerFeature).GetCustomAttribute<FeatureAttribute>()!, () => new AppPowerFeature(Live, new HostClock(Rig.Time, SynchronizationContext.Current), _burner)) });
            await Host.Installed;
            if (ready) await Ready();
            return this;
        }

        public async Task Ready() { Rig.Platform.Start(); await Settle(); Live.Decorate(Sample); }
        public static async Task Settle() { for (int i = 0; i < 40; i++) await Task.Yield(); }

        public async Task<JsonObject> Do(string verb, string args = "{}")
        {
            var r = await Rig.Bus.CallAsync("apppower." + verb, (JsonObject)JsonNode.Parse(args)!);
            Assert.True(r.Ok);
            return (JsonObject)JsonNode.Parse(r.Result.GetRawText())!;
        }
        public Task<JsonObject> Set(string key, string change, string more = "") => Do("set", $"{{\"key\":{JsonValue.Create(key).ToJsonString()},\"change\":{change}{more}}}");
        public Task<JsonObject> On(string verb, string key) => Do(verb, $"{{\"key\":{JsonValue.Create(key).ToJsonString()}}}");

        public List<JsonObject> Sent(string verb) => Rig.Platform.Calls.Where(c => c.Verb == verb).Select(c => (JsonObject)JsonNode.Parse(c.ArgsJson)!).ToList();
        public static bool IsDry(JsonObject a) => (bool?)a["dryRun"] == true;
        /// The rules in the last table sent, as "key" -> set.
        public Dictionary<string, JsonObject> Table(bool dry = false) =>
            Sent("apppower.rules").Last(a => IsDry(a) == dry)["rules"]!.AsArray().ToDictionary(r => (string)r!["key"]!, r => (JsonObject)r!["set"]!);
        public JsonNode Row(int i = 0) => Live.Decorate(Sample)!["cpu"]!["top"]![i]!;
        public (bool Ok, string? Reason)? Health => Rig.Hub.Piece("apppower") is { } p ? (p.Ok, p.Reason) : null;
    }

    static void T(Func<ManualTime, Task> body) => HostLoop.Run(async (_, time) => await body(time));
    static bool Ok(JsonObject r) => (bool)r["ok"]!;
    static string? Why(JsonObject r) => (string?)r["reason"];

    [Fact]
    public void The_module_fields_are_Electrons()
    {
        var a = typeof(AppPowerFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("apppower", "App power (CPU, memory and graphics limits)", true), (a.Name, a.Label, a.DefaultOn));
    }

    [Fact]
    public void Saved_rules_are_checked_then_sent_whole_each_time_the_helper_starts() => T(async time =>
    {
        var f = await new F(time, saved: new JsonNode?[] { SavedQuartz(), Saved("svchost", null, "x", "{\"eco\":true}"), Saved("electron", null, "x", "{\"eco\":true}"), "junk" }).Install(ready: false);
        Assert.Empty(f.Rig.Platform.Calls);
        Assert.Same(Sample, f.Live.Decorate(Sample));
        await f.Ready();
        Assert.Equal(new[] { "apppower.caps", "apppower.rules" }, f.Rig.Platform.Calls.Select(c => c.Verb));
        var sent = Assert.Single(f.Sent("apppower.rules").Single()["rules"]!.AsArray())!;
        Assert.Equal((QKey, "electron", Quartz), ((string?)sent["key"], (string?)sent["match"]!["exe"], (string?)sent["match"]!["path"]));
        Assert.Equal((true, 25), ((bool)sent["set"]!["eco"]!, (int)sent["set"]!["cpuCap"]!));
        Assert.False(sent["set"]!.AsObject().ContainsKey("gpuPref"));
        Assert.True(f.Rig.Logged("3 saved rule(s) were not valid"));
        Assert.DoesNotContain(f.Rig.Lines, l => l.Contains("Quartz", StringComparison.OrdinalIgnoreCase) || l.Contains("svchost"));
        var row = f.Row();
        Assert.Equal(("Quartz", true, true, false), ((string)row["label"]!, (bool)row["set"]!["eco"]!, (bool)row["remembered"]!, (bool)row["test"]!));
        await f.Ready();        // the helper started again
        Assert.Equal(2, f.Sent("apppower.rules").Count);
        Assert.Equal(QKey, Assert.Single(f.Table()).Key);
    });

    [Fact]
    public void A_change_reaches_the_helper_the_row_and_the_settings_file() => T(async time =>
    {
        var f = await new F(time, saved: SavedQuartz()).Install();
        var r = await f.Set("chrome", "{\"memLow\":true}", ",\"remember\":true");
        Assert.True(Ok(r));
        Assert.Null(Why(r));
        Assert.Null(r["dryRun"]);
        Assert.Equal(2, f.Table().Count);
        Assert.True((bool)f.Table()["chrome"]["memLow"]!);
        Assert.Equal(("chrome", "Google Chrome", true, true), ((string)r["row"]!["key"]!, (string)r["row"]!["label"]!, (bool)r["row"]!["set"]!["memLow"]!, (bool)r["row"]!["remembered"]!));
        Assert.Equal(new[] { QKey, "chrome" }, f.Stored.Select(x => (string?)x!["key"]));
        Assert.True(Ok(await f.Set("chrome", "{\"cpuCap\":50}", ",\"remember\":false")));     // this session only
        Assert.Equal(50, (int)f.Table()["chrome"]["cpuCap"]!);
        Assert.Equal(QKey, (string?)Assert.Single(f.Stored)!["key"]);
        Assert.True(Ok(await f.Do("remember", "{\"key\":\"chrome\",\"on\":true}")));
        Assert.Equal((50, true), ((int)f.Stored[1]!["set"]!["cpuCap"]!, (bool)f.Stored[1]!["set"]!["memLow"]!));
        await f.Set("chrome", "{\"cpuCap\":0}");
        Assert.True(Ok(await f.Set("chrome", "{\"memLow\":false}")));                          // all normal: no rule
        Assert.Equal(QKey, Assert.Single(f.Table()).Key);
        Assert.Single(f.Stored);
        Assert.Equal("There is nothing set for this app to remember", Why(await f.Do("remember", "{\"key\":\"chrome\",\"on\":true}")));
    });

    [Theory]
    [InlineData("svchost", "{\"eco\":true}", "Windows protects this process")]
    [InlineData("mantlenative", "{\"eco\":true}", "This is Mantle")]
    [InlineData("nope", "{\"eco\":true}", AppPowerFeature.Gone)]
    [InlineData("chrome", "{\"priority\":\"realtime\"}", "Mantle never raises an app above “Above normal”: it could freeze the PC")]
    [InlineData("chrome", "{\"gpuPref\":\"performance\"}", "This PC has one graphics processor, so there is nothing to choose between")]
    [InlineData("chrome", "7", "Mantle didn’t understand that change")]
    public void A_refused_change_sends_nothing(string key, string change, string why) => T(async time =>
    {
        var f = await new F(time).Install();
        int n = f.Rig.Platform.Calls.Count();
        var r = await f.Set(key, change);
        Assert.False(Ok(r));
        Assert.Equal(why, Why(r));
        Assert.Equal(n, f.Rig.Platform.Calls.Count());
        Assert.Empty(f.Live.Rules);
    });

    [Fact]
    public void Two_quick_changes_both_land_and_a_refused_one_does_not_undo_the_other() => T(async time =>
    {
        var f = await new F(time, saved: SavedQuartz()).Install();
        Assert.All(await Task.WhenAll(f.Set("chrome", "{\"eco\":true}"), f.Set(QKey, "{\"memLow\":true}")), r => Assert.True(Ok(r)));
        Assert.True((bool)f.Table()["chrome"]["eco"]!);
        Assert.True((bool)f.Table()[QKey]["memLow"]! && (bool)f.Table()[QKey]["eco"]!);
        int turn = 0;
        f.Refuse = (v, _) => v == "apppower.rules" && turn++ == 0;
        var two = await Task.WhenAll(f.Set("chrome", "{\"cpuCap\":10}"), f.Set("chrome", "{\"memLow\":true}"));
        Assert.Equal(new[] { false, true }, two.Select(Ok));
        Assert.Equal(new AppPowerSet(Eco: true, MemLow: true), f.Live.Rules["chrome"].Set);
        Assert.Equal((0, true), ((int)f.Table()["chrome"]["cpuCap"]!, (bool)f.Table()["chrome"]["memLow"]!));
    });

    [Fact]
    public void A_change_the_helper_did_not_take_is_not_kept() => T(async time =>
    {
        var f = await new F(time, saved: SavedQuartz()).Install();
        f.Refuse = (v, _) => v == "apppower.rules";
        var r = await f.Set("chrome", "{\"eco\":true}");
        Assert.Equal((false, AppPowerFeature.NoAnswer), (Ok(r), Why(r)));
        Assert.False((bool)r["row"]!["set"]!["eco"]!);
        Assert.False(f.Live.Rules.ContainsKey("chrome"));
        r = await f.Set(QKey, "{\"cpuCap\":10}");
        Assert.Equal(25, (int)r["row"]!["set"]!["cpuCap"]!);
        Assert.Equal(0, f.Store.Writes);
        r = await f.On("reset", QKey);
        Assert.False(Ok(r));
        Assert.True(f.Live.Rules.ContainsKey(QKey));
    });

    [Fact]
    public void What_Windows_refused_is_on_the_row_and_a_later_push_updates_it() => T(async time =>
    {
        var f = new F(time) { Denied = "[{\"access\":\"admin\",\"n\":6}]" };
        await f.Install();
        await f.Set(QKey, "{\"eco\":true}");
        Assert.Equal("Windows didn’t let Mantle change 6 of Quartz’s processes: they run as administrator", (string?)f.Row()["deny"]);
        f.Rig.Platform.Raise("apppower", new JsonObject { ["status"] = new JsonArray(new JsonObject { ["key"] = QKey, ["applied"] = 0, ["denied"] = JsonNode.Parse(f.Denied) }) }.ToJsonString());
        await F.Settle();
        Assert.Equal("Windows didn’t let Mantle change Quartz: it runs as administrator", (string?)f.Row()["deny"]);
        f.Rig.Platform.Raise("apppower", "{\"error\":true,\"reason\":\"the watcher missed a pass\"}");
        await F.Settle();
        Assert.True(f.Rig.Logged("the watcher missed a pass"));
        Assert.Equal("Windows didn’t let Mantle change Quartz: it runs as administrator", (string?)f.Row()["deny"]);
    });

    [Fact]
    public void Free_up_memory_says_what_it_freed_or_why_not() => T(async time =>
    {
        var f = await new F(time).Install();
        var r = await f.On("trim", "chrome");
        Assert.Equal((true, "Freed 412 MB", 412 * MB), (Ok(r), (string?)r["text"], (long)r["freed"]!));
        var sent = f.Rig.Platform.Calls.Last();
        Assert.Equal(("apppower.trim", TimeSpan.FromSeconds(8)), (sent.Verb, sent.Timeout));
        Assert.Equal(new JsonObject { ["match"] = new JsonObject { ["exe"] = "chrome", ["path"] = Chrome } }.ToJsonString(), f.Sent("apppower.trim").Single().ToJsonString());
        f.Trim = "{\"ok\":true,\"n\":3,\"before\":1000,\"after\":2000,\"denied\":[]}";
        Assert.Equal("Nothing more to free right now", (string?)(await f.On("trim", "chrome"))["text"]);
        f.Trim = "{\"ok\":true,\"n\":0,\"before\":0,\"after\":0,\"denied\":[{\"access\":\"admin\",\"n\":2}]}";
        Assert.Equal("Windows didn’t let Mantle change Google Chrome: it runs as administrator", Why(await f.On("trim", "chrome")));
        int n = f.Rig.Platform.Calls.Count();
        Assert.Equal("Windows protects this process", Why(await f.On("trim", "svchost")));
        Assert.Equal(AppPowerFeature.Gone, Why(await f.On("trim", "nope")));
        Assert.Equal(n, f.Rig.Platform.Calls.Count());
    });

    const string TwoGpus = "{\"ok\":true,\"gpus\":2,\"gpuLow\":false,\"gpuLowWhy\":\"Windows only lets administrators change graphics priority\",\"gpuPref\":true}";
    static string[] Prefs(F f) => f.Sent("apppower.gpupref").Select(a => (string)a["pref"]!).ToArray();

    [Fact]
    public void A_graphics_preference_is_written_by_path_kept_on_the_rule_and_goes_with_it() => T(async time =>
    {
        var f = new F(time) { Caps = TwoGpus };
        await f.Install();
        Assert.Equal("Windows only lets administrators change graphics priority", Why(await f.Set("chrome", "{\"gpuLow\":true}")));
        var r = await f.Set("chrome", "{\"gpuPref\":\"saving\"}");
        Assert.True(Ok(r));
        Assert.Equal("saving", (string?)r["row"]!["set"]!["gpuPref"]);
        Assert.Equal(new JsonObject { ["path"] = Chrome, ["pref"] = "saving" }.ToJsonString(), f.Sent("apppower.gpupref").Single().ToJsonString());
        Assert.False(f.Table()["chrome"].ContainsKey("gpuPref"));
        r = await f.On("reset", "chrome");
        Assert.True(Ok(r));
        Assert.Equal(new[] { "saving", "default" }, Prefs(f));
        Assert.Equal("default", (string?)r["row"]!["set"]!["gpuPref"]);
        Assert.Empty(f.Live.Rules);
        Assert.Empty(f.Stored);
        f.Live.Remember("odd", new("odd", null, "Odd"));
        Assert.Equal("Mantle couldn’t find where this app lives, so it can’t set its graphics preference", Why(await f.Set("odd", "{\"gpuPref\":\"saving\"}")));
    });

    [Fact]
    public void A_graphics_preference_goes_back_when_the_rest_is_refused_and_a_refused_one_keeps_the_rule() => T(async time =>
    {
        var f = new F(time) { Caps = TwoGpus };
        await f.Install();
        await f.Set("chrome", "{\"gpuPref\":\"saving\"}");
        f.Refuse = (v, _) => v == "apppower.rules";
        Assert.False(Ok(await f.Set("chrome", "{\"gpuPref\":\"performance\"}")));
        Assert.Equal(new[] { "saving", "performance", "saving" }, Prefs(f));
        Assert.False(Ok(await f.On("forget", "chrome")));
        Assert.Equal(new[] { "default", "saving" }, Prefs(f)[^2..]);
        Assert.Equal("saving", f.Live.Rules["chrome"].Set.GpuPref);
        f.Refuse = (v, _) => v == "apppower.gpupref";
        int tables = f.Sent("apppower.rules").Count;
        foreach (var r in new[] { await f.Do("resetAll"), await f.On("reset", "chrome"), await f.Set("chrome", "{\"gpuPref\":\"default\"}") }) Assert.Equal(AppPowerFeature.NoAnswer, Why(r));
        Assert.Equal(tables, f.Sent("apppower.rules").Count);
        Assert.Equal("saving", (string?)Assert.Single(f.Stored)!["set"]!["gpuPref"]);
    });

    [Fact]
    public void Settings_lists_removes_and_puts_back() => T(async time =>
    {
        var f = await new F(time, saved: new JsonNode?[] { SavedQuartz(), SavedChrome() }).Install();
        var r = await f.Do("rules");
        var listed = r["rules"]!.AsArray();
        Assert.Equal((true, false), ((bool)r["on"]!, (bool)r["test"]!));
        Assert.Equal(new[] { ("Google Chrome", "Memory limit 1 GB", true), ("Quartz", "Efficiency mode, CPU limit 25%", true) },
            listed.Select(x => ((string)x!["label"]!, (string)x["summary"]!, (bool)x["remembered"]!)));
        r = await f.On("forget", "chrome");
        Assert.True(Ok(r));
        Assert.Single(r["rules"]!.AsArray());
        Assert.False(f.Table().ContainsKey("chrome"));
        Assert.Single(f.Stored);
        r = await f.Do("restoreRules", new JsonObject { ["rules"] = new JsonArray(listed[0]!.DeepClone()) }.ToJsonString());
        Assert.Equal((true, 1), (Ok(r), (int)r["restored"]!));
        Assert.Equal(1024 * MB, (long)f.Table()["chrome"]["memCap"]!);
        Assert.Equal(2, f.Stored.Count);
        r = await f.Do("resetAll");
        Assert.True(Ok(r));
        Assert.Equal(2, r["removed"]!.AsArray().Count);
        Assert.Empty(f.Table());
        Assert.Empty(f.Stored);
        r = await f.Do("restoreRules", new JsonObject { ["rules"] = r["removed"]!.DeepClone() }.ToJsonString());
        Assert.Equal((true, 2), (Ok(r), (int)r["restored"]!));
        Assert.Equal(2, f.Table().Count);
        Assert.Equal(2, f.Stored.Count);
        r = await f.Do("restoreRules", "{\"rules\":[{\"exe\":\"svchost\",\"set\":{\"eco\":true}},{\"exe\":\"lsass\",\"set\":{\"cpuCap\":5}}]}");
        Assert.Equal("There was nothing to put back", Why(r));
        Assert.Equal("That rule is already gone", Why(await f.On("forget", "nothing")));
    });

    [Fact]
    public void A_session_only_rule_comes_back_as_one_and_a_graphics_preference_comes_back_with_its_rule() => T(async time =>
    {
        var f = new F(time) { Caps = TwoGpus };
        await f.Install();
        await f.Set("chrome", "{\"gpuPref\":\"saving\"}", ",\"remember\":false");
        var row = (await f.Do("rules"))["rules"]![0]!.DeepClone();
        await f.On("forget", "chrome");
        Assert.True(Ok(await f.Do("restoreRules", new JsonObject { ["rules"] = new JsonArray(row) }.ToJsonString())));
        Assert.Equal(new[] { "saving", "default", "saving" }, Prefs(f));
        Assert.False(f.Live.Rules["chrome"].Remember);
        Assert.Empty(f.Stored);
    });

    [Fact]
    public void A_rule_that_could_not_be_saved_works_and_says_so() => T(async time =>
    {
        var f = await new F(time).Install();
        f.Store.FailWrites = "disk full";
        var r = await f.Set("chrome", "{\"eco\":true}", ",\"remember\":false");
        Assert.Equal((true, AppPowerFeature.NotSaved), (Ok(r), Why(r)));
        Assert.True(f.Rig.Logged("saving the rules failed"));
        r = await f.Do("remember", "{\"key\":\"chrome\",\"on\":true}");
        Assert.Equal((false, AppPowerFeature.NotSaved, false), (Ok(r), Why(r), (bool)r["row"]!["remembered"]!));
    });

    [Fact]
    public void Turned_off_every_app_goes_back_to_Windows_and_on_again_the_rules_return() => T(async time =>
    {
        var f = await new F(time, saved: SavedQuartz()).Install();
        f.Host.TrySetEnabled("apppower", false, "test");
        await F.Settle();
        Assert.Empty(f.Table());
        Assert.Same(Sample, f.Live.Decorate(Sample));
        foreach (var verb in new[] { "remember", "trim", "reset", "forget", "resetAll", "restoreRules" }) Assert.Equal(AppPowerFeature.Off, Why(await f.On(verb, QKey)));
        Assert.Equal(AppPowerFeature.Off, Why(await f.Set(QKey, "{\"cpuCap\":10}")));
        var list = await f.Do("rules");
        Assert.False((bool)list["on"]!);
        Assert.Single(list["rules"]!.AsArray());
        f.Host.TrySetEnabled("apppower", true, "test");
        await F.Settle();
        Assert.Equal(QKey, Assert.Single(f.Table()).Key);
        Assert.Equal("Quartz", (string?)f.Row()["label"]);
        await f.Host.StopAllAsync("quit");
        Assert.Same(Sample, f.Live.Decorate(Sample));
        Assert.NotEmpty(f.Table());         // quitting leaves the apps as they are
    });

    [Fact]
    public void A_table_nobody_took_is_shown_and_tried_again() => T(async time =>
    {
        var f = new F(time, saved: SavedQuartz()) { Refuse = (_, _) => true };
        await f.Install();
        Assert.False(f.Health!.Value.Ok);
        Assert.DoesNotMatch(Jargon, f.Health.Value.Reason!);
        Assert.True(f.Rig.Logged("graphics controls stay hidden"));
        for (int i = 0; i < 6; i++) { time.AdvanceMs(5000); await F.Settle(); }
        Assert.Equal(4, f.Sent("apppower.rules").Count);     // three more tries, then it waits for the helper or a change
        Assert.Contains(AppPowerFeature.NoAnswer, f.Health!.Value.Reason);
        f.Refuse = (_, _) => false;
        await f.Ready();
        Assert.True(f.Health!.Value.Ok);
        Assert.Equal(1, f.Live.Caps.Gpus);
        time.AdvanceMs(60000);
        await F.Settle();
        Assert.Equal(5, f.Sent("apppower.rules").Count);
    });

    [Fact]
    public void Apps_that_kept_their_limits_after_turning_it_off_are_said_and_tried_again() => T(async time =>
    {
        var f = await new F(time, saved: SavedQuartz()).Install();
        f.Refuse = (v, _) => v == "apppower.rules";
        f.Host.TrySetEnabled("apppower", false, "test");
        await F.Settle();
        Assert.False(f.Health!.Value.Ok);
        f.Refuse = (_, _) => false;
        time.AdvanceMs(5000);
        await F.Settle();
        Assert.Empty(f.Table());
        Assert.True(f.Health!.Value.Ok);
    });

    /// Only the one live shell may write: a test run, and a run that is neither, only ask.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Any_run_but_the_live_shell_only_sends_dry_runs(bool test, bool live) => T(async time =>
    {
        var f = new F(time, test, live: live, burner: test ? null : "mpburn-x1", saved: SavedQuartz()) { Caps = TwoGpus };
        await f.Install();
        var r = await f.Set("chrome", "{\"eco\":true}");
        Assert.Equal((true, true, true, true), (Ok(r), (bool)r["dryRun"]!, (bool)r["row"]!["test"]!, (bool)r["row"]!["set"]!["eco"]!));
        await f.Set("mpburn-x1", "{\"eco\":true}");
        await f.Set("chrome", "{\"gpuPref\":\"saving\"}");
        Assert.Equal("Test run: nothing was freed", (string?)(await f.On("trim", "chrome"))["text"]);
        foreach (var x in new[] { await f.On("reset", "chrome"), await f.On("forget", QKey), await f.Do("resetAll") }) Assert.True(Ok(x) && (bool)x["dryRun"]!);
        f.Host.TrySetEnabled("apppower", false, "test");
        await F.Settle();
        Assert.All(f.Rig.Platform.Calls.Where(c => c.Verb != "apppower.caps"), c => Assert.Contains("\"dryRun\":true", c.ArgsJson));
        Assert.True((bool)(await f.Do("rules"))["test"]!);
    });

    [Fact]
    public void A_live_run_sends_no_dry_run() => T(async time =>
    {
        var f = await new F(time, live: true, saved: SavedQuartz()).Install();
        await f.Set("chrome", "{\"eco\":true}");
        await f.On("trim", "chrome");
        Assert.All(f.Rig.Platform.Calls, c => Assert.DoesNotContain("dryRun", c.ArgsJson));
        Assert.False((bool)(await f.Do("rules"))["test"]!);
    });

    [Fact]
    public void A_test_run_changes_only_its_own_throwaway_app() => T(async time =>
    {
        var f = await new F(time, test: true, burner: "mpburn-x1", saved: SavedQuartz("{\"eco\":true}")).Install();
        Assert.Empty(f.Table());
        Assert.Single(f.Table(dry: true));
        Assert.True((bool)f.Row()["test"]!);
        Assert.Null((await f.Set("mpburn-x1", "{\"cpuCap\":25}"))["dryRun"]);
        Assert.Equal("mpburn-x1", Assert.Single(f.Table()).Key);
        Assert.Equal(2, f.Table(dry: true).Count);
        Assert.True((bool)(await f.Set("chrome", "{\"eco\":true}"))["dryRun"]!);
        Assert.Equal("mpburn-x1", Assert.Single(f.Table()).Key);
        await f.On("trim", "chrome");
        Assert.True(F.IsDry(f.Sent("apppower.trim").Last()));
    });

    [Fact]
    public void Autos_rules_are_sent_with_the_users() => T(async time =>
    {
        var f = await new F(time).Install();
        f.Live.SetAuto(new JsonNode?[] { SavedChrome("{\"eco\":true}") });
        await F.Settle();
        Assert.True((bool)f.Table()["chrome"]["eco"]!);
        f.Live.SetAuto(null);
        await F.Settle();
        Assert.Empty(f.Table());
    });

    [Fact]
    public void Every_refusal_is_plain_words() => T(async time =>
    {
        var f = new F(time) { Refuse = (_, _) => true };
        await f.Install();
        foreach (var r in new[] { await f.Set("chrome", "{\"eco\":true}"), await f.On("trim", "chrome"), await f.Set("x", "{}"), await f.On("reset", "gone") })
        {
            Assert.False(Ok(r));
            Assert.DoesNotMatch(Jargon, Why(r)!);
        }
        foreach (var (answer, words) in new[] { ("this instance is PASSIVE", AppPowerFeature.TestOnly), ("0x80070005", AppPowerFeature.NotDone) })
        {
            f.Rig.Platform.Handle("apppower.trim", _ => PlatformReply.Fail(PlatformOutcome.Failed, answer));
            Assert.Equal(words, Why(await f.On("trim", "chrome")));
        }
    });

    [Fact]
    public void Before_the_helper_is_up_a_change_says_it_is_starting() => T(async time =>
    {
        var f = await new F(time, saved: SavedChrome()).Install(ready: false);
        Assert.Equal("Mantle’s helper is starting. Try again in a moment", Why(await f.Set("chrome", "{\"eco\":true}")));
        Assert.Empty(f.Sent("apppower.rules"));
        Assert.False(f.Live.Rules["chrome"].Set.Eco);
        Assert.Same(Sample, f.Live.Decorate(Sample));      // the meters stay as they were
        await f.Ready();
        Assert.True(f.Table().ContainsKey("chrome"));
    });

    [Fact]
    public void Freeing_part_of_an_app_says_both_what_was_freed_and_what_was_refused() => T(async time =>
    {
        var f = await new F(time).Install();
        f.Trim = $"{{\"ok\":true,\"n\":3,\"before\":{600 * MB},\"after\":{188 * MB},\"denied\":[{{\"access\":\"admin\",\"n\":2}}]}}";
        var r = await f.On("trim", "chrome");
        Assert.Equal((true, "Freed 412 MB", "Windows didn’t let Mantle change 2 of Google Chrome’s processes: they run as administrator"), (Ok(r), (string?)r["text"], Why(r)));
    });

    [Fact]
    public void A_saved_rule_has_the_fields_the_old_Mantle_reads() => T(async time =>
    {
        var f = await new F(time).Install();
        await f.Set("chrome", "{\"cpuCap\":25}");
        var rule = (JsonObject)f.Stored.Single()!;
        Assert.Equal(new[] { "key", "exe", "path", "label", "set", "at" }, rule.Select(p => p.Key));
        Assert.Matches("^[0-9]{13}$", rule["at"]!.ToJsonString());      // whole milliseconds, as Date.now() writes them
        Assert.Equal("{\"eco\":false,\"priority\":null,\"cpuCap\":25,\"memLow\":false,\"memCap\":0,\"gpuLow\":false,\"gpuPref\":\"default\"}", rule["set"]!.ToJsonString());
    });

    [Fact]
    public void An_undo_puts_back_two_hundred_rules_at_most_and_a_key_has_a_limit() => T(async time =>
    {
        var f = await new F(time).Install();
        var many = new JsonArray(Enumerable.Range(0, 201).Select(i => (JsonNode?)Saved("tool" + i, null, "Tool " + i, "{\"eco\":true}")).ToArray());
        Assert.Equal(200, (int)(await f.Do("restoreRules", new JsonObject { ["rules"] = many }.ToJsonString()))["restored"]!);
        Assert.False(f.Live.Rules.ContainsKey("tool200"));
        string Key(int n) => "electron|" + new string('k', n - 9);
        f.Live.Remember(Key(1200), new("electron", Quartz, "Quartz", "ok", 1));
        f.Live.Remember(Key(1201), new("electron", Quartz, "Quartz", "ok", 1));
        Assert.True(Ok(await f.On("trim", Key(1200))));
        Assert.Equal(AppPowerFeature.Gone, Why(await f.On("trim", Key(1201))));
    });

    [Fact]
    public void Why_graphics_priority_is_missing_goes_to_the_log_with_its_code_and_to_the_row_without() => T(async time =>
    {
        var f = new F(time) { Caps = "{\"ok\":true,\"gpus\":1,\"gpuLow\":false,\"gpuLowWhy\":\"Windows only lets administrators change graphics priority\",\"gpuLowCode\":\"0xC0000061\",\"gpuPref\":false}" };
        await f.Install();
        Assert.True(f.Rig.Logged("graphics priority is not available here (Windows status 0xC0000061)"));
        Assert.Equal("Windows only lets administrators change graphics priority", Why(await f.Set("chrome", "{\"gpuLow\":true}")));
    });

    [Fact]
    public void The_Settings_page_shows_what_the_feature_answers() => T(async time =>
    {
        var f = await new F(time, saved: new JsonNode?[] { SavedQuartz(), SavedChrome() }).Install();
        await f.Set("chrome", "{\"eco\":true}", ",\"remember\":false");
        var road = new FakeRoad().Answer("apppower.rules", (await f.Do("rules")).ToJsonString());
        using var t = PageTest.Open("apppower", AppPowerPage.Page, road);
        Assert.Equal(new[] { "Google Chrome: Efficiency mode, Memory limit 1 GB · Only until Mantle restarts", "Quartz: Efficiency mode, CPU limit 25%" },
            t["apppower.rules"].Items.Select(i => i.Item.Label + ": " + i.Item.Help));
        Assert.False(t["apppower.reset"].Disabled || t.Has("apppower.off") || t.Has("apppower.test"));
    });

    /// <summary>The helper's log goes to Mantle's log: its App power files have no line that writes to it, nor to any other
    /// output. What a rule finds goes back as an answer, by the rule's key.</summary>
    [Fact]
    public void The_helpers_App_power_code_has_no_line_that_logs_APW_078()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sidecar", "AppPower.cs"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var writes = new Regex(@"\bLog\s*\(|\bConsole\.|\bTrace\.|\bDebug\.|\bEventLog\b|\bFile\.(Write|Append|Create|Open)|\bStreamWriter\b|\bstderr\b", RegexOptions.IgnoreCase);
        var files = Directory.GetFiles(Path.Combine(dir!.FullName, "sidecar"), "AppPower*.cs");
        Assert.True(files.Length >= 2, "only " + files.Length + " App power files");
        foreach (string f in files) Assert.DoesNotMatch(writes, File.ReadAllText(f));
        // it would see one: the helper's own log call, by its real name
        Assert.Matches(writes, File.ReadAllText(Path.Combine(dir.FullName, "sidecar", "AltTab.cs")));
        // the one event text it makes up itself holds the kind of error only
        string code = File.ReadAllText(files.Single(f => Path.GetFileName(f) == "AppPower.cs"));
        Assert.Contains("\"the App power watcher hit \" + ex.GetType().Name + \"; it carries on\"", code);
    }
}
