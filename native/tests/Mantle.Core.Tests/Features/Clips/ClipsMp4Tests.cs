using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Mantle.Core.Features.Clips;
using Xunit;
using M = Mantle.Core.Features.Clips.ClipsMp4;

namespace Mantle.Core.Tests.Features.Clips;

/// <summary>Synthetic MP4s in the layouts real encoders write (lib/features/clips-mp4.test.js). Every sample's bytes say
/// which track and sample it is, so a cut is checked byte for byte. No real clip is ever used.</summary>
internal static class ClipsMovie
{
    public sealed record Opts(bool MoovFirst = false, bool Co64 = false, int PerChunk = 0, bool Ctts = false, int Frames = 240, int Key = 30);
    public sealed record Made(byte[][] Video, byte[][] Audio);

    static byte[] Sample(int track, int i, int len)
    {
        var b = new byte[len];
        for (int k = 0; k < len; k++) b[k] = (byte)(track * 101 + i * 7 + k);
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)i);
        b[2] = (byte)track;
        return b;
    }

    public static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    static uint[] Head(int n, IEnumerable<uint> rest) => new[] { (uint)n }.Concat(rest).ToArray();

    public static Made Write(string file, Opts o)
    {
        const uint vTs = 90000, vD = 3000, aTs = 48000, aD = 1024;
        int vn = o.Frames, an = (int)Math.Floor(o.Frames / 30.0 * 48000 / 1024);
        int per = o.PerChunk > 0 ? o.PerChunk : 1, aPer = o.PerChunk > 0 ? 4 : 1;
        var vs = Enumerable.Range(0, vn).Select(i => Sample(1, i, 180 + (i % o.Key == 0 ? 700 : i % 13))).ToArray();
        var aus = Enumerable.Range(0, an).Select(i => Sample(2, i, 50 + i % 7)).ToArray();
        var order = new List<(bool V, int[] S)>();
        for (int vi = 0, ai = 0; vi < vn || ai < an;) {
            if (vi < vn) { var c = Enumerable.Range(vi, Math.Min(per, vn - vi)).ToArray(); order.Add((true, c)); vi += c.Length; }
            if (ai < an) { var c = Enumerable.Range(ai, Math.Min(aPer, an - ai)).ToArray(); order.Add((false, c)); ai += c.Length; }
        }
        byte[] ftyp = M.MakeBox("ftyp", Encoding.Latin1.GetBytes("isom\0\0\u0002\0isomavc1mp41"));

        byte[] Stsc(List<int[]> chunks)
        {
            var runs = new List<uint>();
            int before = -1;
            for (int i = 0; i < chunks.Count; i++) if (chunks[i].Length != before) { before = chunks[i].Length; runs.AddRange(new[] { (uint)i + 1, (uint)before, 1u }); }
            return M.MakeFull("stsc", 0, 0, M.U32s(Head(runs.Count / 3, runs)));
        }
        byte[] Offsets(List<long> offs)
        {
            if (!o.Co64) return M.MakeFull("stco", 0, 0, M.U32s(Head(offs.Count, offs.Select(x => (uint)x))));
            var b = new byte[4 + 8 * offs.Count];
            BinaryPrimitives.WriteUInt32BigEndian(b, (uint)offs.Count);
            for (int i = 0; i < offs.Count; i++) BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(4 + 8 * i), (ulong)offs[i]);
            return M.MakeFull("co64", 0, 0, b);
        }
        byte[] Trak(int id, bool video, uint ts, uint d, byte[][] samples, List<long> offs, List<int[]> chunks)
        {
            int n = samples.Length;
            var tk = new byte[80];
            BinaryPrimitives.WriteUInt32BigEndian(tk.AsSpan(8), (uint)id);
            BinaryPrimitives.WriteUInt32BigEndian(tk.AsSpan(16), (uint)Math.Round(n * (double)d / ts * 1000));
            BinaryPrimitives.WriteUInt32BigEndian(tk.AsSpan(72), video ? 1280u * 65536 : 0);
            BinaryPrimitives.WriteUInt32BigEndian(tk.AsSpan(76), video ? 720u * 65536 : 0);
            var stbl = new List<byte[]> { M.MakeFull("stsd", 0, 0, M.U32s(0)), M.MakeFull("stts", 0, 0, M.U32s(1, (uint)n, d)) };
            if (video && o.Ctts) stbl.Add(M.MakeFull("ctts", 0, 0, M.U32s(Head(n, Enumerable.Range(0, n).SelectMany(i => new[] { 1u, i % o.Key == 0 ? 0 : (uint)(i % 3) * vD })))));
            if (video) { var sync = Enumerable.Range(0, n).Where(i => i % o.Key == 0).Select(i => (uint)i + 1).ToArray(); stbl.Add(M.MakeFull("stss", 0, 0, M.U32s(Head(sync.Length, sync)))); }
            stbl.Add(Stsc(chunks));
            stbl.Add(M.MakeFull("stsz", 0, 0, M.U32s(new[] { 0u, (uint)n }.Concat(samples.Select(x => (uint)x.Length)).ToArray())));
            stbl.Add(Offsets(offs));
            return M.MakeBox("trak", M.MakeFull("tkhd", 0, 3, tk), M.MakeBox("mdia",
                M.MakeFull("mdhd", 0, 0, M.U32s(0, 0, ts, (uint)n * d), new byte[] { 0x55, 0xc4, 0, 0 }),
                M.MakeFull("hdlr", 0, 0, M.U32s(0), Encoding.Latin1.GetBytes(video ? "vide" : "soun"), new byte[12], Encoding.Latin1.GetBytes("x\0")),
                M.MakeBox("minf", M.MakeFull(video ? "vmhd" : "smhd", 0, 1, new byte[video ? 8 : 4]), M.MakeBox("stbl", stbl.ToArray()))));
        }
        byte[] Moov(long dataAt)
        {
            List<long> vOff = new(), aOff = new();
            List<int[]> vCh = new(), aCh = new();
            long p = dataAt;
            foreach (var (v, c) in order) {
                (v ? vOff : aOff).Add(p); (v ? vCh : aCh).Add(c);
                foreach (int i in c) p += (v ? vs : aus)[i].Length;
            }
            return M.MakeBox("moov", M.MakeFull("mvhd", 0, 0, M.U32s(0, 0, 1000, (uint)Math.Round(vn * (double)vD / vTs * 1000)), new byte[80]),
                Trak(1, true, vTs, vD, vs, vOff, vCh), Trak(2, false, aTs, aD, aus, aOff, aCh));
        }
        byte[] mdat = M.MakeBox("mdat", order.SelectMany(x => x.S.Select(i => (x.V ? vs : aus)[i])).ToArray());
        File.WriteAllBytes(file, o.MoovFirst ? Join(ftyp, Moov(ftyp.Length + Moov(0).Length + 8), mdat) : Join(ftyp, mdat, Moov(ftyp.Length + 8)));
        return new Made(vs, aus);
    }

    public static byte[] SampleAt(byte[] file, M.Track t, int i) => file.AsSpan((int)t.S.Offset[i], (int)t.S.Size[i]).ToArray();
}

