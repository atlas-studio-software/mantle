using System;
using System.Runtime.InteropServices;
using System.Text;
using Mantle.Core.Features.Unfold;

namespace Mantle.App.Features.Unfold;

/// <summary>
/// The unfold on the graphics card, by hand over Direct3D 11 (no package). Once per picture: the picture goes up and is
/// blurred into the twelve steps of <see cref="UnfoldBlur"/>. Each frame: one shader over the whole display takes the
/// numbers of <see cref="UnfoldMotion"/> and mixes, for every pixel, the three steps nearest to its own blur. That is the
/// one smooth ramp from the hinge; a grain of less than one step of colour keeps it free of bands, and pixels nothing
/// was done to stay exactly the screen's.
/// <para>No WinUI in here, so the unit stage draws with it off screen. With <c>software</c> the processor draws the same
/// thing, at half the size above <see cref="SoftPixels"/>. Used by one thread at a time; everything goes with Dispose.</para>
/// </summary>
internal sealed unsafe partial class UnfoldGpu : IUnfoldCanvas
{
    public const string NoDevice = "the graphics card did not offer the drawing the full unfold needs, so the simpler unfold plays",
        NoBuild = "the graphics card could not build the full unfold, so the simpler unfold plays",
        NoDraw = "the graphics card could not draw the full unfold, so the simpler unfold plays",
        NoPicture = "the graphics card could not take the picture, so the simpler unfold played",
        Resetting = "the graphics card was resetting (it does after a wake from sleep), so the simpler unfold played";
    public const int SoftPixels = 2_400_000;

    const string Hlsl = """
        Texture2D Pic : register(t0);
        Texture2D First : register(t1);
        Texture2D Rest : register(t2);
        SamplerState S : register(s0);

        cbuffer Frame : register(b0)
        {
            float4 Size;    // width, height, half the width, the cover's blur
            float4 Leaf;    // visible width, blur at the free edge, how much of the dimming, light
            float4 Fold;    // 1 = the cover, its fold, the stage, its dimming; the leaf: 0, its last light, the stage, its fade
            float4 Grid;    // one pixel of the shared texture, the leaf's darkest, its gain
            float4 Place[13];
        };

        float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }

        float Grain(float2 p) { return frac(52.9829189 * frac(dot(p, float2(.06711056, .00583715)))) - .5; }

        float3 Step(int k, float2 uv)
        {
            if (k == 0) return Pic.SampleLevel(S, uv, 0).rgb;
            if (k == 1) return First.SampleLevel(S, uv, 0).rgb;
            float4 a = Place[k];
            return Rest.SampleLevel(S, clamp(a.xy + uv * a.zw, a.xy + Grid.xy * .5, a.xy + a.zw - Grid.xy * .5), 0).rgb;
        }

        float3 Soft(float r, float2 p)
        {
            if (r < .001) return Pic.Load(int3(p, 0)).rgb;
            float2 uv = p / Size.xy;
            float u = clamp(2 * log2(1 + r * .5) - .5, -.5, 12);
            int i = (int)floor(u + .5);
            float t = u - i, a = .5 * (.5 - t) * (.5 - t), b = .75 - t * t;
            return Step(max(i - 1, 0), uv) * a + Step(i, uv) * b + Step(min(i + 1, 12), uv) * (1 - a - b);
        }

        float4 Draw(float4 at : SV_Position) : SV_Target
        {
            float r = 0, dim = 0, lit = 1, stage = Fold.z;
            [branch] if (Fold.x > .5)
            {
                float d = min(1, abs(at.x - Size.z) / Size.z);
                float x = saturate(Fold.y * lerp(d * d * d, 1, Fold.y)), g = x * (2 - x);
                r = Size.w * g;
                dim = Fold.w * g;
            }
            else
            {
                float from = Size.z - at.x;
                lit = Leaf.w;
                if (from > 0)
                {
                    float far = min(from / max(Leaf.x, 1), 4), d = min(far, 1), q = 1 - d, q2 = q * q, e = pow(far, 11);
                    float s = saturate((Fold.y - from) / Fold.w);
                    lit *= s * s * (3 - 2 * s);
                    r = Leaf.y * d * (1.5 - .5 * d);
                    dim = Grid.z * Leaf.z * Grid.w * (.203 * (1 - q2 * q2 * q) + .797 * 1.5 * e / (.5 + e));
                }
            }
            float3 c = 0;
            [branch] if (lit > 0) c = Soft(r, at.xy) * ((1 - dim) * lit * stage);
            if (r + dim + (1 - lit) + (1 - stage) > .0001) c += Grain(at.xy) * (.98 / 255);
            return float4(clamp(c, 0, stage), stage);
        }

        cbuffer Once : register(b1)
        {
            float4 To;      // place and size of what is drawn, pixels
            float4 Src;     // place and size of what is read, 0 to 1
            float4 Edge;    // the outermost pixel centres of that
            float4 Along;   // one pixel along the pass; how many samples to each side
            float4 Weight[4];
        };

        float4 Blur(float4 at : SV_Position) : SV_Target
        {
            float2 uv = Src.xy + (at.xy - To.xy) / To.zw * Src.zw;
            float3 c = Pic.SampleLevel(S, clamp(uv, Edge.xy, Edge.zw), 0).rgb * Weight[0].x;
            int n = (int)Along.z;
            [loop] for (int i = 1; i <= n; i++)
            {
                float2 o = Along.xy * i;
                c += (Pic.SampleLevel(S, clamp(uv + o, Edge.xy, Edge.zw), 0).rgb + Pic.SampleLevel(S, clamp(uv - o, Edge.xy, Edge.zw), 0).rgb) * Weight[i / 4][i % 4];
            }
            return float4(c + Grain(at.xy) * (.98 / 1023), 1);
        }
        """;

