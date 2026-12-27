using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// The look-sync promises look-sync.test.js leaves out (no JS test names them): which events count, one road for every
/// read and write, a damaged file nobody can move, a theme set twice, a record another writer moved. Temp folders only.
public class LookSyncFinishTests
{
    static LookSync Mk(string dir, string app, ConcurrentQueue<string>? trace = null, int debounce = 30) => new(new LookSyncOptions {
        App = app, Dir = dir, Files = new SafeFile(WriteGate.Scratch(dir)), DebounceMs = debounce, CorruptRetryMs = 60,
        RetryDelays = new[] { 5, 10, 20 }, Trace = trace == null ? null : trace.Enqueue,
    });
    static JsonObject Read(string d) => (JsonObject)JsJson.Parse(File.ReadAllText(Path.Combine(d, "look.json")))!;
    static async Task Until(Func<bool> ok, string what, int ms = 6000)
    {
        for (long end = Environment.TickCount64 + ms; !ok(); await Task.Delay(10))
            if (Environment.TickCount64 > end) throw new Xunit.Sdk.XunitException("timed out waiting for " + what);
    }

    [Fact]
    public async Task Only_look_json_counts_and_a_burst_is_read_once()
    {
        using var t = new TestDir("lf"); var d = t.Path;
        var trace = new ConcurrentQueue<string>();
        using var s = Mk(d, "helm", trace, debounce: 200);
        s.Start();
        await Until(() => File.Exists(Path.Combine(d, "look.json")), "the seed");
        await Until(() => trace.Contains("debounce fired"), "the seed's own event");
        await Task.Delay(400); await s.WhenIdle();
        trace.Clear();
        foreach (var n in new[] { "look.json.tmp-1", "still-1.jpg", "look.json.bad-2026" }) File.WriteAllText(Path.Combine(d, n), "x");
        await Until(() => trace.Any(x => x.Contains("bad-2026")), "the other files' events");
        await Task.Delay(500);
        Assert.DoesNotContain("debounce fired", trace);
        Assert.DoesNotContain(trace, x => x.StartsWith("check read", StringComparison.Ordinal));
        string same = File.ReadAllText(Path.Combine(d, "look.json"));
        for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(d, "look.json"), same);
        await Until(() => trace.Contains("debounce fired"), "the burst's one read");
        await Task.Delay(500);
        Assert.True(trace.Count(x => x == "event look.json") >= 2, "the burst was not a burst");
        Assert.Equal(1, trace.Count(x => x == "debounce fired"));
    }

    [Fact]
    public async Task Every_read_and_publish_runs_in_turn_and_waiting_checks_are_one()
    {
        using var t = new TestDir("lf"); var d = t.Path;
        var trace = new ConcurrentQueue<string>();
        using var s = Mk(d, "helm", trace);
        s.Start();
        await s.WhenIdle();
        trace.Clear();
        var pubs = Enumerable.Range(0, 6).Select(i => s.PublishAsync("accent", new JsonObject { ["hue"] = i * 10 })).ToArray();
        for (int i = 0; i < 20; i++) s.Refresh();   // all asked while the publishes wait their turn
        var done = await Task.WhenAll(pubs);
        Assert.All(done, x => Assert.True(x.Ok, x.Reason));
        await s.WhenIdle();
        Assert.Equal(50, (double)Read(d)["look"]!["accent"]!["v"]!["hue"]!);   // in the order they were asked
        Assert.True(trace.Count(x => x.StartsWith("check read", StringComparison.Ordinal)) < 5, "20 asks were not folded: " + string.Join(" | ", trace));
    }

    [Fact]
    public async Task A_damaged_file_that_cannot_be_moved_aside_is_said_and_left_as_it_is()
    {
        using var t = new TestDir("lf"); var d = t.Path;
        string f = Path.Combine(d, "look.json"); const string torn = "{\"schema\":1,\"rev\":3,\"lo";
        File.WriteAllText(f, torn);
        var said = new ConcurrentQueue<LookStatus>(); int applied = 0;
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) {   // another app holds it: no rename
            using var s = Mk(d, "mantle");
            s.Status += said.Enqueue; s.Apply += _ => applied++;
            s.Start();
            await Until(() => said.Any(x => x.State == "corrupt"), "the damaged state");
            await s.WhenIdle();
            Assert.Matches(@"^Shared look file is damaged \(.+\) and couldn't be moved aside; using this app's own look$", said.Last().Reason);
            Assert.Equal("corrupt", s.CurrentStatus().State);
        }
        Assert.Equal(0, applied);
        Assert.Equal(torn, File.ReadAllText(f));
        Assert.Single(Directory.GetFiles(d));
    }

    [Fact]
    public async Task A_theme_goes_out_once_with_a_higher_rev_and_the_same_mode_again_writes_nothing()
    {
        using var t = new TestDir("lf"); var d = t.Path;
        string mode = "dark"; var log = new ListLog(); string look = t.File("look-sync");
        using var stores = new Stores(d, new SafeFile(WriteGate.Scratch(d)), log);
        using var host = new LookHost(stores.Open("look-sync.json"), new LookSyncOptions { App = "mantle", Dir = look, Files = new SafeFile(WriteGate.Scratch(d)) },
            new LookTheme(() => mode, () => mode == "light" ? "light" : "dark", m => { mode = m; return null; }), log);
        host.Start();
        await host.Sync.WhenIdle();
        double before = (double)Read(look)["rev"]!;
        mode = "light"; await host.ThemeChangedAsync("light");
        var doc = Read(look);
        Assert.Equal(("light", "mantle"), ((string)doc["look"]!["theme"]!["v"]!, (string)doc["look"]!["theme"]!["by"]!));
        Assert.True((double)doc["look"]!["theme"]!["rev"]! > before);
        string text = File.ReadAllText(Path.Combine(look, "look.json"));
        await host.ThemeChangedAsync("light");
        await host.Sync.WhenIdle();
        Assert.Equal(text, File.ReadAllText(Path.Combine(look, "look.json")));
    }

    [Fact]
    public async Task A_switch_that_cannot_be_saved_says_it_goes_back()
    {
        using var t = new TestDir("lf"); var d = t.Path;
        File.WriteAllText(t.File("look-sync.json"), "{}");
        var log = new ListLog();
        using var stores = new Stores(d, new SafeFile(WriteGate.Scratch(d)), log);
        using var host = new LookHost(stores.Open("look-sync.json"), new LookSyncOptions { App = "mantle", Dir = t.File("look-sync"), Files = new SafeFile(WriteGate.Scratch(d)) },
            new LookTheme(() => "dark", () => "dark", _ => null), log);
        JsonObject off;
        using (new FileStream(t.File("look-sync.json"), FileMode.Open, FileAccess.Read, FileShare.Read)) off = await host.SetSyncAsync(JsonValue.Create(false));
        Assert.True((bool)off["ok"]!);
        Assert.False((bool)off["sync"]!["on"]!);
        Assert.Matches(@"^Off now, but mantle's own copy of the look could not be saved \(.+\), so it goes back at the next start$", (string)off["note"]!);
    }

    [Fact]
    public async Task Look_get_has_every_part_and_each_change_is_told()
    {
        using var t = new TestDir("lf"); var d = t.Path; var log = new ListLog();
        using var stores = new Stores(d, new SafeFile(WriteGate.Scratch(d)), log);
        using var host = new LookHost(stores.Open("look-sync.json"), new LookSyncOptions { App = "mantle", Dir = t.File("look-sync"), Files = new SafeFile(WriteGate.Scratch(d)) },
            new LookTheme(() => "dark", () => "dark", _ => null), log);
        var v = host.View();
        Assert.Equal(new[] { "ok", "theme", "sync", "glass", "glassLook", "glassBoth", "ranges", "accent", "desktop", "windows", "lock", "guard" }, v.Select(x => x.Key));
        Assert.Equal(new[] { "on", "state", "text", "reason", "recovered", "rev", "by", "at" }, ((JsonObject)v["sync"]!).Select(x => x.Key));
        var why = new ConcurrentQueue<string>();
        using var sub = host.OnChange(c => why.Enqueue(c.Why));
        await host.SetAccentAsync(JsonValue.Create(210));
        Assert.Contains("accent", why);
        host.SetDesktop((JsonObject)JsJson.Parse("{\"desktop\":{\"ok\":true,\"text\":\"made up\"},\"windows\":{\"ok\":null,\"text\":\"x\"}}")!);
        Assert.Contains("desktop", why);
        Assert.Equal("made up", (string)host.View()["desktop"]!["text"]!);
    }

    [Fact]
    public async Task A_desktop_record_moved_on_disk_is_told_and_no_record_has_its_words()
    {
        using var t = new TestDir("lf"); var d = t.Path;
        using var follower = Mk(d, "mantle"); using var writer = Mk(d, "mantle");
        Assert.Null(follower.CurrentDesktop().Record);
        follower.Start();
        await follower.WhenIdle();
        Assert.Equal("Mantle hasn't shared a desktop wallpaper yet", follower.CurrentDesktop().Reason);
        var told = new TaskCompletionSource<LookDesktop>(TaskCreationOptions.RunContinuationsAsynchronously);
        follower.Desktop += x => { if (x.Record != null) told.TrySetResult(x); };
        var w = await writer.PublishDesktopAsync((JsonObject)JsJson.Parse("{\"ok\":true,\"reason\":null,\"id\":\"p1\",\"title\":\"Lake\",\"type\":\"picture\",\"still\":\"C:\\\\made-up\\\\still-1.jpg\"}")!);
        Assert.True(w.Ok, w.Reason);
        var got = await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("p1", (string)got.Record!["id"]!);
    }
}
