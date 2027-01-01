// WallpaperPlayer.Rest.cs - a video that stands still gives its player back. Windows' player keeps the decoder's frames and its own for
// as long as it is there, some 230 MB for a 4K video, also behind a maximized window, a locked screen or a game. When to let go and
// come back is WallPlayer in Core; here a picture of the frame it stands on goes under the video, the player is closed, and a new one
// opens unseen at the same place. The picture goes a moment after that one's frame is over it, so the desktop never shows through.
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Platform;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Playback;

namespace Mantle.App.Features.Wallpapers;

internal sealed partial class WallpaperPlayer
{
    /// The new player's first frames are on the screen by then.
    static readonly TimeSpan Covered = TimeSpan.FromMilliseconds(500);

    public void Picture(int n) { if (Live(n) is { } s) _ = TakePicture(s); }

    async Task TakePicture(Slot s)
    {
        NoStill(s);
        int mine = s.Stills;
        bool Mine() => !_gone && !s.Gone && s.Stills == mine;
        void Answer(string? why) => Back(s, "stands still", () => { if (Mine()) _player.Pictured(s.N, why); });
        try {
            if (s.Player is not { } p || !s.Opened) { Answer("its player is not ready"); return; }
            if (!p.PlaybackSession.CanSeek) { Answer("it could not go on from the same place"); return; }
            TimeSpan at = p.PlaybackSession.Position;
            double k = Element.XamlRoot?.RasterizationScale ?? 1;
            int sw = (int)Math.Round(Element.ActualWidth * k), sh = (int)Math.Round(Element.ActualHeight * k);
            var look = s.Item.Look;
            bool coloured = s.Colours != null && look.HasFilter;
            string file = s.Item.File ?? "";
            var got = await Task.Run(async () => {
                var (pic, vw, vh) = await WallpaperStills.Shot(file, at, sw, sh);
                using var _ = pic;
                var plan = WallDraw.Plan(vw, vh, sw, sh, k, look.Fit);
                if (pic == null || plan.W < 1 || plan.H < 1) throw new InvalidDataException("no size");
                byte[] px = await WallpaperStills.Part(await BitmapDecoder.CreateAsync(pic), plan);
                if (coloured) WallDraw.Colour(px, WallDraw.Matrix(look));
                return (Px: px, plan.W, plan.H);
            });
            if (!Mine()) return;
            var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("wallpaper", new WriteableBitmap(got.W, got.H));
            got.Px.CopyTo(bmp.PixelBuffer);
            bmp.Invalidate();
            s.Still = new Border { IsHitTestVisible = false, Background = new ImageBrush { ImageSource = bmp, Stretch = Fit(look), AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center } };
            s.Box.Children.Insert(0, s.Still);
            After(Settled, () => Answer(null));         // it is drawn before the video over it goes
        }
        catch (Exception e) { Answer($"no picture of its frame ({PlatformWords.Why(e)})"); }
    }

    public void NoPicture(int n)
    {
        if (Live(n) is not { } s) return;
        int mine = ++s.Stills;
        if (s.Still is not null) After(Covered, () => { if (s.Stills == mine) NoStill(s); });
    }

    static void NoStill(Slot s)
    {
        s.Stills++;
        if (s.Still is not { } b) return;
        s.Still = null;
        if (b.Background is ImageBrush i) i.ImageSource = null;
        s.Box.Children.Remove(b);
    }

    public void LetGo(int n)
    {
        if (Live(n) is not { Player: { } p } s) return;
        TimeSpan at = TimeSpan.Zero;
        try { at = p.PlaybackSession.Position; } catch (Exception) { }   // a player that is broken: from the start
        ClosePlayer(s);
        s.At = at;
        Status();
    }

    public void Return(int n, bool held)
    {
        if (Live(n) is not { } s) return;
        s.Held = held;
        _ = LoadVideo(s, s.Item.File ?? "");
        Status();
    }

    /// Stands still at the frame it was let go on; only then is it shown, and plays on.
    void GoTo(Slot s, MediaPlayer p, TimeSpan at)
    {
        void There() { if (s.Player != p || !s.Seeking) return; s.Seeking = false; Due(s); s.Moved = true; Seen(s); }
        s.Seeking = true;
        var ses = p.PlaybackSession;
        void Done(MediaPlaybackSession x, object _)
        {
            x.SeekCompleted -= Done;
            Back(s, "is where it was", () => After(Settled, There));
        }
        ses.SeekCompleted += Done;
        try { ses.Position = at; }
        catch (Exception e) { ses.SeekCompleted -= Done; Broke(s, WallDraw.NotStarted(PlatformWords.Why(e))); }
    }

    /// The new player's frame is there: it is shown over the picture, and goes on if it may.
    void Uncover(Slot s)
    {
        s.At = null;
        if (s.PlayerEl != null) s.PlayerEl.Opacity = 1;
        if (s.ColourEl != null) s.ColourEl.Opacity = 1;
        if (!s.Held) Play(s);
        Status();
        _player.Drawn(s.N);
    }
}
