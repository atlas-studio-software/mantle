using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;

namespace Mantle.App.Surfaces.Player;

/// <summary>What the middle shows: the picture or the cover of what plays, Music, Videos, Playlists and the queue. A page is made the first time it is opened.</summary>
internal sealed partial class PlayerWindow
{
    TaskUi _sui = null!;                                                     // the stage's inks: white while a picture is on it
    Grid _pages = null!, _now = null!, _cover = null!;
    LauncherGrid _stage = null!;
    MediaPlayerElement? _el;
    MediaPlayer? _picture;
    Border _cue = null!, _coverArt = null!;
    TextBlock _cueT = null!, _c1 = null!, _c2 = null!, _c3 = null!;
    Image _coverI = null!;
    StackPanel _words = null!;
    TaskButton _big = null!;
    Empty _none = null!;
    StackPanel? _cant;
    CantPlay? _cantShown;
    PlayerTiles? _tiles;
    PlayerView? _shown;
    readonly Dictionary<PlayerView, Grid> _made = new();
    bool _roomNarrow;

    void BuildViews()
    {
        _pages = new Grid();
        _main.Child = _pages;
        BuildNow();
        _pages.Children.Add(_now);
    }

    // ---- now playing ----

    void BuildNow()
    {
        _stage = new LauncherGrid(AutomationControlType.Pane) { Background = _ui.B("") };
        TaskUi.Named(_stage, "Now playing", "player.stage");
        _cover = new Grid { Padding = new Thickness(36), ColumnSpacing = 36, RowSpacing = 20, MaxWidth = 920, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var c in new[] { AutoCol(), Star(1) }) _cover.ColumnDefinitions.Add(c);
        _cover.RowDefinitions.Add(AutoRow()); _cover.RowDefinitions.Add(AutoRow());
        _coverI = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _coverArt = new Border { CornerRadius = new CornerRadius(16), Background = _sui.B("LvBarFillHover"), BorderBrush = _sui.B("LvBarHair"), BorderThickness = new Thickness(1), Child = new Grid { Children = { Icon(_sui, "music", 72, "LvBarInk3"), _coverI } } };
        _cover.Children.Add(_coverArt);
        _words = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _c1 = _sui.T("", 30, semi: true, wrap: true); _c1.FontFamily = TaskUi.Display; _c1.MaxLines = 3; _c1.TextTrimming = TextTrimming.CharacterEllipsis;
        _c2 = _sui.T("", 16, "LvBarInk2", wrap: true); _c2.MaxLines = 2;
        _c3 = _sui.T("", 13, "LvBarInk3", wrap: true); _c3.MaxLines = 2;
        AutomationProperties.SetAutomationId(_c1, "player.cover.title");
        AutomationProperties.SetAutomationId(_c2, "player.cover.artist");
        AutomationProperties.SetAutomationId(_c3, "player.cover.album");
        foreach (var t in new[] { _c1, _c2, _c3 }) _words.Children.Add(t);
        _cover.Children.Add(TaskUi.At(_words, 0, 1));
        _none = new Empty(this, _sui, "music", "player.nothing");
        _big = new TaskButton(_sui, 32) { Width = 64, Height = 64, Act = () => _m.PlayPause(true), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
        _big.Fills("PlOver", "PlOver");
        _big.Plate.BorderBrush = _ui.B("PlOverEdge"); _big.Plate.BorderThickness = new Thickness(1);
        _big.Plate.Child = Icon(_ui, "play", 26, "PlOnStage");
        TaskUi.Named(_big, "Play", "player.big");
        _cueT = _ui.T("", 22, "PlOnStage", wrap: true); _cueT.FontWeight = FontWeights.Medium; _cueT.TextAlignment = TextAlignment.Center;
        _cue = new Border { Background = _ui.B("PlCue"), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 4, 12, 6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Visibility = Visibility.Collapsed, Child = _cueT };
        AutomationProperties.SetAutomationId(_cueT, "player.subtitle");
        foreach (var e in new UIElement[] { _cover, _none.Box, _big, _cue }) _stage.Children.Add(e);
        _stage.Tapped += (_, e) => { e.Handled = true; StageClick(); };
        _stage.DoubleTapped += (_, e) => { e.Handled = true; StageDouble(); };
        _stage.SizeChanged += (_, _) => LayCover();
        _now = new Grid { Children = { _stage } };
    }

    /// One click plays or pauses; the second of a double click puts that back and fills the screen.
    bool _wasPlaying;
    long _doubleAt;
    void StageClick()
    {
        if (!IsVideo || _m.Cant != null || Environment.TickCount64 - _doubleAt < 300) return;
        _wasPlaying = _m.ShowsPause;
        _m.VideoClick();
    }
    void StageDouble()
    {
        if (!IsVideo || _m.Cant != null) return;
        _doubleAt = Environment.TickCount64;
        // Always asked, also when it looks right: what the first click asked for arrives later, and a film that still seems
        // to play here would be paused a moment after it filled the screen.
        _m.PlayPause(_wasPlaying);
        _m.VideoDoubleClick();
    }

    void LayCover()
    {
        double w = _stage.ActualWidth, h = _stage.ActualHeight;
        if (w <= 0 || h <= 0) return;
        bool stack = w < 560;
        double art = Math.Round(Math.Clamp(Math.Min(320, h * (stack ? 0.5 : 0.42)), 64, Math.Max(64, w - 72)));
        if (_coverArt.Width != art) { _coverArt.Width = art; _coverArt.Height = art; }
        if (Grid.GetRow(_words) == (stack ? 1 : 0)) return;
        Grid.SetRow(_words, stack ? 1 : 0); Grid.SetColumn(_words, stack ? 0 : 1);
        Grid.SetColumnSpan(_words, stack ? 2 : 1); Grid.SetColumnSpan(_coverArt, stack ? 2 : 1);
        _coverArt.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var t in new[] { _c1, _c2, _c3 }) t.TextAlignment = stack ? TextAlignment.Center : TextAlignment.Left;
    }

