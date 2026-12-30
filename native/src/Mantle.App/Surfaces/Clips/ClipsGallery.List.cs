using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Commands;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using static Mantle.App.Surfaces.Clips.ClipsUi;
using VirtualKey = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Clips;

// The grid (CLIPS-070..085): day groups of cards. Every card is the same size, so each one's place is worked out from its
// number, and only the cards within 300 DIP of the view exist: a folder of a thousand clips costs what one screen does.
internal sealed partial class ClipsGallery
{
    sealed record Clip(string Name, string Kind, string Title, double At, string Size, double Mtime, double Ms, int W, int H, bool Growing, string Path)
    {
        public bool Video => Kind == "video";
    }

    sealed class Card
    {
        public Clip Of = null!;
        public Button At = null!;
        public Grid Pic = null!;
        public Image Img = null!;
        public FrameworkElement Ring = null!, Line = null!, Film = null!;
    }

    const double Side = 16, ColGap = 12, RowGap = 14, CardMin = 216, Words = 44, HeadH = 38, Near = 300;
    const int Batch = 12, RiseCap = 24;

    readonly List<Clip> _clips = new();
    readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    readonly List<(string Label, int From, int Count)> _groups = new();
    readonly List<(double X, double Y)> _spots = new();
    readonly List<TextBlock> _heads = new();
    readonly Dictionary<string, Card> _cards = new(StringComparer.Ordinal);
    readonly Dictionary<string, (Clip For, string? Path, string Why)> _thumbs = new(StringComparer.Ordinal);
    readonly HashSet<string> _asked = new(StringComparer.Ordinal);
    ScrollViewer _scroll = null!;
    Canvas _board = null!;
    Border _banner = null!;
    TextBlock _bannerText = null!, _emptyTitle = null!, _emptyText = null!;
    FrameworkElement _empty = null!;
    string _filter = "all", _sel = "", _recording = "", _want = "";
    double _cardW = CardMin;
    int _cols = 1, _loadSeq;
    bool _asking, _loaded, _loading, _rose;
    DispatcherQueueTimer? _changedT, _scrubT;

    void MakeList()
    {
        _scroll = _body.Named<ScrollViewer>("Scroll"); _board = _body.Named<Canvas>("Board");
        _banner = _body.Named<Border>("Banner"); _bannerText = _body.Named<TextBlock>("BannerText");
        _empty = _body.Named<FrameworkElement>("Empty"); _emptyTitle = _body.Named<TextBlock>("EmptyTitle"); _emptyText = _body.Named<TextBlock>("EmptyText");
        _filter = "all"; _sel = ""; _recording = ""; _want = ""; _loaded = false; _loading = false; _rose = false; _asking = false;
        Id(_scroll, "clips.gal.grid", "Clips"); Id(_bannerText, "clips.gal.banner"); Id(_emptyTitle, "clips.gal.empty");
        AutomationProperties.SetLiveSetting(_bannerText, AutomationLiveSetting.Assertive);
        foreach (string f in new[] { "all", "video", "image" }) {
            ToggleButton b = TabOf(f);
            Id(b, "clips.gal." + f, f == "all" ? "All" : f == "video" ? "Videos" : "Screenshots", f == "all" ? "Everything (Ctrl+1)" : f == "video" ? "Videos only (Ctrl+2)" : "Screenshots only (Ctrl+3)");
            b.Click += (_, _) => Filter(f);
        }
        DrawTabs(default);
        _scroll.SizeChanged += (_, _) => { if (_loaded) { Layout(); Realize(); } };
        _scroll.ViewChanged += (_, _) => { ScrubEnd(); Realize(); };
    }

    ToggleButton TabOf(string f) => _body.Named<ToggleButton>(f == "all" ? "TabAll" : f == "video" ? "TabVideo" : "TabImage");

    void DrawTabs(JsonElement counts)
    {
        foreach (string f in new[] { "all", "video", "image" }) {
            ToggleButton b = TabOf(f);
            b.IsChecked = f == _filter;
            _body.Named<Border>(b.Name + "On").Opacity = f == _filter ? 1 : 0;
            if (counts.ValueKind != JsonValueKind.Object) continue;
            double n = Num(counts, f);
            _body.Named<TextBlock>(b.Name + "N").Text = n > 0 ? n.ToString("0") : "";
            AutomationProperties.SetItemStatus(b, n.ToString("0"));
        }
    }

