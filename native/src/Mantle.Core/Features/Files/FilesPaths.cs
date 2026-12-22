using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Files;

/// <summary>
/// Mantle Files' path rules, ported from lib/features/_files-core.js (normPath, parentOf, isInside, crumbs, startFolder,
/// folderToSave, statMayBlock, sandboxRoot, guardWrite). Pure: nothing here touches the disk except through the given calls.
/// The normalising is done by hand, never by <see cref="Path.GetFullPath(string)"/>: that one drops the dots and spaces a
/// name ends with, so an operation on "note." would land on another file, "note".
/// </summary>
public static class FilesPaths
{
    public const string Home = "mantle:home", ThisPc = "mantle:thispc", Recycle = "mantle:recycle", Network = "mantle:network";
    public const int PathMax = 32767;   // Windows' longest path (the \\?\ limit)

    public static readonly IReadOnlyDictionary<string, string> KnownLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["desktop"] = "Desktop", ["downloads"] = "Downloads", ["documents"] = "Documents", ["pictures"] = "Pictures",
        ["music"] = "Music", ["videos"] = "Videos", ["onedrive"] = "OneDrive", ["home"] = "Home folder", ["recent"] = "Recent",
    };

    public static bool IsVirtual(string? p) => p is Home or ThisPc or Recycle or Network;

    static bool IsLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
    static bool HasDrive(string s) => s.Length >= 2 && IsLetter(s[0]) && s[1] == ':';

    /// <summary>One spelling per folder, or null when it is not a path to a real file or folder (or one of the four
    /// mantle: places): no device paths, no alternate data streams, no wildcards or control characters.</summary>
    public static string? Norm(string? p)
    {
        if (p == null || p.Length > PathMax) return null;
        string s = p.Trim();
        if (s.Length > 1 && s[0] == '"' && s[^1] == '"') s = s[1..^1].Trim();
        if (s.Length == 0) return null;
        if (IsVirtual(s)) return s;
        s = s.Replace('/', '\\');
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            if (s.Length >= 7 && HasDrive(s[4..]) && s[6] == '\\') s = s[4..];
            else if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s[8..];
        }
        if (s.Length == 2 && HasDrive(s)) s += "\\";
        bool unc = s.StartsWith(@"\\", StringComparison.Ordinal);
        if (!unc && !(s.Length >= 3 && HasDrive(s) && s[2] == '\\')) return null;
        if (unc)
        {
            var parts = s[2..].Split('\\');
            if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return null;   // \\server alone is not a folder
            if (parts[0] is "." or "?") return null;                                              // \\.\ and \\?\ device paths
        }
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 0x20 || c is '<' or '>' or '"' or '|' or '?' or '*') return null;
            if (c == ':' && (unc || i >= 2)) return null;
        }
        // the root (C:\ or \\server\share), then the rest with "." and ".." worked out; ".." never climbs above the root
        string root; string[] segs;
        if (unc)
        {
            var parts = s[2..].Split('\\');
            root = @"\\" + parts[0] + "\\" + parts[1];
            segs = parts[2..];
        }
        else { root = char.ToUpperInvariant(s[0]) + ":"; segs = s[3..].Split('\\'); }
        var keep = new List<string>();
        foreach (string seg in segs)
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..") { if (keep.Count > 0) keep.RemoveAt(keep.Count - 1); continue; }
            keep.Add(seg);
        }
        if (keep.Count == 0) return unc ? root : root + "\\";
        return root + "\\" + string.Join('\\', keep);
    }

    /// One real (not virtual) path, or null.
    public static string? Real(string? v) { string? p = Norm(v); return p != null && !IsVirtual(p) ? p : null; }

    public static bool IsRoot(string? p)
    {
        string s = p ?? "";
        if (HasDrive(s) && (s.Length == 2 || s.Length == 3 && s[2] == '\\')) return true;
        if (!s.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var parts = s[2..].TrimEnd('\\').Split('\\');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0;
    }

    public static string? Parent(string? p)
    {
        string? n = Norm(p);
        if (n == null || IsVirtual(n) || IsRoot(n)) return null;
        int i = n.LastIndexOf('\\');
        return i <= 0 ? null : Norm(n[..i]);
    }

    /// The last part of a path ("" for a root), as path.win32.basename.
    public static string Name(string? p)
    {
        string s = (p ?? "").TrimEnd('\\', '/');
        if (s.Length == 2 && HasDrive(s)) return "";
        int i = s.LastIndexOfAny(new[] { '\\', '/' });
        return i < 0 ? s : s[(i + 1)..];
    }

    public static string Join(string dir, string name) => dir.EndsWith('\\') ? dir + name : dir + "\\" + name;

    /// <summary>Is p the root folder itself or something in it? By whole names, never by a bare prefix.</summary>
    public static bool IsInside(string? root, string? p)
    {
        string? r = Norm(root), n = Norm(p);
        if (r == null || n == null || IsVirtual(r) || IsVirtual(n)) return false;
        string a = r.TrimEnd('\\');
        return n.Equals(a, StringComparison.OrdinalIgnoreCase) || n.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase)
            || n.TrimEnd('\\').Equals(a, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Same(string? a, string? b) => a != null && b != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    public sealed record Crumb(string Label, string Path);

    public static IReadOnlyList<Crumb> Crumbs(string? p, IReadOnlyDictionary<string, string>? names = null)
    {
        string? n = Norm(p);
        if (n == null) return Array.Empty<Crumb>();
        if (n == Home) return new[] { new Crumb("Home", n) };
        if (n == ThisPc) return new[] { new Crumb("This PC", n) };
        if (n == Recycle) return new[] { new Crumb("Recycle Bin", n) };
        if (n == Network) return new[] { new Crumb("Network", n) };
        string Label(string path, string dflt) => names != null && names.TryGetValue(path.ToLowerInvariant(), out var l) && l.Length > 0 ? l : dflt;
        var o = new List<Crumb>();
        string root, rest;
        if (n.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = n[2..].Split('\\');
            root = @"\\" + parts[0] + "\\" + parts[1];
            rest = string.Join('\\', parts[2..]);
            o.Add(new("Network", Network));
            o.Add(new(Label(root, root[2..]), root));
        }
        else
        {
            root = n[..3]; rest = n[3..];
            o.Add(new("This PC", ThisPc));
            o.Add(new(Label(root, root[..2]), root));
        }
        string cur = root.TrimEnd('\\');
        foreach (string seg in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            cur += "\\" + seg;
            o.Add(new(Label(cur, seg), cur));
        }
        return o;
    }

    // ---- the start folder ----

    public enum Kind { Gone, Dir, File, Unreachable }
    public sealed record Start(string Path, string? Select = null, string? Note = null);

    /// <summary>The saved last folder made a FOLDER: itself, the folder a saved file is in, the nearest folder still there
    /// above it, or Home, each with the plain note the window shows.</summary>
    public static Start StartFolder(string? saved, Func<string, Kind> kind)
    {
        if (string.IsNullOrEmpty(saved)) return new(Home);
        string? n = Norm(saved);
        if (n == null) return new(Home, null, "Your last folder could not be read back, so Mantle Files opened Home.");
        if (IsVirtual(n)) return new(n);
        var k = kind(n);
        if (k == Kind.Dir) return new(n);
        string? up = Parent(n);
        if (k == Kind.File && up != null && kind(up) == Kind.Dir) return new(up, Name(n));
        for (int i = 0; up != null && i < 64; i++, up = Parent(up))
            if (kind(up) == Kind.Dir) return new(up, null, "Your last folder is gone, so Mantle Files opened the folder it was in.");
        return new(Home, null, "Your last folder is gone, so Mantle Files opened Home.");
    }

    /// The saved folder and every folder above it, in <see cref="StartFolder"/>'s order.
    public static IReadOnlyList<string> StartChain(string? saved)
    {
        string? n = Norm(saved);
        var o = new List<string>();
        if (n == null || IsVirtual(n)) return o;
        o.Add(n);
        string? up = Parent(n);
        for (int i = 0; up != null && i < 64; i++, up = Parent(up)) o.Add(up);
        return o;
    }

    public static string? FolderToSave(string? p, Func<string, Kind> kind)
    {
        string? n = Norm(p);
        if (n == null) return null;
        if (IsVirtual(n)) return n;
        var k = kind(n);
        if (k == Kind.Dir) return n;
        if (k == Kind.File) { string? up = Parent(n); return up != null && kind(up) == Kind.Dir ? up : null; }
        return null;
    }

    /// <summary>May asking about this path hang (a share, a network drive, a letter the drive list has not named)? Such a
    /// path is never asked about while a window is opening.</summary>
    public static bool StatMayBlock(string? p, IEnumerable<(string Path, string Type)>? drives, string? sysDrive)
    {
        if (string.IsNullOrEmpty(p) || !HasDrive(p) || p.Length > 2 && p[2] is not ('\\' or '/')) return true;
        char l = char.ToUpperInvariant(p[0]);
        if (!string.IsNullOrEmpty(sysDrive) && char.ToUpperInvariant(sysDrive[0]) == l) return false;
        foreach (var (path, type) in drives ?? Array.Empty<(string, string)>())
            if (path.Length > 0 && char.ToUpperInvariant(path[0]) == l) return type.ToLowerInvariant() is not ("fixed" or "removable" or "ram");
        return true;
    }

    // ---- the test guard (the second one: the passive sidecar has its own, FilesGuard.cs) ----

    public sealed record Sandbox(string? Root, string? Why = null);

    public static Sandbox SandboxRoot(string? env, string tmp, Func<string, bool>? exists)
    {
        if (string.IsNullOrEmpty(env)) return new(null, "MANTLE_FILES_SANDBOX is not set, so a test run writes nothing");
        string? r = Norm(env);
        if (r == null || IsVirtual(r)) return new(null, "MANTLE_FILES_SANDBOX is not an absolute folder path");
        if (!IsInside(tmp, r) || Same(Norm(tmp), r)) return new(null, "MANTLE_FILES_SANDBOX must be inside the temp folder");
        if (!r.ToLowerInvariant().Split('\\').Contains("sandbox")) return new(null, "MANTLE_FILES_SANDBOX must have a folder named \"sandbox\" in its path");
        if (exists != null && !exists(r)) return new(null, "MANTLE_FILES_SANDBOX does not exist");
        return new(r);
    }

    /// <summary>In a test, every path a write touches must be inside the sandbox, also after links are followed
    /// (<paramref name="real"/>: the resolved path of something that exists, else null). Null = allowed, else why not.</summary>
    public static string? GuardWrite(bool test, Sandbox sandbox, IEnumerable<string?> paths, Func<string, string?>? real)
    {
        if (!test) return null;
        if (sandbox.Root == null) return $"test mode: writes are refused ({sandbox.Why ?? "no sandbox"})";
        string realRoot = Norm(real?.Invoke(sandbox.Root)) ?? sandbox.Root;
        foreach (string? raw in paths)
        {
            string? p = Real(raw);
            if (p == null) return "test mode: a write needs real paths inside the files test sandbox";
            if (!IsInside(sandbox.Root, p)) return "test mode: outside the files test sandbox, refused";
            if (real == null) continue;
            for (string? probe = p; probe != null; probe = Parent(probe))
            {
                string? at = real(probe);
                if (at == null) continue;
                if (!IsInside(realRoot, at) && !IsInside(sandbox.Root, at)) return "test mode: a link inside the sandbox points outside it, refused";
                break;
            }
        }
        return null;
    }

    static readonly Regex Reserved = new(@"\A(con|prn|aux|nul|com[0-9]|lpt[0-9])(\..*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// Why Windows will not take this name, or null.
    public static string? BadName(string? name)
    {
        string s = name ?? "";
        if (s.Trim().Length == 0) return "a name cannot be empty";
        if (s.Any(c => c < 0x20 || c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|')) return "a name cannot contain \\ / : * ? \" < > |";
        if (s[^1] is '.' or ' ') return "a name cannot end with a dot or a space";
        if (Reserved.IsMatch(s)) return "that name is reserved by Windows";
        if (s.Length > 255) return "a name can be at most 255 characters";
        return null;
    }

    /// <summary>Does any part of the path as given end in a dot or a space? Windows' own path calls drop those, so an
    /// operation on it would reach ANOTHER file ("note." becomes "note"). Such a path is never written to.</summary>
    public static bool Slips(string raw) =>
        raw.Replace('/', '\\').Split('\\').Any(s => s.Length > 0 && s is not ("." or "..") && s[^1] is '.' or ' ');
}
