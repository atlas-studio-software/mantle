// WallColours.cs - a video's colours (saturation, hue, brightness, contrast; lane n-wall-player), done by the graphics card.
//
// One Direct2D colour matrix (Core WallDraw.Matrix) over what is under it, the video. Windows' composition takes an effect as a
// description object (IGraphicsEffectD2D1Interop) that normally comes from the Win2D package. This is that one object by hand:
// a table of function pointers, no package, no reflection, so it builds native AOT. Used only for a wallpaper that has a
// colour change; without one nothing of this exists.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.Core.Features.Wallpapers;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics.Effects;
using WinRT;

namespace Mantle.App.Features.Wallpapers;

/// <summary>The colour layer over a video: put on an element that covers it. Dispose takes it off.</summary>
internal sealed partial class WallColours : IDisposable
{
    readonly UIElement _on;
    readonly SpriteVisual _sprite;
    CompositionBrush? _brush;

    /// Throws when Windows will not have the effect; the video then plays without colours.
    public WallColours(UIElement on, WallpaperLook look)
    {
        _on = on;
        var c = ElementCompositionPreview.GetElementVisual(on).Compositor;
        _sprite = c.CreateSpriteVisual();
        _sprite.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        try { Set(look); } catch { _sprite.Dispose(); throw; }
        ElementCompositionPreview.SetElementChildVisual(on, _sprite);
    }

    public void Set(WallpaperLook look)
    {
        var c = _sprite.Compositor;
        var brush = ColourEffect.Brush(c, WallDraw.Matrix(look));
        brush.SetSourceParameter("under", c.CreateBackdropBrush());
        _sprite.Brush = brush;
        _brush?.Dispose();
        _brush = brush;
    }

    public void Dispose()
    {
        ElementCompositionPreview.SetElementChildVisual(_on, null);
        _sprite.Brush = null;
        _brush?.Dispose();
        _brush = null;
        _sprite.Dispose();
    }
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
