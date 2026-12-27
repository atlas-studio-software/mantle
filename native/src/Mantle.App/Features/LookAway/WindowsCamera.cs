using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.LookAway;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Mantle.App.Features.LookAway;

/// <summary>
/// The PC's own camera: video only, the smallest format that will do, each picture read in place and closed at once. Nothing
/// is kept, written or sent. Used by the camera's own thread alone, which may wait: nothing here comes near the UI thread.
/// </summary>
/// <param name="test">A test run never opens it.</param>
internal sealed partial class WindowsCamera(bool test) : ILookSource
{
    static readonly TimeSpan LetGo = TimeSpan.FromSeconds(3);

    readonly AutoResetEvent _came = new(false);
    MediaCapture? _capture;
    MediaFrameReader? _reader;
    MediaFrameReference? _frame;
    volatile string? _failed;

    public LookVideo Open(int width, int height, int fps)
    {
        if (test) throw new LookCameraException("a test run does not open the camera");
        try
        {
            _capture = new MediaCapture();
            _capture.Failed += Failed;
            Wait(_capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,          // no microphone
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,     // only then may the small format be chosen
            }).AsTask());

            MediaFrameSource source = _capture.FrameSources.Values.Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderBy(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1).FirstOrDefault() ?? throw new LookCameraException(LookCameraException.None);
            var formats = source.SupportedFormats.Where(f => f.VideoFormat != null).ToList();
            int best = LookFormats.Best([.. formats.Select(Format)], width, height, fps);
            if (best >= 0) Wait(source.SetFormatAsync(formats[best]).AsTask());

            _reader = Result(_capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Nv12).AsTask());
            _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;   // only the newest picture, older ones are dropped
            _reader.FrameArrived += Arrived;
            var started = Result(_reader.StartAsync().AsTask());
            if (started != MediaFrameReaderStartStatus.Success)
                throw new LookCameraException(started == MediaFrameReaderStartStatus.DeviceNotAvailable ? LookCameraException.Gone : LookCameraException.Busy);
            LookFormat now = Format(source.CurrentFormat);
            return new(now.Width, now.Height, Math.Round(now.Fps, 1));
        }
        catch (Exception e) when (e is not LookCameraException) { throw new LookCameraException(LookFormats.Words(e.HResult)); }
    }

    public bool Wait(TimeSpan most, WaitHandle wake)
    {
        if (WaitHandle.WaitAny([wake, _came], most) != 1) return false;
        if (_failed is { } why) throw new LookCameraException(why);
        _frame?.Dispose();
        return (_frame = _reader!.TryAcquireLatestFrame()) != null;
    }

    public void Take(LookAtPicture? look)
    {
        using MediaFrameReference? frame = Interlocked.Exchange(ref _frame, null);
        if (look == null || frame == null) return;
        using SoftwareBitmap picture = frame.VideoMediaFrame?.SoftwareBitmap ?? throw new LookCameraException("the camera's pictures could not be read");
        Read(picture, look);
    }

    /// The light goes off when the capture is closed. Every step is tried, whatever the one before it did.
    public void Dispose()
    {
        Exception? fault = null;
        Try(() => _frame?.Dispose());
        if (_reader is { } reader)
        {
            reader.FrameArrived -= Arrived;
            Try(() => { if (!reader.StopAsync().AsTask().Wait(LetGo)) throw new TimeoutException(); });
            Try(reader.Dispose);
        }
        if (_capture is { } capture)
        {
            capture.Failed -= Failed;
            Try(capture.Dispose);
        }
        (_frame, _reader, _capture) = (null, null, null);
        if (fault != null) throw fault;

        void Try(Action step) { try { step(); } catch (Exception e) { fault ??= e; } }
    }

    void Arrived(MediaFrameReader reader, MediaFrameArrivedEventArgs e) => _came.Set();

    void Failed(MediaCapture capture, MediaCaptureFailedEventArgs e)
    {
        _failed = LookFormats.Words(unchecked((int)e.Code), open: true);
        _came.Set();
    }

    static LookFormat Format(MediaFrameFormat f) => new((int)f.VideoFormat.Width, (int)f.VideoFormat.Height,
        f.FrameRate.Denominator == 0 ? 0 : (double)f.FrameRate.Numerator / f.FrameRate.Denominator, f.Subtype ?? "");

    static void Wait(Task t) => t.GetAwaiter().GetResult();
    static T Result<T>(Task<T> t) => t.GetAwaiter().GetResult();

    /// <summary>Shows the picture's own memory, without a copy, as long as <paramref name="look"/> runs.</summary>
    internal static unsafe void Read(SoftwareBitmap picture, LookAtPicture look)
    {
        using BitmapBuffer pixels = picture.LockBuffer(BitmapBufferAccessMode.Read);
        using IMemoryBufferReference memory = pixels.CreateReference();
        nint it = WinRT.MarshalInspectable<object>.FromManaged(memory), access = 0;
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(it, in ByteAccess, out access));
            byte* at;
            uint size;
            // IMemoryBufferByteAccess::GetBuffer, the first call after IUnknown's three.
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, int>)(*(void***)access)[3])(access, &at, &size));
            var all = new ReadOnlySpan<byte>(at, checked((int)size));
            BitmapPlaneDescription y = pixels.GetPlaneDescription(0);
            bool colour = pixels.GetPlaneCount() > 1;
            BitmapPlaneDescription uv = colour ? pixels.GetPlaneDescription(1) : default;
            look(new LookFrame(y.Width, y.Height, all[y.StartIndex..], y.Stride, colour ? all[uv.StartIndex..] : default, uv.Stride));
        }
        finally
        {
            if (access != 0) Marshal.Release(access);
            WinRT.MarshalInspectable<object>.DisposeAbi(it);
        }
    }

    static readonly Guid ByteAccess = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");
}
