using System;
using System.Runtime.InteropServices;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>Whether this PC's graphics card decodes video, for the "Video decoding" line of the Wallpapers window. Asked once, of
/// Windows: a device that must be able to do video is only made when the driver can. It loads the driver, so never ask on the UI thread.</summary>
public static partial class VideoOnCard
{
    static readonly Lazy<bool?> _answer = new(Ask);

    /// <summary>Null when Windows could not be asked.</summary>
    public static bool? Answer() => _answer.Value;

    static bool? Ask()
    {
        const int Hardware = 1, SdkVersion = 7;
        const uint VideoSupport = 0x800;
        nint device = 0;
        try { return D3D11CreateDevice(0, Hardware, 0, VideoSupport, 0, 0, SdkVersion, out device, 0, 0) >= 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { if (device != 0) Marshal.Release(device); }
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint levels, uint count, uint sdk, out nint device, nint level, nint context);
}
