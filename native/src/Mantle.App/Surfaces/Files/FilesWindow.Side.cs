using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Player;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Files;
using Mantle.Core.Features.Files.Model;
using Mantle.Core.Features.Player;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Dispatching;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Mantle.App.Surfaces.Files;

/// The pane at the right: Preview or Properties of what is selected. Words: Mantle.Core FilesPane; port of panes.js side.*.
/// It follows the selection 120 ms behind it, and an answer for something no longer selected is dropped (_sideRun).
internal sealed partial class FilesWindow
{
    const double PaneDip = 300, PanePad = 16, PaneInner = PaneDip - 2 * PanePad;
    const int TextChunk = 8000, PdfMost = 20;

    Border _pane = null!, _asPreview = null!, _asProps = null!, _navHair = null!;
    ScrollViewer _navScroll = null!, _paneScroll = null!;
    TextBlock _paneTitle = null!;
    StackPanel _paneBody = null!;
    string _side = "", _sideSig = "", _sideOverSel = "";
    FileItem? _sideOver;
    int _sideRun;
    bool _sideQueued;
    DispatcherQueueTimer? _sideT;
    Image? _paneIcon;
    UIElement? _paneGlyph;              // the drawn icon under it, hidden once Windows' own is there
    FileItem? _paneIconOf;
    Action? _moreText;
    string? _sizeJob;
    JsonElement _sizeLast;
    TextBlock? _sizeText, _holdsText;
    MediaPlayer? _player;
    MediaPlayerElement? _playerEl;      // a film's picture; a song has none
    MediaSource? _playerSrc;
    readonly List<Action> _playerOff = new();   // takes its events off again
    IDisposable? _playing;
    TaskUi? _playUi;
    string _hash = "sha256";

    Border BuildPane()
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _paneTitle = T("", 13, "LvBarInk", true);
        _paneTitle.Margin = new Thickness(PanePad, 0, 44, 0);
        AutomationProperties.SetAutomationId(_paneTitle, "files-pane-title");
        g.Children.Add(_paneTitle);
        var x = IconBtn("\uE8BB", "Close the pane", "files-pane-close", () => { ClosePane(); FocusListSoon(); }, 28, 10);
        x.HorizontalAlignment = HorizontalAlignment.Right; x.Margin = new Thickness(0, 0, 8, 0);
        g.Children.Add(x);
        _paneBody = new LauncherStack(AutomationControlType.Group).In(s => { s.Spacing = 10; s.Padding = new Thickness(PanePad, 4, PanePad, 16); });
        Named(_paneBody, "Details of the selection", "files-pane");
        _paneScroll = At(new ScrollViewer { Content = _paneBody, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 1);
        _paneScroll.ViewChanged += (_, _) => { if (_paneScroll.VerticalOffset > _paneScroll.ScrollableHeight - 600) _moreText?.Invoke(); };
        g.Children.Add(_paneScroll);
        return _pane = new Border { Child = g, BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(1, 0, 0, 0), Visibility = Visibility.Collapsed };
    }

    /// Narrow windows: the places get slimmer, then step aside while the pane is open, so the list keeps its room.
    void SideLayout()
    {
        if (_closing || _body == null) return;
        double w = _root.ActualWidth, nav = w <= 0 || w >= 820 ? SideDip : w >= 640 ? 172 : 148;
        bool open = _side.Length > 0, away = open && w > 0 && w - nav - PaneDip < 280;
        var c = _body.ColumnDefinitions;
        c[0].Width = new GridLength(away ? 0 : nav);
        c[2].Width = new GridLength(open ? PaneDip : 0);
        _navScroll.Visibility = _navHair.Visibility = away ? Visibility.Collapsed : Visibility.Visible;
        _pane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Narrow(w, _root.ActualHeight);
    }

    // ---- opening and closing ----

    /// The button or key: the same one again closes it.
    void TogglePane(string mode) { if (_side == mode) ClosePane(); else OpenPane(mode); }

