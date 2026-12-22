using System;
using System.Collections.Generic;
using System.IO;
using Mantle.Core.Features.Screenshot;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>
/// The card's small picture, cut from the held frame's files (SHOT-084, SHOT-395). Each file is a header and then
/// opaque RGBA rows, top-down. Only the bytes the small picture needs are read: a few rows for each of its rows, each no
/// wider than the piece. No Bitmap of the whole screen is ever made. Any thread; every file is closed on return.
/// </summary>
internal static class ShotCardPicture
{
    /// The picture's own size in pixels: 104 x 66 DIP, sharp up to 200 %.
    public const int W = 208, H = 132;
    /// Samples averaged along each side of one output pixel: enough to keep text from sparkling, still a few hundred short reads.
    const int MaxSamples = 4;

    /// The middle of the box, scaled to cover W x H, as BGRA. Throws when a file cannot be read.
    public static byte[] Cut(IReadOnlyList<ShotPiece> pieces, int boxW, int boxH)
    {
        if (boxW <= 0 || boxH <= 0 || pieces.Count == 0) throw new InvalidDataException("the capture has no picture");
        double k = Math.Min((double)boxW / W, (double)boxH / H);      // box pixels for one output pixel
        double left = (boxW - W * k) / 2, top = (boxH - H * k) / 2;
        int n = Math.Clamp((int)Math.Ceiling(k), 1, MaxSamples);
        var sum = new int[W * H * 3];
        var hits = new int[W * H];

        foreach (var p in pieces)
        {
            if (p.W <= 0 || p.H <= 0) continue;
            if (p.Sx < 0 || p.Sy < 0 || p.Sx + p.W > p.MonW || p.Sy + p.H > p.MonH) throw new InvalidDataException("a piece lies outside its screen's picture");
            // what of this piece the small picture shows
            int bx0 = Math.Max(p.Dx, (int)Math.Floor(left)), bx1 = Math.Min(p.Dx + p.W, (int)Math.Ceiling(left + W * k));
            if (bx1 <= bx0) continue;
            var row = new byte[(bx1 - bx0) * 4];
            using var f = new FileStream(p.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            int last = -1;
            for (int oy = 0; oy < H; oy++)
                for (int j = 0; j < n; j++)
                {
                    int by = Math.Min(boxH - 1, (int)(top + (oy + (j + .5) / n) * k));
                    if (by < p.Dy || by >= p.Dy + p.H) continue;
                    if (by != last)
                    {
                        f.Position = p.Offset + ((long)(p.Sy + by - p.Dy) * p.MonW + p.Sx + bx0 - p.Dx) * 4;
                        f.ReadExactly(row, 0, row.Length);
                        last = by;
                    }
                    for (int ox = 0; ox < W; ox++)
                        for (int i = 0; i < n; i++)
                        {
                            int bx = Math.Min(boxW - 1, (int)(left + (ox + (i + .5) / n) * k));
                            if (bx < bx0 || bx >= bx1) continue;
                            int s = (bx - bx0) * 4, d = oy * W + ox;
                            sum[d * 3] += row[s]; sum[d * 3 + 1] += row[s + 1]; sum[d * 3 + 2] += row[s + 2];
                            hits[d]++;
                        }
                }
        }

        var px = new byte[W * H * 4];
        for (int d = 0; d < W * H; d++)
        {
            int c = hits[d];
            if (c == 0) continue;   // no screen there: the card's own ground shows
            px[d * 4] = (byte)(sum[d * 3 + 2] / c); px[d * 4 + 1] = (byte)(sum[d * 3 + 1] / c); px[d * 4 + 2] = (byte)(sum[d * 3] / c);
            px[d * 4 + 3] = 255;
        }
        return px;
    }
}
