using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using Mantle.Core.Platform;

namespace Mantle.Core.Imaging;

/// <summary>
/// The first picture of a GIF, or the reason there is none. <see cref="Bgra"/> is W*H*4 bytes in
/// B, G, R, A order, top row first, every A = 255.
/// </summary>
public sealed record GifFrame(bool Ok, int W, int H, byte[]? Bgra, bool Interlaced, string? Reason)
{
    /// <summary>Always 1 for a decoded picture: later frames are never read.</summary>
    public int Frames => Ok ? 1 : 0;

    /// <summary>The picture as an uncompressed 32-bit BMP file, for a reader that takes picture files only; null without a picture.</summary>
    public byte[]? Bmp()
    {
        if (!Ok || Bgra == null) return null;
        const int head = 14 + 40;
        var f = new byte[head + Bgra.Length];
        f[0] = (byte)'B'; f[1] = (byte)'M';
        var s = f.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s[2..], f.Length);
        BinaryPrimitives.WriteInt32LittleEndian(s[10..], head);
        BinaryPrimitives.WriteInt32LittleEndian(s[14..], 40);
        BinaryPrimitives.WriteInt32LittleEndian(s[18..], W);
        BinaryPrimitives.WriteInt32LittleEndian(s[22..], -H);   // top row first
        BinaryPrimitives.WriteInt16LittleEndian(s[26..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[28..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(s[34..], Bgra.Length);
        Bgra.CopyTo(s[head..]);
        return f;
    }

    internal static GifFrame No(string reason) => new(false, 0, 0, null, false, reason);
}

/// <summary>
/// Decodes only the FIRST frame of a GIF, in plain managed code (port of lib/gif-frame.js). The
/// look-sync still of an animated wallpaper is made from it. Transparent pixels and the screen area
/// the first image does not cover are opaque black. Never throws; every refusal has a reason.
/// </summary>
public static class GifFirstFrame
{
    public const long DefaultMaxPixels = 64_000_000;

    public static GifFrame Decode(byte[]? file, long maxPixels = DefaultMaxPixels)
    {
        if (file is null) return GifFrame.No("no file contents were given (expected the bytes of the .gif file)");
        try
        {
            return DecodeInner(file, maxPixels > 0 ? maxPixels : DefaultMaxPixels);
        }
        catch (Exception err)
        {
            return GifFrame.No("the GIF could not be read: " + PlatformWords.Why(err));
        }
    }

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    private static GifFrame DecodeInner(byte[] buf, long maxPixels)
    {
        int n = buf.Length;
        ReadOnlySpan<byte> all = buf;
        if (n < 6) return GifFrame.No("the file is not a GIF (no GIF87a/GIF89a header; it is only " + N(n) + " bytes long)");
        if (!all[..6].SequenceEqual("GIF87a"u8) && !all[..6].SequenceEqual("GIF89a"u8))
            return GifFrame.No("the file is not a GIF (no GIF87a/GIF89a header)");
        if (n < 13) return GifFrame.No("the file is cut short: it ends inside the GIF screen descriptor");

        int sw = BinaryPrimitives.ReadUInt16LittleEndian(all[6..]);
        int sh = BinaryPrimitives.ReadUInt16LittleEndian(all[8..]);
        int packed = buf[10];
        int p = 13;
        int tableAt = -1, tableCount = 0;
        if ((packed & 0x80) != 0)
        {
            tableCount = 1 << ((packed & 7) + 1);
            if (p + tableCount * 3 > n) return GifFrame.No("the file is cut short: it ends inside the global colour table");
            tableAt = p;
            p += tableCount * 3;
        }

        int transparent = -1;
        for (;;)
        {
            if (p >= n) return GifFrame.No("the file ends before its first image (no image data found)");
            int b = buf[p++];
            if (b == 0x2c) break;
            if (b == 0x3b) return GifFrame.No("the GIF has no images (the trailer comes before any picture)");
            if (b != 0x21)
                return GifFrame.No("the GIF is corrupt: an unknown block (byte 0x" + b.ToString("x2", CultureInfo.InvariantCulture) + ") at offset " + N(p - 1) + " before the first image");
            if (p >= n) return GifFrame.No("the file is cut short inside an extension block");
            int label = buf[p++];
            if (label == 0xf9 && p + 4 < n && buf[p] >= 4)
                transparent = (buf[p + 1] & 1) != 0 ? buf[p + 4] : -1;
            for (;;)
            {
                if (p >= n) return GifFrame.No("the file is cut short inside an extension block");
                int len = buf[p++];
                if (len == 0) break;
                p += len;
            }
        }

        if (p + 9 > n) return GifFrame.No("the file is cut short inside the first image descriptor");
        int ox = BinaryPrimitives.ReadUInt16LittleEndian(all[p..]);
        int oy = BinaryPrimitives.ReadUInt16LittleEndian(all[(p + 2)..]);
        int iw = BinaryPrimitives.ReadUInt16LittleEndian(all[(p + 4)..]);
        int ih = BinaryPrimitives.ReadUInt16LittleEndian(all[(p + 6)..]);
        int idPacked = buf[p + 8];
        p += 9;
        bool interlaced = (idPacked & 0x40) != 0;
        if ((idPacked & 0x80) != 0)
        {
            tableCount = 1 << ((idPacked & 7) + 1);
            if (p + tableCount * 3 > n) return GifFrame.No("the file is cut short inside the first image's local colour table");
            tableAt = p;
            p += tableCount * 3;
        }

        if (sw == 0 || sh == 0) { sw = iw; sh = ih; ox = 0; oy = 0; }
        if (sw == 0 || sh == 0) return GifFrame.No("the GIF has no pixels (its screen and its first image are both 0 wide or 0 tall)");
        if ((long)sw * sh > maxPixels) return GifFrame.No("the GIF is too big: " + N(sw) + " x " + N(sh) + " is more than the " + N(maxPixels) + "-pixel limit");
        if ((long)iw * ih > maxPixels) return GifFrame.No("the GIF's first image is too big: " + N(iw) + " x " + N(ih) + " is more than the " + N(maxPixels) + "-pixel limit");

        if (p >= n) return GifFrame.No("the file is cut short: it ends before the first image's picture data");
        int minSize = buf[p++];
        if (minSize is < 1 or > 8) return GifFrame.No("the GIF is corrupt: the first image's LZW code size is " + N(minSize) + " (it must be between 1 and 8)");

        // The picture data comes in blocks of at most 255 bytes; join them into one run.
        bool cut = false;
        var data = new byte[n - p];
        int dataLen = 0;
        for (int q = p; ;)
        {
            if (q >= n) { cut = true; break; }
            int len = buf[q++];
            if (len == 0) break;
            int take = Math.Min(len, n - q);
            Buffer.BlockCopy(buf, q, data, dataLen, take);
            dataLen += take;
            if (take < len) { cut = true; break; }
            q += len;
        }

        // 256 colours as B, G, R, A. Indexes past the table are black; no table at all is a grey ramp.
        var palette = new byte[256 * 4];
        for (int i = 0; i < 256; i++)
        {
            int o = i * 4;
            if (tableAt < 0)
            {
                int g = minSize >= 8 ? i : (int)Math.Min(255, Math.Floor(i * 255.0 / ((1 << minSize) - 1) + 0.5));
                palette[o] = palette[o + 1] = palette[o + 2] = (byte)g;
            }
            else if (i < tableCount)
            {
                palette[o] = buf[tableAt + i * 3 + 2];
                palette[o + 1] = buf[tableAt + i * 3 + 1];
                palette[o + 2] = buf[tableAt + i * 3];
            }
            palette[o + 3] = 255;
        }
        if (transparent >= 0) palette.AsSpan(transparent * 4, 3).Clear();

        var bgra = new byte[checked(sw * sh * 4)];
        Span<uint> pixels = MemoryMarshal.Cast<byte, uint>(bgra.AsSpan());
        pixels.Fill(MemoryMarshal.Read<uint>([0, 0, 0, 255]));

        var (count, corrupt) = Draw(data.AsSpan(0, dataLen), minSize, iw, ih, interlaced,
            pixels, MemoryMarshal.Cast<byte, uint>(palette.AsSpan()), sw, sh, ox, oy);
        int total = iw * ih;
        if (corrupt) return GifFrame.No("the GIF is corrupt: the first image's LZW picture data has an impossible code (after " + N(count) + " of " + N(total) + " pixels)");
        if (cut && count < total) return GifFrame.No("the file is cut short: it ends partway through the first image (" + N(count) + " of " + N(total) + " pixels arrived)");
        // A complete file whose picture data simply stops early is drawn as far as it goes, as browsers do.
        return new GifFrame(true, sw, sh, bgra, interlaced, null);
    }

    private static ReadOnlySpan<int> PassStart => [0, 4, 2, 1];
    private static ReadOnlySpan<int> PassStep => [8, 8, 4, 2];

    /// <summary>LZW decode straight onto the screen. Stops at the last pixel, at an end code, or at the end of the data.</summary>
    private static (int Count, bool Corrupt) Draw(ReadOnlySpan<byte> data, int minSize, int iw, int ih, bool interlaced,
        Span<uint> screen, ReadOnlySpan<uint> palette, int w, int h, int ox, int oy)
    {
        int total = iw * ih;
        if (total == 0) return (0, false);

        var prefix = new int[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var stack = new byte[4097];
        int clear = 1 << minSize;
        int eoi = clear + 1;
        for (int i = 0; i < clear; i++) { suffix[i] = (byte)i; first[i] = (byte)i; }

        int codeSize = minSize + 1;
        int mask = (1 << codeSize) - 1;
        int next = eoi + 1;
        int prev = -1;
        uint datum = 0;
        int bits = 0, pos = 0;

        int count = 0, x = 0, y = 0, pass = 0;
        int step = interlaced ? 8 : 1;
        int visible = Math.Clamp(w - ox, 0, iw);
        bool rowShown = oy < h;
        int rowBase = rowShown ? oy * w + ox : 0;

        for (;;)
        {
            while (bits < codeSize)
            {
                if (pos >= data.Length) return (count, false);
                datum |= (uint)data[pos++] << bits;
                bits += 8;
            }
            int code = (int)(datum & (uint)mask);
            datum >>= codeSize;
            bits -= codeSize;

            if (code == clear)
            {
                codeSize = minSize + 1;
                mask = (1 << codeSize) - 1;
                next = eoi + 1;
                prev = -1;
                continue;
            }
            if (code == eoi) return (count, false);

            if (prev == -1)
            {
                if (code > clear) return (count, true);
            }
            else if (code < next)
            {
                if (next < 4096)
                {
                    prefix[next] = prev;
                    suffix[next] = first[code];
                    first[next] = first[prev];
                    next++;
                }
            }
            else if (code == next && next < 4096)
            {
                prefix[next] = prev;
                suffix[next] = first[prev];
                first[next] = first[prev];
                next++;
            }
            else return (count, true);

            // No "not the first code after a clear": with a code size of 1 the first free code already needs 3 bits, so the codes
            // grow right there. From size 2 up the first free code always fits, and this is the same as with that check.
            if (next == mask + 1 && codeSize < 12)
            {
                codeSize++;
                mask = (1 << codeSize) - 1;
            }
            prev = code;

            // The string comes out backwards: walk it onto the stack, then draw it in order.
            int sp = 0, c = code;
            while (c > eoi) { stack[sp++] = suffix[c]; c = prefix[c]; }
            stack[sp++] = (byte)c;
            while (sp > 0)
            {
                byte index = stack[--sp];
                if (rowShown && x < visible) screen[rowBase + x] = palette[index];
                x++;
                count++;
                if (x < iw) continue;
                if (count >= total) return (count, false);
                x = 0;
                y += step;
                while (interlaced && y >= ih && pass < 3) { pass++; y = PassStart[pass]; step = PassStep[pass]; }
                rowShown = oy + y < h;
                rowBase = rowShown ? (oy + y) * w + ox : 0;
            }
        }
    }
}