    void Filter(string f)
    {
        bool same = f == _filter;
        _filter = f;
        DrawTabs(default);
        if (same) return;
        if (_view.Length > 0) CloseView(focus: false);
        _ = LoadAsync(top: true);
    }

    /// clips.changed: once the folder has been quiet for 250 ms (a recording grows all the time).
    public void OnChanged()
    {
        if (_win == null || _closing) return;
        _changedT ??= ClipsUi.Timer(_ctx, 250, () => _ = LoadAsync());
        _changedT.Stop(); _changedT.Start();
    }

    /// clips.focus: a clip to show (the panel's last clip). An old one, replayed to a new subscriber, finds no window.
    public void OnFocus(string name)
    {
        if (_win == null || _closing || name.Length == 0) return;
        _want = name;
        if (_loaded && !_loading) _ = LoadAsync();
    }

    async Task LoadAsync(bool top = false)
    {
        int seq = ++_loadSeq;
        _loading = true;
        string want = _want;
        CommandResult r = await _ctx.CallAsync("clips.list", new JsonObject { ["filter"] = want.Length > 0 ? "all" : _filter });
        if (seq != _loadSeq || _win == null || _closing) return;
        _loading = false;
        if (!r.Ok) {
            string why = Why(r);
            _want = "";
            _timing?.Rows();                                                // the reason is what there is to see
            Banner(Sentence(why == "no reason given" ? "the Captures folder could not be read" : why));
            _empty.Visibility = Visibility.Collapsed;
            return;
        }
        string watch = Str(r.Result, "watchWhy");
        Banner(watch.Length > 0 ? "New clips will not show by themselves: " + Sentence(Bare(watch)) + " F5 looks again." : "");
        if (want.Length > 0) _filter = "all";
        if (_want == want) _want = "";
        _recording = Str(r.Result, "recording");
        int wasAt = _index.TryGetValue(_sel, out int sat) ? sat : 0;
        _clips.Clear(); _index.Clear(); _groups.Clear();
        if (Get(r.Result, "items") is { ValueKind: JsonValueKind.Array } items)
            foreach (JsonElement i in items.EnumerateArray()) {
                var c = new Clip(Str(i, "name"), Str(i, "kind"), Str(i, "title"), Num(i, "at"), Str(i, "sizeWords"), Num(i, "mtimeMs"), Num(i, "durationMs"),
                    (int)Num(i, "width"), (int)Num(i, "height"), Yes(i, "growing"), Str(i, "path"));
                if (c.Name.Length == 0 || _index.ContainsKey(c.Name)) continue;
                _index[c.Name] = _clips.Count; _clips.Add(c);
            }
        int at = 0;
        if (Get(r.Result, "groups") is { ValueKind: JsonValueKind.Array } groups)
            foreach (JsonElement g in groups.EnumerateArray()) {
                int n = Get(g, "names") is { ValueKind: JsonValueKind.Array } names ? names.EnumerateArray().Count(x => _index.ContainsKey(x.GetString() ?? "")) : 0;
                if (n > 0) _groups.Add((Str(g, "label"), at, n));
                at += n;
            }
        DrawTabs(Get(r.Result, "counts"));
        _loaded = true;

        bool held = CardFocused();
        // cards whose clip changed (it grew, or went) are made again; the others stay as they are
        foreach (var (name, card) in _cards.ToList()) if (!_index.TryGetValue(name, out int i) || _clips[i] != card.Of) Unmake(name);
        foreach (string gone in _thumbs.Keys.Where(k => !_index.TryGetValue(k, out int i) || _clips[i] != _thumbs[k].For).ToList()) { _thumbs.Remove(gone); _asked.Remove(gone); }
        if (!_index.ContainsKey(_sel)) _sel = _clips.Count > 0 ? _clips[Math.Min(wasAt, _clips.Count - 1)].Name : "";    // the one that took its place
        Layout();
        if (top) _scroll.ChangeView(null, 0, null, true);
        Realize(top ? 0 : null);
        _rose |= _cards.Count > 0;
        DrawEmpty();
        _timing?.Rows();                                                    // the first cards, or the words that there are none

        if (want.Length > 0) {
            if (_index.ContainsKey(want)) { Select(want, focus: false); OpenView(want, null); }
            else Toast("That clip is not in the Captures folder any more.");
        }
        else if (_view.Length > 0 && _view != _deleting) {
            if (_index.ContainsKey(_view)) DrawViewHead();
            else { CloseView(focus: true); Toast("That clip is not in the Captures folder any more."); }
        }
        else if (held && _sel.Length > 0) Select(_sel, focus: true);        // the card with the focus was made again
        if (_want.Length > 0) _ = LoadAsync();                              // another clip was asked for meanwhile
    }

