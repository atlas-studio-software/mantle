using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Run;

/// <summary>What a typed line is. <see cref="Empty"/> and <see cref="Bad"/> run nothing.</summary>
public enum RunLineKind { Empty, Bad, Folder, Url, Settings, Exec }

/// <summary>
/// One line, read: <paramref name="Target"/> is the folder, address, ms-settings uri or program; <paramref name="Params"/> the
/// typed arguments, untouched; <paramref name="Reason"/> says why a <see cref="RunLineKind.Bad"/> line is refused.
/// </summary>
public sealed record RunPlan(RunLineKind Kind, string Target = "", string Params = "", string Reason = "");

/// <summary>A folder entry the completion may offer.</summary>
public readonly record struct RunEntry(string Name, bool Dir);

/// <summary>One completed path, written the way the folder part was typed.</summary>
public readonly record struct RunPath(string Text, bool Dir);

/// <summary>
/// lib/run-line.js: what a line typed in the launcher's Run mode (Win+R) means, by the rules of Windows' own Run box:
/// variables, folder and file paths, shell: folders, addresses and other protocols, a program with arguments.
///
/// Nothing here, or after it, builds a command line for a shell. The program and its arguments stay apart and go to
/// ShellExecuteEx as they are, so no cmd.exe or PowerShell reads them unless that is the program typed. Control characters
/// (a pasted line break) are refused.
/// </summary>
public static partial class RunLine
{
    public const int MaxLine = 8192, HistoryMax = 50, CompleteMax = 8, PathMax = 12, PathLineMax = 1024;
    public const string Nothing = "Type a program, folder, document or website.";
    public const string TooLong = "That line is too long to run.";
    public const string LineBreak = "That line has a line break in it. Run one command at a time.";

    /// <summary>Where a line is read from: the variables, the profile (the Run box's working folder), what is on disk, and
    /// Windows' own known folders by name (downloads, documents, desktop, pictures, music, videos).</summary>
    public sealed record Deps(IReadOnlyDictionary<string, string> Env, string? Profile = null,
        Func<string, Task<bool?>>? Stat = null, IReadOnlyDictionary<string, string>? Known = null)
    {
        /// true = a folder, false = a file, null = nothing there (or no answer in time: Windows decides then).
        internal async Task<bool?> Is(string path)
        {
            if (Stat == null) return null;
            try { return await Stat(path).ConfigureAwait(true); } catch (Exception) { return null; }
        }
    }

    /// Why this line cannot run, or null.
    public static string? Problem(string? line)
    {
        if (line == null) return Nothing;
        if (line.Length > MaxLine) return TooLong;
        foreach (char c in line) if (c < 0x20 && c != '\t') return LineBreak;
        return null;
    }

    /// <summary>%NAME% to its value, as ExpandEnvironmentStrings: names are case-blind, an unknown name stays as typed, and its
    /// closing % may open the next one.</summary>
    public static string ExpandEnv(string? s, IReadOnlyDictionary<string, string> env)
    {
        string src = s ?? "";
        var o = new StringBuilder();
        int i = 0;
        while (i < src.Length)
        {
            int a = src.IndexOf('%', i), b = a < 0 ? -1 : src.IndexOf('%', a + 1);
            if (b < 0) { o.Append(src, i, src.Length - i); break; }
            o.Append(src, i, a - i);
            string name = src[(a + 1)..b];
            if (name.Length > 0 && Var(env, name) is { } v) { o.Append(v); i = b + 1; }
            else { o.Append(src, a, b - a); i = b; }
        }
        return o.ToString();
    }

