using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>How much a .zip may hold before it is refused.</summary>
public sealed record ZipLimits(int Entries = 20_000, long Bytes = 4L * 1024 * 1024 * 1024);

/// <summary>
/// The folder half of <see cref="SafeFile"/> for the wallpaper library: copy in, move aside, delete, unzip. The ONLY code in
/// this folder that changes a file (WallpaperFilesTests reads the sources and says so), and every method asks the same
/// <see cref="WriteGate"/> first. Links are never followed and never copied. Every method answers null, else words or a code;
/// none throws, except for a cancel.
/// </summary>
public sealed class WallpaperFiles
{
    readonly Action<int> _sleep;
    readonly Action<string> _log;

    public WallpaperFiles(SafeFile safe, Action<int>? sleep = null, Action<string>? log = null)
    {
        _log = log ?? (_ => { });
        Safe = safe ?? throw new ArgumentNullException(nameof(safe));
        _sleep = sleep ?? System.Threading.Thread.Sleep;
    }

    public SafeFile Safe { get; }

    /// <summary>A failure in plain words for him; its code goes to the log only, after <paramref name="doing"/>.</summary>
    internal string Why(string code, string doing)
    {
        if (WallpaperPaths.IsCode(code)) _log($"{doing} failed ({code})");
        return WallpaperPaths.Why(code);
    }

    internal string Why(Exception e, string doing) => Why(Code(e), doing);

    string? No(string path) => Safe.Gate.Refusal(path);

    /// Moving a folder with an open file in it fails as "access denied", which .NET gives as a plain IOException.
    static string Code(Exception e) => e is IOException && (e.HResult & 0xFFFF) == 5 ? "EPERM" : SafeFile.Code(e);