    bool CardFocused() => _panel?.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is { } f && _cards.Values.Any(c => ReferenceEquals(c.At, f));

    void Banner(string text)
    {
        _bannerText.Text = text;
        _banner.Visibility = If(text.Length > 0);
    }

    void DrawEmpty()
    {
        _empty.Visibility = If(_clips.Count == 0);
        _emptyTitle.Text = _filter == "video" ? "No videos yet" : _filter == "image" ? "No screenshots yet" : "No clips yet";
        _emptyText.Text = _filter == "image" ? "Press Win Alt PrtScn in a game. Windows saves screenshots in your Captures folder."
            : "Press Win G, then Record. Windows saves clips and screenshots in your Captures folder.";
    }

    // ---- places ----------------------------------------------------------------------------------------------------------------

    void Layout()
    {
        double w = Math.Max(CardMin, (_scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _scroll.ActualWidth) - 2 * Side);
        _cols = Math.Max(1, (int)Math.Floor((w + ColGap) / (CardMin + ColGap)));
        _cardW = Math.Floor((w - ColGap * (_cols - 1)) / _cols);
        double h = CardH, y = 0;
        _spots.Clear();
        foreach (TextBlock t in _heads) _board.Children.Remove(t);
        _heads.Clear();
        foreach (var (label, from, count) in _groups) {
            var t = (TextBlock)XamlReader.Load(Txt("", "12", "LgInk2", Ns + " FontWeight='SemiBold'"));
            t.Text = label;
            Id(t, "clips.gal.day." + _heads.Count);
            AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
            Canvas.SetLeft(t, Side + 2); Canvas.SetTop(t, y + 14);
            _heads.Add(t); _board.Children.Add(t);
            y += HeadH;
            for (int i = 0; i < count; i++) _spots.Add((Side + i % _cols * (_cardW + ColGap), y + i / _cols * (h + RowGap)));
            y += (count + _cols - 1) / _cols * (h + RowGap) - RowGap;
        }
        _board.Width = w + 2 * Side;
        _board.Height = _clips.Count > 0 ? y + 24 : 0;
        foreach (Card c in _cards.Values) Put(c);
    }

    double CardH => Math.Round(_cardW * 9 / 16) + Words;

    void Put(Card c)
    {
        if (!_index.TryGetValue(c.Of.Name, out int i) || i >= _spots.Count) return;
        Canvas.SetLeft(c.At, _spots[i].X); Canvas.SetTop(c.At, _spots[i].Y);
        c.At.Width = _cardW; c.At.Height = CardH;
        c.Pic.Height = CardH - Words;
        c.At.TabIndex = i;
        AutomationProperties.SetAutomationId(c.At, "clips.gal.card." + i);
        AutomationProperties.SetPositionInSet(c.At, i + 1); AutomationProperties.SetSizeOfSet(c.At, _clips.Count);
    }

    /// The cards near the view exist, the others do not.
    void Realize(double? at = null)
    {
        if (!_loaded || _win == null) return;
        double top = (at ?? _scroll.VerticalOffset) - Near, bottom = top + 2 * Near + Math.Max(_scroll.ViewportHeight, _scroll.ActualHeight), h = CardH;
        int first = -1;
        for (int i = 0; i < _spots.Count && i < _clips.Count; i++) {
            string name = _clips[i].Name;
            bool near = _spots[i].Y + h > top && _spots[i].Y < bottom;
            if (near) {
                if (first < 0) first = i;
                if (!_cards.ContainsKey(name)) MakeCard(i, _rose ? -1 : Math.Min(i - first, RiseCap));
            }
            else if (_cards.ContainsKey(name) && name != _sel) Unmake(name);
        }
        AskThumbs();
    }

    // ---- a card ----------------------------------------------------------------------------------------------------------------

