using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Mantle.Core.Platform;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// Lane quit-stowed (EM t_65616e): what threw while the app was leaving. CI run 46723713771 (QuitExitTests cycle 2) died
/// 0xC000027B (STATUS_STOWED_EXCEPTION) right after "exit: asked the app loop to end", with no dump, no last-chance line
/// and no WinUI UnhandledException: WinUI fail-fasts a stowed error during its teardown without raising that event. A
/// stowed error that started in managed code (a handler XAML called, an awaited continuation) is THROWN first, so from the
/// moment the exit begins every first-chance exception is written here, with its type, HRESULT and the stack
/// that threw it, straight to the log file (LastChance.WriteLine: flushed per line, so a process that dies a millisecond
/// later still leaves it). At most <see cref="MaxLines"/> lines; no file names, no paths (the stack keeps method names
/// only; a path in a message becomes &lt;path&gt;); the log's own scrubber runs on top. Any thread; never throws.
/// </summary>
public static class ExitTrace
{
    public const int MaxLines = 30, MaxFrames = 14, MaxMessage = 240;

    static int _armed, _said;
    [ThreadStatic] static bool _inside;

    static readonly Regex InFile = new(@"\s+in\s+.+?:line\s+\d+", RegexOptions.Compiled);
    static readonly Regex PathLike = new(@"(?:[A-Za-z]:[\\/]|\\\\|/(?:Users|home|tmp)/)[^\s""'<>|;,()]*", RegexOptions.Compiled);
    // the runtime's own dispatch frames and this class: not the code that threw
    static readonly string[] Skip = { "System.Runtime.EH.", "System.Runtime.ExceptionServices.", "System.AppDomain.", "Mantle.Core.Lifecycle.ExitTrace." };

    public static bool Armed => Volatile.Read(ref _armed) == 1;

    /// From now on, every first-chance exception of this process is written (once; later calls do nothing).
    public static void Arm(string why)
    {
        if (Interlocked.Exchange(ref _armed, 1) == 1) return;
        try {
            LastChance.WriteLine("exit: tracing every error thrown from here on (" + OneLine(why, MaxMessage) + "; at most " + MaxLines + " lines)");
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        } catch (Exception) { /* never in the exit's way */ }
    }

    static void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (_inside) return;   // an error inside this handler is never traced again (no recursion)
        _inside = true;
        try {
            int n = Interlocked.Increment(ref _said);
            if (n > MaxLines) return;
            LastChance.WriteLine(Line(n, Environment.CurrentManagedThreadId, e.Exception, Frames(new StackTrace(1, false).ToString())) + (n == MaxLines ? " (the last traced line)" : ""));
        } catch (Exception) { /* the trace never breaks the exit */ }
        finally { _inside = false; }
    }

    /// "exit: thrown #n on thread t: Type (0xHRESULT)[: Mantle's own words]; at frame | frame | ...".
    public static string Line(int n, int thread, Exception ex, string frames)
    {
        var sb = new StringBuilder("exit: thrown #").Append(n).Append(" on thread ").Append(thread).Append(": ").Append(ex.GetType().FullName);
        if (ex.HResult != 0) sb.Append(" (0x").Append(ex.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)).Append(')');
        sb.Append(Own(ex));
        if (ex.InnerException is { } inner) sb.Append("; inner ").Append(inner.GetType().FullName).Append(Own(inner));
        sb.Append("; at ").Append(frames.Length == 0 ? "(no stack)" : frames);
        return sb.ToString();
    }

    /// A StackTrace's text as "frame | frame | ..." (at most <see cref="MaxFrames"/>): method names only, the runtime's
    /// dispatch frames dropped, every " in file:line n" and any path removed.
    public static string Frames(string stackText)
    {
        var frames = (stackText ?? "").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Select(l => l.StartsWith("at ", StringComparison.Ordinal) ? l[3..] : l)
            .Where(l => !Skip.Any(s => l.StartsWith(s, StringComparison.Ordinal)))
            .Select(l => NoPaths(InFile.Replace(l, "")))
            .Take(MaxFrames)
            .ToArray();
        return string.Join(" | ", frames);
    }

    /// Any path-looking word becomes "&lt;path&gt;" (a message can carry a file's full name).
    public static string NoPaths(string s) => PathLike.Replace(s ?? "", "<path>");

    static string Own(Exception e) => PlatformWords.Own(e) is { } w ? ": " + NoPaths(OneLine(w, MaxMessage)) : "";

    static string OneLine(string? s, int max)
    {
        string t = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    /// Tests only: unhook and forget.
    public static void ResetForTests()
    {
        if (Interlocked.Exchange(ref _armed, 0) == 1) AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        Interlocked.Exchange(ref _said, 0);
    }
}
