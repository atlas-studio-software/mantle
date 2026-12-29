using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Logging;

/// <summary>PKG-049: the cloud stage `opens` (native/tools/opens.ps1) reads the app's own "opened" lines and judges them.</summary>
public class OpenTimesTests
{
    const string T = "12:00:00.123 ";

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
