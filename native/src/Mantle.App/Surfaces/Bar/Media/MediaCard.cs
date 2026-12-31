using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.Media;
using Mantle.Core.Features.Spotify;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.Media;

/// <summary>
/// The now-playing card (bar.js buildMediaPop / mediaPaint, bar.css .mcard .mc-*): artwork, title, "artist · album",
/// the app line, the progress hairline (a local 1 s tick only while open and playing), Previous / Play-Pause / Next (a
/// button the app does not accept is greyed but still clickable and says why), the lock box under the protected media
/// apps rule, the note, the source list (two or more apps) and the "Updates every 10 s" foot. Code-built; the theme's
/// tokens are read on every paint. UI thread only. Ids: docs/lanes/media.md.
/// In the islands look it is a levitated panel (apps-r3/mantle-bar panels/media.css .mc): 320 wide, 16 in from its edge,
/// round controls, no border of its own.
/// </summary>
internal sealed class MediaCard
{
    /// The islands look: PanelInk.Islands, fixed for the run (the pop-up host levitates the card).
    static bool Lv => PanelInk.Islands;
    /// A measure of the Electron look, or the islands look's.
    static double M(double electron, double islands) => Lv ? islands : electron;
    public static double WidthDip => M(300, 320);
    static double PadX => M(12, 16);
    static double PadY => M(11, 16);
    /// What the content gets: the Electron look's hairline takes 1 on each side, a levitated pop-up has none.
    static double InnerDip => WidthDip - 2 * PadX - M(2, 0);
    static double NoteSize => M(26, 24);