    static string? Var(IReadOnlyDictionary<string, string> env, string name)
    {
        if (env.TryGetValue(name, out var v)) return v;
        foreach (var kv in env) if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    const string Menu = @"Microsoft\Windows\Start Menu";

    /// The shell: names that are plain folders. Any other is a virtual folder, and Windows opens it.
    static string? Named(string name, IReadOnlyDictionary<string, string> env, IReadOnlyDictionary<string, string>? known)
    {
        string? E(string k) => Var(env, k) is { Length: > 0 } v ? v : null;
        string? J(string k, string rest) => E(k) is { } b ? Path.Join(b, rest) : null;
        string? K(string k) => known != null && known.TryGetValue(k, out var v) && v.Length > 0 ? v : null;
        return name switch
        {
            "appdata" => E("APPDATA"),
            "local appdata" or "localappdata" => E("LOCALAPPDATA"),
            "profile" => E("USERPROFILE"),
            "startup" => J("APPDATA", Menu + @"\Programs\Startup"),
            "programs" => J("APPDATA", Menu + @"\Programs"),
            "start menu" => J("APPDATA", Menu),
            "sendto" => J("APPDATA", @"Microsoft\Windows\SendTo"),
            "recent" => J("APPDATA", @"Microsoft\Windows\Recent"),
            "templates" => J("APPDATA", @"Microsoft\Windows\Templates"),
            "common startup" => J("ProgramData", Menu + @"\Programs\StartUp"),
            "common programs" => J("ProgramData", Menu + @"\Programs"),
            "programfiles" => E("ProgramFiles"),
            "programfilesx86" => E("ProgramFiles(x86)"),
            "windows" => E("SystemRoot") ?? E("windir"),
            "system" => J("SystemRoot", "System32") ?? J("windir", "System32"),
            // these can be moved (OneDrive), so Windows' own answer is used, never a guess
            "downloads" => K("downloads"),
            "personal" or "documents" => K("documents"),
            "desktop" => K("desktop"),
            "my pictures" => K("pictures"),
            "my music" => K("music"),
            "my video" => K("videos"),
            _ => null,
        };
    }

    /// The plain folder a shell: line names, with any \sub\path after it, or null.
    public static string? ShellFolder(string line, IReadOnlyDictionary<string, string> env, IReadOnlyDictionary<string, string>? known)
    {
        var m = ShellRe().Match(line.Trim());
        if (!m.Success || Named(m.Groups[1].Value.Trim().ToLowerInvariant(), env, known) is not { } b) return null;
        if (!m.Groups[2].Success) return b;
        try { return Path.GetFullPath(b + "\\" + m.Groups[2].Value.TrimStart('\\', '/')); } catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    public readonly record struct Split(string File, string Params, bool Quoted = false);

    /// The program and the rest. The arguments keep their own quotes and spacing.
    public static Split SplitFirst(string s)
    {
        string t = s.TrimStart();
        if (t.StartsWith('"'))
        {
            int close = t.IndexOf('"', 1);
            return close < 0 ? new(t[1..].Trim(), "", true) : new(t[1..close], t[(close + 1)..].TrimStart(), true);
        }
        int sp = 0;
        while (sp < t.Length && !char.IsWhiteSpace(t[sp])) sp++;
        return new(t[..sp], t[sp..].TrimStart());
    }

    /// An unquoted path with spaces: every split at a space, the longest program first.
    public static IReadOnlyList<Split> Splits(string s)
    {
        string t = s.Trim();
        var o = new List<Split> { new(t, "") };
        for (int i = t.LastIndexOf(' '); i > 0; i = t.LastIndexOf(' ', i - 1))
        {
            string file = t[..i].TrimEnd();
            if (file.Length > 0 && !o.Any(x => x.File == file)) o.Add(new(file, t[i..].TrimStart()));
        }
        return o;
    }

    static bool LooksLikePath(string s) => s.Contains('\\') || s.Contains('/') || DriveRe().IsMatch(s) || s is "." or "..";

    /// A path from the profile up, as the Run box reads it; null when it is no path at all.
    static string? Abs(string p, string? profile)
    {
        if (Path.IsPathFullyQualified(p)) return p;
        if (string.IsNullOrEmpty(profile) || p.Length == 0) return null;
        try { return Path.GetFullPath(p, profile); } catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    static RunPlan Folder(string p) => new(RunLineKind.Folder, p);
    static RunPlan Exec(string file, string args = "") => new(RunLineKind.Exec, file, args);

    /// What to do with this line. Never throws.
    public static async Task<RunPlan> PlanAsync(string? line, Deps d)
    {
        if (Problem(line) is { } bad) return new(RunLineKind.Bad, Reason: bad);
        string trimmed = line!.Trim();
        if (trimmed.Length == 0) return new(RunLineKind.Empty);
        string x = ExpandEnv(trimmed, d.Env);
        if (x.Length == 2 && x[1] == ':' && char.IsAsciiLetter(x[0])) x += "\\";   // "C:" is the drive's root
        string? profile = d.Profile ?? Var(d.Env, "USERPROFILE");

        if (UrlRe().IsMatch(x)) return new(RunLineKind.Url, x);
        if (WwwRe().IsMatch(x)) return new(RunLineKind.Url, "http://" + x);
        if (x.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return new(RunLineKind.Settings, SplitFirst(x).File);
        if (x.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return ShellFolder(x, d.Env, d.Known) is { } f && await d.Is(f).ConfigureAwait(true) == true ? Folder(f) : Exec(x);
        if (SchemeRe().IsMatch(x)) return Exec(x);   // mailto:, steam://, and ftp:// (the browser takes http and https only)

        // the whole line may name something: a folder with spaces, "Documents" in the profile, "."
        string whole = x.Length > 1 && x[0] == '"' && x.IndexOf('"', 1) == x.Length - 1 ? x[1..^1] : x;
        if (Abs(whole, profile) is { } w)
        {
            var s = await d.Is(w).ConfigureAwait(true);
            if (s == true) return Folder(w);
            if (s == false && LooksLikePath(whole)) return Exec(w);
        }

        var first = SplitFirst(x);
        if (first.File.Length == 0) return new(RunLineKind.Bad, Reason: Nothing);
        bool path = LooksLikePath(first.File);
        // an unquoted path with spaces: the longest part that exists is the program, the rest its arguments
        if (path && !first.Quoted && x.Any(char.IsWhiteSpace))
            foreach (var c in Splits(x))
            {
                if (Abs(c.File, profile) is not { } p) continue;
                var s = await d.Is(p).ConfigureAwait(true);
                if (s == false) return Exec(p, c.Params);
                if (s == true && c.Params.Length == 0) return Folder(p);
            }
        if (!path) return Exec(first.File, first.Params);
        var at = Abs(first.File, profile);
        if (at != null && first.Params.Length == 0 && await d.Is(at).ConfigureAwait(true) == true) return Folder(at);
        return Exec(at ?? first.File, first.Params);
    }

    // ---------------------------------------------------------------- what Windows answered, in plain words

    static string Short(string f) => f.Length > 80 ? f[..38] + "…" + f[^38..] : f;

    /// One plain sentence for a Win32 answer that is not "it ran".
    public static string Words(int code, string? message, string file, bool admin)
    {
        string f = "\"" + Short(file) + "\"";
        switch (code)
        {
            case 2 or 3: return "Windows can't find " + f + ". Check the spelling, then try again.";
            case 5: return "Windows refused to open " + f + ": you don't have permission.";
            case 8: return "Windows ran out of memory starting it. Close something, then try again.";
            case 193 or 216: return f + " isn't a program Windows can run.";
            case 225: return "Windows Security blocked " + f + " as unsafe.";
            case 740: return f + " needs administrator rights. Press Ctrl+Shift+Enter to run it as administrator.";
            case 1155: return "No app is set to open " + f + ".";
            case 1156: return "The app for " + f + " didn't answer Windows. Try again.";
            case 1223: return admin ? "You said no to the administrator prompt, so " + f + " didn't run." : "Opening " + f + " was cancelled.";
            case 1260: return "A Windows policy on this PC blocks " + f + ".";
        }
        string m = (message ?? "").Trim();
        if (m.EndsWith('.')) m = m[..^1];
        return m.Length > 0 ? "Windows couldn't open " + f + ": " + char.ToLowerInvariant(m[0]) + m[1..] + "." : "Windows couldn't open " + f + ".";
    }

    // ---------------------------------------------------------------- history and completion

    internal static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// Mantle's own lines first (newest first), then Windows' Run lines Mantle has not got.
    public static IReadOnlyList<string> Merge(IEnumerable<string?>? own, IEnumerable<string?>? windows)
    {
        var o = new List<string>();
        foreach (var v in (own ?? []).Concat(windows ?? []))
        {
            if (o.Count >= HistoryMax) break;
            if (!string.IsNullOrWhiteSpace(v) && Problem(v) == null && !o.Any(x => Same(x, v))) o.Add(v.Trim());
        }
        return o;
    }

    /// The new own list after this line ran: it first, no repeat, capped.
    public static IReadOnlyList<string> Remember(IEnumerable<string?>? own, string? line)
    {
        string v = (line ?? "").Trim();
        var list = (own ?? []).OfType<string>().Where(x => !Same(x, v));
        if (v.Length > 0 && Problem(v) == null) list = list.Prepend(v);
        return list.Take(HistoryMax).ToList();
    }

    /// What the history offers for this text: lines that start with it, then lines that have it. The newest for none.
    public static IReadOnlyList<string> Complete(IReadOnlyList<string> history, string? typed, int max = CompleteMax)
    {
        string q = (typed ?? "").Trim();
        if (q.Length == 0) return history.Take(max).ToList();
        bool Starts(string h) => h.StartsWith(q, StringComparison.OrdinalIgnoreCase);
        return history.Where(Starts).Concat(history.Where(h => !Starts(h) && h.Contains(q, StringComparison.OrdinalIgnoreCase))).Take(max).ToList();
    }

    /// <summary>The folder a path being typed is in, the start of the name after it, and the text to keep as typed; null when
    /// the line is no such path.</summary>
    public static (string Dir, string Prefix, string Head)? PathBeingTyped(string? typed, IReadOnlyDictionary<string, string> env)
    {
        string t = typed ?? "";
        if (Problem(t) != null || t.Length > PathLineMax) return null;
        int cut = t.LastIndexOf('\\');
        if (cut < 0) return null;
        string head = t[..(cut + 1)];
        string dir = ExpandEnv(head.StartsWith('"') ? head[1..] : head, env);
        return RootedRe().IsMatch(dir) ? (dir, t[(cut + 1)..], head) : null;
    }

    /// The entries that carry the typed name on, folders first. <paramref name="list"/> may fail: that is no completion.
    public static async Task<IReadOnlyList<RunPath>> CompletePathAsync(string? typed, IReadOnlyDictionary<string, string> env,
        Func<string, Task<IReadOnlyList<RunEntry>>> list, int max = PathMax)
    {
        if (PathBeingTyped(typed, env) is not var (dir, prefix, head)) return [];
        IReadOnlyList<RunEntry> all;
        try { all = await list(dir).ConfigureAwait(true); } catch (Exception) { return []; }
        return all.Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => !e.Dir).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(max).Select(e => new RunPath(head + e.Name + (e.Dir ? "\\" : ""), e.Dir)).ToList();
    }

    [GeneratedRegex(@"^shell:([^\\/]+)([\\/].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ShellRe();
    [GeneratedRegex(@"^[a-z]:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DriveRe();
    [GeneratedRegex(@"^https?://\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex UrlRe();
    [GeneratedRegex(@"^www\.[^\s/\\]+\.[^\s\\]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex WwwRe();
    // two letters or more, so "C:\..." is a drive and not a protocol
    [GeneratedRegex(@"^[a-z][a-z0-9+.-]+:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SchemeRe();
    [GeneratedRegex(@"^([a-z]:\\|\\\\[^\\]+\\[^\\]+\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex RootedRe();
}
