using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Commands;
using Mantle.Core.Features.Clips;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using static Mantle.App.Surfaces.Clips.ClipsUi;
using VirtualKey = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Clips;

// The viewer (CLIPS-086..107): one clip over the grid, its play head, the two trim handles, and what can be done with the clip;
// and the toast. One media player, made when a video opens and let go when the viewer closes, so no file is held open after.
// UI Automation / tests: clips.gal.view, .back .prev .next .title .meta .bigplay .play .time .seek .trimstart .trimend
// .triminfo .save .reset .copy .share .show .delete .note .bad
internal sealed partial class ClipsGallery
{
    const double Inset = 6, HandleW = 12;                       // the line is inset by half a handle, so neither hangs over an end

    Grid _viewer = null!, _stage = null!, _line = null!, _rowTrim = null!;
    Image _poster = null!;
    Button _bigPlay = null!, _play = null!, _prev = null!, _next = null!, _save = null!, _reset = null!, _del = null!, _toastUndo = null!;
    TextBlock _vTitle = null!, _vMeta = null!, _vTime = null!, _vInfo = null!, _vNote = null!, _vBad = null!, _playGlyph = null!, _toastText = null!;
    Border _toast = null!;
    ClipsRange _seek = null!, _ha = null!, _hb = null!;
    Border _range = null!;
    Rectangle _head = null!;
    MediaPlayer? _mp;
    MediaPlayerElement? _mpEl;
    DispatcherQueueTimer? _tickT, _toastT;
    string _view = "", _undo = "", _busyName = "", _deleting = "";
    double _dur, _a, _b, _pos;
    int _playSeq, _viewSeq, _toastSeq, _drag;                   // _drag: 0 none, 1 the play head, 2 / 3 the trim handles
    bool _busy, _opened, _playing, _viewLive;
    (string Name, int W, int H) _picture;                       // the open screenshot's own size

    static string ViewXaml()
    {
        string Act(string name, string word, string style = "Soft") => $"<Button x:Name='{name}' Style='{{StaticResource {style}}}' Height='32' Padding='14,0' Content='{word}'/>";
        string Icon(string name, string code) => $"<Button x:Name='{name}' Style='" + ClipsUi.Ref("Quiet") + $"' Width='32' Height='32'>{Glyph(code, "12", "LgInk")}</Button>";
        return "<Grid x:Name='Viewer' Grid.Row='1' Grid.RowSpan='2' Background='{ThemeResource LgFillStrong}' Visibility='Collapsed'>" +
            "<Grid.RowDefinitions><RowDefinition Height='48'/><RowDefinition Height='*'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>" +
            // which clip
            "<Grid Padding='12,0,12,0' ColumnSpacing='8'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" + Icon("Back", "E72B") +
            "<StackPanel Grid.Column='1' VerticalAlignment='Center'>" + Txt("VTitle", "14", "LgInk", "FontWeight='SemiBold' LineHeight='18' TextTrimming='CharacterEllipsis'") + Txt("VMeta", "11.5", "LgInk3", "LineHeight='16' TextTrimming='CharacterEllipsis'") + "</StackPanel>" +
            "<StackPanel Grid.Column='2' Orientation='Horizontal' Spacing='2' VerticalAlignment='Center'>" + Icon("Prev", "E70E") + Icon("Next", "E70D") + "</StackPanel></Grid>" +
            // the picture
            "<Grid x:Name='Stage' Grid.Row='1' Margin='16,0' CornerRadius='{ThemeResource LgRCorner}' Background='{ThemeResource LgGround}'><Image x:Name='Poster' Stretch='Uniform'/>" +
            "<Button x:Name='BigPlay' Style='" + ClipsUi.Ref("Round") + "' Width='60' Height='60' HorizontalAlignment='Center' VerticalAlignment='Center' IsTabStop='False'>" + Glyph("E768", "22", "LgInk") + "</Button></Grid>" +
            // the line, and what can be done
            "<StackPanel Grid.Row='2' Padding='16,10,16,14' Spacing='10'><Grid x:Name='RowTrim' ColumnSpacing='10'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
            "<Button x:Name='Play' Style='" + ClipsUi.Ref("Quiet") + "' Width='32' Height='32'>" + Glyph("E768", "14", "LgInk", "x:Name='PlayGlyph'") + "</Button>" +
            Txt("VTime", "12", "LgInk2", "Grid.Column='1' MinWidth='92' VerticalAlignment='Center'") + "<Grid x:Name='Line' Grid.Column='2' Height='34' Background='Transparent'/>" +
            Txt("VInfo", "12", "LgInk2", "Grid.Column='3' MinWidth='110' TextAlignment='Right' VerticalAlignment='Center'") + "</Grid>" +
            "<Grid ColumnSpacing='8'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
            "<StackPanel Orientation='Horizontal' Spacing='8'>" + Act("Save", "Save trimmed copy", "Main") + Act("Reset", "Reset", "Quiet") + "</StackPanel>" +
            "<StackPanel Grid.Column='2' Orientation='Horizontal' Spacing='8'>" + Act("Copy", "Copy") + Act("Share", "Share") + Act("Show", "Show in folder") + Act("Del", "Delete") + "</StackPanel></Grid>" +
            Txt("VNote", "12", "LgInk2", "TextWrapping='Wrap' Visibility='Collapsed'") + Txt("VBad", "12", "LgWarn", "TextWrapping='Wrap' Visibility='Collapsed'") + "</StackPanel></Grid>";
    }

