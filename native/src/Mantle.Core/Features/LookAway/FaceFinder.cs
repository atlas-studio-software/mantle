using System;
using System.IO;
using System.Security.Cryptography;

namespace Mantle.Core.Features.LookAway;

/// <summary>One camera picture, borrowed for the length of a call: brightness, and colour at half size when there is any (NV12).</summary>
public readonly ref struct LookFrame(int width, int height, ReadOnlySpan<byte> luma, int lumaStride, ReadOnlySpan<byte> chroma = default, int chromaStride = 0)
{
    public readonly int Width = width, Height = height, LumaStride = lumaStride, ChromaStride = chromaStride;
    public readonly ReadOnlySpan<byte> Luma = luma, Chroma = chroma;
}

/// <summary>The face model or a picture is not what it must be, in Mantle's own words: they may be shown and logged as they are.</summary>
internal sealed class FaceModelException(string words, Exception? inner = null) : Exception(words, inner), Platform.ISaid;

/// <summary>What one picture said. Angles are null when there is no face; size is the face's share of the picture's height.</summary>
internal readonly record struct Sight(bool Face, double Score, double? Yaw, double? Pitch, double Size)
{
    public static readonly Sight Nobody = new(false, 0, null, null, 0);
}

/// <summary>A found face, in shares of the picture (0 to 1). Points: right eye, left eye, nose tip, mouth, right ear, left ear.</summary>
internal struct FaceBox
{
    public float X, Y, W, H, Score;
    public Six Px, Py;

    [System.Runtime.CompilerServices.InlineArray(6)]
    public struct Six { private float _0; }
}

/// <summary>
/// Finds the face in a picture and says which way it points. The picture is scaled to the model's square with a black
/// border, the model answers with 896 guesses around fixed places, overlapping guesses are merged, and what does not sit
/// like a face is thrown away. With several faces the largest is the user's. Allocates nothing after it is made.
/// </summary>
internal sealed class FaceFinder
{
    internal const string ModelName = "Mantle.Core.LookAway.blaze_face_short_range.tflite";
    internal const string ModelSha256 = "b4578f35940bf5a1a655214a1cce5cab13eba73c1297cd78e1a04c2380b0152f";

    private const int Side = FaceNet.Side;
    private const float MinScore = 0.5f, Overlap = 0.3f;

    private readonly FaceNet _net;
    private readonly float[] _y = new float[Side * Side], _u = new float[Side * Side], _v = new float[Side * Side];
    private readonly Shrink _lumaX = new(), _lumaY = new(), _chromaX = new(), _chromaY = new();
    private readonly float[] _anchorX = new float[FaceNet.Boxes], _anchorY = new float[FaceNet.Boxes];
    private readonly int[] _order = new int[FaceNet.Boxes];
    private readonly FaceBox[] _guess = new FaceBox[FaceNet.Boxes];
    private readonly FaceBox[] _faces = new FaceBox[16];

    /// <summary>Things that looked like a face but did not sit like one, since this was made.</summary>
    public long Rejected { get; private set; }

    /// <summary>Everything found in the last picture, before the "sits like a face" check.</summary>
    internal ReadOnlySpan<FaceBox> Found => _faces.AsSpan(0, _found);
    private int _found;

    public long WorkingBytes => _net.WorkingBytes;

    private FaceFinder(FaceNet net)
    {
        _net = net;
        int n = 0;
        foreach ((int cells, int each) in ((int, int)[])[(16, 2), (8, 6)])
            for (int y = 0; y < cells; y++)
                for (int x = 0; x < cells; x++)
                    for (int k = 0; k < each; k++, n++) (_anchorX[n], _anchorY[n]) = ((x + 0.5f) / cells, (y + 0.5f) / cells);
    }

    /// <summary>Reads the model that is built into Mantle. Throws with a plain reason when it is not there or not the file we know.</summary>
    public static FaceFinder Load()
    {
        using Stream s = typeof(FaceFinder).Assembly.GetManifestResourceStream(ModelName) ?? throw new FaceModelException("it is missing from this copy of Mantle");
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return From(bytes);
    }

