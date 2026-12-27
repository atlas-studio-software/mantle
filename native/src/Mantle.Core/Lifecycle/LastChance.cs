using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Mantle.Core.Platform;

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

    /// "exit: last-chance: <kind>[: <type>[: our own words]; at <frame> | <frame> | <frame>]" (one line, at most 3 frames).
    public static string Line(string kind, Exception? e, int frames = 3)
    {
        var sb = new StringBuilder("exit: last-chance: ").Append(kind);
        if (e == null) return sb.ToString();
        sb.Append(": ").Append(e.GetType().FullName).Append(Own(e));
        if (e.HResult != 0) sb.Append(" (0x").Append(e.HResult.ToString("X8", CultureInfo.InvariantCulture)).Append(')');
        var top = (e.StackTrace ?? "").Split('\n').Select(PlatformWords.Frame).Where(l => l.Length > 0).Take(frames).ToArray();
        sb.Append("; at ").Append(top.Length == 0 ? "(no stack)" : string.Join(" | ", top));
        if (e.InnerException is { } inner) sb.Append("; inner ").Append(inner.GetType().FullName).Append(Own(inner));
        return sb.ToString();
    }

    /// ": <words>" when Mantle wrote them itself (.NET's and Windows' text can hold a path or a name), else nothing.
    static string Own(Exception e) => PlatformWords.Own(e) is { } w ? ": " + OneLine(w) : "";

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
            // lane log-append (EM t_891472): an append-only handle and ONE WriteFile, written through to the disk, so the
            // line lands at the file's end whoever else writes it (MantleLog's own handle, another native process): a
            // FileStream in Append mode wrote at the length it read at open, and covered or was covered by a line written
            // in between (run 47277616930). The lock only keeps this process's lines in the order they were asked for.
            lock (WriteGate) {
                using var h = Mantle.Core.Logging.AppendFile.Open(file, writeThrough: true);
                Mantle.Core.Logging.AppendFile.Write(h, b);
            }
            return true;
        } catch (Exception) { return false; }
    }

    /// Tests only: forget the file and the kinds already said.
    public static void ResetForTests() { lock (Said) Said.Clear(); _file = null; _scrub = null; }
}
