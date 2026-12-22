// FilesGrep.cs - "search inside files": names AND the text in files, read by Mantle itself, no Windows index
// (lib/features/_files-grep.js). Runs on worker threads and only ever reads. Links are neither listed nor followed, so a
// search ends and stays in its folder. What was left out is counted, never hidden: denied, skipped (not text, too big), capped.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Files;

public static class FilesGrep
{
    public const int Max = 5000, FileMax = 8 << 20, DocMax = 16 << 20, SnipLen = 90;
    const int Reads = 4, Chunk = 64, BatchItems = 200, BatchMs = 60;

    public sealed record Hit(string Path, string Name, bool Dir, long Size, long Modified, long Created, bool Content, string? Snip);
    public sealed record Stats(int Count, bool Capped, int Denied, int Skipped, int Read, long Ms);

    static readonly HashSet<string> Binary = new(
        (".exe .dll .sys .msi .cab .iso .img .vhd .vhdx .bin .dat .db .sqlite .pak .jar .class .pyc .o .obj .lib .pdb .zip .7z .rar .gz .tgz .bz2 .xz .zst " +
         ".png .jpg .jpeg .gif .bmp .webp .heic .heif .tif .tiff .ico .psd .raw .cr2 .nef .dng .avif .mp3 .wav .flac .aac .m4a .ogg .opus .wma .mp4 .mkv .mov .avi .wmv .webm .m4v " +
         ".ttf .otf .woff .woff2 .pdf .doc .xls .ppt .pst .ost .lnk .url .blend .fbx .unitypackage .apk .appx .msix .node .wasm").Split(' '), StringComparer.OrdinalIgnoreCase);

    /// Which parts of an Office or OpenDocument file hold its words.
    static readonly Dictionary<string, Regex> Docs = MakeDocs();
    static Dictionary<string, Regex> MakeDocs()
    {
        static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Regex word = R(@"\Aword/(document|header\d*|footer\d*|footnotes|endnotes)\.xml\z"), sheet = R(@"\Axl/(sharedStrings|worksheets/sheet\d+)\.xml\z"),
            slide = R(@"\Appt/(slides/slide\d+|notesSlides/notesSlide\d+)\.xml\z"), open = R(@"\Acontent\.xml\z");
        return new(StringComparer.OrdinalIgnoreCase) { [".docx"] = word, [".docm"] = word, [".xlsx"] = sheet, [".xlsm"] = sheet, [".pptx"] = slide, [".odt"] = open, [".ods"] = open, [".odp"] = open };
    }

    public static bool IsWild(string q) => q.Contains('*') || q.Contains('?');

    /// <summary>Does the name match? Plain words anywhere in it; with * or ? the whole name. No regular expression: the pattern
    /// is the person's, and one could take for ever.</summary>
    public static bool NameMatches(string name, string query)
    {
        string n = name.ToLowerInvariant(), q = query.Trim().ToLowerInvariant();
        if (!IsWild(q)) return n.Contains(q, StringComparison.Ordinal);
        int i = 0, j = 0, star = -1, mark = 0;
        while (i < n.Length)
        {
            if (j < q.Length && q[j] == '*') { star = j++; mark = i; }
            else if (j < q.Length && (q[j] == '?' || q[j] == n[i])) { i++; j++; }
            else if (star >= 0) { j = star + 1; i = ++mark; }
            else return false;
        }
        while (j < q.Length && q[j] == '*') j++;
        return j == q.Length;
    }

