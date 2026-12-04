using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using Mantle.Core.Lifecycle;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// Lane log-append (EM t_891472, CEO t_7ff717): app-log lines were written ON TOP of each other. Run 47277616930
/// (uitest-inkflip-osd log :212-213): a second instance's LastChance line (105 bytes) covered the first 105 bytes of the
/// running app's "mantle: test-theme dark: ok" line, which the theme-flip UI tests wait for; the same in qs, more and osd,
/// and 20-29 torn lines per full ui run. Both writers opened the file for ordinary writing in Append mode, which only
/// seeks to the end: each write lands at the offset its own handle last saw (MantleLog's Seek(End) and LastChance's open
/// read the length, then write), so two writers in the same instant use the same offset. Every line must land whole, once.
[Collection(LastChanceFileCollection.Name)]
public class LogAppendRaceTests
{
    const int InProcess = 2000, PerProcess = 1500;

    [Fact]
    public void The_app_log_and_a_last_chance_writer_in_one_process_keep_every_line()
    {
        string dir = NewDir(), file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            using (var log = new MantleLog(file, new LogOptions { MaxBytes = long.MaxValue / 2 })) {
                Assert.True(log.Start("===== hammer start A"));
                LastChance.Arm(file, null);
                using var start = new Barrier(2);
                int refused = 0;
                var app = new Thread(() => { start.SignalAndWait(); for (int i = 0; i < InProcess; i++) log.Line(Line("Am", i)); });
                var last = new Thread(() => { start.SignalAndWait(); for (int i = 0; i < InProcess; i++) if (!LastChance.WriteLine(Line("Al", i))) Interlocked.Increment(ref refused); });
                app.Start(); last.Start();
                app.Join(); last.Join();
                Assert.Equal(0, refused);
            }
            string? why = Count(file, new[] { "Am", "Al" }, InProcess);
            Assert.True(why == null, why);
        } finally {
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Two_processes_logging_the_same_file_at_once_keep_every_line()
    {
        string exe = Hammer();
        string dir = NewDir(), file = Path.Combine(dir, "mantle-native.log"), go = Path.Combine(dir, "go");
        var procs = new List<Process>();
        try {
            foreach (var tag in new[] { "A", "B" }) {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                foreach (var a in new[] { file, tag, PerProcess.ToString(System.Globalization.CultureInfo.InvariantCulture), go }) psi.ArgumentList.Add(a);
                procs.Add(Process.Start(psi) ?? throw new InvalidOperationException("Mantle.LogHammer did not start"));
            }
            File.WriteAllText(go, "go");
            foreach (var p in procs) {
                Assert.True(p.WaitForExit(120_000), "a Mantle.LogHammer process did not finish in 120 s");
                string err = p.StandardError.ReadToEnd();
                Assert.True(p.ExitCode == 0, $"Mantle.LogHammer exit {p.ExitCode}: {err}");
            }
            string? why = Count(file, new[] { "Am", "Al", "Bm", "Bl" }, PerProcess);
            Assert.True(why == null, why);
        } finally {
            foreach (var p in procs) { try { if (!p.HasExited) p.Kill(); } catch (Exception) { } p.Dispose(); }
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// The same line as Mantle.LogHammer writes (tests/Mantle.LogHammer/Program.cs, LogHammerLine.Of).
    static string Line(string writer, int i) => "hammer " + writer + " " + i + " " + new string('x', 10 + i % 50);

    static readonly Regex Whole = new(
        @"^(\d{4}-\d\d-\d\d )?\d\d:\d\d:\d\d\.\d{3} (?:===== hammer start [AB]|mantle-native: hammer (?<w>[AB][ml]) (?<i>\d+) (?<x>x+))$",
        RegexOptions.CultureInvariant);

    /// Null when every line of <paramref name="file"/> is whole and every writer's 0..count-1 is there exactly once;
    /// else what is wrong, counted.
    static string? Count(string file, string[] writers, int count)
    {
        var lines = File.ReadAllLines(file);
        var torn = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var l in lines) {
            if (l.Length == 0) continue;   // the blank line MantleLog.Start writes between runs
            var m = Whole.Match(l);
            if (!m.Success) { torn.Add(l); continue; }
            if (!m.Groups["w"].Success) continue;   // a header
            int i = int.Parse(m.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (m.Groups["x"].Length != 10 + i % 50) { torn.Add(l); continue; }
            string id = m.Groups["w"].Value + " " + i;
            seen[id] = seen.TryGetValue(id, out int n) ? n + 1 : 1;
        }
        var want = writers.SelectMany(w => Enumerable.Range(0, count).Select(i => w + " " + i)).ToList();
        var missing = want.Where(id => !seen.ContainsKey(id)).ToList();
        var twice = seen.Where(kv => kv.Value > 1).Select(kv => kv.Key).ToList();
        if (torn.Count == 0 && missing.Count == 0 && twice.Count == 0) return null;
        static string Cut(string s) => s.Length > 90 ? s.Substring(0, 90) + "…" : s;
        return $"{lines.Length} lines in the file for {want.Count} writes: {torn.Count} not whole (first: {string.Join(" / ", torn.Take(3).Select(Cut))}); "
             + $"{missing.Count} of {want.Count} lines missing (first: {string.Join(", ", missing.Take(5))}); {twice.Count} there more than once";
    }

    static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-log-append-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    /// The helper exe this test project builds (ProjectReference, ReferenceOutputAssembly=false): the newest one.
    static string Hammer()
    {
        string bin = Path.Combine(NativeDir(), "tests", "Mantle.LogHammer", "bin");
        var found = Directory.Exists(bin)
            ? Directory.GetFiles(bin, "Mantle.LogHammer.exe", SearchOption.AllDirectories).OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault()
            : null;
        return found ?? throw new InvalidOperationException($"no Mantle.LogHammer.exe under {bin} (Mantle.Core.Tests references it, so dotnet test builds it)");
    }
}
