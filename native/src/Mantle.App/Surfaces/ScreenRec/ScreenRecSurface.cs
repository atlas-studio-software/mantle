using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Commands;
using Mantle.Core.Features.ScreenRec;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.ScreenRec;

// The recording control and the saved card (ui/screenrec/, lib/features/screenrec.js pillWin; REC-054..REC-075). One small
// see-through window at the top centre of the screen being recorded: a red dot, the time and Stop while it runs, then the same
// shape grows into the card (Open, Copy, Show in folder), or into the reason nothing was saved.
// Everything it says comes from screenrec.view; it decides nothing but how long its own card stays.
// It never takes focus, never covers a click outside its shape, and is left out of every capture, so it is not in the recording.
// No window exists until the first recording, and none after 30 s unused. The dot dims once a second with the clock instead of
// breathing all the time: a running recording makes the screen redraw for it 12 frames a second instead of 60.
// UI Automation / tests: window "Mantle Recording"; rec.clock, rec.stop, rec.why (a refused Stop), rec.title, rec.detail, rec.name, rec.note, rec.open,
// rec.copy, rec.folder, rec.status, rec.close.
[Surface("screenrec", AtStart = true)]
internal sealed class ScreenRecSurface : ISurface
{
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    const string Icons = "FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets'";
    const double WinW = 480, WinH = 248, TopPad = 10, Gap = 6;
    const int CardMs = 12000, AfterHoverMs = 4000, FadeMs = 220, IdleMs = 30000;

    ISurfaceContext _ctx = null!;
    IDisposable? _viewSub, _themeSub;
    Window? _win;
    IntPtr _hwnd;
    Grid? _root;
    Border? _shape;
    FrameworkElement? _pill, _card;
    TextBlock? _clock, _why, _title, _detail, _name, _note, _status, _glyph;
    FrameworkElement? _dot, _ring, _noteRow, _glyphOk, _glyphWarn, _acts;
    Button? _stop, _open, _copy, _folder, _close;
    DispatcherQueueTimer? _tick, _life, _out, _idle;
    bool _dark, _shown, _hover, _leaving, _bright;
    string _face = "none", _phase = "idle";
    long _startedAt = -1, _lifeEnds;
    int _seq = -1;
    (int X, int Y, int W, int H) _clip;

