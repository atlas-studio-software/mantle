using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Screenshot;

// What the card looks like: one Levitate island (the same still picture, film and ink as the app's other floating panels),
// the sizes of ui/screenshot/card.css. Built once per window; a card only changes words and what is shown.
internal sealed partial class ShotCardSurface
{
    static FontFamily? _textFont;
    static FontFamily TextFont => _textFont ??= new("Segoe UI Variable Text, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread
    static FontFamily? _icons;
    static FontFamily Icons => _icons ??= new("Segoe Fluent Icons, Segoe MDL2 Assets");   // a XAML object: made at its first use, on the UI thread
    const string GlyphClose = "\uE8BB", GlyphWarn = "\uE7BA", GlyphCheck = "\uE73E", GlyphOpen = "\uE8A7";
    const int SlideInMs = 260, SlideOutMs = 160, FadeInMs = 160, ReducedMs = 120;
    const double SlidePx = 8;

    OwnedInk _ink = null!;
    LevitatePanel? _lev;
    Grid _root = null!, _slide = null!, _picBox = null!;
    LauncherGrid _cardEl = null!;
    Image _shadow = null!, _img = null!;
    Border _shade = null!, _glyphOpen = null!, _check = null!, _time = null!;
    ScaleTransform _timeScale = null!;
    TextBlock _title = null!, _preview = null!, _status = null!, _warnText = null!;
    Microsoft.UI.Xaml.Documents.Run _statusRun = null!;
    Grid _warnRow = null!;
    StackPanel _actions = null!;
    Button _pic = null!, _save = null!, _folder = null!, _copy = null!, _close = null!;
    TextBlock _copyText = null!;
    int _pictureSeq;
    /// A reason only this surface knows (no answer from the feature); the feature's own is on the card.
    string? _warnHere;

    void BuildLook()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        var radius = new CornerRadius(LevitateTokens.CardRadius);
        _lev = new LevitatePanel("screenshot card", radius);

        // the picture
        _img = new Image { Width = 104, Height = 66, Stretch = Stretch.Fill };
        _glyphOpen = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 5, 5), Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Background = _ink.Of(OwnedInk.AccentKey), OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) },
            Child = Glyph(GlyphOpen, 10, OwnedInk.AccentOnKey),
        };
        // Black over the picture, not a picture let through: on a light card a see-through picture gets lighter, not darker.
        _shade = new Border
        {
            Width = 104, Height = 66, Opacity = 0, IsHitTestVisible = false, Background = (Brush)Application.Current.Resources["LgUnfoldBlack"],
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) },
        };
        _pic = new Button
        {
            Width = 104, Height = 66, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8), Content = new Grid { Width = 104, Height = 66, CornerRadius = new CornerRadius(8), Children = { _img, _shade, _glyphOpen } },
        };
        _ink.Dress(_pic, "", "LvBarInk", keep: true, hover: "", pressed: "", disabled: true);
        Named(_pic, "shot.card.picture", "The screenshot");
        _pic.Click += (_, _) => Open(Via(_pic));
        _pic.PointerEntered += (_, _) => PictureLook();
        _pic.PointerExited += (_, _) => PictureLook();
        _pic.GotFocus += (_, _) => PictureLook();
        _pic.LostFocus += (_, _) => PictureLook();
        Focusable(_pic);
        _picBox = new Grid
        {
            Width = 104, Height = 66, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 12, 0),
            Background = _ink.Of("LvBarSunk"),   // also what takes the pointer (and the tooltip) while the picture is not a button yet
            Children = { _pic, new Border { BorderThickness = new Thickness(1), BorderBrush = _ink.Of("LvBarHair"), CornerRadius = new CornerRadius(8), IsHitTestVisible = false } },
        };

        // the words
        _title = Text("shot.card.title", 14, 20, "LvBarInk");
        _title.FontWeight = FontWeights.SemiBold; _title.TextTrimming = TextTrimming.CharacterEllipsis; _title.TextWrapping = TextWrapping.NoWrap;
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);
        _check = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = _ink.Of(OwnedInk.AccentKey), Child = Glyph(GlyphCheck, 8, OwnedInk.AccentOnKey),
        };
        var titleRow = Row(_check, _title);
        titleRow.Margin = new Thickness(0, 0, 28, 0);   // the close button's room, and 8 of air before it
        _preview = Text(null, 13, 18, "LvBarInk");
        _preview.MaxLines = 3; _preview.TextTrimming = TextTrimming.CharacterEllipsis; _preview.TextWrapping = TextWrapping.Wrap;
        Named(_preview, "shot.card.preview", null);
        _status = Text("shot.card.status", 12, 16, "LvBarInk2");
        _status.TextWrapping = TextWrapping.Wrap; _status.MaxLines = 2; _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.Inlines.Add(_statusRun = new Microsoft.UI.Xaml.Documents.Run());
        // on the Run, not the TextBlock: the runner refused the TextBlock (TopBarSurface.Tabular). A refusal costs even figures, never the card
        try { Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_statusRun, FontNumeralAlignment.Tabular); }
        catch (Exception e) when (e is InvalidCastException or System.Runtime.InteropServices.COMException) { _ctx.Log.Line($"tabular figures refused ({PlatformWords.Kind(e)})"); }
        _warnText = Text("shot.card.warn", 12, 16, "LvBarWarn");
        _warnText.TextWrapping = TextWrapping.Wrap; _warnText.MaxLines = 6; _warnText.TextTrimming = TextTrimming.CharacterEllipsis;
        var warnGlyph = Glyph(GlyphWarn, 12, "LvBarWarn");
        warnGlyph.VerticalAlignment = VerticalAlignment.Top; warnGlyph.Margin = new Thickness(0, 2, 5, 0);
        _warnRow = Row(warnGlyph, _warnText);

        // the buttons
        _save = Small("shot.card.save", "Save", accent: true, out _);
        _save.MinWidth = 72;
        _save.Click += (_, _) => Save(Via(_save));
        _folder = Small("shot.card.folder", "Show in folder", accent: false, out _);
        _folder.Click += (_, _) => Folder(Via(_folder));
        _copy = Small("shot.card.copyPath", "Copy path", accent: false, out _copyText);
        _copy.Click += (_, _) => CopyPath(Via(_copy));
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { _save, _folder, _copy } };

        var words = new StackPanel { Spacing = 1, Children = { titleRow, _preview, _status, _warnRow, _actions }, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        var body = new Grid
        {
            Padding = new Thickness(12, 12, 12, 14),
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { _picBox, words },
        };

        _close = new Button
        {
            Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 8, 0),
            Content = new TextBlock { Text = GlyphClose, FontFamily = Icons, FontSize = 10 },
        };
        _ink.Dress(_close, "", "LvBarInk2", keep: true, hoverInk: "LvBarInk", pressedInk: "LvBarInk");
        Named(_close, "shot.card.close", "Close");
        ToolTipService.SetToolTip(_close, "Close");
        _close.Click += (_, _) => Leave("closed");
        Focusable(_close); Presses(_close, LevitateTokens.PressScaleSmall);

        // the time left: a hairline along the bottom that shrinks to nothing
        _timeScale = new ScaleTransform { ScaleX = 1 };
        _time = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Background = _ink.Of(OwnedInk.AccentKey), Opacity = .35, RenderTransform = _timeScale, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(_time, AccessibilityView.Raw);

        _cardEl = new LauncherGrid(AutomationControlType.Pane)
        {
            MinWidth = MinW, MaxWidth = MaxW, MaxHeight = MaxH, CornerRadius = radius, Background = new SolidColorBrush(default),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            TabFocusNavigation = KeyboardNavigationMode.Cycle, IsTabStop = true, UseSystemFocusVisuals = false,
        };
        foreach (var l in _lev.Layers) _cardEl.Children.Add(l);
        _cardEl.Children.Add(body);
        _cardEl.Children.Add(_time);
        _cardEl.Children.Add(_close);
        Named(_cardEl, "shot.card", "Screenshot");
        _cardEl.SizeChanged += (_, _) => { try { Settle(); } catch (Exception e) { _ctx.Log.Line("the card's size could not be followed: " + PlatformWords.Kind(e)); } };
        _cardEl.PointerEntered += (_, _) => SetHover(true);   // CheckHover looks as well
        _cardEl.PointerExited += (_, _) => SetHover(false);
        _cardEl.GotFocus += OnGotFocus;
        _cardEl.LostFocus += (_, _) => LaterKeyFocus();

        _shadow = new Image { Stretch = Stretch.Fill };
        var shadowHost = new Canvas { Children = { _shadow }, IsHitTestVisible = false };   // a canvas asks for no size, so an old shadow never holds the card wide
        Canvas.SetLeft(_shadow, -Halo); Canvas.SetTop(_shadow, -Halo);
        _slide = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(Halo, Halo, Margin, Margin),
            Children = { shadowHost, _cardEl },
        };
        var glide = new Grid { RenderTransform = _lift, Children = { _slide } };
        _root = new Grid { RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light, Children = { glide } };
        _root.PreviewKeyDown += OnKey;
        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Pressed), true);
    }

    // ------------------------------------------------------------------ the card's words

    void Fill(ShotCard c)
    {
        _title.Text = c.Title;
        ToolTipService.SetToolTip(_title, c.Title.Length > 30 ? c.Title : null);
        _check.Visibility = Vis(c.Saved && _savedHere);
        _preview.Text = string.IsNullOrEmpty(c.Preview) ? "" : "“" + c.Preview + "”";
        _preview.Visibility = Vis(_preview.Text.Length > 0);
        _statusRun.Text = c.Status ?? "";
        _status.Visibility = Vis(_statusRun.Text.Length > 0);
        string warn = c.Warn ?? _warnHere ?? "";
        _warnText.Text = warn;
        _warnRow.Visibility = Vis(warn.Length > 0);
        ToolTipService.SetToolTip(_warnText, warn.Length > 160 ? warn : null);

        bool picture = c.Pieces.Count > 0 && c.Kind == "shot";
        _picBox.Visibility = Vis(picture || c.Saved);
        _pic.IsEnabled = c.Saved && !_opening;
        AutomationProperties.SetName(_pic, c.Saved ? "Open " + (c.FileName ?? "the screenshot") : "The screenshot");
        ToolTipService.SetToolTip(_picBox, c.Saved ? "Open " + (c.FileName ?? "the screenshot") : "Copied: press Save to keep it as a file");
        PictureLook();

        _save.Visibility = Vis(c.CanSave && !c.Saved);
        _save.IsEnabled = !_saving;
        string save = _saving ? "Saving…" : !c.Saved && _warnHere != null ? "Try again" : c.SaveLabel;
        ((TextBlock)_save.Content).Text = save;
        AutomationProperties.SetName(_save, save);
        ToolTipService.SetToolTip(_save, "Save it as a PNG in your screenshots folder (Ctrl+S)");
        _folder.Visibility = _copy.Visibility = Vis(c.Saved);
        ToolTipService.SetToolTip(_folder, "Show the file in its folder");
        _actions.Visibility = Vis(c.CanSave || c.Saved);
        if (_copySaid == null) CopyWords("Copy path", null, "Copy the file's full path, to paste into a chat or a terminal");

        FrameworkElementAutomationPeer.FromElement(_title)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    void CopyWords(string text, string? ink, string tip)
    {
        _copyText.Text = text;
        AutomationProperties.SetName(_copy, text);
        if (ink == null) _copyText.ClearValue(TextBlock.ForegroundProperty);
        else _copyText.Foreground = ink == "LvBarWarn" ? _warnText.Foreground : _time.Background;
        ToolTipService.SetToolTip(_copy, tip);
        AutomationProperties.SetHelpText(_copy, tip);       // why it was not copied is said to a screen reader too
    }

    /// Hover or keyboard focus on a picture that opens: it dims a little and shows the open mark. Never a scale (SHOT-100).
    void PictureLook()
    {
        bool on = _pic.IsEnabled && (_pic.IsPointerOver || _pic.FocusState == FocusState.Keyboard);
        _shade.Opacity = !on ? 0 : _pic.IsPressed ? .2 : .1;
        _glyphOpen.Opacity = on ? 1 : 0;
    }

    void LoadPicture(ShotCard c)
    {
        _img.Source = null;
        _pictureSeq = c.Seq;
        if (c.Kind != "shot" || c.Pieces.Count == 0) return;
        int seq = c.Seq; var pieces = c.Pieces; int w = c.W, h = c.H;
        var dq = _ctx.Dispatcher;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            byte[]? px = null; string? bad = null;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { px = ShotCardPicture.Cut(pieces, w, h); } catch (Exception e) { bad = PlatformWords.Why(e); }
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            dq.PostUi("the screenshot card's picture", () =>
            {
                if (_pictureSeq != seq || _card?.Seq != seq || _win == null) return;   // cleared, or a newer card (SHOT-084)
                if (px == null)
                {
                    // the picture itself is where the words say; only this small one could not be read
                    _ctx.Log.Line($"#{seq}: the small picture could not be read ({bad}); the card shows without it");
                    if (!_card.Saved) _picBox.Visibility = Visibility.Collapsed;
                    return;
                }
                _img.Source = CssShadow.FromPixels(px, ShotCardPicture.W, ShotCardPicture.H);
                if (_ctx.Test) _ctx.Log.Line(FormattableString.Invariant($"#{seq}: small picture drawn from {pieces.Count} piece(s) of {w}x{h} in {ms:0} ms"));
            });
        });
    }

    void DropPicture() { _pictureSeq = 0; if (_img != null) _img.Source = null; }

    // ------------------------------------------------------------------ motion

    void SlideIn(bool fresh)
    {
        if (!fresh) { LevitateMotion.Play(_slide, new[] { new Track("opacity", 1, 1, 1, 0, LevitateTokens.Ease), new Track("translateY", 0, 0, 1, 0, LevitateTokens.Ease) }); return; }
        LevitateMotion.Play(_slide, new[]
        {
            new Track("opacity", 0, 1, FadeInMs, 0, LevitateTokens.Ease),
            new Track("translateY", SlidePx, 0, SlideInMs, 0, LevitateTokens.Ease),
        });
    }

    /// Returns how long it takes.
    int SlideOut()
    {
        LevitateMotion.Play(_slide, new[]
        {
            new Track("opacity", 1, 0, SlideOutMs, 0, LevitateTokens.Ease),
            new Track("translateY", 0, SlidePx, SlideOutMs, 0, LevitateTokens.Ease),
        });
        return LevitateMotion.Reduced() ? ReducedMs : SlideOutMs;
    }

    // ------------------------------------------------------------------ pieces

    static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    static void Named(FrameworkElement e, string id, string? name)
    {
        AutomationProperties.SetAutomationId(e, id);
        if (name != null) AutomationProperties.SetName(e, name);
    }

    TextBlock Text(string? id, double size, double line, string ink)
    {
        var t = new TextBlock
        {
            FontFamily = TextFont, FontSize = size, LineHeight = line, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = _ink.Of(ink), IsTextSelectionEnabled = false,
        };
        if (id != null) AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    TextBlock Glyph(string g, double size, string ink)
    {
        var t = new TextBlock { Text = g, FontFamily = Icons, FontSize = size, Foreground = _ink.Of(ink), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);
        return t;
    }

    static Grid Row(FrameworkElement first, FrameworkElement rest)
    {
        Grid.SetColumn(rest, 1);
        return new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { first, rest },
        };
    }

    Button Small(string id, string text, bool accent, out TextBlock label)
    {
        label = new TextBlock { Text = text, FontFamily = TextFont, FontSize = 12, LineHeight = 16 };
        if (accent) label.FontWeight = FontWeights.SemiBold;
        var b = new Button
        {
            Height = 26, MinHeight = 0, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6), Content = label,
        };
        if (accent)
        {
            _ink.Dress(b, OwnedInk.AccentKey, OwnedInk.AccentOnKey, keep: true, hover: OwnedInk.AccentKey, pressed: OwnedInk.AccentKey);
            // "Saving…" is grey, not a faded accent. Written here, once: a live control's own resource keys are never written again
            b.Resources["ButtonBackgroundDisabled"] = _ink.Of("LvBarSunk");
            b.Resources["ButtonForegroundDisabled"] = _ink.Of("LvBarInk2");
            b.Resources["ButtonBorderBrushDisabled"] = _ink.Of("");
            ((SolidColorBrush)b.Resources["ButtonBackgroundPointerOver"]).Opacity = .9;
            ((SolidColorBrush)b.Resources["ButtonBackgroundPressed"]).Opacity = .8;
        }
        else _ink.Dress(b, "LvBarSunk", "LvBarInk", keep: true, disabled: true);
        Named(b, id, text);
        Focusable(b); Presses(b, LevitateTokens.PressScalePill);
        return b;
    }

    void Focusable(Button b)
    {
        b.UseSystemFocusVisuals = true;
        b.FocusVisualPrimaryBrush = _ink.Of(OwnedInk.AccentKey);
        b.FocusVisualPrimaryThickness = new Thickness(2);
        b.FocusVisualSecondaryThickness = new Thickness(0);
        b.FocusVisualMargin = new Thickness(-3);
    }

    static void Presses(Button b, double scale)
    {
        b.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => LevitateMotion.Press(b, scale)), true);
        var up = new PointerEventHandler((_, _) => LevitateMotion.Release(b, scale));
        b.AddHandler(UIElement.PointerReleasedEvent, up, true);
        b.PointerCanceled += up;
        b.PointerCaptureLost += up;
    }
}
