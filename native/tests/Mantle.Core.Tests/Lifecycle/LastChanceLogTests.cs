using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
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

    // Lane lastchance-end (CEO ruling: option A of work/lastchance-design-1203.md): MantleLog writes at the file's true
    // end under its own _gate; LastChance keeps its own handle and its own WriteGate and NEVER takes _gate. Facts 2-5.

    [Fact]
    public void After_a_last_chance_line_the_app_logs_size_is_the_files_length()
    {
        string dir = NewDir(), file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            using var log = new MantleLog(file);
            Assert.True(log.Start("===== mantle-native start (test)"));
            log.Line("one: the app log, before");
            LastChance.Arm(file, null);
            // longer than the app log's next line, so a write over it would leave the file longer than the log counts
            Assert.True(LastChance.WriteLine("two: a last-chance line that is longer than the app log line after it"));
            log.Line("three: short");
            Assert.Equal(SharedLength(file), log.Size);
        } finally {
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// An error thrown inside MantleLog.Write (the terminal echo, called under _gate) reaches ExitTrace, which writes it
    /// through LastChance on the same thread while _gate is held. LastChance must not wait for _gate (or route through
    /// MantleLog), so the write returns and both lines are in the file.
    [Fact]
    public void An_error_thrown_inside_the_app_logs_write_is_traced_and_the_write_still_returns()
    {
        string dir = NewDir(), file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            ExitTrace.ResetForTests();
            var o = new LogOptions { Echo = _ => throw new InvalidOperationException("the terminal is gone") };
            using var log = new MantleLog(file, o);
            Assert.True(log.Start("===== mantle-native start (test)"));
            LastChance.Arm(file, null);
            ExitTrace.Arm("the test asked");
            int tid = 0;
            var t = new Thread(() => { tid = Environment.CurrentManagedThreadId; log.Line("x"); }) { IsBackground = true };
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(5)), "log.Line did not return within 5 s");
            ExitTrace.ResetForTests();
            log.Dispose();
            var lines = File.ReadAllLines(file);
            Assert.Contains(lines, l => Regex.IsMatch(l, @" mantle-native: exit: thrown #\d+ on thread " + tid + @": System\.InvalidOperationException \(0x80131509\): the terminal is gone; at "));
            Assert.Contains(lines, l => l.EndsWith(" mantle-native: x", StringComparison.Ordinal));
        } finally {
            ExitTrace.ResetForTests();
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// A wedged app log (another thread holds _gate and does not come back) never stops a last-chance line.
    [Fact]
    public void A_last_chance_line_lands_while_another_thread_holds_the_app_logs_lock()
    {
        string dir = NewDir(), file = Path.Combine(dir, "mantle-native.log");
        using var inside = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        Thread? wedged = null;
        MantleLog? log = null;
        try {
            LastChance.ResetForTests();
            var o = new LogOptions { Echo = l => { if (l.EndsWith("wedged", StringComparison.Ordinal)) { inside.Set(); release.Wait(TimeSpan.FromSeconds(10)); } } };
            log = new MantleLog(file, o);
            Assert.True(log.Start("===== mantle-native start (test)"));
            LastChance.Arm(file, null);
            var app = log;
            wedged = new Thread(() => app.Line("wedged")) { IsBackground = true };
            wedged.Start();
            Assert.True(inside.Wait(TimeSpan.FromSeconds(5)), "the wedged thread never reached the echo");
            bool wrote = false;
            var last = new Thread(() => wrote = LastChance.WriteLine("last words while the app log is wedged")) { IsBackground = true };
            last.Start();
            Assert.True(last.Join(TimeSpan.FromSeconds(1)), "LastChance.WriteLine waited for the app log's lock");
            Assert.True(wrote);
            Assert.Contains(SharedLines(file), l => l.EndsWith(" mantle-native: last words while the app log is wedged", StringComparison.Ordinal));
        } finally {
            release.Set();   // before the log's Dispose, which waits for the lock the wedged thread holds
            wedged?.Join(TimeSpan.FromSeconds(5));
            log?.Dispose();
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// ProcessExit runs after Main disposed the app log: the line goes to the end, and nothing before it is touched.
    [Fact]
    public void A_last_chance_line_after_the_app_log_is_disposed_lands_at_the_end()
    {
        string dir = NewDir(), file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            using (var log = new MantleLog(file)) {
                Assert.True(log.Start("===== mantle-native start (test)"));
                log.Line("one: the app log");
                log.Line("two: the app log");
            }
            LastChance.Arm(file, null);
            Assert.True(LastChance.WriteLine("three: after the app log closed"));
            var lines = File.ReadAllLines(file).Where(l => l.Length > 0).ToArray();
            Assert.EndsWith(" ===== mantle-native start (test)", lines[0]);
            Assert.EndsWith(" mantle-native: one: the app log", lines[1]);
            Assert.EndsWith(" mantle-native: two: the app log", lines[2]);
            Assert.EndsWith(" mantle-native: three: after the app log closed", lines[3]);
            Assert.Equal(4, lines.Length);
        } finally {
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-lastchance-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// The file's length from a handle of its own (the directory entry can lag while another handle has it open).
    static long SharedLength(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return fs.Length;
    }

    /// The file's lines while another handle still has it open for writing.
    static string[] SharedLines(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
    }
}
