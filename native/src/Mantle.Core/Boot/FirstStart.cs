using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Mantle.Core.Data;

namespace Mantle.Core.Boot;

/// <summary>What an installed Mantle does with a start that says neither --live nor --test.</summary>
public enum FirstStep
{
    /// The flags decided it already (--live, --test, --quit, --open, a scratch folder): Main goes on as it was.
    AsFlagged,
    /// Not an installed copy: the live-mode line and exit code 2 (CORE-001).
    Refuse,
    /// Consent is on record: this start is a live one.
    Live,
    /// No consent on record: ask first, with nothing of Windows touched.
    Ask,
}

/// <summary>The decision, and why (for the log, and for the question when a record was there but could not be read).</summary>
public sealed record FirstPlan(FirstStep Step, string Why, string? Note = null);

/// <summary>What installed-consent.json said. <see cref="Note"/> is set only when the file is there and is no use.</summary>
public sealed record Consent(bool Accepted, string? At, string? Note, string? Code = null);

/// <summary>
/// The first start of an INSTALLED Mantle (lib/packaged.js, lib/packaged-entry.js; ship.md PKG-001..007, BOOT-009, DATA-009).
///
/// Someone who opens Mantle from the Start menu gives no flags. A build in a developer's folder answers that with the
/// live-mode line and exit code 2, and still does; an installed copy asks once "Start Mantle over your Windows taskbar?",
/// keeps the answer in installed-consent.json (Electron's own file and format, so a person who already said yes to the
/// Electron Mantle is not asked again) and from then on starts live. Until the answer nothing of Windows is touched, no
/// helper runs, and nothing is written in the person's settings folder but the answer itself.
///
/// Everything here is a decision or a sentence. The window (Surfaces/FirstStart) only shows them.
/// </summary>
public static class FirstStart
{
    public const string ConsentFile = "installed-consent.json";
    /// The uninstaller's name beside the exe, written by native/installer/mantle.nsi: what makes a folder an installed copy.
    public const string UninstallerFile = "Uninstall Mantle.exe";
    /// The question's own scratch folder in %TEMP% (its log and its one-at-a-time claim), never the settings folder.
    public const string AskFolder = "mantle-first-start";
    /// More than the installer script needs; then the start at sign-in counts as failed and Mantle starts anyway.
    public static readonly TimeSpan AutostartLimit = TimeSpan.FromSeconds(60);

    public static bool IsInstalled(string appDir, Func<string, bool>? exists = null)
        => (exists ?? File.Exists)(Path.Combine(appDir, UninstallerFile));

    // ---- the record ----