    /// The engine's picture, or null when it let go of it. The element exists only once a video was opened.
    void Picture(MediaPlayer? p)
    {
        if (ReferenceEquals(_picture, p)) return;
        _picture = p;
        if (!_up) return;
        ShowPicture();
    }

    void ShowPicture()
    {
        bool on = IsVideo && _picture != null && _m.Cant == null;
        if (on && _el == null)
        {
            _el = new MediaPlayerElement { AreTransportControlsEnabled = false, Stretch = Stretch.Uniform, IsTabStop = false, IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(_el, AccessibilityView.Raw);
            _stage.Children.Insert(0, _el);
        }
        if (_el == null) return;
        var want = on ? _picture : null;
        if (!ReferenceEquals(_el.MediaPlayer, want)) _el.SetMediaPlayer(want);
        Vis(_el, on);
    }

    void DrawNow()
    {
        var n = _m.NowShown;
        var cant = _m.Cant;
        ShowPicture();
        Vis(_cover, n is { Video: false } && cant == null);
        if (n is { Video: false })
        {
            Put(_c1, n.Title); Put(_c2, n.Artist ?? n.Sub); Put(_c3, n.AlbumLine ?? "");
            Vis(_c2, _c2.Text.Length > 0); Vis(_c3, _c3.Text.Length > 0);
            Cover(_coverI, n.Cover, 320);
        }
        else Cover(_coverI, null, 320);
        _none.Set(_m.ShowsNothing ? PlayerModel.Nothing : null);
        TaskUi.Live(_stage, n == null ? PlayerModel.NothingPlaying : "Now playing");
        if (!Equals(_cantShown, cant)) DrawCant(cant);
        DrawBig();
    }
    void DrawBig() => Vis(_big, _m.ShowsBigPlay && !_m.Mini);

    void DrawCant(CantPlay? c)
    {
        if (_cant != null) { _stage.Children.Remove(_cant); _cant = null; }
        _cantShown = c;
        if (c == null) return;
        var ico = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = _sui.B("LvBarFillStrong"), HorizontalAlignment = HorizontalAlignment.Center, Child = Icon(_sui, "alert", 20, "LvBarInk2") };
        var head = _sui.T(c.Title, 16, semi: true, wrap: true); head.TextAlignment = TextAlignment.Center;
        var why = _sui.T(c.Reason, 13, "LvBarInk2", wrap: true); why.TextAlignment = TextAlignment.Center; why.MaxWidth = 520;
        AutomationProperties.SetAutomationId(why, "player.cant.reason");
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        if (c.CanOpenWith) acts.Children.Add(_sui.Pill("Open with another app", "player.cant.openwith", () => _ = _m.OpenWithAsync(), height: 30));
        if (c.CanShow) acts.Children.Add(_sui.Pill("Show in Files", "player.cant.show", () => _ = _m.ShowInFilesAsync(), height: 30));
        if (c.CanSkip) acts.Children.Add(_sui.Pill("Skip", "player.cant.skip", () => _m.Skip(), height: 30));
        _cant = new StackPanel { Spacing = 8, Padding = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { ico, head, why, acts } };
        _stage.Children.Add(TaskUi.Named(_cant, c.Title, "player.cant"));
        TaskUi.Live(why, c.Reason);
    }

