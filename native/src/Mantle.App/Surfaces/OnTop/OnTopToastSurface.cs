using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Glass;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Project;
using Mantle.Core.Look;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Mantle.Core.Platform;
using XPath = Microsoft.UI.Xaml.Shapes.Path;

namespace Mantle.App.Surfaces.OnTop;

// The keep-on-top result pop-up (lib/features/ontop.js toastWin / toast / hideToast, ui/ontop/; BAR-341): "Kept on top:
// Notes" with the reason or the hint ("Win+Ctrl+T again to stop") under it, at the volume pop-up's place, shown without
// taking focus, click-through, and raised to the top of the topmost band on EVERY show so it never comes up under the
// window just pinned. The pane fades after 1.8 s (3.4 s for a refusal with its reason); a backstop hides the window at
// 4.3 s; the window is destroyed after 30 s unused (OnTopToast in Mantle.Core holds the numbers).
// Native, better than Electron: the surface itself is only a subscription; no window exists until the first result, so a
// session that never pins anything never pays for one; it comes up on the display the pointer is on, like the volume
// pop-up; and the window is as tall as the words need, so a two-line reason is never cut. A fault while drawing loses only
// the pop-up: the result is in the strip's log line, the fault is told to the feature (ontop.toastBroke) and the next
// result makes a new window.
// UI Automation / tests: the window is "Mantle keep on top"; the pane "ontop.toast" (Name = the text, HelpText = the line).
[Surface("ontop", AtStart = true)]
internal sealed class OnTopToastSurface : ISurface
{
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    // ui/ontop/index.html's glyph (a pin; the strike is for "no longer kept") and ontop.css --warn-glyph, in a 16 x 16 box
    const string Pin = "M9.6 2.2l4.2 4.2-1.5.4-2.4 2.4.2 2.7-1.1 1.1-2.5-2.5-3 3-.6-.6 3-3-2.5-2.5 1.1-1.1 2.7.2 2.4-2.4z", Strike = "M2.5 2.5l11 11",
        Warn = "M8 2.2l6.2 10.9H1.8z M8 6.4v3M8 11.2v.01";

    ISurfaceContext _ctx = null!;
    IDisposable? _sub, _themeSub, _goneSub, _lookSub, _projectSub;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _shadowHost = null!, _inner = null!, _warnLine = null!;
    Border _pane = null!, _lip = null!;
    TextBlock _text = null!, _line = null!, _warn = null!;
    XPath _pin = null!, _strike = null!, _bang = null!;
    OwnedInk _ink = null!;
    SolidColorBrush _acc = null!, _ink2 = null!, _ink3 = null!, _warnInk = null!, _lipInk = null!, _face = null!;
    GlassLayer? _glass;
    Storyboard? _fade;
    DispatcherQueueTimerHandle? _hold, _fading, _backstop, _idle;
    bool _dark, _shown, _broken, _hint;
    double _h = OnTopToast.WindowH;

