// WallpapersSurface.Pictures.cs - the cards' pictures: read off the UI thread, decoded at the size they are shown, three at a
// time, and let go with their card. And one frame of a video, for a video that has no picture yet.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.App.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation.Collections;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Mantle.App.Surfaces.WallpapersIsland;

internal sealed partial class WallpapersSurface
{
    const int AtOnce = 3;
    /// A card that grows is decoded again only when it passes one of these steps.
    const int WideStep = 48;

    sealed record Ask(string File, int Wide, Func<bool> Wanted, Action<BitmapImage> Take);

    readonly LinkedList<Ask> _asks = new();
    int _decoding, _pictureTurn;
    bool _saidPicture;

    void ForgetPictures() { _asks.Clear(); _pictureTurn++; _decoding = 0; _saidPicture = false; }

    void LetPictureGo(Tile t)
    {
        t.File = null; t.Wide = 0;
        t.Photo.Background = null;
    }

    /// Every card on the screen that has no picture yet asks for one.
    void AskPictures()
    {
        int wide = (int)Math.Ceiling((_tileW - 2 * CardPad) / WideStep) * WideStep;
        foreach (var t in _live.Values.OrderBy(x => x.At))
        {
            if (t.Shown?.Thumb is not { } file || t.File == file && t.Wide >= wide) continue;
            t.File = file; t.Wide = wide;
            Picture(new Ask(file, wide, () => t.File == file && t.Wide == wide, b => t.Photo.Background = Whole(b)));
        }
        SayGrid();
    }

    /// Said when pictures are asked for and again when the last one has come.
    void SayGrid()
    {
        if (_ctx.Test) _ctx.Log.Line($"grid: {_cards.Count} cards, {_live.Count} drawn, {_made} made, {_live.Values.Count(t => t.Photo.Background != null)} pictures held");
    }

    static ImageBrush Whole(BitmapImage b) => new() { ImageSource = b, Stretch = Stretch.UniformToFill };

    void Picture(Ask a) { _asks.AddLast(a); NextPicture(); }

    void NextPicture()
    {
        while (_decoding < AtOnce && _asks.First is { } n)
        {
            _asks.RemoveFirst();
            if (!n.Value.Wanted()) continue;                                // scrolled away before its turn
            _decoding++;
            _ = DecodeAsync(n.Value, _pictureTurn);
        }
    }

    async Task DecodeAsync(Ask a, int turn)
    {
        try
        {
            byte[] bytes = await Task.Run(() => System.IO.File.ReadAllBytes(a.File));
            if (turn == _pictureTurn && a.Wanted())
            {
                using var ms = await Stream(bytes);
                var b = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("wallpapers window", new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = a.Wide });
                await b.SetSourceAsync(ms);
                if (turn == _pictureTurn && a.Wanted()) a.Take(b);
            }
        }
        catch (Exception e)                                                 // the card keeps its words where the picture would be
        {
            if (turn == _pictureTurn && !_saidPicture) { _saidPicture = true; _ctx.Log.Line("a card's picture could not be shown (" + e.GetType().Name + "); said once"); }
        }
        if (turn != _pictureTurn) return;
        _decoding--;
        NextPicture();
        if (_decoding == 0) SayGrid();
    }

    static async Task<InMemoryRandomAccessStream> Stream(byte[] bytes)
    {
        var ms = new InMemoryRandomAccessStream();
        using (var w = new DataWriter(ms.GetOutputStreamAt(0)))
        {
            w.WriteBytes(bytes);
            await w.StoreAsync();
            await w.FlushAsync();
            w.DetachStream();
        }
        ms.Seek(0);
        return ms;
    }

    // ---- one frame of a video (the model asks for one at a time, and keeps the picture) ----

    async Task FrameAsync(WallpaperThumbJob job, WallpapersWindow m)
    {
        byte[]? jpeg = null;
        var why = WallpaperThumbTrouble.NotDrawn;
        try
        {
            var work = Task.Run(() => FrameOf(job));
            if (await Task.WhenAny(work, Task.Delay(WallpaperThumbJob.Limit)) == work) (jpeg, why) = await work;
            else _ctx.Log.Line("a video's picture took too long and was left out");
        }
        catch (Exception e) { _ctx.Log.Line("a video's picture was not made (" + e.GetType().Name + ")"); }
        _ctx.Dispatcher.TryEnqueue(() =>
        {
            if (!ReferenceEquals(m, _model)) return;
            if (jpeg != null) m.ThumbDone(job.Id, jpeg); else m.ThumbFailed(job.Id, why);
        });
    }

    static async Task<(byte[]? Jpeg, WallpaperThumbTrouble Why)> FrameOf(WallpaperThumbJob job)
    {
        StorageFile file;
        try { file = await StorageFile.GetFileFromPathAsync(job.File); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or ArgumentException or COMException) { return (null, WallpaperThumbTrouble.Unreadable); }
        MediaClip clip;
        try { clip = await MediaClip.CreateFromFileAsync(file); }
        catch (Exception e) { return (null, e.HResult == unchecked((int)0xC00D36C4) || e.HResult == unchecked((int)0xC00D5212) ? WallpaperThumbTrouble.Format : WallpaperThumbTrouble.Damaged); }
        var size = clip.GetVideoEncodingProperties();
        int vw = (int)size.Width, vh = (int)size.Height;
        if (vw <= 0 || vh <= 0) return (null, WallpaperThumbTrouble.Damaged);
        double s = Math.Max((double)WallpaperThumbJob.Width / vw, (double)WallpaperThumbJob.Height / vh);
        var film = new MediaComposition();
        film.Clips.Add(clip);
        using var shot = await film.GetThumbnailAsync(WallpaperThumbJob.At(clip.OriginalDuration), Math.Max(1, (int)Math.Ceiling(vw * s)), Math.Max(1, (int)Math.Ceiling(vh * s)), VideoFramePrecision.NearestFrame);
        var dec = await BitmapDecoder.CreateAsync(shot);
        var c = WallpaperThumbJob.Crop((int)dec.PixelWidth, (int)dec.PixelHeight);
        double k = WallpaperThumbJob.Width / Math.Max(1.0, c.W);
        int sw = Math.Max(WallpaperThumbJob.Width, (int)Math.Round(dec.PixelWidth * k)), sh = Math.Max(WallpaperThumbJob.Height, (int)Math.Round(dec.PixelHeight * k));
        var plan = new DecodePlan(sw, sh, Math.Clamp((int)Math.Round(c.X * k), 0, sw - WallpaperThumbJob.Width), Math.Clamp((int)Math.Round(c.Y * k), 0, sh - WallpaperThumbJob.Height), WallpaperThumbJob.Width, WallpaperThumbJob.Height);
        byte[] px = await WallpaperStills.Part(dec, plan);
        using var to = new InMemoryRandomAccessStream();
        var quality = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue((float)WallpaperThumbJob.Quality, Windows.Foundation.PropertyType.Single) };
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, to, quality);
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)plan.W, (uint)plan.H, 96, 96, px);
        await enc.FlushAsync();
        using var r = new DataReader(to.GetInputStreamAt(0));
        await r.LoadAsync((uint)to.Size);
        var jpeg = new byte[to.Size];
        r.ReadBytes(jpeg);
        return (jpeg, WallpaperThumbTrouble.NotDrawn);
    }
}
