using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Mantle.Core.Features.LookAway;

internal sealed partial class FaceNet
{
    /// <summary>One step of the chain: where it reads and writes was settled when it was made.</summary>
    private abstract class Layer
    {
        public abstract void Run();
    }

    /// <summary>The sizes of a layer that slides a window over a picture.</summary>
    private readonly record struct Grid(int InH, int InW, int InC, int OutH, int OutW, int OutC, int KernelH, int KernelW, int StrideY, int StrideX, bool Same)
    {
        /// <summary>Rows (or columns) of nothing before the picture; the odd one goes after it, as TensorFlow does.</summary>
        public int Top => Same ? Before(InH, OutH, KernelH, StrideY) : 0;
        public int Left => Same ? Before(InW, OutW, KernelW, StrideX) : 0;

        private static int Before(int from, int to, int kernel, int stride) => Math.Max((to - 1) * stride + kernel - from, 0) / 2;
    }

    /// <summary>
    /// A convolution. The weights are laid out in panels of four vectors of outputs (then single ones), and inside a panel
    /// in the order they are read, so the inner loop only walks forward.
    /// </summary>
    private sealed class ConvLayer : Layer
    {
        private readonly Grid _g;
        private readonly float[] _w, _bias, _from, _to;
        private readonly int _inPitch, _outPitch;

        public ConvLayer(Grid g, float[] w, float[] bias, float[] from, float[] to)
        {
            (_g, _from, _to, _inPitch, _outPitch) = (g, from, to, Pitch(g.InC), Pitch(g.OutC));
            _bias = new float[_outPitch];
            bias.CopyTo(_bias, 0);
            int reads = g.KernelH * g.KernelW * g.InC;
            if (w.Length != reads * g.OutC) throw Bad("a layer's weights do not fit it");
            _w = new float[reads * _outPitch];
            for (int start = 0; start < _outPitch;)
            {
                int width = PanelAt(start);
                for (int r = 0; r < reads; r++)
                    for (int o = 0; o < width && start + o < g.OutC; o++) _w[start * reads + r * width + o] = w[(start + o) * reads + r];
                start += width;
            }
        }

