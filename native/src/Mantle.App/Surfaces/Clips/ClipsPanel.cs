using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Shell.Popups;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.App.Surfaces.ScreenRec;
using Mantle.Core.Commands;
using Mantle.Core.Features.Clips;
using Mantle.Core.Features.Corners;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mantle.Core.Platform;
using static Mantle.App.Surfaces.Clips.ClipsUi;
using VirtualKey = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Clips;

/// <summary>The record panel (Win+G; CLIPS-013..060): one card in the bottom-right corner, above the bar while the bar is up.
/// It never takes the foreground by itself, so the app in front stays the one Windows records; a click on the card's own ground
/// gives it the keys, and Record hands the front back first. It is left out of every capture; only the card takes clicks. Everything it says comes from clips.state; it keeps only the running clock.
/// Its window is the card and 18 DIP of see-through room on each side. Lifting moves the whole window, so there is never an
/// empty band in front of the bar.
/// UI Automation / tests: window "Mantle Record"; clips.rec.card, .app, .close, .rec, .clock, .status, .hint, .warn, .mic,
/// .micnote, .region, .last, .nolast, .open.</summary>
internal sealed class ClipsPanel
{
    public const string Title = ClipsCore.PanelTitle;
    const int M = ClipsCore.Margin, WatchMs = 120;

    readonly ISurfaceContext _ctx;
    Window? _win;
    IntPtr _hwnd;
    Canvas? _root;
    LauncherGrid? _card;
    LevitatePanel? _lev;
    FrameworkElement? _body, _hint, _warnRow, _dot, _play;
    TextBlock? _app, _clock, _status, _hintText, _warn, _micNote, _lastTitle, _lastWhen, _noLast;
    Border? _appChip, _core, _swOn;
    Image? _img;
    Button? _rec, _x, _region, _last, _open;
    ToggleButton? _mic;
    DispatcherQueueTimer? _tick, _watch, _paint;
    PopupWatch? _pop;
    bool _dark, _shown, _busy, _square, _micUnknown, _dim;
    int _seq, _animSeq, _paintSeq = -1, _h = 260;
    string _note = "", _micSaid = "", _thumbPath = "", _lastName = "";
    JsonElement _s, _lastClip;
    long _stateAt;                       // Environment.TickCount64 when the state came
    IntPtr _fg;
    BarFollower? _follow;
    (int X, int Y, int W, int H) _clip;

    public ClipsPanel(ISurfaceContext ctx) => _ctx = ctx;

    public bool Shown => _shown;

    // ---- the card -------------------------------------------------------------------------------------------------------------

    static string Key(string word) =>
        "<Border MinWidth='22' Height='20' Padding='5,0' CornerRadius='4' Background='{ThemeResource LgFillStrong}' BorderBrush='{ThemeResource LgEdgeOut}' BorderThickness='1,1,1,2'>" +
        Txt("", "11", "LgInk", $"Text='{word}' FontWeight='SemiBold' HorizontalAlignment='Center' VerticalAlignment='Center'") + "</Border>";

    static string Row(string tag, string id, string style, string glyph, string words, string tail) =>
        $"<{tag} x:Name='{id}' Style='{{StaticResource {style}}}' Height='34' Padding='8,0' HorizontalAlignment='Stretch'><Grid ColumnSpacing='10'><Grid.ColumnDefinitions><ColumnDefinition Width='16'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        Glyph(glyph, "14", "LgInk2", "VerticalAlignment='Center' HorizontalAlignment='Center'") + Txt("", "12.5", "LgInk", $"Grid.Column='1' Text='{words}' VerticalAlignment='Center'") + tail + $"</Grid></{tag}>";

    const string Chevron = "E76C";