    public bool Shown => _shown;

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _sub = ctx.On<JsonElement>(OnTopFeature.ToastEvent, OnToast);
        _goneSub = ctx.On<JsonElement>(OnTopFeature.ToastGoneEvent, _ => Drop("keep on top stopped"));
        _projectSub = ctx.On<JsonElement>(ProjectFeature.NoticeEvent, OnToast);   // Win+P opened neither Mantle's pop-up nor Windows' own
        // main.js lookToastShow: the shared look cannot be used, or Mantle restarted after a crash: said here because Mantle has one
        // small result pop-up, not two. One that failed to draw stays unseen, so ToastQueue says it another way.
        _lookSub = ctx.On<LookToast?>(LookShell.ToastEvent, t => { if (t is { Seen: false, Withdrawn: false }) t.Seen = Draw(OnTopToast.Look(t.Text, t.Reason, LookFallback.HoldMs)); });
        _themeSub = ctx.On<ThemePayload>("theme", t => { _dark = t.View.Theme == "dark"; if (_win != null) Theme(); });
        ctx.Log.Line("listening for keep-on-top results; no window until the first one");
    }

    // ------------------------------------------------------------------ the window

    void Make()
    {
        Build();
        _win = new Window { Title = "Mantle keep on top", Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new SeeThroughBackdrop(_ctx.Log.Line);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        // never focusable, never in the way of a click (ontop.js: focusable false, setIgnoreMouseEvents)
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        Win32.SetLayeredWindowAttributes(_hwnd, 0, (byte)(Host.Quiet ? 0 : 255), Win32.LWA_ALPHA);   // WIN-028: a quiet test window draws nothing
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        if (!DesktopGlass.ElectronLook)
        {
            // as the volume pop-up: the desktop still under one tint, under the 1 px edge too; no still: its own face
            _glass = new GlassLayer("ontop", _hwnd, new CornerRadius(0), GlassLayer.At(_hwnd, () => _glass!.Picture), plain => _pane.Background = plain ? _face : null);
            _glass.Picture.Margin = _glass.Tint.Margin = new Thickness(-1);
            _inner.Children.Insert(0, _glass.Tint);
            _inner.Children.Insert(0, _glass.Picture);
        }
        Theme();
        _ctx.Log.Line("made the pop-up window");
    }

    void Build()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every brush is this pop-up's own, repainted in place on a theme change
        _acc = _ink.Of("LgAcc"); _ink2 = _ink.Of("LgInk2"); _ink3 = _ink.Of("LgInk3"); _warnInk = _ink.Of("LgWarn"); _lipInk = _ink.Of("LgLip");
        _face = new SolidColorBrush();
        // .words: 13 px / 600 over an 11.5 px (dark 12 px) second line, two lines at most
        _root = (Grid)XamlReader.Load(
            "<Grid " + Ns + "><Grid x:Name='Shadow' IsHitTestVisible='False'/>" +
            "<Border x:Name='Pane' HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='18' MinHeight='44' MaxWidth='360' BorderThickness='1' BackgroundSizing='OuterBorderEdge'>" +
            "<Grid x:Name='Inner'><Grid x:Name='Words' Padding='12,6,16,6' ColumnSpacing='9'><Grid.ColumnDefinitions><ColumnDefinition Width='26'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
            "<Viewbox Width='16' Height='16'><Canvas x:Name='Glyph' Width='16' Height='16'/></Viewbox>" +
            "<StackPanel Grid.Column='1' VerticalAlignment='Center'>" +
            "<TextBlock x:Name='Text' FontSize='13' FontWeight='SemiBold' TextTrimming='CharacterEllipsis' FontFamily='{ThemeResource LgFont}'/>" +
            "<TextBlock x:Name='Line' TextWrapping='Wrap' MaxLines='2' TextTrimming='CharacterEllipsis' LineStackingStrategy='BlockLineHeight' FontFamily='{ThemeResource LgFont}'/>" +
            "<Grid x:Name='WarnLine' ColumnSpacing='5'><Grid.ColumnDefinitions><ColumnDefinition Width='12'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
            "<Viewbox Width='12' Height='12' Margin='0,1.5,0,0' VerticalAlignment='Top'><Canvas x:Name='WarnGlyph' Width='16' Height='16'/></Viewbox>" +
            "<TextBlock x:Name='Warn' Grid.Column='1' TextWrapping='Wrap' MaxLines='2' TextTrimming='CharacterEllipsis' LineStackingStrategy='BlockLineHeight' FontFamily='{ThemeResource LgFont}'/></Grid>" +
            "</StackPanel></Grid><Border x:Name='Lip' IsHitTestVisible='False' BorderThickness='0,1,0,0'/></Grid></Border></Grid>");
        _shadowHost = (Grid)_root.FindName("Shadow");
        _pane = (Border)_root.FindName("Pane");
        _inner = (Grid)_root.FindName("Inner");
        _lip = (Border)_root.FindName("Lip");
        _text = (TextBlock)_root.FindName("Text"); _line = (TextBlock)_root.FindName("Line"); _warn = (TextBlock)_root.FindName("Warn");
        _warnLine = (Grid)_root.FindName("WarnLine");
        _pin = Glyph(Pin, 1.2, _acc); _strike = Glyph(Strike, 1.2, _ink2);
        var g = (Canvas)_root.FindName("Glyph"); g.Children.Add(_pin); g.Children.Add(_strike);
        _bang = Glyph(Warn, 1.2, _warnInk); g.Children.Add(_bang);   // no pin was asked for: the warning alone
        ((Canvas)_root.FindName("WarnGlyph")).Children.Add(Glyph(Warn, 1.3, _warnInk));
        _text.Foreground = _ink.Of("LgInk"); _warn.Foreground = _warnInk;
        _pane.BorderBrush = _ink.Of("LgEdgeOut"); _pane.Background = _face;
        AutomationProperties.SetAutomationId(_pane, "ontop.toast");
        _pane.SizeChanged += (_, _) => Shadow();
        _root.SizeChanged += (_, _) => Shadow();
    }

    static XPath Glyph(string d, double stroke, Brush ink) => new()
    {
        Data = LauncherGlyphs.PathData(d), Stroke = ink, StrokeThickness = stroke, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
    };

    // ------------------------------------------------------------------ the theme, in place

    void Theme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(_dark);
        // --hud-face: light = --lg-fill-strong three times over (its own colour, three layers of its alpha), dark = --lg-fill-pop
        var c = IslandsInk.Color(_dark, _dark ? "LgFillPop" : "LgFillStrong", _ctx.Log.Line);
        if (!_dark) c.A = (byte)Math.Round((1 - Math.Pow(1 - c.A / 255.0, 3)) * 255);
        _face.Color = c;
        double r = Radius();
        _pane.CornerRadius = new CornerRadius(r);
        _lip.CornerRadius = new CornerRadius(Math.Max(0, r - 1));
        _lip.BorderBrush = _dark ? _lipInk : null;   // light has one hairline and no lip
        _line.FontSize = _warn.FontSize = _dark ? 12 : 11.5;
        _line.LineHeight = _warn.LineHeight = _dark ? 15.6 : 14.95;   // line-height 1.3
        LineInk();
        _glass?.Radius(new CornerRadius(r));
        _glass?.Theme(_dark);
        Shadow();
        if (_ctx.Test) _ctx.Log.Line($"theme {(_dark ? "dark" : "light")}: text {OwnedInk.Hex(((SolidColorBrush)_text.Foreground).Color)}, glyph {OwnedInk.Hex(((SolidColorBrush)_pin.Stroke).Color)}");
    }

    /// .why is --lg-ink-2, a hint --lg-ink-3 (dark: --lg-ink-2, the quieter one is too faint on the see-through face).
    void LineInk() => _line.Foreground = _hint && !_dark ? _ink3 : _ink2;

    /// --lg-r-pill of the theme in effect.
    double Radius()
    {
        object? Find(ResourceDictionary d)
        {
            if (d.ThemeDictionaries.TryGetValue(_dark ? "Dark" : "Light", out var td) && td is ResourceDictionary t && t.TryGetValue("LgRPill", out var v)) return v;
            foreach (var m in d.MergedDictionaries) if (Find(m) is { } x) return x;
            return null;
        }
        return Find(Application.Current.Resources) is double r ? r : 0;
    }

    // ------------------------------------------------------------------ one result

    void OnToast(JsonElement p)
    {
        if (OnTopToast.Read(p) is { } s) Draw(s);
    }

    bool Draw(OnTopToast.Shown s)
    {
        try
        {
            if (_ctx.Test && !_broken && Environment.GetEnvironmentVariable("MANTLE_TEST_ONTOP_DRAWFAIL") == "1") throw new SaidException("a made-up fault (MANTLE_TEST_ONTOP_DRAWFAIL)");
            Quieten();
            _idle?.Dispose(); _idle = null;
            if (_win == null) Make();
            Say(s);
            Place();
            _hold = new DispatcherQueueTimerHandle(_ctx.Dispatcher, s.HoldMs, FadeOut);
            _backstop = new DispatcherQueueTimerHandle(_ctx.Dispatcher, Math.Max(OnTopToast.BackstopMs, s.HoldMs + 900), () => HideNow("the backstop"));
            _ctx.Log.Line($"shown ({s.Did}, {s.Tone}; holds {s.HoldMs} ms)");   // never the text: it names the app
            if (_broken) { _broken = false; Tell(""); }
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the pin itself is done: only the pop-up is lost, and a result never takes Mantle down
            _broken = true;
            Drop("it failed to draw");
            Tell($"could not be drawn ({PlatformWords.Why(e)})");
            return false;
        }
    }

    /// ontop.js winErr: why the last pop-up could not be drawn ("" = it draws again); the feature logs and keeps it.
    void Tell(string why) => _ = _ctx.CallAsync("ontop.toastBroke", new JsonObject { ["why"] = why });

    void Say(OnTopToast.Shown s)
    {
        bool warn = s.Tone == "warn" && !s.LineIsHint && s.Line.Length > 0;   // a refusal's reason: a small warn glyph and --lg-warn
        _hint = s.LineIsHint;
        _text.Text = s.Text;
        _line.Text = warn ? "" : s.Line; _warn.Text = warn ? s.Line : "";
        _line.Visibility = !warn && s.Line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _warnLine.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
        LineInk();
        // the pin in the accent; "no longer kept" is struck through; a refusal warns; "it was so already" is quiet
        _pin.Stroke = _strike.Stroke = s.Tone == "warn" ? _warnInk : s.Tone == "quiet" ? _ink3 : s.Did == "unpinned" ? _ink2 : _acc;
        _pin.Visibility = s.Did == OnTopToast.LookDid ? Visibility.Collapsed : Visibility.Visible;
        _bang.Visibility = s.Did == OnTopToast.LookDid ? Visibility.Visible : Visibility.Collapsed;
        _strike.Visibility = s.Did == "unpinned" ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_pane, s.Text);
        AutomationProperties.SetHelpText(_pane, s.Line);
    }

    // ------------------------------------------------------------------ its place: the volume pop-up's, on the pointer's display

    readonly LowWindow _at = new();
    Win32.POINT _pt;
    BarFollower? _follow;

    /// The bar comes or goes under it, or was measured again (BarFollow).
    void WithBar(bool measured)
    {
        if (!_shown) return;
        if (measured) _at.Find(_pt, OnTopToast.WindowW, _h);
        if (_at.Put(_hwnd, moving: !measured)) _glass?.Moved("placed", say: false);
    }

    void Place()
    {
        _pane.Measure(new global::Windows.Foundation.Size(OnTopToast.WindowW, double.PositiveInfinity));
        _h = Math.Max(OnTopToast.WindowH, Math.Ceiling(_pane.DesiredSize.Height));   // its 18 DIP margin each side included
        _pt = LowWindow.Pointer();
        _pane.VerticalAlignment = _at.Find(_pt, OnTopToast.WindowW, _h).Spot.Below ? VerticalAlignment.Top : VerticalAlignment.Bottom;   // beside the bar, whichever edge it is on
        _at.Put(_hwnd);
        IntPtr over = Win32.GetForegroundWindow();
        QuietShow.Show(_win!, _hwnd, FrontKind.Never, "ontop");
        WindowKinds.StripFrame(_hwnd);
        _shown = true;
        // on top EVERY time: the window just pinned is at the top of the topmost band (ontop.js raiseWin.up)
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "ontop", over, (ok, why) => { if (_ctx.Test) _ctx.Log.Line(ok ? "raised: on top of everything" : "raised: NOT on top: " + why); });
        _glass?.Up(_dark);
        _glass?.Moved("placed", say: false);
        (_follow ??= new BarFollower("the keep-on-top pop-up", WithBar)).On = true;
    }

    // ------------------------------------------------------------------ gone again

    void FadeOut()
    {
        _hold = null;
        int ms = LevitateMotion.Reduced() ? 0 : OnTopToast.FadeMs;
        if (ms > 0 && !_dark)
        {
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), Value = 0,
                KeySpline = new KeySpline { ControlPoint1 = new global::Windows.Foundation.Point(.22, .68), ControlPoint2 = new global::Windows.Foundation.Point(.30, 1) } });   // --lg-ease
            Storyboard.SetTarget(a, _pane); Storyboard.SetTargetProperty(a, "Opacity");
            _fade = new Storyboard(); _fade.Children.Add(a); _fade.Begin();
        }
        else _pane.Opacity = 0;   // dark: no transition, as the volume pop-up
        _fading = new DispatcherQueueTimerHandle(_ctx.Dispatcher, ms, () => HideNow("faded"));
    }

    /// Nothing of the last result runs any more, and the pane is whole again.
    void Quieten()
    {
        _hold?.Dispose(); _fading?.Dispose(); _backstop?.Dispose();
        _hold = _fading = _backstop = null;
        _fade?.Stop(); _fade = null;
        if (_win != null && _pane.Opacity != 1) _pane.Opacity = 1;
    }

    void HideNow(string why)
    {
        if (_shown && _hwnd != IntPtr.Zero) { Win32.ShowWindow(_hwnd, 0 /* SW_HIDE */); _shown = false; _ctx.Log.Line("hidden (" + why + ")"); }
        if (_follow != null) _follow.On = false;
        _glass?.Down();
        Quieten();   // after the hide: a pane made whole again is never seen
        _idle?.Dispose();
        _idle = new DispatcherQueueTimerHandle(_ctx.Dispatcher, OnTopToast.IdleMs, () => Drop("30 s unused"));
    }

    /// Destroy the window (30 s unused, or it failed): the next result makes a new one.
    void Drop(string why)
    {
        _hold?.Dispose(); _fading?.Dispose(); _backstop?.Dispose(); _idle?.Dispose();
        _hold = _fading = _backstop = _idle = null; _fade = null;
        _shown = false;
        if (_follow != null) _follow.On = false;
        _glass?.Release(); _glass = null;
        _shadowKey = "";
        var win = _win; _win = null; _hwnd = IntPtr.Zero;
        if (win == null) return;
        try { win.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _ctx.Log.Line("the pop-up window was destroyed (" + why + ")");
    }

    // ------------------------------------------------------------------ the light drop shadow (--lg-shadow; dark has none)

    string _shadowKey = "";
    void Shadow()
    {
        if (_dark || _pane.ActualWidth <= 0 || _root.ActualWidth <= 0) { _shadowHost.Children.Clear(); _shadowKey = ""; return; }
        double scale = _root.XamlRoot?.RasterizationScale ?? 1;
        var at = _pane.TransformToVisual(_root).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        int w = Math.Max(1, (int)Math.Ceiling(_root.ActualWidth * scale)), h = Math.Max(1, (int)Math.Ceiling(_root.ActualHeight * scale));
        var box = new CssShadow.Box(at.X, at.Y, _pane.ActualWidth, _pane.ActualHeight, _pane.CornerRadius.TopLeft);
        string key = FormattableString.Invariant($"{w}x{h}@{scale}:{box}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        var host = _shadowHost; var q = _ctx.Dispatcher; var px = new byte[w * h * 4];
        // the blur is drawn on a pool thread (the volume pop-up's way); only the newest size is put on the window
        Task.Run(() => CssShadow.Into(px, w, h, scale, new[] { box }, CssShadow.LightLg)).ContinueWith(t => q.PostUi("the keep-on-top pop-up's shadow", () =>
        {
            if (host != _shadowHost || key != _shadowKey) return;
            if (t.IsFaulted) { _shadowKey = ""; _ctx.Log.Line("the light shadow could not be drawn: " + PlatformWords.Kind(t.Exception)); return; }
            host.Children.Clear();
            host.Children.Add(new Image { Source = CssShadow.FromPixels(px, w, h), Width = w / scale, Height = h / scale, Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });
        }), TaskScheduler.Default);
    }

    // ------------------------------------------------------------------ ISurface

    int _made;   // how many of a --test run's made-up results were drawn
    public void Show(string why)
    {
        // a --test run with MANTLE_TEST_ONTOP_SHOW={json} draws that made-up result (--test-surface=show:ontop); a list
        // draws its next one at every show, the last one from then on
        if (_ctx.Test && Environment.GetEnvironmentVariable("MANTLE_TEST_ONTOP_SHOW") is { Length: > 0 } raw)
        {
            try { using var d = JsonDocument.Parse(raw); var e = d.RootElement; OnToast((e.ValueKind == JsonValueKind.Array ? e[Math.Min(_made++, e.GetArrayLength() - 1)] : e).Clone()); }
            catch (JsonException e) { _ctx.Log.Line("MANTLE_TEST_ONTOP_SHOW is not JSON: " + PlatformWords.Kind(e)); }
            return;
        }
        _ctx.Log.Line("shows only a keep-on-top result (" + why + ")");
    }
    public void Hide(string why) { if (_shown) HideNow(why); }
    public void Destroy(string why)
    {
        _sub?.Dispose(); _goneSub?.Dispose(); _themeSub?.Dispose(); _lookSub?.Dispose(); _projectSub?.Dispose();
        Drop(why);
    }
}