    /// <summary>Copy one file in. <paramref name="stop"/> is asked between blocks. A failed copy leaves nothing behind.</summary>
    public string? CopyFile(string source, string target, Func<bool>? stop = null)
    {
        if (No(target) is string no) return no;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            long left = long.MaxValue;
            return WriteFrom(from, target, FileMode.Create, ref left, stop);
        } catch (Exception e) { return Code(e); }
    }

    /// Copies a stream to a new file, taking its size off <paramref name="left"/>. "TOOBIG" when that runs out.
    string? WriteFrom(Stream from, string target, FileMode mode, ref long left, Func<bool>? stop)
    {
        bool made = false;
        string? bad = null;
        try {
            using var to = new FileStream(target, mode, FileAccess.Write, FileShare.None, 1);
            made = true;
            var buf = new byte[1 << 18];
            for (int n; bad == null && (n = from.Read(buf)) > 0;) {
                if (stop?.Invoke() == true) bad = "it was stopped";
                else if ((left -= n) < 0) bad = "TOOBIG";
                else to.Write(buf, 0, n);
            }
        } catch (Exception e) { bad = e is InvalidDataException ? "it is damaged" : Code(e); }
        if (bad != null && made) Safe.Remove(target);
        return bad;
    }

    /// <summary>Copy a folder's files and subfolders in, over what is there. Links are left out and counted.</summary>
    public string? CopyFolder(string source, string target, out int linksLeftOut, Func<bool>? stop = null)
    {
        linksLeftOut = 0;
        if (No(target) is string no) return no;
        try {
            var todo = new Stack<(DirectoryInfo From, string To)>();
            todo.Push((new DirectoryInfo(source), target));
            while (todo.Count > 0) {
                var (from, to) = todo.Pop();
                Directory.CreateDirectory(to);
                foreach (var f in from.EnumerateFileSystemInfos()) {
                    if (WallpaperPaths.IsLink(f)) { linksLeftOut++; continue; }
                    string dst = Path.Combine(to, f.Name);
                    if (f is DirectoryInfo d) { todo.Push((d, dst)); continue; }
                    if (CopyFile(f.FullName, dst, stop) is string bad) return bad;
                }
            }
            return null;
        } catch (Exception e) { return Code(e); }
    }

    /// <summary>Rename a folder, trying again while Windows holds a file in it. Answers the last code when it never let go.</summary>
    public string? MoveFolder(string from, string to, int tries = 12, int waitMs = 250)
    {
        if ((No(from) ?? No(to)) is string no) return no;
        for (int i = 1; ; i++) {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Directory.Move(from, to);
                return null;
            } catch (Exception e) {
                string code = Code(e);
                // A folder with an open file inside answers "access denied"; one already there will not change by waiting.
                bool wait = code is "EBUSY" or "EPERM" or "EACCES" && !Directory.Exists(to) && Directory.Exists(from);
                if (!wait || i >= tries) return code;
                _sleep(waitMs);
            }
        }
    }

    /// <summary>Delete a folder for good. A link inside it is removed as a link; what it points at is not touched.</summary>
    public string? RemoveFolder(string dir)
    {
        if (No(dir) is string no) return no;
        try {
            var root = new DirectoryInfo(dir);
            if (!root.Exists) return null;
            if (WallpaperPaths.IsLink(root)) { root.Delete(); return null; }
            var todo = new Stack<DirectoryInfo>();
            todo.Push(root);
            while (todo.Count > 0)
                foreach (var f in todo.Pop().GetFileSystemInfos()) {
                    // By hand: a recursive delete takes a folder link away too, but then answers "access denied".
                    if (WallpaperPaths.IsLink(f)) { f.Delete(); continue; }
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                    if (f is DirectoryInfo d) todo.Push(d);
                }
            Directory.Delete(dir, recursive: true);
            return null;
        } catch (Exception e) { return Code(e); }
    }

    /// <summary>Unzip into a new folder. Every name is checked before the first file is written, and the sizes are counted as
    /// they are unpacked (a zip may lie about them). On any no, the folder is removed.</summary>
    public string? Unzip(string zip, string dir, ZipLimits? limits = null, Func<bool>? stop = null)
    {
        if (No(dir) is string no) return no;
        limits ??= new ZipLimits();
        string? bad;
        try {
            if (Directory.Exists(dir)) return "EEXIST";
            using var a = ZipFile.OpenRead(zip);
            bad = Unpack(a, dir, limits, stop);
        } catch (InvalidDataException) { bad = "it is not a .zip file, or it is damaged"; }
        catch (Exception e) { bad = Why(e, "unzipping"); }
        if (bad != null) RemoveFolder(dir);
        return bad;
    }

    string? Unpack(ZipArchive a, string dir, ZipLimits limits, Func<bool>? stop)
    {
        if (a.Entries.Count > limits.Entries) return $"it holds {a.Entries.Count} files, and {limits.Entries} is the most Mantle unpacks";
        string tooBig = string.Create(CultureInfo.InvariantCulture, $"it unpacks to more than {limits.Bytes / (1024.0 * 1024 * 1024):0.#} GB, which is the most Mantle unpacks");
        long said = 0;
        var plan = new List<(ZipArchiveEntry Entry, string To, bool Folder)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in a.Entries) {
            string name = e.FullName.Replace('\\', '/');
            while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            if (name.Length == 0) continue;
            bool folder = name.EndsWith('/');
            if (!SafeName(folder ? name[..^1] : name)) return "a file in it has a name that does not stay inside the wallpaper's own folder";
            if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (e.ExternalAttributes & 0x400) != 0) return "it holds a link to another place on the disk";
            string to = Path.GetFullPath(Path.Combine(dir, name.Replace('/', '\\')));
            if (!WallpaperPaths.Inside(dir, to)) return "a file in it has a name that does not stay inside the wallpaper's own folder";
            if (!folder && !seen.Add(to)) return "it holds the same file twice";
            said += Math.Max(0, e.Length);
            if (said > limits.Bytes || said < 0) return tooBig;
            plan.Add((e, to, folder));
        }
        Directory.CreateDirectory(dir);
        long left = limits.Bytes;
        foreach (var (e, to, folder) in plan) {
            Directory.CreateDirectory(folder ? to : Path.GetDirectoryName(to)!);
            if (folder) continue;
            using var s = e.Open();
            string? bad = WriteFrom(s, to, FileMode.CreateNew, ref left, stop);
            if (bad != null) return bad == "TOOBIG" ? tooBig : Why(bad, "unzipping");
        }
        return null;
    }

    /// Relative, no step up, no drive or stream, no name Windows would quietly change into another one.
    static bool SafeName(string name)
    {
        if (name.Length is 0 or > 1024 || name[0] == '/') return false;
        foreach (var part in name.Split('/')) {
            if (part.Length == 0 || part[^1] is '.' or ' ') return false;
            foreach (char c in part) if (c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') return false;
            string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[^1]))) return false;
        }
        return true;
    }
}
