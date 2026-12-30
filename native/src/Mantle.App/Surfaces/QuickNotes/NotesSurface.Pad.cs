using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Notes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Mantle.Core.Platform;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.QuickNotes;

// Round 3b, App half: what is inside the pad island (NOTES-PAD.md "Layout", "States", "Keyboard"): the tabs row, the find
// row, the text and the foot. Everything it shows comes from the copy (NotesPadView) and Core NotesPadLook; every change
// goes to the host (OnHost) and comes back as a new copy.
internal sealed partial class NotesSurface
{
    const double TopRowDip = 40, FindRowDip = 40, FootDip = 32, TabDip = 28, RoundDip = 28, NoticeCloseDip = 24;
    const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    NotesPadView? _view;
    long _viewTick;                                  // Environment.TickCount64 when _view came in
    string _shownId = "";
    int _shownGen = -1;
    bool _settingText;
    ScrollViewer _tabsScroll = null!;
    LauncherStack _tabs = null!;
    Border _moreLeft = null!, _moreRight = null!;    // the thin lines that say more tabs are out of sight (NOTE-032)
    Border _pill = null!;
    readonly List<NoteTab> _tabButtons = new();
    Button _findBtn = null!, _newBtn = null!, _prevBtn = null!, _nextBtn = null!, _closeFindBtn = null!, _delBtn = null!, _undoBtn = null!, _tryBtn = null!;
    Grid _findRow = null!;
    TextBox _findBox = null!, _text = null!;
    TextBlock _count = null!, _status = null!;
    Border _hair = null!;
    Grid _noticeRow = null!;                         // N4: Electron's notice line between the text and the foot's hair
    TextBlock _notice = null!;
    Button _noticeClose = null!;
    string? _noticeShownWords;                       // the words on screen now (announced once when they appear)
    string? _noticeHidden;                           // the ✕ hid these words: hidden until they change, this run only (kept across window rebuilds)
    readonly Dictionary<string, SolidColorBrush> _boxBrushes = new();
    OwnedInk _ink = null!;   // the pad's own brushes, repainted in place on a theme change (Shell/Levitate/OwnedInk.cs)
    DispatcherQueueTimer? _slowT, _loadingT, _undoT, _findT, _undoLiveT;
    string? _focusTab;                               // the tab the arrow keys went to: it takes the keyboard once its note is open (NOTE-029)
    bool _undoShown, _loadingShown, _lastNotSaved, _pillPlaced;
    string? _deleteRefused;
    IReadOnlyList<NotesFind.Hit> _hits = Array.Empty<NotesFind.Hit>();
    string _findFor = "";                            // the query the matches are for
    int _cur = -1;                                   // the match stepped to; -1 = none yet, typing a query only counts
    readonly NotesCarets _spots = new();             // where you were in each note (NOTE-034); outlives the window
    string? _lost;                                   // why the last keystroke did not reach the notes; null = it did
    bool _deleting;                                  // a delete is on its way: no typing into a note that is going (NOTE-071)
    Brush _findOff = null!, _findOn = null!;
    ScrollViewer? _textScroll;
    (string Id, int At, int Len)? _pendingSelect;
    double _pillX, _pillW;