    // ---- a page ----

    void DrawViews(PlayerPart p)
    {
        var v = _m.Full || _m.Mini ? PlayerView.Now : _m.View;
        bool turned = _shown != v;
        if (turned)
        {
            if (v != PlayerView.Now && !_made.ContainsKey(v)) { var g = Page(v); _made[v] = g; _pages.Children.Add(g); }
            Vis(_now, v == PlayerView.Now);
            foreach (var (k, g) in _made) Vis(g, k == v);
            var now = v == PlayerView.Now ? _now : _made[v];
            if (_shown != null && !LevitateMotion.Reduced() && !_m.Full && !_m.Mini) LevitateMotion.LiftIn(now);
            _shown = v; _tiles = null;
        }
        if (v == PlayerView.Now)
        {
            if (turned || (p & (PlayerPart.Now | PlayerPart.Queue | PlayerPart.Window)) != 0) DrawNow();
            else if ((p & PlayerPart.Transport) != 0) DrawBig();
            return;
        }
        bool lib = turned || (p & (PlayerPart.Library | PlayerPart.Search | PlayerPart.Now | PlayerPart.View)) != 0;
        switch (v)
        {
            case PlayerView.Songs: if (lib) DrawSongs((p & (PlayerPart.Search | PlayerPart.View)) != 0); break;
            case PlayerView.Videos: if (lib) DrawVideos((p & PlayerPart.Search) != 0); else if ((p & PlayerPart.Thumbs) != 0) DrawThumbs(); break;
            case PlayerView.Playlists: if (turned || (p & (PlayerPart.Playlists | PlayerPart.View | PlayerPart.Now)) != 0) DrawPlaylists(); break;
            case PlayerView.Queue: if (turned || (p & (PlayerPart.Queue | PlayerPart.Now | PlayerPart.View)) != 0) DrawQueue(); break;
        }
    }

    /// The window became narrow or wide: rows drop or gain their last column.
    void RoomChanged()
    {
        if (_roomNarrow == _narrow) return;
        _roomNarrow = _narrow;
        if (_songHead != null) Columns(_songHead, true);
        foreach (var t in new[] { _songs, _queue, _plRows }) t?.Set(t.Count);
    }

    Grid Page(PlayerView v) => v switch
    {
        PlayerView.Songs => SongsPage(), PlayerView.Videos => VideosPage(), PlayerView.Playlists => PlaylistsPage(), _ => QueuePage(),
    };