    void MakeView()
    {
        _view = _undo = _busyName = _deleting = ""; _busy = _opened = _playing = _viewLive = false; _drag = 0;
        _viewer = _body.Named<Grid>("Viewer"); Id(_viewer, "clips.gal.view", "Clip"); _stage = _body.Named<Grid>("Stage"); _line = _body.Named<Grid>("Line"); _rowTrim = _body.Named<Grid>("RowTrim");
        _poster = _body.Named<Image>("Poster"); _bigPlay = _body.Named<Button>("BigPlay"); _play = _body.Named<Button>("Play"); _playGlyph = _body.Named<TextBlock>("PlayGlyph");
        _prev = _body.Named<Button>("Prev"); _next = _body.Named<Button>("Next"); _save = _body.Named<Button>("Save"); _reset = _body.Named<Button>("Reset"); _del = _body.Named<Button>("Del");
        _vTitle = _body.Named<TextBlock>("VTitle"); _vMeta = _body.Named<TextBlock>("VMeta"); _vTime = _body.Named<TextBlock>("VTime"); _vInfo = _body.Named<TextBlock>("VInfo"); _vNote = _body.Named<TextBlock>("VNote"); _vBad = _body.Named<TextBlock>("VBad");
        _toast = _body.Named<Border>("Toast"); _toastText = _body.Named<TextBlock>("ToastText"); _toastUndo = _body.Named<Button>("ToastUndo");
        Button back = _body.Named<Button>("Back"), copy = _body.Named<Button>("Copy"), share = _body.Named<Button>("Share"), show = _body.Named<Button>("Show");

        Id(back, "clips.gal.back", "Back", "Back (Esc)"); Id(_prev, "clips.gal.prev", "Newer", "Newer (Page Up)"); Id(_next, "clips.gal.next", "Older", "Older (Page Down)");
        Id(_vTitle, "clips.gal.title"); Id(_vMeta, "clips.gal.meta"); Id(_vTime, "clips.gal.time"); Id(_vInfo, "clips.gal.triminfo"); Id(_vNote, "clips.gal.note"); Id(_vBad, "clips.gal.bad");
        Id(_bigPlay, "clips.gal.bigplay", "Play", "Play (Space)"); Id(_play, "clips.gal.play", "Play", "Play (Space)");
        Id(_save, "clips.gal.save", "Save trimmed copy", "Save the part between the handles as a NEW file (Enter); the original is kept");
        Id(_reset, "clips.gal.reset", "Reset", "Put the handles back at the ends");
        Id(copy, "clips.gal.copy", "Copy", "Copy the file, to paste into Discord or a chat (Ctrl+C)"); Id(share, "clips.gal.share", "Share", "Windows' share sheet");
        Id(show, "clips.gal.show", "Show in folder", "Open the Captures folder"); Id(_del, "clips.gal.delete", "Delete", "Move it to the Recycle Bin, with Undo (Delete)");
        Id(_toastText, "clips.gal.toast"); Id(_toastUndo, "clips.gal.undo", "Undo", "Undo (Ctrl+Z)");
        AutomationProperties.SetLiveSetting(_vNote, AutomationLiveSetting.Polite); AutomationProperties.SetLiveSetting(_vBad, AutomationLiveSetting.Assertive); AutomationProperties.SetLiveSetting(_toastText, AutomationLiveSetting.Polite);

        back.Click += (_, _) => CloseView(focus: true);
        _prev.Click += (_, _) => Step(-1); _next.Click += (_, _) => Step(1);
        _bigPlay.Click += (_, _) => PlayPause(); _play.Click += (_, _) => PlayPause();
        _stage.Tapped += (_, e) => { if (!Inside(e.OriginalSource, _bigPlay)) PlayPause(); };
        _save.Click += (_, _) => _ = SaveAsync();
        _reset.Click += (_, _) => { _a = 0; _b = _dur; DrawTrim(); _play.Focus(FocusState.Programmatic); };
        copy.Click += (_, _) => _ = CopyAsync(_view);
        share.Click += (_, _) => _ = ShareAsync(_view);
        show.Click += (_, _) => _ = FolderAsync();
        _del.Click += (_, _) => _ = DeleteAsync(_view);
        _toastUndo.Click += (_, _) => _ = UndoAsync();
        MakeLine();
    }

