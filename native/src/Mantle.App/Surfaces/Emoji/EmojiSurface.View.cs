using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Clipboard;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Emoji;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Emoji;

/// <summary>
/// The panel around the grid, in the approved floating look: the search row with the skin-tone button, the six tones, the
/// three tabs, the categories, the foot (the emoji large, its name, what Enter does or what happened), and the card that is a
/// note alone. Built once; a change writes only the parts that changed.
/// UIA: emoji.panel, emoji.q, emoji.tone, emoji.tone.&lt;n&gt;, emoji.tab.&lt;id&gt;, emoji.cat.&lt;id&gt;, emoji.list,
/// emoji.cell.&lt;n&gt;, emoji.name, emoji.hint, emoji.empty.t, emoji.empty.x, emoji.note.
/// </summary>
internal sealed partial class EmojiSurface
{
    const string EmojiFont = "Segoe UI Emoji", SymbolFont = "Segoe UI Variable Text, Segoe UI, Segoe UI Symbol, Cambria Math";
    const double TabGap = 4, TabTrackW = EmojiModel.PanelW - 16 - 8, CatStep = 33.6, CatSize = 32;
    const double TabW = (TabTrackW - 2 * TabGap) / 3;
    static readonly string[] TabIds = { "emoji", "symbols", "kaomoji" }, TabNames = { "Emoji", "Symbols", "Kaomoji" };

    Grid _root = null!, _content = null!;
    Border _panel = null!;
    LauncherGrid _panelGrid = null!;
    OwnedInk _ink = null!;
    SolidColorBrush _clear = null!, _inkBrush = null!, _ink2 = null!, _accent = null!, _fill1 = null!, _fill2 = null!, _press = null!;
    Border _caret = null!;
    TextBlock _q = null!, _big = null!, _name = null!, _hint = null!, _emptyT = null!, _emptyX = null!, _note = null!;
    StackPanel _toneRow = null!, _empty = null!;
    Grid _catBar = null!, _tabBar = null!;
    Border _tabPill = null!, _catPill = null!, _catLine = null!;
    Ellipse _toneDot = null!;
    SolidColorBrush[] _toneInks = null!;
    // whole names, so ResourceKeysTests can check that each one is defined
    static readonly string[] ToneKeys = { "LvEmojiTone0", "LvEmojiTone1", "LvEmojiTone2", "LvEmojiTone3", "LvEmojiTone4", "LvEmojiTone5" };
    ClipButton _toneButton = null!;
    readonly List<Border> _toneRings = new();
    readonly List<TextBlock> _tabTexts = new();
    readonly List<ClipButton> _tabButtons = new(), _catButtons = new();
    readonly List<string> _catIds = new();
    int _tabAt = -1, _catAt = -1;
    bool _saying;

    void ViewGone()
    {
        _toneRings.Clear(); _tabTexts.Clear(); _tabButtons.Clear(); _catButtons.Clear(); _catIds.Clear();
        _tabAt = _catAt = -1; _saying = false;
        GridGone();                                                        // EmojiSurface.Grid.cs
    }

