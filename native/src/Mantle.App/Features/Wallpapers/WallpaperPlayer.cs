// WallpaperPlayer.cs - Mantle's own wallpaper on the desktop layer (lane n-wall-player; ui/desktop/desktop.js, the #wall part).
//
// One element, under the panes. When to load, fade, pause, retry and give up is WallPlayer in Core (tested there); this is only
// how a picture, a GIF and a video are drawn with what Windows has:
//   picture  decoded once at the size it is shown, off the UI thread; then a still brush, nothing runs
//   GIF      Windows' own animated picture, stopped while paused
//   video    Windows' player, decoded and drawn by the graphics card; no frame passes through here, unless its colours were
//            changed: then WallColours draws them, still on the graphics card
//   web      a page in Windows' web view (WallpaperPlayer.Web.cs)
// Whatever goes wrong the element is empty, and what is seen is Windows' own wallpaper. There is never a fill behind it.
using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Mantle.App.Features.Wallpapers;

/// <summary>The desktop's wallpaper element. UI thread only.</summary>
internal sealed partial class WallpaperPlayer : IWallScreen, IDisposable
{
    const string NoColours = "this PC would not draw the wallpaper's colours, so the video plays without them";
    static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(100);
    /// A video whose colours were changed has a frame on the screen by then, or it plays without them.
    static readonly TimeSpan ColoursDue = TimeSpan.FromSeconds(3);

    sealed class Slot
    {
        public required int N; public required DeskItem Item; public required Grid Box;
        public bool Held, Gone, Revealed;
        public Storyboard? Fade;
        public ImageBrush? Picture;
        public BitmapImage? Gif; public Image? GifEl; public InMemoryRandomAccessStream? GifData;
        public MediaPlayer? Player; public MediaPlayerElement? PlayerEl; public bool Opened;
        public bool Moved;                              // Windows' player has something to show
        public TimeSpan? At; public bool Seeking;       // let go there (WallpaperPlayer.Rest.cs)
        public Border? Still; public int Stills;
        public Border? ColourEl; public WallColours? Colours; public IDisposable? ColoursWait; public bool NoColours;
        public WebWall? Web;
    }

    readonly DispatcherQueue _ui;
    readonly Action<string> _log;
    readonly Action<string, string, string> _said;
    readonly Func<string, string?> _folderOf;
    readonly Dictionary<int, Slot> _slots = new();
    readonly SemaphoreSlim _decode = new(1);   // quick switches wait their turn, and most are gone by then
    readonly WallPlayer _player;
    XamlRoot? _root;
    bool _gone;

    /// The element: empty, and so nothing at all, while no wallpaper of Mantle's plays.
    public Grid Element { get; } = new() { IsHitTestVisible = false };

    /// <param name="said">id, state, reason: to the owner of the library</param>
    /// <param name="folderOf">the folder of a wallpaper by its id, from the owner of the library (WallpaperOwner.FolderOf)</param>
    public WallpaperPlayer(DispatcherQueue ui, Action<string> log, Action<string, string, string> said, Func<string, string?> folderOf)
    {
        (_ui, _log, _said, _folderOf) = (ui, log, said, folderOf);
        _player = new WallPlayer(this, After, () => Environment.TickCount64, Said, log);
        _player.Changed += () => { Status(); Changed?.Invoke(); };
        AutomationProperties.SetAutomationId(Element, "desktop.wall");
        AutomationProperties.SetName(Element, "Wallpaper");
        Element.SizeChanged += (_, _) => Size();
        Element.Loaded += OnLoaded;
        CompositionTarget.SurfaceContentsLost += OnLost;
        Status();
    }

    /// What of Mantle's is seen now; null = Windows' own wallpaper.
    public DeskItem? Showing => _player.Showing;
    public event Action? Changed;
    /// The same for another thread (the stills).
    public ShownNow? Shown => _shown;
    volatile ShownNow? _shown;

    public void Apply(DeskWallpaper desk, int pick) { _player.Apply(desk, pick); Status(); }
    public void Visible(bool on) { _player.Visible(on); Status(); }

    public void Dispose()
    {
        if (_gone) return;
        CompositionTarget.SurfaceContentsLost -= OnLost;
        if (_root != null) _root.Changed -= OnRoot;
        _root = null;
        Changed = null;
        _player.Dispose();
        foreach (var s in _slots.Values.ToArray()) Remove(s);
        _gone = true;
    }

