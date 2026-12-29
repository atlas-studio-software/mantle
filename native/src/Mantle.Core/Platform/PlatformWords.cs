using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Mantle.Core.Platform;

/// <summary>
/// Words the native build says where Electron says "run npm run build:sidecar" (deviation 6, revisited).
/// Native Mantle never builds the sidecar: it runs the Mantle.Sidecar.exe that sits next to
/// MantleNative.exe (the installed layout) or, in a checkout, sidecar\bin\Mantle.Sidecar.exe. So the fix
/// it names is getting a current exe into that place, in the user's terms.
/// </summary>
public static class PlatformWords
{
    public const string Rebuild =
        @"the Mantle.Sidecar.exe next to MantleNative.exe is older than this Mantle; reinstall native Mantle, or in a checkout rebuild the sidecar (sidecar\bin\Mantle.Sidecar.exe) and start again";

    public const string KeepsStopping =
        @"if it keeps stopping, reinstall native Mantle (or rebuild sidecar\bin\Mantle.Sidecar.exe in a checkout)";

    /// What the user reads when an ask threw inside Mantle. An exception's own text may hold a path, a title or a name.
    public const string Threw = "something went wrong in Mantle: try again in a moment";

    /// The answer for an ask that threw: <see cref="Threw"/> for the screen, the kind and code for the log.
    public static PlatformReply Fault(string verb, Exception e, Action<string>? log)
    {
        log?.Invoke($"{verb} threw in Mantle's own code: {Kind(e)}");
        return PlatformReply.Fail(PlatformOutcome.Failed, Threw);
    }

    /// <summary>
    /// Why something failed, in words for the screen. Mantle's own words stay as they are (<see cref="ISaid"/>); anything else
    /// is said by what kind of fault it is, never in the exception's text. The kind and codes of those go to <see cref="Unsaid"/>.
    /// </summary>
    public static string Why(Exception? e, [CallerMemberName] string at = "")
    {
        e = Bare(e);
        if (e is ISaid && !string.IsNullOrWhiteSpace(e.Message)) return e.Message;
        Tell(e, at);
        return e switch
        {
            null => "no reason was given",
            OperationCanceledException => "it was stopped before it finished",
            TimeoutException => "it took too long",
            UnauthorizedAccessException => Refused,
            FileNotFoundException or DirectoryNotFoundException => Gone,
            HttpRequestException => "there was no answer over the network",
            JsonException or FormatException or InvalidDataException => "it is damaged or not in the form Mantle expects",
            OutOfMemoryException => "the PC has too little memory free",
            Win32Exception w => Windows(w.NativeErrorCode),
            // Windows' own codes travel in an HRESULT as 0x8007xxxx
            _ when ((uint)e.HResult & 0xFFFF0000) == 0x80070000 && (e is IOException or COMException) => Windows(e.HResult & 0xFFFF),
            IOException => "the file could not be read or written",
            _ => Fell,
        };
    }

    /// Windows' reason for an error code, in plain words: ours for the common ones, else the text Windows keeps for that code.
    public static string Windows(int code) => code switch
    {
        0 => "Windows gave no reason",
        2 or 3 => Gone,
        5 => Refused,
        32 or 33 => "another program is using it",
        39 or 112 => "the disk is full",
        193 or 216 => "it is not something this PC can run",
        1155 => "no app is set to open it",
        1223 => "it was cancelled",
        _ => new Win32Exception(code).Message.Trim().TrimEnd('.'),
    };

    const string Refused = "Windows refused access", Gone = "it is not there", Fell = "something went wrong in Mantle";

    /// Where a JSON text stops making sense; the message quotes the text itself.
    public static string JsonAt(JsonException e) => e.LineNumber is { } n ? $"the fault is on line {n + 1}" : "it does not say where";

    /// The words of an exception that may go to the log: Mantle's own and naming nothing of the user's; else null.
    public static string? Own(Exception e) => e is ISaid said ? said.LogWords ?? (said.Named ? null : e.Message) : null;

    /// An exception as its type and codes, inner ones too; never its message, unless Mantle wrote it.
    public static string Kind(Exception? e)
    {
        if (e is AggregateException { InnerException: { } first }) e = first;   // a task's wrapper says nothing
        if (e == null) return "no error was given";
        string s = "";
        int depth = 0;
        for (Exception? x = e; x != null && depth < 4; x = x.InnerException, depth++)
            s += (depth == 0 ? "" : " < ") + (Own(x) is { } words
                ? $"{x.GetType().Name}: {words}"
                : $"{x.GetType().Name} 0x{x.HResult:X8}{(x is Win32Exception w ? $" (Windows error {w.NativeErrorCode})" : "")}");
        return s;
    }

    /// <see cref="Kind"/> and the methods it came through (no file names), for a fault in Mantle's own code.
    public static string Trace(Exception? e, int frames = 6)
    {
        var at = (Bare(e)?.StackTrace ?? "").Split('\n').Select(Frame).Where(l => l.Length > 0).Take(frames);
        string where = string.Join(" < ", at);
        return where.Length == 0 ? Kind(e) : Kind(e) + " at " + where;
    }

    /// <summary>
    /// Windows' or WinUI's own sentence for a fault, for the log only and only when it can name nothing: no path, no quoted
    /// name, no address and none of <paramref name="names"/>. Else it says that the sentence was left out. For a process that
    /// has nothing of the user's open, such as the first-start question.
    /// </summary>
    public static string Harmless(Exception? e, params string[] names)
    {
        string text = string.Join(' ', (Bare(e)?.Message ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) return "it gave no text";
        bool named = text.IndexOfAny(new[] { '\\', '/', '%', '@', '\'', '"', '\u2018', '\u2019', '\u201C', '\u201D' }) >= 0
            || names.Any(n => n.Length > 1 && text.Contains(n, StringComparison.OrdinalIgnoreCase));
        return named ? "its text may hold a name and was left out" : "it says: " + (text.Length > HarmlessMax ? text[..HarmlessMax] + "..." : text);
    }

    const int HarmlessMax = 200;

    /// One line of a stack trace without its "at", its arguments and its source file.
    public static string Frame(string line)
    {
        string l = line.Trim();
        if (l.StartsWith("---", StringComparison.Ordinal)) return "";
        int cut = l.IndexOf('(');
        if (cut >= 0) l = l[..cut];
        return l.StartsWith("at ", StringComparison.Ordinal) ? l[3..] : l;
    }

    /// The error itself, out of the wrappers a task or a type's first use puts round it.
    static Exception? Bare(Exception? e)
    {
        for (int i = 0; i < 4 && e is AggregateException or TypeInitializationException or TargetInvocationException && e.InnerException != null; i++) e = e.InnerException;
        return e;
    }

    /// Where <see cref="Why"/> writes the kind and codes the screen does not show. The app sets it to its log; null keeps quiet.
    public static Action<string>? Unsaid { get; set; }

    const int ToldMax = 200;
    static readonly HashSet<string> Told = new();

    /// Once per place and kind: a fault that comes back on every tick must not fill the log.
    static void Tell(Exception? e, string at)
    {
        if (e == null || Unsaid is not { } tell) return;
        string line = $"{at}: {Kind(e)}";
        lock (Told) if (Told.Count >= ToldMax || !Told.Add(line)) return;
        tell("a reason shown in plain words was " + line);
    }
}
