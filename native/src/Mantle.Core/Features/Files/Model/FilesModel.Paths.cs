using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Files.Model;

/// <summary>One crumb of the address bar.</summary>
public readonly record struct Crumb(string Label, string Path);

/// <summary>What a typed address means: a path to open, or why not in plain words.</summary>
public readonly record struct Typed(string? Path, string? Reason) { public bool Ok => Path != null; }

/// <summary>What <see cref="FilesModel.ResolveTyped"/> knows about this PC: the open folder, home, the known folders, extra variables.</summary>
public sealed record TypedContext(string? Cwd = null, string? Home = null, IReadOnlyDictionary<string, string>? Known = null, IReadOnlyDictionary<string, string>? Env = null);

/// <summary>
/// The Files window's pure logic, no window and no disk: port of ui/files/model.js (rule for rule, word for word), split by
/// subject over the FilesModel.*.cs files. Unit tests: Mantle.Core.Tests/Files/Model, carried over from model.test.js.
/// </summary>
public static partial class FilesModel
{
    public const string Home = "mantle:home", ThisPc = "mantle:thispc", Recycle = "mantle:recycle", Network = "mantle:network";

    public static bool IsVirtual(string? p) => p != null && p.StartsWith("mantle:", StringComparison.Ordinal);
    public static string? VirtualName(string? p) => p switch { Home => "Home", ThisPc => "This PC", Recycle => "Recycle Bin", Network => "Network", _ => null };
    static bool Letter(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');
    static bool DriveOnly(string s) => s.Length == 2 && Letter(s[0]) && s[1] == ':';
    static bool DriveRooted(string s) => s.Length >= 3 && Letter(s[0]) && s[1] == ':' && s[2] == '\\';

    /// <summary>The length of "\\server\share" at the front of s, 0 when s is not a full share path.</summary>
    static int ShareHead(string s)
    {
        if (!s.StartsWith(@"\\", StringComparison.Ordinal)) return 0;
        int i = s.IndexOf('\\', 2);
        if (i <= 2) return 0;
        int j = i + 1;
        while (j < s.Length && s[j] != '\\') j++;
        return j > i + 1 ? j : 0;
    }

    static string Unquote(string s) => s.Length > 1 && s[0] == '"' && s[^1] == '"' ? s[1..^1].Trim() : s;

    /// <summary>One spelling per folder; null when p is not a full path.</summary>
    public static string? NormPath(string? p)
    {
        if (p == null) return null;
        string s = Unquote(p.Trim());
        if (s.Length == 0) return null;
        if (IsVirtual(s)) return s;
        s = s.Replace('/', '\\');
        if (DriveOnly(s)) s += "\\";
        bool unc = s.StartsWith(@"\\", StringComparison.Ordinal);
        if (!unc && !DriveRooted(s)) return null;
        int share = unc ? ShareHead(s) : 0;
        if (unc && share == 0) return null;
        string head = unc ? s[..share] : s[..2].ToUpperInvariant();
        var segs = new List<string>();
        foreach (string seg in s[head.Length..].Split('\\'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..") { if (segs.Count > 0) segs.RemoveAt(segs.Count - 1); continue; }
            segs.Add(seg);
        }
        if (segs.Count == 0) return unc ? head : head + "\\";
        return head + "\\" + string.Join('\\', segs);
    }

    public static bool IsRoot(string? p)
    {
        string s = p ?? "";
        if (DriveOnly(s) || (s.Length == 3 && DriveRooted(s))) return true;
        int h = ShareHead(s);
        return h > 0 && (h == s.Length || (h == s.Length - 1 && s[^1] == '\\'));
    }
    public static string JoinPath(string dir, string name) => dir.EndsWith('\\') ? dir + name : dir + "\\" + name;
    public static string BaseName(string? p)
    {
        string s = (p ?? "").TrimEnd('\\');
        int i = s.LastIndexOf('\\');
        return i >= 0 ? s[(i + 1)..] : s;
    }
    public static string? ParentOf(string? p)
    {
        string? n = NormPath(p);
        if (n == null || IsVirtual(n) || IsRoot(n)) return null;
        string up = n[..n.LastIndexOf('\\')];
        return NormPath(DriveOnly(up) ? up + "\\" : up);
    }
    public static bool SamePath(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary>The address bar's crumbs. names: lower-case path to shown name ("c:\" to "Local Disk (C:)").</summary>
    public static List<Crumb> Crumbs(string? p, IReadOnlyDictionary<string, string>? names = null)
    {
        var res = new List<Crumb>();
        string? n = NormPath(p);
        if (n == null) return res;
        if (VirtualName(n) is { } v) { res.Add(new(v, n)); return res; }
        string Name(string path, string otherwise) => names != null && names.TryGetValue(path.ToLowerInvariant(), out var nm) && nm.Length > 0 ? nm : otherwise;
        string root, rest;
        int share = ShareHead(n);
        if (share > 0)
        {
            root = n[..share];
            rest = n[share..];
            res.Add(new("Network", Network));
            res.Add(new(Name(root, root[2..]), root));
        }
        else
        {
            if (!DriveRooted(n)) return res;
            root = n[..3];
            rest = n[3..];
            res.Add(new("This PC", ThisPc));
            res.Add(new(Name(root, root[..2]), root));
        }
        string cur = root.TrimEnd('\\');
        foreach (string seg in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            cur += "\\" + seg;
            res.Add(new(Name(cur, seg), cur));
        }
        return res;
    }

    static readonly Dictionary<string, string> Alias = new()
    {
        ["home"] = Home, ["quick access"] = Home, ["this pc"] = ThisPc, ["computer"] = ThisPc, ["my computer"] = ThisPc,
        ["recycle bin"] = Recycle, ["shell:recyclebinfolder"] = Recycle, ["network"] = Network, ["shell:mycomputerfolder"] = ThisPc,
    };
    static readonly HashSet<string> KnownWords = new() { "desktop", "downloads", "documents", "pictures", "music", "videos", "onedrive" };

    [GeneratedRegex(@"%([^%\\/]+)%")] private static partial Regex VarRe();

    /// <summary>%VAR% from ctx.Env first, then from the home path: the window never reads the real environment.</summary>
    static (string Text, string? Bad) ExpandVars(string s, TypedContext c)
    {
        string? home = string.IsNullOrEmpty(c.Home) ? null : c.Home.TrimEnd('\\');
        string drive = home != null ? home[..2] : "C:";
        string? bad = null;
        string text = VarRe().Replace(s, m =>
        {
            string k = m.Groups[1].Value.ToUpperInvariant();
            if (c.Env != null) foreach (var e in c.Env) if (e.Key.Equals(k, StringComparison.OrdinalIgnoreCase)) return e.Value;
            string? v = home == null ? null : k switch
            {
                "USERPROFILE" => home, "HOMEDRIVE" => home[..2], "HOMEPATH" => home.Length > 2 ? home[2..] : "\\", "APPDATA" => home + @"\AppData\Roaming",
                "LOCALAPPDATA" => home + @"\AppData\Local", "TEMP" or "TMP" => home + @"\AppData\Local\Temp", _ => null,
            };
            v ??= k switch
            {
                "SYSTEMDRIVE" => drive, "SYSTEMROOT" or "WINDIR" => drive + @"\Windows", "PROGRAMFILES" => drive + @"\Program Files",
                "PROGRAMFILES(X86)" => drive + @"\Program Files (x86)", "PROGRAMDATA" or "ALLUSERSPROFILE" => drive + @"\ProgramData",
                "PUBLIC" => drive + @"\Users\Public",
                "ONEDRIVE" => c.Known != null && c.Known.TryGetValue("onedrive", out var od) ? od : null,
                _ => null,
            };
            if (v == null) { bad ??= m.Groups[1].Value; return m.Value; }
            return v;
        });
        return (text, bad == null ? null : $"%{bad}% is not a variable Mantle Files knows");
    }

    public static Typed ResolveTyped(string? text, TypedContext? ctx = null)
    {
        var c = ctx ?? new TypedContext();
        static Typed No(string why) => new(null, why);
        string s = Unquote((text ?? "").Trim());
        if (s.Length == 0) return No(@"type a folder path, like C:\Users");
        string low = s.ToLowerInvariant();
        if (Alias.TryGetValue(low, out var alias)) return new(alias, null);
        if (IsVirtual(low)) return VirtualName(low) != null ? new(low, null) : No("that is not a place Mantle Files knows");
        bool shell = low.StartsWith("shell:", StringComparison.Ordinal);
        string word = shell ? low[6..] : low;
        if (KnownWords.Contains(word) || (shell && word == "profile"))
        {
            string? p = word == "profile" ? c.Home : c.Known != null && c.Known.TryGetValue(word, out var kp) ? kp : null;
            if (!string.IsNullOrEmpty(p)) return new(NormPath(p), null);
            if (shell) return No($"this PC has no {word} folder");
        }
        if (shell) return No("that shell: location is not one Mantle Files opens");
        var (expanded, bad) = ExpandVars(s, c);
        if (bad != null) return No(bad);
        s = expanded.Replace('/', '\\');
        if (s == "~" || s.StartsWith(@"~\", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(c.Home)) return No("the home folder is not known yet");
            s = c.Home.TrimEnd('\\') + s[1..];
        }
        if (DriveOnly(s)) s += "\\";
        else if (s.Length > 2 && Letter(s[0]) && s[1] == ':' && s[2] != '\\') s = s[..2] + "\\" + s[2..];
        if (s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            if (ShareHead(s) == 0) return No(@"type a share too, like \\server\share");
        }
        else if (!DriveRooted(s))
        {
            if (string.IsNullOrEmpty(c.Cwd) || IsVirtual(c.Cwd)) return No(@"type a full path, like C:\Users");
            s = JoinPath(c.Cwd, s);
        }
        string? n = NormPath(s);
        return n != null ? new(n, null) : No(@"that is not a folder path (try C:\ or \\server\share)");
    }
}
