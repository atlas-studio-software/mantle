using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Mantle.Core.Features.TaskView;
using Mantle.Core.Lifecycle;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Logging;

/// <summary>PKG-049: the cloud stage `opens` (native/tools/opens.ps1) reads the app's own "opened" lines and judges them.</summary>
public class OpenTimesTests
{
    const string T = "12:00:00.123 " + MantleLog.Prefix;

    // one open told by OpenTiming, on a clock this moves: shown 12, painted 40, rows 95 (or none within the wait)
    static void Timed(ILogSink log, bool warm, bool loading = false, bool rows = true)
    {
        long now = 0;
        var t = new OpenTiming(log.Line, () => now);
        void At(double ms) => now = (long)(ms * Stopwatch.Frequency / 1000);
        t.Start(0, warm, "a second instance (test)", loading: loading, test: true);
        At(12); t.Shown();
        At(20); t.Frame(() => true);
        At(40); t.Frame(() => true);
        At(95); if (rows) t.Rows(); else t.TimedOut(() => true);
    }

    /// <summary>The first cloud run read none of 115 opens: the log puts its own prefix before the surface's name, and the
    /// lines of these tests had none. So here every surface's line goes through the real log, and its file is what is read.</summary>
    [Fact]
    public void Every_surface_s_open_is_read_from_the_file_the_app_s_log_writes()
    {
        using var d = new TestDir("opens");
        string file = d.File("mantle-native.log");
        using (var log = new MantleLog(file, new LogOptions { Say = _ => { } }))
        {
            Assert.True(log.Start("===== mantle-native start x pid 1: --test"));
            ILogSink Of(string surface) => new PrefixedLog(log, surface);
            foreach (string s in new[] { "settings", "taskmgr", "notes", "launcher", "clipboard", "clips" }) Timed(Of(s), warm: false);
            Timed(Of("settings"), warm: true, loading: true);
            // these two features make their line in place; ProjectFeatureTests and FilesOpenTests hold its words
            Of("files").Line("opened (warm) via a second instance (test): shown 12 ms, painted 40 ms");
            Of("project").Line("opened (cold) via a second instance (test): shown 12, painted 40, interactive 95 ms");
            Of("taskview").Line(TaskViewRules.OpenedLine(new TaskViewSession(3, "Win+Tab") { Cold = true, PaintedMs = 40, ShownMs = 42, KeyboardMs = 12, ListFrom = "read in 4 ms" }));
            // an open that has no time is still an open
            Timed(Of("notes"), warm: true, rows: false);
            Of("taskview").Line(TaskViewRules.OpenedLine(new TaskViewSession(4, "Win+Tab")));
            // the other lines near an open are none
            Of("clips").Line("opened (clips.open)");
            Of("taskmgr").Line("opened (taskmgr.open)");
            Of("files").Line("window opened (1 open): test mode");
            log.Line("mantle: test-surface show:settings: ok: ");
        }

        var read = File.ReadAllLines(file).Select(OpenTimes.Parse).OfType<OpenLine>().ToArray();
        var good = read.Where(o => o.Problem == null).Select(o => (o.Surface, o.Warm, o.Painted, o.Usable)).ToArray();
        Assert.Equal(new (string, bool, double?, double?)[] {
            ("settings", false, 40, 95), ("taskmgr", false, 40, 95), ("notes", false, 40, 95), ("launcher", false, 40, 95),
            ("clipboard", false, 40, 95), ("clips", false, 40, 95), ("settings", true, 40, 95),
            ("files", true, 40, null), ("project", false, 40, 95), ("taskview", false, 40, null),
        }, good);
        Assert.Equal(new[] { ("notes", true, "its first rows have no time"), ("taskview", true, "its first frame has no time") },
            read.Where(o => o.Problem != null).Select(o => (o.Surface, o.Warm, o.Problem!)).ToArray());
    }

    [Theory]
    [InlineData("settings: opened (cold) via a test: shown 12, painted 40, interactive 95 ms", "settings", false, 40d, 95d)]
    [InlineData("taskmgr: opened (warm, still loading) via a test (test: invisible): shown 3, painted 21, interactive 60 ms", "taskmgr", true, 21d, 60d)]
    [InlineData("files: opened (warm) via a second instance (test): shown 40 ms, painted 100 ms", "files", true, 100d, null)]
    [InlineData("project: opened (cold) via Win+P: shown 9, painted 33, interactive 41 ms; it could not take the keyboard, so click a choice", "project", false, 33d, 41d)]
    [InlineData("taskview: #3: opened (warm) via Win+Tab: painted 38 ms, shown 42 ms, keyboard 12 ms; list 4 ms, 5 windows", "taskview", true, 38d, null)]
    public void Every_surface_s_own_line_is_read(string line, string surface, bool warm, double painted, double? usable)
    {
        foreach (string head in new[] { T, "2026-01-02 " + T })
        {
            var o = OpenTimes.Parse(head + line);
            Assert.NotNull(o);
            Assert.Equal((surface, warm, painted, usable), (o!.Surface, o.Warm, o.Painted!.Value, o.Usable));
            Assert.Null(o.Problem);
        }
    }

