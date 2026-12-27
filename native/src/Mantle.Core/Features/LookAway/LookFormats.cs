using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.LookAway;

/// <summary>One way a camera can send its pictures.</summary>
public readonly record struct LookFormat(int Width, int Height, double Fps, string Kind);

/// <summary>The choices around a real camera that need no camera to be tested.</summary>
public static class LookFormats
{
    /// <summary>
    /// The cheapest format that is big and fast enough: the fewest pictures' worth of pixels a second, plain ones before
    /// packed ones (a JPEG has to be unpacked). Nothing big enough: the biggest there is. -1 = no format at all.
    /// </summary>
    public static int Best(IReadOnlyList<LookFormat> formats, int width, int height, double fps)
    {
        int best = -1;
        (int, double, double) least = default;
        for (int i = 0; i < formats.Count; i++)
        {
            LookFormat f = formats[i];
            if (f.Width <= 0 || f.Height <= 0 || f.Fps <= 0) continue;
            bool big = f.Width >= width && f.Height >= height;
            double area = (double)f.Width * f.Height;
            // Too small or too slow comes last; then the picture's size; then the pictures a second over what is asked.
            (int, double, double) cost = ((big ? 0 : 2) + (f.Fps >= fps - 0.5 ? 0 : 1), big ? area * Dear(f.Kind) : -area, Math.Abs(f.Fps - fps));
            if (best >= 0 && cost.CompareTo(least) >= 0) continue;
            (best, least) = (i, cost);
        }
        return best;
    }

    private static double Dear(string kind) => kind.ToUpperInvariant() switch { "NV12" or "L8" or "YUY2" or "I420" or "IYUV" => 1, _ => 1.5 };

    /// <summary>What Windows' error means, in words.</summary>
    /// <param name="open">The camera was already sending: then an unknown error means it went away.</param>
    public static string Words(int hresult, bool open = false) => unchecked((uint)hresult) switch
    {
        0x80070005 => LookCameraException.Refused,                              // access denied
        0xC00DABE0 or 0xC00D3E86 or 0x80070002 or 0x80070490 => LookCameraException.None,   // no capture device; not found
        0xC00D3EA2 or 0x8007048F => LookCameraException.Gone,                   // the device was invalidated; not connected
        _ => open ? LookCameraException.Gone : LookCameraException.Busy,
    };
}
