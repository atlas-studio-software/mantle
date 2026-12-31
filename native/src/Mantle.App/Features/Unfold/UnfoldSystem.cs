using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Mantle.App.Features.Unfold;

/// <summary>What the unfold asks of Windows, all of it read only.</summary>
internal static class UnfoldSystem
{
    /// Is this session locked? Null = Windows did not say.
    public static bool? Locked() => Session().Locked;

    /// The same, and is this session the one at the screen (WTSActive)? Null = Windows did not say.
    public static (bool? Locked, bool? InFront) Session()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, WTSSessionInfoEx, out IntPtr at, out int bytes)) return default;
        try
        {
            // WTSINFOEXW: the level (1), then from byte 8 the session id, its state and its flags.
            if (bytes < 20 || Marshal.ReadInt32(at) != 1) return default;
            return (Marshal.ReadInt32(at, 16) switch { 0 => true, 1 => false, _ => null }, Marshal.ReadInt32(at, 12) == 0);
        }
        finally { WTSFreeMemory(at); }
    }

    /// Milliseconds since the last key or mouse input. Null = Windows did not say.
    public static long? SinceInputMs()
    {
        var i = new LASTINPUTINFO { cbSize = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.dwTime) : null;
    }

    const int WTSSessionInfoEx = 25;
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}

/// <summary>The sidecar's picture as pixels, off the UI and the host thread. It is only ever in memory.</summary>
internal sealed class UnfoldPictures : IPictureReader
{
    public Task<ScreenPicture?> ReadAsync(string dataUrl) => Task.Run(async () =>
    {
        byte[]? file = null;
        try
        {
            file = ScreenCamera.Bytes(dataUrl);
            if (file == null || file.Length == 0) return null;
            using var mem = new InMemoryRandomAccessStream();
            using (var w = new DataWriter(mem.GetOutputStreamAt(0))) { w.WriteBytes(file); await w.StoreAsync(); }
            var dec = await BitmapDecoder.CreateAsync(mem);
            // The screen has no see-through part: its alpha, if the file has one, is not believed.
            var px = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return new ScreenPicture((int)dec.PixelWidth, (int)dec.PixelHeight, px.DetachPixelData());
        }
        catch (Exception) { return null; }   // the feature says "the picture of the screen could not be read"
        finally { if (file != null) Array.Clear(file); }
    });
}
