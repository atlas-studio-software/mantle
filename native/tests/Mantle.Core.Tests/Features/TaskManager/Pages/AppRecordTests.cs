using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Pages;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// Mantle's own app history. Port of Electron's lib/features/_taskmgr-history.test.js, with the same made-up programs.
public sealed class AppRecordTests
{
    private const double T0 = 1_793_188_800_000, Min = 60_000;
    private const string Pad = @"C:\Program Files\WindowsApps\Made.Up.Notepad_1.0.0.0_x64__8wekyb3d8bbwe\notepad.exe";

    private static string Born(double ms) => ((ms + 11644473600000) * 10000).ToString("0");
    private static TaskProc P(int pid, string file, double cpuSec, double? born = null, int session = 1, string? path = null) =>
        new(pid, 0, Born(born ?? T0 - 3_600_000), file, path ?? $@"C:\Apps\{file}", null, session, 0, (long)(cpuSec * 1e7), 0, 0, null);

    private static AppRecord Again(AppRecord r, double now) => AppRecord.Read(JsonNode.Parse(r.Write().ToJsonString()), now);
    private static double? Cpu(AppRecord r, string file) => r.Apps.FirstOrDefault(a => a.Key.EndsWith(file, StringComparison.Ordinal)).Value?.CpuSec;

    private static AppRecord TwoSamples()
    {
        var r = AppRecord.Read(null, T0);
        r.Add(new[] { P(100, "chrome.exe", 50), P(200, "svc.exe", 10), P(4, "System", 999, session: 0) }, T0);
        r.Add(new[] { P(100, "chrome.exe", 62), P(200, "svc.exe", 10.5), P(4, "System", 1200, session: 0), P(300, "notepad.exe", 3, T0 + 50_000, path: Pad) }, T0 + Min);
        return r;
    }

    [Fact]
    public void It_counts_only_from_the_first_sample_on()
    {
        var r = AppRecord.Read(null, T0);
        Assert.Equal((T0, 0, (string?)null, (double?)null), (r.Since, r.Apps.Count, r.Trouble, r.LastAt));
        r.Add(new[] { P(100, "chrome.exe", 50) }, T0);
        Assert.Empty(r.Apps);

        r = TwoSamples();
        Assert.Equal(12, Cpu(r, "chrome.exe"));
        Assert.Equal(3, Cpu(r, "notepad.exe"));     // it started since the last sample: all of its time
        Assert.Equal(3, r.Apps.Count);              // Windows' own session is not counted
        Assert.Equal((false, true), (AppRecord.IsPackaged(@"C:\Apps\chrome.exe"), AppRecord.IsPackaged(Pad)));
        Assert.Equal(Pad, r.Apps.Single(a => a.Key.EndsWith("notepad.exe", StringComparison.Ordinal)).Value.Path);

        // the number of a process that ended, on a new one
        r.Add(new[] { P(100, "chrome.exe", 1, T0 + 115_000) }, T0 + 2 * Min);
        Assert.Equal(13, Cpu(r, "chrome.exe"));
    }

    [Fact]
    public void It_goes_on_after_a_restart_and_starts_again_when_deleted()
    {
        var r = Again(TwoSamples(), T0 + 2 * Min);
        Assert.Equal((12, T0, T0 + Min), (Cpu(r, "chrome.exe"), r.Since, r.LastAt));
        r.Add(new[] { P(100, "chrome.exe", 63) }, T0 + 2 * Min);
        Assert.Equal(13, Cpu(r, "chrome.exe"));

        r.Clear(T0 + 3 * Min);
        r = Again(r, T0 + 3 * Min);
        Assert.Equal((0, T0 + 3 * Min), (r.Apps.Count, r.Since));
        // what was running at the delete counts only from there
        r.Add(new[] { P(100, "chrome.exe", 66) }, T0 + 4 * Min);
        Assert.Equal(3, Cpu(r, "chrome.exe"));
    }

    [Fact]
    public void Two_writers_do_not_count_a_second_twice()
    {
        var saved = TwoSamples().Write().ToJsonString();
        var page = AppRecord.Read(JsonNode.Parse(saved), T0 + 2 * Min);
        page.Add(new[] { P(100, "chrome.exe", 70) }, T0 + 2 * Min);
        var timer = Again(page, T0 + 2 * Min + 10);
        Assert.False(timer.Due(T0 + 2 * Min + 10));
        timer.Add(new[] { P(100, "chrome.exe", 70) }, T0 + 2 * Min + 10);
        Assert.Equal(20, Cpu(timer, "chrome.exe"));
    }