    internal static FaceFinder From(byte[] model)
    {
        if (!Convert.ToHexString(SHA256.HashData(model)).Equals(ModelSha256, StringComparison.OrdinalIgnoreCase)) throw new FaceModelException("the file is damaged");
        return new FaceFinder(new FaceNet(model));
    }

    /// <summary>Wipes the last picture and all that was worked out from it.</summary>
    public void Forget()
    {
        _net.Forget();
        Array.Clear(_y); Array.Clear(_u); Array.Clear(_v);
        Array.Clear(_faces); Array.Clear(_guess);
        _found = 0;
    }

    /// <summary>Looks at one picture.</summary>
    public Sight Look(in LookFrame f)
    {
        Find(f);
        int best = -1;
        float area = 0;
        for (int i = 0; i < _found; i++)
        {
            ref readonly FaceBox b = ref _faces[i];
            if (!SitsLikeAFace(b, f.Width, f.Height)) { Rejected++; continue; }
            float a = b.W * f.Width * (b.H * f.Height);
            if (a > area) (best, area) = (i, a);
        }
        if (best < 0) return Sight.Nobody;
        ref readonly FaceBox face = ref _faces[best];
        (double Yaw, double Pitch)? pose = Pose(face);
        return new Sight(true, Round(face.Score), pose is { } p ? Round(p.Yaw) : null, pose is { } q ? Round(q.Pitch) : null, Round(face.H));
    }

    private static double Round(double x) => Math.Round(x, 2);

    /* ---- the picture into the model ---- */

