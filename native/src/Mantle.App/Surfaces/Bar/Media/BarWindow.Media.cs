using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Media;
using Mantle.Core.Features.Media;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App;

/// The now-playing chip and its card (lane native-r7-media; bar.js renderMedia / paintMediaChip / mediaDo / openMedia,
/// index.html #media #mchip #mtog). The chip sits in the right island before the separator (Electron: chips, media,
/// tray, sep) and shows only while the host's "media" payload has a session: its artwork (else the app's icon, else a
/// note glyph), the song in its tooltip, and play/pause (absent, not greyed, under the protected media apps rule). A
/// click or right-click toggles the card (key "media": instant, no focus). Every press goes through media.control;
/// in --test that is a dry run (MediaService). Ids: docs/lanes/media.md.
public sealed partial class BarWindow
{
    StackPanel? _media;
    Button? _mchip, _mtog;
    Border? _mart;
    MediaCard? _mcard;
    SurfaceLink? _mediaLink;
    JsonObject? _mediaP;
    double _mediaAt;
    readonly PictureSlot _martPic = new();
    string? _mediaKey, _mchipSaid, _mtogSaid;   // what the chip and its button were last drawn from
    DispatcherTimer? _mediaTick, _spotTick;
    SpotifyCard? _spot;
    bool _mediaIdle, _spotKeys;
    MediaParts? _parts;   // --test: the payload being drawn now

