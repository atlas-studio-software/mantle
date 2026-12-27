using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Mantle.Core.Features.LookAway;
using Windows.Graphics.Imaging;

namespace Mantle.App.Features.LookAway;

/// <summary>A test run's camera: the made-up pictures of <see cref="LookStills"/>, handed over the way Windows' own camera hands its pictures over.</summary>
internal sealed partial class StillsCamera(string folder) : ILookSource
{
    readonly LookStills _stills = new(folder);

    public LookVideo Open(int width, int height, int fps) => _stills.Open(width, height, fps);
    public bool Wait(TimeSpan most, WaitHandle wake) => _stills.Wait(most, wake);
    public void Dispose() => _stills.Dispose();

    public void Take(LookAtPicture? look)
    {
        if (look == null) return;
        _stills.Take((in LookFrame f) =>
        {
            byte[] nv12 = [.. f.Luma[..(f.Width * f.Height)], .. f.Chroma[..(f.Width * f.Height / 2)]];
            using var picture = SoftwareBitmap.CreateCopyFromBuffer(nv12.AsBuffer(), BitmapPixelFormat.Nv12, f.Width, f.Height);
            WindowsCamera.Read(picture, look);
        });
    }
}
