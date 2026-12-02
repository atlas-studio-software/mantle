using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// The LastChance log file is one static file: the tests that arm it never run beside any other test. Run 46835383855
/// (and the WDE's 46834549842) lost one of ExitTraceTests' 30 lines: other test threads threw while it was armed, so a
/// slot could be taken by a line that had not landed yet, or two appends could land on the same offset.
[CollectionDefinition(LastChanceFileCollection.Name, DisableParallelization = true)]
public sealed class LastChanceFileCollection { public const string Name = "LastChance file"; }

/// Lane exittrace-lock: many threads writing at once (ExitTrace writes from whichever thread threw). Each call opens
/// the file in Append mode, which seeks to the end ONCE at open, so two writers at the same moment can land on the same
/// offset and one line is lost or cut. Every line must land whole.
[Collection(LastChanceFileCollection.Name)]
public class LastChanceConcurrentTests
{
    [Fact]
    public void Lines_written_from_many_threads_at_once_all_land_whole()
    {
        const int threads = 8, each = 200;
        string dir = Path.Combine(Path.GetTempPath(), "mantle-lastchance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            LastChance.Arm(file, null);
            using var start = new Barrier(threads);
            var failed = 0;
            var workers = Enumerable.Range(0, threads).Select(t => new Thread(() => {
                start.SignalAndWait();
                for (int i = 0; i < each; i++)
                    if (!LastChance.WriteLine($"race t{t} #{i} " + new string('x', 40 + t))) Interlocked.Increment(ref failed);
            })).ToList();
            workers.ForEach(w => w.Start());
            workers.ForEach(w => w.Join());
            Assert.Equal(0, failed);
            var lines = File.ReadAllLines(file);
            var re = new Regex(@"^\d\d:\d\d:\d\d\.\d{3} mantle-native: race t(?<t>\d) #(?<i>\d+) (?<x>x+)$");
            var bad = lines.Where(l => !re.IsMatch(l) || re.Match(l).Groups["x"].Length != 40 + int.Parse(re.Match(l).Groups["t"].Value)).ToList();
            var seen = lines.Select(l => re.Match(l)).Where(m => m.Success).Select(m => m.Groups["t"].Value + "#" + m.Groups["i"].Value).ToHashSet();
            Assert.True(lines.Length == threads * each && bad.Count == 0 && seen.Count == threads * each,
                $"{lines.Length} lines for {threads * each} writes, {bad.Count} cut or mixed, {seen.Count} distinct; first bad: {bad.FirstOrDefault() ?? "(none)"}");
        } finally {
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