    static string Xaml() =>
        $"<Grid {Ns} Width='{ClipsCore.PanelWidth}' Padding='14,10,12,12'><Grid.Resources>" +
        ClipsUi.Style("Rec", "LgSunk", "LgInk", "26") + ClipsUi.Style("X", "", "LgInk3", "6") + ClipsUi.Style("Row", "", "LgInk", "6", "Stretch") + ClipsUi.Style("Sw", "", "LgInk", "6", "Stretch", "ToggleButton") +
        "</Grid.Resources><StackPanel>" +
        // the top line: what it is, and the window Windows will record
        "<Grid Height='24' ColumnSpacing='8'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='24'/></Grid.ColumnDefinitions>" +
        Txt("", "13", "LgInk", "Text='Record' FontWeight='SemiBold' VerticalAlignment='Center'") +
        "<Border x:Name='AppChip' Grid.Column='1' Height='20' MaxWidth='190' Padding='8,0' CornerRadius='10' Background='{ThemeResource LgSunk}' HorizontalAlignment='Left'>" + Txt("App", "11.5", "LgInk2", "TextTrimming='CharacterEllipsis' VerticalAlignment='Center'") + "</Border>" +
        "<Button x:Name='X' Grid.Column='2' Style='" + ClipsUi.Ref("X") + "' Width='24' Height='24'>" + Glyph("E711", "10", "LgInk3") + "</Button></Grid>" +
        // Record / Stop, the clock and what is going on
        "<Grid Margin='0,12,0,10' ColumnSpacing='14'><Grid.ColumnDefinitions><ColumnDefinition Width='52'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
        "<Button x:Name='Rec' Style='" + ClipsUi.Ref("Rec") + "' Width='52' Height='52'><Border x:Name='Core' Width='20' Height='20' CornerRadius='10' Background='{ThemeResource LgDanger}'/></Button>" +
        "<Border Width='52' Height='52' CornerRadius='26' BorderThickness='1' BorderBrush='{ThemeResource LgEdgeOut}' IsHitTestVisible='False'/>" +
        "<StackPanel Grid.Column='1' VerticalAlignment='Center'>" +
        "<TextBlock x:Name='Clock' Text='0:00' FontFamily='{ThemeResource LgFontDisplay}' FontSize='28' LineHeight='32' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{ThemeResource LgInk}'/>" +
        "<Grid><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions><Ellipse x:Name='Dot' Width='7' Height='7' Margin='0,0,6,0' Fill='{ThemeResource LgDanger}' VerticalAlignment='Center'/>" +
        Txt("Status", "12", "LgInk2", "Grid.Column='1' LineHeight='16' TextWrapping='WrapWholeWords' MaxLines='2' TextTrimming='CharacterEllipsis' AutomationProperties.LiveSetting='Polite'") + "</Grid></StackPanel></Grid>" +
        // a game in front: the keys to press
        "<Border x:Name='Hint' Margin='0,-2,0,8' Padding='10,8' CornerRadius='{ThemeResource LgRCorner}' Background='{ThemeResource LgSunk}'><Grid ColumnSpacing='10'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
        "<StackPanel Orientation='Horizontal' Spacing='3' VerticalAlignment='Center'>" + Key("Win") + Key("Alt") + Key("R") + "</StackPanel>" + Txt("HintText", "11.5", "LgInk2", "Grid.Column='1' LineHeight='14' TextWrapping='WrapWholeWords' VerticalAlignment='Center'") + "</Grid></Border>" +
        "<Grid x:Name='WarnRow' Margin='0,-2,0,8' ColumnSpacing='6'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
        Glyph("E7BA", "12", "LgWarn", "Margin='0,1,0,0' VerticalAlignment='Top'") + Txt("Warn", "11.5", "LgWarn", "Grid.Column='1' LineHeight='14.5' TextWrapping='WrapWholeWords' AutomationProperties.LiveSetting='Polite'") + "</Grid>" +
        // the rows
        "<StackPanel Margin='-6,0' Spacing='1'>" +
        Row("ToggleButton", "Mic", "Sw", "E720", "Microphone", Txt("MicNote", "11", "LgInk3", "Grid.Column='2' VerticalAlignment='Center'") +
            "<Grid Grid.Column='3' Width='32' Height='18'><Border CornerRadius='9' BorderThickness='1' BorderBrush='{ThemeResource LgEdgeOut}' Background='{ThemeResource LgSunk}'><Ellipse Width='12' Height='12' Margin='2,0' HorizontalAlignment='Left' Fill='{ThemeResource LgInk2}'/></Border>" +
            "<Border x:Name='SwitchOn' CornerRadius='9' Opacity='0' Background='{ThemeResource LgAcc}'><Ellipse Width='12' Height='12' Margin='3,0' HorizontalAlignment='Right' Fill='{ThemeResource LgAccOn}'/></Border></Grid>") +
        Row("Button", "Region", "Row", "E7C8", "Record a region or window", Glyph(Chevron, "9", "LgInk3", "Grid.Column='3' VerticalAlignment='Center'")) + "</StackPanel>" +
        // the last clip and the way to all of them
        "<Border Height='1' Margin='-2,8,0,8' Background='{ThemeResource LgDivider}'/>" +
        "<Grid ColumnSpacing='8'><Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<Button x:Name='Last' Style='" + ClipsUi.Ref("Row") + "' Height='44' Padding='4,0,8,0' Margin='-4,0,0,0' HorizontalAlignment='Left'><Grid ColumnSpacing='9'><Grid.ColumnDefinitions><ColumnDefinition Width='64'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
        "<Border Width='64' Height='36' CornerRadius='5' Background='{ThemeResource LgSunk}'><Grid CornerRadius='5'><Image x:Name='Img' Stretch='UniformToFill' HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
        "<Border x:Name='Play' Width='20' Height='20' CornerRadius='10' Background='{ThemeResource LgFillStrong}' HorizontalAlignment='Center' VerticalAlignment='Center'>" + Glyph("E768", "9", "LgInk", "HorizontalAlignment='Center' VerticalAlignment='Center' Margin='1,0,0,0'") + "</Border></Grid></Border>" +
        "<StackPanel Grid.Column='1' VerticalAlignment='Center'>" + Txt("LastTitle", "12.5", "LgInk", "TextTrimming='CharacterEllipsis' LineHeight='16'") + Txt("LastWhen", "11", "LgInk3", "LineHeight='14'") + "</StackPanel></Grid></Button>" +
        Txt("NoLast", "12", "LgInk3", "Text='No clips yet' VerticalAlignment='Center' Margin='0,8'") +
        "<Button x:Name='Open' Grid.Column='1' Style='" + ClipsUi.Ref("Row") + "' Height='30' Padding='10,0' VerticalAlignment='Center'><StackPanel Orientation='Horizontal' Spacing='6'>" + Txt("", "12.5", "LgInk", "Text='Open Clips' VerticalAlignment='Center'") + Glyph(Chevron, "9", "LgInk3", "VerticalAlignment='Center'") + "</StackPanel></Button></Grid>" +
        "</StackPanel></Grid>";