    static TextBlock Words(string id, double size, Brush ink, bool strong = false)
    {
        var t = new TextBlock { FontSize = size, Foreground = ink, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        if (strong) t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        if (id.Length > 0) AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    static void Put(TextBlock t, string? text) { if (t.Text != (text ?? "")) t.Text = text ?? ""; }
    static void Seen(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
    static void Live(TextBlock t) =>
        (FrameworkElementAutomationPeer.FromElement(t) ?? FrameworkElementAutomationPeer.CreatePeerForElement(t))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    // ---- the line icons of the design (24 grid, 1.5 round strokes) ----

    static string Dot(double x, double y, double r) =>
        FormattableString.Invariant($"M{x - r} {y}a{r} {r} 0 1 0 {2 * r} 0a{r} {r} 0 1 0 {-2 * r} 0");

    static string[] Art(string id) => id switch
    {
        "search" => new[] { Dot(11, 11, 6.5), "m20 20-4.4-4.4" },
        "recent" => new[] { Dot(12, 12, 8.5), "M12 7.5V12l3 2" },
        "smileys" => new[] { Dot(12, 12, 8.5), "M8.5 14a4.2 4.2 0 0 0 7 0", Dot(9.3, 10, 0.6), Dot(14.7, 10, 0.6) },
        "people" => new[] { "M8 13.5V7a1.4 1.4 0 0 1 2.8 0v4.5M10.8 11V5.5a1.4 1.4 0 0 1 2.8 0V11M13.6 11V6.8a1.4 1.4 0 0 1 2.8 0v6.7a6.5 6.5 0 0 1-6.5 6.5h-.4a6 6 0 0 1-4.7-2.3l-2-2.6a1.4 1.4 0 0 1 2.1-1.8L8 14.5" },
        "nature" => new[] { Dot(6.8, 10.2, 1.6), Dot(10.2, 6.6, 1.6), Dot(13.8, 6.6, 1.6), Dot(17.2, 10.2, 1.6), "M12 11.8c-2.6 0-5 3.1-5 5.2 0 1.5 1.2 2.1 2.5 2.1 1 0 1.6-.5 2.5-.5s1.5.5 2.5.5c1.3 0 2.5-.6 2.5-2.1 0-2.1-2.4-5.2-5-5.2z" },
        "food" => new[] { "M5 11.5a7 6.5 0 0 1 14 0z", "M4.5 14.5h15", "M5.5 17.5h13v.5a2 2 0 0 1-2 2h-9a2 2 0 0 1-2-2z" },
        "travel" => new[] { "M4.5 16.5V13l1.9-4.6A2 2 0 0 1 8.2 7h7.6a2 2 0 0 1 1.8 1.4L19.5 13v3.5z", "M4.5 13h15M7.5 19.5v-3M16.5 19.5v-3" },
        "activities" => new[] { Dot(12, 12, 8.5), "M12 3.5v17M3.5 12h17M6.2 5.8a8.5 8.5 0 0 1 0 12.4M17.8 5.8a8.5 8.5 0 0 0 0 12.4" },
        "objects" => new[] { "M9.5 17.5h5M10.5 20.5h3", "M8.6 14.6a6 6 0 1 1 6.8 0c-.6.5-.9 1.1-.9 1.9v1h-5v-1c0-.8-.3-1.4-.9-1.9z" },
        "symbols" => new[] { "M12 19.5s-7.5-4.4-7.5-9.8A4.2 4.2 0 0 1 12 7.3a4.2 4.2 0 0 1 7.5 2.4c0 5.4-7.5 9.8-7.5 9.8z" },
        _ => new[] { "M6 20.5V4.5", "M6 5h11l-2.5 4 2.5 4H6" },            // flags
    };

    static Viewbox Icon(string id, double size, Brush ink)
    {
        var art = new Canvas { Width = 24, Height = 24 };
        foreach (string d in Art(id))
        {
            var p = (UIElement)XamlReader.Load("<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='"
                + Mantle.App.Surfaces.Bar.QuickSettings.QsPanel.Norm(d) + "' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>");
            p.SetValue(Shape.StrokeProperty, ink);
            art.Children.Add(p);
        }
        return new Viewbox { Width = size, Height = size, Child = art, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    // ---- built once ----

    void Build()
    {
        ViewGone();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _clear = new SolidColorBrush(default);
        _inkBrush = _ink.Of("LvBarInk"); _ink2 = _ink.Of("LvBarInk2");
        _accent = _ink.Of(OwnedInk.AccentKey);
        _fill1 = _ink.Of("LvBarFillHover"); _fill2 = _ink.Of("LvBarFillStrong"); _press = _ink.Of("LvBarFillPressed");

        _toneInks = new SolidColorBrush[EmojiModel.ToneNames.Count];
        for (int i = 0; i < _toneInks.Length; i++) _toneInks[i] = _ink.Of(ToneKeys[i]);

        _content = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _content.RowDefinitions.Add(new RowDefinition { Height = h });
        int row = 0;
        foreach (var part in new FrameworkElement[] { Head(), ToneRow(), Tabs(), Cats(), GridPart(), Foot() }) { Grid.SetRow(part, row++); _content.Children.Add(part); }

        _note = Words("emoji.note", 13, _inkBrush);
        _note.TextWrapping = TextWrapping.Wrap;
        _note.Margin = new Thickness(16, 12, 16, 12);
        _note.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);

        var cr = new CornerRadius(Radius);
        _lev = new LevitatePanel("emoji", cr);
        _panelGrid = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = cr, Background = _clear, UseSystemFocusVisuals = false };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(_content); _panelGrid.Children.Add(_note);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "emoji.panel");
        AutomationProperties.SetName(_panelGrid, "Emoji");
        _panel = new Border
        {
            Width = EmojiModel.PanelW, Height = EmojiModel.PanelH, CornerRadius = cr, Child = _panelGrid,
            Margin = new Thickness(Room.Left, Room.Top, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _shadow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _root = new Grid { Background = new SolidColorBrush(default) };    // the shadow's room takes a press: a click outside
        _root.Children.Add(_shadow); _root.Children.Add(_panel);
        _root.PointerPressed += (_, e) =>
        {
            _touched = true;                                               // it does not move away from under a press
            if (!_shown) return;
            var at = e.GetCurrentPoint(_panel).Position;
            if (at.X >= 0 && at.Y >= 0 && at.X < _panel.ActualWidth && at.Y < _panel.ActualHeight) return;
            e.Handled = true;
            if (_noteOnly) Leave("click outside"); else Close("click outside");
        };
        _root.PreviewKeyDown += OwnKey;
        _root.CharacterReceived += OwnText;
    }

    FrameworkElement Head()
    {
        _q = Words("emoji.q", 13, _ink2);
        _q.VerticalAlignment = VerticalAlignment.Center;
        var icon = Icon("search", 16, _ink2);
        var hand = Icon("people", 16, _ink2);
        _toneDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 4), IsHitTestVisible = false };
        var face = new Grid { Width = 32, Height = 32 };
        face.Children.Add(hand); face.Children.Add(_toneDot);
        _toneButton = new ClipButton("emoji.tone", "Skin tone", face, ToggleTones, _clear, _fill1, _press) { Width = 32, Height = 32, CornerRadius = new CornerRadius(8) };
        ToolTipService.SetToolTip(_toneButton, "Skin tone");
        var row = new Grid { Height = 40, Padding = new Thickness(16, 0, 8, 0), ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _q.HorizontalAlignment = HorizontalAlignment.Left;
        _caret = new Border { Width = 1.5, Height = 17, CornerRadius = new CornerRadius(1), Background = _accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _q.SizeChanged += (_, _) => PutCaret();
        Grid.SetColumn(_q, 1); Grid.SetColumn(_caret, 1); Grid.SetColumn(_toneButton, 2);
        row.Children.Add(icon); row.Children.Add(_q); row.Children.Add(_caret); row.Children.Add(_toneButton);
        var box = new Grid { Height = 41 };
        box.Children.Add(row);
        box.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = _ink.Of("LvBarHair") });
        // the keys come here while the panel is open, so the search row is always the one in use
        box.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 16, 0), Background = _accent });
        row.VerticalAlignment = VerticalAlignment.Top;
        return box;
    }

    void PutCaret()
    {
        double x = _query.Length > 0 ? _q.ActualWidth + 1 : -3;            // before the placeholder, after what was typed
        if (_caret.Margin.Left != x) _caret.Margin = new Thickness(x, 0, -4, 0);
    }

    // it blinks only while the panel is up (emoji.css .caret: 1.06 s, on for half of it)
    void Blink(bool on)
    {
        if (_caret == null) return;
        var v = ElementCompositionPreview.GetElementVisual(_caret);
        v.StopAnimation("Opacity");
        v.Opacity = 1;
        if (!on || LevitateMotion.Reduced()) return;
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 1); a.InsertKeyFrame(0.499f, 1); a.InsertKeyFrame(0.5f, 0); a.InsertKeyFrame(1, 0);
        a.Duration = TimeSpan.FromMilliseconds(1060);
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        v.StartAnimation("Opacity", a);
    }

    FrameworkElement ToneRow()
    {
        _toneRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 8, 8, 0), Visibility = Visibility.Collapsed };
        for (int i = 0; i < EmojiModel.ToneNames.Count; i++)
        {
            int tone = i;
            var hand = new TextBlock { Text = "\u270B" + (i == 0 ? "" : char.ConvertFromUtf32(EmojiModel.Tones[i - 1])), FontSize = 16, FontFamily = new FontFamily(EmojiFont), Foreground = _inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var ring = new Border { BorderThickness = new Thickness(2), BorderBrush = _accent, CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
            var face = new Grid { Width = 32, Height = 32 };
            face.Children.Add(hand); face.Children.Add(ring);
            _toneRings.Add(ring);
            var b = new ClipButton("emoji.tone." + i, EmojiModel.ToneNames[i], face, () => PickTone(tone), _clear, _fill1, _press) { Width = 32, Height = 32, CornerRadius = new CornerRadius(8) };
            ToolTipService.SetToolTip(b, EmojiModel.ToneNames[i]);
            _toneRow.Children.Add(b);
        }
        return _toneRow;
    }

    FrameworkElement Tabs()
    {
        _tabPill = new Border { Width = TabW, Height = 28, CornerRadius = new CornerRadius(14), Background = _fill2, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        ElementCompositionPreview.SetIsTranslationEnabled(_tabPill, true);
        var row = new LauncherStack(AutomationControlType.Tab) { Orientation = Orientation.Horizontal, Spacing = TabGap };
        AutomationProperties.SetName(row, "What to pick from");
        for (int i = 0; i < TabIds.Length; i++)
        {
            string id = TabIds[i];
            var t = Words("", 12, _ink2);
            t.Text = TabNames[i];
            t.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
            t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
            _tabTexts.Add(t);
            var b = new ClipButton("emoji.tab." + id, TabNames[i], t, () => SetTab(id), _clear, _fill1, _press) { Width = TabW, Height = 28, CornerRadius = new CornerRadius(14) };
            _tabButtons.Add(b);
            row.Children.Add(b);
        }
        _tabBar = new Grid();
        _tabBar.Children.Add(_tabPill); _tabBar.Children.Add(row);
        return new Border { Background = _fill1, CornerRadius = new CornerRadius(18), Padding = new Thickness(4), Margin = new Thickness(8, 8, 8, 0), Child = _tabBar };
    }

    FrameworkElement Cats()
    {
        _catPill = new Border { Width = CatSize, Height = CatSize, CornerRadius = new CornerRadius(8), Background = _fill2, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        _catLine = new Border { Width = 16, Height = 2, CornerRadius = new CornerRadius(1), Background = _accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        ElementCompositionPreview.SetIsTranslationEnabled(_catPill, true);
        ElementCompositionPreview.SetIsTranslationEnabled(_catLine, true);
        _catBar = new Grid { Height = CatSize, Margin = new Thickness(12, 8, 12, 4) };
        _catBar.Children.Add(_catPill);
        _catIds.Add("recent");
        foreach (var s in EmojiCatalog.Load().Emoji) _catIds.Add(s.Id);
        for (int i = 0; i < _catIds.Count; i++)
        {
            string id = _catIds[i], name = EmojiModel.GroupLabel[id];
            var b = new ClipButton("emoji.cat." + id, name, Icon(id, 18, _ink2), () => GoTo(id), _clear, _fill1, _press)
            { Width = CatSize, Height = CatSize, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(i * CatStep + (CatStep - CatSize) / 2, 0, 0, 0) };
            ToolTipService.SetToolTip(b, name);
            _catButtons.Add(b);
            _catBar.Children.Add(b);
        }
        _catBar.Children.Add(_catLine);
        return _catBar;
    }

    FrameworkElement Foot()
    {
        _big = new TextBlock { Foreground = _inkBrush, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAccessibilityView(_big, AccessibilityView.Raw);
        _name = Words("emoji.name", 13, _inkBrush, strong: true);
        _hint = Words("emoji.hint", 12, _ink2);
        AutomationProperties.SetLiveSetting(_name, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_hint, AutomationLiveSetting.Polite);
        var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        what.Children.Add(_name); what.Children.Add(_hint);
        var row = new Grid { Height = 40, Padding = new Thickness(16, 0, 16, 0), ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Bottom };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(what, 1);
        row.Children.Add(_big); row.Children.Add(what);
        var box = new Grid { Height = 41 };
        box.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Background = _ink.Of("LvBarHair") });
        box.Children.Add(row);
        return box;
    }

    // ---- the highlight that slides ----

    /// Moves an indicator of a fixed width. Before its first layout (and for the first place) it is put there, not slid:
    /// LevitateMotion.Slide measures its base width.
    static void SlideTo(Border pill, Border? line, double fromX, double toX, double w, bool instant)
    {
        if (!instant && pill.ActualWidth > 0) { LevitateMotion.Slide(pill, fromX, w, toX, w, false, line); return; }
        PutX(pill, toX);
        if (line != null) PutX(line, toX + (w - 16) / 2);
    }

    static void PutX(UIElement e, double x)
    {
        var v = ElementCompositionPreview.GetElementVisual(e);
        v.StopAnimation("Translation.X");
        v.Properties.InsertVector3("Translation", new Vector3((float)x, 0, 0));
    }

    void MarkTab(int at, bool instant)
    {
        if (at == _tabAt) return;
        SlideTo(_tabPill, null, Math.Max(0, _tabAt) * (TabW + TabGap), at * (TabW + TabGap), TabW, instant || _tabAt < 0);
        _tabAt = at;
        for (int i = 0; i < _tabTexts.Count; i++)
        {
            _tabTexts[i].Foreground = i == at ? _inkBrush : _ink2;
            AutomationProperties.SetItemStatus(_tabButtons[i], i == at ? "selected" : "");
        }
    }

    void MarkCat(string id, bool instant)
    {
        int at = _catIds.IndexOf(id);
        if (at < 0 || at == _catAt) return;
        double X(int i) => i * CatStep + (CatStep - CatSize) / 2;
        SlideTo(_catPill, _catLine, X(Math.Max(0, _catAt)), X(at), CatSize, instant || _catAt < 0);
        if (_catAt >= 0) AutomationProperties.SetItemStatus(_catButtons[_catAt], "");
        AutomationProperties.SetItemStatus(_catButtons[at], "selected");
        _catAt = at;
    }

    // ---- skin tones ----

    void ToggleTones()
    {
        bool open = _toneRow.Visibility != Visibility.Visible;
        Seen(_toneRow, open);
        if (!open) return;
        for (int i = 0; i < _toneRow.Children.Count; i++)
            LevitateMotion.Play(_toneRow.Children[i], new[] { new Track("opacity", 0, 1, 160, i * 22, LevitateTokens.Ease), new Track("scale", 0.8, 1, 200, i * 22, LevitateTokens.Ease) }, null, 0.5, 0.5);
    }

    void ShowTone()
    {
        for (int i = 0; i < _toneRings.Count; i++) { double o = i == _tone ? 1 : 0; if (_toneRings[i].Opacity != o) _toneRings[i].Opacity = o; }
        _toneDot.Fill = _toneInks[_tone];
        AutomationProperties.SetItemStatus(_toneButton, EmojiModel.ToneNames[_tone]);
    }

    async void PickTone(int tone)
    {
        Seen(_toneRow, false);
        if (tone != _tone) { _tone = tone; ShowTone(); Retone(); }
        var r = await _ctx.CallAsync("emoji.tone", new JsonObject { ["tone"] = tone });
        if (!r.Ok) { _ctx.Log.Line("emoji.tone did not go through: " + r.Error); if (_shown && !_noteOnly) Say("The skin tone could not be saved. It stays until this closes.", ReasonMs); }
    }

    // ---- the foot ----

    void Preview(EmojiItem? item)
    {
        Put(_big, item == null ? "" : EmojiModel.Display(item, _tone));
        if (item != null)
        {
            bool emoji = item.Tab is not ("symbols" or "kaomoji");
            _big.FontSize = emoji ? 24 : 16;
            _big.FontFamily = new FontFamily(emoji ? EmojiFont : SymbolFont);
            _big.Width = emoji ? 32 : double.NaN;
            _big.MaxWidth = emoji ? 32 : 120;
        }
        Seen(_big, item != null);
        string name = item?.Name ?? "";
        if (name.Length > 0) name = char.ToUpper(name[0], CultureInfo.CurrentCulture) + name[1..];
        if (_name.Text != name) { _name.Text = name; if (name.Length > 0 && _shown) Live(_name); }
        Hint();
    }

    void Hint()
    {
        if (_saying) return;
        string text = _sel < 0 ? "" : _closeAfter || _kbSelf
            ? "Enter types it and closes" + (_kbSelf ? "" : " \u00B7 Shift+Enter keeps it open")
            : "Enter types it \u00B7 Shift+Enter types and closes";
        Put(_hint, text);
        if (_hint.Foreground != _ink2) _hint.Foreground = _ink2;
    }

    /// Something that happened, in the hint's place for a moment.
    void Say(string text, int ms = SayMs)
    {
        _saying = true;
        _hint.Foreground = _inkBrush;
        Put(_hint, text);
        ToolTipService.SetToolTip(_hint, text);
        Live(_hint);
        _sayTimer?.Stop();
        _sayTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, ms, Unsay);
    }

    void Unsay()
    {
        _sayTimer?.Stop(); _sayTimer = null;
        if (!_saying) return;
        _saying = false;
        ToolTipService.SetToolTip(_hint, null);
        Hint();
    }

    // ---- the note alone ----

    void NoteMode(bool on)
    {
        _noteOnly = on;
        Seen(_content, !on);
        Seen(_note, on);
        AutomationProperties.SetName(_panelGrid, on ? "Emoji note" : "Emoji");
    }

    double NoteHeight()
    {
        _note.Measure(new global::Windows.Foundation.Size(EmojiModel.PanelW, 1000));
        return Math.Clamp(Math.Ceiling(_note.DesiredSize.Height), 40, 200);
    }

    /// Said on the panel while it is up, else as a small card by itself near the pointer; it never takes the keyboard.
    void Note(string text)
    {
        if (text.Length == 0) return;
        if (_shown && !_noteOnly) { Say(text, ReasonMs); return; }
        Guarded("could not show a note", () =>
        {
            StopTimers();
            int seq = ++_seq;
            if (_win == null) Make();
            _anchor = Pointer();
            _note.Text = text;
            NoteMode(true);
            Reveal("a note is shown");
            Live(_note);
            _noteTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, NoteMs, () => { if (seq == _seq && _noteOnly) Leave("the note's time is up"); });
        });
    }
}
