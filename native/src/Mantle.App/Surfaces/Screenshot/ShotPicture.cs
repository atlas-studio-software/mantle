using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;
using Mantle.Core.Features.Screenshot;
using Microsoft.UI.Xaml.Media.Imaging;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>A frame that is not its screen's. The message is plain words for a person and never names the file.</summary>
internal sealed class ShotFrameException(string why) : Exception(why), ISaid;

/// <summary>
/// One monitor's frozen picture on its way from the sidecar's BMP to the screen: Offset header bytes, then w x h pixels as
/// R G B A, opaque, top row first (sidecar/ScreenShot.cs). Read into unmanaged memory (a 4K frame is 33 MB: on the managed heap
/// it would stay in the large-object heap until a full collection), turned into B G R A eight or four pixels at a time, both off
/// the UI thread. The caller hands it to a WriteableBitmap on the UI thread and frees it.
/// </summary>
internal sealed unsafe partial class ShotPicture : IDisposable
{
    byte* _px;
    public int W { get; }
    public int H { get; }
    public double ReadMs { get; private set; }

    ShotPicture(int w, int h) { W = w; H = h; _px = (byte*)NativeMemory.Alloc((nuint)Bytes); }

    public long Bytes => (long)W * H * 4;

    /// Reads and swizzles one frame. Throws with a reason that never names the file.
    public static Task<ShotPicture> ReadAsync(string path, int offset, int w, int h) => Task.Run(() =>
    {
        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        if (w <= 0 || h <= 0 || w > 32767 || h > 32767) throw new ShotFrameException(ShotScreens.FileProblem(0, offset, w, h)!);
        var pic = new ShotPicture(w, h);
        try
        {
            using var f = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            if (ShotScreens.FileProblem(RandomAccess.GetLength(f), offset, w, h) is { } why) throw new ShotFrameException(why);
            for (long done = 0; done < pic.Bytes;)
            {
                int want = (int)Math.Min(pic.Bytes - done, 1 << 22);
                int got = RandomAccess.Read(f, new Span<byte>(pic._px + done, want), offset + done);
                if (got <= 0) throw new ShotFrameException("the picture file is not complete");
                done += got;
            }
            Swizzle(new Span<uint>(pic._px, w * h));
            pic.ReadMs = System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            return pic;
        }
        catch { pic.Dispose(); throw; }
    });

    /// R G B A -> B G R A in place (red and blue swap), alpha forced opaque.
    public static void Swizzle(Span<uint> px)
    {
        int i = 0;
        fixed (uint* p = px)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                var keep = Vector256.Create(0x0000FF00u);
                var low = Vector256.Create(0x000000FFu);
                var opaque = Vector256.Create(0xFF000000u);
                for (; i + 8 <= px.Length; i += 8)
                {
                    var v = Vector256.Load(p + i);
                    (((v & keep) | ((v & low) << 16) | ((v >>> 16) & low)) | opaque).Store(p + i);
                }
            }
            for (; i < px.Length; i++) p[i] = One(p[i]);
        }
    }

    static uint One(uint v) => (v & 0x0000FF00u) | ((v & 0xFFu) << 16) | ((v >> 16) & 0xFFu) | 0xFF000000u;

    /// Copies the picture into a bitmap of the same size (UI thread) and shows it.
    public void Into(WriteableBitmap bmp)
    {
        if (_px == null) throw new ObjectDisposedException(nameof(ShotPicture));
        using var s = bmp.PixelBuffer.AsStream();
        if (s.Length < Bytes) throw new InvalidDataException($"the bitmap holds {s.Length} bytes, the picture {Bytes}");
        for (long done = 0; done < Bytes;)
        {
            int n = (int)Math.Min(Bytes - done, 1 << 24);
            s.Write(new ReadOnlySpan<byte>(_px + done, n));
            done += n;
        }
        bmp.Invalidate();
    }

    /// Paints a bitmap black, so a kept bitmap never holds an old picture of the screen.
    public static void Wipe(WriteableBitmap bmp)
    {
        using var s = bmp.PixelBuffer.AsStream();
        Span<byte> zero = stackalloc byte[4096];
        zero.Clear();
        for (long left = s.Length; left > 0; left -= zero.Length) s.Write(zero[..(int)Math.Min(left, zero.Length)]);
    }

    public void Dispose() { if (_px != null) { NativeMemory.Free(_px); _px = null; } }
}
