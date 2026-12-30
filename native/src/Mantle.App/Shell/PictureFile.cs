using System;
using System.IO;
using System.Threading.Tasks;
using Mantle.Core.Platform;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App;

/// <summary>The one way to make a picture from a path or an address. A file is read by its path and decoded from its bytes: XAML's
/// own loader takes an address only, and cuts a file name short at a "#" or turns a "%20" in it into a space. The file is free
/// again before the picture is decoded. PictureSourceTests keeps every other way out of the app.</summary>
internal static class PictureFile
{
    /// The picture into <paramref name="into"/>, whose decode size is already set. Throws what went wrong, reading or decoding.
    public static async Task Read(BitmapImage into, string file)
    {
        byte[] bytes = await Task.Run(() =>
        {
            // a rename or a delete of the file is never in this one's way, nor is an app that still has it open
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var m = new MemoryStream();
            f.CopyTo(m);
            return m.ToArray();
        });
        using var s = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
        await into.SetSourceAsync(s);
    }

    /// The picture, filled in once it is read: usable as a Source right away. <paramref name="width"/>: decoded no larger than this
    /// (0 = its own size). <paramref name="opened"/> or <paramref name="failed"/> runs once, on the UI thread, never after the app
    /// has begun to close. Throws only when <paramref name="src"/> is neither a path nor an address.
    public static BitmapImage Open(string src, int width = 0, DecodePixelType unit = DecodePixelType.Physical, Action? opened = null, Action<Exception>? failed = null)
    {
        var bmp = new BitmapImage();
        if (width > 0) { bmp.DecodePixelType = unit; bmp.DecodePixelWidth = width; }
        if (PictureSource.FileOf(src) is { } file) { Fill(bmp, file, opened, failed); return bmp; }
        if (opened != null) bmp.ImageOpened += (_, _) => opened();
        if (failed != null) bmp.ImageFailed += (_, e) => failed(new InvalidDataException(e.ErrorMessage));
        bmp.UriSource = new Uri(src);
        return bmp;
    }

    static async void Fill(BitmapImage bmp, string file, Action? opened, Action<Exception>? failed)
    {
        Exception? bad = null;
        try { await Read(bmp, file); }
        catch (Exception e) { bad = e; }
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (bad == null) opened?.Invoke(); else failed?.Invoke(bad);
    }
}
