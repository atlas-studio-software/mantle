using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Mantle.Core.Imaging;
using Xunit;

namespace Mantle.Core.Tests.Imaging;

/// <summary>
/// Every GIF is made here by a small encoder and decoded back pixel by pixel (port of
/// lib/gif-frame.test.js), so no picture file is needed.
/// </summary>
public sealed class GifFirstFrameTests
{
    /* ---- the encoder ---- */

    private sealed class Rng(uint seed)
    {
        private uint _a = seed;

        public double Next()
        {
            unchecked
            {
                _a += 0x6d2b79f5;
                uint t = _a;
                t = (t ^ (t >> 15)) * (t | 1);
                t ^= t + (t ^ (t >> 7)) * (t | 61);
                return (t ^ (t >> 14)) / 4294967296.0;
            }
        }

        public int Below(int n) => (int)(Next() * n);
    }

    private sealed record Frame(int W, int H, int[] Idx, int MinSize = 8, int X = 0, int Y = 0, int[][]? Local = null,
        bool Interlaced = false, int? Transparent = null, int ClearEvery = 0, bool Deferred = false);

    private static byte[] Lzw(int[] indices, int minSize, int clearEvery = 0, bool deferred = false)
    {
        var output = new List<byte>();
        long acc = 0;
        int nb = 0;
        void Put(int code, int size)
        {
            acc |= (long)code << nb;
            nb += size;
            while (nb >= 8) { output.Add((byte)acc); acc >>= 8; nb -= 8; }
        }
        int clear = 1 << minSize, eoi = clear + 1, sizeNow = minSize + 1, next = eoi + 1, emitted = 0;
        var dict = new Dictionary<int, int>();
        void Reset() { Put(clear, sizeNow); sizeNow = minSize + 1; next = eoi + 1; dict.Clear(); }
        Put(clear, sizeNow);
        int cur = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            int k = indices[i], key = cur * 256 + k;
            if (dict.TryGetValue(key, out int hit)) { cur = hit; continue; }
            Put(cur, sizeNow);
            emitted++;
            if (clearEvery > 0 && emitted % clearEvery == 0) Reset();
            else if (next == 4096) { if (!deferred) Reset(); }
            else
            {
                if (next >= 1 << sizeNow) sizeNow++;
                dict[key] = next++;
            }
            cur = k;
        }
        Put(cur, sizeNow);
        Put(eoi, sizeNow);
        if (nb > 0) output.Add((byte)acc);
        return output.ToArray();
    }

    private static byte[] Blocks(byte[] data)
    {
        var o = new List<byte>();
        foreach (var part in data.Chunk(255)) { o.Add((byte)part.Length); o.AddRange(part); }
        o.Add(0);
        return o.ToArray();
    }

    private static (byte[] Table, int Field) Table(int[][] colours)
    {
        int bits = 1;
        while (1 << bits < colours.Length) bits++;
        var t = new byte[(1 << bits) * 3];
        for (int i = 0; i < colours.Length; i++) for (int c = 0; c < 3; c++) t[i * 3 + c] = (byte)colours[i][c];
        return (t, bits - 1);
    }

    private static IEnumerable<int> InterlaceOrder(int h)
    {
        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
            for (int y = start; y < h; y += step) yield return y;
    }

    private static void U16(List<byte> o, int v) { o.Add((byte)v); o.Add((byte)(v >> 8)); }

    private static byte[] Gif(int sw, int sh, int[][]? global, Frame[] frames, string version = "89a", bool netscape = false, params byte[][] extras)
    {
        var o = new List<byte>(Encoding.ASCII.GetBytes("GIF" + version));
        U16(o, sw);
        U16(o, sh);
        var g = global is null ? default : Table(global);
        o.Add((byte)(global is null ? 0 : 0x80 | (7 << 4) | g.Field));
        o.Add(0);
        o.Add(0);
        if (global is not null) o.AddRange(g.Table);
        if (netscape)
        {
            o.AddRange([0x21, 0xff, 11]);
            o.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            o.AddRange([3, 1, 0, 0, 0]);
        }
        foreach (var e in extras) o.AddRange(e);
        foreach (var f in frames)
        {
            if (f.Transparent is not null || version == "89a")
                o.AddRange([0x21, 0xf9, 4, (byte)(f.Transparent is null ? 0 : 1), 10, 0, (byte)(f.Transparent ?? 0), 0]);
            o.Add(0x2c);
            U16(o, f.X);
            U16(o, f.Y);
            U16(o, f.W);
            U16(o, f.H);
            var l = f.Local is null ? default : Table(f.Local);
            o.Add((byte)((f.Local is null ? 0 : 0x80 | l.Field) | (f.Interlaced ? 0x40 : 0)));
            if (f.Local is not null) o.AddRange(l.Table);
            var stream = f.Interlaced ? InterlaceOrder(f.H).SelectMany(y => f.Idx.Skip(y * f.W).Take(f.W)).ToArray() : f.Idx;
            o.Add((byte)f.MinSize);
            o.AddRange(Blocks(Lzw(stream, f.MinSize, f.ClearEvery, f.Deferred)));
        }
        o.Add(0x3b);
        return o.ToArray();
    }

    /// <summary>What must come out: the first image over black, transparent as black, clipped to the screen.</summary>
    private static byte[] Expected(int sw, int sh, int[][]? global, Frame f)
    {
        var b = new byte[sw * sh * 4];
        for (int i = 3; i < b.Length; i += 4) b[i] = 255;
        var table = f.Local ?? global!;
        for (int y = 0; y < f.H; y++)
        {
            for (int x = 0; x < f.W; x++)
            {
                int cx = f.X + x, cy = f.Y + y, ix = f.Idx[y * f.W + x];
                if (cx >= sw || cy >= sh || ix == f.Transparent) continue;
                int o = (cy * sw + cx) * 4;
                b[o] = (byte)table[ix][2];
                b[o + 1] = (byte)table[ix][1];
                b[o + 2] = (byte)table[ix][0];
            }
        }
        return b;
    }

    private static string? Diff(byte[]? got, byte[] want)
    {
        if (got is null) return "no picture";
        if (got.Length != want.Length) return $"length {got.Length} vs {want.Length}";
        int i = got.AsSpan().CommonPrefixLength(want);
        return i == want.Length ? null : $"byte {i} (pixel {i / 4}) got {got[i]} want {want[i]}";
    }

    private static GifFrame Same(int sw, int sh, int[][]? global, Frame first, params Frame[] later)
    {
        var r = GifFirstFrame.Decode(Gif(sw, sh, global, [first, .. later]));
        Assert.True(r.Ok, r.Reason);
        Assert.Equal((sw, sh, 1), (r.W, r.H, r.Frames));
        Assert.Null(Diff(r.Bgra, Expected(sw, sh, global, first)));
        Assert.Equal(first.Interlaced, r.Interlaced);
        return r;
    }

    private static int[][] Palette(int n, uint seed)
    {
        var r = new Rng(seed);
        return Enumerable.Range(0, n).Select(_ => new[] { r.Below(256), r.Below(256), r.Below(256) }).ToArray();
    }

    private static int[] Noise(int w, int h, int colours, uint seed)
    {
        var r = new Rng(seed);
        return Enumerable.Range(0, w * h).Select(_ => r.Below(colours)).ToArray();
    }

    private static string Refused(byte[]? file, long maxPixels = GifFirstFrame.DefaultMaxPixels)
    {
        var r = GifFirstFrame.Decode(file, maxPixels);
        Assert.False(r.Ok);
        Assert.Null(r.Bgra);
        Assert.False(string.IsNullOrWhiteSpace(r.Reason));
        return r.Reason!;
    }

    /* ---- pictures ---- */

    [Fact]
    public void TwoColour87aIsExact()
    {
        int[][] g = [[255, 255, 255], [10, 20, 30]];
        var f = new Frame(8, 8, Enumerable.Range(0, 64).Select(i => (i % 8 + i / 8) & 1).ToArray(), 2);
        var r = GifFirstFrame.Decode(Gif(8, 8, g, [f], "87a"));
        Assert.True(r.Ok, r.Reason);
        Assert.Null(Diff(r.Bgra, Expected(8, 8, g, f)));
        Assert.Equal(new byte[] { 255, 255, 255, 255, 30, 20, 10, 255 }, r.Bgra![..8]);
        Assert.False(r.Interlaced);
        Assert.Equal(1, r.Frames);
    }

    [Fact]
    public void ThePictureAsABmpFileIsTopDownAndExact()
    {
        int[][] g = [[255, 255, 255], [10, 20, 30]];
        var r = GifFirstFrame.Decode(Gif(9, 8, g, [new Frame(9, 8, Enumerable.Range(0, 72).Select(i => i < 9 ? 1 : 0).ToArray(), 2)]));
        var b = r.Bmp()!;
        Assert.Equal((byte)'B', b[0]); Assert.Equal((byte)'M', b[1]);
        int At(int o) => BitConverter.ToInt32(b, o);
        Assert.Equal((b.Length, 54, 40, 9, -8), (At(2), At(10), At(14), At(18), At(22)));
        Assert.Equal((1, 32, 0), (BitConverter.ToInt16(b, 26), BitConverter.ToInt16(b, 28), At(30)));
        Assert.Equal(new byte[] { 30, 20, 10, 255 }, b[54..58]);   // the top row comes first
        Assert.Equal(r.Bgra, b[54..]);
        Assert.Null(GifFirstFrame.Decode([1, 2, 3]).Bmp());
    }

    [Fact]
    public void NoiseFillsTheCodeTableAndStillMatches()
    {
        var g = Palette(256, 7);
        var idx = Noise(300, 200, 256, 11);
        Assert.True(Lzw(idx, 8).Length > 50_000);
        Same(300, 200, g, new Frame(300, 200, idx));
        Same(300, 200, g, new Frame(300, 200, idx, ClearEvery: 50));
        Same(300, 200, g, new Frame(300, 200, idx, Deferred: true));
    }

    [Fact]
    public void LongRunsMakeDeepChains()
    {
        var idx = Enumerable.Range(0, 300 * 200).Select(i => i / 977 % 3).ToArray();
        Same(300, 200, Palette(3, 5), new Frame(300, 200, idx, 2));
        Same(300, 200, Palette(3, 5), new Frame(300, 200, idx, 2, Deferred: true));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void EveryCodeSizeDecodes(int minSize) =>
        Same(97, 61, Palette(1 << minSize, (uint)minSize), new Frame(97, 61, Noise(97, 61, 1 << minSize, (uint)minSize * 3), minSize));

    [Fact]
    public void AnAnimatedGifGivesItsFirstFrameEvenWhenTheSecondIsCutOff()
    {
        var g = Palette(16, 3);
        var one = new Frame(40, 30, Noise(40, 30, 16, 1), 4);
        var two = new Frame(40, 30, Noise(40, 30, 16, 2), 4);
        byte[] comment = [0x21, 0xfe, .. Blocks(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("a comment long enough to need two blocks ", 9))))];
        byte[] plain = [0x21, 0x01, 12, 0, 0, 0, 0, 10, 0, 10, 0, 8, 8, 1, 0, .. Blocks("hello"u8.ToArray())];
        var file = Gif(40, 30, g, [one, two], "89a", true, comment, plain);
        var want = Expected(40, 30, g, one);
        var r = GifFirstFrame.Decode(file);
        Assert.Null(Diff(r.Bgra, want));
        Assert.NotNull(Diff(r.Bgra, Expected(40, 30, g, two)));
        Assert.Equal(1, r.Frames);
        Assert.Null(Diff(GifFirstFrame.Decode(file[..^20]).Bgra, want));
    }

    [Fact]
    public void TransparentPixelsAreOpaqueBlack()
    {
        int[][] g = [[200, 100, 50], [255, 255, 255], [0, 128, 255], [9, 9, 9]];
        var idx = Noise(20, 20, 4, 9);
        var r = Same(20, 20, g, new Frame(20, 20, idx, 2, Transparent: 1));
        int at = Array.IndexOf(idx, 1) * 4;
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, r.Bgra![at..(at + 4)]);
        // The second frame's transparency says nothing about the first.
        Same(20, 20, g, new Frame(20, 20, idx, 2), new Frame(20, 20, idx, 2, Transparent: 1));
    }

    [Fact]
    public void ASmallerImageSitsOnBlackAndIsClippedAtTheScreenEdge()
    {
        var g = Palette(8, 21);
        var r = Same(30, 20, g, new Frame(10, 6, Noise(10, 6, 8, 4), 3, 7, 5));
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, r.Bgra![..4]);
        Same(30, 20, g, new Frame(17, 11, Noise(17, 11, 8, 5), 3, 22, 15));
        Same(30, 20, g, new Frame(5, 5, Noise(5, 5, 8, 6), 3, 40, 40));
    }

    [Fact]
    public void InterlacedRowsLandInOrder()
    {
        var g = Palette(16, 33);
        Assert.True(Same(23, 37, g, new Frame(23, 37, Noise(23, 37, 16, 8), 4, Interlaced: true)).Interlaced);
        foreach (int h in new[] { 1, 2, 3, 4, 5, 8, 9 })
            Same(6, h, g, new Frame(6, h, Noise(6, h, 16, (uint)h + 50), 4, Interlaced: true));
        Same(20, 20, g, new Frame(21, 17, Noise(21, 17, 16, 77), 4, 5, 9, Interlaced: true));
    }

    [Fact]
    public void ALocalColourTableWinsOverTheGlobalOne()
    {
        int[][] red = [[255, 0, 0], [255, 0, 0], [255, 0, 0], [255, 0, 0]];
        int[][] local = [[1, 2, 3], [4, 5, 6], [7, 8, 9], [10, 11, 12]];
        var f = new Frame(9, 9, Noise(9, 9, 4, 3), 2, Local: local);
        var r = Same(9, 9, red, f);
        Assert.DoesNotContain(Enumerable.Range(0, 81), i => r.Bgra![i * 4 + 2] == 255);
        Same(9, 9, null, f);
    }

    [Fact]
    public void AnEmptyScreenTakesTheImagesSize()
    {
        var g = Palette(4, 4);
        var f = new Frame(12, 7, Noise(12, 7, 4, 1), 2, 3, 3);
        var r = GifFirstFrame.Decode(Gif(0, 0, g, [f]));
        Assert.Equal((12, 7), (r.W, r.H));
        Assert.Null(Diff(r.Bgra, Expected(12, 7, g, f with { X = 0, Y = 0 })));
        Assert.Contains("has no pixels", Refused(Gif(0, 0, g, [new Frame(0, 7, [0], 2)])));
    }

    [Fact]
    public void NoColourTableIsAGreyRamp()
    {
        var idx = Noise(10, 10, 4, 12);
        var r = GifFirstFrame.Decode(Gif(10, 10, null, [new Frame(10, 10, idx, 2)]));
        Assert.True(r.Ok, r.Reason);
        for (int i = 0; i < idx.Length; i++)
        {
            byte grey = (byte)(idx[i] * 85);
            Assert.Equal(new byte[] { grey, grey, grey, 255 }, r.Bgra![(i * 4)..(i * 4 + 4)]);
        }
    }

    [Fact]
    public void PictureDataThatStopsEarlyInACompleteFileIsDrawnAsFarAsItGoes()
    {
        int[][] g = [[255, 255, 255], [255, 255, 255]];
        // The image says 4x4, the data holds one row.
        byte[] file = [.. "GIF89a"u8, 4, 0, 4, 0, 0x80, 0, 0, .. Table(g).Table, 0x2c, 0, 0, 0, 0, 4, 0, 4, 0, 0, 2, .. Blocks(Lzw([0, 1, 0, 1], 2)), 0x3b];
        var r = GifFirstFrame.Decode(file);
        Assert.True(r.Ok, r.Reason);
        Assert.Equal(255, r.Bgra![12]);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, r.Bgra[16..20]);
    }

    /* ---- refusals ---- */

    [Fact]
    public void EveryPrefixOfAGifIsARefusalOrTheWholePicture()
    {
        var g = Palette(256, 1);
        var f = new Frame(64, 64, Noise(64, 64, 256, 2));
        var file = Gif(64, 64, g, [f]);
        var want = Expected(64, 64, g, f);
        for (int n = 0; n < file.Length; n++)
        {
            var r = GifFirstFrame.Decode(file[..n]);
            if (r.Ok) Assert.Null(Diff(r.Bgra, want));
            else Assert.True(r.Reason!.Length > 10, $"prefix {n}");
        }
        Assert.Matches(@"^the file is cut short: it ends partway through the first image \(\d+ of 4096 pixels arrived\)$", Refused(file[..(file.Length * 6 / 10)]));
        Assert.Equal("the file is cut short: it ends inside the GIF screen descriptor", Refused(file[..10]));
        Assert.Equal("the file is cut short: it ends inside the global colour table", Refused(file[..100]));
        int body = 13 + 768;
        Assert.Equal("the file ends before its first image (no image data found)", Refused(file[..body]));
        Assert.Equal("the file is cut short inside an extension block", Refused(file[..(body + 4)]));
        Assert.Equal("the file is cut short inside the first image descriptor", Refused(file[..(body + 8 + 5)]));
        Assert.Equal("the file is cut short: it ends before the first image's picture data", Refused(file[..(body + 8 + 10)]));
    }

    [Fact]
    public void ACutLocalColourTableIsNamed()
    {
        var file = Gif(9, 9, null, [new Frame(9, 9, Noise(9, 9, 4, 3), 2, Local: [[1, 2, 3], [4, 5, 6], [7, 8, 9], [1, 1, 1]])], "87a");
        Assert.Equal("the file is cut short inside the first image's local colour table", Refused(file[..(13 + 10 + 5)]));
    }

    [Fact]
    public void WhatIsNotAGifIsRefused()
    {
        Assert.Equal("the file is not a GIF (no GIF87a/GIF89a header)", Refused([0x89, .. "PNG\r\n"u8, 0x1a, 0x0a, .. new byte[16]]));
        Assert.Equal("the file is not a GIF (no GIF87a/GIF89a header; it is only 0 bytes long)", Refused([]));
        Assert.Contains("no file contents were given", Refused(null));
    }

    [Fact]
    public void CorruptGifsSayWhatIsWrong()
    {
        byte[] head = [.. "GIF89a"u8, 4, 0, 4, 0, 0, 0, 0];
        byte[] image = [0x2c, 0, 0, 0, 0, 4, 0, 4, 0, 0];
        Assert.Equal("the GIF has no images (the trailer comes before any picture)", Refused([.. head, 0x3b]));
        Assert.Equal("the GIF is corrupt: an unknown block (byte 0x07) at offset 13 before the first image", Refused([.. head, 0x07]));
        Assert.Equal("the GIF is corrupt: the first image's LZW code size is 9 (it must be between 1 and 8)", Refused([.. head, .. image, 9, 0]));
        Assert.Equal("the GIF is corrupt: the first image's LZW code size is 0 (it must be between 1 and 8)", Refused([.. head, .. image, 0, 0]));
        // clear (4), then 7: a code that does not exist yet
        Assert.Equal("the GIF is corrupt: the first image's LZW picture data has an impossible code (after 0 of 16 pixels)", Refused([.. head, .. image, 2, 1, 4 | (7 << 3), 0, 0x3b]));
    }

    [Fact]
    public void RandomBytesNeverThrow()
    {
        var r = new Rng(99);
        for (int t = 0; t < 300; t++)
        {
            var g = new byte[13 + r.Below(400)];
            for (int i = 0; i < g.Length; i++) g[i] = (byte)r.Below(256);
            "GIF89a"u8.CopyTo(g);
            g[6] = (byte)(1 + t % 40);
            g[7] = 0;
            g[8] = (byte)(1 + t % 30);
            g[9] = 0;
            var got = GifFirstFrame.Decode(g);
            // "could not be read" would be a caught crash.
            if (!got.Ok) Assert.DoesNotContain("could not be read", got.Reason);
        }
    }

    [Fact]
    public void ATooBigGifIsRefusedBeforeAnythingIsMadeForIt()
    {
        var file = Gif(100, 100, Palette(4, 1), [new Frame(100, 100, Noise(100, 100, 4, 1), 2)]);
        Assert.Equal("the GIF is too big: 100 x 100 is more than the 5000-pixel limit", Refused(file, 5000));
        Assert.True(GifFirstFrame.Decode(file, 10_000).Ok);
        byte[] big = [.. "GIF89a"u8, 0, 0x20, 0, 0x20, 0, 0, 0, 0x2c, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x4c, 1, 0, 0x3b];
        Assert.Equal("the GIF is too big: 8192 x 8192 is more than the 64000000-pixel limit", Refused(big));
        byte[] wide = [.. "GIF89a"u8, 4, 0, 4, 0, 0, 0, 0, 0x2c, 0, 0, 0, 0, 0, 0x20, 0, 0x20, 0, 2, 2, 0x4c, 1, 0, 0x3b];
        Assert.Equal("the GIF's first image is too big: 8192 x 8192 is more than the 64000000-pixel limit", Refused(wide));
    }

    [Fact]
    public void AFullHdFrameDecodesInUnderASecond()
    {
        const int w = 1920, h = 1080;
        var g = Palette(256, 2);
        var r = new Rng(5);
        var idx = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                idx[y * w + x] = r.Next() < 0.5 ? r.Below(256) : ((x >> 4) + (y >> 4)) & 255;
        var f = new Frame(w, h, idx);
        var file = Gif(w, h, g, [f]);
        GifFirstFrame.Decode(file);
        var clock = Stopwatch.StartNew();
        var got = GifFirstFrame.Decode(file);
        clock.Stop();
        Assert.Null(Diff(got.Bgra, Expected(w, h, g, f)));
        Assert.True(clock.ElapsedMilliseconds < 1000, $"{clock.ElapsedMilliseconds} ms");
    }
}
