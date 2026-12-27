// FilesZip.cs - making a ZIP file and taking one apart, for Mantle Files (lib/features/_files-zip.js). Runs on a worker
// thread; the feature starts it as a job. The rules that keep files safe:
//   - an archive and every extracted file are created only where nothing is (CreateNew): nothing is ever written over;
//   - what is cleaned up after a stop or a failure is exactly what this run created, never a folder's other contents;
//   - an entry's name is only ever a plain path under the destination: no drive, no "..", no device, no trailing dot;
//   - an entry that fails its checksum is removed, and named in the result.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Mantle.Core.Features.Files;

/// A stop with words a person can read.
public sealed class FilesStopException : Exception, Platform.ISaid { public FilesStopException(string why) : base(why) { } public bool Named => true; }

public static class FilesZip
{
    public const string NotZip = "this is not a ZIP file, or it is damaged";
    public const string OnlyLinks = "there is nothing to compress: links to other places are left out of a ZIP file";
    public const string BadEntryName = "its name is not allowed on Windows or would land outside the destination folder, so it was skipped";
    public const string Locked = "it is password-protected (encrypted zips are not supported yet)";
    public const string Damaged = "its contents do not match its checksum (the zip is damaged), so it was not kept";
    public const string Unreadable = "it is damaged, or packed in a way Mantle cannot read yet";
    public const string Twice = "a file with that name was already extracted (a duplicate entry)";
    public const string TooMuch = "it holds more data than the zip says (a damaged or unsafe zip), so it was not kept";

    static readonly HashSet<string> Packed = new(
        ".jpg .jpeg .png .gif .webp .avif .heic .mp4 .mkv .mov .webm .avi .mp3 .m4a .aac .ogg .opus .flac .zip .7z .rar .gz .tgz .bz2 .xz .zst .cab .msi .docx .xlsx .pptx .jar .apk .woff .woff2 .pdf".Split(' '),
        StringComparer.OrdinalIgnoreCase);

    public readonly record struct Progress(long Done, long Total, int Items, int ItemsTotal, string Item);
    public sealed record Zipped(int Files, int Dirs, long Bytes, int Links);
    public sealed record Failed(string Name, string Why);
    public sealed record Unzipped(int Files, int Dirs, long Bytes, IReadOnlyList<Failed> Failed);

    sealed record Source(string Path, string Name, bool Dir, long Size, DateTime When);

    static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
    public static bool IsLink(FileSystemInfo f) => (f.Attributes & FileAttributes.ReparsePoint) != 0 && f.LinkTarget != null;