    /// <summary>What the bytes of installed-consent.json say (null = no such file). Only a plain JSON <c>true</c> is a yes.</summary>
    public static Consent Read(byte[]? bytes)
    {
        if (bytes == null) return new Consent(false, null, null);
        JsonNode? doc;
        try { doc = JsJson.Parse(JsJson.DecodeUtf8(bytes).TrimStart('\uFEFF')); }
        catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or ArgumentException) {
            return new Consent(false, null, "Your earlier answer could not be read, because its file is damaged. So Mantle asks again.", "not JSON");
        }
        if (doc is not JsonObject o || o["accepted"] is not JsonValue v || !v.TryGetValue(out bool yes) || !yes) return new Consent(false, null, null, "no accepted: true");
        return new Consent(true, o["at"] is JsonValue a && a.TryGetValue(out string? at) ? at : null, null);
    }

    /// <summary>Read the record from the settings folder. A file that is there but cannot be opened means the question
    /// is asked again, with the reason: never a silent yes.</summary>
    public static Consent ReadFile(string dataRoot, Func<string, byte[]>? read = null)
    {
        try { return Read((read ?? File.ReadAllBytes)(Path.Combine(dataRoot, ConsentFile))); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Read(null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            string code = SafeFile.Code(e);
            return new Consent(false, null, "Your earlier answer could not be read, because " + Plain(code) + ". So Mantle asks again.", code);
        }
    }

    /// <summary>The bytes Electron writes too: 2 spaces, a newline at the end, the same four names in the same order.</summary>
    public static byte[] Record(DateTimeOffset at, string version, bool autostart)
        => JsJson.ToFileBytes(new JsonObject {
            ["accepted"] = true,
            ["at"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            ["version"] = version,
            ["autostart"] = autostart,
        }, 2, true);

    /// <summary>Write the yes through the one write gate. Null = written; else the sentence to show.</summary>
    public static (string? Said, string? Detail) Save(SafeFile files, string dataRoot, DateTimeOffset at, string version, bool autostart)
    {
        string path = Path.Combine(dataRoot, ConsentFile);
        string? refused = files.WriteAtomic(path, Record(at, version, autostart), path + ".tmp", stackalloc int[] { 50, 150, 400 });
        return refused == null ? (null, null) : ("Mantle could not keep your answer, because " + WriteWhy(refused) + ". So it did not start, and nothing was changed.", refused);
    }

    static string WriteWhy(string refused)
    {
        var m = System.Text.RegularExpressions.Regex.Match(refused, @"\bE[A-Z]{3,}\b");
        if (m.Success) return Plain(m.Value);
        return refused.Contains("another", StringComparison.OrdinalIgnoreCase) || refused.Contains("Electron", StringComparison.Ordinal)
            ? "another Mantle is running; quit it first" : "its settings folder refused it";
    }

    static string Plain(string code) => code switch {
        "EPERM" or "EACCES" => "Windows did not allow it",
        "EBUSY" => "another program has the file open",
        "ENOSPC" => "the disk is full",
        _ => "the disk did not answer as it should",
    };

    // ---- the decision ----

    /// <summary>What this start does. <paramref name="consent"/> is asked only when it matters.</summary>
    public static FirstPlan Plan(LaunchArgs args, bool installed, Func<Consent> consent)
    {
        if (args.Kind != RunKind.Refused) return new FirstPlan(FirstStep.AsFlagged, "the command line says what to do");
        if (!installed) return new FirstPlan(FirstStep.Refuse, "this folder is not an installed Mantle, so it starts only with --live or --test");
        var c = consent();
        if (c.Accepted) return new FirstPlan(FirstStep.Live, "you said yes" + (c.At is { Length: > 0 } at ? " on " + at : "") + ", so this start is live");
        return new FirstPlan(FirstStep.Ask, c.Code == null ? "nobody has answered yet" : "the answer on record is no use (" + c.Code + ")", c.Note);
    }

    /// <summary>The arguments of the live start: what was given, then --live and the log (PKG-003). A --log= of one's own stays.</summary>
    public static IReadOnlyList<string> LiveArgs(IReadOnlyList<string> given, string log)
    {
        var a = new List<string>(given) { "--live" };
        bool has = false;
        foreach (var g in given) has |= g.StartsWith("--log=", StringComparison.Ordinal);
        if (!has) a.Add("--log=" + log);
        return a;
    }

    // ---- the words ----

    public const string Title = "Mantle";
    public const string Question = "Start Mantle over your Windows taskbar?";
    public static readonly IReadOnlyList<string> Paragraphs = new[] {
        "Mantle puts the Windows taskbar on auto-hide and draws its own bar, launcher and desktop over it. While it runs it also answers the Win key, Alt+Tab and notification pop-ups. Explorer keeps running underneath.",
        "Use it at your own risk: Mantle is built and tested on one Windows 11 PC.",
    };
    public const string BackTitle = "To get Windows back";
    public static readonly IReadOnlyList<string> Back = new[] {
        "Quit Mantle from the menu on its bar, or press Ctrl+Alt+Shift+Backspace anywhere.",
        "If the taskbar stays hidden: Start > All apps > Mantle > Restore Windows taskbar.",
        "Last resort: Ctrl+Shift+Esc, select Windows Explorer, then Restart.",
        "Uninstalling Mantle puts Windows back before it removes anything.",
    };
    public const string Nothing = "Nothing has changed yet.";
    public const string Autostart = "Also start Mantle when I sign in";
    public const string Start = "Start Mantle", NotNow = "Not now", Ok = "OK";
    public const string Working = "Setting Mantle to start when you sign in\u2026", Starting = "Starting Mantle\u2026";
    public const string DidNotStart = "Mantle did not start", NoAutostart = "Mantle will not start by itself";

    /// <summary>The plain Windows box, when Mantle's own window could not be shown: the same question, no tick box, and why.</summary>
    public static string BoxText(string? note)
    {
        var b = new StringBuilder(Question).Append("\n\n");
        if (note != null) b.Append(note).Append("\n\n");
        foreach (var p in Paragraphs) b.Append(p).Append("\n\n");
        b.Append(BackTitle).Append(":\n");
        foreach (var l in Back) b.Append("\u2022 ").Append(l).Append('\n');
        return b.Append('\n').Append(Nothing).Append("\n\nThis is a plain Windows box because Mantle's own window could not be shown. Mantle will not be set to start when you sign in.\n\nYes starts Mantle. No changes nothing.").ToString();
    }

    public static string NoAutostartText(string reason) => Sentence(reason) + " Mantle starts now anyway. Next time, start it from the Start menu.";

    /// <summary>One sentence of a reason: no script name in front, a full stop behind.</summary>
    static string Sentence(string reason)
    {
        string r = reason.Trim();
        if (r.StartsWith("install-autostart: ", StringComparison.OrdinalIgnoreCase)) r = r["install-autostart: ".Length..];
        if (r.Length == 0) r = "Windows gave no reason";
        r = char.ToUpperInvariant(r[0]) + r[1..];
        return r[^1] is '.' or '!' or '?' ? r : r + ".";
    }

    // ---- the start at sign-in ----

    /// <summary>The arguments for Windows PowerShell: the one script that makes the task (LogonTask), on this exe.</summary>
    public static IReadOnlyList<string> AutostartArgs(string appDir, string exe, string log) => new[] {
        "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(appDir, "tools", "install-autostart.ps1"), "-Exe", exe, "-Log", log,
    };

    /// <summary>Null = the task is made. Else why not: the script's last line, or what kept the script from ending.</summary>
    public static string? AutostartWhy(int? exitCode, string output, string? couldNotRun)
    {
        if (couldNotRun != null) return couldNotRun;
        if (exitCode == 0) return null;
        if (exitCode == null) return "Windows did not finish setting it up in " + (int)AutostartLimit.TotalSeconds + " seconds";
        string last = "";
        foreach (var l in output.Split('\n')) if (l.Trim().Length > 0) last = l.Trim();
        return last.Length > 0 ? last : "Windows did not make the start at sign-in";
    }
}

/// <summary>What the question needs from the PC; the App has the real one, tests a made-up one.</summary>
public interface IFirstStartHost
{
    /// Null = kept; else the sentence to show.
    string? Keep(bool autostart);
    /// Null = registered; else why not.
    string? RegisterAutostart();
    /// Null = the live Mantle was started; else why not.
    string? StartLive();
}

/// <summary>What the window shows next: closes, or says one thing with an OK.</summary>
public sealed record FirstOutcome(bool Started, int ExitCode, string? Title, string? Text);

/// <summary>What happens after the answer, in this order: the answer is kept, then the start at sign-in when it was ticked,
/// then Mantle starts. No kept answer = no start. No start at sign-in = Mantle starts anyway and it is said (PKG-006).</summary>
public static class FirstAnswer
{
    public static FirstOutcome No => new(false, ExitCodes.Ok, null, null);

    public static FirstOutcome Yes(IFirstStartHost host, bool autostart, Action<string>? working = null)
    {
        if (host.Keep(autostart) is { } notKept) return new(false, ExitCodes.Failed, FirstStart.DidNotStart, notKept);
        string? auto = null;
        if (autostart) { working?.Invoke(FirstStart.Working); auto = host.RegisterAutostart(); }
        working?.Invoke(FirstStart.Starting);
        if (host.StartLive() is { } why)
            return new(false, ExitCodes.Failed, FirstStart.DidNotStart, why + " Your answer is kept: start Mantle again from the Start menu." + (auto == null ? "" : " " + FirstStart.NoAutostart + " either."));
        return auto == null ? new(true, ExitCodes.Ok, null, null) : new(true, ExitCodes.Ok, FirstStart.NoAutostart, FirstStart.NoAutostartText(auto));
    }
}