public sealed class ClipsMp4Tests : IDisposable
{
    readonly TestDir _dir = new("clips-mp4");
    public void Dispose() => _dir.Dispose();

    static M.Track Video(M.Movie m) => m.Tracks.Single(t => t.Handler == "vide");
    static M.Track Audio(M.Movie m) => m.Tracks.Single(t => t.Handler == "soun");

    static M.Movie SameFrames(string dst, ClipsMovie.Made src, int firstV)
    {
        var mv = M.ReadMovie(dst);
        var v = Video(mv);
        byte[] bytes = File.ReadAllBytes(dst);
        Assert.True(v.S.N > 0);
        for (int i = 0; i < v.S.N; i++) Assert.Equal(src.Video[firstV + i], ClipsMovie.SampleAt(bytes, v, i));
        Assert.True(v.S.Sync![0], "the first frame must be a keyframe");
        return mv;
    }

    void NoPart() => Assert.DoesNotContain(Directory.GetFiles(_dir.Path), f => f.EndsWith(".part", StringComparison.Ordinal));

    public static TheoryData<bool, bool, int, bool> Layouts => new() {
        { false, false, 0, false },   // Game Bar's own: mdat first, one sample a chunk
        { true, false, 0, false },    // moov first ("fast start")
        { false, false, 4, false },   // 4 frames per chunk
        { false, true, 3, false },    // 64-bit offsets (co64)
        { false, false, 0, true },    // B-frames (ctts)
        { true, true, 5, true },      // all of it at once
    };

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Cut_copies_every_sample_byte_for_byte_from_the_keyframe(bool moovFirst, bool co64, int perChunk, bool ctts)
    {
        string src = _dir.File("src.mp4"), dst = _dir.File("cut.mp4");
        var made = ClipsMovie.Write(src, new(moovFirst, co64, perChunk, ctts));
        byte[] before = File.ReadAllBytes(src);

        Assert.Equal(new ClipsMp4Info(8000, 1280, 720), M.QuickInfo(src));
        var r = M.Cut(src, dst, 2500, 5000);
        Assert.Equal((2000, 5000), (r.StartMs, r.EndMs));
        Assert.Equal(new FileInfo(dst).Length, r.Bytes);

        var mv = SameFrames(dst, made, 60);
        Assert.Equal(90, Video(mv).S.N);   // 2.0 .. 4.97 s
        var a = Audio(mv);
        int firstAudio = (int)Math.Ceiling(2.0 * 48000 / 1024 - 1e-9);
        byte[] bytes = File.ReadAllBytes(dst);
        for (int i = 0; i < a.S.N; i++) Assert.Equal(made.Audio[firstAudio + i], ClipsMovie.SampleAt(bytes, a, i));
        Assert.True(a.S.N > 130, $"{a.S.N} audio samples");   // ~3 s of 1024-sample frames
        if (ctts) Assert.Equal(Enumerable.Range(60, 90).Select(i => i % 30 == 0 ? 0L : i % 3 * 3000L), Video(mv).S.Cts!);
        else Assert.Null(Video(mv).S.Cts);
        Assert.Equal(new ClipsMp4Info(3000, 1280, 720), M.QuickInfo(dst) with { DurationMs = 3000 });
        Assert.InRange(M.QuickInfo(dst).DurationMs!.Value, 2980, 3030);
        Assert.Equal(before, File.ReadAllBytes(src));   // the source is untouched
        NoPart();
    }