    public readonly Grid Root = new();
    readonly StackPanel _stack = new() { Width = InnerDip };
    readonly Border _art = new() { Width = 72, Height = 72, CornerRadius = new CornerRadius(M(10, 8)), BorderThickness = new Thickness(M(1, 0)) };
    readonly TextBlock _title = T(M(14, 16)), _artist = T(M(12.5, 12)), _appTxt = T(M(12.5, 11)), _now = T(M(12.5, 11)), _dur = T(M(12.5, 11)), _progWhy = T(M(12.5, 12)),
        _lockHead = T(M(12.5, 12)), _lockHow = T(M(11.5, 11)), _note = T(M(12.5, 12)), _srcWhy = T(M(11.5, 11)), _foot = T(M(11.5, 11));
    readonly Border _appIco = new() { Width = M(14, 16), Height = M(14, 16), CornerRadius = new CornerRadius(M(3, 4)) };
    readonly StackPanel _app = new() { Orientation = Orientation.Horizontal, Spacing = M(6, 8), Margin = new Thickness(0, M(6, 8), 0, 0) };
    readonly StackPanel _prog = new() { Margin = new Thickness(0, M(12, 16), 0, 0) };
    readonly Border _track = new() { Height = M(2, 4), CornerRadius = new CornerRadius(M(1, 2)) }, _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(M(0, 2)) };
    readonly StackPanel _ctl = new() { Orientation = Orientation.Horizontal, Spacing = M(8, 12), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, M(8, 4), 0, 0) };
    readonly Dictionary<string, Button> _btns = new(StringComparer.Ordinal);
    readonly Border _lock = new() { Padding = new Thickness(M(10, 12), M(9, 12), M(10, 12), M(9, 12)), Margin = new Thickness(0, 12, 0, 0) };
    readonly Border _src = new() { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, M(9, 12), 0, 0), Margin = new Thickness(0, M(10, 12), 0, 0) };
    readonly StackPanel _srcList = new() { Spacing = M(1, 4) };
    readonly Dictionary<string, Button> _srcBtns = new(StringComparer.Ordinal);
    /// The islands look: each button's own hover and press fill, put in its resources when it is built and recoloured per paint.
    readonly Dictionary<Button, (SolidColorBrush Over, SolidColorBrush Press)> _fills = new();
    Button? _srcAuto;
    string? _srcKeys;
    readonly SourceSettle _settle = new();
    bool _artBroken;
    readonly PictureSlot _artPic = new(), _icoPic = new();

    readonly Action<string> _log;
    readonly Func<double> _now0;
    readonly bool _test;
    bool _dark;
    // what the last Paint drew from (the payload, the session shown, when the payload arrived): Theme repaints from these,
    // so a theme flip never re-reads the session
    JsonObject? _p, _s;
    double _readAt;

    /// What the card asks of the bar: send a control, pick a source, re-ask for room.
    public Action<string>? Control;
    public Action<string?, string>? Pick;
    public Action<double>? Room;

    public string Note { get; set; } = "";
    public string Busy { get; set; } = "";
    public bool Open { get; set; }

    public MediaCard(Action<string> log, Func<double> nowMs, bool test = false)
    {
        _log = log; _now0 = nowMs; _test = test;
        Uia(Root, "media.card", "Now playing");
        Root.Padding = new Thickness(PadX, PadY, PadX, PadY);
        Root.Children.Add(_stack);
        // head: art + meta (.mc-head, gap 12)
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Uia(_art, "media.card.art", "Artwork");
        head.Children.Add(_art);
        var meta = new StackPanel { Padding = new Thickness(0, M(2, 0), 0, 0), VerticalAlignment = Lv ? VerticalAlignment.Center : VerticalAlignment.Stretch };
        if (Lv) { _title.LineHeight = 16 * 1.3; _note.TextAlignment = TextAlignment.Center; }
        Grid.SetColumn(meta, 1);
        _title.FontWeight = FontWeights.SemiBold; _title.MaxLines = 2; _title.TextWrapping = TextWrapping.WrapWholeWords; _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _artist.Margin = new Thickness(0, M(2, 4), 0, 0); _artist.TextTrimming = TextTrimming.CharacterEllipsis;
        Uia(_title, "media.card.title", ""); Uia(_artist, "media.card.artist", ""); Uia(_appTxt, "media.card.app", "");
        _appTxt.TextTrimming = TextTrimming.CharacterEllipsis;
        _app.Children.Add(_appIco); _app.Children.Add(_appTxt);
        meta.Children.Add(_title); meta.Children.Add(_artist); meta.Children.Add(_app);
        head.Children.Add(meta);
        _stack.Children.Add(head);
        // progress (.mc-prog: a hairline, not a slider)
        _track.Child = _fill;
        var times = new Grid { Margin = new Thickness(0, M(5, 8), 0, 0) };
        _dur.HorizontalAlignment = HorizontalAlignment.Right;
        times.Children.Add(_now); times.Children.Add(_dur);
        Uia(_prog, "media.card.prog", "Progress"); Uia(_now, "media.card.now", ""); Uia(_dur, "media.card.dur", "");
        _prog.Children.Add(_track); _prog.Children.Add(times);
        _stack.Children.Add(_prog);
        _progWhy.Margin = new Thickness(0, 10, 0, 0); _progWhy.TextWrapping = TextWrapping.Wrap; _progWhy.LineHeight = M(12.5, 12) * 1.45;   // bar.css .mc-progwhy: the pop-up's 12.5px, line-height 1.45
        Uia(_progWhy, "media.card.progwhy", "");
        _stack.Children.Add(_progWhy);
        // transport
        foreach (var a in new[] { "previous", "toggle", "next" }) {
            var b = new Button { Width = a == "toggle" ? 44 : 36, Height = a == "toggle" ? M(36, 44) : M(32, 36), Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, BorderThickness = new Thickness(0), IsTabStop = true };
            Uia(b, "media.card." + a, a);
            OwnFills(b);
            var act = a;
            b.Click += (_, _) => Control?.Invoke(act);
            _btns[a] = b;
            _ctl.Children.Add(b);
        }
        _stack.Children.Add(_ctl);
        // the protected media apps rule's lock box
        var lockStack = new StackPanel();
        _lockHow.Margin = new Thickness(0, 3, 0, 0); _lockHow.TextWrapping = TextWrapping.Wrap; _lockHead.TextWrapping = TextWrapping.Wrap;
        Uia(_lock, "media.card.lock", "Controls off"); Uia(_lockHead, "media.card.lockhead", ""); Uia(_lockHow, "media.card.lockhow", "");
        lockStack.Children.Add(_lockHead); lockStack.Children.Add(_lockHow);
        _lock.Child = lockStack;
        _stack.Children.Add(_lock);
        _note.Margin = new Thickness(0, M(10, 8), 0, 0); _note.TextWrapping = TextWrapping.Wrap;
        Uia(_note, "media.card.note", "");
        _stack.Children.Add(_note);
        // the source list
        var srcStack = new StackPanel();
        _srcWhy.Margin = Lv ? new Thickness(8, 0, 8, 4) : new Thickness(0, 0, 0, 5); _srcWhy.TextWrapping = TextWrapping.Wrap;
        Uia(_src, "media.card.src", "Sources"); Uia(_srcWhy, "media.card.srcwhy", "");
        srcStack.Children.Add(_srcWhy); srcStack.Children.Add(_srcList);
        // The list's place is read after each layout pass too, not only at paint (before layout) and at a click: a
        // paint-time read is pre-layout, so the first click after it saw a "move" that had happened long before.
        _srcList.LayoutUpdated += (_, _) => Moved();
        _src.Child = srcStack;
        _stack.Children.Add(_src);
        _foot.Margin = new Thickness(0, 10, 0, 0); _foot.TextWrapping = TextWrapping.Wrap;
        Uia(_foot, "media.card.foot", "");
        _stack.Children.Add(_foot);
    }

    SpotifyCard? _spotify;
    /// The Spotify section, once <see cref="Host"/> put it in.
    public SpotifySection? Spot { get; private set; }

    /// Spotify's part goes between the controls and the source list. It draws nothing for another app's session.
    public void Host(SpotifyCard card)
    {
        _spotify = card;
        Spot = new SpotifySection(card, B, _log, _test);
        _stack.Children.Insert(_stack.Children.IndexOf(_src), Spot.Root);
    }

    /// Repaint from the payload and the session shown (<paramref name="readAt"/>: when the payload arrived).
    public void Paint(JsonObject? p, JsonObject s, double readAt, bool dark)
    {
        _p = p; _s = s; _readAt = readAt;
        _dark = dark;
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        string app = MediaView.App(s);
        // art: the artwork, else the app's icon small on a tile, else the note glyph
        bool idle = SpotifyCardView.IsIdle(s);
        string? given = MediaService.Str(s["artwork"]), artwork = given ?? _spotify?.Cover(s);   // Windows' own, else Spotify's for the same song
        string? src = artwork ?? MediaService.Str(s["app"]?["icon"]);
        _art.Background = B("LgTile"); _art.BorderBrush = B("LgEdgeOut");
        string? artTip = given == artwork ? MediaView.ArtTip(s) : null;
        ToolTipService.SetToolTip(_art, artTip);
        AutomationProperties.SetItemStatus(_art, artTip ?? "");
        SetPic(src, artwork != null ? 72 : 32);
        AutomationProperties.SetHelpText(_art, _artBroken ? "none" : artwork != null ? "art" : src != null ? "app" : "none");
        _title.Text = idle ? SpotifyCardView.IdleTitle : MediaService.Str(s["title"]) is { Length: > 0 } t ? t : app;
        ToolTipService.SetToolTip(_title, MediaService.Str(s["title"]));
        var (artistText, why) = idle ? (SpotifyCardView.IdleArtist, false) : MediaView.ArtistLine(s);
        _artist.Text = artistText; _artist.TextWrapping = why ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _appTxt.Text = app + " · " + MediaView.Status(s);
        string? ico = MediaService.Str(s["app"]?["icon"]);
        SetIcon(_appIco, ico, app, _icoPic);
        foreach (var tb in new[] { _title, _lockHead }) tb.Foreground = B("LgInk");
        _artist.Foreground = B(why ? "LgInk3" : "LgInk2");
        foreach (var tb in new[] { _appTxt, _now, _dur, _progWhy, _lockHow, _srcWhy, _foot }) tb.Foreground = B("LgInk3");
        _note.Foreground = B("LgInk2");
        PaintProgress(s, readAt);
        bool guarded = MediaView.Guarded(s);
        _ctl.Visibility = guarded ? Visibility.Collapsed : Visibility.Visible;
        _lock.Visibility = guarded ? Visibility.Visible : Visibility.Collapsed;
        _lock.Background = B("LgSunk"); _lock.CornerRadius = new CornerRadius(8);
        if (guarded) {
            _lockHead.Text = MediaService.Str(s["controls"]?["reason"]) ?? "controls are off for this session";
            string? how = MediaService.Str(s["controls"]?["how"]);
            _lockHow.Inlines.Clear();
            // a --flag is one word: its hyphens are non-breaking, so it is never split across lines
            foreach (var (text, flag) in MediaView.HowParts(how)) _lockHow.Inlines.Add(new Run { Text = flag ? text.Replace('-', '‑') : text });
            _lockHow.Visibility = string.IsNullOrEmpty(how) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(_lockHow, how ?? "");
        } else {
            bool playing = MediaService.Bool(s["playing"]);
            foreach (var a in new[] { "previous", "toggle", "next" }) {
                var b = _btns[a];
                var can = MediaView.Can(s, a);
                string g = a == "toggle" ? (playing ? "pause" : "play") : a;
                var ink = B(can.Ok ? "LgInk" : Lv ? "LvBarInk4" : "LgInk3");
                string label = a == "toggle" ? (playing ? "Pause" : "Play") : a == "next" ? "Next track" : "Previous track";
                string tip = can.Ok ? label : label + ": " + can.Why;
                if (Same(b, string.Join('\u0001', g, can.Ok, tip, Busy == a, _dark, Hex(ink)))) continue;
                var glyph = MediaPics.Glyph(g, a == "toggle" ? 16 : 14, ink);
                if (!can.Ok && !Lv) glyph.Opacity = .45;
                b.Content = glyph;
                b.Background = a == "toggle" ? B(Lv ? "LvBarFillOn" : "LgSunk") : new SolidColorBrush();
                b.CornerRadius = new CornerRadius(M(6, b.Height / 2));   // .mc-btn: round, the main one 44 on fill-2
                if (!can.Ok) Fills(b, a == "toggle" ? "LvBarFillOn" : null, a == "toggle" ? "LvBarFillOn" : null);   // it cannot act: no answer to the pointer
                else Fills(b, a == "toggle" ? "LvBarFillStrong" : "LvBarFillHover", a == "toggle" ? "LvBarFillOn" : "LvBarFillPressed");
                b.Opacity = Busy == a ? .55 : 1;
                ToolTipService.SetToolTip(b, tip);
                AutomationProperties.SetName(b, tip);
                AutomationProperties.SetItemStatus(b, (can.Ok ? "on" : "off") + (Busy == a ? "; busy" : "") + "; " + g);
            }
        }
        _app.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        if (idle) _prog.Visibility = _progWhy.Visibility = _ctl.Visibility = _lock.Visibility = Visibility.Collapsed;   // no song: nothing to place or press
        if (_spotify != null) Spot?.Paint(_spotify.Paint(), dark);
        _note.Text = Note;
        AutomationProperties.SetName(_note, Note);
        _note.Visibility = Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PaintSources(p, s);
        _foot.Text = MediaView.Foot(p);
        AutomationProperties.SetName(_foot, _foot.Text);
        _foot.Visibility = _foot.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var tb in new[] { _title, _artist, _appTxt, _progWhy, _lockHead, _srcWhy }) AutomationProperties.SetName(tb, tb.Text);
    }

    /// The bar's theme changed while the card is OPEN (BarWindow.MediaTheme): repainted in it at once from the payload
    /// and session it already shows. No media.get, no new picture load for the artwork or the app icon, and no tick
    /// restarted; the position is the same local-clock read the 1 s tick makes, and the note and a press in flight stay.
    /// The card pins its own root theme, so the pop-up host's re-theme alone does not reach it. Only element brushes are
    /// set here: no Resources key is written. --test says the inks the title and the artist draw with now.
    public void Theme(bool dark)
    {
        if (_s != null) Paint(_p, _s, _readAt, dark);
        else { _dark = dark; Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light; }
        PaintPics();
        if (_test)
            _log("media: theme " + (dark ? "dark" : "light") + ": title ink " + Hex(_title.Foreground) + ", artist ink " + Hex(_artist.Foreground));
    }

    /// The pictures' own inks, which Paint leaves as they were when the picture's source did not change: the art's note
    /// glyph (SetPic's fallback, drawn again in the same size and token) and the app icon's letter and tile (SetIcon's).
    void PaintPics()
    {
        if (_art.Child is Viewbox) _art.Child = MediaPics.Glyph("note", NoteSize, B("LgInk2"));
        if (_appIco.Child is TextBlock letter) letter.Foreground = B("LgInk");
        if (_appIco.Background != null) _appIco.Background = B("LgTile");
    }

    static string Hex(Brush? b) => b is SolidColorBrush s ? $"#{s.Color.A:X2}{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}" : b?.GetType().Name ?? "(none)";

    /// A payload that draws what is already there: only the position moves. True when it should tick again in 1 s.
    public bool Place(JsonObject? p, JsonObject s, double readAt)
    {
        _p = p; _s = s; _readAt = readAt;
        return PaintProgress(s, readAt);
    }

    /// The progress hairline from the local clock; true when it should tick again in 1 s.
    public bool PaintProgress(JsonObject s, double readAt)
    {
        var pos = MediaView.Pos(s, _now0() - readAt);
        _prog.Visibility = pos != null ? Visibility.Visible : Visibility.Collapsed;
        _progWhy.Visibility = pos != null ? Visibility.Collapsed : Visibility.Visible;
        _track.Background = B(Lv ? "LvBarFillOn" : "LgEdgeOut"); _fill.Background = B("LgInk2");
        if (pos is { } p) {
            _fill.Width = Math.Max(0, InnerDip * p.Pos / p.Dur);
            _now.Text = MediaView.FmtMs(p.Pos); _dur.Text = MediaView.FmtMs(p.Dur);
            AutomationProperties.SetName(_now, _now.Text); AutomationProperties.SetName(_dur, _dur.Text);
        } else {
            _progWhy.Text = MediaView.NoPosition(s);
            AutomationProperties.SetName(_progWhy, _progWhy.Text);
        }
        return pos != null && MediaService.Bool(s["playing"]);
    }

    void PaintSources(JsonObject? p, JsonObject s)
    {
        var v = MediaView.Sources(p, s);
        _src.Visibility = v.Shown ? Visibility.Visible : Visibility.Collapsed;
        _src.BorderBrush = B("LgEdgeOut");
        _srcWhy.Text = v.Why;
        if (!v.Shown) { Moved(); return; }
        string keys = string.Join("\u0001", v.Rows.Select(r => r.Aumid.ToLowerInvariant()));
        if (keys != _srcKeys) {
            // rows are rebuilt only when the set of apps changes, and never reorder otherwise
            if (_srcKeys != null) _settle.Rebuilt(_now0());
            _srcKeys = keys;
            _srcList.Children.Clear();
            foreach (var old in _srcBtns.Values) { _fills.Remove(old); _drawn.Remove(old); }
            if (_srcAuto != null) { _fills.Remove(_srcAuto); _drawn.Remove(_srcAuto); }
            _srcBtns.Clear();
            foreach (var r in v.Rows) {
                var b = SrcButton("media.card.src." + r.Aumid.ToLowerInvariant());
                string aumid = r.Aumid;
                b.Click += (_, _) => {
                    if (AutomationProperties.GetItemStatus(b).StartsWith("on", StringComparison.Ordinal) && !AutomationProperties.GetItemStatus(b).Contains("gone")) return;
                    Take(aumid, AutomationProperties.GetName(b).Split(" · ")[0]);
                };
                _srcBtns[r.Aumid.ToLowerInvariant()] = b;
                _srcList.Children.Add(b);
            }
            _srcAuto = SrcButton("media.card.src.auto");
            _srcAuto.Click += (_, _) => { if (AutomationProperties.GetItemStatus(_srcAuto).StartsWith("on", StringComparison.Ordinal)) return; Take(null, "Automatic"); };
            _srcList.Children.Add(_srcAuto);
        }
        foreach (var r in v.Rows) {
            if (!_srcBtns.TryGetValue(r.Aumid.ToLowerInvariant(), out var b)) continue;
            PaintRow(b, r.Icon, r.Name, r.Text, r.Tip, r.On);
            AutomationProperties.SetItemStatus(b, (r.On ? "on" : "off") + (r.Gone ? "; gone" : ""));
        }
        if (_srcAuto != null) { PaintRow(_srcAuto, null, null, "Automatic", v.AutoTip, v.AutoOn); AutomationProperties.SetItemStatus(_srcAuto, v.AutoOn ? "on" : "off"); }
        Moved();
    }

    /// What each button was last drawn from: a repaint that would draw the same leaves it alone.
    readonly Dictionary<Button, string> _drawn = new();
    bool Same(Button b, string from)
    {
        if (_drawn.TryGetValue(b, out var was) && was == from) return true;
        _drawn[b] = from;
        return false;
    }

    void PaintRow(Button b, string? icon, string? name, string text, string tip, bool on)
    {
        var ink = B(!on ? "LgInk2" : Lv ? "LgInk" : "LgAcc");
        if (Same(b, string.Join('\u0001', SpotifyCardView.PicSig(icon ?? ""), name, text, tip, on, _dark, Hex(ink)))) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (name != null) { var ico = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4) }; SetIcon(ico, icon, name); row.Children.Add(ico); }
        row.Children.Add(new TextBlock { Text = text, FontSize = M(12.5, 12), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ink });
        if (Lv && name == null) row.Padding = new Thickness(24, 0, 0, 0);   // .mc-auto: its words under the apps' names
        b.Content = row;
        b.Background = on ? B(Lv ? "LvBarFillOn" : "LgAccSoft") : new SolidColorBrush();   // .mc-s.on: fill-2, the text ink
        Fills(b, on ? "LvBarFillOn" : "LvBarFillHover", on ? "LvBarFillOn" : "LvBarFillPressed");
        ToolTipService.SetToolTip(b, tip);
        AutomationProperties.SetName(b, text);
        AutomationProperties.SetHelpText(b, tip);
    }

    Button SrcButton(string id)
    {
        var b = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(M(6, 8)), MinHeight = 0 };
        if (Lv) { b.Height = 32; b.Padding = new Thickness(8, 0, 8, 0); }
        OwnFills(b);
        Uia(b, id, "");
        return b;
    }

    /// The islands look: a button answers the pointer with the look's own fills, not WinUI's. Called as it is built.
    void OwnFills(Button b)
    {
        if (!Lv) return;
        SolidColorBrush over = new(), press = new();
        b.Resources["ButtonBackgroundPointerOver"] = over; b.Resources["ButtonBackgroundPressed"] = press;
        _fills[b] = (over, press);
    }
    void Fills(Button b, string? over, string? press)
    {
        if (!_fills.TryGetValue(b, out var f)) return;
        f.Over.Color = Ink(over); f.Press.Color = Ink(press);
        global::Windows.UI.Color Ink(string? key) => key != null && B(key) is SolidColorBrush s ? s.Color : default;
    }

    /// srcMoved(): the list's place on screen; a change stamps the time a click is not taken for (400 ms).
    void Moved()
    {
        try {
            var t = _srcList.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
            _settle.Place(t.Y, t.Y + _srcList.ActualHeight, _now0());
        } catch (ArgumentException) { /* not in a tree yet */ }
    }

    void Take(string? aumid, string label)
    {
        Moved();   // a move since the last paint counts too: it is under the pointer NOW
        if (!_settle.Takes(_now0())) {
            Note = MediaView.NotTaken(label);
            _log($"media: a source click on {label} was not taken (the list moved {Math.Round(_settle.SinceMoveMs(_now0()))} ms ago)");
            _note.Text = Note; AutomationProperties.SetName(_note, Note); _note.Visibility = Visibility.Visible;
            return;
        }
        Pick?.Invoke(aumid, label);
    }

    /// The height the card needs (DIP), measured at its width, once the Spotify list has been given its share.
    public double Need()
    {
        Spot?.Fit(Measured, _src, InnerDip);
        return Measured();
    }
    double Measured()
    {
        Root.Measure(new global::Windows.Foundation.Size(WidthDip, double.PositiveInfinity));
        return Math.Ceiling(Root.DesiredSize.Height);
    }

    void SetPic(string? src, double size) => _ = _artPic.Put(src, x => { _artBroken = false; return MediaPics.Read(x); }, img => {
        _artBroken = img == null && src != null;   // a picture that cannot be drawn: the note glyph, as with none
        if (_artBroken) AutomationProperties.SetHelpText(_art, "none");
        _art.Child = img != null ? new Image { Source = img, Width = size, Height = size, Stretch = size >= 72 ? Stretch.UniformToFill : Stretch.Uniform }
            : MediaPics.Glyph("note", NoteSize, B("LgInk2"));
    }, _log);

    /// The name's letter until the icon is read. A box that is used again brings its own <paramref name="slot"/>.
    void SetIcon(Border box, string? icon, string name, PictureSlot? slot = null) => _ = (slot ?? new()).Put(icon, x => { box.Child = Letter(name); return MediaPics.Read(x); }, img => {
        if (img != null) box.Child = new Image { Source = img, Width = box.Width, Height = box.Height };
        else { box.Child = Letter(name); box.Background = B("LgTile"); }
    }, _log, name);

    TextBlock Letter(string name) => new() {
        Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?", FontSize = 9, FontWeight = FontWeights.SemiBold,
        Foreground = B("LgInk"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    static TextBlock T(double size) => new() { FontSize = size, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI Variable, Segoe UI") };

    static void Uia(FrameworkElement e, string id, string name) { AutomationProperties.SetAutomationId(e, id); AutomationProperties.SetName(e, name); }

    readonly HashSet<string> _missing = new();
    /// The --lg-* token of the card's theme (Theme/Tokens.xaml), or its islands ink (Frame/PanelInk), read in code so a
    /// repaint follows the bar's theme.
    Brush B(string key)
    {
        if (PanelInk.Of(_dark, key, _log) is { } islands) return islands;
        string theme = _dark ? "Dark" : "Light";
        foreach (var d in Application.Current.Resources.MergedDictionaries)
            if (Find(d, key, theme) is Brush b) return b;
        if (_missing.Add(key)) _log($"media: the theme token {key} is missing from Theme/Tokens.xaml, so that part is drawn clear");
        return new SolidColorBrush();
    }
    static object? Find(ResourceDictionary d, string key, string theme)
    {
        if (d.ThemeDictionaries.TryGetValue(theme, out var td) && td is ResourceDictionary t && t.TryGetValue(key, out var v)) return v;
        foreach (var m in d.MergedDictionaries) if (Find(m, key, theme) is { } x) return x;
        return null;
    }
}