    /// <summary>Pack the items (files and folders) into a new archive. Throws when any of them cannot be read: an archive that
    /// silently lacks a file is worse than none. A stop or a failure removes the archive this call made.</summary>
    public static Zipped Zip(IReadOnlyList<string> items, string dest, Action<Progress>? onProgress, CancellationToken stop)
    {
        var all = new List<Source>();
        int links = 0;
        var tops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in items)
        {
            string top = Free(FilesPaths.Name(item).Replace(":", ""), n => !tops.Add(n));
            FileSystemInfo at = Directory.Exists(item) ? new DirectoryInfo(item) : new FileInfo(item);
            if (!at.Exists) throw new FilesStopException($"{FilesPaths.Name(item)}: {FilesWords.Gone}");
            Collect(at, top);
        }
        void Collect(FileSystemInfo at, string name)
        {
            stop.ThrowIfCancellationRequested();
            if (IsLink(at)) { links++; return; }
            if (at is FileInfo f) { all.Add(new(f.FullName, name, false, f.Length, f.LastWriteTime)); return; }
            all.Add(new(at.FullName, name + "/", true, 0, at.LastWriteTime));
            FileSystemInfo[] inside;
            try { inside = ((DirectoryInfo)at).GetFileSystemInfos("*", Everything); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new FilesStopException($"{at.Name}: {FilesWords.Of(e)}"); }
            foreach (var x in inside.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)) Collect(x, name + "/" + x.Name);
        }
        if (all.Count == 0) throw new FilesStopException(OnlyLinks);

        long total = all.Sum(s => s.Size), done = 0;
        int files = 0, dirs = 0, at_ = 0;
        var buf = new byte[256 * 1024];
        var file = new FileStream(dest, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);      // throws, and removes nothing, when something is there
        try
        {
            using (file)
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
                foreach (var s in all)
                {
                    stop.ThrowIfCancellationRequested();
                    var e = zip.CreateEntry(s.Name, s.Dir || Packed.Contains(System.IO.Path.GetExtension(s.Name)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    e.LastWriteTime = s.When.Year is < 1980 or > 2107 ? new DateTime(1980, 1, 1) : s.When;
                    at_++;
                    if (s.Dir) { dirs++; continue; }
                    Stream from;
                    try { from = new FileStream(s.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new FilesStopException($"{FilesPaths.Name(s.Path)}: {FilesWords.Of(x)}"); }
                    using (from)
                    using (var to = e.Open())
                        for (; ; )
                        {
                            stop.ThrowIfCancellationRequested();
                            int n;
                            try { n = from.Read(buf); }
                            catch (IOException x) { throw new FilesStopException($"{FilesPaths.Name(s.Path)}: {FilesWords.Of(x)}"); }
                            if (n == 0) break;
                            to.Write(buf, 0, n);
                            done += n;
                            onProgress?.Invoke(new(done, Math.Max(total, done), at_, all.Count, FilesPaths.Name(s.Path)));
                        }
                    files++;
                }
        }
        catch
        {
            try { File.Delete(dest); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return new Zipped(files, dirs, done, links);
    }

    /// "a.txt" -> "a (2).txt" until it is free (the same way everywhere in Files).
    public static string Free(string name, Func<string, bool> taken, bool folder = false)
    {
        if (!taken(name)) return name;
        string ext = folder ? "" : System.IO.Path.GetExtension(name), stem = name[..^ext.Length];
        if (stem.Length == 0) (stem, ext) = (name, "");
        for (int i = 2; ; i++) if ($"{stem} ({i}){ext}" is var n && !taken(n)) return n;
    }

    /// <summary>Unpack into a NEW folder. One bad entry does not stop the rest; it is named in the answer. A stop, a full disk or an
    /// archive that cannot be read takes away what this call had made.</summary>
    public static Unzipped Unzip(string zipPath, string dest, Action<Progress>? onProgress, CancellationToken stop)
    {
        using var file = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        ZipArchive zip;
        try { zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true, Encoding.Latin1); _ = zip.Entries.Count; }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException) { throw new FilesStopException(NotZip); }
        using var _z = zip;
        if (Directory.Exists(dest) || File.Exists(dest)) throw new FilesStopException(FilesWords.Exists);
        if (!Directory.Exists(FilesPaths.Parent(dest))) throw new FilesStopException(FilesWords.Gone);

        byte[]? mark = Mark(zipPath);
        var failed = new List<Failed>();
        var madeFiles = new List<string>();
        var madeDirs = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0, done = 0;
        foreach (var e in zip.Entries) total = unchecked(total + Math.Max(0, e.Length)) is var t && t >= 0 ? t : long.MaxValue;
        int files = 0, dirs = 0, at = 0;
        var buf = new byte[256 * 1024];

        void MakeDir(string d)
        {
            if (known.Contains(d)) return;
            if (!d.Equals(dest, StringComparison.OrdinalIgnoreCase)) MakeDir(FilesPaths.Parent(d)!);
            if (!Directory.Exists(d)) { Directory.CreateDirectory(d); madeDirs.Add(d); }
            known.Add(d);
        }
        try
        {
            MakeDir(dest);
            foreach (var e in zip.Entries)
            {
                stop.ThrowIfCancellationRequested();
                at++;
                string name = NameOf(e.FullName), shown = name.Length > 200 ? name[..200] : name;
                bool dir = name.EndsWith('/') || name.EndsWith('\\');
                if (Target(dest, name) is not { } to) { failed.Add(new(shown, BadEntryName)); continue; }
                bool made = false;
                try
                {
                    if (dir) { MakeDir(to); dirs++; continue; }
                    if (e.IsEncrypted) { failed.Add(new(shown, Locked)); continue; }
                    MakeDir(FilesPaths.Parent(to)!);
                    if (Directory.Exists(to)) { failed.Add(new(shown, Twice)); continue; }
                    string? why = null;
                    using (var from = e.Open())
                    using (var f = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        made = true;
                        madeFiles.Add(to);
                        uint crc = 0xFFFFFFFF;
                        long size = 0;
                        for (; ; )
                        {
                            stop.ThrowIfCancellationRequested();
                            int n;
                            try { n = from.Read(buf); }
                            catch (Exception x) when (x is InvalidDataException or EndOfStreamException) { why = Unreadable; break; }
                            if (n == 0) break;
                            size += n;
                            if (size > e.Length) { why = TooMuch; break; }
                            crc = Crc(crc, buf.AsSpan(0, n));
                            f.Write(buf, 0, n);
                            done += n;
                            onProgress?.Invoke(new(done, Math.Max(total, done), at, zip.Entries.Count, shown[(shown.LastIndexOf('/') + 1)..]));
                        }
                        if (why == null && (size != e.Length || ~crc != e.Crc32)) why = Damaged;
                    }
                    if (why != null) { Remove(to); madeFiles.Remove(to); failed.Add(new(shown, why)); continue; }
                    if (mark != null) try { File.WriteAllBytes(to + ":Zone.Identifier", mark); } catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException) { }
                    try { File.SetLastWriteTime(to, e.LastWriteTime.DateTime); } catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { }
                    files++;
                }
                catch (InvalidDataException) { Drop(Unreadable); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    int code = x.HResult & 0xFFFF;
                    if (code is 112 or 39) throw new FilesStopException(FilesWords.Full);
                    Drop(!made && code is 80 or 183 ? Twice : $"it could not be written ({FilesWords.Of(x)})");
                }
                void Drop(string why)
                {
                    if (made) { Remove(to); madeFiles.Remove(to); }
                    failed.Add(new(shown, why));
                }
            }
        }
        catch
        {
            foreach (string f in madeFiles) Remove(f);
            for (int i = madeDirs.Count - 1; i >= 0; i--)
                try { Directory.Delete(madeDirs[i], false); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }     // something else is in it: it stays
            throw;
        }
        return new Unzipped(files, dirs, done, failed);
    }

    static void Remove(string p) { try { File.Delete(p); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    /// Windows' "this came from the internet" mark on the archive; what comes out of it gets the same one, as Explorer does.
    static byte[]? Mark(string zip)
    {
        try
        {
            using var s = new FileStream(zip + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.Read);
            if (s.Length is 0 or > 4096) return null;
            var b = new byte[s.Length];
            s.ReadExactly(b);
            return b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return null; }
    }

    /// The archive is opened as Latin-1; a name that is really UTF-8 without saying so is read as UTF-8.
    internal static string NameOf(string raw)
    {
        if (raw.All(c => c < 0x80) || raw.Any(c => c > 0xFF)) return raw;
        try { return new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(raw)); } catch (DecoderFallbackException) { return raw; }
    }

    /// <summary>Where an entry goes, or null when its name may not be used.</summary>
    public static string? Target(string dest, string name)
    {
        string n = name.Replace('\\', '/');
        if (n.EndsWith('/')) n = n[..^1];
        if (n.Length == 0 || n[0] == '/') return null;
        var parts = n.Split('/').Where(p => p.Length > 0 && p != ".").ToArray();
        if (parts.Length == 0) return null;
        foreach (string p in parts)
            if (p == ".." || FilesPaths.BadName(p) != null || Device(p)) return null;
        string to = FilesPaths.Join(dest, string.Join('\\', parts));
        return to.Length <= FilesPaths.PathMax && FilesPaths.IsInside(dest, to) ? to : null;
    }

    static bool Device(string p)
    {
        int dot = p.IndexOf('.');
        string stem = (dot < 0 ? p : p[..dot]).TrimEnd(' ').ToLowerInvariant();
        return stem is "con" or "prn" or "aux" or "nul" or "conin$" or "conout$"
            || (stem.Length == 4 && stem[..3] is "com" or "lpt" && "0123456789\u00B9\u00B2\u00B3".Contains(stem[^1]));
    }

    static readonly uint[] Table = MakeTable();
    static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
        return t;
    }
    static uint Crc(uint c, ReadOnlySpan<byte> b) { foreach (byte x in b) c = Table[(c ^ x) & 0xFF] ^ (c >> 8); return c; }
}