    private void Find(in LookFrame f)
    {
        _found = 0;
        if (f.Width < 16 || f.Height < 16 || f.LumaStride < f.Width || f.Luma.Length < (f.Height - 1) * (long)f.LumaStride + f.Width) throw new FaceModelException("the camera sent a picture of a size that cannot be read");
        float scale = (float)Side / Math.Max(f.Width, f.Height);
        int w = Math.Max(1, (int)MathF.Round(f.Width * scale)), h = Math.Max(1, (int)MathF.Round(f.Height * scale));
        int left = (Side - w) / 2, top = (Side - h) / 2;

        _lumaX.Set(f.Width, w); _lumaY.Set(f.Height, h);
        Shrink.Run(f.Luma, f.LumaStride, 1, _lumaX, _lumaY, _y);
        bool colour = !f.Chroma.IsEmpty;
        if (colour)
        {
            int cw = f.Width / 2, ch = f.Height / 2;
            if (f.ChromaStride < cw * 2 || f.Chroma.Length < (ch - 1) * (long)f.ChromaStride + cw * 2) throw new FaceModelException("the camera sent a picture of a size that cannot be read");
            _chromaX.Set(cw, w); _chromaY.Set(ch, h);
            Shrink.Run(f.Chroma, f.ChromaStride, 2, _chromaX, _chromaY, _u);
            Shrink.Run(f.Chroma[1..], f.ChromaStride, 2, _chromaX, _chromaY, _v);
        }

        Span<float> input = _net.Input;
        input.Fill(-1);   // the border is black
        int pitch = FaceNet.Pitch(3);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                // video range (16..235) to light, then BT.601 colour, which is what cameras send at these sizes
                float l = 1.164f * (_y[i] - 16), u = colour ? _u[i] - 128 : 0, v = colour ? _v[i] - 128 : 0;
                Span<float> px = input.Slice(((top + y) * Side + left + x) * pitch, 3);
                px[0] = Level(l + 1.596f * v);
                px[1] = Level(l - 0.392f * u - 0.813f * v);
                px[2] = Level(l + 2.017f * u);
            }
        _net.Run();
        Decode((float)w / Side, (float)h / Side, (float)left / Side, (float)top / Side);
    }

    private static float Level(float c) => (Math.Clamp(c, 0, 255) - 127.5f) / 127.5f;

    /* ---- the model's guesses into faces ---- */

    private void Decode(float w, float h, float left, float top)
    {
        ReadOnlySpan<float> scores = _net.Scores, numbers = _net.BoxNumbers;
        int n = 0;
        for (int i = 0; i < FaceNet.Boxes; i++)
        {
            float s = 1 / (1 + MathF.Exp(-Math.Clamp(scores[i], -100, 100)));
            if (!(s >= MinScore)) continue;
            ReadOnlySpan<float> r = numbers.Slice(i * FaceNet.Numbers, FaceNet.Numbers);
            ref FaceBox g = ref _guess[i];
            g.Score = s;
            g.W = r[2] / Side; g.H = r[3] / Side;
            g.X = r[0] / Side + _anchorX[i] - g.W / 2; g.Y = r[1] / Side + _anchorY[i] - g.H / 2;
            for (int k = 0; k < 6; k++) { g.Px[k] = r[4 + 2 * k] / Side + _anchorX[i]; g.Py[k] = r[5 + 2 * k] / Side + _anchorY[i]; }
            int at = n++;   // best first
            while (at > 0 && _guess[_order[at - 1]].Score < s) { _order[at] = _order[at - 1]; at--; }
            _order[at] = i;
        }

        // the best guess and all that overlap it become one face, each counting by its score
        while (n > 0 && _found < _faces.Length)
        {
            FaceBox top1 = _guess[_order[0]], sum = default;
            float total = 0;
            int kept = 0;
            for (int j = 0; j < n; j++)
            {
                ref FaceBox g = ref _guess[_order[j]];
                if (j > 0 && Shared(top1, g) <= Overlap) { _order[kept++] = _order[j]; continue; }
                float s = g.Score;
                total += s;
                sum.X += g.X * s; sum.Y += g.Y * s; sum.W += g.W * s; sum.H += g.H * s;
                for (int k = 0; k < 6; k++) { sum.Px[k] += g.Px[k] * s; sum.Py[k] += g.Py[k] * s; }
            }
            n = kept;
            ref FaceBox o = ref _faces[_found++];
            o.Score = top1.Score;
            // out of the square with its border, into shares of the picture
            o.X = (sum.X / total - left) / w; o.Y = (sum.Y / total - top) / h; o.W = sum.W / total / w; o.H = sum.H / total / h;
            for (int k = 0; k < 6; k++) { o.Px[k] = (sum.Px[k] / total - left) / w; o.Py[k] = (sum.Py[k] / total - top) / h; }
        }
    }

    private static float Shared(in FaceBox a, in FaceBox b)
    {
        float w = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X), h = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
        if (w <= 0 || h <= 0) return 0;
        float both = w * h, all = a.W * a.H + b.W * b.H - both;
        return all > 0 ? both / all : 0;
    }

    /* ---- is it a face, and which way does it point ---- */

    /// <summary>
    /// Do the points sit where a face has them? In shares of the box: eyes apart 0.15 or more, their line tilted at most
    /// 35 degrees, nose 0.15 to 0.5 below them, mouth 0.3 to 0.75. Real faces measured 0.38 to 0.42, 0 to 7, 0.21 to 0.31
    /// and 0.43 to 0.47. A full profile fails (its eyes collapse), which is right: it is looking away.
    /// </summary>
    internal static bool SitsLikeAFace(in FaceBox b, int width, int height)
    {
        double bw = b.W * width, bh = b.H * height;
        if (!(bw > 0 && bh > 0)) return false;
        double ex = (b.Px[1] - b.Px[0]) * width, ey = (b.Py[1] - b.Py[0]) * height, eyes = (b.Py[0] + b.Py[1]) / 2 * height;
        double apart = Math.Sqrt(ex * ex + ey * ey) / bw, a = Math.Abs(Math.Atan2(ey, ex) * 180 / Math.PI), tilt = Math.Min(a, 180 - a);
        double nose = (b.Py[2] * height - eyes) / bh, mouth = (b.Py[3] * height - eyes) / bh;
        return apart >= 0.15 && tilt <= 35 && nose is >= 0.15 and <= 0.5 && mouth is >= 0.3 and <= 0.75;
    }

    /// <summary>
    /// Which way the head points, in rough degrees: sideways from where the nose sits between the eyes and between the ears,
    /// up and down from where it sits between the eyes and the mouth. Only ever compared with the user's own usual pose.
    /// </summary>
    internal static (double Yaw, double Pitch)? Pose(in FaceBox b)
    {
        double ex = b.Px[1] - b.Px[0], ey = b.Py[1] - b.Py[0], eyes = Math.Sqrt(ex * ex + ey * ey);
        if (!(eyes > 1e-4)) return null;
        double midX = (b.Px[0] + b.Px[1]) / 2.0, midY = (b.Py[0] + b.Py[1]) / 2.0;
        double off = (b.Px[2] - midX) / eyes, right = Math.Abs(b.Px[2] - b.Px[4]), left = Math.Abs(b.Px[5] - b.Px[2]);
        if (right + left > 1e-4) off = (off + (left - right) / (left + right)) / 2;
        double yaw = Math.Asin(Math.Clamp(off * 1.4, -1, 1)) * 180 / Math.PI, span = b.Py[3] - midY;
        double pitch = span > 1e-4 ? ((b.Py[2] - midY) / span - 0.55) * 120 : 0;
        return double.IsFinite(yaw) && double.IsFinite(pitch) ? (yaw, pitch) : null;
    }

    /// <summary>How to scale one direction: each new pixel is a weighted mean of the old ones around it (a triangle, so shrinking does not flicker).</summary>
    private sealed class Shrink
    {
        private int _from, _to, _most;
        private readonly int[] _first = new int[Side], _count = new int[Side];
        private float[] _weights = [];
        private readonly float[] _row = new float[Side];

        public void Set(int from, int to)
        {
            if (from == _from && to == _to) return;
            (_from, _to) = (from, to);
            float scale = (float)from / to, reach = Math.Max(1, scale);
            _most = (int)MathF.Ceiling(reach) * 2 + 1;
            _weights = new float[to * _most];
            for (int i = 0; i < to; i++)
            {
                float at = (i + 0.5f) * scale - 0.5f, sum = 0;
                int a = Math.Max(0, (int)MathF.Floor(at - reach) + 1), b = Math.Min(from - 1, (int)MathF.Ceiling(at + reach) - 1);
                (_first[i], _count[i]) = (a, b - a + 1);
                Span<float> w = _weights.AsSpan(i * _most, _most);
                for (int k = 0; k <= b - a; k++) sum += w[k] = Math.Max(0, 1 - Math.Abs(a + k - at) / reach);
                for (int k = 0; k <= b - a; k++) w[k] /= sum;
            }
        }

        /// <summary>Scales one channel (every <paramref name="step"/>th byte) into <paramref name="to"/>, packed.</summary>
        public static void Run(ReadOnlySpan<byte> from, int stride, int step, Shrink x, Shrink y, float[] to)
        {
            Array.Clear(to, 0, x._to * y._to);
            int next = 0;
            for (int sy = 0; sy < y._from; sy++)
            {
                while (next < y._to && y._first[next] + y._count[next] <= sy) next++;
                bool wanted = false;
                for (int dy = next; dy < y._to && y._first[dy] <= sy; dy++)
                {
                    if (!wanted) { Across(from.Slice(sy * stride), step, x); wanted = true; }
                    float w = y._weights[dy * y._most + sy - y._first[dy]];
                    Span<float> dst = to.AsSpan(dy * x._to, x._to);
                    for (int i = 0; i < dst.Length; i++) dst[i] += x._row[i] * w;
                }
            }
        }

        private static void Across(ReadOnlySpan<byte> row, int step, Shrink x)
        {
            for (int i = 0; i < x._to; i++)
            {
                ReadOnlySpan<float> w = x._weights.AsSpan(i * x._most, x._count[i]);
                int at = x._first[i] * step;
                float s = 0;
                for (int k = 0; k < w.Length; k++, at += step) s += row[at] * w[k];
                x._row[i] = s;
            }
        }
    }
}
