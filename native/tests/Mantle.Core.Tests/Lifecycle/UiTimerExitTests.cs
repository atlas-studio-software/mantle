using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// Lane timer-sweep (EM t_ddb965), after BarClockExitTests: WinUI drains the UI queue after Application.Exit, timers
/// included (DispatcherQueueTimer::TimerCallback under DispatcherQueueController::ShutdownQueue), so a timer tick that
/// touches a closed window dies 0xC000027B. Read as source (no WinUI in this project), over EVERY timer tick in
/// Mantle.App (DispatcherQueueTimer, DispatcherTimer and the small wrappers): the first thing each tick does is return
/// when the UI exit gate is closed, and the bar stops its own timers when it closes.
public class UiTimerExitTests
{
    public const string Gate = "if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;";

    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string AppDir => Path.Combine(NativeDir(), "src", "Mantle.App");
    static string Strip(string code) => Regex.Replace(code, @"//[^\r\n]*", "");

    internal static IEnumerable<(string File, string Code)> Sources() => Directory.EnumerateFiles(AppDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
        .Select(f => (Path.GetRelativePath(AppDir, f).Replace('\\', '/'), Strip(File.ReadAllText(f))));

    static readonly Regex TickAdd = new(@"\.Tick \+= (?:\((?<args>[^)]*)\) =>(?<rest>[\s\S]{0,240})|(?<name>\w+);)");

    /// Every tick handler in Mantle.App and whether it checks the gate first: "file:line handler -> ok|NO".
    public static List<(string Where, bool Ok)> Ticks(IEnumerable<(string File, string Code)> sources)
    {
        var all = new List<(string, bool)>();
        var gateFirst = new Regex(@"^\s*\{\s*" + Regex.Escape(Gate));
        foreach (var (file, code) in sources)
            foreach (Match m in TickAdd.Matches(code))
            {
                int line = code.Take(m.Index).Count(c => c == '\n') + 1;
                bool ok;
                string what;
                if (m.Groups["name"].Success)
                {
                    string name = m.Groups["name"].Value;
                    what = name;
                    var body = Regex.Match(code, @"void " + Regex.Escape(name) + @"\([^)]*\)\s*(?<b>\{[\s\S]{0,240})");
                    ok = body.Success && gateFirst.IsMatch(body.Groups["b"].Value);
                }
                else
                {
                    what = "(" + m.Groups["args"].Value + ") => ...";
                    ok = gateFirst.IsMatch(m.Groups["rest"].Value);
                }
                all.Add(($"{file}:{line} {what}", ok));
            }
        return all;
    }

    [Fact]
    public void Every_ui_timer_tick_returns_at_once_once_the_exit_began()
    {
        var ticks = Ticks(Sources());
        // the sweep's own count on ca5dfb0b: 39 tick handlers in 28 files; fewer found means this check lost its way
        Assert.True(ticks.Count >= 39, $"only {ticks.Count} timer ticks found under Mantle.App (39 expected at least): the pattern no longer matches");
        var bad = ticks.Where(t => !t.Ok).Select(t => t.Where).ToList();
        Assert.True(bad.Count == 0, $"{bad.Count} of {ticks.Count} UI timer ticks do not start with \"{Gate}\":\n" + string.Join("\n", bad));
    }

    [Fact]
    public void A_closed_bar_stops_all_its_own_timers()
    {
        string bar = Strip(File.ReadAllText(Path.Combine(AppDir, "BarWindow.xaml.cs")));
        var closed = Regex.Match(bar, @"\n\s*Closed \+= \(_, _\) => \{(?<body>[^\r\n]*)\};");
        Assert.True(closed.Success, "no block Closed handler in BarWindow's constructor");
        Assert.Contains("StopUiTimers();", closed.Groups["body"].Value);
        string all = string.Join("\n", Sources().Where(s => s.File.StartsWith("Surfaces/Bar/", StringComparison.Ordinal) || s.File == "BarWindow.xaml.cs").Select(s => s.Code));
        var stop = Regex.Match(all, @"void StopUiTimers\(\)\s*\{(?<b>[^}]*)\}");
        Assert.True(stop.Success, "no StopUiTimers() in the bar");
        foreach (var f in new[] { "_burst", "_dragSettle", "_dragBeat", "_orderFailClear", "_flyDwell", "_flyLeave", "_flyWatch", "_flyRebuild", "_flyReady" })
            Assert.Contains(f + "?.Stop();", stop.Groups["b"].Value);
    }
}