    /// Called once from the bar's start, after the pop-up framework (BarWindow.xaml.cs, after StartQuickSettings).
    void StartMedia()
    {
        // the right island: the panel holding the volume button (BarWindow.xaml has no name on it), found by walking the
        // panels from the root (FrameworkElement.Parent was null here at start on the runner)
        string parentName = VolumeBtn.Parent?.GetType().Name ?? "none";
        if ((PanelOf(Root, VolumeBtn) ?? PanelOf(Pill, VolumeBtn) ?? VolumeBtn.Parent as Panel) is not StackPanel right) { Host.Log.Line($"media: the bar's right island was not found (the volume button's parent is {parentName}), so there is no now-playing chip"); return; }
        _media = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_media, "bar.media");
        AutomationProperties.SetName(_media, "Now playing");
        var style = Root.Resources.TryGetValue("LgBtn", out var st) ? st as Style : null;
        _mart = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5) };
        _mchip = new Button { Style = style, Padding = new Thickness(5, 0, 5, 0), Content = _mart, MinWidth = 0 };
        AutomationProperties.SetAutomationId(_mchip, "bar.media.chip");
        _mtog = new Button { Style = style, Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(-3, 0, 0, 0), MinWidth = 0 };
        AutomationProperties.SetAutomationId(_mtog, "bar.media.toggle");
        _media.Children.Add(_mchip); _media.Children.Add(_mtog);
        right.Children.Insert(0, _media);
        _mcard = new MediaCard(Host.Log.Line, () => Environment.TickCount64, Host.Args.Test);
        _mcard.Control = a => MediaDo(a, "card");
        _mcard.Pick = (aumid, label) => _ = MediaPick(aumid, label);
        _spot = new SpotifyCard(SpotCall, () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), SpotChanged);
        _mcard.Host(_spot);
        _mcard.Spot!.WantKeys = SpotKeys;
        _mchip.Click += (_, _) => OpenMedia();
        _mchip.RightTapped += (_, e) => { e.Handled = true; OpenMedia(); };
        _mtog.Click += (_, _) => MediaDo("toggle", Popups?.OpenKey == "media" ? "card" : "chip");
        if (Popups != null) {
            Popups.Anchor(_mchip);
            Popups.Closed += (key, why) => {
                if (key != "media" || _mcard is not { Open: true }) return;
                _mcard.Open = false;
                _mediaTick?.Stop(); _spotTick?.Stop();
                _spotKeys = false;
                _spot?.Close(); _mcard.Spot?.Drop();
                if (_mediaLink != null) _ = _mediaLink.CallAsync("media.card", new JsonObject { ["open"] = false });
                Host.Log.Line($"media: the card closed ({why})");
                if (_mediaIdle) PaintMediaChip();   // an idle Spotify was kept only while its card was open
            };
            Popups.KeyboardLost += key => { if (key == "media") { _spotKeys = false; Popups.CloseOnKeyboardLost(key); } };   // BAR-401; the search box asks again
        }
    }

    static Panel? PanelOf(UIElement from, UIElement child)
    {
        if (from is Panel p) {
            if (p.Children.Contains(child)) return p;
            foreach (var c in p.Children) if (PanelOf(c, child) is { } hit) return hit;
        } else if (from is Border b && b.Child != null) return PanelOf(b.Child, child);
        return null;
    }

    /// From the host thread's wiring (App.xaml.cs, block "media wiring"), posted here.
    internal void AttachMedia(SurfaceLink link)
    {
        WatchChannels(link);   // BAR-191: the media link also carries downloads and the Helm badge
        _mediaLink = link;
        // read on the host thread, one after the other, so the newest is always the last one drawn
        var reader = new MediaPayloadReader();
        link.On<JsonElement, MediaPayload>(MediaService.Event, reader.Read, m => {
            _parts = MediaParts.Of(Host.Args.Test, Host.Log.Line, DispatcherQueue);
            bool drawn = RenderMedia(m);
            _parts?.End(drawn); _parts = null;
        });
        link.On<JsonElement>(SpotifyFeature.StatusEvent, e => _spot?.Status(Obj(e)), why => _spot?.Unheard(why));
        link.On<JsonElement>(Mantle.Core.Features.AutoPause.AutoPauseFeature.StatusEvent, e => _spot?.AutoPause(Obj(e)));
    }
    static JsonObject? Obj(JsonElement e) => e.ValueKind == JsonValueKind.Object ? JsonNode.Parse(e.GetRawText()) as JsonObject : null;

    // ---- the Spotify section (its words and rules: SpotifyCard; its pixels: SpotifySection)

    /// The session drawn: Windows' own, else an idle Spotify that answers (or whose card is open).
    JsonObject? MediaShown() => SpotifyCardView.Session(MediaView.Shown(_mediaP), _spot?.Connected == true, _mediaIdle && Popups?.OpenKey == "media");

    async System.Threading.Tasks.Task<SpotAnswer> SpotCall(string verb, JsonObject args)
    {
        if (_mediaLink == null) return new SpotAnswer(false, null, "Mantle is still starting");
        var r = await _mediaLink.CallAsync(verb, args);
        return new SpotAnswer(r.Ok, r.Ok ? Obj(r.Result) : null, r.Error);
    }

    /// Spotify came or went (the chip appears or leaves with it), or the open section has something new to draw.
    void SpotChanged()
    {
        if (_media == null) return;
        if (MediaShown() == null != (_media.Visibility == Visibility.Collapsed)) PaintMediaChip();
        else if (_mcard is { Open: true }) PaintMediaCard();
        ArmSpot();
    }

    /// One timer, only while the card is open and only for the next thing that is due.
    void ArmSpot()
    {
        _spotTick?.Stop();
        if (_mcard is not { Open: true } || _spot?.Wait() is not { } ms) return;
        if (_spotTick == null) {
            _spotTick = new DispatcherTimer();
            _spotTick.Tick += (_, _) => {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                _spotTick.Stop();
                _spot?.Tick();
                ArmSpot();
            };
        }
        _spotTick.Interval = TimeSpan.FromMilliseconds(Math.Max(50, ms));
        _spotTick.Start();
    }

    public const string SpotKeysEnv = "MANTLE_TEST_SPOT_KEYS";
    /// The search box was pressed: the card opens without the keyboard, so it is asked for now.
    void SpotKeys()
    {
        if (_spotKeys || Popups == null || Popups.OpenKey != "media") return;
        bool allowed = !Host.Args.Test || (Host.Env(SpotKeysEnv) == "1" && !Host.Quiet);
        var (ok, words) = allowed ? Popups.TakeKeyboard("media") : (false, "a test instance never takes the keyboard from whoever is at the machine");
        _spotKeys = ok;
        if (ok) _mcard?.Spot?.FocusSearch();
        _spot?.Typing(ok, words);
    }

    /// Esc on the open card: true when it undid something in the Spotify section, so the card stays.
    internal bool MediaEscape()
    {
        if (_mcard is not { Open: true, Spot: { } spot } || _spot == null) return false;
        var (search, more) = spot.Near();
        return _spot.Escape(search, more);
    }

    /// renderMedia(): keep the payload, raise or clear "Now playing not reading", paint the chip (and the open card). Windows
    /// tells one change in several events: a payload that draws what is already there only moves the open card's position.
    bool RenderMedia(MediaPayload m)
    {
        var p = _mediaP = m.Body;
        _mediaAt = Environment.TickCount64;
        if (p != null && p["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && !ok && p["pending"] == null) {
            if (_chips.Fail("media", "Now playing not reading", MediaService.Str(p["reason"]) ?? "what is playing could not be read, and no reason was given", "warn")) RenderPip(force: true);
        } else if (_chips.Clear("media")) RenderPip(force: true);
        _parts?.Mark("pip");
        if (m.Key == _mediaKey) {
            if (_mcard is { Open: true } && MediaShown() is { } s) Tick(_mcard.Place(p, s, _mediaAt));
            return false;
        }
        _mediaKey = m.Key;
        PaintMediaChip();
        return true;
    }

    void PaintMediaChip()
    {
        if (_media == null || _mchip == null || _mtog == null || _mart == null) return;
        var s = MediaShown();
        bool idle = _mediaIdle = SpotifyCardView.IsIdle(s);
        _media.Visibility = s == null ? Visibility.Collapsed : Visibility.Visible;
        IslandSep();   // the islands look: the divider only follows now playing or the tray (BarWindow.Islands.cs)
        if (s == null) {
            if (Popups?.OpenKey == "media") Popups.Close("nothing is playing any more");
            Host.Log.Line("media: the chip is hidden (no session shown)");
            return;
        }
        _parts?.Mark("session");
        bool playing = MediaService.Bool(s["playing"]);
        string? art = MediaService.Str(s["artwork"]);
        string? src = art ?? MediaService.Str(s["app"]?["icon"]);
        _parts?.Mark("picture's text");
        _mart.Background = MTok(Surfaces.Bar.Frame.BarGeometry.Islands ? "LvBarTile" : "LgTile");   // islands: look.css .app-ic fill-2 (Theme/Levitate.xaml)
        double size = art != null ? 20 : 14;
        _ = _martPic.Put(src, MediaPics.Read, img => _mart.Child = img != null
            ? new Image { Source = img, Width = size, Height = size, Stretch = size >= 20 ? Stretch.UniformToFill : Stretch.Uniform }
            : MediaPics.Glyph("note", 12, MTok(IslandIconKey("LgInk2"))), Host.Log.Line);
        _parts?.Mark("picture");
        string tip = idle ? SpotifyCardView.IdleTip : MediaView.ChipTip(s);
        string doing = idle ? "idle" : playing ? "playing" : "paused", said = doing + "\n" + tip;
        if (said != _mchipSaid) {
            _mchipSaid = said;
            ToolTipService.SetToolTip(_mchip, tip);
            AutomationProperties.SetName(_mchip, idle ? tip.Split('\n')[0] : MediaView.Line(s));
            AutomationProperties.SetHelpText(_mchip, tip);
            AutomationProperties.SetItemStatus(_mchip, doing);
        }
        _parts?.Mark("chip's words");
        bool guarded = idle || MediaView.Guarded(s);   // idle: there is no song to play or pause
        _mtog.Visibility = guarded ? Visibility.Collapsed : Visibility.Visible;   // absent, not greyed
        if (!guarded) {
            var can = MediaView.Can(s, "toggle");
            string g = playing ? "pause" : "play";
            var ink = MTok(can.Ok ? IslandIconKey("LgInk") : "LgInk3");   // a control that cannot act stays dimmed
            string tt = MediaView.ToggleTip(s), from = string.Join('\n', g, can.Ok, tt, (ink as SolidColorBrush)?.Color);
            if (from != _mtogSaid) {
                _mtogSaid = from;
                var glyph = MediaPics.Glyph(g, 12, ink);
                if (!can.Ok) glyph.Opacity = .5;
                _mtog.Content = glyph;
                ToolTipService.SetToolTip(_mtog, tt);
                AutomationProperties.SetName(_mtog, tt);
                AutomationProperties.SetItemStatus(_mtog, g + (can.Ok ? "" : "; off"));
            }
        }
        _parts?.Mark("play/pause");
        Host.Log.Line($"media: the chip shows {MediaView.App(s)} ({doing}{(guarded && !idle ? ", controls off" : "")})");
        _parts?.Mark("log");
        if (_mcard is { Open: true }) _spot?.Shown(s);   // answers with SpotChanged, which paints the card
    }

    /// mediaDo(): a press the app does not accept says why (in the card, or a chip from the bar); a second press while
    /// one is in flight is ignored; a refusal says "<verb> did not happen: <why>".
    void MediaDo(string action, string where)
    {
        var s = MediaShown();
        if (_mcard == null) return;
        var (send, say) = MediaView.Press(s, action, _mcard.Busy);
        if (say != null) { MediaSay(say, where); return; }
        if (!send || _mediaLink == null) return;
        _mcard.Busy = action;
        if (Popups?.OpenKey == "media") PaintMediaCard();
        _ = MediaSend(action, MediaService.Str(s!["aumid"])!, where);
    }

    async System.Threading.Tasks.Task MediaSend(string action, string aumid, string where)
    {
        var r = await _mediaLink!.CallAsync("media.control", new JsonObject { ["aumid"] = aumid, ["action"] = action });
        if (r.Ok) {
            _mcard!.Note = "";
            if (_chips.Clear("mediactl")) RenderPip(force: true);
        } else MediaSay(MediaView.DidNotHappen(action, r.Error), where);
        _mcard!.Busy = "";
        if (Popups?.OpenKey == "media") PaintMediaCard();
    }

    /// mediaSay(): into the open card's note, or a warn chip when it came from the bar.
    void MediaSay(string text, string where)
    {
        Host.Log.Line($"media: {where}: {text}");
        if (where == "card" && Popups?.OpenKey == "media" && _mcard != null) { _mcard.Note = text; PaintMediaCard(); }
        else if (_chips.Fail("mediactl", "Playback did not respond", text, "warn")) RenderPip(force: true);
    }

    async System.Threading.Tasks.Task MediaPick(string? aumid, string label)
    {
        if (_mediaLink == null) return;
        Host.Log.Line($"media: the card picked {label} ({aumid ?? "automatic"})");
        var r = await _mediaLink.CallAsync("media.select", new JsonObject { ["aumid"] = aumid });
        // the answer is the payload that was just published: it came, in its turn, through AttachMedia. Drawn from here too, an
        // older song could land on a newer one.
        if (r.Ok) { if (_mcard is { Note.Length: > 0 }) { _mcard.Note = ""; if (Popups?.OpenKey == "media") PaintMediaCard(); } }
        else MediaSay(MediaView.NotSwitched(aumid, label, r.Error), "card");
    }

    /// The bar's theme changed (BarWindow.SetTheme): an open card repaints at once in it (MediaCard.Theme), from the payload
    /// it already shows; a closed one is painted in the theme when it opens (OpenMedia).
    void MediaTheme()
    {
        // the chip, whenever a session is shown: its tile, play/pause glyph and (picture key reset) note glyph take the new
        // theme now, not at the next track update (PaintMediaChip also repaints an open card in place)
        if (_media != null && MediaShown() != null) { _martPic.Forget(); PaintMediaChip(); }
        if (_mcard != null && Popups?.OpenKey == "media") _mcard.Theme(Dark);
    }

    /// openMedia(): toggle the card above the chip; opening re-reads media.get so the position and buttons are fresh.
    void OpenMedia()
    {
        if (_mcard == null || Popups == null || _mchip == null) return;
        var s = MediaShown();
        _popAnchor = _mchip;
        bool closing = Popups.OpenKey == "media";
        if (!closing) _spot?.Open(s);   // before the measuring, so the card opens with room for its Spotify part
        if (!closing && s != null) { _mcard.Note = ""; _mcard.Paint(_mediaP, s, _mediaAt, Dark); }
        double h = closing || s == null ? 200 : Math.Min(600, _mcard.Need());
        var card = _mcard;
        Popups.Toggle(new PopupKind("media", "Now playing", MediaCard.WidthDip, h, Focusable: false, Instant: true, Away: true, () => card.Root, Levitate: true, Pressable: e => card.Spot?.Pressable(e)), _mchip);
        if (card.Open) return;
        if (Popups.OpenKey != "media") { if (!closing) { _spot?.Close(); card.Spot?.Drop(); } return; }   // this same click had just closed it
        card.Open = true;
        SpotChanged();   // measured again now that it is in its window; the ticks start
        Host.Log.Line($"media: the card opened ({MediaCard.WidthDip}x{Popups.HeightOf("media")} DIP, {(card.Spot?.Root.Visibility == Visibility.Visible ? "with" : "without")} the Spotify part; measured {h} before it was shown)");
        if (_mediaLink == null) return;
        _ = _mediaLink.CallAsync("media.card", new JsonObject { ["open"] = true });
        _ = Refresh(_mediaLink);
        async System.Threading.Tasks.Task Refresh(SurfaceLink link)
        {
            var r = await link.CallAsync("media.get");
            if (!r.Ok) MediaSay(MediaView.NotRefreshed(r.Error), "card");   // read: it came through AttachMedia, as every payload
        }
    }

    /// mediaPaint(): repaint in place, ask for the room it needs, and tick the progress while playing. The pop-up itself
    /// knows the height it has: one remembered here was the last opening's, and the card stayed cut off.
    void PaintMediaCard()
    {
        var s = MediaShown();
        if (_mcard == null || s == null || Popups == null) return;
        _parts?.Mark("card's session");
        _mcard.Paint(_mediaP, s, _mediaAt, Dark);
        _parts?.Mark("card");
        double h = Math.Min(600, _mcard.Need());
        _parts?.Mark("card's height");
        if (Popups.OpenKey == "media" && !Popups.Resize("media", h)) {
            _mcard.Note = MediaView.CutOff("the pop-up could not be made taller");
            _mcard.Paint(_mediaP, s, _mediaAt, Dark);
        }
        _parts?.Mark("pop-up");
        Tick(MediaView.Pos(s, 0) != null && MediaService.Bool(s["playing"]));
    }

    void Tick(bool on)
    {
        _mediaTick ??= MakeTick();
        if (on) _mediaTick.Start(); else _mediaTick.Stop();
    }

    DispatcherTimer MakeTick()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            var cur = MediaShown();
            if (Popups?.OpenKey != "media" || cur == null || _mcard == null || !_mcard.PaintProgress(cur, _mediaAt)) t.Stop();
        };
        return t;
    }

    /// The bar theme's --lg-* token (or the islands look's LvBar* one), read in code. Lane r15-bar-light: the search goes
    /// into nested merged dictionaries (Theme.xaml merges Tokens.xaml and Levitate.xaml), so an LvBar* key is found for the
    /// BAR's theme, not the app's.
    Brush MTok(string key)
    {
        string theme = Dark ? "Dark" : "Light";
        foreach (var d in Application.Current.Resources.MergedDictionaries)
            if (d is not XamlControlsResources && MFind(d, key, theme, 0) is Brush b) return b;
        return (Brush)(Application.Current.Resources.TryGetValue(key, out var x) && x is Brush bb ? bb : new SolidColorBrush());
    }

    static object? MFind(ResourceDictionary d, string key, string theme, int depth)
    {
        if (d.ThemeDictionaries.TryGetValue(theme, out var td) && td is ResourceDictionary t && t.TryGetValue(key, out var v) && v is Brush) return v;
        if (depth >= 4) return null;
        foreach (var m in d.MergedDictionaries) if (MFind(m, key, theme, depth + 1) is { } x) return x;
        return null;
    }
}