    static readonly string CardXaml =
        $"<Button {Ns} HorizontalContentAlignment='Stretch' UseSystemFocusVisuals='True' Padding='0'><Button.Template><ControlTemplate TargetType='Button'><ContentPresenter Content='{{TemplateBinding Content}}'/></ControlTemplate></Button.Template>" +
        "<StackPanel x:Name='Stack' Background='Transparent'><Grid x:Name='Pic' CornerRadius='{ThemeResource LgRCorner}' Background='{ThemeResource LgTile}'>" +
        Glyph("E8B2", "20", "LgInk3", "x:Name='Film' HorizontalAlignment='Center' VerticalAlignment='Center'") +
        "<Image x:Name='Img' Stretch='UniformToFill' HorizontalAlignment='Center' VerticalAlignment='Center' Opacity='0'/>" +
        "<Border x:Name='Tag' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='6' Height='18' Padding='6,0' CornerRadius='6' Background='{ThemeResource LgFillPop}' Visibility='Collapsed'>" + Txt("", "10.5", "LgInk", "Text='Screenshot' FontWeight='SemiBold' VerticalAlignment='Center'") + "</Border>" +
        "<Border x:Name='Chip' HorizontalAlignment='Right' VerticalAlignment='Bottom' Margin='6' Height='18' Padding='6,0' CornerRadius='6' Background='{ThemeResource LgFillPop}' Visibility='Collapsed'><StackPanel Orientation='Horizontal' Spacing='5' VerticalAlignment='Center'>" +
        "<Ellipse x:Name='Live' Width='6' Height='6' Fill='{ThemeResource LgDanger}' Visibility='Collapsed'/>" + Txt("ChipText", "10.5", "LgInk", "FontWeight='SemiBold'") + "</StackPanel></Border>" +
        "<Border x:Name='Line' HorizontalAlignment='Left' VerticalAlignment='Bottom' Height='2' Width='0' Background='{ThemeResource LgAcc}' IsHitTestVisible='False'/>" +
        "<Border IsHitTestVisible='False' CornerRadius='{ThemeResource LgRCorner}' BorderThickness='1' BorderBrush='{ThemeResource LgEdgeOut}'/>" +
        "<Border x:Name='Ring' IsHitTestVisible='False' CornerRadius='{ThemeResource LgRCorner}' BorderThickness='2' BorderBrush='{ThemeResource LgAcc}' Opacity='0'/></Grid>" +
        Txt("Name", "12.5", "LgInk", "FontWeight='Medium' TextTrimming='CharacterEllipsis' LineHeight='18' Margin='2,7,2,0'") + Txt("Meta", "11.5", "LgInk3", "LineHeight='16' TextTrimming='CharacterEllipsis' Margin='2,0,2,0'") +
        "</StackPanel></Button>";

    bool Live(Clip c) => c.Growing || (_recording.Length > 0 && string.Equals(c.Name, _recording, StringComparison.OrdinalIgnoreCase));

    void MakeCard(int i, int rise)
    {
        Clip of = _clips[i];
        var b = (Button)XamlReader.Load(CardXaml);
        var body = (FrameworkElement)b.Content;
        T El<T>(string n) where T : class => (T)(b.FindName(n) ?? body.FindName(n));
        var c = new Card { Of = of, At = b, Pic = El<Grid>("Pic"), Img = El<Image>("Img"), Ring = El<FrameworkElement>("Ring"), Line = El<FrameworkElement>("Line"), Film = El<FrameworkElement>("Film") };
        bool live = Live(of);
        El<TextBlock>("Name").Text = of.Title;
        El<TextBlock>("Meta").Text = Time(of.At) + " · " + of.Size;
        El<FrameworkElement>("Tag").Visibility = If(!of.Video);
        El<FrameworkElement>("Chip").Visibility = If(of.Video);
        El<FrameworkElement>("Live").Visibility = If(live);
        El<TextBlock>("ChipText").Text = live ? "Recording" : of.Ms > 0 ? Clock(of.Ms) : "Video";
        AutomationProperties.SetName(b, $"{of.Title}, {(!of.Video ? "screenshot" : live ? "recording" : of.Ms > 0 ? "video " + Clock(of.Ms) : "video")}, {Time(of.At)}");
        ToolTipService.SetToolTip(b, of.Name);
        c.Ring.Opacity = of.Name == _sel ? 1 : 0;
        b.IsTabStop = of.Name == _sel;                          // one tab stop for the grid; the arrows move it
        b.Click += (_, _) => { Select(of.Name, focus: false); OpenView(of.Name, c.Pic); };
        b.PointerEntered += (_, _) => { Lift(b, true); ScrubSoon(c); };
        b.PointerExited += (_, _) => { Lift(b, false); if (_scrub == c) ScrubEnd(); _scrubT?.Stop(); };
        b.PointerMoved += (_, e) => ScrubTo(c, e.GetCurrentPoint(c.Pic).Position.X / Math.Max(1, c.Pic.ActualWidth));
        _cards[of.Name] = c;
        Put(c);
        _board.Children.Add(b);
        if (_thumbs.TryGetValue(of.Name, out var t)) Paint(c, t.Path, t.Why, fade: false);
        if (rise >= 0) LevitateMotion.FirstLoad(b, rise);
    }