    /// Head with its words and buttons, an optional row under it, and the list.
    (Grid Page, TextBlock Head, TextBlock Note, Grid Body) Frame(string head, string id, FrameworkElement? under, params FrameworkElement[] acts)
    {
        var g = new Grid();
        foreach (var r in new[] { AutoRow(), AutoRow(), StarRow() }) g.RowDefinitions.Add(r);
        var top = new Grid { Padding = new Thickness(22, 18, 22, 12), ColumnSpacing = 10 };
        foreach (var c in new[] { AutoCol(), Star(1), AutoCol() }) top.ColumnDefinitions.Add(c);
        var h = _ui.T(head, 22, semi: true); h.FontFamily = TaskUi.Display; h.TextTrimming = TextTrimming.CharacterEllipsis; h.VerticalAlignment = VerticalAlignment.Center; h.MaxWidth = 420;
        AutomationProperties.SetAutomationId(h, id + ".head");
        AutomationProperties.SetHeadingLevel(h, AutomationHeadingLevel.Level1);
        var n = _ui.T("", 12, "LvBarInk3"); n.VerticalAlignment = VerticalAlignment.Center; n.TextTrimming = TextTrimming.CharacterEllipsis; n.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetAutomationId(n, id + ".note");
        var a = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var x in acts) a.Children.Add(x);
        top.Children.Add(h); top.Children.Add(TaskUi.At(n, 0, 1)); top.Children.Add(TaskUi.At(a, 0, 2));
        g.Children.Add(top);
        if (under != null) g.Children.Add(TaskUi.At(under, 1));
        var body = new Grid { Padding = new Thickness(14, 0, 14, 0) };
        body.RowDefinitions.Add(AutoRow()); body.RowDefinitions.Add(StarRow());
        g.Children.Add(TaskUi.At(body, 2));
        return (g, h, n, body);
    }

    TaskButton Act(string words, string id, Action act, bool primary = false, string? tip = null)
    {
        var b = _ui.Pill(words, id, act, height: 30, primary: primary);
        if (tip != null) ToolTipService.SetToolTip(b, tip);
        return b;
    }
    static void Can(TaskButton b, bool on) { if (b.Off == on) b.Off = !on; }

    // ---- music ----

    PlayerTiles? _songs, _albums, _artists, _videos, _lists, _plRows, _queue;
    Grid? _songHead;
    TextBlock _songsNote = null!, _videosNote = null!, _plHead = null!, _queueNote = null!;
    TaskButton _playAll = null!, _shuffleAll = null!, _rescan1 = null!, _rescan2 = null!, _plBack = null!, _plPlay = null!, _plDelete = null!, _qClear = null!, _qSave = null!;
    Empty _songsNone = null!, _videosNone = null!, _listsNone = null!, _queueNone = null!;
    TextBlock _plEmpty = null!;
    readonly Dictionary<MusicTab, TaskButton> _tabs = new();

    Grid SongsPage()
    {
        _playAll = Act("Play all", "player.songs.playall", () => _m.PlayAll(false));
        _shuffleAll = Act("Shuffle", "player.songs.shuffle", () => _m.PlayAll(true));
        _rescan1 = Act("Rescan", "player.songs.rescan", () => _ = _m.RescanAsync(), tip: PlayerModel.RescanTitle);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var t in new[] { MusicTab.Songs, MusicTab.Albums, MusicTab.Artists })
        {
            var b = new TaskButton(_ui, 5, AutomationControlType.TabItem) { Height = 28, Act = () => _m.SetTab(t), Checked = false };
            var w = _ui.T(t.ToString()); w.VerticalAlignment = VerticalAlignment.Center; w.Margin = new Thickness(12, 0, 12, 0);
            b.Plate.Child = w;
            row.Children.Add(TaskUi.Named(b, t.ToString(), "player.tab." + t.ToString().ToLowerInvariant()));
            _tabs[t] = b;
        }
        var tray = new Border { CornerRadius = new CornerRadius(7), Background = _ui.B("LvBarSunk"), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(22, 0, 0, 10), Child = row };
        var (page, _, note, body) = Frame("Music", "player.songs", tray, _playAll, _shuffleAll, _rescan1);
        _songsNote = note;
        _songHead = Columns(new Grid { Height = 30 }, true);
        string[] heads = { "#", "Title", "Artist", "Album" };
        for (int i = 0; i < heads.Length; i++)
        {
            var t = _ui.T(heads[i], 11.5, "LvBarInk3"); t.VerticalAlignment = VerticalAlignment.Center;
            if (i == 0) t.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);
            _songHead.Children.Add(TaskUi.At(t, 0, i));
        }
        _songs = new PlayerTiles("Songs", "player.songs.list", 0, _ => 40, 0, 0, () => NewRow(false, true), BindSong);
        _albums = new PlayerTiles("Albums", "player.albums.list", 168, w => w + 48, 16, 18, () => NewCard("music", false, false), BindAlbum);
        _artists = new PlayerTiles("Artists", "player.artists.list", 168, w => w + 48, 16, 18, () => NewCard(null, true, false), BindArtist);
        _songsNone = new Empty(this, _ui, "music", "player.songs.none");
        body.Children.Add(_songHead);
        foreach (var e in new FrameworkElement[] { _songs.View, _albums.View, _artists.View, _songsNone.Box }) body.Children.Add(TaskUi.At(e, 1));
        return page;
    }

    void DrawSongs(bool top)
    {
        Put(_songsNote, _m.LibraryNote);
        foreach (var (t, b) in _tabs) if (b.Checked != (t == _m.Tab)) { b.Checked = t == _m.Tab; b.Fills(t == _m.Tab ? "LvBarFillStrong" : ""); }
        Can(_playAll, _m.CanPlayAll); Can(_shuffleAll, _m.CanPlayAll); Can(_rescan1, !_m.Scanning);
        var none = _m.MusicEmpty; var l = _m.Library?.View;
        _songsNone.Set(none);
        bool some = none == null && l != null;
        Vis(_songHead!, some && _m.Tab == MusicTab.Songs);
        Page(_songs!, some && _m.Tab == MusicTab.Songs, l?.Songs.Count ?? 0, top);
        Page(_albums!, some && _m.Tab == MusicTab.Albums, l?.Albums.Count ?? 0, top);
        Page(_artists!, some && _m.Tab == MusicTab.Artists, l?.Artists.Count ?? 0, top);
    }

    /// The list that is shown takes the keys; one that is not holds nothing.
    void Page(PlayerTiles t, bool on, int count, bool top)
    {
        Vis(t.View, on);
        if (on) _tiles = t; else if (ReferenceEquals(_tiles, t)) _tiles = null;
        if (on || t.Count > 0) t.Set(on ? count : 0, top);
    }

    // ---- rows ----

    sealed class Row { public required Grid G; public required TextBlock N, T, A, B; public TextBlock? Y; public TaskButton? X; public bool Over; public int I; }

    Grid Columns(Grid g, bool song)
    {
        if (g.ColumnDefinitions.Count == 0)
        {
            g.ColumnSpacing = 10; g.Padding = new Thickness(8, 0, 8, 0);
            foreach (var c in song ? new[] { Wide(34), Star(2.2), Star(1.4), Star(1.4), Wide(56) } : new[] { Wide(34), Star(1), Wide(56), Wide(28) }) g.ColumnDefinitions.Add(c);
        }
        if (song)
        {
            var want = new GridLength(_narrow ? 0 : 1.4, GridUnitType.Star);
            if (g.ColumnDefinitions[3].Width != want) g.ColumnDefinitions[3].Width = want;
        }
        return g;
    }

    TaskButton NewRow(bool queue, bool song = false)
    {
        var b = new TaskButton(_ui, 6, AutomationControlType.ListItem);
        TextBlock C(double size, string ink) { var t = _ui.T("", size, ink); t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; return t; }
        var r = new Row { G = new Grid(), N = C(12, "LvBarInk3"), T = C(13, "LvBarInk"), A = C(12.5, "LvBarInk2"), B = C(12.5, "LvBarInk2") };
        r.N.HorizontalAlignment = HorizontalAlignment.Right;
        r.G.Children.Add(r.N); r.G.Children.Add(TaskUi.At(r.T, 0, 1)); r.G.Children.Add(TaskUi.At(r.A, 0, 2)); r.G.Children.Add(TaskUi.At(r.B, 0, 3));
        if (song)
        {
            r.Y = C(12, "LvBarInk3"); r.Y.HorizontalAlignment = HorizontalAlignment.Right;
            r.G.Children.Add(TaskUi.At(r.Y, 0, 4));
        }
        if (queue)
        {
            r.X = IconButton(_ui, "x", "Remove from the queue", "player.queue.remove", () => Remove(r.I), 26, 12);
            r.X.IsTabStop = false; r.X.Opacity = 0;
            r.G.Children.Add(TaskUi.At(r.X, 0, 3));
            void Seen() { double o = r.Over || b.FocusState != FocusState.Unfocused ? 1 : 0; if (r.X.Opacity != o) r.X.Opacity = o; }
            b.PointerEntered += (_, _) => { r.Over = true; Seen(); };
            b.PointerExited += (_, _) => { r.Over = false; Seen(); };
            b.PointerCanceled += (_, _) => { r.Over = false; Seen(); };
            b.GotFocus += (_, _) => Seen(); b.LostFocus += (_, _) => Seen();
        }
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Plate.Child = r.G;
        b.Tag = r;
        return b;
    }

    void Write(TaskButton b, int i, string path, string title, string a, string album, string id, bool song, bool current, Action act, string? no = null, string? year = null)
    {
        var r = (Row)b.Tag;
        r.I = i;
        Columns(r.G, song);
        Put(r.N, no ?? (i + 1).ToString()); Put(r.T, title); Put(r.A, a); Put(r.B, album);
        if (r.Y != null) Put(r.Y, year);
        var ink = _ui.B(current ? OwnedInk.AccentKey : "LvBarInk");
        if (!ReferenceEquals(r.T.Foreground, ink)) { r.T.Foreground = ink; r.T.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal; }
        b.Fills(current ? "LvBarFillOn" : "");
        b.Act = act;
        string name = title + (a.Length > 0 ? ", " + a : "") + (current ? ", playing now" : "");
        if (AutomationProperties.GetName(b) != name) AutomationProperties.SetName(b, name);
        string aid = id + "." + i;
        if (AutomationProperties.GetAutomationId(b) != aid) AutomationProperties.SetAutomationId(b, aid);
    }

    void BindSong(TaskButton b, int i)
    {
        if (_m.Library?.View.Songs is not { } l || i >= l.Count) return;
        var s = l[i];
        Write(b, i, s.Path, s.Title, PlayerModel.ArtistName(s.Artist), PlayerModel.AlbumName(s.Album), "player.song", true, _m.IsCurrent(s.Path), () => _m.PlaySong(i),
            s.Track?.ToString() ?? "", s.Year ?? "");             // "#" is the number on its album, as the tag has it: no tag, no number
    }

    // ---- cards ----

    sealed class CardParts { public required Border Pic; public required Image Img; public required TextBlock C1, C2; public TextBlock? Letter; public string? Path; }

    TaskButton NewCard(string? icon, bool round, bool wide)
    {
        var b = new TaskButton(_ui, 10, AutomationControlType.ListItem);
        b.Fills("", "");
        var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var inside = new Grid();
        TextBlock? letter = null;
        if (icon != null) inside.Children.Add(Icon(_ui, icon, 40, wide ? "PlOnStage2" : "LvBarInk3"));
        else { letter = _ui.T("", 34, "LvBarInk2", semi: true); letter.FontFamily = TaskUi.Display; letter.HorizontalAlignment = HorizontalAlignment.Center; letter.VerticalAlignment = VerticalAlignment.Center; inside.Children.Add(letter); }
        inside.Children.Add(img);
        var pic = new Border { CornerRadius = new CornerRadius(10), Background = _ui.B(wide ? "PlStage" : "LvBarFillHover"), BorderBrush = _ui.B("LvBarHair"), BorderThickness = new Thickness(1), Child = inside, TranslationTransition = LevitateMotion.Reduced() ? null : new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) } };
        pic.SizeChanged += (_, e) => { if (round) pic.CornerRadius = new CornerRadius(e.NewSize.Width / 2); };
        var c1 = _ui.T("", 13, semi: true); c1.TextTrimming = TextTrimming.CharacterEllipsis; c1.TextWrapping = TextWrapping.NoWrap;
        var c2 = _ui.T("", 12, "LvBarInk3"); c2.TextTrimming = TextTrimming.CharacterEllipsis; c2.TextWrapping = TextWrapping.NoWrap;
        if (round) { c1.HorizontalAlignment = HorizontalAlignment.Center; c2.HorizontalAlignment = HorizontalAlignment.Center; }
        c1.Margin = new Thickness(2, 8, 2, 0); c2.Margin = new Thickness(2, 1, 2, 0);
        var g = new Grid();
        g.RowDefinitions.Add(StarRow()); g.RowDefinitions.Add(Tall(28)); g.RowDefinitions.Add(Tall(20));
        g.Children.Add(pic); g.Children.Add(TaskUi.At(c1, 1)); g.Children.Add(TaskUi.At(c2, 2));
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.VerticalContentAlignment = VerticalAlignment.Stretch;
        b.Plate.Child = g;
        b.PointerEntered += (_, _) => pic.Translation = new System.Numerics.Vector3(0, -2, 0);
        b.PointerExited += (_, _) => pic.Translation = default;
        b.PointerCanceled += (_, _) => pic.Translation = default;
        b.Tag = new CardParts { Pic = pic, Img = img, C1 = c1, C2 = c2, Letter = letter };
        return b;
    }

    void Write(TaskButton b, int i, string t1, string t2, string? cover, string verb, string id, Action act)
    {
        var c = (CardParts)b.Tag;
        Put(c.C1, t1); Put(c.C2, t2);
        Cover(c.Img, cover, 280);
        b.Act = act;
        string name = t1 + ", " + t2;
        if (AutomationProperties.GetName(b) != name) { Say(b, verb + " " + t1); AutomationProperties.SetName(b, name); }
        string aid = id + "." + i;
        if (AutomationProperties.GetAutomationId(b) != aid) AutomationProperties.SetAutomationId(b, aid);
    }

    void BindAlbum(TaskButton b, int i)
    {
        if (_m.Library?.View.Albums is not { } l || i >= l.Count) return;
        var a = l[i];
        Write(b, i, PlayerModel.AlbumName(a.Album), PlayerModel.ArtistName(a.Artist), a.Cover, "Play", "player.album", () => _m.PlayList(a.Songs, 0));
    }
    void BindArtist(TaskButton b, int i)
    {
        if (_m.Library?.View.Artists is not { } l || i >= l.Count) return;
        var a = l[i];
        Put(((CardParts)b.Tag).Letter!, PlayerModel.Initial(a.Artist));
        Write(b, i, PlayerModel.ArtistName(a.Artist), PlayerModel.SongsWord(a.Songs.Count), null, "Play", "player.artist", () => _m.PlayList(a.Songs, 0));
    }

    // ---- videos ----

    Grid VideosPage()
    {
        _rescan2 = Act("Rescan", "player.videos.rescan", () => _ = _m.RescanAsync(), tip: PlayerModel.RescanTitle);
        var (page, _, note, body) = Frame("Videos", "player.videos", null, _rescan2);
        _videosNote = note;
        _videos = new PlayerTiles("Videos", "player.videos.list", 228, w => w * 9 / 16 + 48, 16, 18, () => NewCard("video", false, true), BindVideo);
        _videosNone = new Empty(this, _ui, "video", "player.videos.none");
        body.Children.Add(TaskUi.At(_videos.View, 1)); body.Children.Add(TaskUi.At(_videosNone.Box, 1));
        return page;
    }
    void DrawVideos(bool top)
    {
        Put(_videosNote, _m.LibraryNote);
        Can(_rescan2, !_m.Scanning);
        var none = _m.VideosEmpty; int n = _m.Library?.View.Videos.Count ?? 0;
        _videosNone.Set(none);
        Page(_videos!, none == null && n > 0, n, top);
    }
    void BindVideo(TaskButton b, int i)
    {
        if (_m.Library?.View.Videos is not { } l || i >= l.Count) return;
        var v = l[i];
        ((CardParts)b.Tag).Path = v.Path;
        Write(b, i, v.Title, v.Folder, _m.Thumb(v.Path), "Play", "player.video", () => _m.PlayVideo(i));
    }
    void DrawThumbs()
    {
        Put(_videosNote, _m.LibraryNote);
        foreach (var (_, b) in _videos!.Live) if (b.Tag is CardParts { Path: { } p } c) Cover(c.Img, _m.Thumb(p), 280);
    }

    // ---- playlists and the queue ----

    Grid PlaylistsPage()
    {
        _plBack = Act(PlayerModel.PlaylistsBack, "player.playlists.back", () => _m.ClosePlaylist());
        _plPlay = Act("Play", "player.playlists.play", () => _m.PlayPlaylist(), primary: true);
        _plDelete = Act("Delete", "player.playlists.delete", () => _ = _m.DeletePlaylistAsync());
        var (page, head, _, body) = Frame("Playlists", "player.playlists", null, _plBack, _plPlay, _plDelete);
        _plHead = head;
        _lists = new PlayerTiles("Playlists", "player.playlists.list", 168, w => w + 48, 16, 18, () => NewCard("list", false, false), BindList);
        _plRows = new PlayerTiles("Playlist", "player.playlist.list", 0, _ => 40, 0, 0, () => NewRow(false), BindPlRow);
        _listsNone = new Empty(this, _ui, "list", "player.playlists.none");
        _plEmpty = _ui.T(PlayerModel.PlaylistEmpty, 13, "LvBarInk2"); _plEmpty.Margin = new Thickness(8, 12, 8, 0); _plEmpty.VerticalAlignment = VerticalAlignment.Top;
        foreach (var e in new FrameworkElement[] { _lists.View, _plRows.View, _listsNone.Box, _plEmpty }) body.Children.Add(TaskUi.At(e, 1));
        return page;
    }
    void DrawPlaylists()
    {
        var o = _m.OpenedPlaylist;
        Put(_plHead, _m.PlaylistsHead);
        Vis(_plBack, o != null); Vis(_plPlay, o != null); Vis(_plDelete, o != null);
        _listsNone.Set(o == null && _m.Playlists.Count == 0 ? PlayerModel.NoPlaylists : null);
        Vis(_plEmpty, o is { Items.Count: 0 });
        Page(_lists!, o == null && _m.Playlists.Count > 0, _m.Playlists.Count, false);
        Page(_plRows!, o is { Items.Count: > 0 }, o?.Items.Count ?? 0, false);
        if (o != null) Can(_plPlay, o.Items.Count > 0);
    }
    void BindList(TaskButton b, int i)
    {
        if (i >= _m.Playlists.Count) return;
        var p = _m.Playlists[i];
        Write(b, i, p.Name, PlayerModel.ItemsWord(p.Count), null, "Open", "player.playlist", () => _m.OpenPlaylist(p.Id));
    }
    void BindPlRow(TaskButton b, int i)
    {
        if (_m.OpenedPlaylist?.Items is not { } l || i >= l.Count) return;
        Write(b, i, l[i], PlayerModel.Stem(l[i]), PlayerModel.KindWord(l[i]), "", "player.playlist.item", false, false, () => _m.PlayPlaylist(i));
    }

    Grid QueuePage()
    {
        _qSave = Act("Save as playlist", "player.queue.save", () => _m.AskSave());
        _qClear = Act("Clear", "player.queue.clear", () => _m.ClearQueue());
        var (page, _, note, body) = Frame("Play queue", "player.queue", null, _qSave, _qClear);
        _queueNote = note;
        _queue = new PlayerTiles("Play queue", "player.queue.list", 0, _ => 40, 0, 0, () => NewRow(true), BindQueue);
        _queueNone = new Empty(this, _ui, "queue", "player.queue.none");
        body.Children.Add(TaskUi.At(_queue.View, 1)); body.Children.Add(TaskUi.At(_queueNone.Box, 1));
        return page;
    }
    void DrawQueue()
    {
        int n = _m.Items.Count;
        Put(_queueNote, n > 0 ? PlayerModel.ItemsWord(n) : "");
        Can(_qSave, n > 0); Can(_qClear, n > 0);
        _queueNone.Set(n == 0 ? PlayerModel.QueueEmpty : null);
        Page(_queue!, n > 0, n, false);
    }
    void BindQueue(TaskButton b, int i)
    {
        if (i >= _m.Items.Count) return;
        string p = _m.Items[i], t = PlayerModel.Stem(p);
        Write(b, i, p, t, PlayerModel.KindWord(p), "", "player.queue.item", false, i == _m.Index, () => _ = _m.PlayAtAsync(i));
        if (((Row)b.Tag).X is { } x && AutomationProperties.GetName(x) != "Remove " + t) { AutomationProperties.SetName(x, "Remove " + t); AutomationProperties.SetAutomationId(x, "player.queue.remove." + i); }
    }

    /// Nothing here yet, said in words with the way to put something here.
    sealed class Empty
    {
        public readonly StackPanel Box;
        readonly TextBlock _h, _p;
        readonly TaskButton _open;
        EmptyState? _is;
        public Empty(PlayerWindow of, TaskUi ui, string icon, string id)
        {
            _h = ui.T("", 16, semi: true, wrap: true); _h.TextAlignment = TextAlignment.Center;
            _p = ui.T("", 13, "LvBarInk2", wrap: true); _p.TextAlignment = TextAlignment.Center; _p.MaxWidth = 520;
            _open = ui.Pill("Open files", id + ".open", of.PickFiles, height: 30, primary: true);
            _open.HorizontalAlignment = HorizontalAlignment.Center; _open.Margin = new Thickness(0, 8, 0, 0);
            var ico = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = ui.B("LvBarFillStrong"), HorizontalAlignment = HorizontalAlignment.Center, Child = Icon(ui, icon, 20, "LvBarInk2") };
            Box = new StackPanel { Spacing = 8, Padding = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Children = { ico, _h, _p, _open } };
            AutomationProperties.SetAutomationId(_h, id);
        }
        public void Set(EmptyState? s)
        {
            if (Equals(_is, s)) return;
            _is = s;
            Vis(Box, s != null);
            if (s == null) return;
            Put(_h, s.Title); Put(_p, s.Text); Vis(_open, s.CanOpenFiles);
        }
    }
}