    // ---- size, time, the graphics card

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_gone || Element.XamlRoot is not { } r || r == _root) return;
        if (_root != null) _root.Changed -= OnRoot;
        _root = r;
        r.Changed += OnRoot;
        Size();
    }
    void OnRoot(XamlRoot sender, XamlRootChangedEventArgs e) => Size();

    void Size()
    {
        if (_gone || Element.XamlRoot is not { } r) return;
        double k = r.RasterizationScale;
        _player.Resized((int)Math.Round(Element.ActualWidth * k), (int)Math.Round(Element.ActualHeight * k), k);
    }

    void OnLost(object? sender, object e) => _ui.PostUi("the graphics card was reset", () => {
        if (_gone || Showing == null) return;
        _log("wallpaper: the graphics card was reset, so the wallpaper is loaded again");
        _player.Reset("the graphics card was reset twice in a minute, so the desktop shows Windows' own wallpaper");
    });

    IDisposable After(TimeSpan wait, Action then) => HeldTimer.Once(_ui, wait, () => { if (!_gone) then(); });

    void Said(string id, string state, string reason)
    {
        _log($"wallpaper {id}: {state}" + (reason.Length > 0 ? ": " + reason : ""));
        _said(id, state, reason);
        Status();
    }

    string _state = "";

    /// A test does what a reset graphics card does.
    internal void Lost() => OnLost(null, Element);

    /// Notes what is shown for the stills; a test run says it in words a test can read.
    void Status()
    {
        var s = _player.Showing is { } item ? _slots.Values.LastOrDefault(x => x.Revealed && !x.Gone && x.Item.Id == item.Id) : null;
        double k = Element.XamlRoot?.RasterizationScale ?? 1;
        _shown = s == null ? null : new ShownNow(s.Item, s.Player, (int)(Element.ActualWidth * k), (int)(Element.ActualHeight * k), s.Web is { } web ? web.Frame : null, s.At);
        if (!Host.Args.Test) return;
        string now = s == null ? $"none loaded {_player.Loaded}" : $"{s.Item.Type} {(s.Held ? "paused" : "running")} {s.Item.Id} loaded {_player.Loaded}";
        if (now == _state) return;
        _state = now;
        _log("wallpaper state: " + now);
    }

    // ---- IWallScreen

    Slot? Live(int n) => _slots.TryGetValue(n, out var s) && !s.Gone ? s : null;

    /// What a slot's own work says back, on the UI thread, never from inside a call of the player's.
    void Back(Slot s, string what, Action then) => _ui.PostUi("the wallpaper " + what, () => { if (!_gone && !s.Gone) then(); });
    void Broke(Slot s, string reason) => Back(s, "did not work", () => _player.Failed(s.N, reason));

    public void Load(int n, DeskItem item, bool held)
    {
        var s = new Slot { N = n, Item = item, Held = held, Box = new Grid { Opacity = 0, IsHitTestVisible = false } };
        _slots[n] = s;
        Element.Children.Add(s.Box);
        string file = item.File ?? "";
        _ = item.Type switch { WallpaperKinds.Gif => LoadGif(s, file), WallpaperKinds.Video => LoadVideo(s, file), WallpaperKinds.Web => LoadWeb(s), _ => LoadPicture(s, file) };
    }

    public void Look(int n, WallpaperLook look)
    {
        if (Live(n) is not { } s) return;
        bool fits = s.Item.Look.Fit == look.Fit;
        s.Item = s.Item with { Look = look };
        if (s.GifEl != null) s.GifEl.Stretch = Fit(look);
        if (s.Picture != null) s.Picture.Stretch = Fit(look);
        if (s.PlayerEl != null) s.PlayerEl.Stretch = Fit(look);
        if (s.Player == null) return;
        Rate(s);
        Colour(s);
        if (!fits && s.Held && s.Colours != null) Again(s);     // its frame may be needed at another size
    }

    public void Hold(int n, bool held)
    {
        if (Live(n) is not { } s) return;
        s.Held = held;
        if (s.Gif is { } g) { if (held) g.Stop(); else g.Play(); }
        s.Web?.Hold(held);
        if (s.Player != null) {
            if (held) s.Player.Pause();
            else if (s.Opened && !s.Seeking) { Play(s); if (s.Colours == null) Colour(s); else Due(s); }
        }
        Status();
    }

    public void Reveal(int n, bool fade)
    {
        if (Live(n) is not { } s) return;
        s.Fade?.Stop();
        s.Fade = null;
        bool moves = fade && !s.Revealed && !LevitateMotion.Reduced();
        s.Revealed = true;
        s.Box.Opacity = moves ? 0 : 1;
        if (!moves) { if (fade) Back(s, "is there", () => _player.Faded(s.N)); return; }
        var a = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(LevitateTokens.DurSlowMs) };
        Storyboard.SetTarget(a, s.Box);
        Storyboard.SetTargetProperty(a, "Opacity");
        var sb = new Storyboard { Children = { a } };
        sb.Completed += (_, _) => {
            if (_gone || s.Gone || s.Fade != sb) return;
            s.Box.Opacity = 1;
            s.Fade = null;
            sb.Stop();                                  // nothing is left running over a wallpaper at rest
            _player.Faded(s.N);
        };
        s.Fade = sb;
        sb.Begin();
    }

    public void Drop(int n)
    {
        if (Live(n) is not { } s) return;
        s.Gone = true;
        Status();
        // one that is covered goes a moment after the new one is on the screen, so the desktop never shows through in between
        if (s.Revealed && _slots.Values.Any(o => !o.Gone && o.Revealed)) { After(Settled, () => Remove(s)); return; }
        foreach (var o in _slots.Values.Where(o => o == s || (o.Gone && !_slots.Values.Any(x => !x.Gone && x.Revealed))).ToArray()) Remove(o);
    }

    public double? Position(int n)
    {
        if (Live(n) is { At: { } at }) return at.TotalSeconds;
        if (Live(n)?.Player is not { } p) return null;
        try { return p.PlaybackSession.Position.TotalSeconds; } catch (Exception) { return null; }
    }

    public bool Starting(int n) => Live(n)?.Web is { Starting: true };

    void Remove(Slot s)
    {
        s.Gone = true;
        if (!_slots.Remove(s.N)) return;
        s.Fade?.Stop();
        s.Fade = null;
        s.Web?.Dispose();
        s.Web = null;
        Element.Children.Remove(s.Box);
        if (s.Picture != null) s.Picture.ImageSource = null;
        if (s.GifEl != null) s.GifEl.Source = null;
        s.Gif?.Stop();
        s.Gif = null;
        s.GifData?.Dispose();
        s.GifData = null;
        ClosePlayer(s);
        NoStill(s);
        s.Box.Children.Clear();
    }

    /// The video's element, its colours and Windows' player behind it.
    void ClosePlayer(Slot s)
    {
        s.ColoursWait?.Dispose();
        s.ColoursWait = null;
        s.Colours?.Dispose();
        s.Colours = null;
        if (s.ColourEl is { } c) s.Box.Children.Remove(c);
        s.ColourEl = null;
        if (s.PlayerEl is { } el) { el.SetMediaPlayer(null); s.Box.Children.Remove(el); }
        s.PlayerEl = null;
        (s.Opened, s.Moved, s.Seeking) = (false, false, false);
        if (s.Player is not { } p) return;
        s.Player = null;
        _ = Task.Run(() => {                            // closing a decoder can take a while
            try {
                p.Pause();
                var src = p.Source as MediaSource;
                p.Source = null;
                src?.Dispose();                         // the file is free again
                p.Dispose();
            }
            catch (Exception e) { _log($"wallpaper: a video's player did not close cleanly ({e.GetType().Name} 0x{e.HResult:X8})"); }
        });
    }

    static Stretch Fit(WallpaperLook look) => look.Fit switch { "none" => Stretch.None, "fill" => Stretch.Fill, "contain" => Stretch.Uniform, _ => Stretch.UniformToFill };

    // ---- a picture

    async Task LoadPicture(Slot s, string file)
    {
        int sw = 0, sh = 0;
        double scale = Element.XamlRoot?.RasterizationScale ?? 1;
        (sw, sh) = ((int)Math.Round(Element.ActualWidth * scale), (int)Math.Round(Element.ActualHeight * scale));
        string fit = s.Item.Look.Fit;
        try {
            var got = await Task.Run(async () => {
                await _decode.WaitAsync();
                try { return s.Gone ? null : await Pixels(file, sw, sh, scale, fit); }
                finally { _decode.Release(); }
            });
            if (got is not { } p || _gone || s.Gone) return;
            var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("wallpaper", new WriteableBitmap(p.W, p.H));
            p.Px.CopyTo(bmp.PixelBuffer);
            bmp.Invalidate();
            s.Picture = new ImageBrush { ImageSource = bmp, Stretch = Fit(s.Item.Look), AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
            s.Box.Background = s.Picture;
            _log($"wallpaper {s.Item.Id}: a picture of {p.From}, decoded at {p.W}x{p.H} for {sw}x{sh}");
            Back(s, "is drawn", () => _player.Drawn(s.N));
        }
        catch (Exception e) { Missing(s, e); }
    }

    sealed record Decoded(byte[] Px, int W, int H, string From);

    static async Task<Decoded?> Pixels(string file, int sw, int sh, double scale, string fit)
    {
        var f = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
        using var stream = await f.OpenReadAsync();
        var dec = await BitmapDecoder.CreateAsync(stream);
        int iw = (int)dec.OrientedPixelWidth, ih = (int)dec.OrientedPixelHeight;
        var p = WallDraw.Plan(iw, ih, sw, sh, scale, fit);
        if (p.W < 1 || p.H < 1) throw new InvalidDataException("no size");
        byte[] px = await WallpaperStills.Part(dec, p);
        return new Decoded(px, p.W, p.H, $"{iw}x{ih}");
    }

    void Missing(Slot s, Exception e)
    {
        _log($"wallpaper {s.Item.Id}: the {s.Item.Type} did not load ({e.GetType().Name} 0x{e.HResult:X8})");
        Broke(s, WallDraw.PictureError);
    }

    // ---- a GIF

    async Task LoadGif(Slot s, string file)
    {
        try {
            byte[] bytes = await Task.Run(() => File.ReadAllBytesAsync(file));   // the file is free from here on
            if (_gone || s.Gone) return;
            var mem = s.GifData = new InMemoryRandomAccessStream();
            await mem.WriteAsync(bytes.AsBuffer());
            if (_gone || s.Gone) return;
            mem.Seek(0);
            var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("wallpaper", new BitmapImage { AutoPlay = !s.Held });
            var el = new Image { Source = bmp, Stretch = Fit(s.Item.Look), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            s.Box.Children.Add(el);
            await bmp.SetSourceAsync(mem);
            if (_gone || s.Gone) return;
            (s.Gif, s.GifEl) = (bmp, el);
            el.Stretch = Fit(s.Item.Look);
            if (s.Held) bmp.Stop(); else bmp.Play();
            _log($"wallpaper {s.Item.Id}: a GIF of {bmp.PixelWidth}x{bmp.PixelHeight}, {bytes.Length / 1024} KB");
            Back(s, "is drawn", () => _player.Drawn(s.N));
        }
        catch (Exception e) { if (!s.Gone) Missing(s, e); }
    }

    // ---- a video

    async Task LoadVideo(Slot s, string file)
    {
        try {
            var f = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
            if (_gone || s.Gone) return;
            var p = new MediaPlayer { AutoPlay = false, IsMuted = true, IsLoopingEnabled = true };
            p.CommandManager.IsEnabled = false;         // never in Windows' media controls, never takes the media keys
            s.Player = p;
            p.MediaOpened += (_, _) => Back(s, "opened", () => { if (s.Player == p) Opened(s); });
            p.MediaFailed += (_, a) => {
                int code = (int)a.Error, hr = a.ExtendedErrorCode?.HResult ?? 0;
                Back(s, "stopped", () => {
                    if (s.Player != p) return;          // let go since
                    _log($"wallpaper {s.Item.Id}: Windows' player stopped (error {code}, 0x{hr:X8})");
                    _player.Failed(s.N, WallDraw.VideoError(code));
                });
            };
            s.PlayerEl = new MediaPlayerElement { AreTransportControlsEnabled = false, IsHitTestVisible = false, IsTabStop = false, Stretch = Fit(s.Item.Look), Opacity = s.At == null ? 1 : 0 };
            s.PlayerEl.SetMediaPlayer(p);
            s.Box.Children.Add(s.PlayerEl);
            Colour(s);
            p.Source = MediaSource.CreateFromStorageFile(f);
        }
        catch (Exception e) {
            if (_gone || s.Gone) return;
            _log($"wallpaper {s.Item.Id}: the video did not load ({e.GetType().Name} 0x{e.HResult:X8})");
            Broke(s, WallDraw.VideoError(4));
        }
    }

    void Opened(Slot s)
    {
        if (s.Player is not { } p || s.Opened) return;
        s.Opened = true;
        var ses = p.PlaybackSession;
        if (ses.NaturalVideoWidth == 0) { _player.Failed(s.N, WallDraw.VideoError(4)); return; }   // sound only: there is nothing to see
        _log($"wallpaper {s.Item.Id}: a video of {ses.NaturalVideoWidth}x{ses.NaturalVideoHeight}, {ses.NaturalDuration.TotalSeconds:0.#} s");
        Rate(s);
        if (s.At is { } at) { GoTo(s, p, at); return; }
        Due(s);
        if (s.Held) { s.Moved = true; Seen(s); return; }     // Windows shows the first frame of one that stands still
        void First(MediaPlaybackSession x, object _)
        {
            if (x.Position <= TimeSpan.Zero) return;
            x.PositionChanged -= First;                 // asked once: a playing video tells nobody anything
            Back(s, "moves", () => { s.Moved = true; Seen(s); });
        }
        ses.PositionChanged += First;
        Play(s);
    }

    void Play(Slot s)
    {
        try { s.Player?.Play(); }
        catch (Exception e) { Broke(s, WallDraw.NotStarted(PlatformWords.Why(e))); }
    }

    void Rate(Slot s)
    {
        if (!s.Opened || s.Player is not { } p) return;
        if (Math.Abs(p.PlaybackSession.PlaybackRate - s.Item.Look.Rate) > 0.001) p.PlaybackSession.PlaybackRate = s.Item.Look.Rate;
    }

    /// There is something of it to see: the player has a frame and, when its colours were changed, one with those is drawn.
    void Seen(Slot s)
    {
        if (!s.Moved || s.Colours is { Shown: false }) return;
        if (s.At != null) Uncover(s); else _player.Drawn(s.N);
    }

    // ---- a video's colours

    /// Changed colours are drawn by WallColours. Once it draws, it stays until the wallpaper goes, also when the colours are put back.
    void Colour(Slot s)
    {
        if (s.Player is not { } p) return;
        try {
            if (s.Colours is { } c) { c.Set(s.Item.Look); return; }
            if (!s.Item.Look.HasFilter || s.NoColours) return;
            var on = new Border { IsHitTestVisible = false, Opacity = s.At == null ? 1 : 0 };
            s.Colours = new WallColours(_ui, p, on, s.Item.Look, () => Coloured(s), e => NotColoured(s, e));
            s.ColourEl = on;
            s.Box.Children.Add(on);
            if (s.Opened) Due(s);
        }
        catch (Exception e) { NotColoured(s, e); }
    }

    /// From here on a frame with the colours is due.
    void Due(Slot s)
    {
        s.ColoursWait?.Dispose();
        s.ColoursWait = null;
        if (s.Colours is not { Shown: false }) return;
        s.ColoursWait = After(ColoursDue, () => { if (!s.Gone && s.Colours is { Shown: false }) NotColoured(s, null); });
        if (s.Held) Again(s);
    }

    /// One that stands still hands over no frame by itself; going to where it already is makes it do so.
    void Again(Slot s)
    {
        if (!s.Opened || s.Player is not { } p) return;
        try { p.PlaybackSession.Position = p.PlaybackSession.Position; }
        catch (Exception e) { _log($"wallpaper {s.Item.Id}: its frame was not drawn again ({e.GetType().Name} 0x{e.HResult:X8})"); }
    }

    void Coloured(Slot s)
    {
        if (_gone || s.Gone) return;
        s.ColoursWait?.Dispose();
        s.ColoursWait = null;
        if (s.PlayerEl != null) s.PlayerEl.Visibility = Visibility.Collapsed;   // it has nothing to draw any more
        _log($"wallpaper {s.Item.Id}: drawn with its colours");
        Seen(s);
    }

    /// The colours are not to be had: the video goes on as it is, and its card says so. One that only stands still is tried again when it moves.
    void NotColoured(Slot s, Exception? e)
    {
        if (_gone || s.Gone) return;
        bool later = e == null && s.Held;
        _log($"wallpaper {s.Item.Id}: no colours ({(e == null ? later ? "no frame while it stands still" : "no frame came" : $"{e.GetType().Name} 0x{e.HResult:X8}")})");
        s.ColoursWait?.Dispose();
        s.ColoursWait = null;
        s.Colours?.Dispose();
        s.Colours = null;
        if (s.ColourEl is { } was) s.Box.Children.Remove(was);
        s.ColourEl = null;
        try { if (s.Player is { IsVideoFrameServerEnabled: true } p) p.IsVideoFrameServerEnabled = false; }
        catch (Exception x) { _log($"wallpaper {s.Item.Id}: Windows' player did not take its frames back ({x.GetType().Name} 0x{x.HResult:X8})"); }
        if (s.PlayerEl != null) s.PlayerEl.Visibility = Visibility.Visible;
        if (s.Held) Again(s);
        if (!later) s.NoColours = true;
        Back(s, "has no colours", () => { if (!later) Said(s.Item.Id, "note", NoColours); Seen(s); });
    }
}
