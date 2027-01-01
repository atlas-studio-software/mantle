// WallpaperStills.cs - a still picture of a wallpaper, as a JPEG (lane n-wall-player). WallpaperSource in Core asks for it; the
// lane that shares Mantle's own wallpaper with Helm and Quartz uses it. Pool thread; a reason never holds a path.
using Mantle.Core.Platform;
using System;
using System.IO;
using System.Threading.Tasks;
using Mantle.App.Shell.Glass;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Imaging;
using Mantle.Core.Look;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Mantle.App.Features.Wallpapers;

/// What the desktop shows, for another thread: the wallpaper, its video's player (or where the video was let go), the layer's size in
/// pixels, and how to get a web page's picture.
internal sealed record ShownNow(DeskItem Item, MediaPlayer? Player, int W, int H, Func<Task<byte[]>>? Page = null, TimeSpan? At = null);

internal sealed class WallpaperStills(Func<ShownNow?> shown) : IWallpaperStills
{
    /// A picture, or a GIF's first frame, with the fit and the colours of <paramref name="look"/>.
    public DesktopShot FromFile(string file, WallpaperLook look)
    {
        try { return Task.Run(() => One(file, look)).GetAwaiter().GetResult(); }
        catch (Exception e) { return DesktopShot.Fail($"the picture could not be made into a still ({PlatformWords.Why(e)})"); }
    }

    static async Task<DesktopShot> One(string file, WallpaperLook look)
    {
        if (Path.GetExtension(file).Equals(".gif", StringComparison.OrdinalIgnoreCase)) return await Gif(file, look);
        var f = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
        using var stream = await f.OpenReadAsync();
        var dec = await BitmapDecoder.CreateAsync(stream);
        var (sw, sh, scale) = WindowsWallpaper.Primary();
        return await Make(dec, (int)dec.OrientedPixelWidth, (int)dec.OrientedPixelHeight, look, sw, sh, scale);
    }

    /// Mantle's own reader: the first frame laid on the GIF's whole screen (Windows' hands over the bare frame), later frames never read.
    static async Task<DesktopShot> Gif(string file, WallpaperLook look)
    {
        var g = GifFirstFrame.Decode(await File.ReadAllBytesAsync(file));
        if (g.Bmp() is not { } bmp) return DesktopShot.Fail(g.Reason ?? "the GIF has no picture");
        using var mem = new MemoryStream(bmp, writable: false).AsRandomAccessStream();
        var (sw, sh, scale) = WindowsWallpaper.Primary();
        return await Make(await BitmapDecoder.CreateAsync(mem), g.W, g.H, look, sw, sh, scale);
    }