        private int PanelAt(int start) => _outPitch - start >= 4 * V ? 4 * V : V;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override unsafe void Run()
        {
            int reads = _g.KernelH * _g.KernelW * _g.InC, top = _g.Top, left = _g.Left, inC = _g.InC, kw = _g.KernelW;
            fixed (float* from = _from, to = _to, w = _w, bias = _bias)
            {
                for (int y = 0; y < _g.OutH; y++)
                {
                    int y0 = y * _g.StrideY - top, kyFrom = Math.Max(0, -y0), kyTo = Math.Min(_g.KernelH, _g.InH - y0);
                    for (int x = 0; x < _g.OutW; x++)
                    {
                        int x0 = x * _g.StrideX - left, kxFrom = Math.Max(0, -x0), kxTo = Math.Min(kw, _g.InW - x0);
                        float* dst = to + (y * _g.OutW + x) * _outPitch;
                        for (int start = 0; start < _outPitch;)
                        {
                            float* panel = w + start * reads;
                            if (_outPitch - start >= 4 * V)
                            {
                                Vector<float> a = Vector.Load(bias + start), b = Vector.Load(bias + start + V), c = Vector.Load(bias + start + 2 * V), d = Vector.Load(bias + start + 3 * V);
                                for (int ky = kyFrom; ky < kyTo; ky++)
                                    for (int kx = kxFrom; kx < kxTo; kx++)
                                    {
                                        float* src = from + ((y0 + ky) * _g.InW + x0 + kx) * _inPitch;
                                        float* p = panel + (ky * kw + kx) * inC * 4 * V;
                                        for (int i = 0; i < inC; i++, p += 4 * V)
                                        {
                                            var s = new Vector<float>(src[i]);
                                            a = Vector.MultiplyAddEstimate(s, Vector.Load(p), a);
                                            b = Vector.MultiplyAddEstimate(s, Vector.Load(p + V), b);
                                            c = Vector.MultiplyAddEstimate(s, Vector.Load(p + 2 * V), c);
                                            d = Vector.MultiplyAddEstimate(s, Vector.Load(p + 3 * V), d);
                                        }
                                    }
                                Vector.Store(a, dst + start); Vector.Store(b, dst + start + V); Vector.Store(c, dst + start + 2 * V); Vector.Store(d, dst + start + 3 * V);
                                start += 4 * V;
                            }
                            else
                            {
                                Vector<float> a = Vector.Load(bias + start);
                                for (int ky = kyFrom; ky < kyTo; ky++)
                                    for (int kx = kxFrom; kx < kxTo; kx++)
                                    {
                                        float* src = from + ((y0 + ky) * _g.InW + x0 + kx) * _inPitch;
                                        float* p = panel + (ky * kw + kx) * inC * V;
                                        for (int i = 0; i < inC; i++, p += V) a = Vector.MultiplyAddEstimate(new Vector<float>(src[i]), Vector.Load(p), a);
                                    }
                                Vector.Store(a, dst + start);
                                start += V;
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>A convolution where each channel only sees itself.</summary>
    private sealed class DepthwiseLayer : Layer
    {
        private readonly Grid _g;
        private readonly float[] _w, _bias, _from, _to;
        private readonly int _pitch;

        public DepthwiseLayer(Grid g, float[] w, float[] bias, float[] from, float[] to)
        {
            (_g, _from, _to, _pitch) = (g, from, to, Pitch(g.InC));
            int cells = g.KernelH * g.KernelW;
            if (w.Length != cells * g.InC) throw Bad("a layer's weights do not fit it");
            _bias = new float[_pitch];
            bias.CopyTo(_bias, 0);
            _w = new float[cells * _pitch];
            for (int k = 0; k < cells; k++) Array.Copy(w, k * g.InC, _w, k * _pitch, g.InC);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override unsafe void Run()
        {
            int top = _g.Top, left = _g.Left, pitch = _pitch, kw = _g.KernelW, row = _g.InW * pitch;
            fixed (float* from = _from, to = _to, w = _w, bias = _bias)
            {
                for (int y = 0; y < _g.OutH; y++)
                {
                    int y0 = y * _g.StrideY - top, kyFrom = Math.Max(0, -y0), kyTo = Math.Min(_g.KernelH, _g.InH - y0);
                    for (int x = 0; x < _g.OutW; x++)
                    {
                        int x0 = x * _g.StrideX - left, kxFrom = Math.Max(0, -x0), kxTo = Math.Min(kw, _g.InW - x0);
                        float* dst = to + (y * _g.OutW + x) * pitch;
                        for (int c = 0; c < pitch; c += V)
                        {
                            Vector<float> a = Vector.Load(bias + c);
                            for (int ky = kyFrom; ky < kyTo; ky++)
                                for (int kx = kxFrom; kx < kxTo; kx++)
                                    a = Vector.MultiplyAddEstimate(Vector.Load(from + (y0 + ky) * row + (x0 + kx) * pitch + c), Vector.Load(w + (ky * kw + kx) * pitch + c), a);
                            Vector.Store(a, dst + c);
                        }
                    }
                }
            }
        }
    }

    private sealed class ReluLayer(float[] at, int size) : Layer
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override unsafe void Run()
        {
            fixed (float* p = at) for (int i = 0; i < size; i += V) Vector.Store(Vector.Max(Vector.Load(p + i), Vector<float>.Zero), p + i);
        }
    }

    private sealed class AddLayer(float[] a, float[] b, float[] to, int size) : Layer
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override unsafe void Run()
        {
            fixed (float* p = a, q = b, t = to) for (int i = 0; i < size; i += V) Vector.Store(Vector.Load(p + i) + Vector.Load(q + i), t + i);
        }
    }

    private sealed class ChannelPadLayer(float[] from, int inC, float[] to, int outC, int pixels) : Layer
    {
        private readonly int _in = Pitch(inC), _out = Pitch(outC);

        public override void Run()
        {
            for (int i = 0; i < pixels; i++)
            {
                Span<float> dst = to.AsSpan(i * _out, _out);
                from.AsSpan(i * _in, inC).CopyTo(dst);
                dst[inC..].Clear();
            }
        }
    }

    private sealed class MaxPoolLayer(float[] from, int inW, float[] to, int outH, int outW, int pitch) : Layer
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override unsafe void Run()
        {
            fixed (float* f = from, t = to)
                for (int y = 0; y < outH; y++)
                    for (int x = 0; x < outW; x++)
                    {
                        float* p = f + (2 * y * inW + 2 * x) * pitch, q = p + inW * pitch, dst = t + (y * outW + x) * pitch;
                        for (int c = 0; c < pitch; c += V)
                            Vector.Store(Vector.Max(Vector.Max(Vector.Load(p + c), Vector.Load(p + pitch + c)), Vector.Max(Vector.Load(q + c), Vector.Load(q + pitch + c))), dst + c);
                    }
        }
    }

    /// <summary>Drops the padding between pixels.</summary>
    private sealed class PackLayer(float[] from, int channels, float[] to, int pixels) : Layer
    {
        private readonly int _pitch = Pitch(channels);

        public override void Run() { for (int i = 0; i < pixels; i++) from.AsSpan(i * _pitch, channels).CopyTo(to.AsSpan(i * channels)); }
    }

    private sealed class JoinLayer(float[] a, int first, float[] b, int second, float[] to) : Layer
    {
        public override void Run() { a.AsSpan(0, first).CopyTo(to); b.AsSpan(0, second).CopyTo(to.AsSpan(first)); }
    }
}