    /* ---- the shaders, built once ---- */

    sealed record Built(byte[] Whole, byte[] Draw, byte[] Blur);
    static readonly Lazy<Built> s_built = new(() => new Built(Compile("Whole", "vs_4_0"), Compile("Draw", "ps_4_0"), Compile("Blur", "ps_4_0")));

    /// <summary>Off the UI thread, once at the start: the first unlock then finds the shaders built and the card's driver warm.</summary>
    /// <returns>Null, or why the full unfold cannot be drawn.</returns>
    public static string? WarmUp()
    {
        try
        {
            using var gpu = new UnfoldGpu(software: false, offscreen: true);
            using var small = new ScreenPicture(64, 36, new byte[64 * 36 * 4]);
            gpu.Prepare(small, 1);
            gpu.Draw(UnfoldMotion.Opening(.3));
            gpu.Finish();
            return null;
        }
        catch (Exception e) { return UnfoldCanvasException.ForLog(e); }
    }

    static byte[] Compile(string entry, string profile)
    {
        byte[] src = Encoding.ASCII.GetBytes(Hlsl);
        nint code = 0, said = 0;
        try
        {
            int hr = D3DCompile(src, (nuint)src.Length, null, 0, 0, entry, profile, 1 << 15, 0, out code, out said);
            if (hr < 0) throw new UnfoldCanvasException(NoBuild, said != 0 ? Said(Encoding.ASCII.GetString(Blob(said))) : Words(hr));
            return Blob(code).ToArray();
        }
        catch (DllNotFoundException e) { throw new UnfoldCanvasException(NoBuild, Mantle.Core.Platform.PlatformWords.Kind(e)); }
        finally { Free(ref code); Free(ref said); }
    }

    /// The compiler puts a folder of this PC in front of the line it names.
    static string Said(string errors) => errors[Math.Max(0, errors.IndexOf('('))..].TrimEnd('\0', '\n');