    void Make()
    {
        var body = (Grid)XamlReader.Load(Xaml());
        _body = body;
        _app = body.Named<TextBlock>("App"); _appChip = body.Named<Border>("AppChip"); _clock = body.Named<TextBlock>("Clock"); _status = body.Named<TextBlock>("Status");
        _dot = body.Named<FrameworkElement>("Dot"); _hint = body.Named<FrameworkElement>("Hint"); _hintText = body.Named<TextBlock>("HintText");
        _warnRow = body.Named<FrameworkElement>("WarnRow"); _warn = body.Named<TextBlock>("Warn"); _core = body.Named<Border>("Core");
        _rec = body.Named<Button>("Rec"); _x = body.Named<Button>("X"); _mic = body.Named<ToggleButton>("Mic"); _micNote = body.Named<TextBlock>("MicNote");
        _swOn = body.Named<Border>("SwitchOn"); _region = body.Named<Button>("Region"); _last = body.Named<Button>("Last"); _open = body.Named<Button>("Open");
        _img = body.Named<Image>("Img"); _play = body.Named<FrameworkElement>("Play");
        _lastTitle = body.Named<TextBlock>("LastTitle"); _lastWhen = body.Named<TextBlock>("LastWhen"); _noLast = body.Named<TextBlock>("NoLast");
        _square = false; _thumbPath = ""; _clip = default;

        Id(_app, "clips.rec.app", null, "The window Windows will record"); Id(_clock, "clips.rec.clock"); Id(_status, "clips.rec.status"); Id(_hintText, "clips.rec.hint"); Id(_warn, "clips.rec.warn");
        Id(_x, "clips.rec.close", "Close (Esc)", "Close (Esc)"); Id(_rec, "clips.rec.rec", "Record"); Id(_mic, "clips.rec.mic", "Microphone", "Record the microphone too (M)");
        Id(_micNote, "clips.rec.micnote"); Id(_region, "clips.rec.region", "Record a region or window", "Mantle's own recorder: pick a region or a window");
        Id(_last, "clips.rec.last"); Id(_noLast, "clips.rec.nolast"); Id(_open, "clips.rec.open", "Open Clips", "Open Clips (O)");
        _x.Click += (_, _) => _ = CloseAsync("its close button", back: true);
        _rec.Click += (_, _) => _ = RecordAsync();
        _mic.Click += (_, _) => _ = MicAsync();
        _region.Click += (_, _) => _ = RegionAsync();
        _last.Click += (_, _) => _ = GalleryAsync(_lastName);
        _open.Click += (_, _) => _ = GalleryAsync("");

        var r = (CornerRadius)Application.Current.Resources["LgRPopCorner"];
        _lev = new LevitatePanel("clips-record", r);
        _card = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = r, Background = new SolidColorBrush(default), Width = ClipsCore.PanelWidth };
        foreach (Border l in _lev.Layers) _card.Children.Add(l);
        _card.Children.Add(body);
        _card.Children.Add((Border)XamlReader.Load($"<Border {Ns} IsHitTestVisible='False' CornerRadius='{{ThemeResource LgRPopCorner}}' BorderThickness='1' BorderBrush='{{ThemeResource LgEdgeOut}}'/>"));
        Id(_card, "clips.rec.card", "Record");
        _card.PointerEntered += (_, _) => _lev?.Hover(true);
        _card.PointerExited += (_, _) => _lev?.Hover(false);
        _card.SizeChanged += (_, _) => Sized();
        _card.KeyDown += OnKey;
        // a click into the card gives it the keys; left alone, WinUI picks the close button and rings it
        _card.IsTabStop = true; _card.UseSystemFocusVisuals = false;
        _card.Loaded += (_, _) => _card?.Focus(FocusState.Programmatic);
        // a canvas gives the card all the height it asks for: the window follows it, never the other way round
        _root = new Canvas();
        Canvas.SetLeft(_card, M); Canvas.SetTop(_card, M);
        _root.Children.Add(_card);

        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Pressed), true);

        _win = new Window { Title = Title, Content = _root };
        _hwnd = RecWindow.Shape(_win, _ctx, noActivate: true);
        RecWindow.HideFromCapture(_hwnd, _ctx);
        NeverFront.Keep(_win, _hwnd, "the clips panel", _ctx.Log.Line);      // Pressed drops NOACTIVATE before it takes the keys, so those are left alone
        Theme(_dark);
        _ctx.Log.Line("made the record panel's window");
    }

    public void Theme(bool dark)
    {
        _dark = dark;
        if (_card == null) return;
        _card.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(dark);
    }

    /// Shown, it leaves the front to the app it is about to record. A click on the card's own ground gives it the keys (R, M, O,
    /// Esc), once the press itself is dealt with; a press on one of its buttons does not, for Windows records the app in front.
    /// Never over a game: that may leave its full screen when it loses the front. Until then the window refuses the front
    /// altogether (NOACTIVATE), so this is the only road.
    void Pressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || Str(Get(_s, "plan"), "how") == "hint") return;
        if (_win == null || !_shown || Mantle.App.Host.Quiet || (Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() & Win32.WS_EX_NOACTIVATE) == 0) return;
        IntPtr h = _hwnd;
        _ctx.Dispatcher.PostUi("the record panel's keyboard", () =>
        {
            if (_win == null || _hwnd != h || !_shown) return;
            NoFront(false);
            string got = Mantle.App.Native.Focus.Raise(h);
            if (Win32.GetForegroundWindow() != h) { _ctx.Log.Line("a click did not give the record panel the keyboard: " + got); return; }
            _card?.Focus(FocusState.Programmatic);
        });
    }

    /// The front goes back to the app a click on the card took it from: Windows records, and a closing card uncovers, that one.
    /// Not given back, the engine's own refusal says so on the card.
    async Task FrontBack()
    {
        if (_win == null || _fg == IntPtr.Zero || _fg == _hwnd || Win32.GetForegroundWindow() != _hwnd) return;
        IntPtr h = _hwnd;
        NoFront(true);
        string how = Mantle.App.Native.Focus.Raise(_fg);
        for (int i = 0; i < 20 && Win32.GetForegroundWindow() is var f && (f == h || f == IntPtr.Zero); i++) {
            await Task.Delay(25);
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _win == null || _hwnd != h) return;
        }
        if (Win32.GetForegroundWindow() == h) _ctx.Log.Line("the record panel could not give the front back: " + how);
    }

    void NoFront(bool on)
    {
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64(), want = on ? ex | Win32.WS_EX_NOACTIVATE : ex & ~Win32.WS_EX_NOACTIVATE;
        if (want != ex) Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(want));
    }

    static bool Caught(Exception e) => e is COMException or InvalidOperationException or ArgumentException or XamlParseException;

    // ---- open and close -------------------------------------------------------------------------------------------------------

    /// Win+G (from the bridge): the card for the state that follows.
    public void Open(int h)
    {
        try {
            if (_win == null) Make();
            bool again = _shown;
            _h = h; _note = ""; _micSaid = ""; _busy = false;
            _shown = true; _animSeq++;
            IntPtr front = Win32.GetForegroundWindow();
            if (front != _hwnd) _fg = front;     // pressed again with the card itself in front: the app stays the one it was
            Draw();
            _card!.UpdateLayout();
            if (_card.ActualHeight > 40) _h = (int)Math.Ceiling(_card.ActualHeight) + 2 * M;
            Place();
            NoFront(true);
            IntPtr over = _fg;
            QuietShow.Show(_win!, _hwnd, FrontKind.WhenAsked, "clips-record");   // in front, there would be no app to record
            WindowKinds.StripFrame(_hwnd);
            Place();
            if (!again) LevitateMotion.Play(_card, Motion.PopIn, null, 1, 1);
            WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "clips-record", over, (ok, why) => { if (!ok) _ctx.Log.Line("the record panel is NOT on top: " + why); });
            Watch();
            ClipsBridge.It.PanelMade(true);
        } catch (Exception e) when (Caught(e)) {
            string why = $"the record panel's window could not be made ({PlatformWords.Why(e)})";
            _ctx.Log.Line(why + ": " + PlatformWords.Kind(e));
            Drop(why);
            ClipsBridge.It.PanelMade(false, why);
            _ = _ctx.CallAsync("clips.close", new JsonObject { ["why"] = why });
        }
    }

    /// clips.state: what to show. The one that opens the panel carries `open` and its number, and is answered with the painted frame.
    public void OnState(JsonElement s)
    {
        if (s.ValueKind != JsonValueKind.Object) return;
        _s = s.Clone();
        _stateAt = Environment.TickCount64;
        if (_s.TryGetProperty("last", out JsonElement l)) _lastClip = l;
        if (Yes(_s, "open")) { _seq = (int)Num(_s, "seq"); _note = ""; _micSaid = ""; _busy = false; }
        if (!_shown || _win == null) return;
        try {
            Draw();
            if (Yes(_s, "open")) Painted(_seq);
        } catch (Exception e) when (Caught(e)) { _ctx.Log.Line($"the record panel could not draw ({PlatformWords.Kind(e)})"); }
    }

    /// The first frame after an open is on its way to the screen: say so once (a 250 ms timer when no frame comes).
    void Painted(int seq)
    {
        _paintSeq = seq;
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
        _paint ??= ClipsUi.Timer(_ctx, 250, () => SayPainted("timer"));
        _paint.Start();
    }

    void OnFrame(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnFrame;
        _ctx.Dispatcher.PostUi("the record panel is painted", DispatcherQueuePriority.Low, () => SayPainted("frame"));
    }

    void SayPainted(string how)
    {
        CompositionTarget.Rendering -= OnFrame;
        _paint?.Stop();
        if (_paintSeq < 0) return;
        _ = _ctx.CallAsync("clips.painted", new JsonObject { ["seq"] = _paintSeq, ["how"] = how });
        _paintSeq = -1;
    }

    /// Off the screen, and kept for the next Win+G.
    public void HideNow(string why)
    {
        if (!_shown) return;
        _shown = false;
        int seq = ++_animSeq;
        Rest();
        _ctx.Log.Line("record panel hidden (" + why + ")");
        if (_card == null) return;
        LevitateMotion.Play(_card, Motion.PopOut, () => {
            if (seq != _animSeq || _win == null) return;
            Win32.ShowWindow(_hwnd, 0);
            _lev?.Down();
        }, 1, 1);
    }

    /// Nothing runs while it is closed.
    void Rest()
    {
        _tick?.Stop(); _watch?.Stop(); _paint?.Stop(); _pop?.Disarm();
        if (_follow != null) _follow.On = false;
        CompositionTarget.Rendering -= OnFrame;
        _paintSeq = -1;
        CornerOccupants.Live.Set(CornerKey, null);
    }

    /// The window is let go (unused, broken, or Mantle is closing); the next Win+G makes it again.
    public void Drop(string why)
    {
        bool had = _win != null;
        _shown = false; _animSeq++;
        Rest();
        ClipsBridge.It.PanelGone();
        WindowFrame.Close(_win);
        _lev?.Release(); _lev = null;
        _win = null; _hwnd = IntPtr.Zero; _root = null; _card = null; _body = null;
        if (had) _ctx.Log.Line("record panel's window let go (" + why + ")");
    }

    /// <param name="back">closed from the card itself: the app it had the front from gets it back</param>
    async Task CloseAsync(string why, bool back = false)
    {
        if (!_shown) return;
        if (back) await FrontBack();
        if (!_shown) return;
        CommandResult r = await _ctx.CallAsync("clips.close", new JsonObject { ["why"] = why });
        if (!r.Ok) HideNow(why);
    }

    // ---- where it stands ------------------------------------------------------------------------------------------------------

    /// The panel's name in the shared corner: the notification banners stand above it while it is up.
    const string CornerKey = "the record panel";

    (ClipsRect Low, int H, int Reach, double Scale, DisplayArea Area, int AtRest) Where()
    {
        DisplayArea area = DisplayArea.Primary;
        var wa = area.WorkArea;
        var mid = new Win32.POINT { X = wa.X + wa.Width / 2, Y = wa.Y + wa.Height / 2 };
        double s = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(mid, 2), 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        int D(double px) => (int)Math.Floor(px / s + 0.5);
        ClipsRect? bar = BarFollow.Bar is { } b ? new ClipsRect(D(b.X), D(b.Y), D(b.Width), D(b.Height)) : null;
        ClipsSpot spot = ClipsCore.PanelSpot(new ClipsRect(D(wa.X), D(wa.Y), D(wa.Width), D(wa.Height)), bar,
            bar is { } p ? new ClipsPill(p with { Height = D(BarFollow.PillHeight) }) : null, ClipsCore.PanelWidth + 2 * M, _h);
        return (spot.Low, spot.Height, spot.Reach, s, area, spot.Rest);
    }

    (int Reach, double Scale) Spot() { var w = Where(); return (w.Reach, w.Scale); }

    void Place()
    {
        if (_win == null || _card == null) return;
        var (low, h, reach, s, area, rest) = Where();
        double y = low.Y - BarFollow.Lift(reach, rest);
        int w = (int)Math.Round(low.Width * s), hp = (int)Math.Round(h * s);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, (int)Math.Round(low.X * s), (int)Math.Round(y * s), w, hp, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        double ch = Math.Max(1, h - 2 * M);
        // only the card takes clicks: the room round it belongs to what is under it
        var clip = ((int)Math.Round(M * s), (int)Math.Round(M * s), (int)Math.Round(ClipsCore.PanelWidth * s), (int)Math.Round(ch * s));
        if (clip != _clip) {
            _clip = clip;
            WindowKinds.ClipToShape(_hwnd, clip.Item1, clip.Item2, clip.Item3, clip.Item4, (int)Math.Round(_card.CornerRadius.TopLeft * s));
        }
        var o = area.OuterBounds;
        _lev?.Place(o.Width / s, o.Height / s, low.X + M - o.X / s, y + M - o.Y / s, ClipsCore.PanelWidth, ch, _dark);
        if (!_shown) return;
        // both its heights, not where the glide has it: the banners above it glide with it
        ClipsRect card = ClipsCore.PanelCard(new ClipsRect(low.X, low.Y, low.Width, h), h, 0);
        CornerOccupants.Live.Set(CornerKey, (card.X, card.Y, card.Width, card.Height), reach, rest);
    }

    /// The card's height changed (a warning came, a row went): the window follows, its bottom stays, and the engine is told.
    void Sized()
    {
        if (_card == null || !_shown) return;
        int h = (int)Math.Ceiling(_card.ActualHeight);
        if (h <= 40 || h >= 900) return;
        if (h + 2 * M != _h) { _h = h + 2 * M; Place(); }
        _ = _ctx.CallAsync("clips.size", new JsonObject { ["h"] = h });
    }

    public void Size(int h) { if (_shown && h != _h) { _h = h; Place(); } }

    // ---- while it is up: the bar under it, another app, Esc and clicks outside -------------------------------------------------

    void Watch()
    {
        // a --test run watches nothing of the user's unless the test asks (--test-popwatch, --test-popwatch-away)
        if (!_ctx.Test || Host.Args.Has("test-popwatch")) {
            _pop ??= new PopupWatch(_ctx.Dispatcher, (why, at) => { if (_shown && !OnCard(at)) _ = CloseAsync("a click outside"); }, () => _ = CloseAsync("Esc", back: true), _ctx.Log.Line);
            _pop.Arm();
        }
        _watch ??= ClipsUi.Timer(_ctx, WatchMs, Peek);
        _watch.Start();
        (_follow ??= new BarFollower("the record panel", _ => { if (_shown) Place(); })).On = true;
    }

    /// Inside the card where it is now, lifted or not.
    bool OnCard(Win32.POINT p)
    {
        var (low, h, reach, s, _, rest) = Where();
        ClipsRect c = ClipsCore.PanelCard(new ClipsRect(low.X, (int)Math.Round(low.Y - BarFollow.Lift(reach, rest)), low.Width, h), h, 0);
        double x = p.X / s, y = p.Y / s;
        return x >= c.X && x < c.Right && y >= c.Y && y < c.Bottom;
    }

    void Peek()
    {
        if (!_shown) return;
        _watch!.Start();
        if (_ctx.Test && !Host.Args.Has("test-popwatch-away")) return;
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _fg) return;
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return;
        _ = CloseAsync("another app came to the front");
    }

    // ---- what it says ---------------------------------------------------------------------------------------------------------

    void Draw()
    {
        if (_card == null) return;
        JsonElement rec = Get(_s, "rec"), plan = Get(_s, "plan");
        bool on = Yes(rec, "on"), pending = Yes(rec, "pending"), can = Yes(plan, "can"), hint = Str(plan, "how") == "hint";
        string app = Str(_s, "app"), planWhy = Str(plan, "why");
        _app!.Text = app; _appChip!.Visibility = If(app.Length > 0);

        bool press = !_busy && !pending && (can || (on && !hint));
        string label = on ? "Stop" : "Record";
        _rec!.IsEnabled = press;
        AutomationProperties.SetName(_rec, app.Length > 0 ? label + " " + app : label);
        Tip(_rec, press ? label + " (R)" : hint ? "Press Win+Alt+R: Mantle never sends keys to a game" : planWhy.Length > 0 ? planWhy : "Nothing to record");
        _core!.Opacity = pending ? 0.55 : 1;
        if (_square != on) {
            _square = on;
            _core.CornerRadius = new CornerRadius(on ? 5 : 10);
            LevitateMotion.Play(_core, new[] { on ? Motion.Press(0.8) : Motion.Release(0.8) }, null, 0.5, 0.5);
        }

        _status!.Text = on ? (Str(rec, "by") == "windows" ? "Recording (started in Windows)" : ("Recording " + app).TrimEnd())
            : pending ? "Starting Windows’ recorder…"
            : hint ? "A game is in front"
            : can ? ("Ready to record " + app).TrimEnd()
            : Sentence(planWhy.Length > 0 ? planWhy : "Nothing to record");
        _dot!.Visibility = If(on || pending);
        _hint!.Visibility = If(hint);
        _hintText!.Text = (on ? "Press them to stop." : "Press them to record.") + " Mantle never sends keys to a game.";
        string warn = Sentence(_note.Length > 0 ? _note : Str(rec, "why"));
        _warnRow!.Visibility = If(warn.Length > 0);
        if (_warn!.Text != warn) _warn.Text = warn;

        JsonElement mic = Get(_s, "mic");
        _micUnknown = mic.ValueKind is not (JsonValueKind.True or JsonValueKind.False);
        bool micOn = mic.ValueKind == JsonValueKind.True;
        _mic!.IsChecked = micOn;
        _mic.IsEnabled = !_micUnknown;
        _micNote!.Text = _micUnknown ? "unknown" : _micSaid;
        Switch(micOn);
        _region!.Visibility = If(Yes(_s, "screenrec"));

        bool has = _lastClip.ValueKind == JsonValueKind.Object;
        _last!.Visibility = If(has); _noLast!.Visibility = If(!has);
        if (has) {
            string title = Str(_lastClip, "title");
            _lastName = Str(_lastClip, "name");
            _lastTitle!.Text = title;
            double at = Num(_lastClip, "at"), ago = Num(_s, "now", at) - at;
            string when = Ago(ago);
            _lastWhen!.Text = when.Length > 0 ? when : Day(at);
            _play!.Visibility = If(Str(_lastClip, "kind") == "video");
            AutomationProperties.SetName(_last, "Open " + title + " in Clips");
            Tip(_last, "Open " + title + " in Clips");
            string thumb = Str(_lastClip, "thumb");
            if (thumb != _thumbPath) {
                _thumbPath = thumb;
                _img!.Source = PictureSource.FileOf(thumb) is { } file ? PictureFile.Open(file, 128) : null;
            }
        }
        Clocked();
    }

    void Switch(bool on) => _swOn!.Opacity = on ? 1 : 0;

    /// The running clock: only while the panel is up and something records.
    void Clocked()
    {
        JsonElement rec = Get(_s, "rec");
        bool on = Yes(rec, "on");
        double now = Num(_s, "now") + (Environment.TickCount64 - _stateAt), ms = on ? Math.Max(0, now - Num(rec, "since", now)) : 0;
        _clock!.Text = Clock(ms);
        _clock.Opacity = on ? 1 : 0.55;
        _dim = on && !_dim && !LevitateMotion.Reduced();
        _dot!.Opacity = _dim ? 0.45 : 1;
        _tick?.Stop();
        if (!on || !_shown) return;
        _tick ??= ClipsUi.Timer(_ctx, 1000, () => { if (_shown) Clocked(); });
        _tick.Interval = TimeSpan.FromMilliseconds(1000 - ms % 1000 + 4);
        _tick.Start();
    }

    // ---- what it does ---------------------------------------------------------------------------------------------------------

    /// Run one command; a refusal is said on the card, never dropped.
    async Task<CommandResult> Do(string command, JsonObject? args, string failed = "")
    {
        CommandResult r = await _ctx.CallAsync(command, args);
        if (!r.Ok && _win != null) { _note = failed.Length > 0 ? $"{failed} ({Bare(Why(r))})" : Why(r); }
        return r;
    }

    async Task RecordAsync()
    {
        if (_busy || _rec?.IsEnabled != true) return;
        _busy = true; _note = "";
        Draw();
        await FrontBack();
        if (!_shown) { _busy = false; return; }
        CommandResult r = await Do("clips.record", null);
        _busy = false;
        if (r.Ok && Get(r.Result, "rec").ValueKind == JsonValueKind.Object) { OnState(r.Result); return; }
        if (_shown) Draw();
    }

    async Task MicAsync()
    {
        bool want = !(Get(_s, "mic").ValueKind == JsonValueKind.True);
        CommandResult r = await Do("clips.mic", new JsonObject { ["on"] = want }, "The microphone setting did not change");
        if (r.Ok) {
            _micSaid = Str(r.Result, "note");
            CommandResult st = await _ctx.CallAsync("clips.state");
            if (st.Ok) { OnState(st.Result); return; }
        }
        if (_shown) Draw();
    }

    async Task RegionAsync()
    {
        await _ctx.CallAsync("clips.close", new JsonObject { ["why"] = "Record a region or window" });
        CommandResult r = await _ctx.CallAsync("screenrec.start", new JsonObject { ["from"] = "clips" });
        if (r.Ok) return;
        // the panel is gone by now: it comes back to say why
        string why = $"Mantle’s recorder did not start ({Bare(Why(r))})";
        _ctx.Log.Line(why);
        CommandResult back = await _ctx.CallAsync("clips.panel", new JsonObject { ["via"] = "a recorder that did not start" });
        if (back.Ok && _shown) { _note = why; Draw(); }
    }

    async Task GalleryAsync(string name)
    {
        var args = new JsonObject { ["from"] = "panel" };
        if (name.Length > 0) args["name"] = name;
        CommandResult r = await Do("clips.open", args, "Clips did not open");
        if (!r.Ok && _shown) Draw();
    }

    static bool Held(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        // a held key acts once, and a chord belongs to somebody else
        if (e.KeyStatus.WasKeyDown || Held(VirtualKey.Control) || Held(VirtualKey.Menu) || Held(VirtualKey.LeftWindows) || Held(VirtualKey.RightWindows)) return;
        switch (e.Key) {
            case VirtualKey.Escape: _ = CloseAsync("Esc", back: true); break;
            case VirtualKey.R: _ = RecordAsync(); break;
            case VirtualKey.M: if (!_micUnknown) _ = MicAsync(); break;
            case VirtualKey.O: _ = GalleryAsync(""); break;
            default: return;
        }
        e.Handled = true;
    }
}