    static bool Inside(object? el, DependencyObject of)
    {
        for (var d = el as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d)) if (ReferenceEquals(d, of)) return true;
        return false;
    }

    // ---- open, step, close -----------------------------------------------------------------------------------------------------

    void OpenView(string name, FrameworkElement? from)
    {
        if (!_index.TryGetValue(name, out int i)) return;
        Windows.Foundation.Rect? box = null;
        if (from is { ActualWidth: > 0 }) box = from.TransformToVisual(_body).TransformBounds(new(0, 0, from.ActualWidth, from.ActualHeight));
        ScrubEnd(); _scrubT?.Stop();
        StopPlayer();
        _viewSeq++;
        bool first = _view.Length == 0;
        Clip c = _clips[i];
        _view = name; _viewLive = Live(c);
        Select(name, focus: false);
        _dur = c.Ms; _a = 0; _b = c.Ms; _pos = 0;
        _rowTrim.Visibility = _save.Visibility = If(c.Video);
        Note("");
        _poster.Source = null; _poster.Visibility = Visibility.Visible;
        DrawViewHead();
        DrawTrim();
        if (first) {
            _viewer.Visibility = Visibility.Visible; _viewer.IsHitTestVisible = true;
            _scroll.IsEnabled = false;                          // the viewer is modal: Tab does not wander into the grid under it
            _scroll.Opacity = 0;                                // the viewer is glass: the cards would show through it
            _viewer.UpdateLayout();
            LevitateMotion.Play(_viewer, new[] { new Track("opacity", 0, 1, LevitateMotion.Reduced() ? 120 : 160, 0, LevitateTokens.Ease) });
            if (box is { } r && !LevitateMotion.Reduced()) LevitateMotion.Morph(_stage, r, _stage.TransformToVisual(_body).TransformBounds(new(0, 0, _stage.ActualWidth, _stage.ActualHeight)));
            (c.Video ? _play : _body.Named<Button>("Back")).Focus(FocusState.Programmatic);
        }
        if (!c.Video) { ShowPicture(c); return; }
        if (_thumbs.TryGetValue(name, out var t) && t.Path is { } path) _poster.Source = PictureFile.Open(path);
        if (_viewLive) Note("This clip is still recording. It can be played and trimmed here once it stops.");
        else _ = StartPlayer(c);
    }

    /// Its words and what can be done with it now; also after the list was read again.
    void DrawViewHead()
    {
        if (!_index.TryGetValue(_view, out int i)) return;
        Clip c = _clips[i];
        bool live = Live(c), was = _viewLive;
        _viewLive = live;
        if (c.W <= 0 && _picture.Name == c.Name) c = c with { W = _picture.W, H = _picture.H };
        _vTitle.Text = c.Title;
        _vMeta.Text = string.Join(" · ", new[] { Day(c.At) + ", " + Time(c.At), live ? "Recording" : c.Video && c.Ms > 0 ? Clock(c.Ms) : "", c.W > 0 && c.H > 0 ? c.W + "×" + c.H : "", c.Size }.Where(x => x.Length > 0));
        _prev.IsEnabled = i > 0; _next.IsEnabled = i < _clips.Count - 1;
        _del.IsEnabled = !live;
        DrawTrim();
        if (was && !live && _mp == null) OpenView(_view, null);  // it stopped recording while it was open: now it plays
    }

    void Step(int d)
    {
        if (_index.TryGetValue(_view, out int i) && i + d >= 0 && i + d < _clips.Count) OpenView(_clips[i + d].Name, null);
    }

    void CloseView(bool focus)
    {
        if (_view.Length == 0) return;
        string was = _view;
        StopPlayer();
        _view = ""; _drag = 0;
        _scroll.IsEnabled = true; _scroll.Opacity = 1;
        _viewer.IsHitTestVisible = false;
        int seq = ++_viewSeq;
        Window? win = _win;
        LevitateMotion.Play(_viewer, new[] { new Track("opacity", 1, 0, 120, 0, LevitateTokens.Ease) }, () => {
            if (seq != _viewSeq || !ReferenceEquals(win, _win)) return;
            _viewer.Visibility = Visibility.Collapsed; _poster.Source = null;
        });
        if (_index.ContainsKey(was)) Select(was, focus);
        else if (focus) { if (_sel.Length > 0) Select(_sel, focus: true); else _scroll.Focus(FocusState.Programmatic); }
    }

    void StopView()
    {
        StopPlayer();
        _toastT?.Stop();
        _view = _undo = ""; _busy = false; _drag = 0; _viewSeq++; _toastSeq++;
        if (_poster != null) _poster.Source = null;
    }

    async void ShowPicture(Clip c)
    {
        int seq = _viewSeq;
        AutomationProperties.SetItemStatus(_vTitle, "");
        string why;
        try {
            var bmp = new BitmapImage();
            await PictureFile.Read(bmp, c.Path);
            if (seq != _viewSeq || _win == null || _closing) return;
            _poster.Source = bmp;
            _picture = (c.Name, bmp.PixelWidth, bmp.PixelHeight);   // the list does not open every picture for its size; here it is known
            DrawViewHead();
            AutomationProperties.SetItemStatus(_vTitle, "picture");
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException || Caught(e)) { why = Unread(e); }
        if (seq == _viewSeq && _win != null && !_closing) Note($"This screenshot cannot be shown here ({why}). Show in folder opens it with Windows.", bad: true);
    }

    static string Unread(Exception e) => e is UnauthorizedAccessException || e is IOException ? ClipsWords.Of(e) : "it is not a picture Windows can read";

    /// Under the buttons: what is going on, or (in the warning ink) what did not work and why.
    void Note(string text, bool bad = false)
    {
        _vNote.Text = bad ? "" : text; _vBad.Text = bad ? text : "";
        _vNote.Visibility = If(!bad && text.Length > 0); _vBad.Visibility = If(bad && text.Length > 0);
    }

    // ---- playing ---------------------------------------------------------------------------------------------------------------

    static MediaPlayer Player(bool muted)
    {
        var p = new MediaPlayer { AutoPlay = false, IsMuted = muted };
        p.CommandManager.IsEnabled = false;                     // it never shows in Windows' media controls or takes the media keys
        return p;
    }

    static void LetGo(ref MediaPlayer? p)
    {
        if (p is not { } was) return;
        p = null;
        try {
            was.Pause();
            var src = was.Source as MediaSource;
            was.Source = null;
            src?.Dispose();                                     // the file is free again: it can be deleted
            was.Dispose();
        }
        catch (Exception e) when (Caught(e)) { }
    }

    async Task StartPlayer(Clip c)
    {
        int seq = ++_playSeq;
        try {
            StorageFile f = await StorageFile.GetFileFromPathAsync(c.Path);
            if (seq != _playSeq || _win == null || _closing) return;
            MediaPlayer p = Player(muted: _ctx.Test);
            p.MediaOpened += (s, _) => _ctx.Dispatcher.PostUi("a clip opened", () => { if (seq == _playSeq) Opened(s); });
            p.MediaEnded += (_, _) => _ctx.Dispatcher.PostUi("a clip ended", () => { if (seq == _playSeq) { Pause(); _pos = _dur; DrawTime(); } });
            p.MediaFailed += (_, a) => {
                string code = $"{a.Error}, 0x{(a.ExtendedErrorCode?.HResult ?? 0):X8}";
                string why = a.Error switch {
                    MediaPlayerError.SourceNotSupported => "it is damaged, or made in a way Windows cannot play",
                    MediaPlayerError.DecodingError => "part of it is damaged",
                    _ => "Windows stopped playing it and gave no reason",
                };
                _ctx.Dispatcher.PostUi("a clip did not play", () => { if (seq == _playSeq) Failed(why, code); });
            };
            _mp = p;
            _mpEl = new MediaPlayerElement { AreTransportControlsEnabled = false, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            _mpEl.SetMediaPlayer(p);
            _stage.Children.Insert(0, _mpEl);                   // under the poster and the big button
            p.Source = MediaSource.CreateFromStorageFile(f);
        }
        catch (Exception e) when (Caught(e) || e is IOException or UnauthorizedAccessException) {
            if (seq == _playSeq) Failed(e is FileNotFoundException ? "the file is not there any more" : e is UnauthorizedAccessException ? "Windows does not let it be read" : "Windows could not open it", $"0x{e.HResult:X8}");
        }
    }

    void Opened(MediaPlayer p)
    {
        _opened = true;
        double real = p.PlaybackSession.NaturalDuration.TotalMilliseconds;
        if (real > 0) { bool whole = _b >= _dur - 50; _dur = real; if (whole || _b > real) _b = real; }
        if (_pos > 0) p.PlaybackSession.Position = TimeSpan.FromMilliseconds(_pos);
        DrawTrim();
        if (_again) { _again = false; PlayPause(); }
    }

    void Failed(string why, string code)
    {
        bool opened = _opened;
        StopPlayer();
        _poster.Visibility = Visibility.Visible;                // the player and its picture are gone: never an empty stage
        _refused = opened;
        Note(opened ? $"It did not play ({why})." : $"This clip cannot be played here ({why}). Show in folder opens it with Windows.", bad: true);
        DrawTime();
        _ctx.Log.Line($"a clip did not play: {why} ({code})");
    }

    bool _refused, _again;                                      // it was open and stopped working: Play opens it anew, then plays
    bool _testRefused;

    /// A test's first Play is refused with these words: no file made up by a test opens and then fails for certain.
    string? TestRefusal()
    {
        if (!_ctx.Test || _testRefused) return null;
        _testRefused = true;
        return Environment.GetEnvironmentVariable("MANTLE_CLIPS_TEST_PLAYWHY") is { Length: > 0 } words ? words : null;
    }

    void StopPlayer()
    {
        _playSeq++;
        _tickT?.Stop();
        _playing = _opened = _refused = _again = false;
        if (_mpEl is { } el) { el.SetMediaPlayer(null); _stage.Children.Remove(el); }
        _mpEl = null;
        LetGo(ref _mp);
    }

    bool Changed => _dur > 0 && (_a > 50 || _b < _dur - 50);

    void PlayPause()
    {
        if (_playing) { Pause(); return; }
        if (_mp is not { } p) {                                 // a screenshot, a live clip, or one whose note says why not
            if (!_refused || !_index.TryGetValue(_view, out int i)) return;
            _refused = false; _again = true;
            Note("");
            _ = StartPlayer(_clips[i]);
            return;
        }
        if (TestRefusal() is { } no) { Failed(no, "test"); return; }
        if (Changed ? _pos < _a - 20 || _pos >= _b - 50 : _dur > 0 && _pos >= _dur - 50) Seek(_a);
        _playing = true;
        _poster.Visibility = Visibility.Collapsed;
        p.Play();
        _tickT ??= ClipsUi.Timer(_ctx, 40, Tick);
        _tickT.Start();
        DrawTime();
    }

    void Pause()
    {
        _tickT?.Stop();
        _playing = false;
        _mp?.Pause();
        DrawTime();
    }

    /// Runs only while a clip plays.
    void Tick()
    {
        if (!_playing || _mp is not { } p) return;
        _pos = p.PlaybackSession.Position.TotalMilliseconds;
        if (Changed && _pos >= _b) { Pause(); Seek(_b); return; }
        DrawTime();
        _tickT!.Start();
    }

    void Seek(double ms)
    {
        _pos = Math.Clamp(ms, 0, Math.Max(0, _dur));
        if (_mp is { } p) { _poster.Visibility = Visibility.Collapsed; p.PlaybackSession.Position = TimeSpan.FromMilliseconds(_pos); }
        DrawTime();
    }

    void DrawTime()
    {
        _vTime.Text = Clock(_pos) + " / " + Clock(_dur);
        string word = _playing ? "Pause" : "Play";
        if (_playGlyph.Tag as string != word) {                 // this runs 25 times a second while a clip plays
            _playGlyph.Tag = word;
            _playGlyph.Text = _playing ? "\uE769" : "\uE768";
            AutomationProperties.SetName(_play, word); Tip(_play, word + " (Space)");
        }
        _bigPlay.Visibility = If(!_playing && _mp != null);
        _seek.Value = _pos; _seek.Max = _dur;
        AutomationProperties.SetItemStatus(_seek, Clock(_pos, tenths: true));
        ((TranslateTransform)_head.RenderTransform).X = X(_pos) - 1;
    }

    // ---- the line and the trim -------------------------------------------------------------------------------------------------

    const string PieceXaml = "<Grid " + ClipsUi.Ns + "><Border Height='10' Margin='6,0' VerticalAlignment='Center' CornerRadius='5' Background='{ThemeResource LgSunk}'/>" +
        "<Border x:Name='Range' Height='10' HorizontalAlignment='Left' VerticalAlignment='Center' CornerRadius='5' Background='{ThemeResource LgAccSoft}' BorderBrush='{ThemeResource LgAcc}' BorderThickness='1.5'><Border.RenderTransform><TranslateTransform/></Border.RenderTransform></Border>" +
        "<Rectangle x:Name='Head' Width='2' Height='22' HorizontalAlignment='Left' VerticalAlignment='Center' Fill='{ThemeResource LgInk}'><Rectangle.RenderTransform><TranslateTransform/></Rectangle.RenderTransform></Rectangle></Grid>";

    void MakeLine()
    {
        var pieces = (Grid)Microsoft.UI.Xaml.Markup.XamlReader.Load(PieceXaml);
        _range = pieces.Named<Border>("Range"); _head = pieces.Named<Rectangle>("Head");
        _seek = new ClipsRange { Set = Seek };
        _seek.Children.Add(pieces);
        _ha = Handle(v => SetTrim(2, v)); _hb = Handle(v => SetTrim(3, v));
        Id(_seek, "clips.gal.seek", "Play head");
        Id(_ha, "clips.gal.trimstart", "Trim start", "Trim start (I)"); Id(_hb, "clips.gal.trimend", "Trim end", "Trim end (O)");
        _line.Children.Add(_seek); _line.Children.Add(_ha); _line.Children.Add(_hb);
        _line.SizeChanged += (_, _) => DrawTrim();
        _line.PointerPressed += (_, e) => {
            if (_dur <= 0 || _viewLive) return;
            double x = e.GetCurrentPoint(_line).Position.X, da = Math.Abs(x - X(_a)), db = Math.Abs(x - X(_b));
            _drag = Math.Min(da, db) > 10 ? 1 : da < db || (da == db && x < X(_a)) ? 2 : 3;
            if (!_line.CapturePointer(e.Pointer)) { _drag = 0; return; }
            if (_drag == 1) Seek(Ms(x)); else (_drag == 2 ? _ha : _hb).Focus(FocusState.Pointer);
            e.Handled = true;
        };
        void Moved(PointerRoutedEventArgs e)
        {
            double ms = Ms(e.GetCurrentPoint(_line).Position.X);
            if (_drag == 1) Seek(ms); else SetTrim(_drag, ms);
        }
        _line.PointerMoved += (_, e) => { if (_drag > 0) Moved(e); };
        _line.PointerReleased += (_, e) => {
            if (_drag > 0) Moved(e);                            // a quick drag can end where no move was told
            _drag = 0;
            _line.ReleasePointerCapture(e.Pointer);
        };
        _line.PointerCaptureLost += (_, _) => _drag = 0;
    }

    static ClipsRange Handle(Action<double> set)
    {
        var h = new ClipsRange { Set = set, Width = HandleW, Height = 20, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = true, UseSystemFocusVisuals = true, RenderTransform = new TranslateTransform() };
        h.Children.Add((UIElement)Microsoft.UI.Xaml.Markup.XamlReader.Load($"<Border {Ns} CornerRadius='4' Background='{{ThemeResource LgAcc}}'><Border Width='2' Height='8' CornerRadius='1' Background='{{ThemeResource LgAccOn}}' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>"));
        return h;
    }

    double Span => Math.Max(1, _line.ActualWidth - 2 * Inset);
    double X(double ms) => Inset + (_dur > 0 ? Math.Clamp(ms / _dur, 0, 1) : 0) * Span;
    double Ms(double x) => Math.Clamp((x - Inset) / Span, 0, 1) * _dur;

    /// Moves one handle; the play head goes with it, so the picture is the frame it will cut at.
    void SetTrim(int which, double ms)
    {
        if (_dur <= 0 || _viewLive) return;
        double gap = Math.Min(500, _dur / 4);
        if (which == 2) _a = Math.Clamp(ms, 0, Math.Max(0, _b - gap)); else _b = Math.Clamp(ms, Math.Min(_dur, _a + gap), _dur);
        if (_playing) Pause();
        Seek(which == 2 ? _a : _b);
        DrawTrim();
    }

    void DrawTrim()
    {
        double xa = X(_a), xb = X(_dur > 0 ? _b : 0);
        bool can = _dur > 0 && !_viewLive;
        ((TranslateTransform)_ha.RenderTransform).X = xa - HandleW / 2; ((TranslateTransform)_hb.RenderTransform).X = xb - HandleW / 2;
        ((TranslateTransform)_range.RenderTransform).X = xa; _range.Width = Math.Max(0, xb - xa);
        _ha.Visibility = _hb.Visibility = _range.Visibility = If(can);
        _ha.Value = _a; _hb.Value = _b; _ha.Max = _hb.Max = _dur;
        AutomationProperties.SetItemStatus(_ha, Clock(_a, tenths: true)); AutomationProperties.SetItemStatus(_hb, Clock(_b, tenths: true));
        _vInfo.Text = can ? $"{Clock(_a, tenths: true)} – {Clock(_b, tenths: true)} ({Clock(_b - _a, tenths: true)})" : "";
        _save.IsEnabled = Changed && !_busy && !_viewLive;
        _reset.Visibility = If(Changed && _rowTrim.Visibility == Visibility.Visible);
        if (!_busy) _save.Content = "Save trimmed copy";
        DrawTime();
    }

    async Task SaveAsync()
    {
        if (!_save.IsEnabled || _busy || _view.Length == 0) return;
        string name = _view; double a = _a; Window? win = _win;
        _busy = true; _busyName = name;
        Pause(); Note("");
        _save.Content = "Saving…"; _save.IsEnabled = false;
        CommandResult r = await _ctx.CallAsync("clips.trim", new JsonObject { ["name"] = name, ["startMs"] = Math.Round(a), ["endMs"] = Math.Round(_b) });
        if (!ReferenceEquals(win, _win) || _closing) return;
        _busy = false; _busyName = "";
        DrawTrim();
        if (!r.Ok) {
            string why = Why(r);
            string said = Sentence(why == "no reason given" ? "the trim did not work" : why);
            if (_view == name) Note(said, bad: true); else Toast("The trimmed copy was not saved: " + said);
            return;
        }
        if (_view == name) Note("");
        string made = Str(r.Result, "name"), recode = Str(r.Result, "why");
        double at = Num(r.Result, "startMs", a);
        Toast($"Saved “{made}” (" + (Yes(r.Result, "reencoded") ? "re-encoded by Windows, because " + (recode.Length > 0 ? Bare(recode) : "the clip could not be cut as it is")
            : "no quality lost" + (Math.Abs(at - a) > 50 ? "; it starts at the keyframe at " + Clock(at, tenths: true) : "")) + "). The original is kept.");
        if (_view == name && made.Length > 0) _want = made;
        await LoadAsync();
    }

    /// clips.encoding: how far Windows' encoder is, for the clip this window is trimming.
    public void OnEncoding(double pct)
    {
        if (_win == null || !_busy || _view != _busyName) return;
        _save.Content = pct >= 0 ? $"Re-encoding {pct:0}%" : "Re-encoding…";
        Note("This clip cannot be cut without re-encoding, so Windows’ encoder is making the new file.");
    }

    // ---- what can be done with a clip ------------------------------------------------------------------------------------------

    static JsonObject ByName(string name) => new() { ["name"] = name };

    async Task CopyAsync(string name)
    {
        if (name.Length == 0) return;
        CommandResult r = await _ctx.CallAsync("clips.copy", ByName(name));
        Toast(r.Ok ? "Copied. Paste it into Discord or a chat." : $"Not copied: {Bare(Why(r))}.");
    }

    async Task ShareAsync(string name)
    {
        CommandResult r = await _ctx.CallAsync("clips.share", ByName(name));
        if (!r.Ok) Toast($"The share sheet did not open: {Bare(Why(r))}.");
    }

    async Task FolderAsync()
    {
        CommandResult r = await _ctx.CallAsync("clips.folder");
        if (!r.Ok) Toast($"The folder did not open: {Bare(Why(r))}.");
    }

    async Task DeleteAsync(string name)
    {
        if (_deleting.Length > 0 || !_index.TryGetValue(name, out int i)) return;
        Clip c = _clips[i];
        if (Live(c)) { Toast("Not deleted: that clip is still recording."); return; }
        if (_busy && _busyName == name) { Toast("Not deleted: its trimmed copy is still being saved."); return; }
        string next = i + 1 < _clips.Count ? _clips[i + 1].Name : i > 0 ? _clips[i - 1].Name : "";
        Window? win = _win;
        _deleting = name;
        if (_view == name) { StopPlayer(); DrawTime(); }        // the player holds the file open
        ScrubEnd();
        CommandResult r = await _ctx.CallAsync("clips.delete", ByName(name));
        if (!ReferenceEquals(win, _win) || _closing) return;
        _deleting = "";
        if (!r.Ok) {
            Toast($"Not deleted: {Bare(Why(r))}.");
            if (_view == name) OpenView(name, null);
            return;
        }
        Toast($"Moved “{c.Title}” to the Recycle Bin.", Str(r.Result, "undo"));
        bool there = next.Length > 0 && _index.ContainsKey(next);
        if (_view == name) { if (there) OpenView(next, null); else CloseView(focus: false); }
        else if (there && _sel == name) Select(next, focus: _view.Length == 0);
        await LoadAsync();
    }

    async Task UndoAsync()
    {
        string token = _undo;
        if (token.Length == 0) return;
        HideToast();
        CommandResult r = await _ctx.CallAsync("clips.undo", new JsonObject { ["token"] = token });
        if (_win == null || _closing) return;
        if (!r.Ok) {                                            // still in the bin: Undo is offered again, unless there is nothing left to bring back
            string why = Bare(Why(r));
            Toast($"Not restored: {why}.", why == ClipsEngine.NoUndo ? "" : token);
            return;
        }
        string name = Str(r.Result, "name");
        await LoadAsync();
        if (_win != null && !_closing && _view.Length == 0 && _index.ContainsKey(name)) Select(name, focus: true);
    }

    // ---- the toast: one at a time, 4.5 s, or 8 s with Undo (CLIPS-106) ---------------------------------------------------------

    void Toast(string text, string undo = "")
    {
        if (_win == null || _closing) return;
        _undo = undo;
        _toastText.Text = text;
        _toastUndo.Visibility = If(undo.Length > 0);
        _toast.Visibility = Visibility.Visible;
        _toastSeq++;
        LevitateMotion.Play(_toast, new[] { new Track("opacity", 0, 1, 180, 0, LevitateTokens.Ease), new Track("translateY", 12, 0, 320, 0, LevitateTokens.EaseLift) });
        _toastT ??= ClipsUi.Timer(_ctx, 4500, HideToast);
        _toastT.Stop();
        _toastT.Interval = TimeSpan.FromMilliseconds(undo.Length > 0 ? 8000 : 4500);
        _toastT.Start();
    }

    void HideToast()
    {
        _toastT?.Stop();
        _undo = "";
        if (_win is not { } win || _closing) return;
        if (_panel?.XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), _toastUndo)) {
            if (_view.Length > 0) _play.Focus(FocusState.Programmatic); else if (_sel.Length > 0) Select(_sel, focus: true);
        }
        int seq = ++_toastSeq;
        LevitateMotion.Play(_toast, new[] { new Track("opacity", 1, 0, 140, 0, LevitateTokens.Ease) }, () => { if (seq == _toastSeq && ReferenceEquals(win, _win)) _toast.Visibility = Visibility.Collapsed; });
    }

    // ---- keys ------------------------------------------------------------------------------------------------------------------

    bool ViewKey(VirtualKey k, bool shift, DependencyObject? focus)
    {
        bool other = focus is ButtonBase && !ReferenceEquals(focus, _play) && !ReferenceEquals(focus, _bigPlay);
        int handle = ReferenceEquals(focus, _ha) ? 2 : ReferenceEquals(focus, _hb) ? 3 : 0;
        bool video = _rowTrim.Visibility == Visibility.Visible;
        switch (k) {
            case VirtualKey.Escape: CloseView(focus: true); return true;
            case VirtualKey.PageUp: Step(-1); return true;
            case VirtualKey.PageDown: Step(1); return true;
            case VirtualKey.Delete: _ = DeleteAsync(_view); return true;
            case VirtualKey.F5: _ = LoadAsync(); return true;
            // that button's own press; one that only has the focus from a mouse click leaves Space to the clip
            case VirtualKey.Enter when other: return false;
            case VirtualKey.Space when other && !(video && ((ButtonBase)focus!).FocusState == FocusState.Pointer): return false;
        }
        if (!video) return false;
        switch (k) {
            case VirtualKey.Space: case VirtualKey.K: PlayPause(); return true;
            case VirtualKey.Enter: _ = SaveAsync(); return true;
            case VirtualKey.Left: case VirtualKey.Right:
                double by = k == VirtualKey.Left ? -1 : 1;
                if (handle > 0) SetTrim(handle, (handle == 2 ? _a : _b) + by * (shift ? 100 : 1000)); else Seek(_pos + by * 5000);
                return true;
            case VirtualKey.I: SetTrim(2, _pos); return true;
            case VirtualKey.O: SetTrim(3, _pos); return true;
            case (VirtualKey)188: case (VirtualKey)190:         // , and .
                Pause(); Seek(_pos + (k == (VirtualKey)188 ? -1000 : 1000) / 30.0); return true;
            default: return false;
        }
    }
}