    static void Lift(UIElement el, bool on)
    {
        if (LevitateMotion.Reduced()) return;
        LevitateMotion.Play(el, new[] { new Track("translateY", on ? 0 : -2, on ? -2 : 0, 160, 0, LevitateTokens.Ease) });
    }

    void Unmake(string name)
    {
        if (!_cards.Remove(name, out Card? c)) return;
        if (_scrub == c) ScrubEnd();
        c.Img.Source = null;
        _board.Children.Remove(c.At);
        if (!_thumbs.ContainsKey(name)) _asked.Remove(name);
    }

    void Select(string name, bool focus)
    {
        if (!_index.TryGetValue(name, out int i) || i >= _spots.Count) return;
        if (_sel != name && _cards.TryGetValue(_sel, out Card? was)) { was.Ring.Opacity = 0; was.At.IsTabStop = false; }
        _sel = name;
        if (!_cards.ContainsKey(name)) MakeCard(i, -1);
        Card c = _cards[name];
        c.Ring.Opacity = 1; c.At.IsTabStop = true;
        double y = _spots[i].Y, h = CardH, top = _scroll.VerticalOffset, view = _scroll.ViewportHeight;
        double? to = y - HeadH < top ? Math.Max(0, y - HeadH) : y + h + 12 > top + view ? y + h + 12 - view : null;
        if (to is { } v) _scroll.ChangeView(null, v, null, LevitateMotion.Reduced());
        if (focus) c.At.Focus(FocusState.Keyboard);
        AskThumbs();
    }

    bool GridKey(VirtualKey k, DependencyObject? focus)
    {
        if (k == VirtualKey.F5) { _asked.RemoveWhere(n => !_thumbs.TryGetValue(n, out var t) || t.Path == null); _ = LoadAsync(); return true; }
        if (k == VirtualKey.Delete && _sel.Length > 0) { _ = DeleteAsync(_sel); return true; }
        // the header's own controls keep their keys
        bool inGrid = focus == null || ReferenceEquals(focus, _scroll) || _cards.Values.Any(c => ReferenceEquals(c.At, focus));
        if (!inGrid || _clips.Count == 0) return false;
        int i = _index.TryGetValue(_sel, out int at) ? at : 0;
        int to = k switch {
            VirtualKey.Left => i - 1, VirtualKey.Right => i + 1, VirtualKey.Up => i - _cols, VirtualKey.Down => i + _cols,
            VirtualKey.Home => 0, VirtualKey.End => _clips.Count - 1, _ => -99,
        };
        if (k == VirtualKey.Enter) { OpenView(_clips[i].Name, _cards.TryGetValue(_clips[i].Name, out Card? c) ? c.Pic : null); return true; }
        if (to == -99) return false;
        Select(_clips[Math.Clamp(to, 0, _clips.Count - 1)].Name, focus: true);
        return true;
    }

    // ---- pictures ---------------------------------------------------------------------------------------------------------------

    /// The cards that exist and have no picture yet, twelve at a time, each asked for once.
    async void AskThumbs()
    {
        if (_asking) return;
        _asking = true;
        try {
            while (_win is { } win && !_closing) {
                List<Clip> need = _clips.Where(c => _cards.ContainsKey(c.Name) && !_asked.Contains(c.Name)).Take(Batch).ToList();
                if (need.Count == 0) break;
                var names = new JsonArray();
                foreach (Clip c in need) { _asked.Add(c.Name); names.Add((JsonNode?)c.Name); }
                CommandResult r = await _ctx.CallAsync("clips.thumbs", new JsonObject { ["names"] = names });
                if (!ReferenceEquals(win, _win) || _closing) return;
                JsonElement paths = Get(r.Result, "thumbs"), whys = Get(r.Result, "whys");
                foreach (Clip c in need) {
                    string path = Str(paths, c.Name), why = path.Length > 0 ? "" : r.Ok ? Str(whys, c.Name) : Why(r);
                    if (!_index.TryGetValue(c.Name, out int i) || _clips[i] != c) { _asked.Remove(c.Name); continue; }   // it changed meanwhile
                    _thumbs[c.Name] = (c, path.Length > 0 ? path : null, why);
                    if (c.Name == _view && c.Video && path.Length > 0 && _poster.Source == null) _poster.Source = new BitmapImage(new Uri(path));
                    if (_cards.TryGetValue(c.Name, out Card? card)) Paint(card, path.Length > 0 ? path : null, why, fade: true);
                }
            }
        }
        finally { _asking = false; }
    }

