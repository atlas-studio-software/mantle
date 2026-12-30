using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// A DispatcherQueueTimer that only a local variable knows can be collected before it fires: its work never runs and
/// nothing says so (docs/lanes/flakes.md, section 5). Read as source (no WinUI in this project), over every CreateTimer()
/// in Mantle.App: the timer goes into a field or a caller's slot, into a collection, or its own Tick names it. Work that is
/// done once and that nobody needs to stop goes through HeldTimer.Once, which holds itself.
public class HeldTimerScanTests
{
    /// Methods that make a timer and hand it back: every caller puts the answer in a field. File, how many, who holds them.
    static readonly (string File, int Count, string Why)[] HandedBack =
    {
        ("Surfaces/Desktop/DesktopSurface.cs", 1, "Timer(): _recheckT, _soonT, _burstT, _clockT, _statsT, _mcT, _reportT"),
        ("Surfaces/TopBar/TopBarSurface.Drift.cs", 1, "Once(): _driftT, _driftRetryT"),
        ("Surfaces/Wallpapers/WallpapersSurface.Grid.cs", 1, "MakePicT(): _picT"),
    };

    static readonly Regex Make = new(@"\bCreateTimer\(\)");

    /// Every CreateTimer() and whether something holds the timer it makes.
    static List<(string File, int Line, bool Held)> Timers(IEnumerable<(string File, string Code)> sources)
    {
        var all = new List<(string, int, bool)>();
        foreach (var (file, code) in sources)
            foreach (Match m in Make.Matches(code))
                all.Add((file, code.Take(m.Index).Count(c => c == '\n') + 1, Held(code, m.Index)));
        return all;
    }

    static bool Held(string code, int at)
    {
        int from = code.LastIndexOfAny(new[] { ';', '{', '}' }, at) + 1;
        string statement = code[from..at];
        var to = Regex.Match(statement, @"(?<name>\w+)\s*(?:\?\?)?=(?![=>])[^=]*$");   // the last one: "var t = _t = q.CreateTimer()" is in _t
        if (!to.Success) return false;
        string name = to.Groups["name"].Value;
        if (!Regex.IsMatch(statement, @"\b(?:var|DispatcherQueueTimer\??)\s+" + name + @"\s*=")) return true;   // a field, or a slot of the caller's

        int next = Make.Match(code, at + 1) is { Success: true } n ? n.Index : code.Length;
        string after = code[at..Math.Min(next, at + 1500)];
        return Regex.IsMatch(after, @"\.Add\(" + name + @"\)|\w\[" + name + @"\]\s*=(?!=)|(?<!\bvar\s+)\b\w+\]?\s*=\s*" + name + ";")
            || Regex.IsMatch(TickBody(after, name), @"\b" + name + @"\b");
    }

    /// The text of the timer's own Tick handler, "" when it is not a block written in place.
    static string TickBody(string after, string name)
    {
        var tick = Regex.Match(after, @"\b" + name + @"\.Tick \+= \([^)]*\) =>\s*\{");
        if (!tick.Success) return "";
        int start = tick.Index + tick.Length, depth = 1, i = start;
        for (; i < after.Length && depth > 0; i++) depth += after[i] == '{' ? 1 : after[i] == '}' ? -1 : 0;
        return after[start..i];
    }

    [Fact]
    public void Every_timer_is_held_while_it_waits()
    {
        var timers = Timers(UiTimerExitTests.Sources());
        Assert.True(timers.Count >= 50, $"only {timers.Count} CreateTimer() found under Mantle.App (50 expected at least): the pattern no longer matches");
        var loose = timers.Where(t => !t.Held).GroupBy(t => t.File).ToDictionary(g => g.Key, g => g.ToList());
        var bad = loose.Where(f => f.Value.Count != HandedBack.FirstOrDefault(h => h.File == f.Key).Count)
            .SelectMany(f => f.Value.Select(t => $"{t.File}:{t.Line}")).ToList();
        Assert.True(bad.Count == 0, "timers that nothing holds, so they may never fire (use HeldTimer.Once, or keep them in a field):\n" + string.Join("\n", bad));
        foreach (var h in HandedBack) Assert.True(loose.ContainsKey(h.File), $"{h.File} no longer hands a timer back: take it off the list");
    }

    [Theory]
    [InlineData(false, "void A() { var t = q.CreateTimer(); t.Tick += (x, _) => { x.Stop(); Work(); }; t.Start(); }")]
    [InlineData(false, "void A() { DispatcherQueueTimer t = q.CreateTimer(); t.Tick += (_, _) => { if (a == b) { Work(); } }; t.Start(); }")]
    [InlineData(false, "void A() { q.CreateTimer().Start(); }")]
    [InlineData(false, "void A() { var t = q.CreateTimer(); t.Tick += (_, _) => { Work(); }; t.Start(); } void B() { var t = _b = q.CreateTimer(); _all.Add(t); }", 0)]
    [InlineData(true, "void A() { var t = q.CreateTimer(); t.Tick += (_, _) => { t.Stop(); Work(); }; t.Start(); }")]
    [InlineData(true, "void A() { var t = _t = q.CreateTimer(); t.Tick += (_, _) => { Work(); }; t.Start(); }")]
    [InlineData(true, "void A() { if (_t == null) _t = q.CreateTimer(); _t.Start(); }")]
    [InlineData(true, "void A() { _t ??= q.CreateTimer(); _t.Start(); }")]
    [InlineData(true, "void A(ref DispatcherQueueTimer? slot) { var t = q.CreateTimer(); slot = t; t.Tick += (_, _) => { Work(); }; }")]
    [InlineData(true, "void A() { var t = q.CreateTimer(); t.Tick += OnTick; _all.Add(t); t.Start(); }")]
    [InlineData(true, "void A() { var t = q.CreateTimer(); t.Tick += OnTick; _off[t] = () => { }; return t; }")]
    public void The_scan_tells_a_held_timer_from_a_loose_one(bool held, string code, int which = 0)
        => Assert.Equal(held, Timers(new[] { ("Made/Up.cs", code) })[which].Held);

    /// The helper holds the timer before it starts, and lets go before the work runs.
    [Fact]
    public void The_helper_holds_first_and_lets_go_before_the_work()
    {
        string code = UiTimerExitTests.Sources().Single(s => s.File == "Shell/Timers/HeldTimer.cs").Code;
        Assert.Matches(@"s_waiting\.Add\(h\);\s*h\._t!\.Start\(\);", code);
        Assert.Matches(@"var then = _then;\s*Dispose\(\);\s*then\?\.Invoke\(\);", code);
        Assert.Matches(@"_t = null;\s*_then = null;\s*s_waiting\.Remove\(this\);\s*t\.Stop\(\);", code);
    }
}