    /// Alt+Enter: what is chosen; with nothing chosen, the folder on show itself, like Properties in the menu of the page.
    void PropsKey()
    {
        string? here = Cur.Sel.Count == 0 && Cur.Kind == "folder" && !FilesModel.IsVirtual(Cur.Path) ? Cur.Path : null;
        if (here != null && !(_side == "properties" && _sideOver?.P == here)) OpenPane("properties", here);
        else TogglePane("properties");
    }

    /// `of`: something that is not a row (the folder on show, a place, a drive), until the selection moves.
    void OpenPane(string mode, string? of = null)
    {
        _side = mode;
        _sideOver = of == null ? null : new FileItem { N = NameOf(of), D = true, P = of };
        _sideOverSel = SelKey();
        PaneMarks();
        SideDraw();
    }

    void ClosePane()
    {
        if (_side.Length == 0) return;
        _side = "";
        SideClear();
        PaneMarks();
    }

    void PaneMarks()
    {
        _asPreview.Background = _side == "preview" ? B("LvBarFillOn") : null;
        _asProps.Background = _side == "properties" ? B("LvBarFillOn") : null;
        AutomationProperties.SetItemStatus(_asPreview.Child, _side == "preview" ? "on" : "off");
        AutomationProperties.SetItemStatus(_asProps.Child, _side == "properties" ? "on" : "off");
        SideLayout();
    }

    void SideSoon()
    {
        if (_side.Length == 0 || _sideQueued || _closing) return;
        _sideQueued = true;
        Again(_sideT ??= Once(120, () => { _sideQueued = false; if (_side.Length > 0 && _tabs.Count > 0) SideDraw(); }));
    }

    string SelKey() { var t = Cur; return $"{t.Id}|{t.Path}|{t.Sel.Count}|{(t.Sel.Count > 0 ? t.Arr.Shown[t.Sel.Indexes.First()].Id : "")}"; }

    /// Everything of the last answer: its job, its player, its pictures.
    void SideClear()
    {
        _sideRun++;
        _sideSig = "";
        if (_sizeJob is { } j && !_closing) _ = Call("cancel", new JsonObject { ["job"] = j });
        _sizeJob = null; _sizeText = _holdsText = null; _moreText = null; _paneIcon = null; _paneGlyph = null; _paneIconOf = null;
        StopMedia();
        _paneBody?.Children.Clear();
    }

    /// The picture's element lets go of the player first: closed under it, the element's own queued work fails on the window's thread, and that
    /// ends Mantle. Every step is taken, whatever became of the one before.
    void StopMedia()
    {
        var (el, p, src, f) = (_playerEl, _player, _playerSrc, _playing);
        var off = _playerOff.ToArray();
        _playerEl = null; _player = null; _playerSrc = null; _playing = null; _playerOff.Clear();
        if (el != null) Step("its picture", () => el.SetMediaPlayer(null));
        foreach (var o in off) Step("its events", o);
        if (p != null) { Step("pause", p.Pause); Step("its source", () => p.Source = null); }
        if (src != null) Step("the source", src.Dispose);
        if (p != null) Step("the player", p.Dispose);
        if (f != null) Step("the file", f.Dispose);

        void Step(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { Log($"the preview's player did not stop cleanly ({what}: {e.GetType().Name} {e.HResult:X8})"); }
        }
    }

    // ---- drawing ----