    [Theory]
    [InlineData("settings: opened (cold) via a test, but it is NOT on screen (hidden, minimised or closed before its first frame): shown 12 ms")]
    [InlineData("settings: opened (cold) via a test: shown 12 ms, painted unknown (no frame within 5000 ms)")]
    [InlineData("notes: opened (warm) via a test: shown 12, painted 30, interactive unknown (rows not drawn within 3 s) ms")]
    [InlineData("files: opened (cold) via a test: shown -, painted -; the window did not come")]
    [InlineData("project: opened (cold) via a test: shown ?, painted ?, interactive 41 ms")]
    public void An_open_without_a_time_is_a_problem_and_never_left_out(string line) => Assert.NotNull(OpenTimes.Parse(T + line)!.Problem);

    [Theory]
    [InlineData("files: window opened (1 open): test mode")]
    [InlineData("mantle: test-surface show:settings: ok: ")]
    [InlineData("settings: closed (a test)")]
    [InlineData("")]
    public void Other_lines_are_no_open(string line) => Assert.Null(OpenTimes.Parse(T + line));

    [Fact]
    public void The_line_the_app_writes_today_is_the_line_that_is_read()
    {
        // OpenTiming itself, on a clock the test moves
        long now = 0;
        var log = new List<string>();
        var t = new OpenTiming(log.Add, () => now);
        void At(double ms) => now = (long)(ms * Stopwatch.Frequency / 1000);
        t.Start(0, warm: false, "a test");
        At(10); t.Shown();
        At(20); t.Frame(() => true);
        At(30); t.Frame(() => true);
        At(80); t.Rows();
        var o = OpenTimes.Parse(T + "notes: " + Assert.Single(log))!;
        Assert.Equal(("notes", false, 30d, 80d), (o.Surface, o.Warm, o.Painted!.Value, o.Usable!.Value));
        Assert.Null(o.Problem);
    }

    [Fact]
    public void The_quantile_is_electron_s_nearest_rank()
    {
        var v = new double[] { 5, 1, 4, 2, 3 };
        Assert.Equal((3d, 5d), (OpenTimes.Quantile(v, .5), OpenTimes.Quantile(v, .95)));
        Assert.Equal(3, OpenTimes.Quantile(new double[] { 1, 2, 3, 4 }, .5));   // floor(1.5 + .5) = 2: the third
        Assert.Equal(7, OpenTimes.Quantile(new double[] { 7 }, .95));
    }

    static OpenLine Took(string surface, bool warm, double painted, double? usable = null) => new() { Surface = surface, Warm = warm, Painted = painted, Usable = usable };

    [Fact]
    public void A_tighter_limit_is_told_and_only_the_ceiling_fails()
    {
        var r = OpenTimes.Report(new[] { "settings" }, new[] { Took("settings", false, 700, 1000), Took("settings", true, 60, 140) });
        Assert.Equal("OPENS settings cold: 1 open; painted p50 700, p95 700 (limit 400: OVER); usable p50 1000, p95 1000; slowest 1000 ms", r[0]);
        Assert.Equal("OPENS settings warm: 1 open; painted p50 60 (limit 50: OVER), p95 60 (limit 100: under); usable p50 140, p95 140 (limit 150: under); slowest 140 ms", r[1]);
        Assert.StartsWith("OPENS: ok (1 surfaces, 2 opens, none over 1000 ms; 2 tighter limits over", r[^1]);

        r = OpenTimes.Report(new[] { "settings" }, new[] { Took("settings", false, 700, 1001), Took("settings", true, 40, 50) });
        Assert.Contains("OVER THE CEILING", r[0]);
        Assert.Equal("OPENS: FAILED (settings cold took 1001 ms)", r[^1]);
    }

    [Fact]
    public void A_surface_that_did_not_come_or_was_not_measured_fails()
    {
        var r = OpenTimes.Report(new[] { "files", "notes" }, new[] { Took("files", true, 30), OpenTimes.Missing("files", true, "no line within 10 s") });
        Assert.Contains("2 opens; painted p50 30", r[0]);
        Assert.Contains("1 did not come: no line within 10 s", r[0]);
        Assert.Equal("OPENS: FAILED (files warm: 1 of 2 did not come (no line within 10 s); notes was not measured)", r[^1]);
        Assert.Equal(1, r.Count(l => l.StartsWith("OPENS: ", StringComparison.Ordinal)));
    }
}