    static ReadOnlySpan<byte> Blob(nint blob) =>
        new((void*)((delegate* unmanaged[Stdcall]<nint, nint>)V(blob)[3])(blob), (int)((delegate* unmanaged[Stdcall]<nint, nuint>)V(blob)[4])(blob));

    /* ---- the card ---- */

    readonly bool _offscreen;
    readonly bool _software;   // the processor draws, asked for or not
    bool _fine;                // Windows' timer was asked to tick every ms
    nint _dev, _ctx, _vs, _draw, _blur, _linear, _frameCb, _passCb;
    nint _pic, _picView, _first, _firstView, _firstTo, _rest, _restView, _restTo;
    nint _chain, _out, _outTo, _turn;
    int _w, _h;
    double _scale = 1, _fitX = 1, _fitY = 1;
    (System.Collections.Generic.IReadOnlyList<UnfoldLevel> Levels, int Width, int Height) _plan;

    /// <param name="software">The processor draws (Windows' own software Direct3D).</param>
    /// <param name="offscreen">No swap chain: the frames are only read back (tests, warm-up).</param>
    /// <param name="shownWidth">The size the window shows it at, in its own units; 0 = the picture's.</param>
    public UnfoldGpu(bool software, bool offscreen, double shownWidth = 0, double shownHeight = 0)
    {
        _software = software; _offscreen = offscreen; _fitX = shownWidth; _fitY = shownHeight;
        try
        {
            var built = s_built.Value;
            uint* want = stackalloc uint[] { 0xb000, 0xa100, 0xa000 };
            nint dev = 0, ctx = 0;
            int hr = D3D11CreateDevice(0, software ? 5 : 1, 0, 0x20, want, 3, 7, &dev, null, &ctx);
            if (hr < 0) throw new UnfoldCanvasException(NoDevice, Words(hr));
            (_dev, _ctx) = (dev, ctx);
            _software |= NoCard();
            // The processor's drawing sleeps between its frames until Windows' timer ticks: every 16 ms, however short a frame
            // took. For as long as it draws the tick is 1 ms; Windows takes that back by itself when the process ends.
            _fine = _software && timeBeginPeriod(1) == 0;
            _vs = Shader(12, built.Whole); _draw = Shader(15, built.Draw); _blur = Shader(15, built.Blur);
            var s = new SamplerDesc { Filter = 0x14, U = 3, V = 3, W = 3, Compare = 1, MaxLod = float.MaxValue };
            nint made = 0;
            Must(((delegate* unmanaged[Stdcall]<nint, SamplerDesc*, nint*, int>)V(_dev)[23])(_dev, &s, &made), NoBuild);
            _linear = made;
            _frameCb = Constants(sizeof(FrameData)); _passCb = Constants(sizeof(PassData));
        }
        catch { Dispose(); throw; }
    }

