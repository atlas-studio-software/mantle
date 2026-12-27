using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Clips;

/// <summary>A clip that cannot be read or cut, in words the gallery shows as they are.</summary>
public sealed class ClipsMp4Exception : Exception, ISaid
{
    public ClipsMp4Exception(string why) : base(why) { }
}

/// <summary>What the gallery's tile needs of a movie; <paramref name="Why"/> is set when there is no index to read.</summary>
public sealed record ClipsMp4Info(long? DurationMs, int? Width, int? Height, string? Why = null);

/// <summary>A cut as made: where it really starts (the keyframe) and ends, the new file's size, how long it took.</summary>
public sealed record ClipsMp4Cut(long StartMs, long EndMs, long Bytes, long Ms);

/// <summary>
/// Reads and CUTS Game Bar's MP4s without re-encoding (lib/features/_clips-mp4.js, ported 1:1). A Game Bar file is a plain
/// ISO-BMFF movie (ftyp, mdat, moov; H.264 + AAC), so a trim copies the coded samples as they are: the video starts on
/// the KEYFRAME at or before the asked start (an H.264 frame can only be decoded from one), the audio from the same
/// moment, and both end at the asked end. Nothing is decoded: it is lossless and runs at disk speed.
///
/// STREAMING: a 500 MB clip is never read into memory. The index (moov) is read whole (over 64 MB is refused), the samples
/// are copied in runs of at most 4 MB through one reused buffer, and the new file is written to "&lt;name&gt;.part" then
/// renamed: a half-written trim is never left under a finished name, and the source is opened read-only.
///
/// REFUSED with a plain reason (the caller then re-encodes or says so): no index, a FRAGMENTED movie (moof), no video and
/// no audio track, a track without sample tables, and (over Electron, which threw a bare RangeError or ran out of memory)
/// an index whose tables do not fit inside it.
///
/// All of it is blocking file work: call it from a worker (ClipsEngine does), never on the host thread.
/// </summary>
public static class ClipsMp4
{
    public const int MaxMoov = 64 * 1024 * 1024;
    public const int RunMax = 4 * 1024 * 1024;
    /// The new file interleaves its tracks in chunks of about a second.
    public const double ChunkSeconds = 1.0;

    public const string Damaged = "the clip's index is damaged (a table runs past its end)";

    // ---- the parsed index ------------------------------------------------------------------------------------------

    /// A box at the top of the file.
    internal readonly record struct Top(string Type, long At, long Size, int Header);

    /// A box inside the index buffer.
    internal sealed record Box(string Type, int At, int Body, int End);

    internal readonly record struct TimeHead(uint Timescale, ulong Duration, int Version);

    internal sealed class Samples
    {
        public int N;
        public uint[] Size = Array.Empty<uint>();
        public long[] Offset = Array.Empty<long>();
        public long[] Dts = Array.Empty<long>();
        public uint[] Dur = Array.Empty<uint>();
        /// Composition offsets (B-frames), or null.
        public long[]? Cts;
        public int CttsVersion;
        /// Which samples are keyframes; null = every one is.
        public bool[]? Sync;
        public Box? Stsd;
    }

    internal sealed class Track
    {
        public required Box Trak, Mdia, Mdhd, Hdlr, Minf, Stbl;
        public Box? Tkhd;
        public TimeHead Head;
        public string Handler = "";
        public long MediaTime;
        public required Samples S;
    }

    internal sealed class Movie
    {
        public required byte[] Buf;
        public required List<Box> Kids;
        public required Box MvhdBox;
        public TimeHead Mvhd;
        public readonly List<Track> Tracks = new();
        public Top? Ftyp;
        public long Size;
    }

    internal readonly record struct Span2(int First, int Last);
    internal sealed record Plan(long StartMs, long EndMs, Span2[] Tracks, int Lead);

    // ---- reading boxes ---------------------------------------------------------------------------------------------