    [Fact]
    public void A_damaged_record_starts_again_and_says_so_for_a_day()
    {
        foreach (var bad in new[] { "\"x\"", "[]", "{}", """{"v":1,"since":"evil"}""", """{"v":2,"since":5}""", $$"""{"v":1,"since":{{T0 + 9e9}}}""" })
        {
            var r = AppRecord.Read(JsonNode.Parse(bad), T0);
            Assert.Equal((AppRecord.Damaged, T0, 0), (r.Trouble, r.Since, r.Apps.Count));
        }
        var again = AppRecord.Read(JsonNode.Parse("{}"), T0);
        Assert.Equal(AppRecord.Damaged, Again(again, T0 + Min).Trouble);
        Assert.Null(Again(again, T0 + 90_000_000).Trouble);

        // edited by hand: only what is in the right shape comes back
        var b = AppRecord.Read(JsonNode.Parse("""{"v":1,"since":1000,"lastAt":1000,"apps":{"a":{"name":"A","cpuSec":-5},"b":{"name":"B","cpuSec":2},"c":"x","d":{"name":"D"}},"seen":{"bad key":3,"7|8":9}}"""), T0);
        Assert.Equal("B", Assert.Single(b.Apps).Value.Name);
        Assert.Equal("""{"7|8":9}""", b.Write()["seen"]!.ToJsonString());
        Assert.Equal((1000d, (double?)null, (double?)null), (AppRecord.BornAt(Born(1000)), AppRecord.BornAt("x"), AppRecord.BornAt("0")));
    }

    [Fact]
    public void It_keeps_the_two_thousand_that_used_the_most()
    {
        var r = AppRecord.Read(null, T0);
        r.Add(Array.Empty<TaskProc>(), T0);
        r.Add(Enumerable.Range(1, 2005).Select(i => P(i, $"app{i}.exe", i, T0 + 1000)), T0 + Min);
        Assert.Equal(AppRecord.MaxApps, r.Apps.Count);
        Assert.Equal(((double?)null, 6d), (Cpu(r, @"\app5.exe"), Cpu(r, @"\app6.exe")));
    }

    // ------------------------------------------------------------------ while its page is not on screen

    private sealed class K
    {
        public JsonNode? Saved;
        public int Reads;
        public bool Up, Paused, Stopped, SaveFails, Throws;
        public Func<Task>? During;
        public readonly List<string> Log = new();
    }

    private static void Keep(Func<K, Func<double, Task>, Task> body) => HostLoop.Run(async (loop, time) =>
    {
        var k = new K();
        new HistoryKeeper
        {
            Clock = new HostClock(time), Load = () => k.Saved, Visible = () => k.Up, Paused = () => k.Paused, Stopped = () => k.Stopped, Log = k.Log.Add,
            Save = n => { if (!k.SaveFails) k.Saved = n; return new(!k.SaveFails); },
            Read = async () =>
            {
                k.Reads++;
                if (k.During is { } during) await during();
                if (k.Throws) throw new InvalidOperationException("made up");
                return new TaskSnapshot(1000, 4, 0, 0, new[] { P(100, "chrome.exe", k.Reads * 10) });
            },
        }.Start();
        await body(k, async minutes =>
        {
            for (var i = 0; i < minutes; i++) { time.Advance(TimeSpan.FromMinutes(1)); for (var n = 0; n < 6; n++) await Task.Yield(); }
        });
    });

    [Fact]
    public void Every_minute_with_the_window_up_and_every_five_without() => Keep(async (k, pass) =>
    {
        await pass(1);
        Assert.Equal(1, k.Reads);
        await pass(4);
        Assert.Equal(1, k.Reads);
        await pass(1);
        Assert.Equal(2, k.Reads);
        k.Up = true;
        await pass(3);
        Assert.Equal(5, k.Reads);
        Assert.Equal(40, k.Saved!["apps"]!.AsObject().Single().Value!["cpuSec"]!.GetValue<double>());
        k.Paused = true;
        await pass(3);
        Assert.Equal(5, k.Reads);
        k.Paused = false;
        await pass(1);
        Assert.Equal(6, k.Reads);
        k.Stopped = true;
        await pass(10);
        Assert.Equal(6, k.Reads);
        Assert.Empty(k.Log);
    });

    [Fact]
    public void A_failed_sample_is_in_the_log_and_the_next_one_still_comes() => Keep(async (k, pass) =>
    {
        k.Up = k.SaveFails = true;
        await pass(1);
        Assert.Contains("not saved", Assert.Single(k.Log));
        k.Throws = true;
        await pass(1);
        Assert.Contains("a sample failed (InvalidOperationException)", k.Log[1]);
        k.Throws = k.SaveFails = false;
        await pass(1);
        Assert.NotNull(k.Saved);
        // stopped while Windows was answering: nothing is written any more
        var before = k.Saved;
        k.During = () => { k.Stopped = true; return Task.CompletedTask; };
        await pass(1);
        Assert.Same(before, k.Saved);
    });

    [Fact]
    public void A_fault_that_stays_is_one_line_and_not_one_a_minute() => Keep(async (k, pass) =>
    {
        k.Up = k.SaveFails = true;
        await pass(30);
        Assert.Contains("not saved", Assert.Single(k.Log));
        k.Throws = true;                                    // another reason: news once
        await pass(30);
        Assert.Equal(2, k.Log.Count);
        k.Throws = k.SaveFails = false;
        await pass(1);
        k.SaveFails = true;                                 // it worked in between: news again
        await pass(30);
        Assert.Equal(3, k.Log.Count);
        Assert.Contains("not saved", k.Log[2]);
    });
}
