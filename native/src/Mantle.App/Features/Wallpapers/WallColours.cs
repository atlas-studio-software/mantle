// WallColours.cs - a video's colours (saturation, hue, brightness, contrast; lane n-wall-player), done by the graphics card.
//
// One Direct2D colour matrix (Core WallDraw.Matrix) over the video's frames. Windows draws a playing video outside its composition,
// so nothing laid over it can see its colours (Microsoft, "Visual layer", External content: such a brush samples transparent black).
// So the player hands its frames over here instead: each is copied, on the graphics card, into a composition surface, and the
// matrix reads that. Windows' composition takes an effect as a description object (IGraphicsEffectD2D1Interop) that normally comes
// from the Win2D package; this is that one object by hand: a table of function pointers, no package, no reflection, so it builds
// native AOT. Used only for a video that has a colour change; without one nothing of this exists.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.Core.Features.Wallpapers;
using Microsoft.Graphics.DirectX;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Effects;
using Windows.Media.Playback;
using WinRT;

namespace Mantle.App.Features.Wallpapers;

/// <summary>A video drawn with changed colours, on an element of the wallpaper's size. While it lives, the player draws nothing
/// itself. UI thread only, but for the player's word that a frame is there.</summary>
internal sealed unsafe partial class WallColours : IDisposable
{
    static readonly Guid CompositorInterop = new("FAB19398-6D19-4D8A-B752-8F096C396069"), SurfaceInterop = new("2D6355C2-AD57-4EAE-92E4-4C3EFF65D578"),
        Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C"), DxgiSurface = new("CAFCB56C-6AC3-4889-BF47-9E23BBD260EC"), Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");

    readonly DispatcherQueue _ui;
    readonly MediaPlayer _player;
    readonly FrameworkElement _on;
    readonly SpriteVisual _sprite;
    readonly Action _first;
    readonly Action<Exception> _broke;
    WallpaperLook _look;
    nint _dev, _ctx, _texture, _into;       // the device, its context, the frame's own texture, the surface's way in
    CompositionGraphicsDevice? _graphics;
    CompositionDrawingSurface? _surface;
    IDirect3DSurface? _frame;               // _texture, as the player wants it
    CompositionSurfaceBrush? _under;
    CompositionBrush? _brush;
    int _w, _h, _posted;
    bool _off;

    /// A frame has been drawn, so there is something to see.
    public bool Shown { get; private set; }

    /// Throws when Windows will not have it; the video then plays without colours.
    /// <param name="first">the first frame is on the element: the player's own element can go</param>
    /// <param name="broke">a frame could not be drawn: this is to be thrown away</param>
    public WallColours(DispatcherQueue ui, MediaPlayer player, FrameworkElement on, WallpaperLook look, Action first, Action<Exception> broke)
    {
        (_ui, _player, _on, _look, _first, _broke) = (ui, player, on, look, first, broke);
        var c = ElementCompositionPreview.GetElementVisual(on).Compositor;
        _sprite = c.CreateSpriteVisual();
        _sprite.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        try {
            Device(c);
            player.VideoFrameAvailable += Available;
            player.IsVideoFrameServerEnabled = true;
        }
        catch { Dispose(); throw; }
    }

    /// Other colours, or another way to fit the screen. No change at all is a matrix that changes nothing.
    public void Set(WallpaperLook look)
    {
        _look = look;
        if (_surface == null) return;           // the first frame makes the brush
        var c = _sprite.Compositor;
        var under = c.CreateSurfaceBrush(_surface);
        CompositionEffectBrush? brush = null;
        try {
            under.Stretch = look.Fit switch { "none" => CompositionStretch.None, "fill" => CompositionStretch.Fill, "contain" => CompositionStretch.Uniform, _ => CompositionStretch.UniformToFill };
            brush = ColourEffect.Brush(c, WallDraw.Matrix(look));
            brush.SetSourceParameter("under", under);
            _sprite.Brush = brush;
        }
        catch { brush?.Dispose(); under.Dispose(); throw; }
        _brush?.Dispose();
        _under?.Dispose();
        (_brush, _under) = (brush, under);
    }

    // ---- a frame

    /// On a thread of the player's. While one frame waits for the UI thread, the next ones need no word of their own: what is copied is the newest.
    void Available(MediaPlayer sender, object args)
    {
        if (Interlocked.Exchange(ref _posted, 1) != 0) return;
        if (!_ui.PostUi("a frame of the wallpaper's video", Frame)) Volatile.Write(ref _posted, 0);
    }

    void Frame()
    {
        Volatile.Write(ref _posted, 0);
        if (_off) return;
        try {
            if (!Draw() || Shown) return;
            ElementCompositionPreview.SetElementChildVisual(_on, _sprite);
            Shown = true;
        }
        catch (Exception e) { _broke(e); return; }
        _first();
    }

    bool Draw()
    {
        var ses = _player.PlaybackSession;
        var (w, h) = Size((int)ses.NaturalVideoWidth, (int)ses.NaturalVideoHeight);
        if (w < 1 || h < 1) return false;       // not opened yet
        if (_surface == null || w != _w || h != _h) Sized(w, h);
        _player.CopyFrameToVideoSurface(_frame);
        Guid id = Texture2D;
        nint to = 0;
        int* at = stackalloc int[2];
        // 3 = BeginDraw, 4 = EndDraw: the surface may be a part of a larger texture, so it says where it lies in it
        Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int*, int>)V(_into)[3])(_into, 0, &id, &to, at));
        try { ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, nint, void>)V(_ctx)[46])(_ctx, to, 0, (uint)at[0], (uint)at[1], 0, _texture, 0, 0); }   // CopySubresourceRegion
        finally {
            Marshal.Release(to);
            Check(((delegate* unmanaged[Stdcall]<nint, int>)V(_into)[4])(_into));
        }
        return true;
    }

    /// The video's own size, or what covers the element when that is less: a 4K video costs no 4K surface on a smaller screen.
    (int W, int H) Size(int w, int h)
    {
        if (w < 1 || h < 1 || _look.Fit == "none" || _on.XamlRoot is not { } r) return (w, h);
        double k = Math.Max(_on.ActualWidth * r.RasterizationScale / w, _on.ActualHeight * r.RasterizationScale / h);
        return k is > 0 and < 1 ? (Math.Max(1, (int)Math.Round(w * k)), Math.Max(1, (int)Math.Round(h * k))) : (w, h);
    }

    void Sized(int w, int h)
    {
        LetTexture();
        var was = _surface;
        _surface = null;
        try {
            // one level, one layer, BGRA8, one sample, on the card only; for a shader (8) and to be drawn into (0x20)
            uint* desc = stackalloc uint[] { (uint)w, (uint)h, 1, 1, 87, 1, 0, 0, 0x28, 0, 0 };
            nint made = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)V(_dev)[5])(_dev, desc, 0, &made));   // CreateTexture2D
            _texture = made;
            _frame = AsSurface(_texture);
            var surface = _graphics!.CreateDrawingSurface(new Windows.Foundation.Size(w, h), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Ignore);   // a video has no holes
            _surface = surface;
            Check(Marshal.QueryInterface(((IWinRTObject)surface).NativeObject.ThisPtr, in SurfaceInterop, out _into));
            (_w, _h) = (w, h);
            Set(_look);
        }
        finally { was?.Dispose(); }
    }

    void LetTexture()
    {
        _frame?.Dispose();
        _frame = null;
        if (_into != 0) { Marshal.Release(_into); _into = 0; }
        if (_texture != 0) { Marshal.Release(_texture); _texture = 0; }
    }

    // ---- the graphics card

    void Device(Compositor c)
    {
        uint* want = stackalloc uint[] { 0xb000, 0xa100, 0xa000 };
        nint dev = 0, ctx = 0;
        int hr = D3D11CreateDevice(0, 1 /* the graphics card */, 0, 0x20 /* BGRA */, want, 3, 7, &dev, null, &ctx);
        if (hr < 0) hr = D3D11CreateDevice(0, 5 /* Windows' own drawing, without a card */, 0, 0x20, want, 3, 7, &dev, null, &ctx);
        Check(hr);
        (_dev, _ctx) = (dev, ctx);
        // the player and the composition use it from threads of their own
        Check(Marshal.QueryInterface(_ctx, in Multithread, out nint many));
        ((delegate* unmanaged[Stdcall]<nint, int, int>)V(many)[5])(many, 1);   // SetMultithreadProtected
        Marshal.Release(many);
        Check(Marshal.QueryInterface(((IWinRTObject)c).NativeObject.ThisPtr, in CompositorInterop, out nint maker));
        try {
            nint made = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)V(maker)[3])(maker, _dev, &made));   // CreateGraphicsDevice
            try { _graphics = CompositionGraphicsDevice.FromAbi(made); }
            finally { Marshal.Release(made); }
        }
        finally { Marshal.Release(maker); }
    }

    static IDirect3DSurface AsSurface(nint texture)
    {
        Check(Marshal.QueryInterface(texture, in DxgiSurface, out nint dxgi));
        try {
            Check(CreateDirect3D11SurfaceFromDXGISurface(dxgi, out nint made));
            try { return MarshalInterface<IDirect3DSurface>.FromAbi(made); }
            finally { Marshal.Release(made); }
        }
        finally { Marshal.Release(dxgi); }
    }

    /// Takes it off. The player still hands its frames over (IsVideoFrameServerEnabled): who goes on without colours turns that off.
    public void Dispose()
    {
        if (_off) return;
        _off = true;
        _player.VideoFrameAvailable -= Available;
        if (Shown) ElementCompositionPreview.SetElementChildVisual(_on, null);
        _sprite.Brush = null;
        _brush?.Dispose();
        _under?.Dispose();
        _sprite.Dispose();
        LetTexture();
        _surface?.Dispose();
        _graphics?.Dispose();
        if (_ctx != 0) { Marshal.Release(_ctx); _ctx = 0; }
        if (_dev != 0) { Marshal.Release(_dev); _dev = 0; }
    }

    static nint* V(nint o) => *(nint**)o;
    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [DllImport("d3d11.dll", ExactSpelling = true)] static extern int D3D11CreateDevice(nint adapter, int type, nint module, uint flags, uint* levels, uint count, uint sdk, nint* device, uint* level, nint* context);
    [DllImport("d3d11.dll", ExactSpelling = true)] static extern int CreateDirect3D11SurfaceFromDXGISurface(nint surface, out nint made);
}