    void Build()
    {
        // a window made again after the idle drop starts from nothing
        _tabButtons.Clear(); _boxBrushes.Clear();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every kept brush is made here, before the window has its content
        _pillPlaced = false; _pillX = _pillW = 0; _shownGen = -1; _shownId = ""; _hits = Array.Empty<NotesFind.Hit>(); _pendingSelect = null;
        _cur = -1; _textScroll = null; _findFor = "";
        // ---- top row: the tabs (a TabList "Notes"), then Find and New note
        _tabs = new LauncherStack(AutomationControlType.Tab) { Orientation = Orientation.Horizontal, Spacing = 0 };
        AutomationProperties.SetName(_tabs, NotesPadLook.TabsName);
        AutomationProperties.SetAutomationId(_tabs, "notes.tabs");
        _pill = new Border { Width = 40, Height = TabDip, CornerRadius = new CornerRadius(TabDip / 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Background = _ink.Of("LvBarFillOn") };
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(_pill, true);
        var tabsHost = new Grid();
        tabsHost.Children.Add(_pill);
        tabsHost.Children.Add(_tabs);
        _tabsScroll = new ScrollViewer
        {
            Content = tabsHost, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, IsTabStop = false,
        };
        _findBtn = Round("", NotesPadLook.Find, "notes.find");       // Search
        _findBtn.Click += (_, _) => { if (_findRow.Visibility == Visibility.Visible) CloseFind(focusText: true); else OpenFind(); };   // NOTE-081
        _findOff = _findBtn.Background; _findOn = _ink.Of("LvBarFillOn");
        // the wheel over the tabs scrolls them sideways (NOTE-032)
        tabsHost.Background = new SolidColorBrush(default);
        tabsHost.PointerWheelChanged += (_, e) =>
        {
            double max = _tabsScroll.ScrollableWidth;
            if (!(max > 0)) return;
            _tabsScroll.ChangeView(NotesPadLook.WheelTo(_tabsScroll.HorizontalOffset, e.GetCurrentPoint(_tabsScroll).Properties.MouseWheelDelta, max), null, null, disableAnimation: true);
            e.Handled = true;
        };
        _moreLeft = MoreLine(HorizontalAlignment.Left); _moreRight = MoreLine(HorizontalAlignment.Right);
        _tabsScroll.ViewChanged += (_, _) => MoreLines();
        _tabsScroll.SizeChanged += (_, _) => MoreLines();
        tabsHost.SizeChanged += (_, _) => MoreLines();
        _newBtn = Round("", NotesPadLook.NewNote, "notes.new");      // Add
        _newBtn.Click += (_, _) => NewNote();
        var top = new Grid { Height = TopRowDip, Padding = new Thickness(8, 6, 8, 6), ColumnSpacing = 4 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_findBtn, 1); Grid.SetColumn(_newBtn, 2);
        top.Children.Add(_tabsScroll); top.Children.Add(_moreLeft); top.Children.Add(_moreRight); top.Children.Add(_findBtn); top.Children.Add(_newBtn);

        // ---- the find row (Ctrl+F or Find): pushes the text down, no overlay
        _findBox = new TextBox
        {
            Height = 32, MinHeight = 0, FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(10, 6, 10, 0),
            CornerRadius = new CornerRadius(8), PlaceholderText = NotesPadLook.FindPlaceholder, IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_findBox, NotesPadLook.FindPlaceholder);
        AutomationProperties.SetAutomationId(_findBox, "notes.find.field");
        Brushes(_findBox, "find:");
        _findBox.TextChanged += (_, _) => FindSoon();
        _findBox.PreviewKeyDown += OnFindKey;
        _count = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0), Foreground = _ink.Of("LvBarInk2") };
        AutomationProperties.SetAutomationId(_count, "notes.find.count");
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_count, FontNumeralAlignment.Tabular);   // "2 of 5", tabular
        _prevBtn = Round("", NotesPadLook.Prev, "notes.find.prev");  // ChevronUp
        _prevBtn.Click += (_, _) => Step(-1);
        _nextBtn = Round("", NotesPadLook.Next, "notes.find.next");  // ChevronDown
        _nextBtn.Click += (_, _) => Step(1);
        _closeFindBtn = Round("", NotesPadLook.CloseFind, "notes.find.close");   // Cancel
        _closeFindBtn.Click += (_, _) => CloseFind(focusText: true);
        _findRow = new Grid { Height = FindRowDip, Padding = new Thickness(8, 4, 8, 4), ColumnSpacing = 2, Visibility = Visibility.Collapsed };
        _findRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 4; i++) _findRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_count, 1); Grid.SetColumn(_prevBtn, 2); Grid.SetColumn(_nextBtn, 3); Grid.SetColumn(_closeFindBtn, 4);
        _findRow.Children.Add(_findBox); _findRow.Children.Add(_count); _findRow.Children.Add(_prevBtn); _findRow.Children.Add(_nextBtn); _findRow.Children.Add(_closeFindBtn);

        // ---- the text: no field fill (the island is the paper), spell check on
        _text = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = true, BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 8, 16, 12), FontSize = 13, MinHeight = 0, PlaceholderText = NotesPadLook.Placeholder,
            FontFamily = Font("LvFontText"), IsReadOnly = true, VerticalAlignment = VerticalAlignment.Stretch,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(_text, NotesPadLook.TextName);
        AutomationProperties.SetAutomationId(_text, "notes.text");
        Brushes(_text, "text:");
        _text.TextChanged += (_, _) => OnTyped();

        // ---- N4: the notice line, 28 tall between the text and the foot's hair (padding 0 8 0 16), the text gives up the 28.
        // Electron's words joined with " · ", 12 px LvBarInk2, one line with an ellipsis, the whole line as its tooltip; names only.
        _notice = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _ink.Of("LvBarInk2") };
        AutomationProperties.SetAutomationId(_notice, "notes.notice");
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        _noticeClose = Round("", NotesPadLook.HideNotice, "notes.notice.hide");   // Cancel, a 24 round ✕
        _noticeClose.Width = _noticeClose.Height = NoticeCloseDip; _noticeClose.CornerRadius = new CornerRadius(NoticeCloseDip / 2);
        if (_noticeClose.Content is TextBlock xg) xg.FontSize = 12;
        _noticeClose.Click += (_, _) => HideNotice();
        _noticeRow = new Grid { Height = NotesPadLook.NoticeDip, Padding = new Thickness(16, 0, 8, 0), ColumnSpacing = 8, Visibility = Visibility.Collapsed };
        _noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_noticeClose, 1);
        _noticeRow.Children.Add(_notice); _noticeRow.Children.Add(_noticeClose);
        _noticeShownWords = null;                    // a rebuilt window announces a shown notice again; _noticeHidden is kept

        // ---- the foot: a hair above, the status at left, Delete (or Undo, or Try again) at right
        _hair = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Background = _ink.Of("LvBarHair") };
        _status = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(_status, "notes.status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _delBtn = Round("", NotesPadLook.Delete, "notes.delete", danger: true);   // Delete
        _delBtn.Click += (_, _) => DeleteNote();
        _delBtn.IsEnabled = false;                                         // until the notes are read (NOTE-078); Apply sets it
        _undoBtn = Pill(NotesPadLook.Undo, "notes.undo");
        _undoBtn.Click += (_, _) => UndoDelete();
        _tryBtn = Pill(NotesPadLook.TryAgain, "notes.retry");
        _tryBtn.Click += (_, _) => { _loadingShown = false; OnHost(f => f.TryLoadAgain()); };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_tryBtn); right.Children.Add(_undoBtn); right.Children.Add(_delBtn);
        var foot = new Grid { Height = FootDip, Padding = new Thickness(16, 0, 8, 0), ColumnSpacing = 8 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        foot.Children.Add(_hair); foot.Children.Add(_status); foot.Children.Add(right);
        Grid.SetColumnSpan(_hair, 2);
        _hair.Margin = new Thickness(-16, 0, -8, 0);

        // tab order: tabs, Find, New note, (the find row), text, Delete
        _findBtn.TabIndex = 1; _newBtn.TabIndex = 2; _findBox.TabIndex = 3; _prevBtn.TabIndex = 4; _nextBtn.TabIndex = 5; _closeFindBtn.TabIndex = 6;
        _text.TabIndex = 7; _noticeClose.TabIndex = 8; _tryBtn.TabIndex = 9; _undoBtn.TabIndex = 9; _delBtn.TabIndex = 9;

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // N4: the notice (collapsed = 0)
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_findRow, 1); Grid.SetRow(_text, 2); Grid.SetRow(_noticeRow, 3); Grid.SetRow(foot, 4);
        body.Children.Add(top); body.Children.Add(_findRow); body.Children.Add(_text); body.Children.Add(_noticeRow); body.Children.Add(foot);

        // the island: the Levitate layers, then the content
        var r = new CornerRadius(Radius);
        _lev = new LevitatePanel("notes", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = new SolidColorBrush(default) };
        AutomationProperties.SetLandmarkType(_panelGrid, AutomationLandmarkType.Custom);   // Electron: role=region "Quick notes" (NOTE-102)
        AutomationProperties.SetLocalizedLandmarkType(_panelGrid, NotesPadLook.Title);
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(body);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "notes.pad");
        AutomationProperties.SetName(_panelGrid, NotesPadLook.Title);
        _panel = new Border
        {
            Width = NotesPadPlace.PadW, Height = NotesPadPlace.PadH, CornerRadius = r, Child = _panelGrid,
            Margin = new Thickness(Room.Left, Room.Top, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _shadow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _root = new Grid { Background = new SolidColorBrush(default) };   // the shadow's room takes a press: a click outside
        _root.Children.Add(_shadow);
        _root.Children.Add(_panel);
        _root.PointerPressed += (_, e) =>
        {
            if (!_shown) return;
            var at = e.GetCurrentPoint(_panel).Position;
            if (at.X >= 0 && at.Y >= 0 && at.X < _panel.ActualWidth && at.Y < _panel.ActualHeight) return;
            e.Handled = true;
            OnHost(f => f.Blurred(closes: true), copy: false);           // a click outside: closed, no refocus
        };
        _root.PreviewKeyDown += OnPadKey;
        Foot();
    }

    // ---- building blocks ----

    /// A 28 round toolbar button with one 16 glyph; its name is also its tooltip.
    /// Dressed once here, before it is in the window (OwnedInk.Dress: clear at rest, hover fill-1, pressed, its glyph in
    /// text-2; <paramref name="danger"/>: hover and pressed text LvBarDown, Delete's); a theme change repaints its brushes.
    Button Round(string glyph, string name, string id, bool danger = false)
    {
        var b = new Button
        {
            Width = RoundDip, Height = RoundDip, Padding = new Thickness(0), CornerRadius = new CornerRadius(RoundDip / 2), BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, AllowFocusOnInteraction = false,   // a click leaves the caret where it was (NOTE-102)
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily(Icons), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(b, name);
        AutomationProperties.SetAutomationId(b, id);
        ToolTipService.SetToolTip(b, name);
        Press(b, 0.94);
        _ink.Dress(b, "", "LvBarInk2", keep: true, hoverInk: danger ? "LvBarDown" : null, pressedInk: danger ? "LvBarDown" : null, disabled: true);
        Ring(b);
        return b;
    }

    /// A 28-tall radius 8 text button on LvBarFillOn, 12/600 (Undo, Try again).
    Button Pill(string words, string id)
    {
        var b = new Button
        {
            Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, AllowFocusOnInteraction = false,
            Content = new TextBlock { Text = words, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(b, words);
        AutomationProperties.SetAutomationId(b, id);
        _ink.Dress(b, "LvBarFillOn", "LvBarInk", keep: true);             // once, before it is in the window
        Ring(b);
        return b;
    }

    /// Press scale about the centre (.94 round buttons, .985 elsewhere), on the visual, never the layout.
    static void Press(UIElement b, double scale)
    {
        b.PointerPressed += (_, _) => Scale(b, scale);
        b.PointerReleased += (_, _) => Scale(b, 1);
        b.PointerCaptureLost += (_, _) => Scale(b, 1);
        b.PointerExited += (_, _) => Scale(b, 1);
    }

    static void Scale(UIElement b, double s)
    {
        var v = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(b);
        var sz = b.ActualSize;
        v.CenterPoint = new System.Numerics.Vector3(sz.X / 2, sz.Y / 2, 0);
        v.Scale = new System.Numerics.Vector3((float)s, (float)s, 1);
    }

    /// The focus ring: the accent, 2 thick at offset 2 (LvFocusRing*), radius as the control's.
    void Ring(Control c)
    {
        c.UseSystemFocusVisuals = true;
        c.FocusVisualPrimaryBrush = IslandsInk.AccentBrush(_dark, _ctx.Log.Line);
        c.FocusVisualPrimaryThickness = new Thickness(2);
        c.FocusVisualSecondaryThickness = new Thickness(0);
        c.FocusVisualMargin = new Thickness(-2);
    }

    /// A TextBox's own fills and inks, as brushes the theme repaints (no fill for the text, LvBarFillOn for find).
    void Brushes(TextBox box, string tag)
    {
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
                     "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "TextControlForegroundDisabled",
                     "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
        {
            var b = new SolidColorBrush(default);
            _boxBrushes[tag + k] = b;
            box.Resources[k] = b;
        }
        try { box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0); }
        catch (Exception e) { _ctx.Log.Line("a field's focus border could not be turned off (" + PlatformWords.Kind(e) + ")"); }
    }

    static FontFamily Font(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is FontFamily f ? f : new FontFamily("Segoe UI Variable Text, Segoe UI");

    /// <summary>Every ink and fill in the theme in effect (NotesSurface.ApplyTheme). The pad's own brushes (Build: the round
    /// buttons, Undo and Try again, the pill, the hair, the count and the notice) take its colours IN PLACE
    /// (OwnedInk.Theme): no Resources key is written after the window has its content (the r3-all task manager's
    /// COMException 0x800F0902). --test says the colours New note and Delete draw with now, read back from the brushes.</summary>
    void PadTheme()
    {
        _ink.Theme(_dark);
        foreach (var (k, b) in _boxBrushes)
        {
            bool find = k.StartsWith("find:", StringComparison.Ordinal);
            string key = k[(k.IndexOf(':') + 1)..];
            b.Color = key.Contains("Placeholder") ? IslandsInk.Color(_dark, "LvBarInk2", _ctx.Log.Line)
                : key.Contains("Foreground") ? IslandsInk.Color(_dark, "LvBarInk", _ctx.Log.Line)
                : find && key.StartsWith("TextControlBackground", StringComparison.Ordinal) ? IslandsInk.Color(_dark, "LvBarFillOn", _ctx.Log.Line)
                : default;
        }
        // caret and selection use the accent, the selection at .35 (also when the field is not focused: find's stepped match)
        var sel = IslandsInk.AccentBrush(_dark, _ctx.Log.Line); sel.Opacity = 0.35;
        _text.SelectionHighlightColor = sel;
        var selOff = IslandsInk.AccentBrush(_dark, _ctx.Log.Line); selOff.Opacity = 0.35;
        _text.SelectionHighlightColorWhenNotFocused = selOff;
        _findBox.SelectionHighlightColor = IslandsInk.AccentBrush(_dark, _ctx.Log.Line);
        Ring(_text); Ring(_findBox);
        foreach (var b in new[] { _noticeClose, _findBtn, _newBtn, _prevBtn, _nextBtn, _closeFindBtn, _delBtn, _undoBtn, _tryBtn }) Ring(b);   // a property, not a resource
        _tabButtons.Clear(); _tabs.Children.Clear();                       // the tabs are made again in this theme
        if (_ctx.Test)
            _ctx.Log.Line("theme " + (_dark ? "dark" : "light") + ": New note ink " + Ink(_newBtn.Resources.TryGetValue("ButtonForeground", out var nf) ? nf : null)
                + ", Delete ink " + Ink(_delBtn.Resources.TryGetValue("ButtonForeground", out var df) ? df : null) + " (" + _ink.Count + " brushes repainted in place)");
    }

    /// "#AARRGGBB" of a solid brush, else what it is (a --test line).
    static string Ink(object? b) => b is SolidColorBrush s ? OwnedInk.Hex(s.Color) : b == null ? "(none)" : b.GetType().Name;

    // ---- the copy comes in ----

    long FeatureNow() => _view == null ? 0 : _view.NowMs + (Environment.TickCount64 - _viewTick);

    void Apply(NotesPadView v)
    {
        if (_win == null) return;
        _view = v;
        _viewTick = Environment.TickCount64;
        _loadingT?.Stop();
        _loadingShown = false;
        (int Start, int Length, double Y)? scroll = null;
        // the shown text is replaced only when the file was read again or another note opened, never under the caret while typing
        if (v.Generation != _shownGen || v.ActiveId != _shownId)
        {
            KeepSpot();
            var n = v.Notes.FirstOrDefault(x => x.Id == v.ActiveId);
            _lost = null;
            _settingText = true;
            _text.Text = n?.Text ?? "";
            _settingText = false;
            _shownGen = v.Generation; _shownId = v.ActiveId;
            if (_pendingSelect is { } ps && ps.Id == v.ActiveId) { Mark(ps.At, ps.Len); _pendingSelect = null; }
            else if (_spots.For(v.Generation, v.ActiveId, _text.Text.Length) is { } spot) scroll = (spot.Start, spot.Length, spot.Scroll);
            else _text.Select(_text.Text.Length, 0);
            if (scroll is { } s) Select(s.Start, s.Length);
        }
        Tabs(v);
        if (_focusTab is { } tab)                                          // only now is that tab the one that can be reached
        {
            _focusTab = null;
            if (tab == v.ActiveId) _tabButtons.FirstOrDefault(b => (string)b.Tag == tab)?.Focus(FocusState.Keyboard);
        }
        _text.IsReadOnly = NotesPadLook.TypingOff(v, _deleting);
        _delBtn.IsEnabled = v.CanDelete && !_deleting;                     // greyed while a delete is on its way (NOTE-078)
        if (_undoShown && !v.CanUndo) { _undoShown = false; _undoT?.Stop(); }
        if (_findRow.Visibility == Visibility.Visible) RunFind(keepCurrent: true);
        ArmSlow(v);
        Foot();
        Notice();
        if (_focusText && _shown && TakesKeys)
        {
            // the caret stays where it was in this note; with find open too, as Electron's (find's own steps never ask for it)
            _focusText = false;
            ToText();
        }
        if (_shown) _timing?.Rows();                                       // the notes, or the notice that says why there are none
        if (scroll is { } to) ScrollText(_ => to.Y);                       // after the focus, which would scroll to the caret
    }

    bool _wantText;   // the text was refused the keyboard: asked again when the window is active, and 80 ms later
    int _refused;     // how often in a row
    IDisposable? _askAgain;

    void ToText()
    {
        _askAgain?.Dispose(); _askAgain = null;
        _wantText = !_text.Focus(FocusState.Programmatic);
        if (!_wantText) { _refused = 0; return; }
        if (++_refused > NotesPadLook.KeyboardAsks) { _refused = 0; _ctx.Log.Line("the text does not take the keyboard; click in it to type"); return; }
        _ctx.Log.Line("the text did not take the keyboard yet; it is asked again");
        // the look after an open comes once and may be over (the notes came late): each refusal has its own
        int seq = _seq;
        _askAgain = HeldTimer.Once(_ctx.Dispatcher, TimeSpan.FromMilliseconds(NotesPadLook.KeyboardMs), () =>
        {
            _askAgain = null;
            // another window in front: the pad asks when it is active again
            if (seq == _seq && _shown && _wantText && Win32.GetForegroundWindow() == _hwnd) ToText();
        });
    }

    /// "Opening notes…" with the text empty and read-only, if the copy has not come in 300 ms.
    void Loading()
    {
        _loadingT ??= _ctx.Dispatcher.CreateTimer();
        _loadingT.Interval = TimeSpan.FromMilliseconds(NotesPadLook.LoadingMs);
        _loadingT.IsRepeating = false;
        _loadingT.Tick -= OnLoadingTick; _loadingT.Tick += OnLoadingTick;
        _loadingT.Start();
    }

    void OnLoadingTick(DispatcherQueueTimer t, object o)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        t.Stop();
        if (!_shown || _lost != null) return;                              // text that is nowhere else is not taken off the screen
        KeepSpot();
        _loadingShown = true;
        _settingText = true; _text.Text = ""; _settingText = false;
        _shownGen = -1;
        _text.IsReadOnly = true;
        Foot();
    }

    /// "Saving…" only for a slow save: the foot is drawn again 700 ms past the autosave's due time (the feature's clock).
    void ArmSlow(NotesPadView v)
    {
        _slowT?.Stop();
        if (!v.Dirty || v.SaveDueAt is not long due) return;
        long wait = due + NotesPadLook.SlowMs - v.NowMs + 20;
        _slowT ??= _ctx.Dispatcher.CreateTimer();
        _slowT.Interval = TimeSpan.FromMilliseconds(Math.Max(1, wait));
        _slowT.IsRepeating = false;
        _slowT.Tick -= OnSlowTick; _slowT.Tick += OnSlowTick;
        _slowT.Start();
    }

    void OnSlowTick(DispatcherQueueTimer t, object o) { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); Foot(); }

    void StopTimers() { _slowT?.Stop(); _loadingT?.Stop(); _undoT?.Stop(); _findT?.Stop(); _undoShown = false; }

    /// The foot from Core NotesPadLook.FootOf: the words, warn ink, the path as a tooltip, Try again / Undo / Delete, and the
    /// polite live region raised only when the line turns to "Not saved" or back.
    void Foot()
    {
        var f = NotesPadLook.FootOf(_loadingShown ? null : _view, FeatureNow(), _undoShown, null, _deleteRefused, _lost, _deleting);
        if (_view == null && !_loadingShown && _lost == null) f = f with { Words = "" };   // before the first copy: nothing yet (the 300 ms)
        _status.Text = f.Words;
        _status.Foreground = Lv(f.Warn ? "LvBarWarn" : "LvBarInk2");
        ToolTipService.SetToolTip(_status, f.Tip);
        AutomationProperties.SetName(_status, f.Words);
        _tryBtn.Visibility = f.TryAgain ? Visibility.Visible : Visibility.Collapsed;
        _undoBtn.Visibility = f.Undo ? Visibility.Visible : Visibility.Collapsed;
        _delBtn.Visibility = f.Undo || f.TryAgain ? Visibility.Collapsed : Visibility.Visible;
        if (f.NotSavedLine != _lastNotSaved)
        {
            _lastNotSaved = f.NotSavedLine;
            (FrameworkElementAutomationPeer.FromElement(_status) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_status))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// The match count, read out when it changes (NOTE-102, find.js's aria-live line); the same words again say nothing.
    void SayCount(string words)
    {
        if (_count.Text == words) return;
        _count.Text = words;
        if (words.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            (FrameworkElementAutomationPeer.FromElement(_count) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_count))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// N4: the notice line from Core NotesPadLook.Notice; shown unless the ✕ hid these same words; announced once (polite)
    /// when it appears or its words change. Never logged with its words (they hold file names only, but the log gets none).
    void Notice()
    {
        string? words = NotesPadLook.Notice(_view);
        bool show = NotesPadLook.NoticeShown(words, _noticeHidden);
        if (!show)
        {
            if (_noticeRow.Visibility == Visibility.Visible && _noticeClose.FocusState != FocusState.Unfocused) _text.Focus(FocusState.Programmatic);
            _noticeRow.Visibility = Visibility.Collapsed; _noticeShownWords = null;
            return;
        }
        _notice.Text = words!;
        ToolTipService.SetToolTip(_notice, words);
        AutomationProperties.SetName(_notice, words);
        _noticeRow.Visibility = Visibility.Visible;
        if (!string.Equals(words, _noticeShownWords, StringComparison.Ordinal))
        {
            _noticeShownWords = words;
            (FrameworkElementAutomationPeer.FromElement(_notice) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_notice))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// The ✕: hides these words until they change, this run only; focus goes back to the text.
    void HideNotice()
    {
        _noticeHidden = NotesPadLook.Notice(_view);
        _ctx.Log.Line("notes: the notice was hidden");
        Notice();
    }

    // ---- tabs ----

    void Tabs(NotesPadView v)
    {
        bool same = _tabButtons.Count == v.Notes.Count && _tabButtons.Select(b => (string)b.Tag).SequenceEqual(v.Notes.Select(n => n.Id));
        if (!same)
        {
            _tabButtons.Clear(); _tabs.Children.Clear();
            foreach (var n in v.Notes)
            {
                var b = new NoteTab
                {
                    Tag = n.Id, Height = TabDip, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(TabDip / 2),
                    BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, TabIndex = 0, MaxWidth = NotesPadLook.TabMaxDip,
                    Content = new TextBlock { FontSize = 12, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                };
                // written once, while the new tab is not yet in the window, with brushes of its own (never the theme
                // dictionary's instances); a theme change makes the tabs again (PadTheme), it never re-writes these keys
                foreach (var k in new[] { "ButtonBackground", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
                    b.Resources[k] = k == "ButtonBackground" ? new SolidColorBrush(default) : _ink.Loose(k.EndsWith("Pressed") ? "LvBarFillPressed" : "LvBarFillHover");
                foreach (var k in new[] { "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) b.Resources[k] = new SolidColorBrush(default);
                b.Background = new SolidColorBrush(default);
                Ring(b);
                Press(b, 0.985);
                string id = n.Id;
                b.Pick = () => Activate(id, focusText: true);
                b.AllowFocusOnInteraction = false;
                b.Click += (_, _) => b.Pick();
                b.KeyDown += OnTabKey;
                b.PreviewKeyDown += OnTabEnter;
                b.SizeChanged += (_, _) => MovePill(instant: !_pillPlaced);
                AutomationProperties.SetAutomationId(b, "notes.tab");
                _tabButtons.Add(b); _tabs.Children.Add(b);
            }
        }
        foreach (var b in _tabButtons)
        {
            var n = v.Notes.First(x => x.Id == (string)b.Tag);
            var (words, tip, empty) = NotesPadLook.TabOf(n.Text);
            bool on = n.Id == v.ActiveId;
            var t = (TextBlock)b.Content;
            t.Text = words;
            t.Foreground = Lv(NotesPadLook.TabInk(on, empty));
            b.Open = on;
            ToolTipService.SetToolTip(b, tip);
            AutomationProperties.SetName(b, words);                        // the tab's own first line only (Core rule)
            AutomationProperties.SetItemStatus(b, on ? "selected" : "");
            b.IsTabStop = on;                                              // roving: Tab lands on the open tab, Left/Right move
        }
        Dim();
        MovePill(instant: !_pillPlaced);
    }

    /// While a query is set, the tabs of the notes without a match step back (NOTE-085).
    void Dim()
    {
        string q = _findRow.Visibility == Visibility.Visible ? _findBox.Text : "";
        for (int i = 0; i < _tabButtons.Count; i++) _tabButtons[i].Opacity = NotesFind.Dimmed(q, _hits, i) ? 0.45 : 1;   // LvDisabled .45
    }

    Border MoreLine(HorizontalAlignment side) => new()
    {
        Width = 1, Height = TabDip, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed, Background = _ink.Of("LvBarHair"),
    };

    /// A thin line at each end of the row that has more tabs out of sight (NOTE-032).
    void MoreLines()
    {
        var (l, r) = NotesPadLook.MoreTabs(_tabsScroll.HorizontalOffset, _tabsScroll.ScrollableWidth);
        Visibility left = l ? Visibility.Visible : Visibility.Collapsed, right = r ? Visibility.Visible : Visibility.Collapsed;
        if (_moreLeft.Visibility == left && _moreRight.Visibility == right) return;
        _moreLeft.Visibility = left; _moreRight.Visibility = right;
        if (_ctx.Test) _ctx.Log.Line($"more tabs out of sight: left {(l ? "yes" : "no")}, right {(r ? "yes" : "no")}");
    }

    /// The LvBarFillOn pill under the open tab slides to it (320 ms, LvEaseLiftBezier: the bar's Slide), and the row scrolls it into view.
    void MovePill(bool instant)
    {
        var on = _tabButtons.FirstOrDefault(b => (string)b.Tag == _view?.ActiveId);
        if (on == null || !(on.ActualWidth > 0)) return;
        double x = on.TransformToVisual(_tabs).TransformPoint(default).X, w = on.ActualWidth;
        if (_pillPlaced && Math.Abs(x - _pillX) < 0.5 && Math.Abs(w - _pillW) < 0.5) return;
        LevitateMotion.Slide(_pill, _pillX, _pillW, x, w, instant);
        _pillX = x; _pillW = w; _pillPlaced = true;
        if (x < _tabsScroll.HorizontalOffset || x + w > _tabsScroll.HorizontalOffset + _tabsScroll.ViewportWidth)
            _tabsScroll.ChangeView(Math.Max(0, x + w - _tabsScroll.ViewportWidth), null, null, disableAnimation: instant);
    }

    void Activate(string id, bool focusText)
    {
        if (_view == null || id == _view.ActiveId) { if (focusText) _text.Focus(FocusState.Pointer); return; }
        _focusText = focusText;
        OnHost(f => f.Activated(id));
    }

    /// Enter goes into the note once this key is over: a click would move the keyboard while Enter is still on its way, and
    /// the line break could land in the note (NOTE-030).
    void OnTabEnter(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        if (e.KeyStatus.WasKeyDown) return;                                // Enter held down
        _ctx.Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => { if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed && _shown && _win != null) _text.Focus(FocusState.Keyboard); });
    }

    void OnTabKey(object sender, KeyRoutedEventArgs e)
    {
        if (Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;     // Ctrl+Home and the like are not the tab row's
        if (e.Key == VirtualKey.Down) { e.Handled = true; _text.Focus(FocusState.Keyboard); return; }   // into the note (NOTE-030)
        if (_view == null || _view.Notes.Count < 2) return;
        int i = _view.Notes.ToList().FindIndex(n => n.Id == _view.ActiveId);
        int to = e.Key switch
        {
            VirtualKey.Left => i - 1, VirtualKey.Right => i + 1, VirtualKey.Home => 0, VirtualKey.End => _view.Notes.Count - 1, _ => int.MinValue,
        };
        if (to == int.MinValue) return;
        e.Handled = true;
        to = ((to % _view.Notes.Count) + _view.Notes.Count) % _view.Notes.Count;
        string id = _view.Notes[to].Id;
        _focusTab = id;
        Activate(id, focusText: false);
    }

    // ---- typing, new, delete, undo ----

    void OnTyped()
    {
        if (_settingText || _view == null || _text.IsReadOnly) return;
        _deleteRefused = null;
        SendText();
    }

    /// <summary>The open note's whole text goes to the feature; the copy comes back with the save's due time. If nobody takes
    /// it, the foot says so and the text stays in the box: the next key, or closing the pad, sends all of it again (NOTE-049,
    /// NOTE-096).</summary>
    void SendText()
    {
        string id = _shownId, text = _text.Text;
        int gen = _shownGen;
        var post = HostPost;
        if (post == null) { Lost(); return; }
        var q = _ctx.Dispatcher;
        post(() =>
        {
            var f = NotesFeature.Current;
            bool took = f != null && f.Edit(id, text, gen);
            var v = took ? f!.View() : null;
            q.TryEnqueue(() => { if (v == null) Lost(); else { _lost = null; Apply(v); } });
        });
    }

    void Lost()
    {
        if (_win == null) return;
        if (_lost == null) _ctx.Log.Line("a change did not reach the notes; it stays in the pad and is sent again with the next key");
        _lost = NotesPadLook.NoAnswer;
        Foot();
    }

    void NewNote()
    {
        _focusText = true;
        _ = _ctx.CallAsync("notes.new");                                   // the feature answers with notes.new, then the copy
    }

    void DeleteNote()
    {
        if (_view == null || !_view.CanDelete || _deleting) return;
        string id = _view.ActiveId;
        var q = _ctx.Dispatcher;
        var post = HostPost;
        _deleting = true; _deleteRefused = null;
        _text.IsReadOnly = NotesPadLook.TypingOff(_view, _deleting);       // no key lands in a note on its way out
        _delBtn.IsEnabled = false;
        Foot();
        void Unanswered() { _deleting = false; _text.IsReadOnly = NotesPadLook.TypingOff(_view, _deleting); _delBtn.IsEnabled = _view?.CanDelete ?? false; _deleteRefused = "Mantle did not answer"; Foot(); }
        if (post == null) { Unanswered(); return; }
        post(() =>
        {
            var f = NotesFeature.Current;
            if (f == null) { q.TryEnqueue(Unanswered); return; }
            var r = f.DeleteNote(id);
            var v = f.View();
            q.TryEnqueue(() =>
            {
                _deleteRefused = r.Ok ? null : (r.Reason ?? "");
                _deleting = false;
                if (r.Ok) _focusText = true;                               // you go on in the note that opens
                if (r.Ok && v.CanUndo) ShowUndo();
                Apply(v);
            });
        });
    }

    void ShowUndo()
    {
        _undoShown = true;
        _undoT ??= _ctx.Dispatcher.CreateTimer();
        _undoT.Interval = TimeSpan.FromMilliseconds(NotesPadLook.UndoMs);
        _undoT.IsRepeating = false;
        _undoT.Tick -= OnUndoTick; _undoT.Tick += OnUndoTick;
        _undoT.Start();
        // Undo comes up where Delete was: the second press of a double click on Delete must not land on it and bring the
        // note straight back (NOTE-077). The mouse only; Tab and Enter reach it at once.
        _undoBtn.IsHitTestVisible = false;
        _undoLiveT ??= _ctx.Dispatcher.CreateTimer();
        _undoLiveT.Interval = TimeSpan.FromMilliseconds(NotesPad.ClickGapMs);
        _undoLiveT.IsRepeating = false;
        _undoLiveT.Tick -= OnUndoLive; _undoLiveT.Tick += OnUndoLive;
        _undoLiveT.Start();
    }

    void OnUndoLive(DispatcherQueueTimer t, object o) { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); if (_win != null) _undoBtn.IsHitTestVisible = true; }

    void OnUndoTick(DispatcherQueueTimer t, object o) { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); _undoShown = false; Foot(); }

    void UndoDelete()
    {
        _undoShown = false; _undoT?.Stop();
        _focusText = true;
        OnHost(f => f.UndoDelete());
    }

    // ---- find in all notes ----

    void OpenFind()
    {
        if (_view is not { Loaded: true }) return;                         // no notes to look through yet, or they were not read
        _focusText = _wantText = false;                                    // the pad was opened a moment ago: the keyboard is find's now
        bool was = _findRow.Visibility == Visibility.Visible;
        if (!was)
        {
            _findRow.Visibility = Visibility.Visible;
            _findBtn.Background = _findOn;
            AutomationProperties.SetItemStatus(_findBtn, "open");
            if (NotesFind.QueryFrom(_text.SelectedText) is { } q) _findBox.Text = q;   // a short one-line selection is the query
        }
        _findBox.Focus(FocusState.Programmatic);
        _findBox.SelectAll();
        _findT?.Stop();                                                    // the query is looked for now, not after the wait
        RunFind(keepCurrent: was);
    }

    /// Typing a query is looked for once the typing rests (NOTE-083: every key would search every note).
    void FindSoon()
    {
        _findT ??= _ctx.Dispatcher.CreateTimer();
        _findT.Interval = TimeSpan.FromMilliseconds(NotesPadLook.FindWaitMs);
        _findT.IsRepeating = false;
        _findT.Tick -= OnFindTick; _findT.Tick += OnFindTick;
        _findT.Start();
    }

    void OnFindTick(DispatcherQueueTimer t, object o)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        t.Stop();
        if (_win != null && _findBox.Text != _findFor) RunFind(keepCurrent: false);   // a step has looked for it meanwhile: its place stays
    }

    void CloseFind(bool focusText)
    {
        if (_findRow == null || _findRow.Visibility != Visibility.Visible) return;
        _findT?.Stop();
        _findRow.Visibility = Visibility.Collapsed;
        _findBtn.Background = _findOff;
        AutomationProperties.SetItemStatus(_findBtn, "");
        _hits = Array.Empty<NotesFind.Hit>(); _cur = -1;
        Dim();
        if (focusText) _text.Focus(FocusState.Programmatic);
    }

    /// Every note in tab order, the open one as typed now. Typing a query only counts and dims ("5 in 2 notes"): the pad
    /// goes to a match on Enter, F3 or the arrows, and the match stepped to is the only one marked (the selection).
    void RunFind(bool keepCurrent)
    {
        if (_view == null || _findRow.Visibility != Visibility.Visible) return;   // TextChanged comes late: find may be closed by now
        var texts = _view.Notes.Select(n => n.Id == _shownId ? _text.Text : n.Text).ToArray();
        _hits = NotesFind.All(_findFor = _findBox.Text, texts);
        if (!keepCurrent || _cur >= _hits.Count) _cur = -1;
        SayCount(_findBox.Text.Length == 0 ? "" : NotesPadLook.FindCount(_hits, _cur));
        bool any = _hits.Count > 0;
        _prevBtn.IsEnabled = any; _nextBtn.IsEnabled = any;
        _prevBtn.Opacity = any ? 1 : 0.45; _nextBtn.Opacity = any ? 1 : 0.45;   // LvDisabled .45
        Dim();
    }

    void Step(int by)
    {
        if (_findBox.Text != _findFor) { _findT?.Stop(); RunFind(keepCurrent: false); }   // Enter right after typing steps through what is typed
        if (_hits.Count == 0 || _view == null) return;
        _cur = _cur >= 0 ? NotesFind.Step(_hits, _cur, by)
            : NotesFind.First(_hits, _view.Notes.ToList().FindIndex(n => n.Id == _shownId), _text.SelectionStart, back: by < 0);
        SayCount(NotesPadLook.FindCount(_hits, _cur));
        Show(_hits[_cur]);
    }

    void Show(NotesFind.Hit h)
    {
        if (_view == null || h.Note >= _view.Notes.Count) return;
        string id = _view.Notes[h.Note].Id;
        if (id == _shownId) Mark(h.At, h.Length);
        else { _pendingSelect = (id, h.At, h.Length); OnHost(f => f.Activated(id)); }
    }

    void Select(int at, int len)
    {
        int n = _text.Text.Length;
        at = Math.Clamp(at, 0, n);
        _text.Select(at, Math.Clamp(len, 0, n - at));
    }

    /// A match: selected (its accent shows without the keyboard too) and scrolled a third of the way down (NOTE-086).
    void Mark(int at, int len)
    {
        Select(at, len);
        ScrollText(sv => NotesPadLook.ScrollToThird(sv.VerticalOffset, _text.GetRectFromCharacterIndex(Math.Min(at, Math.Max(0, _text.Text.Length - 1)), false).Y, sv.ViewportHeight, sv.ScrollableHeight));
    }

    // ---- where you were in a note ----

    /// The text box's own scroller (made with its template).
    ScrollViewer? Scroller()
    {
        if (_textScroll != null) return _textScroll;
        static ScrollViewer? Find(DependencyObject o)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is ScrollViewer s || (s = Find(c)!) != null) return s;
            }
            return null;
        }
        return _textScroll = Find(_text);
    }

    /// Scrolls the text once it is laid out (a note just put in the box has no lines yet); not if another note is open by then.
    void ScrollText(Func<ScrollViewer, double> to)
    {
        string id = _shownId;
        _ctx.Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _win == null || id != _shownId || Scroller() is not { } sv) return;
            _text.UpdateLayout();
            sv.ChangeView(null, to(sv), null, disableAnimation: true);
        });
    }

    void KeepSpot()
    {
        if (_win == null || _shownGen < 0 || _shownId.Length == 0) return;
        _spots.Keep(_shownGen, _shownId, _text.SelectionStart, _text.SelectionLength, Scroller()?.VerticalOffset ?? 0);
    }

    // ---- keys ----

    void OnFindKey(object sender, KeyRoutedEventArgs e)
    {
        bool shift = Down(VirtualKey.Shift);
        switch (e.Key)
        {
            case VirtualKey.Enter: Step(shift ? -1 : 1); e.Handled = true; break;
            case VirtualKey.Escape: CloseFind(focusText: true); e.Handled = true; break;
        }
    }

    /// The pad's keys: Ctrl+N, Ctrl+F, F3 / Shift+F3 while find is open, Ctrl+Tab / Ctrl+Shift+Tab, Esc (find first, then the pad, with the keyboard back).
    void OnPadKey(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = Down(VirtualKey.Control) && !Down(VirtualKey.Menu), shift = Down(VirtualKey.Shift);   // AltGr types a letter
        if (e.Key == VirtualKey.F3 && _findRow.Visibility == Visibility.Visible) { Step(shift ? -1 : 1); e.Handled = true; }   // NOTE-087
        else if (ctrl && !shift && e.Key == VirtualKey.N) { NewNote(); e.Handled = true; }
        else if (ctrl && !shift && e.Key == VirtualKey.F) { OpenFind(); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Tab && _view is { Notes.Count: > 1 } v)
        {
            int i = v.Notes.ToList().FindIndex(n => n.Id == v.ActiveId);
            int to = ((i + (shift ? -1 : 1)) % v.Notes.Count + v.Notes.Count) % v.Notes.Count;
            Activate(v.Notes[to].Id, focusText: true);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && !e.Handled)
        {
            e.Handled = true;
            if (_findRow.Visibility == Visibility.Visible) CloseFind(focusText: true);
            else _ = _ctx.CallAsync("notes.close", new JsonObject { ["refocus"] = true });
        }
    }

    static bool Down(VirtualKey k) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
}