    /// CLIPS-095: the copy starts at once anywhere (its index comes first), a big one has room (a 64-bit data box), and picture and
    /// sound lie beside each other in runs of at most a second.
    [Fact]
    public void Cut_writes_the_index_first_and_interleaves_the_tracks_by_the_second()
    {
        string src = _dir.File("src.mp4"), dst = _dir.File("cut.mp4");
        ClipsMovie.Write(src, new());
        M.Cut(src, dst, 2500, 7900);
        byte[] bytes = File.ReadAllBytes(dst);
        var mv = M.ReadMovie(dst);
        var all = new[] { Video(mv), Audio(mv) }.SelectMany((t, id) => Enumerable.Range(0, t.S.N).Select(i => (At: t.S.Offset[i], Id: id, Ms: t.S.Dts[i] * 1000.0 / t.Head.Timescale))).OrderBy(x => x.At).ToArray();
        int data = (int)all[0].At - 16, moov = Encoding.Latin1.GetString(bytes, 0, data).IndexOf("moov", StringComparison.Ordinal);
        Assert.True(moov > 0, "the index does not come before the samples");
        Assert.Equal("mdat", Encoding.Latin1.GetString(bytes, data + 4, 4));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(data)));
        Assert.Equal((ulong)(bytes.Length - data), BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(data + 8)));
        int runs = 0;
        for (int i = 0, from = 0; i < all.Length; i++) {
            if (i == 0 || all[i].Id != all[from].Id) { from = i; runs++; }
            Assert.InRange(all[i].Ms - all[from].Ms, 0, 1000);
        }
        Assert.True(runs >= 10, $"5.4 s of two tracks lie in {runs} runs");
    }

    [Fact]
    public void Cut_edges_start_end_past_the_end_and_a_trim_of_a_trim()
    {
        string src = _dir.File("edges.mp4");
        var made = ClipsMovie.Write(src, new(PerChunk: 2));
        var r = M.Cut(src, _dir.File("from0.mp4"), 0, 1000);
        Assert.Equal((0, 1000), (r.StartMs, r.EndMs));
        SameFrames(_dir.File("from0.mp4"), made, 0);

        r = M.Cut(src, _dir.File("toend.mp4"), 6100, 8000);
        Assert.Equal((6000, 8000), (r.StartMs, r.EndMs));
        Assert.Equal(60, Video(SameFrames(_dir.File("toend.mp4"), made, 180)).S.N);

        r = M.Cut(src, _dir.File("past.mp4"), 7000, 99000);
        Assert.Equal((7000, 8000), (r.StartMs, r.EndMs));

        r = M.Cut(_dir.File("toend.mp4"), _dir.File("again.mp4"), 1000, 1900);
        Assert.Equal((1000, 1900), (r.StartMs, r.EndMs));
        SameFrames(_dir.File("again.mp4"), made, 210);
        NoPart();
    }

    [Theory]
    [InlineData(3000, 3000, "the part asked for is empty (its end is not after its start)")]
    [InlineData(3000, 2000, "the part asked for is empty (its end is not after its start)")]
    [InlineData(double.NaN, 2000, "the part asked for is empty (its end is not after its start)")]
    [InlineData(9000, 9500, "the part asked for starts after the clip ends")]
    public void Cut_refuses_a_part_with_nothing_in_it(double from, double to, string why)
    {
        string src = _dir.File("src.mp4"), dst = _dir.File("none.mp4");
        ClipsMovie.Write(src, new());
        Assert.Equal(why, Assert.Throws<ClipsMp4Exception>(() => M.Cut(src, dst, from, to)).Message);
        Assert.False(File.Exists(dst));
        NoPart();
    }

    [Fact]
    public void Cut_never_overwrites_a_file_or_another_trims_part()
    {
        string src = _dir.File("src.mp4"), dst = _dir.File("taken.mp4");
        ClipsMovie.Write(src, new());
        File.WriteAllText(dst, "mine");
        Assert.Equal("a file with the new name is already there; nothing was overwritten", Assert.Throws<ClipsMp4Exception>(() => M.Cut(src, dst, 0, 1000)).Message);
        Assert.Equal("mine", File.ReadAllText(dst));

        string other = _dir.File("other.mp4");
        File.WriteAllText(other + ".part", "theirs");
        Assert.Contains("still being written", Assert.Throws<ClipsMp4Exception>(() => M.Cut(src, other, 0, 1000)).Message);
        Assert.Equal("theirs", File.ReadAllText(other + ".part"));
        Assert.False(File.Exists(other));
    }

    [Fact]
    public void Cut_that_fails_or_is_stopped_part_way_leaves_nothing_behind()
    {
        // the index is first and whole, the data ends early: a clip cut off by a full disk
        string src = _dir.File("short.mp4"), dst = _dir.File("cut.mp4");
        ClipsMovie.Write(src, new(MoovFirst: true));
        using (var f = new FileStream(src, FileMode.Open)) f.SetLength(f.Length - 20000);
        Assert.Equal("the clip ended before its index said it would (it may be damaged)", Assert.Throws<ClipsMp4Exception>(() => M.Cut(src, dst, 0, 8000)).Message);
        Assert.False(File.Exists(dst));
        NoPart();

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => M.Cut(src, dst, 0, 1000, stop.Token));
        Assert.False(File.Exists(dst));
        NoPart();
    }

    /// CLIPS-096, 097: an index that is too big, cut short, or names no place for some samples; and a track with no frames.
    [Fact]
    public void An_index_that_cannot_be_used_says_why()
    {
        string dst = _dir.File("out.mp4");
        string Why(string src) { string s = Assert.Throws<ClipsMp4Exception>(() => M.Cut(src, dst, 0, 1000)).Message; Assert.False(File.Exists(dst)); NoPart(); return s; }
        string Index(string name, uint claims, long length)
        {
            string f = _dir.File(name);
            byte[] ftyp = M.MakeBox("ftyp", Encoding.Latin1.GetBytes("isom\0\0\u0002\0isom")), head = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(head, claims);
            Encoding.Latin1.GetBytes("moov", 0, 4, head, 4);
            File.WriteAllBytes(f, ClipsMovie.Join(ftyp, head));
            using var s = new FileStream(f, FileMode.Open);
            s.SetLength(length);
            return f;
        }
        const uint MB = 1024 * 1024;
        Assert.Equal("the clip's index is 70 MB, too big to cut here", Why(Index("big.mp4", 70 * MB, 71 * MB)));
        Assert.Equal("the clip's index is cut short: it was not finished", Why(Index("half.mp4", 1 * MB, 1000)));

        string none = _dir.File("noframes.mp4");
        ClipsMovie.Write(none, new(Frames: 0));
        Assert.Equal("the part asked for has no frames in it", Why(none));

        string gap = _dir.File("gap.mp4");
        ClipsMovie.Write(gap, new());
        byte[] b = File.ReadAllBytes(gap);
        int stsc = b.AsSpan().LastIndexOf("stsc"u8);                 // type, version and flags, count, then first chunk, samples, kind
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(stsc + 16), 0);
        File.WriteAllBytes(gap, b);
        Assert.Equal("the sample-to-chunk table does not cover every sample", Why(gap));
    }

    [Fact]
    public void Files_that_cannot_be_cut_say_why()
    {
        string Why(string name, byte[] bytes)
        {
            string src = _dir.File(name);
            File.WriteAllBytes(src, bytes);
            return Assert.Throws<ClipsMp4Exception>(() => M.Cut(src, _dir.File("out-" + name), 0, 1000)).Message;
        }
        byte[] ftyp = M.MakeBox("ftyp", Encoding.Latin1.GetBytes("isom\0\0\u0002\0isom"));
        byte[] mvhd = M.MakeFull("mvhd", 0, 0, M.U32s(0, 0, 1000, 8000), new byte[80]);
        Assert.Equal("the clip has no index (moov): it may still be recording, or it was not finished", Why("growing.mp4", ClipsMovie.Join(ftyp, M.MakeBox("mdat", new byte[500]))));
        Assert.Contains("fragmented movie", Why("live.mp4", ClipsMovie.Join(ftyp, M.MakeBox("moov", mvhd), M.MakeBox("moof", new byte[8]))));
        Assert.Equal("the clip's index has no movie header", Why("nohead.mp4", ClipsMovie.Join(ftyp, M.MakeBox("moov", M.MakeBox("free")))));
        Assert.Equal("the clip has no video or audio track", Why("notrack.mp4", ClipsMovie.Join(ftyp, M.MakeBox("moov", mvhd))));
        Assert.Equal("the file is damaged (a box at byte 0 has size 3)", Why("junk.mp4", new byte[] { 0, 0, 0, 3, 1, 2, 3, 4, 5, 6 }));

        // a whole movie with one table renamed or lying about its length
        ClipsMovie.Write(_dir.File("ok.mp4"), new(MoovFirst: true));
        byte[] Patched(string type, Action<byte[], int> change)
        {
            byte[] b = File.ReadAllBytes(_dir.File("ok.mp4"));
            int at = b.AsSpan().IndexOf(Encoding.Latin1.GetBytes(type));
            Assert.True(at > 0, type);
            change(b, at);
            return b;
        }
        Assert.Equal("a track has no stsc table, so it cannot be cut losslessly", Why("nostsc.mp4", Patched("stsc", (b, at) => b[at] = (byte)'x')));
        Assert.Equal("a track has no chunk offsets, so it cannot be cut losslessly", Why("nostco.mp4", Patched("stco", (b, at) => b[at] = (byte)'x')));
        Assert.Equal(M.Damaged, Why("liar.mp4", Patched("stsz", (b, at) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(at + 12), 0x7fffffff))));
        Assert.Equal(M.Damaged, Why("liar2.mp4", Patched("stco", (b, at) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(at + 8), 0xffffffff))));
        NoPart();
    }

    [Fact]
    public void QuickInfo_of_a_file_without_an_index_says_so()
    {
        string p = _dir.File("growing.mp4");
        File.WriteAllBytes(p, M.MakeBox("mdat", new byte[64]));
        Assert.Equal(new ClipsMp4Info(null, null, null, "no index (moov) in the file"), M.QuickInfo(p));
        File.WriteAllBytes(p, Array.Empty<byte>());
        Assert.Equal("no index (moov) in the file", M.QuickInfo(p).Why);
    }

    [Fact]
    public void QuickInfo_reads_the_size_when_the_video_track_is_far_bigger_than_a_small_read()
    {
        string p = _dir.File("long.mp4");
        ClipsMovie.Write(p, new(Frames: 3600, Key: 60));   // a 14 KB sample size table alone
        Assert.Equal(new ClipsMp4Info(120000, 1280, 720), M.QuickInfo(p));
    }

    [Fact]
    public void QuickInfo_reads_only_small_pieces_never_the_pictures_or_the_long_tables()
    {
        string p = _dir.File("long.mp4");
        ClipsMovie.Write(p, new(Frames: 3600, Key: 60));
        byte[] b = File.ReadAllBytes(p);
        var top = M.Children(b, 0, b.Length);
        var locked = new List<(long At, long Len)>();
        M.Box mdat = top.First(x => x.Type == "mdat"), moov = top.First(x => x.Type == "moov");
        locked.Add((mdat.At + 32, mdat.End - mdat.At - 32));
        foreach (M.Box t in M.Children(b, moov.Body, moov.End).Where(x => x.Type == "trak")) locked.Add((t.At + 512, t.End - t.At - 512));
        Assert.Equal(3, locked.Count);
        Assert.All(locked, x => Assert.True(x.Len > 1000, "nothing worth locking"));
        using var other = new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        foreach (var (at, len) in locked) other.Lock(at, len);

        Assert.Equal(new ClipsMp4Info(120000, 1280, 720), M.QuickInfo(p));      // Windows refuses any read that touches a locked byte

        using (var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            foreach (var (at, _) in locked) {
                f.Position = at;
                Assert.Throws<IOException>(() => f.ReadExactly(new byte[16]));
            }
        foreach (var (at, len) in locked) other.Unlock(at, len);
    }

    [Fact]
    public void Cut_never_writes_over_a_file_that_appeared_meanwhile()
    {
        string src = _dir.File("big.mp4"), dst = _dir.File("cut.mp4");
        ClipsMovie.Write(src, new(Frames: 20000, Key: 60));
        ClipsMp4Exception? why = null;
        for (int go = 0; go < 20 && why == null; go++) {
            File.Delete(dst);
            using var cut = new CancellationTokenSource();
            var other = new Thread(() => {      // another app saves under the new name while the cut is on its way
                while (!cut.IsCancellationRequested && !File.Exists(dst + ".part")) Thread.SpinWait(20);
                if (cut.IsCancellationRequested) return;
                try { using var f = new FileStream(dst, FileMode.CreateNew); f.Write("mine"u8); } catch (IOException) { }      // too late: the next go
            });
            other.Start();
            try { M.Cut(src, dst, 0, 600_000); }
            catch (ClipsMp4Exception e) { why = e; }
            finally { cut.Cancel(); other.Join(); }
        }
        Assert.Equal("a file with the new name appeared while cutting; nothing was overwritten", why?.Message);
        Assert.Equal("mine", File.ReadAllText(dst));
        NoPart();
    }

    [Fact]
    public void Cut_keeps_the_first_real_edit_when_frames_are_reordered()
    {
        // the first trak gets an edit list: an empty edit (-1), then media time 3000 (one frame), as H.264 with B-frames has
        string src = _dir.File("edit.mp4"), dst = _dir.File("cut.mp4");
        ClipsMovie.Write(src, new(Ctts: true));
        byte[] b = File.ReadAllBytes(src);
        int moovAt = b.AsSpan().IndexOf(Encoding.Latin1.GetBytes("moov")) - 4;   // mdat first: only the index grows
        var kids = M.Children(b, moovAt + 8, b.Length);
        byte[] Cut(M.Box x) => b.AsSpan(x.At, x.End - x.At).ToArray();
        var trak = kids.First(k => k.Type == "trak");
        var tk = M.Children(b, trak.Body, trak.End);
        byte[] edts = M.MakeBox("edts", M.MakeFull("elst", 0, 0, M.U32s(2, 100, 0xffffffff, 0x10000, 7967, 3000, 0x10000)));
        byte[] withEdit = M.MakeBox("trak", Cut(tk[0]), edts, Cut(tk[1]));
        File.WriteAllBytes(src, ClipsMovie.Join(b[..moovAt], M.MakeBox("moov", kids.Select(k => k == trak ? withEdit : Cut(k)).ToArray())));

        Assert.Equal(3000, Video(M.ReadMovie(src)).MediaTime);
        var r = M.Cut(src, dst, 2500, 5000);
        Assert.Equal(1967, r.StartMs);   // keyframe 60 decodes at 180000, shown 3000 ticks (33 ms) earlier on the movie's clock
        var v = Video(M.ReadMovie(dst));
        Assert.Equal(3000, v.MediaTime);
        Assert.True(v.S.Sync![0]);
    }
}