    void SideDraw()
    {
        var rows = Chosen();
        if (_sideOver != null && SelKey() != _sideOverSel) _sideOver = null;
        if (_sideOver != null) rows = new() { _sideOver };
        string sig = $"{_side}|{SelKey()}|{_showExt}|" + (rows.Count == 1 ? $"{rows[0].Id}|{(rows[0].D ? 0 : rows[0].M)}|{rows[0].S}|{(rows[0].D ? "" : FilesModel.TypeOf(rows[0], _types))}"
            : rows.Count == 0 ? Cur.Arr.Shown.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : rows.Sum(r => r.S).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (sig == _sideSig) return;
        SideClear();
        _sideSig = sig;
        _paneTitle.Text = _side == "preview" ? "Preview" : "Properties";
        _paneScroll.ChangeView(null, 0, null, true);
        if (_side == "preview") _ = Preview(rows, _sideRun); else _ = Props(rows, _sideRun);
    }

    bool Late(int run) => _closing || run != _sideRun;

    TextBlock Words(string words, double size = 12, string ink = "LvBarInk", string? id = null, bool semi = false)
    {
        var t = T(words, size, ink, semi);
        t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.IsTextSelectionEnabled = true; t.VerticalAlignment = VerticalAlignment.Top;
        t.SelectionHighlightColor = B(OwnedInk.AccentKey, .45);
        if (id != null) AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    void BigIcon(FileItem it)
    {
        double size = 64;
        var box = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 4) };
        var glyph = G(it.D ? GlyphOf(it.P ?? "") : "\uE8A5", 40, "LvBarInk3");
        box.Children.Add(glyph);
        var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        AutomationProperties.SetAccessibilityView(img, AccessibilityView.Raw);
        box.Children.Add(img);
        _paneBody.Children.Add(box);
        _paneIcon = img; _paneGlyph = glyph; _paneIconOf = it;
        PaneIcon();
    }

    /// Now, or when Windows has answered with it (IconsArrived). A drive keeps its drawn glyph.
    void PaneIcon()
    {
        if (_paneIcon == null || _paneIconOf == null || DriveOf(_paneIconOf.P) != null || FilesModel.IsVirtual(_paneIconOf.P)) return;
        if (_paneIcon.Source == null && IconOf(_paneIconOf, IconPx(64)) is { } src) { _paneIcon.Source = src; if (_paneGlyph != null) _paneGlyph.Visibility = Visibility.Collapsed; }
    }

    Drive? DriveOf(string? path) => path == null ? null : _drives.Find(d => FilesModel.SamePath(d.Path, path));

    /// Nothing to show: its icon, and why.
    void None(FileItem? it, string why)
    {
        if (it != null) BigIcon(it);
        var t = Words(why, 12.5, "LvBarInk2", "files-pane-note");
        t.TextAlignment = TextAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center;
        if (it == null) t.Margin = new Thickness(0, 24, 0, 0);
        _paneBody.Children.Add(t);
    }

    static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + (s[^1] is '.' or '!' or '?' ? "" : ".");

    // ---- Preview ----

    async Task Preview(List<FileItem> rows, int run)
    {
        if (rows.Count != 1) { None(null, rows.Count > 0 ? $"{FilesModel.Plural(rows.Count, "item")} selected" : FilesPane.PickOne); return; }
        var it = rows[0];
        _paneBody.Children.Add(Words(FilesModel.DisplayName(it.N, it.D, _showExt), 14, "LvBarInk", "files-pane-name", true));
        if (InBin) { None(it, FilesPane.BinHasNone); return; }
        var wait = Words(FilesPane.Loading, 12, "LvBarInk2", "files-pane-note");
        _paneBody.Children.Add(wait);
        var r = await Call("preview", new JsonObject { ["path"] = Cur.PathOf(it) });
        if (Late(run)) return;
        string? why = null;
        if (!r.Ok) why = FilesModel.PlainReason(r.Error);
        else
        {
            string kind = Str(r.Result, "kind") ?? "none", url = Str(r.Result, "url") ?? "";
            switch (kind)
            {
                case "image": why = await Picture(url, it.N, run); break;
                case "pdf": why = await Pdf(url, run); break;
                case "video" or "audio": why = await Media(url, kind, it, run); break;
                case "text": TextOf(r.Result); break;
                default: why = Str(r.Result, "why") ?? "no preview for this kind of file"; break;
            }
            if (Late(run)) return;
        }
        _paneBody.Children.Remove(wait);
        if (why != null) None(it, Sentence(why));
    }

