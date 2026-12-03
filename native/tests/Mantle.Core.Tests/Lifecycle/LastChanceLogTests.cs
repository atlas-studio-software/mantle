using System;
using System.IO;
using System.Linq;
using Mantle.Core.Lifecycle;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// Lane lastchance-lock: LastChance and ExitTrace write the app log FILE with their own handle while the app's MantleLog
/// still holds its own handle open. MantleLog's FileStream keeps its own position, so its next line landed on top of the
/// line LastChance had just appended: in run g_3caba1 none of the 11 app logs that reached the exit kept ExitTrace's
/// "exit: tracing every error thrown from here on" line (App.xaml.cs LeaveLoop arms it just before MantleLog writes again).
[Collection(LastChanceFileCollection.Name)]
public class LastChanceLogTests
{
    [Fact]
    public void A_last_chance_line_between_two_app_log_lines_stays_in_the_file()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-lastchance-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            using (var log = new MantleLog(file)) {
                Assert.True(log.Start("===== mantle-native start (test)"));
                log.Line("one: the app log, before");
                LastChance.Arm(file, null);
                Assert.True(LastChance.WriteLine("two: the last-chance line"));
                log.Line("three: the app log, after");
            }
            var lines = File.ReadAllLines(file);
            int one = Array.FindIndex(lines, l => l.EndsWith("mantle-native: one: the app log, before", StringComparison.Ordinal));
            int two = Array.FindIndex(lines, l => l.EndsWith("mantle-native: two: the last-chance line", StringComparison.Ordinal));
            int three = Array.FindIndex(lines, l => l.EndsWith("mantle-native: three: the app log, after", StringComparison.Ordinal));
            Assert.True(one >= 0 && two > one && three > two,
                $"one at {one}, two at {two}, three at {three}; the file: " + string.Join(" / ", lines));
        } finally {
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