    static uint U32(byte[] b, long at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(checked((int)at), 4));
    static int I32(byte[] b, long at) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(checked((int)at), 4));
    static ulong U64(byte[] b, long at) => BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(checked((int)at), 8));
    static string Type4(byte[] b, int at) => Encoding.Latin1.GetString(b, at, 4);

    /// JavaScript's Math.round (half goes up), so every time is the one Electron gives.
    static double JsRound(double x) => Math.Floor(x + 0.5);

    /// Opened so that nobody else is blocked: the clip may still be written, renamed or recycled meanwhile.
    static SafeFileHandle OpenRead(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// Fills <paramref name="into"/> from <paramref name="at"/>; what is past the end of the file is zeroed. The count read.
    static int ReadAt(SafeFileHandle fh, Span<byte> into, long at)
    {
        int got = 0;
        while (got < into.Length) {
            int n = RandomAccess.Read(fh, into[got..], at + got);
            if (n <= 0) break;
            got += n;
        }
        into[got..].Clear();
        return got;
    }

    static List<Top> TopBoxes(SafeFileHandle fh, long size)
    {
        var list = new List<Top>();
        var b = new byte[16];
        long pos = 0;
        while (pos + 8 <= size && list.Count < 4096) {
            ReadAt(fh, b, pos);
            long sz = U32(b, 0);
            string type = Type4(b, 4);
            int hdr = 8;
            if (sz == 1) { sz = unchecked((long)U64(b, 8)); hdr = 16; } else if (sz == 0) sz = size - pos;
            if (sz < hdr) throw new ClipsMp4Exception($"the file is damaged (a box at byte {pos} has size {sz})");
            list.Add(new Top(type, pos, sz, hdr));
            if (sz > size - pos) break;   // runs to or past the end: nothing after it (and no overflow)
            pos += sz;
        }
        return list;
    }

    internal static List<Box> Children(byte[] buf, int start, int end)
    {
        var list = new List<Box>();
        long p = start;
        while (p + 8 <= end) {
            long sz = U32(buf, p);
            string type = Type4(buf, (int)p + 4);
            int hdr = 8;
            if (sz == 1) {
                if (p + 16 > end) break;
                sz = unchecked((long)U64(buf, p + 8)); hdr = 16;
            } else if (sz == 0) sz = end - p;
            if (sz < hdr || sz > end - p) break;
            list.Add(new Box(type, (int)p, (int)p + hdr, (int)(p + sz)));
            p += sz;
        }
        return list;
    }

    static Box? Find(List<Box> list, string type) => list.Find(b => b.Type == type);
    static Top? FindTop(List<Top> list, string type)
    {
        foreach (var t in list) if (t.Type == type) return t;
        return null;
    }

    /// mvhd and mdhd have the same layout up to the duration.
    static TimeHead ParseTimes(byte[] buf, int body)
    {
        int v = buf[body], p = body + 4;
        return v == 1 ? new TimeHead(U32(buf, p + 16), U64(buf, p + 20), 1) : new TimeHead(U32(buf, p + 8), U32(buf, p + 12), 0);
    }

    static (double Width, double Height) ParseTkhdSize(byte[] buf, int body)
    {
        int v = buf[body], p = body + 4;
        int wh = (v == 1 ? p + 32 : p + 20) + 8 + 8 + 36;   // reserved(8) layer/alt/vol/res(8) matrix(36)
        return (U32(buf, wh) / 65536.0, U32(buf, wh + 4) / 65536.0);
    }

    // ---- the tile's facts ------------------------------------------------------------------------------------------

    /// <summary>Length and picture size, by walking the index's box HEADERS and reading only mvhd and each track's head
    /// (a real minute of 60 fps video has a ~30 KB sample table in the first track, so a fixed small read misses it).</summary>
    public static ClipsMp4Info QuickInfo(string path)
    {
        using var fh = OpenRead(path);
        var tops = TopBoxes(fh, RandomAccess.GetLength(fh));
        if (FindTop(tops, "moov") is not { } moov) return new ClipsMp4Info(null, null, null, "no index (moov) in the file");
        long? durationMs = null;
        int? width = null, height = null;
        var head = new byte[16];
        long end = moov.At + moov.Size;
        for (long p = moov.At + moov.Header; p + 8 <= end;) {
            if (ReadAt(fh, head, p) < 8) break;
            long sz = U32(head, 0);
            int hdr = 8;
            string type = Type4(head, 4);
            if (sz == 1) { sz = unchecked((long)U64(head, 8)); hdr = 16; } else if (sz == 0) sz = end - p;
            if (sz < hdr || sz > end - p) break;
            if (type is "mvhd" or "trak") {
                int n = (int)Math.Min(sz, 512);   // mvhd is 108-120 bytes; tkhd is a trak's first child
                var buf = new byte[n];
                ReadAt(fh, buf, p);
                try {
                    if (type == "mvhd") {
                        if (n == sz) {
                            var h = ParseTimes(buf, hdr);
                            if (h.Timescale > 0) durationMs = (long)JsRound(h.Duration * 1000.0 / h.Timescale);
                        }
                    } else if (width == null && Find(Children(buf, hdr, n), "tkhd") is { } tk) {
                        var (w, hh) = ParseTkhdSize(buf, tk.Body);
                        if (w > 0 && hh > 0) { width = (int)JsRound(w); height = (int)JsRound(hh); }
                    }
                }
                catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { /* a short header: the facts stay unknown */ }
            }
            p += sz;
        }
        return new ClipsMp4Info(durationMs, width, height);
    }

    // ---- the whole index -------------------------------------------------------------------------------------------

    /// A table's entry count, refused when the entries cannot be inside the box (Electron would run past it).
    static int Count(byte[] buf, int at, int first, int each, Box b)
    {
        uint n = U32(buf, at);
        if ((long)n * each > b.End - (long)first) throw new ClipsMp4Exception(Damaged);
        return (int)n;
    }

    static Samples SampleTables(byte[] buf, Box stbl)
    {
        var k = Children(buf, stbl.Body, stbl.End);
        Box Need(string t) => Find(k, t) ?? throw new ClipsMp4Exception($"a track has no {t} table, so it cannot be cut losslessly");
        Box stsz = Need("stsz"), stsc = Need("stsc"), stts = Need("stts");
        Box co = Find(k, "stco") ?? Find(k, "co64") ?? throw new ClipsMp4Exception("a track has no chunk offsets, so it cannot be cut losslessly");

        // sizes
        int p = stsz.Body + 4;
        uint fixedSize = U32(buf, p);
        uint declared = U32(buf, p + 4);
        if (fixedSize == 0 ? 4L * declared > stsz.End - (p + 8L) : declared > MaxMoov) throw new ClipsMp4Exception(Damaged);
        int n = (int)declared;
        var size = new uint[n];
        for (int i = 0; i < n; i++) size[i] = fixedSize != 0 ? fixedSize : U32(buf, p + 8 + 4L * i);

        // chunk offsets
        p = co.Body + 4;
        bool wide = co.Type == "co64";
        int nc = Count(buf, p, p + 4, wide ? 8 : 4, co);
        var chunk = new long[nc];
        for (int i = 0; i < nc; i++) chunk[i] = wide ? unchecked((long)U64(buf, p + 4 + 8L * i)) : U32(buf, p + 4 + 4L * i);

        // sample -> offset through stsc
        p = stsc.Body + 4;
        int ne = Count(buf, p, p + 4, 12, stsc);
        var offset = new long[n];
        int s = 0;
        for (int r = 0; r < ne && s < n; r++) {
            long first = U32(buf, p + 4 + 12L * r), per = U32(buf, p + 8 + 12L * r);
            long lastChunk = r + 1 < ne ? U32(buf, p + 4 + 12L * (r + 1)) - 1L : nc;
            for (long c = first; c <= lastChunk && s < n; c++) {
                if (c < 1 || c > nc) throw new ClipsMp4Exception(Damaged);
                long o = chunk[c - 1];
                for (long j = 0; j < per && s < n; j++) { offset[s] = o; o += size[s]; s++; }
            }
        }
        if (s < n) throw new ClipsMp4Exception("the sample-to-chunk table does not cover every sample");

        // decode times
        p = stts.Body + 4;
        int e = Count(buf, p, p + 4, 8, stts);
        var dts = new long[n];
        var dur = new uint[n];
        long t = 0;
        s = 0;
        for (int i = 0; i < e; i++) {
            uint cnt = U32(buf, p + 4 + 8L * i), d = U32(buf, p + 8 + 8L * i);
            for (uint j = 0; j < cnt && s < n; j++) { dts[s] = t; dur[s] = d; t += d; s++; }
        }
        for (; s < n; s++) { dts[s] = t; dur[s] = 0; }

        // composition offsets; sync samples (no stss = every sample is a sync sample)
        long[]? cts = null;
        int cttsV = 0;
        if (Find(k, "ctts") is { } ct) {
            cttsV = buf[ct.Body];
            p = ct.Body + 4;
            cts = new long[n];
            s = 0;
            e = Count(buf, p, p + 4, 8, ct);
            for (int i = 0; i < e; i++) {
                uint cnt = U32(buf, p + 4 + 8L * i);
                long off = cttsV == 1 ? I32(buf, p + 8 + 8L * i) : U32(buf, p + 8 + 8L * i);
                for (uint j = 0; j < cnt && s < n; j++) cts[s++] = off;
            }
        }
        bool[]? sync = null;
        if (Find(k, "stss") is { } ss) {
            p = ss.Body + 4;
            sync = new bool[n];
            e = Count(buf, p, p + 4, 4, ss);
            for (int i = 0; i < e; i++) { uint x = U32(buf, p + 4 + 4L * i); if (x >= 1 && x <= n) sync[x - 1] = true; }
        }
        return new Samples { N = n, Size = size, Offset = offset, Dts = dts, Dur = dur, Cts = cts, CttsVersion = cttsV, Sync = sync, Stsd = Find(k, "stsd") };
    }

    /// The media time of the first real edit; an empty edit (-1) is a delay, which the cut drops.
    static long FirstEdit(byte[] buf, Box? edts)
    {
        if (edts == null || Find(Children(buf, edts.Body, edts.End), "elst") is not { } el) return 0;
        int v = buf[el.Body], p = el.Body + 4;
        int each = v == 1 ? 20 : 12;
        int cnt = Count(buf, p, p + 4, each, el);
        for (int i = 0; i < cnt; i++) {
            long mt = v == 1 ? unchecked((long)U64(buf, p + 4 + 20L * i + 8)) : I32(buf, p + 4 + 12L * i + 4);
            if (mt >= 0) return mt;
        }
        return 0;
    }

    internal static Movie ReadMovie(string path)
    {
        using var fh = OpenRead(path);
        long size = RandomAccess.GetLength(fh);
        var tops = TopBoxes(fh, size);
        if (FindTop(tops, "moof") != null) throw new ClipsMp4Exception("the clip is a fragmented movie (a live-stream layout), which cannot be cut without re-encoding");
        if (FindTop(tops, "moov") is not { } moov) throw new ClipsMp4Exception("the clip has no index (moov): it may still be recording, or it was not finished");
        if (moov.Size > MaxMoov) throw new ClipsMp4Exception($"the clip's index is {JsRound(moov.Size / 1048576.0):0} MB, too big to cut here");
        var buf = new byte[(int)moov.Size];
        if (ReadAt(fh, buf, moov.At) != buf.Length) throw new ClipsMp4Exception("the clip's index is cut short: it was not finished");
        try { return Parse(buf, moov, tops, size); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new ClipsMp4Exception(Damaged); }
    }

    static Movie Parse(byte[] buf, Top moov, List<Top> tops, long size)
    {
        var kids = Children(buf, moov.Header, buf.Length);
        Box mvhd = Find(kids, "mvhd") ?? throw new ClipsMp4Exception("the clip's index has no movie header");
        var movie = new Movie { Buf = buf, Kids = kids, MvhdBox = mvhd, Mvhd = ParseTimes(buf, mvhd.Body), Ftyp = FindTop(tops, "ftyp"), Size = size };
        foreach (var t in kids.Where(x => x.Type == "trak")) {
            var tk = Children(buf, t.Body, t.End);
            if (Find(tk, "mdia") is not { } mdia) continue;
            var mk = Children(buf, mdia.Body, mdia.End);
            if (Find(mk, "hdlr") is not { } hdlr || Find(mk, "mdhd") is not { } mdhd || Find(mk, "minf") is not { } minf) continue;
            if (Find(Children(buf, minf.Body, minf.End), "stbl") is not { } stbl) continue;
            var head = ParseTimes(buf, mdhd.Body);
            if (head.Timescale == 0) throw new ClipsMp4Exception("a track has no clock (its timescale is 0), so it cannot be cut losslessly");
            movie.Tracks.Add(new Track {
                Trak = t, Tkhd = Find(tk, "tkhd"), Mdia = mdia, Mdhd = mdhd, Head = head, Hdlr = hdlr, Minf = minf, Stbl = stbl,
                Handler = Type4(buf, hdlr.Body + 8), MediaTime = FirstEdit(buf, Find(tk, "edts")), S = SampleTables(buf, stbl),
            });
        }
        if (!movie.Tracks.Any(t => t.Handler is "vide" or "soun")) throw new ClipsMp4Exception("the clip has no video or audio track");
        return movie;
    }

    // ---- the cut ---------------------------------------------------------------------------------------------------

    internal static Plan PlanCut(Movie movie, double startMs, double endMs)
    {
        int leadAt = Math.Max(0, movie.Tracks.FindIndex(t => t.Handler == "vide"));
        var lead = movie.Tracks[leadAt];
        double ts = lead.Head.Timescale;
        var s = lead.S;
        if (s.N == 0) throw new ClipsMp4Exception("the part asked for has no frames in it");
        double want = Math.Max(0, startMs) / 1000 * ts + lead.MediaTime;
        // the keyframe at or before the asked start (by decode time; no stss = every sample is one)
        int first = 0;
        for (int i = 0; i < s.N; i++) {
            if (s.Dts[i] > want) break;
            if (s.Sync == null || s.Sync[i]) first = i;
        }
        double t0 = (s.Dts[first] - lead.MediaTime) / ts;   // seconds on the movie's clock
        double t1 = Math.Max(t0 + 0.05, endMs / 1000);
        var tracks = movie.Tracks.Select(t => {
            double k = t.Head.Timescale;
            var x = t.S;
            int a = t == lead ? first : Array.FindIndex(x.Dts, d => (d - t.MediaTime) / k >= t0 - 1e-6);
            int b = a - 1;
            if (a >= 0) for (int i = a; i < x.N && (x.Dts[i] - t.MediaTime) / k < t1; i++) b = i;
            return new Span2(a, b);
        }).ToArray();
        int last = tracks[leadAt].Last;
        double endS = last >= first ? (s.Dts[last] + s.Dur[last] - lead.MediaTime) / ts : t1;
        return new Plan((long)JsRound(t0 * 1000), (long)JsRound(Math.Min(t1, endS) * 1000), tracks, leadAt);
    }

    // box writers (internal: the tests build their synthetic movies with them)

    static byte[] Concat(IEnumerable<byte[]> parts)
    {
        var list = parts as IReadOnlyCollection<byte[]> ?? parts.ToList();
        var all = new byte[list.Sum(p => p.Length)];
        int at = 0;
        foreach (var p in list) { p.CopyTo(all, at); at += p.Length; }
        return all;
    }

    internal static byte[] MakeBox(string type, params byte[][] parts)
    {
        byte[] body = Concat(parts);
        var b = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)b.Length);
        Encoding.Latin1.GetBytes(type, 0, 4, b, 4);
        body.CopyTo(b, 8);
        return b;
    }

    internal static byte[] MakeFull(string type, int version, int flags, params byte[][] parts)
    {
        var h = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(h, (uint)flags & 0xffffff);
        h[0] = (byte)version;
        return MakeBox(type, new[] { h }.Concat(parts).ToArray());
    }

    internal static byte[] U32s(params uint[] values)
    {
        var b = new byte[4 * values.Length];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4 * i), values[i]);
        return b;
    }

    static List<(uint N, long V)> Runs(IEnumerable<long> values)
    {
        var list = new List<(uint N, long V)>();
        foreach (long v in values) {
            if (list.Count > 0 && list[^1].V == v) list[^1] = (list[^1].N + 1, v);
            else list.Add((1, v));
        }
        return list;
    }

    static byte[] Raw(byte[] buf, Box b) => buf.AsSpan(b.At, b.End - b.At).ToArray();

    /// A copy of a header box with its duration replaced (mvhd, mdhd, tkhd; version 0 or 1).
    static byte[] WithDuration(byte[] buf, Box b, double dur, bool tkhd)
    {
        byte[] c = Raw(buf, b);
        int v = c[b.Body - b.At], p = b.Body - b.At + 4;
        int off = tkhd ? (v == 1 ? p + 24 : p + 16) : (v == 1 ? p + 20 : p + 12);
        double d = Math.Max(0, JsRound(dur));
        if (v == 1) BinaryPrimitives.WriteUInt64BigEndian(c.AsSpan(off, 8), (ulong)d);
        else BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(off, 4), (uint)Math.Min(uint.MaxValue, d));
        return c;
    }

    sealed class Chunk
    {
        public int Track, First, Last;   // samples First..Last, both in
        public double At;
        public long Rel;
        public int Count => Last - First + 1;
    }

    sealed record Picked(Track T, int Index, int First, int Last);
    sealed record Layout(List<Picked> Sel, List<Chunk> Chunks, long DataBytes);

    /// Everything about the new file's layout but where its data starts.
    static Layout LayOut(Movie movie, Plan plan)
    {
        var sel = movie.Tracks.Select((t, i) => new Picked(t, i, plan.Tracks[i].First, plan.Tracks[i].Last)).Where(x => x.First >= 0 && x.Last >= x.First).ToList();
        var chunks = new List<Chunk>();
        foreach (var x in sel) {
            double k = x.T.Head.Timescale;
            Chunk? c = null;
            for (int i = x.First; i <= x.Last; i++) {
                double at = (x.T.S.Dts[i] - x.T.MediaTime) / k;
                if (c == null || at - c.At >= ChunkSeconds) { c = new Chunk { Track = x.Index, At = at, First = i }; chunks.Add(c); }
                c.Last = i;
            }
        }
        chunks = chunks.OrderBy(c => c.At).ThenBy(c => c.Track).ToList();
        long pos = 0;
        foreach (var c in chunks) {
            c.Rel = pos;
            for (int i = c.First; i <= c.Last; i++) pos += movie.Tracks[c.Track].S.Size[i];
        }
        return new Layout(sel, chunks, pos);
    }

    static byte[] BuildMoov(Movie movie, Layout lay, long dataAt)
    {
        byte[] buf = movie.Buf;
        double mts = movie.Mvhd.Timescale;
        bool big = dataAt + lay.DataBytes > uint.MaxValue;
        var traks = new List<byte[]>();
        double movieDur = 0;
        foreach (var x in lay.Sel) {
            Track t = x.T;
            Samples s = t.S;
            int count = x.Last - x.First + 1;
            var idx = Enumerable.Range(x.First, count);
            double mediaDur = idx.Sum(i => (long)s.Dur[i]);
            // the new edit: the source's first real media time when samples carry composition offsets (H.264 with
            // B-frames starts showing at that offset), else none
            long keepTime = s.Cts != null ? Math.Max(0, t.MediaTime) : 0;
            double trackDur = Math.Max(0, mediaDur - keepTime) * mts / t.Head.Timescale;
            movieDur = Math.Max(movieDur, trackDur);

            var parts = new List<byte[]> { Raw(buf, s.Stsd ?? throw new ClipsMp4Exception("a track has no stsd table, so it cannot be cut losslessly")) };
            var stts = Runs(idx.Select(i => (long)s.Dur[i]));
            parts.Add(MakeFull("stts", 0, 0, U32s((uint)stts.Count), U32s(stts.SelectMany(r => new[] { r.N, (uint)r.V }).ToArray())));
            if (s.Cts != null) {
                var c = Runs(idx.Select(i => s.Cts[i]));
                parts.Add(MakeFull("ctts", s.CttsVersion, 0, U32s((uint)c.Count), U32s(c.SelectMany(r => new[] { r.N, unchecked((uint)r.V) }).ToArray())));
            }
            if (s.Sync != null) {
                var keys = idx.Where(i => s.Sync[i]).Select(i => (uint)(i - x.First + 1)).ToArray();
                parts.Add(MakeFull("stss", 0, 0, U32s((uint)keys.Length), U32s(keys)));
            }
            var mine = lay.Chunks.Where(c => c.Track == x.Index).ToList();
            var stsc = new List<uint>();
            uint ci = 1;
            foreach (var (n, v) in Runs(mine.Select(c => (long)c.Count))) { stsc.Add(ci); stsc.Add((uint)v); stsc.Add(1); ci += n; }
            parts.Add(MakeFull("stsc", 0, 0, U32s((uint)stsc.Count / 3), U32s(stsc.ToArray())));
            parts.Add(MakeFull("stsz", 0, 0, U32s(0, (uint)count), U32s(idx.Select(i => s.Size[i]).ToArray())));
            if (big) {
                var b = new byte[4 + 8 * mine.Count];
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)mine.Count);
                for (int j = 0; j < mine.Count; j++) BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(4 + 8 * j), (ulong)(dataAt + mine[j].Rel));
                parts.Add(MakeFull("co64", 0, 0, b));
            } else parts.Add(MakeFull("stco", 0, 0, U32s((uint)mine.Count), U32s(mine.Select(c => (uint)(dataAt + c.Rel)).ToArray())));

            byte[] stbl = MakeBox("stbl", parts.ToArray());
            var minf = Children(buf, t.Minf.Body, t.Minf.End).Where(c => c.Type != "stbl").Select(c => Raw(buf, c)).Append(stbl);
            var mdia = new List<byte[]> { WithDuration(buf, t.Mdhd, mediaDur, false) };
            mdia.AddRange(Children(buf, t.Mdia.Body, t.Mdia.End).Where(c => c.Type != "minf" && c.Type != "mdhd").Select(c => Raw(buf, c)));
            mdia.Add(MakeBox("minf", minf.ToArray()));

            var trak = new List<byte[]> { WithDuration(buf, t.Tkhd ?? throw new ClipsMp4Exception("a track has no header, so it cannot be cut losslessly"), trackDur, true) };
            if (keepTime > 0) trak.Add(MakeBox("edts", MakeFull("elst", 0, 0, U32s(1, (uint)JsRound(trackDur), (uint)checked((int)keepTime), 0x00010000))));
            trak.AddRange(Children(buf, t.Trak.Body, t.Trak.End).Where(c => c.Type is not ("tkhd" or "mdia" or "edts")).Select(c => Raw(buf, c)));
            trak.Add(MakeBox("mdia", mdia.ToArray()));
            traks.Add(MakeBox("trak", trak.ToArray()));
        }
        var all = new List<byte[]> { WithDuration(buf, movie.MvhdBox, movieDur, false) };
        all.AddRange(traks);
        all.AddRange(movie.Kids.Where(c => c.Type != "mvhd" && c.Type != "trak").Select(c => Raw(buf, c)));
        return MakeBox("moov", all.ToArray());
    }

    static byte[] ReadFtyp(string src, Movie movie)
    {
        if (movie.Ftyp is not { } f) return MakeBox("ftyp", Encoding.Latin1.GetBytes("isom\0\0\u0002\0isomiso2avc1mp41"));
        if (f.Size > 4096) throw new ClipsMp4Exception(Damaged);   // a real one is 16-40 bytes
        using var fh = OpenRead(src);
        var b = new byte[(int)f.Size];
        ReadAt(fh, b, f.At);
        return b;
    }

    /// <summary>Copies <paramref name="startMs"/>..<paramref name="endMs"/> of <paramref name="src"/> into the NEW file
    /// <paramref name="dst"/> (written as "&lt;dst&gt;.part", then renamed; never over a file). Throws
    /// <see cref="ClipsMp4Exception"/> in plain words, an I/O exception for a disk or permission problem, or
    /// <see cref="OperationCanceledException"/>; the .part file is gone in every case.</summary>
    public static ClipsMp4Cut Cut(string src, string dst, double startMs, double endMs, CancellationToken stop = default)
    {
        long began = Stopwatch.GetTimestamp();
        if (Path.Exists(dst)) throw new ClipsMp4Exception("a file with the new name is already there; nothing was overwritten");
        if (!(endMs > startMs)) throw new ClipsMp4Exception("the part asked for is empty (its end is not after its start)");
        Movie movie = ReadMovie(src);
        double lenMs = movie.Mvhd.Timescale > 0 ? movie.Mvhd.Duration * 1000.0 / movie.Mvhd.Timescale : 0;
        if (lenMs > 0 && startMs >= lenMs) throw new ClipsMp4Exception("the part asked for starts after the clip ends");
        Plan plan = PlanCut(movie, startMs, endMs);
        Layout lay = LayOut(movie, plan);
        if (lay.Chunks.Count == 0) throw new ClipsMp4Exception("the part asked for has no frames in it");
        byte[] ftyp = ReadFtyp(src, movie), moov;
        const int mdatHeader = 16;
        long dataAt;
        try {
            // the index's size does not depend on where the data starts unless the offsets need 64 bits: build twice
            moov = BuildMoov(movie, lay, 0);
            dataAt = ftyp.Length + moov.Length + mdatHeader;
            moov = BuildMoov(movie, lay, dataAt);
            if (ftyp.Length + moov.Length + mdatHeader != dataAt) { dataAt = ftyp.Length + moov.Length + mdatHeader; moov = BuildMoov(movie, lay, dataAt); }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new ClipsMp4Exception(Damaged); }

        string part = dst + ".part";
        SafeFileHandle made;
        try { made = File.OpenHandle(part, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
        catch (IOException) when (File.Exists(part)) { throw new ClipsMp4Exception("another trim with the same name is still being written; nothing was overwritten"); }
        long written = 0;
        try {
            using (made)
            using (var inp = OpenRead(src)) {
                RandomAccess.Write(made, ftyp, 0);
                RandomAccess.Write(made, moov, ftyp.Length);
                var mh = new byte[mdatHeader];
                BinaryPrimitives.WriteUInt32BigEndian(mh, 1);
                Encoding.Latin1.GetBytes("mdat", 0, 4, mh, 4);
                BinaryPrimitives.WriteUInt64BigEndian(mh.AsSpan(8), (ulong)(mdatHeader + lay.DataBytes));
                RandomAccess.Write(made, mh, ftyp.Length + moov.Length);
                var io = new byte[(int)Math.Min(RunMax, lay.DataBytes)];
                foreach (var c in lay.Chunks) {
                    Samples s = movie.Tracks[c.Track].S;
                    for (int i = c.First; i <= c.Last;) {
                        stop.ThrowIfCancellationRequested();
                        // one read for a run of samples that sit back to back in the source
                        int j = i;
                        long from = s.Offset[i], len = s.Size[i];
                        while (j + 1 <= c.Last && s.Offset[j + 1] == from + len && len + s.Size[j + 1] <= RunMax) { j++; len += s.Size[j]; }
                        if (len > RunMax) throw new ClipsMp4Exception("a single frame is bigger than 4 MB");
                        var run = io.AsSpan(0, (int)len);
                        if (from < 0 || ReadAt(inp, run, from) != len) throw new ClipsMp4Exception("the clip ended before its index said it would (it may be damaged)");
                        RandomAccess.Write(made, run, dataAt + written);
                        written += len;
                        i = j + 1;
                    }
                }
            }
            if (Path.Exists(dst)) throw new ClipsMp4Exception("a file with the new name appeared while cutting; nothing was overwritten");
            File.Move(part, dst, overwrite: false);
        }
        catch {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the cut's own reason is the one to show */ }
            throw;
        }
        return new ClipsMp4Cut(plan.StartMs, plan.EndMs, dataAt + written, (long)Stopwatch.GetElapsedTime(began).TotalMilliseconds);
    }
}