    void Paint(Card c, string? path, string why, bool fade)
    {
        if (path == null) {
            // the film tile stays, and says why it is not a picture
            ToolTipService.SetToolTip(c.At, c.Of.Name + "\nNo picture: " + (why.Length > 0 ? Bare(why) : "no reason given"));
            return;
        }
        var bmp = new BitmapImage { DecodePixelWidth = (int)(320 * Math.Min(1.5, _scale)) };
        bmp.ImageOpened += (_, _) => {
            c.Img.Opacity = 1; c.Film.Opacity = 0;
            AutomationProperties.SetItemStatus(c.At, "picture");
            if (fade) LevitateMotion.Play(c.Img, new[] { new Track("opacity", 0, 1, 180, 0, LevitateTokens.Ease) });
        };
        bmp.ImageFailed += (_, e) => ToolTipService.SetToolTip(c.At, c.Of.Name + "\nNo picture: " + Bare(e.ErrorMessage));
        bmp.UriSource = new Uri(path);
        c.Img.Source = bmp;
    }

    // ---- hover scrub (CLIPS-083): one muted player, only while the pointer rests on a video ------------------------------------

    Card? _scrub, _scrubWant;
    MediaPlayer? _scrubP;
    MediaPlayerElement? _scrubEl;
    double _scrubAt;

    void ScrubSoon(Card c)
    {
        ScrubEnd();
        if (!c.Of.Video || Live(c.Of) || _view.Length > 0) return;
        _scrubWant = c;
        _scrubT ??= ClipsUi.Timer(_ctx, 120, () => { if (_scrubWant is { } w) _ = ScrubAsync(w); });
        _scrubT.Stop(); _scrubT.Start();
    }

    async Task ScrubAsync(Card c)
    {
        _scrubWant = null; _scrub = c;
        try {
            StorageFile f = await StorageFile.GetFileFromPathAsync(c.Of.Path);
            if (_scrub != c || _win == null || _closing) return;
            _scrubP = Player(muted: true);
            _scrubP.Source = MediaSource.CreateFromStorageFile(f);
            _scrubEl = new MediaPlayerElement { AreTransportControlsEnabled = false, Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
            _scrubEl.SetMediaPlayer(_scrubP);
            c.Pic.Children.Insert(2, _scrubEl);
            ScrubTo(c, _scrubAt);
        }
        catch (Exception e) when (Caught(e) || e is System.IO.IOException or UnauthorizedAccessException) { ScrubEnd(); }   // the picture stays; opening the clip says why
    }

    void ScrubTo(Card c, double x)
    {
        _scrubAt = Math.Clamp(x, 0, 1);
        if (_scrub != c || _scrubP is not { } p) return;
        c.Line.Width = _scrubAt * c.Pic.ActualWidth;
        double ms = p.PlaybackSession.NaturalDuration.TotalMilliseconds;
        if (ms <= 0) ms = c.Of.Ms;
        p.PlaybackSession.Position = TimeSpan.FromMilliseconds(_scrubAt * ms);
    }

    void ScrubEnd()
    {
        _scrubWant = null; _scrubT?.Stop();
        if (_scrub is { } c) { c.Line.Width = 0; if (_scrubEl != null) c.Pic.Children.Remove(_scrubEl); }
        _scrub = null;
        _scrubEl?.SetMediaPlayer(null); _scrubEl = null;
        LetGo(ref _scrubP);
    }

    void StopList()
    {
        _loadSeq++;
        _changedT?.Stop();
        ScrubEnd();
        foreach (Card c in _cards.Values) c.Img.Source = null;
        _cards.Clear(); _clips.Clear(); _index.Clear(); _groups.Clear(); _spots.Clear(); _heads.Clear(); _thumbs.Clear(); _asked.Clear();
        _loaded = false;
    }
}
