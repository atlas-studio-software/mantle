using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Mantle.Core.Features.LookAway;

/// <summary>
/// A picture from a file, as a camera would send it (NV12). For tests only: the test camera shows these instead of a real
/// camera. Reads 8-bit RGB PNG files without interlacing, which is what the test pictures are.
/// </summary>
internal sealed class LookStill
{
    public int Width { get; }
    public int Height { get; }
    private readonly byte[] _luma, _chroma;

    public LookFrame Frame => new(Width, Height, _luma, Width, _chroma, Width);

    /// <summary>The same picture without its colour.</summary>
    public LookFrame Grey => new(Width, Height, _luma, Width);

    /// <summary>From red, green, blue bytes. Width and height are even.</summary>
    public LookStill(int width, int height, byte[] rgb)
    {
        (Width, Height, _luma, _chroma) = (width, height, new byte[width * height], new byte[width * height / 2]);
        for (int i = 0; i < _luma.Length; i++)
        {
            int r = rgb[i * 3], g = rgb[i * 3 + 1], b = rgb[i * 3 + 2];
            _luma[i] = (byte)(16.5 + 0.257 * r + 0.504 * g + 0.098 * b);
        }
        for (int y = 0; y < height; y += 2)
            for (int x = 0; x < width; x += 2)
            {
                int r = 0, g = 0, b = 0;
                for (int k = 0; k < 4; k++) { int at = ((y + k / 2) * width + x + k % 2) * 3; r += rgb[at]; g += rgb[at + 1]; b += rgb[at + 2]; }
                int o = y / 2 * width + x;
                _chroma[o] = (byte)(128.5 + (-0.148 * r - 0.291 * g + 0.439 * b) / 4);
                _chroma[o + 1] = (byte)(128.5 + (0.439 * r - 0.368 * g - 0.071 * b) / 4);
            }
    }

    public static LookStill Read(string png)
    {
        (int w, int h, byte[] rgb) = Rgb(File.ReadAllBytes(png));
        return new LookStill(w, h, rgb);
    }

    internal static (int Width, int Height, byte[] Rgb) Rgb(byte[] png)
    {
        if (png.Length < 33 || !png.AsSpan(1, 3).SequenceEqual("PNG"u8)) throw new InvalidDataException("not a PNG picture");
        int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (png[24] != 8 || png[25] != 2 || png[28] != 0 || w is <= 0 or > 4096 || h is <= 0 or > 4096) throw new InvalidDataException("not an 8-bit RGB picture");
        using var packed = new MemoryStream();
        for (int at = 8; at + 12 <= png.Length;)
        {
            int n = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            if (png.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8)) packed.Write(png, at + 8, n);
            at = checked(at + 12 + n);
        }
        packed.Position = 0;
        using var z = new ZLibStream(packed, CompressionMode.Decompress);
        int line = w * 3;
        var rgb = new byte[line * h];
        for (int y = 0; y < h; y++)
        {
            int filter = z.ReadByte();
            Span<byte> row = rgb.AsSpan(y * line, line);
            z.ReadExactly(row);
            ReadOnlySpan<byte> up = y > 0 ? rgb.AsSpan((y - 1) * line, line) : new byte[line];
            for (int i = 0; i < line; i++)
            {
                int a = i >= 3 ? row[i - 3] : 0, b = up[i], c = i >= 3 ? up[i - 3] : 0;
                row[i] += (byte)(filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => throw new InvalidDataException("a damaged PNG picture") });
            }
        }
        return (w, h, rgb);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