    public bool Shown => _shown;

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t => {
            _dark = t.View.Theme == "dark";
            if (_root != null) Theme();
        });
        _viewSub = ctx.On<JsonElement>(ScreenRecFeature.ViewEvent, OnView);
        ctx.Log.Line("listening for recordings; no window until the first one");
    }

    // ---- the window ----------------------------------------------------------------------------------------------------------------

    DispatcherQueueTimer Timer(int ms, Action tick)
    {
        DispatcherQueueTimer t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); tick(); };
        return t;
    }

    static string Txt(string id, string size, string ink, string more = "") =>
        $"<TextBlock x:Name='{id}' FontFamily='{{ThemeResource LgFont}}' FontSize='{size}' Foreground='{{ThemeResource {ink}}}' {more}/>";

    // one button look: a flat pill that lights on hover and dims on press (levitate's control states)
    static string Style(string key, string bg, string ink, string radius) =>
        $"<Style x:Key='{key}' TargetType='Button'><Setter Property='Background' Value='{{ThemeResource {bg}}}'/><Setter Property='Foreground' Value='{{ThemeResource {ink}}}'/>" +
        "<Setter Property='FontFamily' Value='{ThemeResource LgFont}'/><Setter Property='FontSize' Value='12'/><Setter Property='UseSystemFocusVisuals' Value='True'/>" +
        "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>" +
        $"<Grid x:Name='R' Background='{{TemplateBinding Background}}' CornerRadius='{radius}'>" +
        $"<Border x:Name='H' CornerRadius='{radius}' Background='{{ThemeResource LgHover}}' Opacity='0'/>" +
        "<ContentPresenter Padding='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center' Content='{TemplateBinding Content}' Foreground='{TemplateBinding Foreground}'/>" +
        "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'><VisualState x:Name='Normal'/>" +
        "<VisualState x:Name='PointerOver'><VisualState.Setters><Setter Target='H.Opacity' Value='1'/></VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Pressed'><VisualState.Setters><Setter Target='H.Opacity' Value='1'/><Setter Target='R.Opacity' Value='0.8'/></VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Disabled'><VisualState.Setters><Setter Target='R.Opacity' Value='0.45'/></VisualState.Setters></VisualState>" +
        "</VisualStateGroup></VisualStateManager.VisualStateGroups></Grid></ControlTemplate></Setter.Value></Setter></Style>";

    const string StopStyle = "Stop", CloseStyle = "X";   // made below, in this window's own resources

    static string Act(string id, string style, string words) =>
        $"<Button x:Name='{id}' Style='{{StaticResource {style}}}' Height='28' Padding='12,0' Content='{words}'/>";

    static string Xaml() =>
        $"<Grid {Ns}><Grid.Resources>" + Style(StopStyle, "LgFill", "LgInk", "15") + Style("Act", "LgFill", "LgInk", "6") + Style("Main", "LgAcc", "LgAccOn", "6") + Style(CloseStyle, "LgTile", "LgInk2", "6") + "</Grid.Resources>" +
        $"<Border x:Name='Shape' HorizontalAlignment='Center' VerticalAlignment='Top' Margin='0,{TopPad},0,0' MinWidth='164' MinHeight='40' CornerRadius='20'" +
        " BorderBrush='{ThemeResource LgEdgeOut}' BorderThickness='1'><Grid>" +
        // the volume pop-up's face: three layers of the strong fill in light, the pop fill in dark
        "<Grid x:Name='Light' CornerRadius='19' Background='{ThemeResource LgFillStrong}'><Grid Background='{ThemeResource LgFillStrong}'/><Grid Background='{ThemeResource LgFillStrong}'/></Grid>" +
        "<Grid x:Name='Dark' CornerRadius='19' Background='{ThemeResource LgFillPop}'/>" +
        // the pill
        "<StackPanel x:Name='Pill'><StackPanel Orientation='Horizontal' Spacing='9' Padding='14,0,4,0' Height='38' HorizontalAlignment='Center'>" +
        "<Grid Width='9' Height='9' VerticalAlignment='Center'><Ellipse x:Name='Dot' Fill='{ThemeResource LgDanger}'/><Ellipse x:Name='Ring' Stroke='{ThemeResource LgInk3}' StrokeThickness='1.5'/></Grid>" +
        Txt("Clock", "13", "LgInk", "MinWidth='38' FontWeight='SemiBold' VerticalAlignment='Center' Typography.NumeralAlignment='Tabular'") +
        "<Border Width='1' Height='18' Background='{ThemeResource LgEdgeOut}' VerticalAlignment='Center'/>" +
        $"<Button x:Name='Stop' Style='{{StaticResource {StopStyle}}}' Height='30' Padding='10,0,12,0' VerticalAlignment='Center'><StackPanel Orientation='Horizontal' Spacing='7'>" +
        "<Border Width='11' Height='11' CornerRadius='2.5' Background='{ThemeResource LgDanger}' VerticalAlignment='Center'/><TextBlock Text='Stop' FontSize='12.5' VerticalAlignment='Center'/></StackPanel></Button></StackPanel>" +
        Txt("Why", "12", "LgWarn", "Visibility='Collapsed' LineHeight='16' Margin='14,0,14,9' TextWrapping='WrapWholeWords' MaxWidth='300' HorizontalAlignment='Center' AutomationProperties.LiveSetting='Polite'") + "</StackPanel>" +
        // the card
        "<Grid x:Name='Card' Visibility='Collapsed' MinWidth='300' MaxWidth='420' Padding='14' ColumnSpacing='12'><Grid.ColumnDefinitions><ColumnDefinition Width='36'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
        "<Grid Width='36' Height='36' VerticalAlignment='Top'><Border x:Name='GlyphOk' CornerRadius='18' Background='{ThemeResource LgAccSoft}'/><Border x:Name='GlyphWarn' CornerRadius='18' Background='{ThemeResource LgWarnSoft}'/>" +
        $"<TextBlock x:Name='Glyph' {Icons} FontSize='15' HorizontalAlignment='Center' VerticalAlignment='Center'/></Grid>" +
        "<StackPanel Grid.Column='1'>" +
        Txt("Title", "13", "LgInk", "FontWeight='SemiBold' LineHeight='18' Margin='0,0,28,0' AutomationProperties.LiveSetting='Polite'") +
        Txt("Detail", "12", "LgInk2", "LineHeight='16' TextWrapping='WrapWholeWords' MaxWidth='340' HorizontalAlignment='Left'") +
        Txt("Name", "12", "LgInk3", "LineHeight='16' TextTrimming='CharacterEllipsis' MaxWidth='320' HorizontalAlignment='Left'") +
        $"<StackPanel x:Name='NoteRow' Orientation='Horizontal' Spacing='6' Margin='0,4,0,0'><TextBlock {Icons} Text='&#xE7BA;' FontSize='12' Foreground='{{ThemeResource LgWarn}}' Margin='0,2,0,0'/>" +
        Txt("Note", "12", "LgWarn", "LineHeight='16' TextWrapping='WrapWholeWords' MaxWidth='310'") + "</StackPanel>" +
        "<StackPanel x:Name='Acts' Orientation='Horizontal' Spacing='6' Margin='0,10,0,0'>" + Act("Open", "Main", "Open") + Act("Copy", "Act", "Copy") + Act("Folder", "Act", "Show in folder") + "</StackPanel>" +
        Txt("Status", "12", "LgInk2", "LineHeight='16' Margin='0,8,0,0' TextWrapping='WrapWholeWords' MaxWidth='340' HorizontalAlignment='Left' AutomationProperties.LiveSetting='Polite'") +
        "</StackPanel>" +
        $"<Button x:Name='Close' Grid.Column='1' Style='{{StaticResource {CloseStyle}}}' Width='26' Height='26' Padding='0' Margin='0,-6,-6,0' HorizontalAlignment='Right' VerticalAlignment='Top'><TextBlock {Icons} Text='&#xE8BB;' FontSize='10'/></Button>" +
        "</Grid></Grid></Border></Grid>";

    T Get<T>(string name) where T : class => (T)_root!.FindName(name);

    static void Id(DependencyObject o, string id, string? name = null, string? tip = null)
    {
        AutomationProperties.SetAutomationId(o, id);
        if (name != null) AutomationProperties.SetName(o, name);
        if (tip != null) { ToolTipService.SetToolTip(o, tip); AutomationProperties.SetHelpText(o, tip); }
    }

    void Make()
    {
        _root = (Grid)XamlReader.Load(Xaml());
        _shape = Get<Border>("Shape");
        _pill = Get<FrameworkElement>("Pill"); _card = Get<FrameworkElement>("Card");
        _dot = Get<FrameworkElement>("Dot"); _ring = Get<FrameworkElement>("Ring");
        _clock = Get<TextBlock>("Clock"); _why = Get<TextBlock>("Why"); _title = Get<TextBlock>("Title"); _detail = Get<TextBlock>("Detail"); _name = Get<TextBlock>("Name");
        _note = Get<TextBlock>("Note"); _noteRow = Get<FrameworkElement>("NoteRow"); _status = Get<TextBlock>("Status");
        _glyph = Get<TextBlock>("Glyph"); _glyphOk = Get<FrameworkElement>("GlyphOk"); _glyphWarn = Get<FrameworkElement>("GlyphWarn"); _acts = Get<FrameworkElement>("Acts");
        _stop = Get<Button>("Stop"); _open = Get<Button>("Open"); _copy = Get<Button>("Copy"); _folder = Get<Button>("Folder"); _close = Get<Button>("Close");
        Id(_clock, "rec.clock"); Id(_why, "rec.why"); Id(_title, "rec.title"); Id(_detail, "rec.detail"); Id(_name, "rec.name"); Id(_note, "rec.note"); Id(_status, "rec.status");
        Id(_stop, "rec.stop", "Stop", "Stop recording (Win+Shift+S)");
        Id(_open, "rec.open", "Open", "Open the recording");
        Id(_copy, "rec.copy", "Copy", "Copy the video file, to paste into Discord or a chat");
        Id(_folder, "rec.folder", "Show in folder", "Show the recording in its folder");
        Id(_close, "rec.close", "Close", "Close");
        _stop.Click += (_, _) => _ = StopAsync();
        _open.Click += (_, _) => _ = ActAsync("screenrec.cardOpen", closes: true);
        _folder.Click += (_, _) => _ = ActAsync("screenrec.cardFolder", closes: true);
        _copy.Click += (_, _) => _ = ActAsync("screenrec.cardCopy", closes: false);
        _close.Click += (_, _) => CloseCard("its X");
        _root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape && _face == "card") { e.Handled = true; CloseCard("Esc"); } };
        _shape.PointerEntered += (_, _) => { _hover = true; _life?.Stop(); };
        _shape.PointerExited += (_, _) => { _hover = false; if (_face == "card" && !_leaving) Live((int)Math.Max(AfterHoverMs, _lifeEnds - Environment.TickCount64)); };
        _shape.SizeChanged += (_, _) => Clip();
        Theme();

        _win = new Window { Title = "Mantle Recording", Content = _root };
        _hwnd = RecWindow.Shape(_win, _ctx, noActivate: true);
        Mantle.App.Shell.Windowing.NeverFront.Keep(_win, _hwnd, "the recording control", _ctx.Log.Line);
        RecWindow.HideFromCapture(_hwnd, _ctx);
        _ctx.Log.Line("made the recording window");
    }

    void Theme()
    {
        _root!.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        Get<Grid>("Light").Visibility = If(!_dark);
        Get<Grid>("Dark").Visibility = If(_dark);
    }

    void Round(double r)
    {
        _shape!.CornerRadius = new CornerRadius(r);
        Get<Grid>("Light").CornerRadius = Get<Grid>("Dark").CornerRadius = new CornerRadius(r - 1);
    }

    /// Put it on the screen being recorded. True when it had to appear.
    void Place(JsonElement rect)
    {
        DisplayArea? area = null;
        if (rect.ValueKind == JsonValueKind.Object) {
            var r = new Windows.Graphics.RectInt32((int)ScreenRecCore.Num(rect, "x"), (int)ScreenRecCore.Num(rect, "y"), (int)Math.Max(1, ScreenRecCore.Num(rect, "w")), (int)Math.Max(1, ScreenRecCore.Num(rect, "h")));
            area = DisplayArea.GetFromRect(r, DisplayAreaFallback.Nearest);
        }
        area ??= DisplayArea.Primary;
        var wa = area.WorkArea;
        // the target screen's own scale, not the one the window happens to be on
        var mid = new Win32.POINT { X = wa.X + wa.Width / 2, Y = wa.Y + 20 };
        double scale = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(mid, 2), 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        int w = (int)Math.Round(WinW * scale), h = (int)Math.Round(WinH * scale);
        // the shape sits TopPad under the window's edge, so the window starts that much higher
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, wa.X + (wa.Width - w) / 2, wa.Y + (int)Math.Round((Gap - TopPad) * scale), w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        IntPtr over = Win32.GetForegroundWindow();
        QuietShow.Show(_win!, _hwnd, FrontKind.Never, "screenrec");
        WindowKinds.StripFrame(_hwnd);
        _shown = true;
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "screenrec", over, (ok, why) => { if (!ok) _ctx.Log.Line("the control is NOT on top: " + why); });
    }

    /// Only the shape takes clicks: everything beside it belongs to what is under it.
    void Clip()
    {
        if (_hwnd == IntPtr.Zero || _shape == null || _shape.ActualWidth <= 0) return;
        double s = Win32.GetDpiForWindow(_hwnd) / 96.0;
        int w = (int)Math.Ceiling(_shape.ActualWidth * s), h = (int)Math.Ceiling(_shape.ActualHeight * s);
        int x = (int)Math.Floor((WinW - _shape.ActualWidth) / 2 * s), y = (int)Math.Floor(TopPad * s);
        if (_clip == (x, y, w, h)) return;
        _clip = (x, y, w, h);
        WindowKinds.ClipToShape(_hwnd, x, y, w, h, (int)Math.Round(_shape.CornerRadius.TopLeft * s));
    }

    // ---- what it shows ---------------------------------------------------------------------------------------------------------------

    void OnView(JsonElement v)
    {
        string show = ScreenRecCore.Str(v, "show") ?? "none";
        int seq = (int)ScreenRecCore.Num(v, "seq");
        try {
            _phase = ScreenRecCore.Str(v, "phase") ?? "idle";
            if (show == "none") { if (_shown && !_leaving) Leave("nothing to show", tell: false); _seq = seq; return; }
            if (_win == null) Make();
            bool fresh = seq != _seq;
            _seq = seq;
            if (fresh) { _idle?.Stop(); _out?.Stop(); _leaving = false; }
            else if (_leaving || !_shown) return;   // a late view of a card already closed here
            Windows.Foundation.Rect from = At(_shape!);
            string was = _shown ? _face : "none";
            _face = show;
            if (show == "pill") Pill(v, fresh); else Card(v);
            if (!fresh) return;
            _root!.UpdateLayout();
            Place(ScreenRecCore.Obj(v, "rect"));
            _root.UpdateLayout();
            _clip = default;
            Clip();
            if (was == "none") LevitateMotion.PopIn(_shape!);
            else if (was != show) LevitateMotion.Morph(_shape!, from, At(_shape!));
            if (show == "card") { _lifeEnds = Environment.TickCount64 + CardMs; if (!_hover) Live(CardMs); }
            _ctx.Log.Line($"shown: {show} ({_phase})");
        } catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or XamlParseException) {
            // the recording goes on without its control: say so, and leave the other ways to stop it
            _ctx.Log.Line($"the control could not show ({PlatformWords.Kind(e)}); Win+Shift+S still stops a recording");
            Drop("it failed to draw");
        }
    }

    static Windows.Foundation.Rect At(FrameworkElement e) => new((WinW - e.ActualWidth) / 2, TopPad, e.ActualWidth, e.ActualHeight);
    static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    void Pill(JsonElement v, bool fresh)
    {
        _pill!.Visibility = Visibility.Visible;
        _card!.Visibility = Visibility.Collapsed;
        Round(20);
        bool on = _phase == "recording", saving = _phase == "stopping";
        _startedAt = on && ScreenRecCore.NumOr(v, "startedAt") is { } at ? (long)at : -1;
        _dot!.Visibility = If(on || saving);
        _ring!.Visibility = If(!on && !saving);
        _dot.Opacity = saving ? 0.5 : 1;
        _stop!.IsEnabled = !saving;
        Id(_stop, "rec.stop", "Stop", saving ? "Saving the recording" : "Stop recording (Win+Shift+S)");
        if (fresh || !on) Why("");   // a refused Stop is said until the recording ends or Stop is pressed again
        if (on) Tick();
        else { _tick?.Stop(); _clock!.Text = saving ? "Saving…" : "Starting…"; }
    }

    /// The clock, on the second. It counts from the first frame, not from the last message, so a late message never holds it back.
    void Tick()
    {
        if (_startedAt < 0 || !_shown && _face != "pill") return;
        long ms = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _startedAt);
        string t = ScreenRecCore.Clock(ms / 1000.0);
        if (_clock!.Text != t) {
            _clock.Text = t;
            _bright = !_bright;
            if (!LevitateMotion.Reduced()) _dot!.Opacity = _bright ? 1 : 0.5;
        }
        _tick ??= Timer(1000, Tick);
        _tick.Stop();
        _tick.Interval = TimeSpan.FromMilliseconds(1000 - ms % 1000 + 4);
        _tick.Start();
    }

    void Card(JsonElement v)
    {
        _tick?.Stop();
        _startedAt = -1;
        JsonElement w = ScreenRecCore.Obj(v, "words");
        bool warn = ScreenRecCore.True(w, "warn") || _phase == "failed";
        string? name = ScreenRecCore.Str(w, "name"), note = ScreenRecCore.Str(w, "note");
        _pill!.Visibility = Visibility.Collapsed;
        _card!.Visibility = Visibility.Visible;
        Round(14);
        _title!.Text = ScreenRecCore.Str(w, "title") ?? (warn ? "Recording not saved" : "Recording saved");
        _detail!.Text = ScreenRecCore.Str(w, "detail") ?? "";
        _detail.Visibility = If(_detail.Text.Length > 0);
        _name!.Text = warn ? "" : name ?? "";
        _name.Visibility = If(_name.Text.Length > 0);
        _note!.Text = note ?? "";
        _noteRow!.Visibility = If(_note.Text.Length > 0);
        _glyph!.Text = warn ? "\uE7BA" : "\uE768";
        _glyph.Foreground = Brush(warn ? "LgWarn" : "LgAcc");
        _glyphOk!.Visibility = If(!warn);
        _glyphWarn!.Visibility = If(warn);
        _acts!.Visibility = If(!warn);
        Status("", false);
    }

    /// A theme colour set from code: read off an element that resolves it for the theme it is in.
    Microsoft.UI.Xaml.Media.Brush Brush(string key) => key == "LgWarn" ? ((TextBlock)((StackPanel)_noteRow!).Children[0]).Foreground : _open!.Background;

    void Status(string words, bool warn)
    {
        _status!.Text = words;
        _status.Foreground = warn ? Brush("LgWarn") : _detail!.Foreground;
        _status.Visibility = If(words.Length > 0);
    }

    // ---- what it does ----------------------------------------------------------------------------------------------------------------

    async Task StopAsync()
    {
        _stop!.IsEnabled = false;
        Why("");
        string? no = TestRefusal();
        if (no == null)
        {
            CommandResult r = await _ctx.CallAsync("screenrec.pillStop");
            if (r.Ok) return;
            no = r.Error ?? "it gave no reason";
        }
        _ctx.Log.Line("Stop was refused: " + no);
        if (_stop == null || _face != "pill" || _phase == "stopping") return;
        _stop.IsEnabled = true;
        Why("Not stopped: " + no);
    }

    /// Why the recording is still running, under the clock and Stop, where the person who pressed it is looking.
    void Why(string words)
    {
        if (_why == null || _why.Text == words) return;
        _why.Text = words;
        _why.Visibility = If(words.Length > 0);
    }

    bool _refusedOnce;

    /// A test's first Stop is refused with these words: nothing a person can do makes the recorder refuse on purpose.
    string? TestRefusal()
    {
        if (!_ctx.Test || _refusedOnce) return null;
        _refusedOnce = true;
        return Environment.GetEnvironmentVariable("MANTLE_REC_TEST_STOPWHY") is { Length: > 0 } words ? words : null;
    }

    async Task ActAsync(string verb, bool closes)
    {
        CommandResult r = await _ctx.CallAsync(verb);
        if (_win == null || _face != "card" || _leaving) return;
        if (r.Ok && closes) { CloseCard("opened"); return; }
        Status(r.Ok ? "Copied: paste it into Discord or a chat" : r.Error ?? "that did not work, and nothing said why", !r.Ok);
        _lifeEnds = Environment.TickCount64 + CardMs;
        if (!_hover) Live(CardMs);
    }

    void Live(int ms)
    {
        _life ??= Timer(CardMs, () => CloseCard("its time was up"));
        _life.Stop();
        _life.Interval = TimeSpan.FromMilliseconds(ms);
        _life.Start();
    }

    void CloseCard(string why)
    {
        if (_face != "card" || _leaving) return;
        Leave(why, tell: true);
    }

    void Leave(string why, bool tell)
    {
        _leaving = true;
        _life?.Stop(); _tick?.Stop();
        if (_shape != null) LevitateMotion.PopOut(_shape);
        _out ??= Timer(FadeMs, () => { });
        _out.Stop();
        _out = Timer(FadeMs, () => {
            HideNow(why);
            if (tell) _ = _ctx.CallAsync("screenrec.cardClose");
        });
        _out.Start();
    }

    void HideNow(string why)
    {
        _leaving = false;
        _face = "none";
        _hover = false;
        if (_shown && _hwnd != IntPtr.Zero) { Win32.ShowWindow(_hwnd, 0); _shown = false; _ctx.Log.Line("hidden (" + why + ")"); }
        _idle ??= Timer(IdleMs, () => { if (!_shown) Drop("30 s unused"); });
        _idle.Stop();
        _idle.Start();
    }

    void Drop(string why)
    {
        _tick?.Stop(); _life?.Stop(); _out?.Stop(); _idle?.Stop();
        _shown = _leaving = _hover = false;
        _face = "none";
        _clip = default;
        if (_win == null) return;
        try { _win.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _win = null; _root = null; _shape = null; _hwnd = IntPtr.Zero;
        _ctx.Log.Line("the recording window was destroyed (" + why + ")");
    }

    // ---- the surface's own switch ----------------------------------------------------------------------------------------------------

    /// Recording starts from Win+Shift+S or the clips panel, never from a surface being shown. Only a test run reaches this
    /// (a second start's --test-surface): it asks for the recording the way those do.
    public void Show(string why)
    {
        if (!_ctx.Test) { _ctx.Log.Line("shows only a recording (" + why + ")"); return; }
        string? how = Environment.GetEnvironmentVariable("MANTLE_REC_TEST_ASK");
        var ask = how == "pick" ? new JsonObject() : new JsonObject { ["kind"] = "window", ["hwnd"] = "1" };
        _ = Said("screenrec.start", ask);
    }

    public void Hide(string why)
    {
        if (_ctx.Test && !_leaving && _face == "pill") { _ = Said("screenrec.stop", null); return; }
        if (_shown) HideNow(why);
    }

    async Task Said(string verb, JsonObject? args)
    {
        CommandResult r = await _ctx.CallAsync(verb, args);
        _ctx.Log.Line($"test: {verb}: {(r.Ok ? "ok" : "refused: " + r.Error)}");
    }

    public void Destroy(string why)
    {
        _viewSub?.Dispose(); _themeSub?.Dispose();
        Drop(why);
    }
}