/// <summary>The effect's description: CLSID_D2D1ColorMatrix with its three properties and one source called "under".</summary>
internal static unsafe class ColourEffect
{
    static readonly Guid Unknown = new("00000000-0000-0000-C000-000000000046"), Inspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90"), Agile = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"),
        Effect = new("CB51C0CE-8FE6-4636-B202-861FAA07D8F3"), Source = new("2D8F9DDC-4339-4EB9-9216-F9DEB75658A2"), Interop = new("2FC57384-A068-44D7-A331-30982FCF7177"),
        ColorMatrix = new("921F03D6-641C-47DF-852D-B4BB6153AE11"), Statics = new("629BDBC8-D932-4FF4-96B9-8D96C5C1E858"), Value = new("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
    const int Ok = 0, NoInterface = unchecked((int)0x80004002), BadArg = unchecked((int)0x80070057), BadPointer = unchecked((int)0x80004003);
    const int Properties = 3;   // the matrix, the alpha mode, clamp

    /// One object: three faces (each a pointer to its table), then its count and what it answers with.
    [StructLayout(LayoutKind.Sequential)]
    struct Obj { public nint* Effect, Source, Interop; public int Refs; public nint P0, P1, P2, Under; }

    static readonly nint* EffectTable = Table(8), SourceTable = Table(6), InteropTable = Table(9);

    static nint* Table(int slots)
    {
        var t = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(ColourEffect), slots * sizeof(nint));
        if (slots == 8) Head(t, 0);
        else if (slots == 6) Head(t, 1);
        if (slots == 8) {
            t[6] = (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetName;
            t[7] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&PutName;
        } else if (slots == 9) {
            t[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query2;
            t[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRef2;
            t[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release2;
            t[3] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, int>)&EffectId;
            t[4] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, uint*, int*, int>)&NamedProperty;
            t[5] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, int>)&PropertyCount;
            t[6] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)&GetProperty;
            t[7] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)&GetSource;
            t[8] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, int>)&SourceCount;
        }
        return t;
    }

    static void Head(nint* t, int face)
    {
        t[0] = face == 0 ? (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query0 : (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query1;
        t[1] = face == 0 ? (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRef0 : (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRef1;
        t[2] = face == 0 ? (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release0 : (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release1;
        t[3] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)&GetIids;
        t[4] = (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&ClassName;
        t[5] = (nint)(delegate* unmanaged[Stdcall]<nint, int*, int>)&TrustLevel;
    }

    /// <summary>A brush that puts <paramref name="matrix"/> (20 numbers) over its source "under".</summary>
    public static CompositionEffectBrush Brush(Compositor c, float[] matrix)
    {
        nint made = Make(matrix, new CompositionEffectSourceParameter("under"));
        try { return c.CreateEffectFactory(MarshalInterface<IGraphicsEffect>.FromAbi(made)).CreateBrush(); }
        finally { Release((Obj*)made); }
    }

    static nint Make(float[] matrix, CompositionEffectSourceParameter under)
    {
        if (matrix.Length != 20) throw new ArgumentException("a colour matrix has 20 numbers");
        var o = (Obj*)NativeMemory.AllocZeroed((nuint)sizeof(Obj));
        o->Effect = EffectTable; o->Source = SourceTable; o->Interop = InteropTable; o->Refs = 1;
        nint statics = 0, name = 0;
        try {
            const string cls = "Windows.Foundation.PropertyValue";
            fixed (char* s = cls) Marshal.ThrowExceptionForHR(WindowsCreateString(s, cls.Length, &name));
            var iid = Statics;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, &iid, &statics));
            nint* f = *(nint**)statics;
            nint v = 0;
            // IPropertyValueStatics: 11 = CreateUInt32, 17 = CreateBoolean, 33 = CreateSingleArray (0-5 are IInspectable's)
            fixed (float* m = matrix) Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint, float*, nint*, int>)f[33])(statics, 20, m, &v));
            o->P0 = AsValue(v); v = 0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)f[11])(statics, 1 /* premultiplied */, &v));
            o->P1 = AsValue(v); v = 0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, byte, nint*, int>)f[17])(statics, 1 /* clamp */, &v));
            o->P2 = AsValue(v);
            o->Under = MarshalInterface<IGraphicsEffectSource>.FromManaged(under);
            return (nint)o;
        }
        catch { Release(o); throw; }
        finally { if (statics != 0) Marshal.Release(statics); if (name != 0) WindowsDeleteString(name); }
    }

    static nint AsValue(nint boxed)
    {
        try { Marshal.ThrowExceptionForHR(Marshal.QueryInterface(boxed, in Value, out nint v)); return v; }
        finally { Marshal.Release(boxed); }
    }

    static int Query(Obj* o, Guid* iid, nint* back)
    {
        if (back == null) return BadPointer;
        if (*iid == Unknown || *iid == Inspectable || *iid == Agile || *iid == Effect) *back = (nint)(&o->Effect);
        else if (*iid == Source) *back = (nint)(&o->Source);
        else if (*iid == Interop) *back = (nint)(&o->Interop);
        else { *back = 0; return NoInterface; }
        AddRef(o);
        return Ok;
    }
    static uint AddRef(Obj* o) => (uint)Interlocked.Increment(ref o->Refs);
    static uint Release(Obj* o)
    {
        int left = Interlocked.Decrement(ref o->Refs);
        if (left != 0) return (uint)left;
        foreach (nint p in stackalloc[] { o->P0, o->P1, o->P2, o->Under }) if (p != 0) Marshal.Release(p);
        NativeMemory.Free(o);
        return 0;
    }
    /// The object from one of its faces.
    static Obj* Of(nint me, int face) => (Obj*)(me - face * sizeof(nint));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static int Query0(nint me, Guid* i, nint* b) => Query(Of(me, 0), i, b);
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static int Query1(nint me, Guid* i, nint* b) => Query(Of(me, 1), i, b);
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static int Query2(nint me, Guid* i, nint* b) => Query(Of(me, 2), i, b);
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static uint AddRef0(nint me) => AddRef(Of(me, 0));
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static uint AddRef1(nint me) => AddRef(Of(me, 1));
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static uint AddRef2(nint me) => AddRef(Of(me, 2));
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static uint Release0(nint me) => Release(Of(me, 0));
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static uint Release1(nint me) => Release(Of(me, 1));
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })] static uint Release2(nint me) => Release(Of(me, 2));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetIids(nint me, uint* n, nint* ids) { if (n == null || ids == null) return BadPointer; *n = 0; *ids = 0; return Ok; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int ClassName(nint me, nint* s) { if (s == null) return BadPointer; *s = 0; return Ok; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int TrustLevel(nint me, int* t) { if (t == null) return BadPointer; *t = 0; return Ok; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetName(nint me, nint* s) { if (s == null) return BadPointer; *s = 0; return Ok; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int PutName(nint me, nint s) => Ok;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int EffectId(nint me, Guid* id) { if (id == null) return BadPointer; *id = ColorMatrix; return Ok; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int NamedProperty(nint me, char* name, uint* index, int* map) => BadArg;   // nothing here is animated
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int PropertyCount(nint me, uint* n) { if (n == null) return BadPointer; *n = Properties; return Ok; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetProperty(nint me, uint i, nint* v)
    {
        if (v == null) return BadPointer;
        var o = Of(me, 2);
        nint p = i switch { 0 => o->P0, 1 => o->P1, 2 => o->P2, _ => 0 };
        *v = p;
        if (p == 0) return BadArg;
        Marshal.AddRef(p);
        return Ok;
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetSource(nint me, uint i, nint* s)
    {
        if (s == null) return BadPointer;
        *s = 0;
        if (i != 0) return BadArg;
        *s = Of(me, 2)->Under;
        Marshal.AddRef(*s);
        return Ok;
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int SourceCount(nint me, uint* n) { if (n == null) return BadPointer; *n = 1; return Ok; }

    [DllImport("combase.dll")] static extern int WindowsCreateString(char* s, int length, nint* made);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(nint s);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint name, Guid* iid, nint* factory);
}
