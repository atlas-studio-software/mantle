using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// Lane quit-capture (EM t_21d774): the last words of a process that dies on its way out. CI run 46609759508 (rest test):
/// the app log ends at "exit: asked the app loop to end" with no "exit: the app loop ended", no exit-guard line and no
/// error: the process died inside the WinUI loop's teardown and said nothing. The app's last-chance hooks (AppDomain
/// UnhandledException, TaskScheduler UnobservedTaskException, ProcessExit, and WinUI's Application.UnhandledException once
/// the exit has begun) each write ONE "exit: last-chance: ..." line here.
/// Written straight to the app log FILE (opened, appended, flushed, closed each time), never through MantleLog: Main has
/// disposed that log by the time ProcessExit runs, and a dying process may not reach its next flush. Any thread; never
/// throws.
/// </summary>
public static class LastChance
{
    static string? _file;
    static Func<string, string>? _scrub;
    static readonly HashSet<string> Said = new(StringComparer.Ordinal);
    static readonly object WriteGate = new();

    /// The app log file and its scrubber (Program.Main, once the log exists).
    public static void Arm(string file, Func<string, string>? scrub) { _scrub = scrub; _file = file; }

    /// "exit: last-chance: <kind>[: <type>: <message>; at <frame> | <frame> | <frame>]" (one line, at most 3 frames).
    public static string Line(string kind, Exception? e, int frames = 3)
    {
        var sb = new StringBuilder("exit: last-chance: ").Append(kind);
        if (e == null) return sb.ToString();
        sb.Append(": ").Append(e.GetType().FullName).Append(": ").Append(OneLine(e.Message));
        if (e.HResult != 0) sb.Append(" (0x").Append(e.HResult.ToString("X8", CultureInfo.InvariantCulture)).Append(')');
        var top = (e.StackTrace ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(frames).ToArray();
        sb.Append("; at ").Append(top.Length == 0 ? "(no stack)" : string.Join(" | ", top));
        if (e.InnerException is { } inner) sb.Append("; inner ").Append(inner.GetType().FullName).Append(": ").Append(OneLine(inner.Message));
        return sb.ToString();
    }

    static string OneLine(string? s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

    /// Write the line, once per kind. False when nothing was written (said already, not armed, or the file refused).
    public static bool Write(string kind, Exception? e)
    {
        lock (Said) if (!Said.Add(kind)) return false;
        try { return WriteLine(Line(kind, e)); } catch (Exception) { return false; }
    }

    /// One line straight to the app log file (scrubbed, flushed), any number of times (ExitTrace's lines). False when not
    /// armed or the file refused; never throws.
    public static bool WriteLine(string text)
    {
        string? file = _file;
        if (file == null) return false;
        try {
            try { if (_scrub != null) text = _scrub(text); } catch (Exception) { /* the line as it was */ }
            string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " mantle-native: " + text + "\n";
            byte[] b = Encoding.UTF8.GetBytes(line);
            // One writer at a time: Append seeks to the end once, at open, so two threads here at once could land on the
            // same offset and one line would be lost (ExitTrace writes from whichever thread threw).
            lock (WriteGate) {
                using var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.WriteThrough);
                fs.Write(b, 0, b.Length);
                fs.Flush(true);
            }
            return true;
        } catch (Exception) { return false; }
    }

    /// Tests only: forget the file and the kinds already said.
    public static void ResetForTests() { lock (Said) Said.Clear(); _file = null; _scrub = null; }
}