    /// Opened so that a rename or a delete of the file is never in its way.
    static FileStream Peek(string url) => new(new Uri(url).LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    Border Framed(UIElement child) => new() { Child = child, CornerRadius = new CornerRadius(4), BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center };

    /// The picture, decoded no larger than the pane shows it, and never blown up. Null: drawn.
    async Task<string?> Picture(string url, string name, int run)
    {
        try
        {
            ImageSource src;
            double w = PaneInner;
            using var f = await Task.Run(() => Peek(url));
            using var s = f.AsRandomAccessStream();
            if (url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var svg = new SvgImageSource { RasterizePixelWidth = PaneInner * _scale };
                if (await svg.SetSourceAsync(s) != SvgImageSourceLoadStatus.Success) return "the image could not be decoded";
                src = svg;
            }
            else
            {
                var d = await BitmapDecoder.CreateAsync(s);
                uint wide = d.OrientedPixelWidth;
                w = Math.Min(PaneInner, Math.Max(1, wide / _scale));
                s.Seek(0);
                var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("files", new BitmapImage { DecodePixelWidth = (int)Math.Min(wide, Math.Ceiling(PaneInner * _scale)) });
                await bmp.SetSourceAsync(s);
                src = bmp;
            }
            if (Late(run)) return null;
            var img = new Image { Source = src, Stretch = Stretch.Uniform, MaxWidth = w };
            Named(img, name, "files-pane-picture");
            _paneBody.Children.Add(Framed(img));
            return null;
        }
        catch (Exception e) { Log($"preview: a picture did not decode ({e.GetType().Name})"); return FilesPreview.Lost(e) ?? "the image could not be decoded"; }
    }

    /// Windows' own PDF reader draws the pages, one after another, so the first is up at once.
    async Task<string?> Pdf(string url, int run)
    {
        int made = 0;
        try
        {
            using var f = await Task.Run(() => Peek(url));
            using var s = f.AsRandomAccessStream();
            var doc = await PdfDocument.LoadFromStreamAsync(s);
            uint n = doc.PageCount;
            for (uint i = 0; i < Math.Min(n, PdfMost); i++)
            {
                using var page = doc.GetPage(i);
                using var ms = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = (uint)Math.Ceiling(PaneInner * _scale) });
                if (Late(run)) return null;
                ms.Seek(0);
                var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("files", new BitmapImage());
                await bmp.SetSourceAsync(ms);
                if (Late(run)) return null;
                var img = new Image { Source = bmp, Width = PaneInner - 2, Stretch = Stretch.Uniform };
                Named(img, $"Page {i + 1} of {n}", $"files-pane-page-{i + 1}");
                _paneBody.Children.Add(Framed(img));
                made++;
            }
            if (n > PdfMost) _paneBody.Children.Add(Words($"Showing the first {PdfMost} of {FilesModel.FmtCount(n)} pages.", 12, "LvBarInk2", "files-pane-cut"));
            return n == 0 ? "the PDF has no pages" : null;
        }
        catch (Exception e)
        {
            Log($"preview: a PDF was not read past page {made} ({e.GetType().Name} {e.HResult:X8})");
            if (Late(run)) return null;
            if (made > 0) { _paneBody.Children.Add(Words("The rest of the PDF could not be read.", 12, "LvBarInk2", "files-pane-cut")); return null; }
            return (uint)e.HResult == 0x8007052B ? "the PDF is locked with a password; open it in its app" : FilesPreview.Lost(e) ?? "the PDF could not be read";
        }
    }

    static string Mime(string name, string kind) => FilesModel.ExtOf(name) switch
    {
        ".mkv" => "video/x-matroska", ".webm" => "video/webm", ".ogv" => "video/ogg", ".mov" => "video/quicktime", ".mp4" or ".m4v" => "video/mp4",
        ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".flac" => "audio/flac", ".m4a" => "audio/mp4", ".aac" => "audio/aac", ".weba" => "audio/webm", ".ogg" or ".oga" or ".opus" => "audio/ogg",
        _ => kind + "/*",
    };

    /// Plays nothing until its button is pressed, and never takes the keyboard's media keys. Those need the player's command manager off, and
    /// with it off Windows' own player controls no longer reach the player: so the row under the picture is ours.
    async Task<string?> Media(string url, string kind, FileItem it, int run)
    {
        string cannot = $"this {kind} format does not play here";
        try
        {
            var f = await Task.Run(() => Peek(url));
            if (Late(run)) { f.Dispose(); return null; }
            _playing = f;
            var p = _player = new MediaPlayer { AutoPlay = false, IsMuted = _ctx.Test };
            p.CommandManager.IsEnabled = false;
            var all = new StackPanel { Spacing = 8, Width = PaneInner };
            bool told = false;
            void Told(Exception e) { if (told) return; told = true; Log($"preview: the player did not do as asked ({e.GetType().Name} {e.HResult:X8})"); }
            void Fail()
            {
                if (Late(run) || !ReferenceEquals(_player, p)) return;
                try { StopMedia(); _paneBody.Children.Remove(all); None(it, Sentence(cannot)); }
                catch (Exception e) { Told(e); }
            }
            TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs> failed = (_, _) => _ctx.Dispatcher.PostUi("a preview did not play", Fail);
            p.MediaFailed += failed;
            _playerOff.Add(() => p.MediaFailed -= failed);
            if (kind == "video")
            {
                var el = _playerEl = new MediaPlayerElement { AreTransportControlsEnabled = false, AutoPlay = false, IsTabStop = false, Width = PaneInner, Height = 200 };
                Named(el, it.N, "files-pane-player");
                el.SetMediaPlayer(p);
                all.Children.Add(el);
            }
            all.Children.Add(PlayRow(p, run, Told, Fail));
            p.Source = _playerSrc = MediaSource.CreateFromStream(f.AsRandomAccessStream(), Mime(it.N, kind));
            _paneBody.Children.Add(all);
            return null;
        }
        catch (Exception e) { Log($"preview: no player ({e.GetType().Name})"); if (Late(run)) return null; StopMedia(); return FilesPreview.Lost(e) ?? cannot; }
    }

    /// Play, the line to seek on, the time and the sound. Grey until the file is open. `told` logs what the player threw, `fail` puts the
    /// pane's sentence in the row's place.
    Grid PlayRow(MediaPlayer p, int run, Action<Exception> told, Action fail)
    {
        var ses = p.PlaybackSession;
        bool on = false, drag = false;
        double dur = 0, at = 0;
        _playUi ??= new TaskUi(_ink.Dark, Log);
        var line = new PlayerSlider(_playUi) { IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        var time = T("", 12, "LvBarInk2");
        Named(line, "Position", "files-pane-seek");
        AutomationProperties.SetAutomationId(time, "files-pane-time");
        Button play = null!, mute = null!;

        void Say(Button b, string glyph, string word)
        {
            ((TextBlock)b.Content).Text = glyph;
            AutomationProperties.SetName(b, word); SetTip(b, word);
        }
        void Draw()
        {
            line.Max = dur; line.Value = dur > 0 ? at / dur : 0;
            time.Text = PlayerFormats.Clock(at) + " / " + PlayerFormats.Clock(dur > 0 ? dur : double.NaN);
        }
        void Sound() { if (p.IsMuted) Say(mute, "\uE74F", "Unmute"); else Say(mute, "\uE767", "Mute"); }
        void State(bool plays) { on = plays; if (on) Say(play, "\uE769", "Pause"); else Say(play, "\uE768", "Play"); }
        void Seek(double to) { at = Math.Clamp(to, 0, dur); ses.Position = TimeSpan.FromSeconds(at); Draw(); }
        // The player speaks on its own thread, and may do so once more after it was let go. What it throws here would end Mantle: the row stays as it is.
        void Tell(Action what) => _ctx.Dispatcher.PostUi("a preview's player", () =>
        {
            if (Late(run) || !ReferenceEquals(_player, p)) return;
            try { what(); } catch (Exception e) { told(e); }
        });
        // What a hand asked for and the player refused (its file or drive may be gone): the pane says so.
        void Ask(Action what)
        {
            if (!ReferenceEquals(_player, p)) return;
            try { what(); } catch (Exception e) { told(e); fail(); }
        }

        play = IconBtn("\uE768", "Play", "files-pane-play", () => Ask(() =>
        {
            if (on) p.Pause();
            else { if (dur > 0 && at >= dur - .05) Seek(0); p.Play(); }
            State(!on);
        }));
        play.IsEnabled = false;
        mute = IconBtn("\uE767", "Mute", "files-pane-mute", () => Ask(() => { p.IsMuted = !p.IsMuted; Sound(); }));

        void Carry(double f) { drag = true; at = f * dur; Draw(); }
        line.Down = Carry; line.Move = Carry;
        line.Up = () => { drag = false; Ask(() => Seek(at)); };
        line.Lost = () => { drag = false; Ask(() => { at = ses.Position.TotalSeconds; Draw(); }); };
        line.SetTo = f => Ask(() => Seek(f * dur));
        line.KeyDown += (_, e) =>
        {
            double? to = e.Key switch
            {
                global::Windows.System.VirtualKey.Left => at - 5, global::Windows.System.VirtualKey.Right => at + 5,
                global::Windows.System.VirtualKey.Home => 0, global::Windows.System.VirtualKey.End => dur, _ => null,
            };
            if (to is not { } t || !line.IsEnabled || !ReferenceEquals(_player, p)) return;
            e.Handled = true; Ask(() => Seek(t));
        };

        TypedEventHandler<MediaPlayer, object> opened = (_, _) => Tell(() => { dur = ses.NaturalDuration.TotalSeconds; play.IsEnabled = true; line.IsEnabled = dur > 0 && ses.CanSeek; Draw(); });
        TypedEventHandler<MediaPlayer, object> ended = (_, _) => Tell(() => { State(false); if (drag) return; at = dur; Draw(); });
        TypedEventHandler<MediaPlaybackSession, object> state = (_, _) => Tell(() => { var now = ses.PlaybackState; if (now is MediaPlaybackState.Playing or MediaPlaybackState.Paused) State(now == MediaPlaybackState.Playing); });
        TypedEventHandler<MediaPlaybackSession, object> moved = (_, _) => Tell(() => { if (drag) return; at = ses.Position.TotalSeconds; Draw(); });
        p.MediaOpened += opened; _playerOff.Add(() => p.MediaOpened -= opened);
        p.MediaEnded += ended; _playerOff.Add(() => p.MediaEnded -= ended);
        ses.PlaybackStateChanged += state; _playerOff.Add(() => ses.PlaybackStateChanged -= state);
        ses.PositionChanged += moved; _playerOff.Add(() => ses.PositionChanged -= moved);

        Sound(); Draw();
        var row = new Grid { ColumnSpacing = 6 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        int col = 0;
        foreach (var e in new FrameworkElement[] { play, line, time, mute }) { Grid.SetColumn(e, col++); row.Children.Add(e); }
        return row;
    }

    /// A page of text at a time: the next is laid out when the end of the last comes near.
    void TextOf(JsonElement r)
    {
        string text = Str(r, "text") ?? "";
        if (text.Length == 0) { _paneBody.Children.Add(Words("The file is empty.", 12, "LvBarInk2", "files-pane-empty")); return; }
        var box = new StackPanel { Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Background = B("LvBarSunk") };
        _paneBody.Children.Add(box);
        string? cut = Flag(r, "truncated") ? FilesPane.Cut(text.Length, Num(r, "size") ?? 0) : null;
        int at = 0;
        void Next()
        {
            int end = Math.Min(text.Length, at + TextChunk);
            if (end < text.Length)
            {
                int nl = text.LastIndexOf('\n', end - 1, end - at);
                if (nl > at) end = nl + 1; else if (char.IsHighSurrogate(text[end - 1])) end--;
            }
            string part = text[at..end];
            if (end < text.Length) part = part.TrimEnd('\n').TrimEnd('\r');  // the next block starts on its own line
            var t = Words(part, 12, "LvBarInk", box.Children.Count == 0 ? "files-pane-text" : null);
            t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            box.Children.Add(t);
            at = end;
            if (at < text.Length) return;
            _moreText = null;
            if (cut != null) _paneBody.Children.Add(Words(cut, 12, "LvBarInk2", "files-pane-cut"));
        }
        _moreText = Next;
        Next();
    }

    // ---- Properties ----

    async Task Props(List<FileItem> rows, int run)
    {
        if (rows.Count == 0) { None(null, FilesPane.NoneHere(Cur.Arr.Shown.Count)); return; }
        var it = rows[0];
        BigIcon(it);
        if (rows.Count > 1)
        {
            var (kind, sums) = FilesPane.Several(rows);
            PaneHead($"{FilesModel.Plural(rows.Count, "item")} selected", kind);
            Lines(sums);
            return;
        }
        string path = _sideOver != null ? it.P! : Cur.PathOf(it);
        var drive = DriveOf(path);
        PaneHead(drive?.Name ?? FilesModel.DisplayName(it.N, it.D, _showExt), drive != null ? "Drive" : FilesModel.IsVirtual(path) ? "Place" : FilesModel.TypeOf(it, _types));
        if (InBin && _sideOver == null) { Lines(FilesPane.Binned(it)); return; }
        if (drive != null) { Lines(FilesPane.Drive(drive.Path, drive.Fs, drive.Free, drive.Total, drive.Ready, drive.Why)); return; }
        if (FilesModel.IsVirtual(path)) { Lines(new() { new("Items", FilesModel.FmtCount(Cur.Arr.Shown.Count)) }); return; }

        var wait = Words("Reading\u2026", 12, "LvBarInk2", "files-pane-note");
        _paneBody.Children.Add(wait);
        var r = await Call("stat", new JsonObject { ["path"] = path });
        if (Late(run)) return;
        _paneBody.Children.Remove(wait);
        if (!r.Ok || !Flag(r.Result, "exists"))
        {
            Lines(new() { new("Location", FilesModel.ParentOf(path) ?? path), new("Problem", FilesModel.PlainReason(r.Ok ? "not there any more" : r.Error)) });
            return;
        }
        bool dir = Num(r.Result, "d") is > 0;
        long N(string k) => (long)(Num(r.Result, k) ?? 0);
        var made = Lines(FilesPane.One(Str(r.Result, "type") is { Length: > 0 } ty ? ty : FilesModel.TypeOf(it, _types), Str(r.Result, "location") ?? FilesModel.ParentOf(path), dir,
            N("s"), N("c"), N("m"), N("acc"), N("a"), Str(r.Result, "target")));
        if (!dir) { Checksum(path, run); return; }
        _sizeText = made["Size"]; _holdsText = made["Contains"];
        var s = await Call("size", new JsonObject { ["path"] = path });
        string? job = s.Ok ? Str(s.Result, "job") : null;
        if (Late(run)) { if (job != null && !_closing) _ = Call("cancel", new JsonObject { ["job"] = job }); return; }
        if (job == null) { _sizeText.Text = "Not counted. " + FilesModel.PlainReason(s.Error); _holdsText.Text = "\u2014"; return; }
        _sizeJob = job;
        if (Str(_sizeLast, "job") == job) SizeEvent(_sizeLast);             // a small folder is counted before its answer is here
    }

    void PaneHead(string name, string kind)
    {
        var n = Words(name, 14, "LvBarInk", "files-pane-name", true); n.TextAlignment = TextAlignment.Center;
        var k = Words(kind, 12, "LvBarInk2", "files-pane-kind"); k.TextAlignment = TextAlignment.Center;
        var s = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 6) };
        s.Children.Add(n); s.Children.Add(k);
        _paneBody.Children.Add(s);
    }

    Dictionary<string, TextBlock> Lines(List<PaneRow> rows)
    {
        var g = new Grid { RowSpacing = 8, ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var made = new Dictionary<string, TextBlock>();
        for (int i = 0; i < rows.Count; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = T(rows[i].Label, 12, "LvBarInk2");
            k.TextWrapping = TextWrapping.Wrap; k.VerticalAlignment = VerticalAlignment.Top;
            var v = Words(rows[i].Value, 12, rows[i].Label == "Problem" ? "LvBarWarn" : rows[i].Quiet ? "LvBarInk2" : "LvBarInk", "files-prop-" + rows[i].Label.ToLowerInvariant().Replace(' ', '-'));
            g.Children.Add(At(k, i)); g.Children.Add(At(v, i, 1));
            made[rows[i].Label] = v;
        }
        _paneBody.Children.Add(g);
        return made;
    }

    /// A folder being counted says so every quarter of a second.
    void SizeEvent(JsonElement e)
    {
        string? job = Str(e, "job");
        if (job == null) return;
        if (job != _sizeJob) { _sizeLast = e.Clone(); return; }
        if (_sizeText == null || _holdsText == null) return;
        bool done = Flag(e, "done");
        _sizeText.Text = FilesPane.FolderSize(Num(e, "bytes") ?? 0, done);
        _holdsText.Text = FilesPane.Contains(Num(e, "files") ?? 0, Num(e, "dirs") ?? 0, Num(e, "denied") ?? 0, Str(e, "error"));
        if (done) _sizeJob = null;
    }

    /// Nothing is read until it is asked for: a big file takes a while.
    void Checksum(string path, int run)
    {
        var words = new TextBlock { Text = FilesPane.Hashes.First(h => h.Key == _hash).Label, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        TextBlock said = Words(FilesPane.NotYet, 12, "LvBarInk2", "files-hash-out");
        Button pick = null!, go = null!;
        pick = Drops(words.Text, "files-hash-kind", () => FilesPane.Hashes.Select(h => (FilesMenuItem?)new FilesMenuItem(h.Label, () =>
        {
            _hash = h.Key;
            words.Text = h.Label;
            AutomationProperties.SetName(pick, h.Label);
            said.Text = FilesPane.NotYet; said.Foreground = B("LvBarInk2"); ToolTipService.SetToolTip(said, null);
        }, Checked: _hash == h.Key)).ToList());
        var face = (StackPanel)pick.Content;
        face.Children.RemoveAt(0); face.Children.Insert(0, words);
        go = PillBtn("Compute", "files-hash-go", async () =>
        {
            string kind = _hash;
            go.IsEnabled = false;
            said.Text = FilesPane.Reading; said.Foreground = B("LvBarInk2");
            var r = await Call("hash", new JsonObject { ["path"] = path, ["algo"] = kind });
            if (Late(run)) return;
            go.IsEnabled = true;
            if (!r.Ok)
            {
                if (Flag(r.Result, "cancelled")) { said.Text = FilesPane.NotYet; return; }
                said.Text = "Not computed. " + FilesModel.PlainReason(r.Error); said.Foreground = B("LvBarWarn");
                return;
            }
            if (kind != _hash) { said.Text = FilesPane.NotYet; return; }     // another kind was picked meanwhile
            said.Text = Str(r.Result, "hex") ?? ""; said.Foreground = B("LvBarInk");
            ToolTipService.SetToolTip(said, $"{FilesPane.Hashes.First(h => h.Key == kind).Label} of {FilesModel.FmtBytes(Num(r.Result, "bytes") ?? 0)} in {Num(r.Result, "ms") ?? 0:0} ms");
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(pick); row.Children.Add(go);
        var box = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(0, 12, 0, 0), BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(0, 1, 0, 0) };
        box.Children.Add(T("Checksum", 12, "LvBarInk", true)); box.Children.Add(row); box.Children.Add(said);
        _paneBody.Children.Add(box);
    }
}