    /// The part of the picture a plan keeps, b g r a.
    internal static async Task<byte[]> Part(BitmapDecoder dec, DecodePlan p)
    {
        var (w, h) = WallDraw.BeforeTurn(p, await Turned(dec));
        var tf = new BitmapTransform {
            ScaledWidth = (uint)w, ScaledHeight = (uint)h, InterpolationMode = BitmapInterpolationMode.Fant,
            Bounds = new BitmapBounds { X = (uint)p.X, Y = (uint)p.Y, Width = (uint)p.W, Height = (uint)p.H },
        };
        // premultiplied: what is see-through in a picture is black, as the desktop's ground is
        var data = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, tf, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] px = data.DetachPixelData();
        if (px.Length != p.W * p.H * 4) throw new InvalidDataException($"{px.Length} bytes for {p.W}x{p.H}");
        return px;
    }

    /// Does its EXIF tag lay the photo on its side? Of a square one the sizes do not tell, so the tag is read.
    static async Task<bool> Turned(BitmapDecoder dec)
    {
        if (dec.PixelWidth != dec.PixelHeight) return dec.OrientedPixelWidth != dec.PixelWidth;
        const string tag = "System.Photo.Orientation";
        try {
            var tags = await dec.BitmapProperties.GetPropertiesAsync(new[] { tag });
            return tags.TryGetValue(tag, out var t) && t.Value is ushort and >= 5 and <= 8;
        } catch (Exception) { return false; }   // a kind of picture that has no tags
    }

    /// The still of what <paramref name="dec"/> holds, a picture of <paramref name="iw"/> x <paramref name="ih"/>, for that screen.
    internal static async Task<DesktopShot> Make(BitmapDecoder dec, int iw, int ih, WallpaperLook look, int sw, int sh, double scale)
    {
        var p = WallDraw.Still(iw, ih, sw, sh, scale, look.Fit);
        if (p.W < 1) return DesktopShot.Fail("the picture has no size");
        byte[] px = await Part(dec, p.Decode);
        if (look.HasFilter) WallDraw.Colour(px, WallDraw.Matrix(look));
        px = WallDraw.Onto(px, p);
        using var mem = new InMemoryRandomAccessStream();
        var quality = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(0.9f, global::Windows.Foundation.PropertyType.Single) } };
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, mem, quality);
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)p.W, (uint)p.H, 96, 96, px);
        await enc.FlushAsync();
        var jpeg = new byte[mem.Size];
        using var r = new DataReader(mem.GetInputStreamAt(0));
        await r.LoadAsync((uint)mem.Size);
        r.ReadBytes(jpeg);
        return jpeg.Length > 0 ? new DesktopShot(true, jpeg, p.W, p.H, null) : DesktopShot.Fail("the picture would not encode as a JPEG");
    }

    /// The frame on the desktop now: a video's own frame with its colours, a web page as it is seen. A picture or a GIF is its file.
    public DesktopShot FromDesktop()
    {
        if (shown() is not { } now) return DesktopShot.Fail("no wallpaper of Mantle's is on the desktop now");
        if (now.Item.File is not { Length: > 0 } file) return DesktopShot.Fail("the wallpaper has no file");
        if (now.Item.Type == WallpaperKinds.Web) {
            try { return Task.Run(() => Page(now)).GetAwaiter().GetResult(); }
            catch (Exception e) { return DesktopShot.Fail($"the web page's picture could not be taken ({PlatformWords.Why(e)})"); }
        }
        if (now.Item.Type != WallpaperKinds.Video) return FromFile(file, now.Item.Look);
        try { return Task.Run(() => Frame(now, file)).GetAwaiter().GetResult(); }
        catch (Exception e) { return DesktopShot.Fail($"the video's frame could not be read ({PlatformWords.Why(e)})"); }
    }

    static async Task<DesktopShot> Page(ShownNow now)
    {
        if (now.Page == null) return DesktopShot.Fail("the web page is not there");
        using var png = new MemoryStream(await now.Page(), writable: false).AsRandomAccessStream();
        var dec = await BitmapDecoder.CreateAsync(png);
        return await Make(dec, (int)dec.PixelWidth, (int)dec.PixelHeight, WallpaperLook.Plain, now.W, now.H, WindowsWallpaper.Primary().Scale);
    }

    static async Task<DesktopShot> Frame(ShownNow now, string file)
    {
        TimeSpan at = TimeSpan.Zero;
        try { at = now.At ?? now.Player?.PlaybackSession.Position ?? at; } catch (Exception) { }   // closed a moment ago: its first frame then
        var (pic, vw, vh) = await Shot(file, at, now.W, now.H);
        using var _ = pic;
        if (pic == null) return DesktopShot.Fail("the video has no size");
        return await Make(await BitmapDecoder.CreateAsync(pic), vw, vh, now.Item.Look, now.W, now.H, WindowsWallpaper.Primary().Scale);
    }

    /// A video's frame, no larger than covers the screen, and the video's own size; nothing when it has none.
    internal static async Task<(IRandomAccessStream? Pic, int W, int H)> Shot(string file, TimeSpan at, int sw, int sh)
    {
        var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file)));
        var v = clip.GetVideoEncodingProperties();
        var (w, h) = DesktopPublisher.CoverSize((int)v.Width, (int)v.Height, sw, sh);
        if (w < 1 || h < 1) return default;
        if (at >= clip.OriginalDuration) at = TimeSpan.Zero;
        var film = new MediaComposition();
        film.Clips.Add(clip);
        return (await film.GetThumbnailAsync(at, w, h, VideoFramePrecision.NearestFrame), (int)v.Width, (int)v.Height);
    }
}