    /// <summary>Search <paramref name="root"/> breadth first. Throws when the root itself cannot be read, and on a stop.</summary>
    public static Stats Search(string root, string query, Action<IReadOnlyList<Hit>> onBatch, CancellationToken stop, int max = Max)
    {
        long t0 = Environment.TickCount64, sent = t0;
        string q = query.Trim();
        bool contents = !IsWild(q);
        int count = 0, denied = 0, skipped = 0, read = 0;
        bool capped = false;
        var batch = new List<Hit>();
        void Flush(bool now)
        {
            if (batch.Count == 0 || (!now && batch.Count < BatchItems && Environment.TickCount64 - sent < BatchMs)) return;
            onBatch(batch.ToArray());
            batch.Clear();
            sent = Environment.TickCount64;
        }
        void Add(Hit h) { if (count >= max) { capped = true; return; } batch.Add(h); count++; }

        var every = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };
        var todo = new Queue<string>();
        todo.Enqueue(root);
        while (todo.Count > 0 && !capped)
        {
            stop.ThrowIfCancellationRequested();
            string dir = todo.Dequeue();
            FileSystemInfo[] all;
            try { all = new DirectoryInfo(dir).GetFileSystemInfos("*", every); }
            catch (Exception e) when (dir != root && e is IOException or UnauthorizedAccessException) { denied++; continue; }
            var kept = all.Where(x => !FilesZip.IsLink(x)).ToArray();
            for (int from = 0; from < kept.Length && !capped; from += Chunk)
            {
                stop.ThrowIfCancellationRequested();
                var part = kept.AsMemory(from, Math.Min(Chunk, kept.Length - from)).ToArray();
                var hits = new Hit?[part.Length];
                Parallel.For(0, part.Length, new ParallelOptions { MaxDegreeOfParallelism = Reads, CancellationToken = stop }, i =>
                {
                    var x = part[i];
                    bool isDir = x is DirectoryInfo;
                    if (NameMatches(x.Name, q)) { hits[i] = Of(x, false, null); return; }
                    if (isDir || !contents) return;
                    string? snip = null;
                    switch (Look((FileInfo)x, q, stop, out snip))
                    {
                        case Saw.Hit: Interlocked.Increment(ref read); hits[i] = Of(x, true, snip); break;
                        case Saw.Read: Interlocked.Increment(ref read); break;
                        case Saw.Skipped: Interlocked.Increment(ref skipped); break;
                        case Saw.Denied: Interlocked.Increment(ref denied); break;
                    }
                });
                foreach (var h in hits) if (h != null) Add(h);
                foreach (var x in part) if (x is DirectoryInfo) todo.Enqueue(x.FullName);
                Flush(false);
            }
        }
        Flush(true);
        return new Stats(count, capped, denied, skipped, read, Environment.TickCount64 - t0);
    }

    static Hit Of(FileSystemInfo x, bool content, string? snip) => new(x.FullName, x.Name, x is DirectoryInfo, x is FileInfo f ? f.Length : 0,
        new DateTimeOffset(x.LastWriteTimeUtc).ToUnixTimeMilliseconds(), new DateTimeOffset(x.CreationTimeUtc).ToUnixTimeMilliseconds(), content, snip);

    enum Saw { Empty, Read, Hit, Skipped, Denied }

    static Saw Look(FileInfo f, string q, CancellationToken stop, out string? snip)
    {
        snip = null;
        try
        {
            if (f.Length == 0) return Saw.Empty;
            Docs.TryGetValue(f.Extension, out var parts);
            if (Binary.Contains(f.Extension) || f.Length > (parts != null ? DocMax : FileMax)) return Saw.Skipped;
            // a file kept only online would be downloaded by reading it: left out, and counted
            if (((int)f.Attributes & 0x00441000) != 0) return Saw.Skipped;
            byte[] b;
            using (var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                b = new byte[(int)Math.Min(f.Length, DocMax)];
                int n = 0;
                for (int got; n < b.Length && (got = s.Read(b, n, b.Length - n)) > 0; n += got) stop.ThrowIfCancellationRequested();
                if (n < b.Length) Array.Resize(ref b, n);
            }
            string? text = parts != null ? DocText(b, parts) : TextOf(b);
            if (text == null) return Saw.Skipped;
            int at = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return Saw.Read;
            snip = Snippet(text, at, q.Length);
            return Saw.Hit;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Saw.Denied; }
        catch (InvalidDataException) { return Saw.Skipped; }
    }

    /// The text of a file, or null when it is not text.
    public static string? TextOf(byte[] b) => Decode(b, 4096, out _);

    public static string? Decode(byte[] b, int sniff, out string encoding)
    {
        encoding = "UTF-8";
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) { encoding = "UTF-16 LE"; return Encoding.Unicode.GetString(b, 2, b.Length - 2); }
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) { encoding = "UTF-16 BE"; return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2); }
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) { encoding = "UTF-8 (BOM)"; return Encoding.UTF8.GetString(b, 3, b.Length - 3); }
        if (b.AsSpan(0, Math.Min(b.Length, sniff)).Contains((byte)0)) return null;
        return Encoding.UTF8.GetString(b);
    }

    /// The words of an Office or OpenDocument file; stops at DocMax of unpacked text, whatever the file says its size is.
    static string DocText(byte[] b, Regex parts)
    {
        using var zip = new ZipArchive(new MemoryStream(b, false), ZipArchiveMode.Read);
        var sb = new StringBuilder();
        long total = 0;
        var buf = new byte[64 * 1024];
        foreach (var e in zip.Entries)
        {
            if (!parts.IsMatch(e.FullName)) continue;
            if (total + e.Length > DocMax) break;
            using var s = e.Open();
            using var m = new MemoryStream();
            for (int n; (n = s.Read(buf)) > 0;) { if ((total += n) > DocMax) return sb.ToString(); m.Write(buf, 0, n); }
            sb.Append(XmlText(Encoding.UTF8.GetString(m.GetBuffer(), 0, (int)m.Length))).Append('\n');
        }
        return sb.ToString();
    }

    /// XML to plain words: a paragraph, row or string ends a line, every other tag is a gap.
    public static string XmlText(string xml)
    {
        var sb = new StringBuilder(xml.Length / 2);
        for (int i = 0; i < xml.Length; i++)
        {
            if (xml[i] != '<') { sb.Append(xml[i]); continue; }
            int end = xml.IndexOf('>', i);
            if (end < 0) break;
            var tag = xml.AsSpan(i + 1, end - i - 1);
            sb.Append(tag is "/w:p" or "/a:p" or "/text:p" or "/row" or "/si" ? '\n' : ' ');
            i = end;
        }
        sb.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
        var o = new StringBuilder(sb.Length);
        foreach (char c in sb.ToString()) if (c is not (' ' or '\t')) o.Append(c); else if (o.Length > 0 && o[^1] != ' ') o.Append(' ');
        return o.ToString();
    }

    /// About 90 characters around the match, on one line, with dots where it was cut.
    public static string Snippet(string text, int at, int len)
    {
        int from = Math.Max(0, at - Math.Max(0, (SnipLen - len) / 2)), to = Math.Min(text.Length, from + SnipLen);
        if (from > 0 && char.IsLowSurrogate(text[from])) from++;
        if (to < text.Length && char.IsHighSurrogate(text[to - 1])) to--;
        string s = string.Join(' ', text[from..to].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (from > 0 ? "\u2026" : "") + s + (to < text.Length ? "\u2026" : "");
    }
}
