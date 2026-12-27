using System;
using System.IO;
using System.IO.Compression;
using Mantle.App.Features.Unfold;
using Mantle.Core.Features.Unfold;

namespace Mantle.Core.Tests.Features.Unfold;

/// <summary>
/// Draws the unfold off screen over made-up pictures, with no window and no display. The PNG writer is here and only here:
/// the app has no way to save a frame.
/// </summary>
static class UnfoldFrames
{
    public static ScreenPicture Flat(int w, int h, byte grey)
    {
        var px = new byte[w * h * 4];
        Array.Fill(px, grey);
        return new ScreenPicture(w, h, px);
    }

    /// Black, and white from this column on.
    public static ScreenPicture Edge(int w, int h, int from)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) if (i % w >= from) px.AsSpan(i * 4, 4).Fill(255);
        return new ScreenPicture(w, h, px);
    }

    /// <summary>A made-up desktop: a smooth wallpaper, a light and a dark window with lines like text, a bar with a pill.</summary>
    public static ScreenPicture Desktop(int w, int h)
    {
        var px = new byte[w * h * 4];
        double s = h / 1080.0;
        void Put(int x, int y, double r, double g, double b) { int i = (y * w + x) * 4; px[i] = (byte)Math.Clamp(b + .5, 0, 255); px[i + 1] = (byte)Math.Clamp(g + .5, 0, 255); px[i + 2] = (byte)Math.Clamp(r + .5, 0, 255); px[i + 3] = 255; }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double u = (double)x / w, v = (double)y / h, glow = Math.Exp(-(Math.Pow((u - .68) * 1.6, 2) + Math.Pow(v - .3, 2)) * 5), hill = 1 / (1 + Math.Exp(-(v - .72 - .06 * Math.Sin(u * 7)) * 26));
                double r = 28 + 40 * u + 190 * glow, g = 44 + 62 * v + 120 * glow, b = 92 + 60 * (1 - v) + 60 * glow;
                Put(x, y, r * (1 - .72 * hill), g * (1 - .6 * hill), b * (1 - .55 * hill));
            }
        void Box(double x0, double y0, double x1, double y1, double round, int r, int g, int b)
        {
            int ax = (int)(x0 * w), ay = (int)(y0 * h), bx = (int)(x1 * w), by = (int)(y1 * h);
            double q = round * s;
            for (int y = ay; y < by; y++)
                for (int x = ax; x < bx; x++)
                {
                    double dx = Math.Max(0, Math.Max(ax + q - x, x - (bx - 1 - q))), dy = Math.Max(0, Math.Max(ay + q - y, y - (by - 1 - q)));
                    if (dx * dx + dy * dy <= q * q) Put(x, y, r, g, b);
                }
        }
        var rnd = new Random(7);
        void Text(double x0, double y0, double x1, double y1, int r, int g, int b)
        {
            for (double y = y0 * h; y < y1 * h; y += 26 * s)
                for (double x = x0 * w, end = (x1 - rnd.NextDouble() * (x1 - x0) * .4) * w; x < end;)
                {
                    double word = (18 + rnd.Next(60)) * s;
                    for (double c = x; c < Math.Min(x + word, end); c += 7 * s)      // letters: thin strokes with gaps
                        for (int yy = (int)y; yy < y + 11 * s && yy < h; yy++)
                            for (int xx = (int)c; xx < c + 2 * s + 1 && xx < w; xx++) Put(xx, yy, r, g, b);
                    x += word + 9 * s;
                }
        }
        Box(.06, .12, .46, .82, 12, 246, 246, 248); Box(.06, .12, .46, .165, 12, 226, 227, 232); Text(.08, .21, .44, .78, 52, 54, 62);
        Box(.38, .22, .82, .9, 12, 30, 31, 36); Box(.38, .22, .82, .262, 12, 44, 45, 52); Text(.4, .31, .8, .86, 206, 208, 216);
        Box(.012, .012, .988, .052, 14, 238, 240, 246); Text(.025, .027, .16, .03, 40, 42, 50); Text(.86, .027, .97, .03, 40, 42, 50);
        for (int i = 0; i < 6; i++) Box(.42 + i * .028, .934, .441 + i * .028, .972, 9, 90 + i * 26, 190 - i * 18, 120 + (i * 53) % 110);
        return new ScreenPicture(w, h, px);
    }

    /// What the display shows: the frame over the live screen, which is the same picture.
    public static byte[] OverLive(byte[] frame, ScreenPicture live)
    {
        var o = new byte[frame.Length];
        for (int i = 0; i < o.Length; i += 4)
        {
            int left = 255 - frame[i + 3];
            for (int c = 0; c < 3; c++) o[i + c] = (byte)Math.Min(255, frame[i + c] + (live.Bgra[i + c] * left + 127) / 255);
            o[i + 3] = 255;
        }
        return o;
    }

    /// Several frames of one picture; <paramref name="each"/> gets their pixels.
    public static void Draw(ScreenPicture p, double scale, bool software, Action<Func<UnfoldFrame, byte[]>> each)
    {
        using var gpu = new UnfoldGpu(software, offscreen: true);
        gpu.Prepare(p, scale);
        each(f => { gpu.Draw(f); return gpu.Pixels(); });
    }

    public static void SavePng(string path, byte[] bgra, int w, int h)
    {
        var raw = new byte[h * (1 + w * 3)];
        for (int y = 0, o = 0; y < h; y++)
        {
            raw[o++] = 0;
            for (int x = 0; x < w; x++) { int i = (y * w + x) * 4; raw[o++] = bgra[i + 2]; raw[o++] = bgra[i + 1]; raw[o++] = bgra[i]; }
        }
        using var body = new MemoryStream();
        using (var z = new ZLibStream(body, CompressionLevel.Fastest, leaveOpen: true)) z.Write(raw);
        using var f = File.Create(path);
        f.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var head = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        head[8] = 8; head[9] = 2;
        Chunk(f, "IHDR", head); Chunk(f, "IDAT", body.ToArray()); Chunk(f, "IEND", Array.Empty<byte>());
    }

    static void Chunk(Stream f, string type, byte[] data)
    {
        var all = new byte[data.Length + 4];
        System.Text.Encoding.ASCII.GetBytes(type, all);
        data.CopyTo(all, 4);
        uint crc = 0xFFFFFFFF;
        foreach (byte b in all) { crc ^= b; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
        var n = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length); f.Write(n);
        f.Write(all);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~crc); f.Write(n);
    }
}