    /// A PC without a graphics driver offers Windows' own drawing by the processor as its card.
    bool NoCard()
    {
        nint dxgi = 0, adapter = 0;
        try
        {
            byte* d = stackalloc byte[304];   // DXGI_ADAPTER_DESC: a name of 128 characters, then who made it and which one
            if (Query(_dev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c", &dxgi) < 0 || ((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(dxgi)[7])(dxgi, &adapter) < 0
                || ((delegate* unmanaged[Stdcall]<nint, byte*, int>)V(adapter)[8])(adapter, d) < 0) return false;
            return *(uint*)(d + 256) == 0x1414 && *(uint*)(d + 260) == 0x8c;
        }
        finally { Free(ref adapter); Free(ref dxgi); }
    }

    nint Shader(int slot, byte[] code)
    {
        nint made = 0;
        fixed (byte* p = code) Must(((delegate* unmanaged[Stdcall]<nint, byte*, nuint, nint, nint*, int>)V(_dev)[slot])(_dev, p, (nuint)code.Length, 0, &made), NoBuild);
        return made;
    }

    nint Constants(int bytes)
    {
        uint* d = stackalloc uint[] { (uint)bytes, 2, 4, 0x10000, 0, 0 };
        nint made = 0;
        Must(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)V(_dev)[3])(_dev, d, 0, &made), NoBuild);
        return made;
    }

    nint Texture(int w, int h, uint format, uint usage, uint bind, uint cpu = 0, byte* pixels = null)
    {
        uint* d = stackalloc uint[] { (uint)w, (uint)h, 1, 1, format, 1, 0, usage, bind, cpu, 0 };
        var data = new SubData { Mem = pixels, Pitch = (uint)w * 4 };
        nint made = 0;
        Must(((delegate* unmanaged[Stdcall]<nint, uint*, SubData*, nint*, int>)V(_dev)[5])(_dev, d, pixels == null ? null : &data, &made), NoPicture);
        return made;
    }

    nint View(nint texture, bool target)
    {
        nint made = 0;
        Must(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)V(_dev)[target ? 9 : 7])(_dev, texture, 0, &made), NoPicture);
        return made;
    }

    /* ---- once per picture ---- */

    public nint Prepare(ScreenPicture picture, double scale)
    {
        const uint Bgra = 87, Deep = 24, Read = 8, Target = 0x20;
        (_w, _h, _scale) = (picture.Width, picture.Height, scale);
        if (_fitX <= 0) (_fitX, _fitY) = (_w, _h);
        byte[] pixels = picture.Bgra;
        bool half = _software && (long)_w * _h > SoftPixels;
        if (half) { pixels = Half(pixels, _w, _h); _w /= 2; _h /= 2; _scale /= 2; }
        fixed (byte* p = pixels) _pic = Texture(_w, _h, Bgra, 1, Read, 0, p);
        if (half) Array.Clear(pixels);
        _picView = View(_pic, false);

        _plan = UnfoldBlur.Plan(_w, _h);
        _first = Texture(_w, _h, Deep, 0, Read | Target); _firstView = View(_first, false); _firstTo = View(_first, true);
        _rest = Texture(_plan.Width, _plan.Height, Deep, 0, Read | Target); _restView = View(_rest, false); _restTo = View(_rest, true);
        nint tmp = Texture(_w, _h, Deep, 0, Read | Target), tmpView = 0, tmpTo = 0;
        try
        {
            tmpView = View(tmp, false); tmpTo = View(tmp, true);
            Bind(_blur);
            // (view, whole size, place and size) of what the next pass reads
            (nint View, int W, int H, int X, int Y, int Cw, int Ch) src = (_picView, _w, _h, 0, 0, _w, _h);
            foreach (var l in _plan.Levels)
            {
                float[] weights = UnfoldBlur.Weights(l);
                Pass(src, tmpTo, 0, 0, l.Width, src.Ch, weights, across: true);
                Pass((tmpView, _w, _h, 0, 0, l.Width, src.Ch), l.Index == 1 ? _firstTo : _restTo, l.X, l.Y, l.Width, l.Height, weights, across: false);
                src = l.Index == 1 ? (_firstView, _w, _h, 0, 0, l.Width, l.Height) : (_restView, _plan.Width, _plan.Height, l.X, l.Y, l.Width, l.Height);
            }
            Views(0, 0, 0);
        }
        finally { Free(ref tmpTo); Free(ref tmpView); Free(ref tmp); }

        if (_offscreen) _out = Texture(_w, _h, Bgra, 0, Target);
        else MakeChain();
        _outTo = View(_out, true);
        Check();
        if (_software) CostMs = Cost();
        return _chain;
    }

    /// Stays 0 for the card: it takes a ms or so once it is awake, and a try before that says far more.
    public double CostMs { get; private set; }

    /// What the processor needs for one frame, tried where nobody sees it: the first draw also builds its code.
    double Cost()
    {
        var full = UnfoldMotion.Opening(.4);
        Paint(full); Finish();
        long from = System.Diagnostics.Stopwatch.GetTimestamp();
        Paint(full); Finish();
        return System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds;
    }

    static byte[] Half(byte[] p, int w, int h)
    {
        int hw = w / 2, hh = h / 2;
        var o = new byte[hw * hh * 4];
        System.Threading.Tasks.Parallel.For(0, hh, y =>
        {
            int a = y * 2 * w * 4, b = a + w * 4, to = y * hw * 4;
            for (int x = 0; x < hw; x++, a += 8, b += 8)
                for (int c = 0; c < 4; c++) o[to++] = (byte)((p[a + c] + p[a + 4 + c] + p[b + c] + p[b + 4 + c] + 2) >> 2);
        });
        return o;
    }

    void Pass((nint View, int W, int H, int X, int Y, int Cw, int Ch) src, nint to, int x, int y, int w, int h, float[] weights, bool across)
    {
        Views(0, 0, 0);
        Target(to, x, y, w, h);
        Views(src.View, 0, 0);
        float px = 1f / src.W, py = 1f / src.H;
        PassData d = default;
        Set4(d.To, x, y, w, h);
        Set4(d.Src, src.X * px, src.Y * py, src.Cw * px, src.Ch * py);
        Set4(d.Edge, (src.X + .5f) * px, (src.Y + .5f) * py, (src.X + src.Cw - .5f) * px, (src.Y + src.Ch - .5f) * py);
        Set4(d.Along, across ? px : 0, across ? 0 : py, weights.Length - 1, 0);
        for (int i = 0; i < weights.Length; i++) d.Weight[i] = weights[i];
        Fill(_passCb, &d, sizeof(PassData));
        Draw3();
    }

    /* ---- one frame ---- */

    public void Draw(UnfoldFrame f, int refreshes = 1)
    {
        Paint(f);
        if (_chain != 0) Must(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)V(_chain)[8])(_chain, (uint)refreshes, 0), NoDraw);
        else Check();
    }

    void Paint(UnfoldFrame f)
    {
        FrameData d = default;
        Set4(d.Size, _w, _h, _w / 2f, (float)UnfoldMotion.CoverBlur(_scale));
        var (wide, reach, soft) = UnfoldMotion.LeafEdge(f, _w);
        Set4(d.Leaf, (float)wide, (float)(UnfoldMotion.EdgeBlur(_w) * f.Strength), (float)f.Shade, (float)f.Light);
        Set4(d.Fold, f.Cover ? 1 : 0, (float)(f.Cover ? f.Fold : reach), (float)f.Stage, (float)(f.Cover ? UnfoldTokens.DarkBlur : soft));
        Set4(d.Grid, 1f / _plan.Width, 1f / _plan.Height, (float)UnfoldTokens.Dark, (float)UnfoldTokens.EdgeDark);
        foreach (var l in _plan.Levels)
            Set4(d.Place + l.Index * 4, (float)l.X / _plan.Width, (float)l.Y / _plan.Height, (float)l.Width / _plan.Width, (float)l.Height / _plan.Height);
        Bind(_draw);
        Target(_outTo, 0, 0, _w, _h);   // showing a frame takes the target away: set again each time
        Views(_picView, _firstView, _restView);
        Fill(_frameCb, &d, sizeof(FrameData));
        Draw3();
    }

    public bool WaitTurn(int ms) => _turn == 0 || WaitForSingleObject(_turn, (uint)ms) == 0;

    void Bind(nint pixelShader)
    {
        nint* v = V(_ctx);
        ((delegate* unmanaged[Stdcall]<nint, int, void>)v[24])(_ctx, 4);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)v[11])(_ctx, _vs, 0, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)v[9])(_ctx, pixelShader, 0, 0);
        nint* cbs = stackalloc nint[] { _frameCb, _passCb };
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)v[16])(_ctx, 0, 2, cbs);
        nint s = _linear;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)v[10])(_ctx, 0, 1, &s);
    }

    void Target(nint view, int x, int y, int w, int h)
    {
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)V(_ctx)[33])(_ctx, 1, &view, 0);
        float* p = stackalloc float[] { x, y, w, h, 0, 1 };
        ((delegate* unmanaged[Stdcall]<nint, uint, float*, void>)V(_ctx)[44])(_ctx, 1, p);
    }

    void Views(nint a, nint b, nint c)
    {
        nint* v = stackalloc nint[] { a, b, c };
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)V(_ctx)[8])(_ctx, 0, 3, v);
    }

    void Fill(nint buffer, void* data, int bytes)
    {
        Mapped m;
        Must(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, Mapped*, int>)V(_ctx)[14])(_ctx, buffer, 0, 4, 0, &m), NoDraw);
        Buffer.MemoryCopy(data, m.Mem, bytes, bytes);
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)V(_ctx)[15])(_ctx, buffer, 0);
    }

    void Draw3() => ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)V(_ctx)[13])(_ctx, 3, 0);

    /* ---- to the window ---- */

    void MakeChain()
    {
        nint dxgi = 0, adapter = 0, factory = 0, one = 0, chain = 0;
        try
        {
            Must(Query(_dev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c", &dxgi), NoDevice);
            Must(((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(dxgi)[7])(dxgi, &adapter), NoDevice);
            Guid f2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0"), tex = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Must(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)V(adapter)[6])(adapter, &f2, &factory), NoDevice);
            // see-through where the stage is, three buffers, one after the other, with a signal for the next frame's turn
            uint* d = stackalloc uint[] { (uint)_w, (uint)_h, 87, 0, 1, 0, 0x20, 3, 0, 3, 1, 64 };
            Must(((delegate* unmanaged[Stdcall]<nint, nint, uint*, nint, nint*, int>)V(factory)[24])(factory, _dev, d, 0, &one), NoDevice);
            Must(Query(one, "a8be2ac4-199f-4946-b331-79599fb98de7", &chain), NoDevice);
            _chain = chain; chain = 0;
            Must(((delegate* unmanaged[Stdcall]<nint, uint, int>)V(_chain)[31])(_chain, 2), NoDevice);
            _turn = ((delegate* unmanaged[Stdcall]<nint, nint>)V(_chain)[33])(_chain);
            // one pixel of the picture is one of the display, whatever the display's scale
            float* m = stackalloc float[] { (float)(_fitX / _w), 0, 0, (float)(_fitY / _h), 0, 0 };
            Must(((delegate* unmanaged[Stdcall]<nint, float*, int>)V(_chain)[34])(_chain, m), NoDevice);
            nint buffer = 0;
            Must(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)V(_chain)[9])(_chain, 0, &tex, &buffer), NoDevice);
            _out = buffer;
        }
        finally { Free(ref chain); Free(ref one); Free(ref factory); Free(ref adapter); Free(ref dxgi); }
    }

    /* ---- off screen ---- */

    /// Waits until the card has drawn everything it was given.
    public void Finish()
    {
        uint* q = stackalloc uint[] { 0, 0 };
        nint query = 0;
        Must(((delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)V(_dev)[24])(_dev, q, &query), NoDraw);
        try
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, void>)V(_ctx)[28])(_ctx, query);
            // sent off once, here; the asking below sends nothing
            ((delegate* unmanaged[Stdcall]<nint, void>)V(_ctx)[111])(_ctx);
            int done = 0, hr;
            long until = Environment.TickCount64 + 5000;
            while ((hr = ((delegate* unmanaged[Stdcall]<nint, nint, int*, uint, uint, int>)V(_ctx)[29])(_ctx, query, &done, 4, 1)) == 1)
            {
                if (Environment.TickCount64 > until) throw new UnfoldCanvasException(NoDraw, "it did not finish in 5 s");
                System.Threading.Thread.SpinWait(100);
            }
            Must(hr, NoDraw);
        }
        finally { Free(ref query); }
    }

    /// The frame drawn last, top-down BGRA (premultiplied). Off screen only.
    public byte[] Pixels()
    {
        if (!_offscreen) throw new InvalidOperationException("a frame of the real screen is never read back");
        nint copy = Texture(_w, _h, 87, 3, 0, 0x20000);
        try
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)V(_ctx)[47])(_ctx, copy, _out);
            Mapped m;
            Must(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, Mapped*, int>)V(_ctx)[14])(_ctx, copy, 0, 1, 0, &m), NoDraw);
            var all = new byte[_w * _h * 4];
            for (int y = 0; y < _h; y++) new ReadOnlySpan<byte>((byte*)m.Mem + (long)y * m.Pitch, _w * 4).CopyTo(all.AsSpan(y * _w * 4));
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)V(_ctx)[15])(_ctx, copy, 0);
            return all;
        }
        finally { Free(ref copy); }
    }

    /* ---- what can go wrong, and the end ---- */

    void Check() => Must(((delegate* unmanaged[Stdcall]<nint, int>)V(_dev)[39])(_dev), Resetting);

    void Must(int hr, string why)
    {
        if (hr >= 0) return;
        const int Removed = unchecked((int)0x887A0005), Hung = unchecked((int)0x887A0006), Reset = unchecked((int)0x887A0007);
        throw new UnfoldCanvasException(hr is Removed or Hung or Reset ? Resetting : why, Words(hr));
    }

    static string Words(int hr) => Marshal.GetExceptionForHR(hr)?.Message.Trim() ?? "no reason given";

    public void Dispose()
    {
        if (_ctx != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, void>)V(_ctx)[110])(_ctx);
            // the memory is given back now, not when the card next has something to draw
            Free(ref _outTo); Free(ref _out); Free(ref _chain);
            Free(ref _restTo); Free(ref _restView); Free(ref _rest); Free(ref _firstTo); Free(ref _firstView); Free(ref _first); Free(ref _picView); Free(ref _pic);
            ((delegate* unmanaged[Stdcall]<nint, void>)V(_ctx)[111])(_ctx);
        }
        if (_turn != 0) { CloseHandle(_turn); _turn = 0; }
        Free(ref _frameCb); Free(ref _passCb); Free(ref _linear); Free(ref _blur); Free(ref _draw); Free(ref _vs);
        Free(ref _ctx); Free(ref _dev);
        if (_fine) { _fine = false; timeEndPeriod(1); }
    }

    static nint* V(nint o) => *(nint**)o;
    static void Free(ref nint o) { if (o != 0) Marshal.Release(o); o = 0; }
    static int Query(nint o, string id, nint* to) { Guid g = new(id); return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)V(o)[0])(o, &g, to); }
    static void Set4(float* p, float a, float b, float c, float d) { p[0] = a; p[1] = b; p[2] = c; p[3] = d; }

    struct FrameData { public fixed float Size[4]; public fixed float Leaf[4]; public fixed float Fold[4]; public fixed float Grid[4]; public fixed float Place[52]; }
    struct PassData { public fixed float To[4]; public fixed float Src[4]; public fixed float Edge[4]; public fixed float Along[4]; public fixed float Weight[16]; }
    struct SamplerDesc { public int Filter, U, V, W; public float Bias; public uint Aniso; public int Compare; public fixed float Border[4]; public float MinLod, MaxLod; }
    struct SubData { public byte* Mem; public uint Pitch, Slice; }
    struct Mapped { public void* Mem; public uint Pitch, Depth; }

    [DllImport("d3d11.dll", ExactSpelling = true)] static extern int D3D11CreateDevice(nint adapter, int type, nint module, uint flags, uint* levels, uint count, uint sdk, nint* device, uint* level, nint* context);
    [DllImport("D3DCompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] src, nuint size, string? name, nint defines, nint include, string entry, string target, uint flags, uint effect, out nint code, out nint errors);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(nint h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
}
